using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CuiSharp.Interop;

[SupportedOSPlatform("linux")]
internal static partial class LinuxFileDialog
{
    /// <summary>Matches CUI's helper order, without starting a shell or running the programs.</summary>
    internal static string? FindHelper(string searchPath)
    {
        string[] directories = searchPath.Split(Path.PathSeparator);
        foreach (string name in (string[])["zenity", "kdialog"])
        {
            foreach (string directory in directories)
            {
                // An empty PATH entry means the current directory.
                string candidate = Path.Combine(directory, name);
                if (File.Exists(candidate) && Access(candidate, 1 /* X_OK */) == 0)
                {
                    return name;
                }
            }
        }

        return null;
    }

    [LibraryImport("libc", EntryPoint = "euidaccess", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string path, int mode);
}
