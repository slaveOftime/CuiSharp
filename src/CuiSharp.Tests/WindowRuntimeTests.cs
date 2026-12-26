using System.Diagnostics;
using System.Runtime.InteropServices;
using CuiSharp.Hosting;
using CuiSharp.Interop;

namespace CuiSharp.Tests;

// CI without a display reports a real skip. The Linux window leg opts in after supplying one.
internal class DesktopFactAttribute : FactAttribute
{
    internal static bool CanRun => OperatingSystem.IsWindows()
        || Environment.GetEnvironmentVariable("CUISHARP_WINDOW_TESTS") == "1";

    public DesktopFactAttribute()
    {
        if (!CanRun)
        {
            Skip = "Requires a desktop display; set CUISHARP_WINDOW_TESTS=1 on a display-enabled runner.";
        }
    }
}

internal sealed class DesktopTheoryAttribute : TheoryAttribute
{
    public DesktopTheoryAttribute()
    {
        if (!DesktopFactAttribute.CanRun)
        {
            Skip = "Requires a desktop display; set CUISHARP_WINDOW_TESTS=1 on a display-enabled runner.";
        }
    }
}

internal sealed class WindowsFactAttribute : DesktopFactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Requires Win32 window messages.";
        }
    }
}

internal sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Requires Win32 platform services.";
        }
    }
}

internal sealed class WaylandFactAttribute : DesktopFactAttribute
{
    public WaylandFactAttribute()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("CUISHARP_TEST_BACKEND") != "wayland")
        {
            Skip = "Requires the isolated Wayland compositor fixture.";
        }
    }
}

internal sealed class X11FactAttribute : DesktopFactAttribute
{
    public X11FactAttribute()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("CUISHARP_TEST_BACKEND") == "wayland")
        {
            Skip = "Requires an X11 desktop.";
        }
    }
}

[Collection("ProcessWindowState")]
public sealed partial class WindowRuntimeTests
{
    [DesktopTheory]
    [InlineData("startup")]
    [InlineData("draw")]
    [InlineData("closing")]
    [InlineData("closed")]
    public void CallbackFailuresLeaveNoNativeWindowOrWakeBehind(string callback)
    {
        InvalidOperationException failure = new("callback failure");
        CuiWindow? window = null;
        int closed = 0;
        Exception? caught = Record.Exception(() => CuiApp.Run(new CuiAppOptions
        {
            Hidden = true,
            Renderer = Renderer.Software,
            WindowCreated = created =>
            {
                window = created;
                if (callback == "startup")
                {
                    throw failure;
                }
            },
            Closing = _ => callback == "closing" ? throw failure : true,
            Closed = _ =>
            {
                closed++;
                if (callback == "closed")
                {
                    throw failure;
                }
            },
        }, ui =>
        {
            using (ui.Column())
            {
                ui.Label("before failure");
                if (callback == "draw")
                {
                    throw failure;
                }
            }
            ui.Window!.RequestClose();
        }));

        Assert.Same(failure, caught);
        Assert.NotNull(window);
        Assert.Equal(0, window.NativeWindow);
        Assert.False(window.Wake!.Wake());
        Assert.Equal(1, closed);
        Assert.False(HotReloadWake.Wake());
    }

    [DesktopFact]
    public void CloseRequestsCoalesceAndCaptureTheFinalPlacementInsteadOfTheFirstFrame()
    {
        int requests = 0, closed = 0, frames = 0;
        WindowPlacement? placement = null;
        CuiWindow? window = null;
        int code = CuiApp.Run(new CuiAppOptions
        {
            // X11 records restored bounds only for mapped windows, not hidden test windows.
            Hidden = OperatingSystem.IsWindows(),
            Renderer = Renderer.Software,
            Width = 420,
            Height = 320,
            WindowCreated = created => window = created,
            Closing = _ => ++requests > 1,
            Closed = final =>
            {
                Assert.Equal(0, window!.NativeWindow);
                closed++;
                placement = final;
            },
        }, ui =>
        {
            frames++;
            ui.Label("still alive after veto");
            CuiWindow current = ui.Window!;
            if (frames == 1)
            {
                current.SetSize(620, 450);
                current.RequestClose();
                current.RequestClose();
            }
            else if (current.TryGetPlacement(out WindowPlacement observed)
                && observed.Width == 620 && observed.Height == 450 || frames > 40)
            {
                current.RequestClose();
                current.RequestClose();
            }
            else
            {
                ui.RequestWakeup(0.01f);
            }
        });

        Assert.Equal(0, code);
        Assert.InRange(frames, 2, 40);
        Assert.Equal(2, requests);
        Assert.Equal(1, closed);
        Assert.NotNull(placement);
        Assert.Equal(620, placement.Value.Width);
        Assert.Equal(450, placement.Value.Height);
    }

