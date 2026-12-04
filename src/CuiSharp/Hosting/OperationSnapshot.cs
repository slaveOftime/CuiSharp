namespace CuiSharp.Hosting;

/// <summary>A point-in-time view of one background <see cref="Mutation"/>, <see cref="Mutation{T}"/> or <see cref="Progressive{T}"/>.</summary>
public sealed record OperationSnapshot(
    string Id,
    string Kind,
    string Name,
    bool IsRunning,
    Exception? Error,
    string? Latest,
    DateTimeOffset? LastStarted,
    DateTimeOffset? LastCompleted,
    DateTimeOffset? LastRestart,
    DateTimeOffset? LastCancel)
{
    /// <summary>A compact human-readable line for <c>dotnet cui ops</c>.</summary>
    public string Format()
    {
        string status = IsRunning ? "running" : "idle";
        string error = Error is null ? "" : $" error=\"{Escape(Error.GetType().Name + ": " + Error.Message)}\"";
        string latest = Latest is null ? "" : $" latest=\"{Escape(Latest)}\"";
        return $"{Id} {Kind} \"{Escape(Name)}\" {status}{error}{latest}"
            + $" lastStarted={LastStarted?.ToString("O") ?? "-"}"
            + $" lastRestart={LastRestart?.ToString("O") ?? "-"}"
            + $" lastCancel={LastCancel?.ToString("O") ?? "-"}"
            + $" lastCompleted={LastCompleted?.ToString("O") ?? "-"}";
    }

    private static string Escape(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal);
}

/// <summary>Registry of live background operations in this process.</summary>
/// <remarks>
/// The registry is process-wide because an operation belongs to the code that started it, not to
/// the code that asks about it. Every question a tool asks, though, is about <em>one</em> app: a
/// window or a surface owns the work it started, so the host-scoped overloads answer for that app
/// and leave a second one in the same process — a parallel test, another surface — out of it.
/// </remarks>
public static class OperationRegistry
{
    // Weak on purpose: an operation that its owner forgot to dispose must not be kept alive
    // (and keep reporting) by the diagnostics registry alone.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, WeakReference<OperationState>> Live = new();

    /// <summary>Snapshots currently registered operations. Cancellation/superseded runs are not errors.</summary>
    public static IReadOnlyList<OperationSnapshot> Snapshot() => Collect(null);

    /// <summary>The operations one window or surface started, oldest first; empty when it started none.</summary>
    internal static IReadOnlyList<OperationSnapshot> SnapshotFor(IFrameWork? owner) =>
        owner is null ? [] : Collect(operation => operation.IsOwnedBy(owner));

    /// <summary>Formatted snapshot for CLI output.</summary>
    public static string Format() => Render(Collect(null));

    /// <summary>The same lines for the operations one window or surface started.</summary>
    internal static string FormatFor(IFrameWork? owner) => Render(SnapshotFor(owner));

    /// <summary>Formatted snapshots of operations that failed, for <c>faults --operations</c>.</summary>
    public static string FormatFailures() => Render(Failures(Collect(null)));

    /// <summary>The failed operations one window or surface started, and nothing else.</summary>
    internal static string FormatFailuresFor(IFrameWork? owner) => Render(Failures(SnapshotFor(owner)));

    private static List<OperationSnapshot> Collect(Func<OperationState, bool>? filter)
    {
        List<OperationSnapshot> snapshots = new(Live.Count);
        List<long> collected = [];
        foreach (KeyValuePair<long, WeakReference<OperationState>> pair in Live)
        {
            if (!pair.Value.TryGetTarget(out OperationState? operation))
            {
                collected.Add(pair.Key);
                continue;
            }

            if (filter is null || filter(operation))
            {
                snapshots.Add(operation.Snapshot());
            }
        }

        for (int i = 0; i < collected.Count; i++)
        {
            Live.TryRemove(collected[i], out _);
        }

        snapshots.Sort(static (a, b) => CompareIds(a.Id, b.Id));
        return snapshots;
    }

    private static List<OperationSnapshot> Failures(IReadOnlyList<OperationSnapshot> operations)
    {
        List<OperationSnapshot> failed = [];
        for (int i = 0; i < operations.Count; i++)
        {
            if (operations[i].Error is not null)
            {
                failed.Add(operations[i]);
            }
        }

        return failed;
    }

    private static string Render(IReadOnlyList<OperationSnapshot> operations)
    {
        if (operations.Count == 0)
        {
            return "";
        }

        string[] lines = new string[operations.Count];
        for (int i = 0; i < operations.Count; i++)
        {
            lines[i] = operations[i].Format();
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static int CompareIds(string left, string right) =>
        long.TryParse(left, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long a)
        && long.TryParse(right, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long b)
            ? a.CompareTo(b)
            : string.CompareOrdinal(left, right);

    internal static void Register(long id, OperationState operation) =>
        Live[id] = new WeakReference<OperationState>(operation);

    internal static void Unregister(long id) => Live.TryRemove(id, out _);
}
