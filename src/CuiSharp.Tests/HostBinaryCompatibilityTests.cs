using System.Reflection;
using CuiSharp.Hosting;
using CuiSharp.Testing;

namespace CuiSharp.Tests;

public class HostBinaryCompatibilityTests
{
    [Fact]
    public void APreDirectionSurfaceFactoryStillCreatesAndPaints()
    {
        Func<int, int, float, int, Theme, Accent, bool, CuiSurface> create = Factory<Func<int, int, float, int, Theme, Accent, bool, CuiSurface>>(
            typeof(CuiSurface), nameof(CuiSurface.Create),
            [typeof(int), typeof(int), typeof(float), typeof(int), typeof(Theme), typeof(Accent), typeof(bool)]);
        using CuiSurface surface = create(96, 64, 2f, 1, Theme.Dark, Accent.Violet, false);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        surface.Draw(Draw, pixels);

        Assert.Equal(96, surface.Width);
        Assert.Equal(64, surface.Height);
        Assert.Equal(2f, surface.Scale);
        Assert.Equal(Theme.Dark, surface.Ui.Theme);
        Assert.Equal(Accent.Violet, surface.Ui.Accent);
        Assert.True(surface.CommandCount > 0);
        Assert.Contains(pixels, value => value != 0);
    }

    [Fact]
    public void APreDirectionHeadlessDrawFactoryStillStartsAndRecords()
    {
        Func<DrawFn, int, int, float, Theme, Accent, bool, HeadlessApp> start = Factory<Func<DrawFn, int, int, float, Theme, Accent, bool, HeadlessApp>>(
            typeof(HeadlessApp), nameof(HeadlessApp.Start), DrawParameters);
        using HeadlessApp app = start(Draw, 96, 64, 2f, Theme.Dark, Accent.Violet, false);
        AssertFrame(app);
    }

    [Fact]
    public void APreDirectionHeadlessComponentFactoryStillInitializesAndRecords()
    {
        Func<Component, int, int, float, Theme, Accent, bool, HeadlessApp> start = Factory<Func<Component, int, int, float, Theme, Accent, bool, HeadlessApp>>(
            typeof(HeadlessApp), nameof(HeadlessApp.Start), ComponentParameters);
        using HeadlessApp app = start(new Page(), 96, 64, 2f, Theme.Dark, Accent.Violet, false);
        AssertFrame(app);
    }

    [Fact]
    public void APreDirectionTestDrawFactoryStillStartsAndRecords()
    {
        Func<DrawFn, int, int, float, Theme, Accent, bool, TestApp> start = Factory<Func<DrawFn, int, int, float, Theme, Accent, bool, TestApp>>(
            typeof(TestApp), nameof(TestApp.Start), DrawParameters);
        using TestApp app = start(Draw, 96, 64, 2f, Theme.Dark, Accent.Violet, false);
        AssertFrame(app);
    }

    [Fact]
    public void APreDirectionTestComponentFactoryStillInitializesAndRecords()
    {
        Func<Component, int, int, float, Theme, Accent, bool, TestApp> start = Factory<Func<Component, int, int, float, Theme, Accent, bool, TestApp>>(
            typeof(TestApp), nameof(TestApp.Start), ComponentParameters);
        using TestApp app = start(new Page(), 96, 64, 2f, Theme.Dark, Accent.Violet, false);
        AssertFrame(app);
    }

    private static readonly Type[] DrawParameters =
        [typeof(DrawFn), typeof(int), typeof(int), typeof(float), typeof(Theme), typeof(Accent), typeof(bool)];
    private static readonly Type[] ComponentParameters =
        [typeof(Component), typeof(int), typeof(int), typeof(float), typeof(Theme), typeof(Accent), typeof(bool)];

    // Resolve the exact entry point old binaries call, not an overload chosen by today's compiler.
    internal static T Factory<T>(Type owner, string name, Type[] parameters) where T : Delegate
    {
        MethodInfo? method = owner.GetMethod(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly, parameters);
        Assert.NotNull(method);
        return method.CreateDelegate<T>();
    }

    private static void AssertFrame(HeadlessApp app)
    {
        Assert.Equal(96, app.Surface.Width);
        Assert.Equal(64, app.Surface.Height);
        Assert.Equal(2f, app.Surface.Scale);
        Assert.Equal(Theme.Dark, app.Surface.Ui.Theme);
        Assert.Equal(Accent.Violet, app.Surface.Ui.Accent);
        Assert.True(app.Tree.Find("Legacy").Rect.W > 0);
        Assert.True(app.PaintedAnything());
        Assert.Empty(app.Faults);
    }

    private static void Draw(Ui ui) => ui.Button("Legacy");

    private sealed class Page : Component
    {
        protected override void Draw(Ui ui) => HostBinaryCompatibilityTests.Draw(ui);
    }
}
