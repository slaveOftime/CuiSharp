// Hand-written, not generated: the Save-style picker with the overwrite prompt left off. CUI's
// Windows Save always passes OFN_OVERWRITEPROMPT, and an app that names a file it is about to
// *read* — a board, a project, a settings file — must not be asked to replace it. Native behaviour
// belongs upstream (D2), so the same comdlg32 dialog CUI reaches is asked for here with the flags
// an open-or-create picker needs (D13).
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CuiSharp.Interop;

[SupportedOSPlatform("windows")]
internal static unsafe partial class SavePathDialog
{
    // comdlg32's OPENFILENAMEW flags, written out: the binding ships no constants for them and they
    // are not part of CUI's surface.
    internal const uint OverwritePrompt = 0x00000002;
    internal const uint NoChangeDir = 0x00000008;
    internal const uint FileMustExist = 0x00001000;
    internal const uint Explorer = 0x00080000;
    internal const uint NoTestFileCreate = 0x04000000;

    // PATH_MAX on Linux and far more than a Windows path: one buffer for both, as the provider does.
    private const int PathCapacity = 4096;

    private const string DefaultTitle = "Open or create";

    /// <summary>
    /// What the dialog is built with: Explorer's own picker, the current directory left alone, and
    /// no file created to test the name. `OFN_OVERWRITEPROMPT` and `OFN_FILEMUSTEXIST` are the two
    /// this kind exists without — one asks to replace an existing file, the other refuses a new one.
    /// </summary>
    internal const uint Flags = Explorer | NoChangeDir | NoTestFileCreate;

    /// <summary>
    /// The size comdlg32 validates its own struct against. A field added or lost here changes it,
    /// and libclang cannot pin this struct because it is not CUI's.
    /// </summary>
    internal static int StructSize => sizeof(OpenFileNameW);

    /// <summary>
    /// Shows the dialog and returns the path the user named, or null when they cancelled. Modal and
    /// blocking, so this is called from a click in a frame and nowhere else.
    /// </summary>
    internal static string? Pick(nint owner, in FileDialogOpts options)
    {
        string filter = FilterList(options.FilterName, options.Filter);
        string title = string.IsNullOrEmpty(options.Title) ? DefaultTitle : options.Title;
        char* path = stackalloc char[PathCapacity];
        char* filterText = stackalloc char[filter.Length + 1];
        char* titleText = stackalloc char[title.Length + 1];
        Copy(path, PathCapacity, options.DefaultName);
        Copy(filterText, filter.Length + 1, filter);
        Copy(titleText, title.Length + 1, title);

        OpenFileNameW dialog = default;
        dialog.StructSize = (uint)sizeof(OpenFileNameW);
        dialog.Owner = owner;
        dialog.Filter = (nint)filterText;
        dialog.FilterIndex = 1;
        dialog.File = (nint)path;
        dialog.MaxFile = PathCapacity;
        dialog.Title = (nint)titleText;
        dialog.Flags = Flags;

        // False is both a cancel and a failure, exactly as CUI reports it: the dialog's own extended
        // error is a legacy code that says less than the result the provider already has.
        return GetSaveFileName(ref dialog) == 0 ? null : Marshal.PtrToStringUni((nint)path);
    }

    /// <summary>
    /// The filter list comdlg32 reads: a label and its wildcards, each null-terminated, the list
    /// closed by another null. <paramref name="filter"/> is CUI's spelling — extensions separated by
    /// ';' — so "json" becomes "*.json" and "json;yaml" two patterns, with "All files" always last.
    /// </summary>
    internal static string FilterList(string? filterName, string? filter)
    {
        const string All = "All files\0*.*\0";

        if (string.IsNullOrEmpty(filter))
        {
            return All + "\0";
        }

        System.Text.StringBuilder text = new();
        text.Append(string.IsNullOrEmpty(filterName) ? "Files" : filterName).Append('\0');
        string[] extensions = filter.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < extensions.Length; i++)
        {
            if (i > 0)
            {
                text.Append(';');
            }

            text.Append("*.").Append(extensions[i]);
        }

        return text.Append('\0').Append(All).Append('\0').ToString();
    }

    /// <summary>Copies <paramref name="text"/> into a null-terminated buffer, truncating to fit.</summary>
    private static void Copy(char* destination, int capacity, string? text)
    {
        int length = string.IsNullOrEmpty(text) ? 0 : Math.Min(text.Length, capacity - 1);
        if (length > 0)
        {
            text.AsSpan(0, length).CopyTo(new Span<char>(destination, length));
        }

        destination[length] = '\0';
    }

    /// <summary>OPENFILENAMEW. Every pointer is a raw address, so the struct is blittable (D7).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct OpenFileNameW
    {
        public uint StructSize;
        public nint Owner;
        public nint Instance;
        public nint Filter;
        public nint CustomFilter;
        public uint MaxCustomFilter;
        public uint FilterIndex;
        public nint File;
        public uint MaxFile;
        public nint FileTitle;
        public uint MaxFileTitle;
        public nint InitialDir;
        public nint Title;
        public uint Flags;
        public ushort FileOffset;
        public ushort FileExtension;
        public nint DefaultExtension;
        public nint CustomData;
        public nint Hook;
        public nint TemplateName;
        public nint Reserved;
        public uint Reserved2;
        public uint FlagsEx;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW")]
    private static partial int GetSaveFileName(ref OpenFileNameW dialog);
}
