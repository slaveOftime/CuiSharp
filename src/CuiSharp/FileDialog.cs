using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>
/// Picks a file, a folder or a save path with the OS's own dialog, and returns what happened
/// instead of a bool and an empty string.
/// <para>
/// Native dialogs are modal and blocking on every platform, so call this from a button's click in a
/// frame, never from work that has to keep drawing. The default implementation asks the OS — CUI's
/// dialogs for a file or a save path, the shell's own picker for a folder, and on Windows comdlg32
/// itself for <see cref="FileDialogKind.OpenOrCreate"/> — and a test replaces it, so a picker flow
/// can be exercised without a display or a dialog.
/// </para>
/// <para>
/// <see cref="FileDialogKind.OpenOrCreate"/> names a path that may not exist yet without asking to
/// replace one that does, which is the picker for a file the app goes on to read. That holds on
/// Windows and macOS; where the platform's save dialog always asks (zenity's
/// <c>--confirm-overwrite</c> on Linux), it falls back to <see cref="FileDialogKind.Save"/> and the
/// prompt is the cost.
/// </para>
/// </summary>
public interface IFileDialogProvider
{
    /// <summary>Shows the dialog and returns the choice, or a cancelled result.</summary>
    FilePickResult Pick(CuiWindow window, FileDialogOpts options);
}

/// <summary>What a picker did: a path, a cancel, or a failure with a reason worth printing.</summary>
public sealed record FilePickResult
{
    private FilePickResult(bool picked, string path, string? error)
    {
        Picked = picked;
        Path = path;
        Error = error;
    }

    /// <summary>True when the user chose something.</summary>
    public bool Picked { get; }

    /// <summary>The chosen path, or an empty string.</summary>
    public string Path { get; }

    /// <summary>Cancelled, or the dialog failed before the user could choose.</summary>
    public bool Cancelled => !Picked;

    /// <summary>Why the dialog failed, or null. A cancel is not a failure.</summary>
    public string? Error { get; }

    /// <summary>The user chose <paramref name="path"/>.</summary>
    public static FilePickResult Chosen(string path) => new(path.Length > 0, path, null);

    /// <summary>The user closed the dialog without choosing.</summary>
    public static FilePickResult CancelledResult { get; } = new(false, "", null);

    /// <summary>The dialog could not be shown.</summary>
    public static FilePickResult Failed(string error) => new(false, "", error);

    /// <inheritdoc />
    public override string ToString() => Picked ? Path : Error is null ? "cancelled" : "failed: " + Error;
}

/// <summary>The OS dialog. This is what an app gets unless it supplies its own.</summary>
public sealed class NativeFileDialogProvider : IFileDialogProvider
{
    /// <summary>Shares the one implementation, which holds no state.</summary>
    public static NativeFileDialogProvider Instance { get; } = new();

    /// <summary>
    /// The CUI dialog a kind is asked for. <see cref="FileDialogKind.OpenOrCreate"/> is the binding's
    /// own value, not CUI's, and native reads every kind that is not <c>CUI_FILE_SAVE</c> as Open — so
    /// it may never be forwarded raw. Where the platform dialog cannot drop the replace prompt, the
    /// closest thing CUI has is Save: a path may be named, and the prompt is the documented cost.
    /// </summary>
    internal static FileDialogKind NativeKind(FileDialogKind kind) =>
        kind == FileDialogKind.OpenOrCreate ? FileDialogKind.Save : kind;

    /// <inheritdoc />
    public FilePickResult Pick(CuiWindow window, FileDialogOpts options)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!window.IsOnWindowThread)
        {
            return FilePickResult.Failed("the file dialog must be called on the window thread");
        }

        try
        {
            // CUI's dialog can use the current app on backends where we don't recover a native
            // app pointer. Only the Windows shell paths below need an actual window handle.
            if (!window.IsAlive || Native.AppUi(window.App) == 0)
            {
                return FilePickResult.Failed("there is no window");
            }

            if (OperatingSystem.IsWindows() && options.Kind is FileDialogKind.Folder or FileDialogKind.OpenOrCreate)
            {
                nint hwnd = window.NativeWindow;
                if (hwnd == 0)
                {
                    return FilePickResult.Failed("there is no native window for the dialog");
                }

                string? path = options.Kind == FileDialogKind.Folder
                    ? ShellFolderDialog.Pick(hwnd, options.Title)
                    : SavePathDialog.Pick(hwnd, in options);
                return path is null ? FilePickResult.CancelledResult : FilePickResult.Chosen(path);
            }

            // CUI reports false for both cancellation and missing helpers. Check the one failure
            // we can distinguish before showing anything. If PATH is unset, let the shell decide
            // its default search path rather than guessing at it.
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("PATH") is { } searchPath &&
                LinuxFileDialog.FindHelper(searchPath) is null)
            {
                return FilePickResult.Failed("install zenity or kdialog and make it available on PATH to open file dialogs");
            }

            options.Kind = NativeKind(options.Kind);
            return PickWithCui(window.App, in options);
        }
        catch (System.Runtime.InteropServices.COMException error)
        {
            return FilePickResult.Failed(error.Message);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw CuiSharpNativeException.From(error);
        }
    }

    private static unsafe FilePickResult PickWithCui(nint app, in FileDialogOpts options)
    {
        // CUI's platform dialog writes a null-terminated UTF-8 path.
        Span<byte> buffer = stackalloc byte[4096];
        NativeFileDialogOpts native = options.ToNative();
        fixed (byte* path = buffer)
        {
            if (Native.AppFileDialog(app, in native, (nint)path, (nuint)buffer.Length) == 0)
            {
                return FilePickResult.CancelledResult;
            }
        }

        int length = buffer.IndexOf((byte)0);
        return length > 0
            ? FilePickResult.Chosen(System.Text.Encoding.UTF8.GetString(buffer[..length]))
            : FilePickResult.Failed("the dialog returned an invalid path");
    }
}
