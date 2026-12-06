// Hand-written, not generated: the shell's own folder picker. CUI reaches the platform dialog
// through cui_app_file_dialog, and its Windows folder case is the legacy SHBrowseForFolderW tree;
// the dialog Explorer itself opens is IFileOpenDialog with FOS_PICKFOLDERS, reached here instead.
// Every COM call goes through the interface's vtable as a function pointer, because the interop
// metadata that [ComImport] would need is exactly what NativeAOT cannot trim.
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CuiSharp.Interop;

[SupportedOSPlatform("windows")]
internal static unsafe partial class ShellFolderDialog
{
    private const int HrCancelled = unchecked((int)0x800704C7);

    private const uint CoinitApartmentThreaded = 0x2;
    private const uint ClsctxInprocServer = 0x1;

    // FOS_PICKFOLDERS picks a folder instead of a file; the other three are what the folder dialog
    // needs to behave like a folder dialog rather than a file dialog that returns directories.
    private const uint FosNoChangeDir = 0x00000008;
    private const uint FosPickFolders = 0x00000020;
    private const uint FosForceFileSystem = 0x00000040;
    private const uint FosPathMustExist = 0x00000800;

    // SIGDN_FILESYSPATH: the result as a path this process can open, not a shell identity.
    private const uint SigdnFileSysPath = 0x80058000;

    private static readonly Guid ClsidFileOpenDialog = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    private static readonly Guid IidFileDialog = new("42F85136-DB7E-439C-85F1-E4075D135FC8");

    // IFileDialog's vtable, after the three IUnknown slots: Show is IModalWindow's single method,
    // then SetFileTypes, SetFileTypeIndex, GetFileTypeIndex, Advise, Unadvise, SetOptions, GetOptions
    // and onwards to SetTitle and, at the end of its own block, GetResult.
    private const int ShowSlot = 3;
    private const int SetOptionsSlot = 9;
    private const int GetOptionsSlot = 10;
    private const int SetTitleSlot = 17;
    private const int GetResultSlot = 20;

    // IShellItem, after the same three: BindToHandler, GetParent, GetDisplayName.
    private const int GetDisplayNameSlot = 5;

    private const int ReleaseSlot = 2;

    /// <summary>Shows a modal folder picker. Call on the thread that owns <paramref name="window"/>.</summary>
    internal static string? Pick(nint window, string? title)
    {
        // The shell must not own the frame HWND: it would send synchronous messages to the
        // thread waiting for Show. Keep the app modal by disabling it here instead. Even an STA
        // caller uses the worker so the shell does not run its full modal loop inside a frame.
        bool restoreEnabled = IsWindowEnabled(window) != 0;
        bool restoreActive = restoreEnabled && Win32.GetActiveWindow() == window;
        if (restoreEnabled)
        {
            _ = EnableWindow(window, 0);
        }

        try
        {
            return RunSta(() => Show(title));
        }
        finally
        {
            if (restoreEnabled && Win32.IsWindow(window) != 0)
            {
                _ = EnableWindow(window, 1);
                if (restoreActive)
                {
                    _ = SetActiveWindow(window);
                }
            }
        }
    }

    /// <summary>
    /// The options the dialog is built with, read back from the live object. A cancel cannot be
    /// observed in a test, but a dialog that came up as a file picker can: the vtable slot that
    /// carries the options is the one thing here that fails silently if it moves.
    /// </summary>
    internal static uint ConfiguredOptions(string? title = null) => RunSta(() =>
    {
        nint dialog = Create(title);
        try
        {
            return Options(dialog);
        }
        finally
        {
            Release(dialog);
        }
    });

    private static uint Options(nint dialog)
    {
        uint options = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)(*(nint**)dialog)[GetOptionsSlot])(dialog, &options));
        return options;
    }

    private static string? Show(string? title)
    {
        nint dialog = Create(title);
        nint item = 0;
        nint path = 0;
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)dialog)[ShowSlot])(dialog, 0);
            if (hr == HrCancelled)
            {
                return null;
            }

            Check(hr);

            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)dialog)[GetResultSlot])(dialog, &item));
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)item)[GetDisplayNameSlot])(item, SigdnFileSysPath, &path));
            return Marshal.PtrToStringUni(path);
        }
        finally
        {
            if (path != 0)
            {
                CoTaskMemFree(path);
            }

            Release(item);
            Release(dialog);
        }
    }

    /// <summary>The dialog, configured to pick a folder, or lean on its default title.</summary>
    private static nint Create(string? title)
    {
        Guid clsid = ClsidFileOpenDialog;
        Guid iid = IidFileDialog;
        nint dialog = 0;
        Check(CoCreateInstance(&clsid, 0, ClsctxInprocServer, &iid, &dialog));
        try
        {
            nint* vtbl = *(nint**)dialog;
            uint options = Options(dialog);
            options |= FosPickFolders | FosForceFileSystem | FosPathMustExist | FosNoChangeDir;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)vtbl[SetOptionsSlot])(dialog, options));

            if (!string.IsNullOrEmpty(title))
            {
                fixed (char* text = title)
                {
                    Check(((delegate* unmanaged[Stdcall]<nint, char*, int>)vtbl[SetTitleSlot])(dialog, text));
                }
            }

            return dialog;
        }
        catch
        {
            Release(dialog);
            throw;
        }
    }

    private static void Release(nint unknown)
    {
        if (unknown == 0)
        {
            return;
        }

        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)unknown)[ReleaseSlot])(unknown);
    }

    /// <summary>A COM failure as the exception its HRESULT names, so the provider has a message.</summary>
    private static void Check(int hr)
    {
        if (hr < 0)
        {
            throw new COMException(Marshal.GetExceptionForHR(hr, new nint(-1))?.Message, hr);
        }
    }

    // Create, show and release the dialog in the same apartment, without changing COM on the caller.
    private static T RunSta<T>(Func<T> action)
    {
        T? result = default;
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                Check(CoInitializeEx(0, CoinitApartmentThreaded));
                try
                {
                    result = action();
                }
                finally
                {
                    CoUninitialize();
                }
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();

        return result!;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint init);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* instance);

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(nint memory);

    [LibraryImport("user32.dll")]
    private static partial int IsWindowEnabled(nint window);

    [LibraryImport("user32.dll")]
    private static partial int EnableWindow(nint window, int enabled);

    [LibraryImport("user32.dll")]
    private static partial nint SetActiveWindow(nint window);
}
