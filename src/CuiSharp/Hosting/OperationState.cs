namespace CuiSharp.Hosting;

/// <summary>The shared run lifecycle of a mutation and a progressive operation.</summary>
internal sealed class OperationState
{
    private static long _nextId;
    private readonly long _id = System.Threading.Interlocked.Increment(ref _nextId);
    internal readonly Lock Gate = new();
    private FrameDispatcher? _owner;
    private Thread? _ownerThread;
    private volatile Run? _current;
    private volatile Exception? _error;
    private bool _disposed;
    private object? _latest;
    private DateTimeOffset? _lastStarted;
    private DateTimeOffset? _lastCompleted;
    private DateTimeOffset? _lastRestart;
    private DateTimeOffset? _lastCancel;

    private string _name;

    internal string Kind { get; }

    internal string Name
    {
        get
        {
            lock (Gate)
            {
                return _name;
            }
        }
    }

    internal OperationState(string kind = "Operation", string? name = null)
    {
        Kind = kind;
        _name = name ?? GeneratedName;
        OperationRegistry.Register(_id, this);
    }

    /// <summary>The name <c>dotnet cui ops</c> shows for an operation the app never named.</summary>
    private string GeneratedName => Kind + "-" + _id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The window or surface that first started a run, or null before the first one.</summary>
    internal bool IsOwnedBy(IFrameWork owner)
    {
        lock (Gate)
        {
            return ReferenceEquals(_owner, owner);
        }
    }

    internal bool IsRunning => _current is { Running: true };
    internal Exception? Error => _error;

    internal bool CanStart(bool replace)
    {
        CheckThread();
        return !_disposed && (replace || !IsRunning);
    }

    internal void SetName(string? name)
    {
        lock (Gate)
        {
            // Null gives the operation its generated id back, which is what the property says it
            // does: an app that clears a name should read the same shape it never set one in.
            _name = string.IsNullOrWhiteSpace(name) ? GeneratedName : name;
        }
    }

    internal void SetLatest(object? value)
    {
        lock (Gate)
        {
            _latest = value;
        }
    }

    internal OperationSnapshot Snapshot()
    {
        string name;
        bool running;
        Exception? error;
        object? latest;
        DateTimeOffset? lastStarted;
        DateTimeOffset? lastCompleted;
        DateTimeOffset? lastRestart;
        DateTimeOffset? lastCancel;
        lock (Gate)
        {
            name = _name;
            running = IsRunning;
            error = _error;
            latest = _latest;
            lastStarted = _lastStarted;
            lastCompleted = _lastCompleted;
            lastRestart = _lastRestart;
            lastCancel = _lastCancel;
        }

        // User ToString runs outside the gate: it may be slow, and it must never call back
        // into this operation while a frame thread is waiting for the same lock.
        string? latestText = latest?.ToString();
        return new OperationSnapshot(
            _id.ToString(System.Globalization.CultureInfo.InvariantCulture), Kind, name, running, error,
            latestText, lastStarted, lastCompleted, lastRestart, lastCancel);
    }

    internal void Start(Func<Run, Task> work, float seconds = 0f, Action? reset = null, Action? onSuccess = null, bool restart = false)
    {
        Run run = Begin(seconds, reset, restart);
        // Always enter Execute, even if the caller cancels before the pool gets here: it
        // owns disposal of the source. Calling the delegate here instead would also run its
        // synchronous prefix inside Draw.
        _ = Task.Run(() => Execute(run, work, onSuccess));
    }

    internal void Start<T>(Func<CancellationToken, Task<T>> work, Action<T> store, Action<T>? apply, bool restart = false)
    {
        Run run = Begin(seconds: 0f, reset: null, restart);
        _ = Task.Run(() => Execute(run, work, store, apply));
    }

    private Run Begin(float seconds, Action? reset, bool restart)
    {
        FrameDispatcher owner = FrameDispatcher.ForCurrentFrame();
        if (_owner is not null && _owner != owner)
        {
            throw new InvalidOperationException("A background operation belongs to the window or surface that first started it.");
        }

        _ownerThread = Thread.CurrentThread;
        Run run = new(owner);
        lock (Gate)
        {
            // A restart only counts as one when it really superseded a run; restarting an idle
            // operation is just another start.
            bool superseded = _current is { Running: true };
            _owner = owner;
            Abandon();
            _error = null;
            reset?.Invoke();
            owner.Start(run, seconds);
            _current = run;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            _lastStarted = now;
            if (restart && superseded)
            {
                _lastRestart = now;
            }
        }

        return run;
    }

