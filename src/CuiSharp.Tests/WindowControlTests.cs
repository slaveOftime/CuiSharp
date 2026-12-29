using System.Runtime.InteropServices;
using CuiSharp.Interop;
using FactAttribute = CuiSharp.Tests.WindowsFactAttribute;
using TheoryAttribute = CuiSharp.Tests.WindowsTheoryAttribute;

namespace CuiSharp.Tests;

/// <summary>
/// Native window controls, including Win32 hit targets/styles. Attribute aliases report real
/// platform skips instead of silently passing the Win32 assertions on another backend.
/// </summary>
[Collection("ProcessWindowState")]
public partial class WindowControlTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetWindowRect(nint hwnd, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [LibraryImport("user32.dll")]
    private static partial int ClientToScreen(nint hwnd, ref Point point);

    private const int GwlExStyle = -20;
    private const int WsExNoRedirectionBitmap = 0x00200000;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static partial int GetWindowLong(nint hwnd, int index);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ATitleBarReplacesTheSystemCaptionOnlyWhenOptedIn(bool custom, bool fixedSize)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
            CustomTitleBar = custom,
            FixedSize = fixedSize,
        });
        Assert.NotNull(app);
        Assert.Same(app.Window, app.Ui.Window);
        Assert.Equal(custom, app.Ui.HasCustomTitleBar);
        nint hwnd = app.NativeWindow;
        Point origin = new();
        Assert.NotEqual(0, ClientToScreen(hwnd, ref origin));
        Assert.NotEqual(0, GetWindowRect(hwnd, out Rect outer));
        if (!custom)
        {
            Assert.True(origin.Y - outer.Top > origin.X - outer.Left);
            return;
        }

        Assert.True(origin.Y - outer.Top < origin.X - outer.Left);
        nint Hit(float x, float y) => HitClient(hwnd, x, y);

        uint action = 0;
        void Draw(Ui ui)
        {
            using LayoutScope row = ui.Row(new Box { Width = Size.Fill });
            using (ui.Column(new Box { Width = 100 }))
            using (ui.TitleBar("side", "Workspace", new TitleBarOpts { NoWindowButtons = true }))
            { }
            using (ui.Column(new Box { Width = Size.Fill }))
            using (ui.TitleBar("main", "Window under test"))
            {
                ui.Spacer();
                ui.Button("Action", new ButtonOpts { Size = ControlSize.Sm });
                action = ui.LastId;
            }
        }

        Assert.True(app.Frame());
        Draw(app.Ui);
        Assert.True(app.Frame()); // CUI has now laid out the preceding frame.
        RectF control = app.Ui.RectOf(action);
        Assert.True(control.W > 0 && control.H > 0);
        Assert.Equal(Win32.HtClient, Hit(control.X + control.W / 2, control.Y + control.H / 2));
        Assert.Equal(Win32.HtCaption, Hit(30, 18)); // The side segment is draggable without buttons.
        Assert.Equal(Win32.HtCaption, Hit(155, 18)); // The main segment is draggable too.
        Draw(app.Ui);

        // CUI's own bar answers the hit test, so ask CUI which points are what and then check that
        // Windows receives the matching non-client target. The buttons are CUI's, not managed
        // controls: minimize and close are ordinary client points, the maximize button is not.
        List<int> caption = new();
        List<int> maximize = new();
        for (int x = 8; x < 412; x++)
        {
            switch (Native.TitleBarHitTest(app.Ui.Handle, x, 18))
            {
                case TitleBarHit.Caption:
                    caption.Add(x);
                    break;
                case TitleBarHit.Maximize:
                    maximize.Add(x);
                    break;
            }
        }

        Assert.NotEmpty(caption);
        Assert.Equal(Win32.HtCaption, Hit(caption[caption.Count / 2], 18));
        if (fixedSize)
        {
            // A fixed-size window has no maximize button, which is where CUI's snap layouts live.
            Assert.Empty(maximize);
        }
        else
        {
            Assert.NotEmpty(maximize);
            Assert.Equal(Win32.HtMaxButton, Hit(maximize[maximize.Count / 2], 18));
            Assert.Equal(12, Hit(80, 1)); // HTTOP: the resize border still wins over the caption.
        }

        // The bar belongs to the frame that drew it: once a frame paints without one, no point is
        // a caption and Windows sees an ordinary client area there.
        Assert.True(app.Frame());
        app.Ui.Label("a frame without the bar");
        Assert.True(app.Frame());
        for (int x = 1; x < 419; x += 7)
        {
            Assert.Equal(TitleBarHit.None, Native.TitleBarHitTest(app.Ui.Handle, x, 18));
        }

        Assert.Equal(Win32.HtClient, Hit(80, 18));
    }

    [Fact]
    public void NativeAndComposedSegmentsCanShareAFrameWithoutTakingOverClientControls()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 520,
            Height = 320,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
            CustomTitleBar = true,
        });
        Assert.NotNull(app);
        nint hwnd = app.NativeWindow;
        uint appButton = 0, maximize = 0;

        void Draw(bool disabled)
        {
            Ui ui = app.Ui;
            using LayoutScope row = ui.Row(new Box { Width = Size.Fill, Height = 40 });
            using (ui.Column(new Box { Width = 120 }))
            using (ui.TitleBar("native", "Workspace", new TitleBarOpts { NoWindowButtons = true }))
            { }

            using (ui.Disabled(disabled))
            {
                using (ui.TitleBarDragRegion(new Box { Width = 64, Height = Size.Fill }))
                { }
                ui.IconButton(Icons.Square, new ButtonOpts { Tooltip = "App action" });
                appButton = ui.LastId;
                using (ui.TitleBarDragRegion(new Box { Width = Size.Fill, Height = Size.Fill }))
                { }
                ui.TitleBarButton(WindowButton.Maximize, icon: Icons.Square);
                maximize = ui.LastId;
            }
        }

        Assert.True(app.Frame());
        Draw(disabled: false);
        Assert.True(app.Frame());
        RectF action = app.Ui.RectOf(appButton);
        RectF max = app.Ui.RectOf(maximize);
        Assert.True(action.W > 0 && max.W > 0);
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 40, 18));   // Native title.
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 150, 18));  // First composed region.
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 300, 18));  // Second composed region.
        Assert.Equal(Win32.HtClient, HitClient(hwnd, action.X + action.W / 2, action.Y + action.H / 2));
        Assert.Equal(Win32.HtMaxButton, HitClient(hwnd, max.X + max.W / 2, max.Y + max.H / 2));
        Assert.Equal(12, HitClient(hwnd, 150, 1)); // HTTOP: the native resize edge still wins.

        Draw(disabled: true);
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 150, 18)); // Still the frame on screen.
        Assert.True(app.Frame());
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 40, 18));
        Assert.Equal(Win32.HtClient, HitClient(hwnd, 150, 18));
        Assert.Equal(Win32.HtClient, HitClient(hwnd, 300, 18));
        Assert.Equal(Win32.HtClient, HitClient(hwnd, max.X + max.W / 2, max.Y + max.H / 2));

        Draw(disabled: false);
        (float w, float h) = app.Ui.ViewportSize();
        float scale = app.Ui.DpiScale;
        int width = (int)(w * scale + 0.5f), height = (int)(h * scale + 0.5f);
        Assert.True(app.Screenshot(new byte[width * height * 4], width, height));
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 300, 18));
        Assert.True(app.Frame()); // The screenshot already published these targets.
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 300, 18));
    }

    [Fact]
    public void TheCallbackLoopPublishesComposedCaptionTargets()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        nint hwnd = 0, hit = 0;
        int frames = 0;
        int code = CuiApp.Run(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
            CustomTitleBar = true,
            WindowCreated = window => hwnd = window.NativeWindow,
        }, ui =>
        {
            if (frames++ == 0)
            {
                using LayoutScope drag = ui.TitleBarDragRegion(new Box { Width = Size.Fill, Height = 40 });
                return;
            }

            if (hwnd != 0)
            {
                Point point = ClientPoint(hwnd, 80, 20);
                if (ClientToScreen(hwnd, ref point) != 0)
                {
                    hit = Win32.SendMessage(hwnd, Win32.WmNcHitTest, 0, Pack(point));
                }
            }
            Native.AppQuit(0);
        });

        Assert.Equal(0, code);
        Assert.Equal(Win32.HtCaption, hit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMaximizeHitTargetRoutesClicksAndReleasesCapture(bool composed)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
            CustomTitleBar = true,
        });
        Assert.NotNull(app);
        nint hwnd = app.NativeWindow;

        uint maximizeId = 0;
        void Draw(Ui ui)
        {
            if (composed)
            {
                using LayoutScope row = ui.Row(new Box { Width = Size.Fill, Height = 40 });
                ui.TitleBarButton(WindowButton.Maximize);
                maximizeId = ui.LastId;
            }
            else
            {
                ui.TitleBar("Window controls");
            }
        }

        Assert.True(app.Frame());
        Draw(app.Ui);
        Assert.True(app.Frame());
        const int y = 18;
        nint ctx = app.Ui.Handle;
        int x;
        if (composed)
        {
            RectF rect = app.Ui.RectOf(maximizeId);
            Assert.True(rect.W > 0);
            x = (int)(rect.X + rect.W / 2);
            Assert.Equal(TitleBarHit.None, Native.TitleBarHitTest(ctx, x, y));
        }
        else
        {
            int[] maximize = Enumerable.Range(0, 420)
                .Where(x => Native.TitleBarHitTest(ctx, x, y) == TitleBarHit.Maximize).ToArray();
            Assert.NotEmpty(maximize);
            x = maximize[maximize.Length / 2];
        }
        Assert.Equal(Win32.HtMaxButton, HitClient(hwnd, x, y));

        Point client = ClientPoint(hwnd, x, y);
        Point screen = client;
        Assert.NotEqual(0, ClientToScreen(hwnd, ref screen));
        Draw(app.Ui);
        // Post to the wait between frames so CUI does not clear the input with the old frame.
        Assert.NotEqual(0, Win32.PostMessage(hwnd, 0x00A1 /* WM_NCLBUTTONDOWN */, Win32.HtMaxButton, Pack(screen)));
        Assert.True(app.Frame());
        Draw(app.Ui);
        Assert.Equal(hwnd, Win32.GetCapture());
        Assert.Equal(Win32.HtClient, HitClient(hwnd, x, y));

        Assert.NotEqual(0, Win32.PostMessage(hwnd, 0x0202 /* WM_LBUTTONUP */, 0, Pack(client)));
        Assert.True(app.Frame());
        Draw(app.Ui);
        Assert.Equal(0, Win32.GetCapture());
        Assert.True(app.IsMaximized);
    }

    [Theory]
    [InlineData(WindowButton.Maximize)]
    [InlineData(WindowButton.Restore)]
    public void FullscreenComposedChromeStaysClientAndItsRestoreButtonLeavesFullscreen(WindowButton button)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 520,
            Height = 320,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
            CustomTitleBar = true,
        });
        Assert.NotNull(app);
        nint hwnd = app.NativeWindow;
        uint buttonId = 0;
        void Draw()
        {
            Ui ui = app.Ui;
            using LayoutScope row = ui.Row(new Box { Width = 400, Height = 40 });
            using (ui.TitleBarDragRegion(new Box { Width = 300, Height = Size.Fill }))
            { }
            ui.TitleBarButton(button);
            buttonId = ui.LastId;
        }

        Assert.True(app.Frame());
        Draw();
        Assert.True(app.Frame());
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 100, 20));
        if (button == WindowButton.Maximize)
        {
            RectF before = app.Ui.RectOf(buttonId);
            Assert.True(before.W > 0);
            Assert.Equal(Win32.HtMaxButton, HitClient(hwnd, before.X + before.W / 2, before.Y + before.H / 2));
        }

        app.Fullscreen();
        Assert.True(app.IsFullscreen);
        // Even the previous frame's cached targets must stop acting as non-client chrome now.
        Assert.Equal(Win32.HtClient, HitClient(hwnd, 100, 20));
        Draw();
        Assert.True(app.Frame());
        Draw();
        Assert.True(app.Frame());
        RectF restore = app.Ui.RectOf(buttonId);
        Assert.True(restore.W > 0 && restore.H > 0, "fullscreen must draw a restore button");
        Assert.Equal(Win32.HtClient, HitClient(hwnd, 100, 20));
        Assert.Equal(Win32.HtClient, HitClient(hwnd, restore.X + restore.W / 2, restore.Y + restore.H / 2));

        Point client = ClientPoint(hwnd, restore.X + restore.W / 2, restore.Y + restore.H / 2);
        Draw();
        Assert.NotEqual(0, Win32.PostMessage(hwnd, 0x0201 /* WM_LBUTTONDOWN */, 1, Pack(client)));
        Assert.True(app.Frame());
        Draw();
        Assert.NotEqual(0, Win32.PostMessage(hwnd, 0x0202 /* WM_LBUTTONUP */, 0, Pack(client)));
        Assert.True(app.Frame());
        Draw();
        Assert.False(app.IsFullscreen);
        Assert.False(app.IsMaximized);
        Assert.True(app.Frame());
        Draw();
        Assert.True(app.Frame());
        Assert.Equal(Win32.HtCaption, HitClient(hwnd, 100, 20));
    }

    [Fact]
    public void TheGalleryFullscreenButtonKeepsItsIdentityAndKeyboardFocusAcrossToggles()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSharp.Gallery.GalleryApp gallery = new();
        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 1240,
            Height = 820,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);
        FrameRecorder recorder = new();
        WidgetRecorder.Attach(recorder, true);
        try
        {
            SemanticWidget Draw()
            {
                Assert.True(app.Frame());
                FrameRecorder? previous = WidgetRecorder.BeginFrame(recorder);
                try
                {
                    gallery.Frame(app.Ui);
                    Native.EndFrame(app.Ui.Handle);
                }
                finally
                {
                    WidgetRecorder.EndFrame(recorder, previous, app.Ui.Handle);
                }

                return Assert.Single(recorder.Controls, w => w.Kind == "Button" &&
                    (w.Text.StartsWith("Fullscreen", StringComparison.Ordinal) ||
                     w.Text.StartsWith("Leave fullscreen", StringComparison.Ordinal)));
            }

            Draw();
            SemanticWidget button = Draw();
            Assert.NotEqual(0u, button.Id);
            app.Ui.Focus(button.Id);
            Native.InputFocus(app.Ui.Handle, 1);
            Draw();
            Assert.Equal(button.Id, app.Ui.FocusedId);

            for (int i = 0; i < 2; i++)
            {
                Assert.NotEqual(0, Win32.PostMessage(app.NativeWindow, 0x0100 /* WM_KEYDOWN */, 0x20 /* Space */, 1));
                Draw();
                Assert.NotEqual(0, Win32.PostMessage(app.NativeWindow, 0x0101 /* WM_KEYUP */, 0x20, 1));
                SemanticWidget toggled = Draw();
                Assert.Equal(i == 0, app.IsFullscreen);
                Assert.Equal(button.Id, toggled.Id);
                Assert.Equal(button.Id, app.Ui.FocusedId);
                Assert.StartsWith(i == 0 ? "Leave fullscreen" : "Fullscreen", toggled.Text, StringComparison.Ordinal);
            }
        }
        finally
        {
            WidgetRecorder.Attach(recorder, false);
        }
    }

    private static nint HitClient(nint hwnd, float x, float y)
    {
        Point point = ClientPoint(hwnd, x, y);
        Assert.NotEqual(0, ClientToScreen(hwnd, ref point));
        return Win32.SendMessage(hwnd, Win32.WmNcHitTest, 0, Pack(point));
    }

    private static Point ClientPoint(nint hwnd, float x, float y)
    {
        float scale = Win32.GetDpiForWindow(hwnd) / 96f;
        return new Point { X = (int)MathF.Round(x * scale), Y = (int)MathF.Round(y * scale) };
    }

    private static nint Pack(Point point) => (ushort)point.X | ((nint)(ushort)point.Y << 16);

    [Fact]
    public void TheBackdropReportSaysWhatTheWindowGotRatherThanWhatItAskedFor()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Renderer = Renderer.Software,
            Backdrop = Backdrop.None,
            RuntimeBackdropSwitching = true,
        });
        Assert.NotNull(app);
        Assert.Equal(Backdrop.None, app.Backdrop);

        // A role the backend cannot provide falls back, and the setter's answer agrees with the
        // report: the window says which backdrop it is using instead of echoing the request.
        foreach (Backdrop role in new[] { Backdrop.Window, Backdrop.Sidebar, Backdrop.Popover, Backdrop.Blur, Backdrop.BlurAlways, Backdrop.Translucent })
        {
            bool applied = app.SetBackdrop(role);
            Assert.Equal(applied, app.Backdrop == role);
            Assert.True(Enum.IsDefined(app.Backdrop));
        }

        // Opacity never fails, and an unknown role is refused without changing the window.
        app.SetBackdropOpacity(200);
        Assert.Equal(200, app.BackdropOpacity);
        Backdrop before = app.Backdrop;
        Assert.False(app.SetBackdrop((Backdrop)99));
        Assert.Equal(before, app.Backdrop);
    }

    [Fact]
    public void AnOpaqueWindowOnlyPaysForCompositionWhenItMaySwitchBackdrops()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? plain = CuiApp.Create(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Renderer = Renderer.Software,
            BackdropOpacity = 123,
        });
        Assert.NotNull(plain);
        Assert.Equal(123, plain.BackdropOpacity);
        Assert.Equal(0, GetWindowLong(plain.NativeWindow, GwlExStyle) & WsExNoRedirectionBitmap);

        using CuiApp? ready = CuiApp.Create(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Renderer = Renderer.Software,
            RuntimeBackdropSwitching = true,
        });
        Assert.NotNull(ready);

        // Composition needs Windows 11 22H2+; older systems fall back to the legacy window.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            Assert.NotEqual(0, GetWindowLong(ready.NativeWindow, GwlExStyle) & WsExNoRedirectionBitmap);
        }
    }

    [Fact]
    public void TheCallbackLoopKeepsOpacityOnTheOpaquePath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        byte seen = 0;
        CuiWindow? window = null;
        int frames = 0;
        using Timer watchdog = new(_ =>
        {
            try
            { window?.RequestClose(); }
            catch (ObjectDisposedException) { }
        }, null, TimeSpan.FromSeconds(10), System.Threading.Timeout.InfiniteTimeSpan);

        int code = CuiApp.Run(new CuiAppOptions
        {
            Width = 320,
            Height = 240,
            Hidden = true,
            Renderer = Renderer.Software,
            BackdropOpacity = 77,
            WindowCreated = created => window = created,
        }, ui =>
        {
            if (frames++ == 0)
            {
                seen = ui.Window!.BackdropOpacity;
                ui.Window.RequestClose();
            }
        });

        Assert.Equal(0, code);
        Assert.Equal(77, seen);
    }

    [Fact]
    public void OpacitySurvivesAnOpaqueStartAndDisposedWindowsCannotChangeAnotherBackdrop()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        CuiAppOptions options = new()
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
            RuntimeBackdropSwitching = true,
        };
        using CuiApp? old = CuiApp.Create(options);
        Assert.NotNull(old);
        old.Dispose();
        using CuiApp? app = CuiApp.Create(options with { BackdropOpacity = 123 });
        Assert.NotNull(app);
        Assert.Equal(123, app.Window.BackdropOpacity);
        Assert.Equal(Backdrop.None, app.Window.Backdrop);
        Assert.True(app.Window.SetBackdrop(Backdrop.Translucent));

        // CUI treats a null native app as the current window. A disposed wrapper must not pass it.
        Assert.False(old.SetBackdrop(Backdrop.None));
        Assert.Equal(Backdrop.None, old.Backdrop);
        old.SetBackdropOpacity(42);
        Assert.Equal(255, old.BackdropOpacity);
        Assert.Equal(123, app.BackdropOpacity);
        Assert.Equal(Backdrop.Translucent, app.Backdrop);
        Assert.True(app.Frame());
        (float w, float h) = app.Ui.ViewportSize();
        int width = (int)(w * app.Ui.DpiScale + 0.5f), height = (int)(h * app.Ui.DpiScale + 0.5f);
        Assert.False(app.Screenshot(new byte[4], 1, 1)); // The first frame has not populated native draw data yet.
        Assert.False(app.Screenshot(new byte[4], width, height));
        byte[] pixels = new byte[width * height * 4];
        Assert.True(app.Screenshot(pixels, width, height));
        Assert.Equal(123, pixels[^1]);
    }

    [Fact]
    public void MaximizeAndRestoreChangeTheWindowSize()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "WindowControl",
            Width = 400,
            Height = 300,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);

        GetWindowRect(app.NativeWindow, out Rect normal);
        Assert.False(app.IsMaximized);

        app.ToggleMaximize();
        Assert.True(app.IsMaximized);
        // CuiApp answers through the one window it owns, so the two cannot disagree.
        Assert.True(app.Window.IsMaximized);
        GetWindowRect(app.NativeWindow, out Rect maximized);
        Assert.True(maximized.Right - maximized.Left > normal.Right - normal.Left);

        app.ToggleMaximize();
        Assert.False(app.IsMaximized);
        Assert.False(app.Window.IsMaximized);
        GetWindowRect(app.NativeWindow, out Rect restored);
        Assert.Equal(normal.Right - normal.Left, restored.Right - restored.Left);
    }

    [Fact]
    public void AFixedSizeWindowNeverMaximizes()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "WindowFixed",
            Width = 420,
            Height = 320,
            FixedSize = true,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);

        // CUI refuses to maximize a fixed-size window, because its borders are gone already.
        GetWindowRect(app.NativeWindow, out Rect before);
        Assert.True(before.Right - before.Left > 0);
        app.ToggleMaximize();
        Assert.False(app.IsMaximized);
        GetWindowRect(app.NativeWindow, out Rect after);
        Assert.Equal(before.Right - before.Left, after.Right - after.Left);
    }

    [Fact]
    public void FullscreenOpensRestoresAndIsReportedBackFromTheWindow()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "WindowFullscreen",
            Width = 480,
            Height = 360,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);

        GetWindowRect(app.NativeWindow, out Rect normal);
        Assert.False(app.IsFullscreen);

        app.Fullscreen();
        Assert.True(app.IsFullscreen);
        Assert.True(app.Window.IsFullscreen);
        GetWindowRect(app.NativeWindow, out Rect full);
        Assert.True(full.Right - full.Left > normal.Right - normal.Left);
        Assert.Equal(0, app.NativeDisplay); // Windows has no X11/Wayland display handle.

        app.SetSoftwareThreads(1);
        app.Restore();
        Assert.False(app.IsFullscreen);
        GetWindowRect(app.NativeWindow, out Rect restored);
        Assert.Equal(normal.Right - normal.Left, restored.Right - restored.Left);
        Assert.Equal(normal.Bottom - normal.Top, restored.Bottom - restored.Top);

        using CuiApp? opened = CuiApp.Create(new CuiAppOptions
        {
            Title = "WindowFullscreenAtOpen",
            Width = 480,
            Height = 360,
            // Native applies desc.fullscreen in its show step, which Hidden skips.
            Fullscreen = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(opened);
        Assert.True(opened.IsFullscreen);
        opened.Restore();
        Assert.False(opened.IsFullscreen);
    }

    [Fact]
    public void MinimizingThenMaximizingEndsNormal()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "WindowMinimize",
            Width = 400,
            Height = 300,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);

        // Maximize first so a Minimize that did nothing would leave IsMaximized true; then a
        // toggle from minimized maximizes again and a second toggle comes back normal, because the
        // toggle reads the state CUI reports rather than a flag of its own.
        app.ToggleMaximize();
        Assert.True(app.IsMaximized);
        app.Minimize();
        Assert.False(app.IsMaximized);
        app.ToggleMaximize();
        Assert.True(app.IsMaximized);
        app.ToggleMaximize();
        Assert.False(app.IsMaximized);
    }

    [Fact]
    public void TheNativeCallbackLoopCanScopeWidgetStyleWithoutChangingLaterFrames()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        int frames = 0;
        float original = 0, scopedHeight = 0, plainHeight = 0, nextStyle = 0;
        Exception? failure = null;
        int code = CuiApp.Run(new CuiAppOptions
        {
            Width = 320,
            Height = 240,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
        }, ui =>
        {
            if (frames++ == 0)
            {
                try
                {
                    original = ui.Style.ControlMd;
                    using (StyleScope style = ui.OverrideStyle())
                    {
                        style.ControlMd = 20;
                        ui.Button("scoped");
                    }
                    ui.Button("plain");
                    return;
                }
                catch (InvalidOperationException error) { failure = error; }
            }

            scopedHeight = ui.RectOf("scoped").H;
            plainHeight = ui.RectOf("plain").H;
            nextStyle = ui.Style.ControlMd;
            Native.AppQuit(0);
        });

        Assert.Null(failure);
        Assert.Equal(0, code);
        Assert.Equal(20f, scopedHeight, 1);
        Assert.Equal(original, plainHeight, 1);
        Assert.Equal(original, nextStyle);
    }

    [Fact]
    public void AWindowScreenshotRefusesToPaintUntilTheStyleOverrideCloses()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 320,
            Height = 240,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);
        Assert.True(app.Frame());
        Ui ui = app.Ui;
        (float X, float Y) viewport = ui.ViewportSize();
        int width = (int)(viewport.X * ui.DpiScale + 0.5f);
        int height = (int)(viewport.Y * ui.DpiScale + 0.5f);
        byte[] pixels = new byte[width * height * 4];
        using (StyleScope style = ui.OverrideStyle())
        {
            style.ControlMd = 20;
            ui.Button("scoped");
            Assert.Throws<InvalidOperationException>(() => app.Screenshot(pixels, width, height));
        }

        Assert.True(app.Screenshot(pixels, width, height));
    }

    [Fact]
    public void DisposingTheAppReleasesItsWindow()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "WindowDispose",
            Width = 320,
            Height = 240,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);

        CuiWindow window = app.Window;
        Assert.NotEqual(0, window.NativeWindow);

        app.Dispose();

        // A caller that held onto CuiWindow (or calls through CuiApp after Dispose) must not reach
        // the freed cui_app* or fall through to CUI's "current app".
        Assert.Equal(0, window.NativeWindow);
        Assert.Equal((0, 0), window.PixelSize);
        Assert.False(window.IsMaximized);
        Assert.False(app.IsMaximized);
        window.Minimize();
        window.ToggleMaximize();
        window.RequestClose();
        window.SetTitle("Gone");
        window.Center();
        window.Center(new MonitorInfo { Id = "gone", WorkArea = new ScreenRectangle(0, 0, 800, 600) });
        app.Minimize();
        app.ToggleMaximize();
        app.RequestClose();
        app.Center();
        Assert.False(app.Screenshot(new byte[320 * 240 * 4], 320, 240));
        Assert.False(app.TryGetPlacement(out _));
        Assert.False(window.TryGetPlacement(out _));
    }

    [Fact]
    public void PlacementRoundTripsNormalBoundsAndMaximizedState()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WindowPlacement saved;
        using (CuiApp? first = CuiApp.Create(new CuiAppOptions
        {
            Title = "PlacementFirst",
            Width = 440,
            Height = 320,
            Hidden = true,
            Renderer = Renderer.Software,
        }))
        {
            Assert.NotNull(first);
            first.SetPosition(140, 120);
            first.SetSize(520, 380);
            first.ToggleMaximize();

            Assert.True(first.TryGetPlacement(out saved));
            Assert.Equal(520, saved.Width);
            Assert.Equal(380, saved.Height);
            Assert.Equal(WindowState.Maximized, saved.State);
            Assert.True(saved.HasPosition);
            Assert.Equal(140, saved.X);
            Assert.Equal(120, saved.Y);
        }

        using CuiApp? reopened = CuiApp.Create(new CuiAppOptions
        {
            Title = "PlacementReopened",
            Width = 360,
            Height = 280,
            // CUI applies the startup state when it shows the window.
            Placement = saved,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(reopened);
        Assert.True(reopened.TryGetPlacement(out WindowPlacement second));
        Assert.Equal(520, second.Width);
        Assert.Equal(380, second.Height);
        Assert.Equal(140, second.X);
        Assert.Equal(120, second.Y);
        Assert.True(second.HasPosition);
        Assert.Equal(WindowState.Maximized, second.State);
    }

    [Fact]
    public void CenterPlacesTheContentInTheMiddleOfTheChosenWorkArea()
    {
        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "CenterWindow",
            Width = 440,
            Height = 320,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);
        (int width, int height) = app.Window.PixelSize;
        MonitorInfo chosen = new()
        {
            Id = "center-test",
            WorkArea = new ScreenRectangle(120, 80, 1200, 800),
        };

        app.Center(chosen);

        Assert.True(app.TryGetPlacement(out WindowPlacement placed));
        Assert.Equal(120 + (1200 - width) / 2, placed.X);
        Assert.Equal(80 + (800 - height) / 2, placed.Y);
    }

    [Fact]
    public void CenterDefaultsToTheWindowMonitorAndLeavesThePositionForAnEmptyArea()
    {
        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "CenterDefault",
            Width = 360,
            Height = 280,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);
        CuiWindow window = app.Window;
        MonitorInfo? on = window.Monitor;
        Assert.NotNull(on);
        (int width, int height) = window.PixelSize;

        window.Center();

        Assert.True(window.TryGetPlacement(out WindowPlacement placed));
        ScreenRectangle work = on.WorkArea;
        Assert.Equal(work.X + (work.Width - width) / 2, placed.X);
        Assert.Equal(work.Y + (work.Height - height) / 2, placed.Y);

        window.SetPosition(140, 120);
        window.Center(new MonitorInfo { Id = "empty" });
        Assert.True(window.TryGetPlacement(out WindowPlacement unchanged));
        Assert.Equal(140, unchanged.X);
        Assert.Equal(120, unchanged.Y);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FollowingTheSystemKeepsAccentChangesWithoutReapplyingTheManualTheme(bool accentFirst)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions { Hidden = true, Renderer = Renderer.Software });
        Assert.NotNull(app);
        app.SetFollowSystemTheme(true);
        Theme systemTheme = app.Ui.Theme;
        app.SetFollowSystemTheme(false);

        // Queue a different theme so an accidental reapply is visible on either OS setting.
        app.SetTheme(systemTheme == Theme.Dark ? Theme.Light : Theme.Dark);
        Accent accent = app.Ui.Accent == Accent.Blue ? Accent.Green : Accent.Blue;
        if (accentFirst)
        {
            app.SetAccent(accent);
        }

        app.SetFollowSystemTheme(true);
        if (!accentFirst)
        {
            app.SetAccent(accent);
        }

        app.RequestClose();
        Assert.False(app.Frame());
        Assert.Equal(systemTheme, app.Ui.Theme);
        Assert.Equal(accent, app.Ui.Accent);
    }

    [Fact]
    public void StoppingFollowSystemThemeLetsAnExplicitThemeStick()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "WindowSystemTheme",
            Width = 360,
            Height = 280,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);

        app.SetFollowSystemTheme(true);
        app.SetFollowSystemTheme(false);
        app.SetTheme(Theme.Dark);
        app.RequestClose();
        Assert.False(app.Frame());
        Assert.Equal(Theme.Dark, app.Ui.Theme);
    }

    [Fact]
    public void RequestCloseEndsTheFrameLoop()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "WindowClose",
            Width = 320,
            Height = 240,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);
        Assert.True(app.Frame());

        app.RequestClose();
        // WM_CLOSE is posted, so the loop notices on the next turn.
        Assert.False(app.Frame());
        app.Dispose();
    }

    [Fact]
    public void SwitchingTheTitleBarAtRuntimeMovesTheCaptionWithIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Continuous = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);
        Assert.False(app.Window.CustomTitleBar);

        // The switch reports what the window now uses, and the frame's cached caption state moves
        // with it, so a drag region drawn this frame answers as a caption.
        Assert.True(app.SetCustomTitleBar(true));
        Assert.True(app.CustomTitleBar);
        Assert.True(app.Window.CustomTitleBar);
        Assert.True(app.Ui.HasCustomTitleBar);
        Assert.True(app.Frame());
        using (app.Ui.TitleBar("main", "Runtime switch"))
        { }
        Assert.True(app.Frame());   // CUI has now laid out the preceding frame.
        Assert.Equal(Win32.HtCaption, HitClient(app.NativeWindow, 30, 18));

        Assert.True(app.SetCustomTitleBar(false));
        Assert.False(app.CustomTitleBar);
        Assert.False(app.Window.CustomTitleBar);
        Assert.False(app.Ui.HasCustomTitleBar);
        Assert.NotEqual(Win32.HtCaption, HitClient(app.NativeWindow, 30, 18));
    }
}
