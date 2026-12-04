namespace CuiSharp.Tests;

/// <summary>
/// Monitor identity is a Windows answer, so the assertions here run against the machine's real
/// displays there and against the documented empty answer everywhere else.
/// </summary>
public class MonitorsTests
{
    [Fact]
    public void EveryDisplayAnswersWithAStableNameAndAWorkAreaInsideIt()
    {
        // No window and no display are the same answer everywhere, by design.
        Assert.Null(Monitors.ForWindow((CuiWindow?)null));

        if (!OperatingSystem.IsWindows())
        {
            Assert.False(Monitors.IsSupported);
            Assert.Empty(Monitors.All());
            Assert.Null(Monitors.Find("\\.\\DISPLAY1"));
            Assert.Null(Monitors.ForPoint(0, 0));
            Assert.Null(Monitors.ForWindow(0));
            return;
        }

        Assert.True(Monitors.IsSupported);
        IReadOnlyList<MonitorInfo> monitors = Monitors.All();
        Assert.NotEmpty(monitors);
        Assert.Contains(monitors, monitor => monitor.IsPrimary);

        foreach (MonitorInfo monitor in monitors)
        {
            Assert.False(string.IsNullOrEmpty(monitor.Id));
            Assert.Equal(monitor.Id, monitor.Name);
            Assert.True(monitor.Bounds.Width > 0);
            Assert.True(monitor.Bounds.Height > 0);
            Assert.True(monitor.WorkArea.Width <= monitor.Bounds.Width);
            Assert.True(monitor.WorkArea.Height <= monitor.Bounds.Height);
            Assert.True(monitor.Bounds.Intersects(monitor.WorkArea));
            Assert.True(monitor.DpiScale >= 1f);
            Assert.Equal(monitor.Id, Monitors.Find(monitor.Id)!.Id);
            Assert.Equal(monitor.Id, Monitors.Find(monitor.Id.ToLowerInvariant())!.Id);
            Assert.NotNull(Monitors.ForPoint(monitor.Bounds.X + monitor.Bounds.Width / 2,
                monitor.Bounds.Y + monitor.Bounds.Height / 2));
        }
    }

    [Fact]
    public void APointOnNoDisplayHasNoAnswerUnlessTheClosestOneIsAskedFor()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Null(Monitors.ForPoint(-32000, -32000, nearest: false));
        Assert.NotNull(Monitors.ForPoint(-32000, -32000));
    }

    [Fact]
    public void ARectangleKnowsItsEdgesAndWhatItShares()
    {
        ScreenRectangle rectangle = new(0, 0, 100, 50);

        Assert.Equal(100, rectangle.Right);
        Assert.Equal(50, rectangle.Bottom);
        Assert.True(rectangle.Contains(0, 0));
        Assert.True(rectangle.Contains(99, 49));
        Assert.False(rectangle.Contains(100, 49));
        Assert.False(rectangle.Contains(99, 50));

        Assert.True(rectangle.Intersects(new ScreenRectangle(50, 25, 100, 50)));
        Assert.False(rectangle.Intersects(new ScreenRectangle(100, 0, 10, 10)));
        Assert.False(rectangle.Intersects(new ScreenRectangle(0, 50, 10, 10)));
    }
}
