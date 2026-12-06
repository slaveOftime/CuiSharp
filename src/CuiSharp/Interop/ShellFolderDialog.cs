// Hand-written, not generated: the shell's own folder picker. CUI reaches the platform dialog
// through cui_app_file_dialog, and its Windows folder case is the legacy SHBrowseForFolderW tree;
// the dialog Explorer itself opens is IFileOpenDialog with FOS_PICKFOLDERS, reached here instead.
// Every COM call goes through the interface's vtable as a function pointer, because the interop
// metadata that [ComImport] would need is exactly what NativeAOT cannot trim.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CuiSharp.Interop;

[SupportedOSPlatform("windows")]
internal static unsafe partial class ShellFolderDialog
{
    private const int SFalse = 1;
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

    // WM_SETICON/WM_GETICON and the class icons: a parentless dialog has no owner to inherit an
    // app icon from, so it is applied directly. #32770 is the class Windows common dialogs use.
    private const string DialogClass = "#32770";
    private const uint WmSetIcon = 0x0080;
    private const uint WmGetIcon = 0x007F;
    private const nint IconSmall = 0;
    private const nint IconBig = 1;
    private const int GclpHIcon = -14;
    private const int GclpHIconSm = -34;
    private const nint AppIconResource = 1;
    private const nint IdiApplication = 32512;

    /// <summary>
    /// Shows the folder picker and returns the folder the user chose, or null when they cancelled.
    /// A modal dialog blocks, so this is called from a click in a frame and nowhere else.
    /// </summary>
    internal static string? Pick(nint owner, string? title)
    {
        // The frame thread here is a .NET MTA (CUI does not init COM on it) and IFileDialog needs
        // an STA; a Join'd STA worker that also owns the parent window deadlocks against the
        // owner's message pump. Run Show on a joined STA worker with no owner window instead: no
        // cross-thread EnableWindow/SendMessage, no pumping needed. The frame thread still runs its
        // own pump, and a parentless dialog cannot send anything back to a blocked owner. Showing
        // parentless drops the app icon the dialog would inherit from an owner, so a watchdog
        // applies the app's own icon to the dialog window with WM_SETICON.
        nint appIcon = AppIcon(owner);

        string? result = null;
        Exception? failure = null;
        Thread worker = new(() =>
        {
            int hr = CoInitializeEx(0, CoinitApartmentThreaded);
            bool initialized = hr is 0 or SFalse;
            try
            {
                result = Show(0, title);
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                if (initialized)
                {
                    CoUninitialize();
                }
            }
        });
        worker.SetApartmentState(ApartmentState.STA);

        ManualResetEventSlim closed = new(false);
        Thread icons = new(() =>
        {
            while (!closed.Wait(25))
            {
                nint dialog = FindWindowW(DialogClass, title);
                if (dialog != 0 && appIcon != 0)
                {
                    _ = SendMessageW(dialog, WmSetIcon, IconSmall, appIcon);
                    _ = SendMessageW(dialog, WmSetIcon, IconBig, appIcon);
                }
            }
        });

        worker.Start();
        icons.Start();
        worker.Join();
        closed.Set();
        icons.Join();

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result;
    }

    /// <summary>The app's own icon for the dialog: the owner window's, then the module's, then a default.</summary>
    private static nint AppIcon(nint owner)
    {
        if (owner != 0)
        {
            nint icon = SendMessageW(owner, WmGetIcon, IconBig, 0);
            if (icon == 0)
            {
                icon = SendMessageW(owner, WmGetIcon, IconSmall, 0);
            }

            if (icon == 0)
            {
                icon = GetClassLongPtrW(owner, GclpHIcon);
            }

            if (icon == 0)
            {
                icon = GetClassLongPtrW(owner, GclpHIconSm);
            }

            if (icon != 0)
            {
                return icon;
            }
        }

        nint application = LoadIconW(GetModuleHandleW(null), AppIconResource);
        if (application != 0)
        {
            return application;
        }

        return LoadIconW(0, IdiApplication);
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

    private static string? Show(nint owner, string? title)
    {
        nint dialog = Create(title);
        nint item = 0;
        nint path = 0;
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)dialog)[ShowSlot])(dialog, owner);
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
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> on a single-threaded apartment. Used only where no modal
    /// dialog is shown, so a joined worker cannot deadlock against an owner window's message pump;
    /// <see cref="Pick"/> instead shows its dialog on a parentless joined STA worker. The calling
    /// thread is used when COM there is uninitialized; an already-initialized thread gets a worker.
    /// </summary>
    private static T RunSta<T>(Func<T> action)
    {
        int hr = CoInitializeEx(0, CoinitApartmentThreaded);
        if (hr is 0 or SFalse)
        {
            try
            {
                return action();
            }
            finally
            {
                CoUninitialize();
            }
        }

        T? result = default;
        Exception? failure = null;
        Thread thread = new(() =>
        {
            int initialized = CoInitializeEx(0, CoinitApartmentThreaded);
            try
            {
                result = action();
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                if (initialized is 0 or SFalse)
                {
                    CoUninitialize();
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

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

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static partial nint GetClassLongPtrW(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowW(string? className, string? windowName);

    [LibraryImport("user32.dll", EntryPoint = "LoadIconW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadIconW(nint instance, nint name);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);
}
