using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// Reading a per-frame allocation budget out of a noisy process: tests run in parallel, so one
/// batch can straddle an allocation that has nothing to do with the frame being measured.
/// </summary>
internal static class AllocationStats
{
    /// <summary>
    /// Requires that a frame in steady state allocates nothing: after settling, the median of nine
    /// ten-frame batches must be zero.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two things move a single frame's number off zero without the page doing anything. A first use
    /// anywhere in the process — a formatter cache, a font probe, the UTF-8 arena growing a chunk —
    /// is charged to whichever draw reaches it first; the settle loop separates those from a
    /// per-frame cost.
    /// </para>
    /// <para>
    /// The other is the runtime's own bookkeeping. Measured over 20 000 frames of the Collaboration
    /// page, one frame in about five thousand allocated exactly 32 bytes with every mark inside the
    /// page reading zero: the allocation lands inside a <c>[LibraryImport]</c> call
    /// (<c>cui_pop_disabled</c>, <c>cui_pop_id</c>), where the page has already finished drawing and
    /// no app code runs — the same 200 000 calls of those stubs allocate 32 bytes once and never
    /// again. A macOS runner once charged 2 040 bytes the same way. So the assertion is the page's
    /// own cost at the resolution this harness can honestly measure: a batch of ten frames, where a
    /// page that allocates even eight bytes a frame fails every batch and has a nonzero median.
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

        long[] batches = new long[9];
        for (int batch = 0; batch < batches.Length; batch++)
        {
            for (int frame = 0; frame < 10; frame++)
            {
                app.Frame();
                batches[batch] += app.Surface.LastFrame.AllocatedBytes;
            }
        }

        Assert.Equal(0, batches.Median());
    }

    /// <summary>The middle value: one noisy batch cannot move it.</summary>
    internal static long Median(this long[] samples)
    {
        long[] sorted = (long[])samples.Clone();
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }
}
