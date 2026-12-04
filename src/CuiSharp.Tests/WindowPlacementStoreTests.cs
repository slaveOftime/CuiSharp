using CuiSharp.Hosting;

namespace CuiSharp.Tests;

/// <summary>
/// The window-placement file: what a second run reads back, and where a saved place lands when the
/// desktop has changed. The restore rule is pure, so the monitor cases below run with monitors the
/// test invents rather than with whatever display the machine happens to have.
/// </summary>
public class WindowPlacementStoreTests
{
    [Fact]
    public void APersistedPlacementComesBackWithItsSizeAndState()
    {
        string directory = Directory.CreateTempSubdirectory("cui-placement-").FullName;
        try
        {
            string path = Path.Combine(directory, "nested", "window.txt");
            WindowPlacementStore first = new(path);
            Assert.Null(first.Placement);
            Assert.Null(first.SavedPlacement);

            Assert.True(first.Save(new WindowPlacement(140, 120, 520, 380, WindowState.Maximized, true)));

            // The write goes through a temporary beside the destination, so nothing is left behind.
            Assert.False(File.Exists(path + ".tmp"));

            WindowPlacementStore second = new(path);
            WindowPlacement saved = second.SavedPlacement!.Value;
            Assert.Equal(140, saved.X);
            Assert.Equal(120, saved.Y);
            Assert.Equal(520, saved.Width);
            Assert.Equal(380, saved.Height);
            Assert.Equal(WindowState.Maximized, saved.State);
            WindowPlacement restored = second.Placement!.Value;
            Assert.Equal(520, restored.Width);
            Assert.Equal(380, restored.Height);
            Assert.Equal(WindowState.Maximized, restored.State);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ASaveWithoutASizeIsRefused()
    {
        string directory = Directory.CreateTempSubdirectory("cui-placement-").FullName;
        try
        {
            string path = Path.Combine(directory, "window.txt");
            WindowPlacementStore store = new(path);

            Assert.False(store.Save(new WindowPlacement(10, 10, 0, 0)));
            Assert.False(File.Exists(path));
            Assert.Null(store.Placement);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AFileThisBuildDoesNotUnderstandIsANewStart()
    {
        string directory = Directory.CreateTempSubdirectory("cui-placement-").FullName;
        try
        {
            string path = Path.Combine(directory, "window.txt");

            File.WriteAllText(path, "version=99\nwidth=500\nheight=400\n");
            Assert.Null(new WindowPlacementStore(path).Placement);

            File.WriteAllText(path, "{ not json at all");
            Assert.Null(new WindowPlacementStore(path).Placement);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AWindowFollowsTheMonitorItWasSavedOn()
    {
        // Saved when the display sat at the desktop origin, restored after it moved right: the offset
        // from the monitor, not the absolute pixel, is what carries the window along.
        MonitorInfo moved = Monitor("\\\\.\\DISPLAY2", x: 1920, y: 0, width: 1280, height: 1024);

        WindowPlacement restored = WindowPlacementStore.Restore(
            new WindowPlacement(100, 120, 800, 600, WindowState.Normal, true),
            moved.Id,
            monitorX: 0,
            monitorY: 0,
            [moved]);

        Assert.Equal(2020, restored.X);
        Assert.Equal(120, restored.Y);
        Assert.Equal(800, restored.Width);
        Assert.Equal(600, restored.Height);
        Assert.True(restored.HasPosition);
    }

    [Fact]
    public void ADisplayThatIsGoneKeepsTheSizeAndLetsTheSystemPlaceTheWindow()
    {
        MonitorInfo onlyScreen = Monitor("\\\\.\\DISPLAY1", x: 0, y: 0, width: 1280, height: 1024);

        WindowPlacement restored = WindowPlacementStore.Restore(
            new WindowPlacement(4000, 500, 800, 600, WindowState.Normal, true),
            "\\\\.\\DISPLAY9",
            monitorX: 0,
            monitorY: 0,
            [onlyScreen]);

        Assert.False(restored.HasPosition);
        Assert.Equal(800, restored.Width);
        Assert.Equal(600, restored.Height);
    }

    [Fact]
    public void ASavedPlaceIsPulledBackSoAStripOfTheWindowStaysOnTheWorkArea()
    {
        MonitorInfo screen = Monitor("\\\\.\\DISPLAY1", x: 0, y: 0, width: 1280, height: 1024, workHeight: 960);

        WindowPlacement beyond = WindowPlacementStore.Restore(
            new WindowPlacement(5000, 5000, 600, 400, WindowState.Normal, true),
            screen.Id,
            0,
            0,
            [screen]);
        Assert.Equal(1280 - 160, beyond.X);
        Assert.Equal(960 - 80, beyond.Y);
        Assert.True(beyond.HasPosition);

        WindowPlacement above = WindowPlacementStore.Restore(
            new WindowPlacement(-900, -900, 600, 400, WindowState.Normal, true),
            screen.Id,
            0,
            0,
            [screen]);
        // Off the left edge is pulled back until the strip is on the work area, which still leaves
        // the window hanging over it; off the top is pulled down to the caption.
        Assert.Equal(160 - 600, above.X);
        Assert.Equal(0, above.Y);
    }

    [Fact]
    public void AWindowTheUserLeftOverTheLeftEdgeStaysThere()
    {
        MonitorInfo screen = Monitor("\\\\.\\DISPLAY1", x: 0, y: 0, width: 1280, height: 1024);

        WindowPlacement overhanging = WindowPlacementStore.Restore(
            new WindowPlacement(-300, 100, 600, 400, WindowState.Normal, true),
            screen.Id,
            0,
            0,
            [screen]);

        Assert.Equal(-300, overhanging.X);
        Assert.Equal(100, overhanging.Y);
    }

    [Fact]
    public void TheStripKeptVisibleIsScaledByTheDisplayDpi()
    {
        // A work area is in pixels and the saved size is in points: on a 150% display the 160 point
        // strip is 240 pixels, and a 800 point window is 1200 pixels wide there.
        MonitorInfo dense = Monitor("\\\\.\\DISPLAY1", x: 0, y: 0, width: 1920, height: 1080, dpiScale: 1.5f);

        WindowPlacement restored = WindowPlacementStore.Restore(
            new WindowPlacement(9000, 9000, 800, 600, WindowState.Normal, true),
            dense.Id,
            0,
            0,
            [dense]);

        Assert.Equal(1920 - 240, restored.X);
        Assert.Equal(1080 - 120, restored.Y);
        Assert.True(restored.HasPosition);
    }

    [Fact]
    public void WithoutMonitorSupportTheSavedPlaceIsPassedThrough()
    {
        // A Windows placement handed to a machine whose monitor API is not implemented: guessing
        // would only move the window to a wrong pixel, so the record goes back as it came.
        WindowPlacement restored = WindowPlacementStore.Restore(
            new WindowPlacement(140, 120, 520, 380, WindowState.Maximized, true),
            "\\\\.\\DISPLAY2",
            monitorX: 1920,
            monitorY: 0,
            []);

        Assert.Equal(140, restored.X);
        Assert.Equal(120, restored.Y);
        Assert.Equal(520, restored.Width);
        Assert.Equal(380, restored.Height);
        Assert.Equal(WindowState.Maximized, restored.State);
        Assert.True(restored.HasPosition);
    }

    [Fact]
    public void APlacementWithoutAPositionIsNotMovedByTheRestore()
    {
        MonitorInfo screen = Monitor("\\\\.\\DISPLAY1", x: 0, y: 0, width: 1280, height: 1024);

        WindowPlacement restored = WindowPlacementStore.Restore(
            new WindowPlacement(900, 900, 520, 380, WindowState.Normal, false),
            null,
            0,
            0,
            [screen]);

        Assert.False(restored.HasPosition);
        Assert.Equal(900, restored.X);
        Assert.Equal(520, restored.Width);
    }

    [Fact]
    public void FlushingWithNothingObservedWritesNothing()
    {
        string directory = Directory.CreateTempSubdirectory("cui-placement-").FullName;
        try
        {
            string path = Path.Combine(directory, "window.txt");
            WindowPlacementStore store = new(path);

            store.Closed(null);

            Assert.False(store.Flush());
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static MonitorInfo Monitor(
        string id,
        int x,
        int y,
        int width,
        int height,
        int workHeight = 0,
        float dpiScale = 1f) => new()
        {
            Id = id,
            Name = id,
            IsPrimary = x == 0 && y == 0,
            Bounds = new ScreenRectangle(x, y, width, height),
            WorkArea = new ScreenRectangle(x, y, width, workHeight > 0 ? workHeight : height),
            DpiScale = dpiScale,
        };
}
