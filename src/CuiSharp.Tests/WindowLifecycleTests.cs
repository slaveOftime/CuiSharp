using CuiSharp.Hosting;

namespace CuiSharp.Tests;

/// <summary>
/// Closing and Closed are the hooks that let an app read its window before CUI frees it. They need a
/// real window procedure, so the tests here open a hidden window on Windows and run isolated with
/// every other test that drives a window.
/// </summary>
[Collection("ProcessWindowState")]
public class WindowLifecycleTests
{
    [Fact]
    public void ClosingCanKeepTheWindowOpenAndDisposeAnnouncesTheCloseOnce()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        bool veto = true;
        int announced = 0;
        WindowPlacement? final = null;
        using CuiApp? app = CuiApp.Create(new CuiAppOptions
        {
            Title = "LifecycleVeto",
            Width = 420,
            Height = 320,
            Hidden = true,
            Renderer = Renderer.Software,
            Closing = _ => !veto,
            Closed = placement =>
            {
                announced++;
                final = placement;
            },
        });
        Assert.NotNull(app);
        Assert.True(app.Frame());

        app.RequestClose();
        Assert.True(app.Frame());
        Assert.Equal(0, announced);

        veto = false;
        app.RequestClose();
        Assert.False(app.Frame());
        Assert.Equal(0, announced);

        // The loop has ended but the window is still there: Dispose destroys it, and the app hears
        // about the close exactly once, with the size it had.
        app.Dispose();
        Assert.Equal(1, announced);
        Assert.NotNull(final);
        Assert.Equal(420, final!.Value.Width);
        Assert.Equal(320, final!.Value.Height);
    }

    [Fact]
    public void ARunningWindowAnnouncesItsCloseBeforeCuiFreesTheApp()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        int announced = 0;
        WindowPlacement? final = null;
        int frames = 0;
        int abandoned = 0;
        CuiWindow? window = null;
        using Timer watchdog = new(_ =>
        {
            Volatile.Write(ref abandoned, 1);
            try
            {
                window?.RequestClose();
            }
            catch (ObjectDisposedException)
            {
            }
        }, null, TimeSpan.FromSeconds(10), System.Threading.Timeout.InfiniteTimeSpan);

        int code = CuiApp.Run(new CuiAppOptions
        {
            Title = "LifecycleRun",
            Width = 460,
            Height = 340,
            Hidden = true,
            Renderer = Renderer.Software,
            WindowCreated = created => window = created,
            // Refused twice, then allowed: the veto is the app's answer, not a one-time flag.
            Closing = _ => Volatile.Read(ref frames) >= 4 || Volatile.Read(ref abandoned) == 1,
            Closed = placement =>
            {
                announced++;
                final = placement;
            },
        }, ui =>
        {
            frames++;

            // A wakeup per frame keeps the loop drawing, so the refused close is followed by more
            // frames: the veto has to leave the window running, not merely report a boolean.
            if (frames < 8)
            {
                ui.RequestWakeup(0.02f);
            }

            if (frames == 2 || frames == 6)
            {
                window!.RequestClose();
            }
        });

        Assert.Equal(0, code);
        Assert.Equal(0, Volatile.Read(ref abandoned));
        Assert.Equal(1, announced);
        Assert.NotNull(final);
        Assert.Equal(460, final!.Value.Width);
        Assert.Equal(340, final!.Value.Height);
    }

    [Fact]
    public void AClosedPlacementIsTheOneTheStoreWants()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = Directory.CreateTempSubdirectory("cui-lifecycle-").FullName;
        try
        {
            WindowPlacementStore store = new(Path.Combine(directory, "window.txt"));
            using CuiApp? app = CuiApp.Create(new CuiAppOptions
            {
                Title = "LifecycleStore",
                Width = 500,
                Height = 360,
                Hidden = true,
                Renderer = Renderer.Software,
                Closed = store.Closed,
            });
            Assert.NotNull(app);
            Assert.True(app.Frame());

            app.Dispose();

            Assert.Equal(500, store.SavedPlacement!.Value.Width);
            Assert.Equal(360, store.SavedPlacement!.Value.Height);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ObservingAFrameSavesTheWindowWithoutAClose()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = Directory.CreateTempSubdirectory("cui-lifecycle-").FullName;
        try
        {
            string path = Path.Combine(directory, "window.txt");
            WindowPlacementStore store = new(path) { SettleSeconds = 0f };
            using CuiApp? app = CuiApp.Create(new CuiAppOptions
            {
                Title = "LifecycleObserve",
                Width = 480,
                Height = 330,
                Hidden = true,
                Renderer = Renderer.Software,
            });
            Assert.NotNull(app);
            Assert.True(app.Frame());

            // The store reads the frame's own window, so an app that never closes still leaves the
            // placement behind: this is the save a logoff or a crash would otherwise lose.
            store.Observe(app.Ui);

            Assert.True(File.Exists(path));
            Assert.Equal(480, store.SavedPlacement!.Value.Width);
            Assert.Equal(330, store.SavedPlacement!.Value.Height);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ASavedPlacementOpensTheWindowAtItsOwnSize()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string directory = Directory.CreateTempSubdirectory("cui-lifecycle-").FullName;
        try
        {
            WindowPlacementStore store = new(Path.Combine(directory, "window.txt"));
            Assert.True(store.Save(new WindowPlacement(120, 90, 640, 480, WindowState.Normal, true)));

            // The app's own width and height are only what a first run opens with: the placement is
            // the whole record, so the size it carries wins over them (issue 49).
            using CuiApp? app = CuiApp.Create(new CuiAppOptions
            {
                Title = "LifecycleRestore",
                Width = 900,
                Height = 700,
                Hidden = true,
                Renderer = Renderer.Software,
                Placement = store.Placement,
            });
            Assert.NotNull(app);
            Assert.True(app.Frame());

            Assert.True(app.TryGetPlacement(out WindowPlacement opened));
            Assert.Equal(640, opened.Width);
            Assert.Equal(480, opened.Height);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
