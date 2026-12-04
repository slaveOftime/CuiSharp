using CuiSharp.Hosting;

namespace CuiSharp.Tests;

[Collection("ProcessWindowState")]
public class BackgroundWorkTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private sealed class Owner : IDisposable
    {
        private readonly UiFrameState _frame = new();

        internal float NextFrameSeconds => _frame.Work?.NextFrameSeconds ?? -1f;

        /// <summary>The host's own work, which is what a snapshot is scoped to.</summary>
        internal IFrameWork? Work => _frame.Work;

        internal void Draw(Action? draw = null)
        {
            using (_frame.EnterDraw(0, window: false))
            {
                draw?.Invoke();
            }
        }

        public void Dispose() => _frame.CloseWork();
    }

    private sealed record Snapshot(int Value);

    [Fact]
    public void AWorkerDoesNotOwnTheFrameAndOnlyItsOwnerAppliesTheResult()
    {
        using Owner owner = new();
        using Owner other = new();
        TaskCompletionSource<int> finish = new();
        TaskCompletionSource<int> workerThread = new();
        List<(int Value, int Thread)> applied = new();
        using Mutation<int> mutation = new(_ =>
        {
            workerThread.SetResult(Environment.CurrentManagedThreadId);
            return finish.Task;
        }, value => applied.Add((value, Environment.CurrentManagedThreadId)));

        int frameThread = Environment.CurrentManagedThreadId;
        owner.Draw(mutation.Run);
        Assert.True(mutation.IsRunning);
        Assert.NotEqual(frameThread, Completed(workerThread.Task));

        other.Draw();
        Assert.Equal(-1f, other.NextFrameSeconds);
        finish.SetResult(7);
        Until(() => !mutation.IsRunning);
        Assert.Equal(7, mutation.Latest);
        Assert.Equal(0, Component.PendingOperations);
        Assert.Equal(0f, owner.NextFrameSeconds);
        other.Draw();
        Assert.Empty(applied);
        Assert.Equal(0f, owner.NextFrameSeconds);

        owner.Draw(() => Assert.Equal([(7, frameThread)], applied));
        owner.Draw();
        Assert.Single(applied);
        Assert.Equal(-1f, owner.NextFrameSeconds);
    }

    [Fact]
    public void AnOperationRequiresItsOwningFrameToStartAndItsThreadToControlIt()
    {
        using Owner owner = new();
        using Owner other = new();
        using Mutation mutation = new(_ => Task.CompletedTask);

        Assert.Throws<InvalidOperationException>(mutation.Run);
        owner.Draw(mutation.Run);
        Until(() => !mutation.IsRunning);
        other.Draw(() => Assert.Throws<InvalidOperationException>(mutation.Restart));
        Exception? crossThread = null;
        Thread otherThread = new(() => crossThread = Record.Exception(mutation.Cancel)) { IsBackground = true };
        otherThread.Start();
        Assert.True(otherThread.Join(Timeout));
        Assert.IsType<InvalidOperationException>(crossThread);
        owner.Draw(mutation.Restart);
        Until(() => !mutation.IsRunning);
    }

    [Fact]
    public void AReplacementDropsAQueuedApplyAndKeepsThePreviousSuccessfulResult()
    {
        using Owner owner = new();
        TaskCompletionSource<int> second = new();
        List<int> applied = new();
        using Mutation<int> mutation = new(applied.Add);
        owner.Draw(() =>
        {
            mutation.Run(_ => Task.FromResult(1));
            Until(() => !mutation.IsRunning);
            mutation.Restart(_ => second.Task);
            Assert.Equal(1, mutation.Latest);
        });

        owner.Draw();
        Assert.Empty(applied);
        Assert.True(mutation.IsRunning);
        second.SetResult(2);
        Until(() => !mutation.IsRunning);
        owner.Draw(() => Assert.Equal([2], applied));
    }

    [Fact]
    public void ACompletionCanStartAnotherRunButDoesNotApplyItInTheSameFrame()
    {
        using Owner owner = new();
        List<int> applied = new();
        bool runningAtApply = true;
        Mutation<int>? operation = null;
        using Mutation<int> mutation = new(value =>
        {
            applied.Add(value);
            if (value != 1)
            {
                return;
            }

            runningAtApply = operation!.IsRunning;
            operation.Run(_ => Task.FromResult(2));
            // Force the second completion to arrive while this frame's batch is in progress.
            Until(() => !operation.IsRunning);
        });
        operation = mutation;
        owner.Draw(() => mutation.Run(_ => Task.FromResult(1)));
        Until(() => !mutation.IsRunning);
        owner.Draw();
        Assert.False(runningAtApply);
        Assert.Equal([1], applied);
        owner.Draw();
        Assert.Equal([1, 2], applied);
        Assert.Null(mutation.Error);
    }

    [Fact]
    public void AnApplyThatCancelsASiblingInTheSameBatchPreventsItsApply()
    {
        using Owner owner = new();
        List<int> applied = new();
        using Mutation<int> second = new(_ => Task.FromResult(2), applied.Add);
        using Mutation first = new(_ => Task.CompletedTask, () =>
        {
            applied.Add(1);
            second.Cancel();
        });

        owner.Draw(() =>
        {
            first.Run();
            Until(() => !first.IsRunning);
            second.Run();
            Until(() => !second.IsRunning);
        });

        owner.Draw();
        Assert.Equal([1], applied);
        Assert.Equal(0, second.Latest);
    }

    [Fact]
    public void ClosingTheOwnerDropsQueuedApplyAndOutstandingRedrawDemand()
    {
        using Owner owner = new();
        using Owner other = new();
        TaskCompletionSource<int> release = new();
        List<int> applied = new();
        using Mutation<int> pending = new(_ => release.Task, applied.Add);
        using Mutation<int> finished = new(_ => Task.FromResult(2), applied.Add);

        owner.Draw(() => { pending.Run(); finished.Run(); });
        Until(() => !finished.IsRunning);
        Assert.Equal(1, Component.PendingOperations);
        owner.Dispose();
        Assert.Equal(0, Component.PendingOperations);
        Assert.Equal(-1f, owner.NextFrameSeconds);
        release.SetResult(1);
        Until(() => !pending.IsRunning);
        other.Draw();
        Assert.Empty(applied);
    }

    [Fact]
    public void CancelDetachesImmediatelyEvenWhenACallbackBlocksAndThrows()
    {
        using Owner owner = new();
        using ManualResetEventSlim registered = new();
        TaskCompletionSource<int> callbackThread = new();
        TaskCompletionSource releaseCallback = new();
        TaskCompletionSource finishWorker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> workerSawCancellation = new();
        using Mutation<int> mutation = new(async token =>
        {
            using CancellationTokenRegistration registration = token.Register(() =>
            {
                callbackThread.SetResult(Environment.CurrentManagedThreadId);
                if (!releaseCallback.Task.Wait(Timeout))
                {
                    throw new TimeoutException();
                }

                throw new InvalidOperationException("failure in abandoned callback");
            });
            registered.Set();
            await finishWorker.Task;
            workerSawCancellation.SetResult(token.WaitHandle.WaitOne(0));
            return 1;
        });

        owner.Draw(mutation.Run);
        Assert.True(registered.Wait(Timeout));
        try
        {
            mutation.Cancel();
            Assert.False(mutation.IsRunning);
            Assert.Equal(0, Component.PendingOperations);
            Assert.Equal(-1f, owner.NextFrameSeconds);
            Assert.NotEqual(Environment.CurrentManagedThreadId, Completed(callbackThread.Task));

            // The old worker can still use its token, but cannot publish or stop the new run.
            owner.Draw(() => mutation.Run(_ => Task.FromResult(2)));
            finishWorker.SetResult();
            Assert.True(Completed(workerSawCancellation.Task));
            Until(() => !mutation.IsRunning);
            Assert.Equal(2, mutation.Latest);
            Assert.Null(mutation.Error);
        }
        finally
        {
            finishWorker.TrySetResult();
            releaseCallback.TrySetResult();
        }
    }

    [Fact]
    public void MutationsPublishTheirKindNameAndLatestResult()
    {
        using Owner owner = new();
        TaskCompletionSource<string> finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using Mutation<string> mutation = new(_ => finish.Task) { Name = "fetch-profile" };
        owner.Draw(mutation.Run);
        finish.SetResult("Ada");
        Until(() => !mutation.IsRunning);

        OperationSnapshot snapshot = Assert.IsType<OperationSnapshot>(SnapshotNamed("fetch-profile"));
        Assert.Equal("Mutation<T>", snapshot.Kind);
        Assert.Equal("Ada", snapshot.Latest);
        Assert.NotNull(snapshot.LastStarted);
        Assert.NotNull(snapshot.LastCompleted);
        Assert.Null(snapshot.LastRestart);

        // Restarting an operation that is not running replaces nothing, so it is not reported as
        // a restart; the next start is just the next start.
        owner.Draw(mutation.Restart);
        Until(() => !mutation.IsRunning);
        Assert.Null(SnapshotNamed("fetch-profile")?.LastRestart);
    }

    [Fact]
    public void ARestartIsRecordedOnlyWhenItSupersedesARun()
    {
        using Owner owner = new();
        TaskCompletionSource<string> blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using Mutation<string> mutation = new(_ => blocked.Task) { Name = "superseding" };
        owner.Draw(mutation.Run);
        Assert.True(mutation.IsRunning);

        owner.Draw(() => mutation.Restart(_ => Task.FromResult("again")));
        Until(() => !mutation.IsRunning);

        Assert.NotNull(SnapshotNamed("superseding")?.LastRestart);
    }

    [Fact]
    public void ACancelIsRecordedOnlyWhenThereWasARunToCancel()
    {
        using Owner owner = new();
        using Mutation idle = new(_ => Task.CompletedTask) { Name = "idle-cancel" };
        owner.Draw(idle.Run);
        Until(() => !idle.IsRunning);

        TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using Mutation running = new(_ => blocked.Task) { Name = "live-cancel" };
        owner.Draw(running.Run);
        owner.Draw(running.Cancel);

        Assert.Null(SnapshotNamed("idle-cancel")?.LastCancel);
        Assert.NotNull(SnapshotNamed("live-cancel")?.LastCancel);
    }

    [Fact]
    public void ASnapshotBelongsToTheWindowThatStartedTheWork()
    {
        using Owner mine = new();
        using Owner theirs = new();
        using Mutation mutation = new(_ => Task.CompletedTask) { Name = "host-scoped" };
        mine.Draw(mutation.Run);
        theirs.Draw();
        Until(() => !mutation.IsRunning);

        Assert.Contains(OperationRegistry.SnapshotFor(mine.Work), snapshot => snapshot.Name == "host-scoped");
        Assert.Empty(OperationRegistry.SnapshotFor(theirs.Work));
        Assert.Empty(OperationRegistry.FormatFor(theirs.Work));
    }

    [Fact]
    public void AnUnnamedOperationKeepsItsGeneratedIdWhenTheNameIsCleared()
    {
        using Owner owner = new();
        using Mutation mutation = new(_ => Task.CompletedTask);
        owner.Draw(mutation.Run);
        Until(() => !mutation.IsRunning);

        string generated = Assert.Single(OperationRegistry.SnapshotFor(owner.Work)).Name;
        Assert.StartsWith("Mutation-", generated, StringComparison.Ordinal);

        mutation.Name = "named";
        Assert.Equal("named", Assert.Single(OperationRegistry.SnapshotFor(owner.Work)).Name);

        // Null is the documented way back to the generated id, not a name that stays behind.
        mutation.Name = null;
        Assert.Equal(generated, Assert.Single(OperationRegistry.SnapshotFor(owner.Work)).Name);
    }

    [Fact]
    public void AVoidMutationAlsoPublishesItsKindAndName()
    {
        using Owner owner = new();
        using Mutation mutation = new(_ => Task.CompletedTask) { Name = "cleanup-cache" };
        owner.Draw(mutation.Run);
        Until(() => !mutation.IsRunning);

        OperationSnapshot snapshot = Assert.IsType<OperationSnapshot>(SnapshotNamed("cleanup-cache"));
        Assert.Equal("Mutation", snapshot.Kind);
        Assert.Null(snapshot.Latest);
    }

    [Fact]
    public void AnOperationSnapshotEscapesItsTextAndNamesEveryTimestamp()
    {
        DateTimeOffset at = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        OperationSnapshot snapshot = new(
            "2", "Mutation", "a\n\"b\"", true,
            new InvalidOperationException("bad\n\"thing\""), "latest\nline",
            at, null, null, null);

        string text = snapshot.Format();
        Assert.Contains("\\n", text, StringComparison.Ordinal);
        Assert.Contains("\\\"b\\\"", text, StringComparison.Ordinal);
        Assert.Contains("lastStarted=2026-01-02T03:04:05.0000000+00:00", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DisposeDropsAQueuedApplyAndPreventsFutureStarts()
    {
        using Owner owner = new();
        int applied = 0;
        using Mutation<int> mutation = new(_ => Task.FromResult(1), value => applied = value);
        owner.Draw(mutation.Run);
        Until(() => !mutation.IsRunning);
        mutation.Dispose();
        owner.Draw(mutation.Run);
        Assert.Equal(0, applied);
        Assert.Equal(0, mutation.Latest);
        Assert.False(mutation.IsRunning);
    }

    [Fact]
    public void AWorkerFailureIsReadableWithoutADrainAndANewRunClearsIt()
    {
        using Owner owner = new();
        TaskCompletionSource release = new();
        using Mutation mutation = new(_ => throw new InvalidOperationException("worker failed"));
        owner.Draw(mutation.Run);
        Until(() => !mutation.IsRunning);
        Assert.Equal("worker failed", mutation.Error?.Message);
        owner.Draw(() => mutation.Run(_ => release.Task));
        Assert.Null(mutation.Error);
        release.SetResult();
        Until(() => !mutation.IsRunning);
        Assert.Null(mutation.Error);
    }

    [Fact]
    public void IndependentlyCancelledTasksAreNotFailuresForEitherKindOfWork()
    {
        using Owner owner = new();
        using Mutation<int> mutation = new(_ => Task.FromCanceled<int>(new CancellationToken(true)));
        using Progressive<Snapshot> progressive = new((_, _) => Task.FromCanceled(new CancellationToken(true)));
        owner.Draw(() => { mutation.Run(); progressive.Run(); });
        Until(() => !mutation.IsRunning && !progressive.IsRunning);
        Assert.Null(mutation.Error);
        Assert.Null(progressive.Error);
        Assert.Equal(0, Component.PendingOperations);
    }

    [Fact]
    public void ProgressiveKeepsOnlyTheLatestSnapshotAndIgnoresReportsAfterTheRun()
    {
        using Owner owner = new();
        TaskCompletionSource<Action<Snapshot>> connected = new();
        TaskCompletionSource stop = new();
        using Progressive<Snapshot> progressive = new()
        { FrameRate = 5 };
        owner.Draw(() => progressive.Run((_, publish) =>
        {
            connected.SetResult(publish);
            return stop.Task;
        }, initial: new Snapshot(0)));
        Assert.Equal(0, progressive.Latest?.Value);
        Assert.InRange(owner.NextFrameSeconds, 0.19f, 0.21f);
        Action<Snapshot> report = Completed(connected.Task);
        report(new Snapshot(1));
        report(new Snapshot(2));
        Assert.Equal(2, progressive.Latest?.Value);
        Assert.True(progressive.IsRunning);

        stop.SetResult();
        Until(() => !progressive.IsRunning);
        Assert.Equal(0f, owner.NextFrameSeconds);
        report(new Snapshot(3));
        Assert.Equal(2, progressive.Latest?.Value);
        owner.Draw();
        Assert.Equal(-1f, owner.NextFrameSeconds);
    }

    [Fact]
    public void RestartDropsTheOldProducerImmediatelyAndRunDoesNotStartAnotherWhileActive()
    {
        using Owner owner = new();
        TaskCompletionSource<Action<Snapshot>> first = new();
        TaskCompletionSource releaseFirst = new();
        TaskCompletionSource<Action<Snapshot>> second = new();
        TaskCompletionSource releaseSecond = new();
        using Progressive<Snapshot> progressive = new((_, publish) =>
        {
            first.SetResult(publish);
            return releaseFirst.Task;
        })
        { FrameRate = 5 };

        owner.Draw(progressive.Run);
        Action<Snapshot> publishFirst = Completed(first.Task);
        owner.Draw(() => progressive.Restart((_, publish) =>
        {
            second.SetResult(publish);
            return releaseSecond.Task;
        }));
        Action<Snapshot> publishSecond = Completed(second.Task);
        owner.Draw(() => progressive.Run((_, _) => throw new InvalidOperationException("should not run")));
        Assert.InRange(owner.NextFrameSeconds, 0.19f, 0.21f);
        Assert.Equal(1, Component.PendingOperations);
        publishFirst(new Snapshot(1));
        Assert.Null(progressive.Latest);
        releaseFirst.SetException(new InvalidOperationException("old producer"));
        publishSecond(new Snapshot(2));
        releaseSecond.SetResult();
        Until(() => !progressive.IsRunning);
        Assert.Equal(2, progressive.Latest?.Value);
        Assert.Null(progressive.Error);
        progressive.Cancel();
        Assert.Null(progressive.Latest);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void AnInvalidFrameRateIsRejected(float rate) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Progressive<Snapshot> { FrameRate = rate });

    // The test must stay on one frame thread; the task is signalled independently by the worker.
    private static T Completed<T>(Task<T> task)
    {
        Until(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private static OperationSnapshot? SnapshotNamed(string name)
    {
        foreach (OperationSnapshot operation in OperationRegistry.Snapshot())
        {
            if (operation.Name == name)
            {
                return operation;
            }
        }

        return null;
    }

    private static void Until(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, Timeout));
}
