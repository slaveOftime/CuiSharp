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

        if (window.NativeWindow == 0)
        {
            return FilePickResult.Failed("there is no window yet");
        }

        // A folder is the one choice CUI answers on Windows with the legacy SHBrowseForFolderW tree,
        // so the shell's own folder picker is opened instead: the same question, asked by the dialog
        // Explorer uses. Files and save paths stay with CUI, which asks the same shell dialogs.
        if (OperatingSystem.IsWindows() && options.Kind == FileDialogKind.Folder)
        {
            try
            {
                string? folder = Interop.ShellFolderDialog.Pick(window.NativeWindow, options.Title);
                return folder is null ? FilePickResult.CancelledResult : FilePickResult.Chosen(folder);
            }
            catch (System.Runtime.InteropServices.ExternalException error)
            {
                return FilePickResult.Failed(error.Message);
            }
        }

        // OpenOrCreate may name a file that does not exist yet and must not ask to replace one that
        // does, and CUI's Save is the opposite on both counts: Windows is asked for the same dialog
        // with the prompt left off, and a platform whose Save cannot drop it falls back to Save.
        if (OperatingSystem.IsWindows() && options.Kind == FileDialogKind.OpenOrCreate)
        {
            string? named = Interop.SavePathDialog.Pick(window.NativeWindow, in options);
            return named is null ? FilePickResult.CancelledResult : FilePickResult.Chosen(named);
        }

        FileDialogOpts chosen = options;
        chosen.Kind = NativeKind(options.Kind);

        // PATH_MAX on Linux, and Windows paths are far shorter: one buffer for both.
        const int Capacity = 4096;
        byte[] buffer = new byte[Capacity];
        NativeFileDialogOpts native = chosen.ToNative();
        try
        {
            unsafe
            {
                fixed (byte* p = buffer)
                {
                    if (Native.AppFileDialog(window.App, in native, (nint)p, Capacity) == 0)
                    {
                        return FilePickResult.CancelledResult;
                    }

                    int length = 0;
                    while (length < Capacity && p[length] != 0)
                    {
                        length++;
                    }

                    return FilePickResult.Chosen(System.Text.Encoding.UTF8.GetString(buffer, 0, length));
                }
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw CuiSharpNativeException.From(error);
        }
        finally
        {
            // The strings were marshalled into the frame arena; nothing to free, but the buffer
            // exists so the native side has somewhere to write.
        }
    }
}