    internal void Stop(Action? reset = null, bool dispose = false)
    {
        if (_disposed)
        {
            return;
        }

        CheckThread();
        lock (Gate)
        {
            // Cancel is reported for the run it actually stopped: disposing an operation that had
            // already finished cancels nothing, and the snapshot must not claim it did.
            bool cancelled = _current is { Running: true };
            Abandon();
            reset?.Invoke();
            _error = null;
            _disposed = dispose;
            if (cancelled)
            {
                _lastCancel = DateTimeOffset.UtcNow;
            }

            if (dispose)
            {
                OperationRegistry.Unregister(_id);
            }
        }
    }

    internal void Publish<T>(Run run, T value, Action<T> store)
    {
        lock (Gate)
        {
            if (_current != run || !run.Running)
            {
                return;
            }

            store(value);
        }
    }

    private void Apply(Run run, Action apply)
    {
        // Run/Restart/Cancel/Dispose are confined to this same frame thread. The worker
        // cannot retire this run between that check and the callback.
        if (_current != run)
        {
            return;
        }

        try
        {
            apply();
        }
        catch (Exception error)
        {
            if (_current == run)
            {
                _error = error;
            }

            UiFrameState.Drawing?.Faults?.Add(error);
        }
    }

    // With Gate held. Drop the run immediately; invoking cancellation callbacks is not UI work.
    private void Abandon()
    {
        if (_current is { Running: true } run)
        {
            run.Running = false;
            run.Owner.Abandon(run);
            run.Cancellation = run.Source.CancelAsync();
        }

        _current = null;
    }

    private async Task Execute(Run run, Func<Run, Task> work, Action? onSuccess)
    {
        bool succeeded = false;
        Exception? error = null;
        try
        {
            run.Token.ThrowIfCancellationRequested();
            await work(run).ConfigureAwait(false);
            succeeded = true;
        }
        catch (OperationCanceledException)
        {
            // A cancelled or superseded run is not a failed run, regardless of who cancelled it.
        }
        catch (Exception failure)
        {
            error = failure;
        }

        await Finish(run, error, commit: null, succeeded ? onSuccess : null).ConfigureAwait(false);
    }

    private async Task Execute<T>(Run run, Func<CancellationToken, Task<T>> work, Action<T> store, Action<T>? apply)
    {
        T? value = default;
        bool succeeded = false;
        Exception? error = null;
        try
        {
            run.Token.ThrowIfCancellationRequested();
            value = await work(run.Token).ConfigureAwait(false);
            succeeded = true;
        }
        catch (OperationCanceledException)
        {
            // A cancelled or superseded run is not a failed run, regardless of who cancelled it.
        }
        catch (Exception failure)
        {
            error = failure;
        }

        Action? commit = succeeded ? () => store(value!) : null;
        Action? onComplete = succeeded && apply is not null ? () => apply(value!) : null;
        await Finish(run, error, commit, onComplete).ConfigureAwait(false);
    }

    private async Task Finish(Run run, Exception? error, Action? commit, Action? apply)
    {
        Task? cancellation;
        lock (Gate)
        {
            if (_current == run)
            {
                commit?.Invoke();
                _error = error;
                _lastCompleted = DateTimeOffset.UtcNow;
                run.Owner.Complete(run, apply is null ? null : () => Apply(run, apply));
            }

            cancellation = run.Cancellation;
        }

        try
        {
            if (cancellation is not null)
            {
                await cancellation.ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Observe exceptions from user cancellation callbacks without reporting them as
            // the outcome of a run the caller has already abandoned.
        }
        finally
        {
            run.Source.Dispose();
        }
    }

    private void CheckThread()
    {
        if (_ownerThread is not null && _ownerThread != Thread.CurrentThread)
        {
            throw new InvalidOperationException("Control a background operation on the thread that started it.");
        }
    }

    internal sealed class Run(FrameDispatcher owner)
    {
        internal readonly CancellationTokenSource Source = new();
        internal readonly FrameDispatcher Owner = owner;
        internal CancellationToken Token => Source.Token;
        internal volatile bool Running = true;
        internal Task? Cancellation;
    }
}