    [DesktopFact]
    public void AnAcceptedCloseDoesNotPresentAnEmptyExtraFrame()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cui-close-frame-{Guid.NewGuid():N}.png");
        string? screenshot = Environment.GetEnvironmentVariable("CUI_SCREENSHOT");
        string? screenshotFrames = Environment.GetEnvironmentVariable("CUI_SCREENSHOT_FRAMES");
        int drawn = 0, decisions = 0;
        try
        {
            // CUI captures after the second present. A close accepted at the second frame's
            // boundary must destroy directly, not present that unbuilt frame as a blank flash.
            Environment.SetEnvironmentVariable("CUI_SCREENSHOT", path);
            Environment.SetEnvironmentVariable("CUI_SCREENSHOT_FRAMES", "2");
            int code = CuiApp.Run(new CuiAppOptions
            {
                Hidden = true,
                Renderer = Renderer.Software,
                Closing = _ => { decisions++; return true; },
            }, ui =>
            {
                drawn++;
                ui.Label("the last complete frame");
                ui.Window!.RequestClose();
            });

            Assert.Equal(0, code);
            Assert.Equal(1, drawn);
            Assert.Equal(1, decisions);
            Assert.False(File.Exists(path), "an unbuilt close frame was presented and captured");
        }
        finally
        {
            Environment.SetEnvironmentVariable("CUI_SCREENSHOT", screenshot);
            Environment.SetEnvironmentVariable("CUI_SCREENSHOT_FRAMES", screenshotFrames);
            File.Delete(path);
        }
    }

    [DesktopFact]
    public void AnEndedManualLoopCannotCaptureOrBeginAnotherFrame()
    {
        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Renderer = Renderer.Software,
            Closing = _ => true,
        });
        Assert.NotNull(app);
        Assert.True(app.Frame());
        app.Ui.Label("completed frame");
        Assert.True(app.Frame());
        app.Ui.Label("last frame");
        app.RequestClose();
        Assert.False(app.Frame());
        Assert.False(app.Frame());
        // Native may have begun an unbuilt frame when interception was consumed. Its viewport
        // and the last draw data need not match, so post-loop capture must never reach native.
        Assert.False(app.Screenshot(new byte[420 * 320 * 4], 420, 320));
        Assert.True(app.TryGetPlacement(out _)); // State queries stay valid until disposal.
    }

    [DesktopFact]
    public void AStateDisposerCannotDestroyTheSameNativeAppTwice()
    {
        int freed = 0, closed = 0;
        CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Hidden = true,
            Renderer = Renderer.Software,
            Closed = _ => closed++,
        });
        Assert.NotNull(app);
        Assert.True(app.Frame());
        app.Ui.State<int>("owned", () =>
        {
            freed++;
            app.Dispose();
        })[0] = 7;

        app.Dispose();
        Assert.Equal(1, freed);
        Assert.Equal(1, closed);
        Assert.Equal(0, app.NativeWindow);
        Assert.False(app.Window.Wake!.Wake());
    }

    [DesktopFact]
    public void ALongIntervalWorkerCompletionInterruptsTheNativeWait()
    {
        using TaskCompletionSourceScope completion = new();
        using Progressive<string> operation = new((_, publish) => completion.Work(publish)) { FrameRate = 0.001f };
        using CuiApp? app = CuiApp.Create(new CuiAppOptions { Hidden = true, Renderer = Renderer.Software });
        Assert.NotNull(app);
        Assert.True(app.Frame());
        using (app.Ui.FrameState.EnterDraw(app.Ui.Handle, window: true))
        {
            operation.Run();
        }
        app.Ui.Label("waiting");
        // Present startup messages, then enter a wait whose operation timer is 1000 seconds.
        for (int i = 0; i < 3; i++)
        {
            app.Ui.RequestWakeup(0.001f);
            Assert.True(app.Frame());
            app.Ui.Label("waiting");
        }

        Task worker = Task.Run(async () =>
        {
            await Task.Delay(100);
            completion.Finish();
        });
        using Timer watchdog = new(_ => app.RequestClose(), null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
        Stopwatch clock = Stopwatch.StartNew();
        Assert.True(app.Frame(), "the watchdog closed the app because completion did not wake it");
        worker.GetAwaiter().GetResult();
        // A system expose may wake first. Keep driving until the completion has actually arrived.
        while (operation.IsRunning && clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            app.Ui.Label("waiting");
            Assert.True(app.Frame());
        }
        Assert.False(operation.IsRunning);
        Assert.Equal("completed", operation.Latest);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), "a completion waited for the long frame-rate timer");
    }

    [DesktopFact]
    public void AReloadNotificationWakesTheOwningNativeAppWithoutInput()
    {
        using CuiApp? app = CuiApp.Create(new CuiAppOptions { Hidden = true, Renderer = Renderer.Software });
        Assert.NotNull(app);
        for (int i = 0; i < 3; i++)
        {
            Assert.True(app.Frame());
            app.Ui.Label("idle reload probe");
            app.Ui.RequestWakeup(0.001f);
        }

        long reloads = HotReloadWake.Reloads;
        using Timer watchdog = new(_ => app.RequestClose(), null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
        Task reload = Task.Run(async () =>
        {
            await Task.Delay(100);
            HotReloadWake.UpdateApplication(null);
        });
        Stopwatch clock = Stopwatch.StartNew();
        do
        {
            Assert.True(app.Frame(), "the watchdog closed the app because reload did not wake it");
            app.Ui.Label("idle reload probe");
        } while (HotReloadWake.Reloads == reloads && clock.Elapsed < TimeSpan.FromSeconds(3));

        // Notify publishes its counter before waking. Task completion happens after the wake;
        // checking IsCompleted could enter a second idle wait just as the worker returns.
        reload.GetAwaiter().GetResult();
        Assert.True(HotReloadWake.Reloads > reloads);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));
    }

    [WindowsFact]
    public void TheNativeTitleBarCloseButtonHonorsTheManagedVeto()
    {
        int requests = 0, frames = 0;
        uint closeId = 0;
        int code = CuiApp.Run(new CuiAppOptions
        {
            Width = 420,
            Height = 320,
            Hidden = true,
            Renderer = Renderer.Software,
            Continuous = true,
            CustomTitleBar = true,
            Closing = _ => ++requests > 1,
        }, ui =>
        {
            ui.TitleBar("Native close");
            if (frames == 0)
            {
                using IdScope id = ui.Id("#window-title-bar");
                closeId = ui.MakeId("#close");
            }
            // Inject only after native paint, as the live frame-callback boundary does.
            // Real mouse capture on a hidden window can send WM_MOUSELEAVE before the up.
            Native.EndFrame(ui.Handle);
            RectF close = ui.RectOf(closeId);
            if (frames == 1)
            {
                Assert.True(close.W > 0 && close.H > 0);
                Native.InputMouseMove(ui.Handle, close.X + close.W / 2, close.Y + close.H / 2);
                Native.InputMouseButton(ui.Handle, MouseButton.Left, 1);
            }
            else if (frames == 2)
            {
                Native.InputMouseButton(ui.Handle, MouseButton.Left, 0);
            }
            if (requests == 1 || frames > 10)
            {
                ui.Window!.RequestClose();
            }
            frames++;
        });

        Assert.Equal(0, code);
        Assert.Equal(2, requests);
        Assert.InRange(frames, 4, 6);
    }

    private sealed class TaskCompletionSourceScope : IDisposable
    {
        private readonly TaskCompletionSource _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal async Task Work(Action<string> publish)
        {
            await _finish.Task;
            publish("completed");
        }

        internal void Finish() => _finish.TrySetResult();
        public void Dispose() => Finish();
    }

    [WaylandFact]
    public void TheWaylandFixtureCreatesAndPaintsAnActualWaylandWindow()
    {
        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "Wayland backend fixture",
            Renderer = Renderer.Software,
            Width = 420,
            Height = 240,
        });
        Assert.NotNull(app);
        Assert.Equal("wayland", app.Backend);
        Assert.NotEqual(0, app.NativeWindow);
        Assert.NotEqual(0, app.NativeDisplay);
        Assert.True(app.Frame());
        app.Ui.Label("Native Wayland frame");
        byte[] pixels = new byte[420 * 240 * 4];
        Assert.True(app.Screenshot(pixels, 420, 240));
        bool varied = false;
        for (int i = 4; i < pixels.Length; i += 4)
        {
            varied |= pixels[i] != pixels[0] || pixels[i + 1] != pixels[1] || pixels[i + 2] != pixels[2];
        }

        Assert.True(varied, "the Wayland screenshot must contain more than its background");
        app.Quit();
        Assert.False(app.Frame());
    }

    [X11Fact]
    public void LinuxDesktopIdentityReachesTheX11Window()
    {
        const string id = "org.example.CuiSharpPhaseOne";
        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            AppId = id,
            Hidden = true,
            Renderer = Renderer.Software,
        });
        Assert.NotNull(app);
        Assert.Equal("x11", app.Backend);
        Assert.NotEqual(0, app.NativeDisplay);
        Assert.NotEqual(0, GetClassHint(app.NativeDisplay, app.NativeWindow, out ClassHint hint));
        try
        {
            Assert.Equal(id, Marshal.PtrToStringUTF8(hint.Name));
            Assert.Equal(id, Marshal.PtrToStringUTF8(hint.Class));
        }
        finally
        {
            Free(hint.Name);
            Free(hint.Class);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClassHint
    {
        internal nint Name;
        internal nint Class;
    }

    [LibraryImport("libX11.so.6", EntryPoint = "XGetClassHint")]
    private static partial int GetClassHint(nint display, nint window, out ClassHint hint);

    [LibraryImport("libX11.so.6", EntryPoint = "XFree")]
    private static partial int Free(nint pointer);
}
