using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(CuiSharp.Hosting.HotReloadWake))]

namespace CuiSharp.Hosting;

/// <summary>Wakes every owned window after a runtime hot-reload notification, without polling.</summary>
internal static class HotReloadWake
{
    private static readonly Lock Gate = new();
    private static readonly List<NativeAppWake> Windows = [];
    private static long _reloads;

    internal static long Reloads => Interlocked.Read(ref _reloads);

    /// <summary>An immediate-mode UI has no cached tree to invalidate.</summary>
    public static void ClearCache(Type[]? updatedTypes) { }

    /// <summary>Called on the delta thread; only the native thread-safe wake crosses that boundary.</summary>
    public static void UpdateApplication(Type[]? updatedTypes) => Notify();

    internal static bool Notify()
    {
        Interlocked.Increment(ref _reloads);
        return Wake();
    }

    internal static bool Wake()
    {
        lock (Gate)
        {
            bool posted = false;
            foreach (NativeAppWake window in Windows)
            {
                posted |= window.Wake();
            }

            return posted;
        }
    }

    internal static void Attach(NativeAppWake wake)
    {
        lock (Gate)
        {
            Windows.Add(wake);
        }
    }

    internal static void Detach(NativeAppWake wake)
    {
        lock (Gate)
        {
            // Identity is the registration, not value equality. List.Remove would root a
            // reference-type equality comparer and its metadata machinery in every AOT app.
            for (int i = 0; i < Windows.Count; i++)
            {
                if (ReferenceEquals(Windows[i], wake))
                {
                    Windows.RemoveAt(i);
                    break;
                }
            }
        }
    }
}
