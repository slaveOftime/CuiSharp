using System.Runtime.InteropServices;

namespace CuiSharp.Tests;

public sealed class FrameCallbacksTests
{
    [Fact]
    public void ExpiringUnusedCallbacksDoesNotAllocateOrRetireLiveOnes()
    {
        const string first = "test:callbacks:expired-first";
        const string live = "test:callbacks:live";
        const string last = "test:callbacks:expired-last";
        const string persistent = "test:callbacks:persistent";
        Action callback = static () => { };

        FrameCallbacks.BeginFrame();
        object? firstHolder = HolderOf(FrameCallbacks.Rent(first, callback));
        FrameCallbacks.Rent(live, callback);
        object? lastHolder = HolderOf(FrameCallbacks.Rent(last, callback));
        object? persistentHolder = HolderOf(FrameCallbacks.RentPersistent(persistent, callback));

        try
        {
            FrameCallbacks.BeginFrame();
            Assert.Same(firstHolder, HolderOf(FrameCallbacks.Rent(first, callback)));
            Assert.Same(lastHolder, HolderOf(FrameCallbacks.Rent(last, callback)));
            FrameCallbacks.BeginFrame();
            object? liveHolder = HolderOf(FrameCallbacks.Rent(live, callback));

            AllocationStats.RetireAllocationContext();
            long before = GC.GetAllocatedBytesForCurrentThread();
            FrameCallbacks.BeginFrame();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            Assert.NotSame(firstHolder, HolderOf(FrameCallbacks.Rent(first, callback)));
            Assert.NotSame(lastHolder, HolderOf(FrameCallbacks.Rent(last, callback)));
            Assert.Same(liveHolder, HolderOf(FrameCallbacks.Rent(live, callback)));
            Assert.Same(persistentHolder, HolderOf(FrameCallbacks.RentPersistent(persistent, callback)));
        }
        finally
        {
            FrameCallbacks.Rent(persistent, callback);
            FrameCallbacks.BeginFrame();
            FrameCallbacks.BeginFrame();
        }
    }

    private static object? HolderOf(nint handle) => GCHandle.FromIntPtr(handle).Target;
}
