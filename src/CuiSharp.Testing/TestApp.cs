using CuiSharp.Hosting;

namespace CuiSharp.Testing;

/// <summary>
/// A windowless CuiSharp app for tests. Same thing as <see cref="HeadlessApp"/>, under the name
/// a test wants to read:
/// </summary>
/// <example><code>
/// using var app = TestApp.Start(new CounterPage(), 800, 600);
/// app.FindButton("Add").Click();
/// Assert.Equal(1, page.Count);
/// Assert.Empty(app.Faults);
/// Assert.True(app.PaintedAnything());
/// </code></example>
/// <remarks>
/// The driving is done by the framework, not here, because an agent needs the same app:
/// <c>dotnet cui tree</c> drives a real process through <see cref="HeadlessLoop"/>, and a test
/// drives the same class in memory.
/// </remarks>
public sealed class TestApp : HeadlessApp
{
    private TestApp(CuiSurface surface, Component? root, DrawFn? draw = null) : base(surface, root, draw) { }

    /// <summary>Starts a draw callback with the default reading direction.</summary>
    // Keep the pre-direction CLR signatures without ambiguous optional-argument calls.
    public static new TestApp Start(
        DrawFn draw,
        int width,
        int height,
        float scale,
        Theme theme,
        Accent accent,
        bool loadSystemCjk) => Start(draw, width, height, scale, theme, accent, loadSystemCjk, Direction.Inherit);

    /// <summary>Starts a harness that draws <paramref name="draw"/> for every frame.</summary>
    /// <param name="draw">Drawn once per frame.</param>
    /// <param name="width">Logical width in points.</param>
    /// <param name="height">Logical height in points.</param>
    /// <param name="scale">Device pixels per point.</param>
    /// <param name="theme">The theme the surface starts with.</param>
    /// <param name="accent">The accent the surface starts with.</param>
    /// <param name="loadSystemCjk">Load the system's CJK face at creation, as <see cref="CuiAppOptions.LoadSystemCjk"/> does for a window.</param>
    /// <param name="direction">Base reading direction inherited by the whole frame, as <see cref="CuiAppOptions.Direction"/> does for a window.</param>
    public static new TestApp Start(
        DrawFn draw,
        int width = 1024,
        int height = 768,
        float scale = 1f,
        Theme theme = Theme.Light,
        Accent accent = Accent.Neutral,
        bool loadSystemCjk = false,
        Direction direction = Direction.Inherit)
    {
        ArgumentNullException.ThrowIfNull(draw);
        TestApp app = new(
            CuiSurface.Create(width, height, scale, theme: theme, accent: accent, loadSystemCjk: loadSystemCjk, direction: direction),
            root: null, draw);
        app.Frame();
        return app;
    }

    /// <summary>Starts a component with the default reading direction.</summary>
    public static new TestApp Start(
        Component root,
        int width,
        int height,
        float scale,
        Theme theme,
        Accent accent,
        bool loadSystemCjk) => Start(root, width, height, scale, theme, accent, loadSystemCjk, Direction.Inherit);

    /// <summary>Starts a harness around one component, initializing it the way the host does.</summary>
    /// <param name="root">The component to draw.</param>
    /// <param name="width">Logical width in points.</param>
    /// <param name="height">Logical height in points.</param>
    /// <param name="scale">Device pixels per point.</param>
    /// <param name="theme">The theme the surface starts with.</param>
    /// <param name="accent">The accent the surface starts with.</param>
    /// <param name="loadSystemCjk">Load the system's CJK face at creation, as <see cref="CuiAppOptions.LoadSystemCjk"/> does for a window.</param>
    /// <param name="direction">Base reading direction inherited by the whole frame, as <see cref="CuiAppOptions.Direction"/> does for a window.</param>
    public static new TestApp Start(
        Component root,
        int width = 1024,
        int height = 768,
        float scale = 1f,
        Theme theme = Theme.Light,
        Accent accent = Accent.Neutral,
        bool loadSystemCjk = false,
        Direction direction = Direction.Inherit)
    {
        ArgumentNullException.ThrowIfNull(root);
        TestApp app = new(
            CuiSurface.Create(width, height, scale, theme: theme, accent: accent, loadSystemCjk: loadSystemCjk, direction: direction), root);
        app.Frame();
        return app;
    }
}
