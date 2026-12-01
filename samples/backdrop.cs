#:project ../src/CuiSharp/CuiSharp.csproj
#:property PublishAot=true
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property OutputType=WinExe
#:property CuiSharpStaticLink=true
#:property DebugType=none
#:property DebugSymbols=false
#:property AllowedReferenceRelatedFileExtensions=.none

// Window backdrops, the CuiSharp twin of CUI's examples/backdrop.c: the platform's window, sidebar
// and popover materials, a blur that follows focus, one that stays when unfocused, and a
// translucent background. Press 1-7 or click a button to switch. CUI_BACKDROP=... picks one at
// startup (window, sidebar, popover, blur, blur-always, translucent, none; the Windows names mica,
// mica-alt, acrylic, acrylic-legacy and transparent are accepted too).
//
// This one references the CuiSharp project in this repository instead of the published package, so
// it always runs against the native build in native/: run it from the repository root with
//
//     dotnet run samples/backdrop.cs
//
// and publish it with
//
//     dotnet publish -c Release -o . samples/backdrop.cs
//
// which leaves one self-contained executable: CuiSharpStaticLink links native/cui.lib into it, the
// way the package's build targets link stock.cs. Without that property a project-reference publish
// loads cui.dll from beside the executable instead, so both files travel together.
//
// Press D to switch themes or T to switch title bars on Windows. Set CUI_CUSTOM_TITLE_BAR=1 to
// start with the app-drawn title bar. Alt+F4 also closes the window when a fallback has no caption.

using CuiSharp;

return BackdropDemo.Run();

internal sealed class BackdropDemo
{
    private Backdrop _requested;
    private float _opacity = 191;
    private bool _captionUnavailable;

    private BackdropDemo() { }

    public CuiAppOptions Options { get; } = new()
    {
        Title = "CUI backdrop",
        Width = 540,
        Height = 420,
        FollowSystemTheme = true,
        Opacity = 191,
        CustomTitleBar = Environment.GetEnvironmentVariable("CUI_CUSTOM_TITLE_BAR") == "1",
        Backdrop = RequestedFromEnvironment(),
    };

    public static Backdrop RequestedFromEnvironment() =>
        (Environment.GetEnvironmentVariable("CUI_BACKDROP") ?? "window").ToLowerInvariant() switch
        {
            "window" or "mica" => Backdrop.Window,
            "sidebar" or "mica-alt" => Backdrop.Sidebar,
            "popover" or "acrylic" => Backdrop.Popover,
            "blur" => Backdrop.Blur,
            "blur-always" or "acrylic-legacy" => Backdrop.BlurAlways,
            "translucent" or "transparent" => Backdrop.Translucent,
            "none" => Backdrop.None,
            _ => Backdrop.Window,
        };

    public static int Run()
    {
        var demo = new BackdropDemo();
        demo._requested = demo.Options.Backdrop;
        return CuiApp.Run(demo.Options, demo.Draw);
    }

    public void Draw(Ui ui)
    {
        if (ui.Window is not { } window) return;

        bool custom = ui.HasCustomTitleBar;
        if (custom)
        {
            using (ui.TitleBar("title", "CUI backdrop")) { }
        }

        bool dark = ui.Theme == Theme.Dark;
        bool toggleTheme = ui.KeyPressed(Key.D);
        bool toggleCaption = ui.KeyPressed(Key.T);
        Backdrop? next = null;
        if (ui.KeyPressed(Key.D1)) next = Backdrop.Window;
        if (ui.KeyPressed(Key.D2)) next = Backdrop.Sidebar;
        if (ui.KeyPressed(Key.D3)) next = Backdrop.Popover;
        if (ui.KeyPressed(Key.D4)) next = Backdrop.Translucent;
        if (ui.KeyPressed(Key.D5)) next = Backdrop.None;
        if (ui.KeyPressed(Key.D6)) next = Backdrop.BlurAlways;
        if (ui.KeyPressed(Key.D7)) next = Backdrop.Blur;

        Backdrop current = window.Backdrop;   // the role in use after fallback

        using (ui.Column(new Box { Pad = 24, Gap = 12, Width = Size.Fill }))
        {
            ui.Heading("Window backdrop");
            ui.Secondary("The platform material shows through the window's background.");
            using (ui.Row(new Box { Gap = 8 }))
            {
                if (ui.Button("Window", Mode(current, Backdrop.Window))) next = Backdrop.Window;
                if (ui.Button("Sidebar", Mode(current, Backdrop.Sidebar))) next = Backdrop.Sidebar;
                if (ui.Button("Popover", Mode(current, Backdrop.Popover))) next = Backdrop.Popover;
            }
            using (ui.Row(new Box { Gap = 8 }))
            {
                if (ui.Button("Blur", Mode(current, Backdrop.Blur))) next = Backdrop.Blur;
                if (ui.Button("Blur (always)", Mode(current, Backdrop.BlurAlways))) next = Backdrop.BlurAlways;
                if (ui.Button("Translucent", Mode(current, Backdrop.Translucent))) next = Backdrop.Translucent;
            }
            using (ui.Row(new Box { Gap = 8 }))
            {
                if (ui.Button("Opaque", Mode(current, Backdrop.None))) next = Backdrop.None;
                if (ui.Button("Dark theme", new ButtonOpts
                    {
                        Selected = dark,
                        Tooltip = "Toggle light or dark theme",
                        Shortcut = "D",
                    }))
                {
                    toggleTheme = true;
                }
                if (ui.Button("Custom title bar", new ButtonOpts
                    {
                        Selected = custom,
                        Tooltip = "Toggle native or custom title bar",
                        Shortcut = "T",
                    }))
                {
                    toggleCaption = true;
                }
            }
            ui.Label($"Current: {Name(current)} (press 1-7)");
            if (_captionUnavailable) ui.Secondary("The native title bar is unavailable in this mode.");
            if (_requested != current) ui.Label($"{Name(_requested)} is not available for this window.");
            if (current == Backdrop.Translucent)
            {
                ui.Slider("Opacity", ref _opacity, 0, 255, new SliderOpts { Format = "%.0f" });
                window.Opacity = (byte)_opacity;
            }
            if (!custom && current is Backdrop.Translucent or Backdrop.BlurAlways)
                ui.Secondary("Alt+F4 closes the window, including when a fallback has no system title bar.");
        }

        if (toggleTheme)
        {
            window.SetFollowSystemTheme(false);
            ui.Theme = dark ? Theme.Light : Theme.Dark;
        }
        if (next is Backdrop requested)
        {
            _requested = requested;
            window.SetBackdrop(requested);
            _captionUnavailable = false;
        }
        if (toggleCaption) _captionUnavailable = !window.SetCustomTitleBar(!custom);
    }

    private static ButtonOpts Mode(Backdrop current, Backdrop mode) => new()
    {
        Variant = current == mode ? ButtonVariant.Primary : ButtonVariant.Default,
    };

    private static string Name(Backdrop backdrop) => backdrop switch
    {
        Backdrop.Window => "Window",
        Backdrop.Sidebar => "Sidebar",
        Backdrop.Popover => "Popover",
        Backdrop.Blur => "Blur",
        Backdrop.BlurAlways => "Blur (always)",
        Backdrop.Translucent => "Translucent",
        _ => "Opaque",
    };
}
