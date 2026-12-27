using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// Per-frame allocation assertions after separating runtime bookkeeping from the app's draw.
/// The test host disables dynamic PGO and each measured frame retires the thread's allocation
/// context, so a nonzero <c>LastFrame.AllocatedBytes</c> is the frame's own cost.
/// </summary>
internal static class AllocationStats
{
    /// <summary>
    /// Requires that every frame in steady state allocates nothing. The current thread's
    /// allocation context is retired with a blocking generation-0 collection before each measured
    /// frame, because the test harness records widgets after a frame's own window.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A first use anywhere in the process — a formatter cache, a font probe, the UTF-8 arena
    /// growing a chunk — is charged to whichever draw reaches it first; the settle loop separates
    /// those from a per-frame cost.
    /// </para>
    /// <para>
    /// The old intermittent 32 B inside a settled P/Invoke call was a runtime lazy allocation: a
    /// dynamic-PGO tier-1 P/Invoke slow path materialized the managed library-name string
    /// (<c>"cui"</c>) once. <c>TieredPGO</c> is off for this test project, so that runtime state
    /// is not created during a measured frame. Separately, a concurrent collection can retire the
    /// unused tail of a thread's allocation context without crediting it (dotnet/runtime#134724,
    /// fixed by dotnet/runtime#134855); retiring the context before the frame leaves a
    /// zero-allocation draw with no unused remainder for a background collection to abandon. With
    /// <c>FrameStats</c> now snapshotting each frame locally instead of reading another surface's
    /// static fields, every measured frame must read zero again.
    /// </para>
    /// </remarks>
    internal static void AssertSteadyStateAllocatesNothing(this TestApp app)
    {
        int quiet = 0;
        for (int i = 0; i < 120 && quiet < 2; i++)
        {
            app.Frame();
            quiet = app.Surface.LastFrame.AllocatedBytes == 0 ? quiet + 1 : 0;
        }

        Assert.True(quiet == 2, "the frames never settled: two consecutive frames allocated nothing at most after 120");

        long total = 0;
        int firstNonzeroFrame = -1;
        long firstNonzeroBytes = 0;
        for (int frame = 0; frame < 90; frame++)
        {
            RetireAllocationContext();
            app.Frame();
            long allocated = app.Surface.LastFrame.AllocatedBytes;
            if (allocated != 0)
            {
                if (firstNonzeroFrame < 0)
                {
                    firstNonzeroFrame = frame;
                    firstNonzeroBytes = allocated;
                }

                total += allocated;
            }
        }

        Assert.True(total == 0,
            $"steady-state frames allocated {total} bytes (first nonzero: frame {firstNonzeroFrame}, {firstNonzeroBytes} bytes)");
    }

    /// <summary>
    /// Retires this thread's allocation context so a background collection cannot charge its
    /// unused remainder to the measured work. A thread that allocates nothing afterwards has no
    /// context to lose; keep the measured region itself allocation-free.
    /// </summary>
    internal static void RetireAllocationContext() =>
        GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: false);
}
