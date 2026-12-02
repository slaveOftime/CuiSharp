// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@0.6.0-preview.*
#:property PublishAot=true
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property OutputType=WinExe
#:property ApplicationIcon=theme-generator.ico
#:property CuiSharpStaticLink=true
#:property DebugType=none
#:property DebugSymbols=false
#:property AllowedReferenceRelatedFileExtensions=.none

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CuiSharp;
using CuiSharp.Hosting;

// ---------------------------------------------------------------------------
// Theme Generator — edit every CUI design token live, on the window's own
// backdrop and caption, and copy out the C# that reproduces it.
//
//   run      dotnet run samples/theme-generator.cs
//   ship     dotnet publish samples/theme-generator.cs -c Release -o samples
//
//   iterate  dotnet cui tree -p samples/theme-generator.cs
//            dotnet cui png shot.png -p samples/theme-generator.cs --size 1280x840
//            dotnet cui session -p samples/theme-generator.cs --script steps.txt
//
// Design notes:
//   - Structural tokens (shape, control heights, typography, motion) are kept by
//     CUI across theme and accent switches, so both the live ThemeSpec and the
//     generated AppTheme apply them only when initialized or edited.
//   - Palette colours are overridden per mode (Light / Dark). Untouched colours
//     stay null and follow CUI's theme and active accent; touched colours are
//     pinned only in the mode you edited them in.
//   - Every number in the editor is a scrub field: drag it sideways, Shift-drag for a tenth of a
//     step, or click it to type the exact value. Sliders stay only in the preview, where one is a
//     widget under test.
//   - The code sheet reads as well as writes: edit a number in the open pane or paste a file back
//     in, press Apply, and whatever it recognises goes into the same state the left column drives.
//     A line it does not recognise is ignored, so one edited line is as good as a whole class.
//   - Ctrl+J switches light and dark; Ctrl+E opens the code sheet.
//
// Reading order from top to bottom:
//   1. Window shell: Run, Draw, Header, Body, Footer
//   2. Left editor: Window, Shape & motion, Type, Palette, Elevation sections
//   3. Right preview: Actions, Inputs, Selection, Type, Surfaces, Status cards
//   4. Code sheet, C# generator & reset actions
//   5. Design token model: ThemeSpec, ShadowLayer, ColourSlot
// ---------------------------------------------------------------------------

return ThemeGenerator.Run();

internal enum EditorSection
{
    Window,
    Shape,
    Type,
    Palette,
    Elevation,
}

/// <summary>
/// Token editor on the left, live control preview on the right, and a sheet that exports the
/// current window options and design system as paste-ready C#.
/// </summary>
internal sealed class ThemeGenerator
{
    private const string DefaultTitle = "Theme generator";
    private const int DefaultWidth = 1280;
    private const int DefaultHeight = 840;
    private const int MinimumWidth = 880;
    private const int MinimumHeight = 600;
    private const float DefaultOpacity = 235f;

    private static readonly string[] SectionNames =
    [
        "Window", "Shape and motion", "Type", "Palette", "Elevation",
    ];

    private static readonly string[] SectionIcons =
    [
        Icons.Monitor, Icons.SlidersHorizontal, Icons.Type, Icons.Palette, Icons.Layers,
    ];

    private static readonly string[] Modes = ["Light", "Dark"];
    private static readonly string[] ModeIcons = [Icons.Sun, Icons.Moon];

    private static readonly string[] AccentNames =
    [
        "Neutral", "Violet", "Blue", "Green", "Amber", "Orange", "Coral", "Rose",
    ];

    private static readonly Backdrop[] BackdropValues =
    [
        Backdrop.Window, Backdrop.Sidebar, Backdrop.Popover,
        Backdrop.Blur, Backdrop.BlurAlways, Backdrop.Translucent, Backdrop.None,
    ];

    private static readonly string[] BackdropNames =
    [
        "Window (Mica)", "Sidebar (Mica Alt)", "Popover (Acrylic)",
        "Blur while focused", "Blur always", "Translucent", "Opaque",
    ];

    private static readonly string[] LayerNames = ["Contact shadow", "Cast shadow"];
    private static readonly string[] CodeTabNames = ["App options", "Design tokens"];
    private static readonly string[] Densities = ["Compact", "Comfortable", "Spacious"];
    private static readonly string[] Sizes = ["Small", "Default", "Large"];
    private static readonly string[] PreviewTabs = ["Overview", "Tokens", "Window"];

    // Window state.
    private string _title = DefaultTitle;
    private int _width = DefaultWidth;
    private int _height = DefaultHeight;
    private float _opacity = DefaultOpacity;
    private Theme _theme = Theme.Light;
    private Accent _accent = Accent.Neutral;
    private int _backdropIndex;
    private bool _customTitleBar = true;
    private bool _followSystem = true;
    private bool _captionUnavailable;
    private Backdrop _requested = Backdrop.Window;
    private Backdrop _applied = Backdrop.Window;

    // Design tokens: the live state and the baseline captured from CUI on the first frame.
    private readonly ThemeSpec _tokens = new();
    private readonly ThemeSpec _baseline = new();
    private bool _captured;

    // Editor navigation & code sheet state.
    private EditorSection _section = EditorSection.Window;
    private readonly bool[] _groupOpen = [true, true, false, false, false, false, false, false];
    private bool _codeOpen;
    private int _codeTab;
    private long _copiedUntil;
    private long _appliedUntil;
    private int _appliedCount;
    private string _codeApp = "";
    private string _codeDesign = "";
    private string _codeStyle = "";
    private bool _codeDirty = true;

    // Preview widget state (isolated from the theme tokens).
    private string _previewName = "Aurora";
    private string _previewSearch = "";
    private bool _previewSwitch = true;
    private bool _previewCheck;
    private float _previewSlider = 62f;
    private int _previewSegmented = 1;
    private int _previewRadio = 1;
    private int _previewSelect = 1;
    private int _previewTabs;
    private readonly bool[] _previewChips = [true, false, false];

    // ---- 1. Window shell --------------------------------------------------

    public static int Run()
    {
        ThemeGenerator app = new();

        return CuiApp.Run(
            new CuiAppOptions
            {
                Title = app._title,
                Width = app._width,
                Height = app._height,
                MinWidth = MinimumWidth,
                MinHeight = MinimumHeight,
                CustomTitleBar = true,
                FollowSystemTheme = true,
                Backdrop = app._requested,
                Opacity = (byte)app._opacity,
            },
            app.Draw);
    }

    public void Draw(Ui ui)
    {
        ui.UseSystemFontFallbacks();

        if (!_captured)
        {
            CaptureInitialState(ui);
        }

        if (_followSystem && _theme != ui.Theme)
        {
            _theme = ui.Theme;
            _codeDirty = true;
        }

        _tokens.Apply(ui);

        if (!ui.WantsKeyboard)
        {
            if (ui.Shortcut(Mods.Primary, Key.J))
            {
                SetTheme(ui, _theme == Theme.Light ? Theme.Dark : Theme.Light);
            }

            if (ui.Shortcut(Mods.Primary, Key.E))
            {
                _codeOpen = !_codeOpen;
            }
        }

        // Focus-following materials fall back to an opaque surface when unfocused; always-on blur
        // and translucency stay transparent so the desktop keeps showing through.
        bool keepClear = ui.Window?.Backdrop is Backdrop.BlurAlways or Backdrop.Translucent;
        using (ui.Column(new Box
        {
            Width = Size.Fill,
            Height = Size.Fill,
            Bg = ui.IsWindowFocused || keepClear ? Color.Transparent : Color.Background,
        }))
        {
            using (ui.Disabled(_codeOpen))
            {
                DrawHeader(ui);
                DrawBody(ui);
                ui.Separator();
                DrawFooter(ui);
            }
        }

        DrawCodeSheet(ui);
    }

    private void CaptureInitialState(Ui ui)
    {
        ThemeStyle style = ui.Style;
        _tokens.Capture(style);
        _baseline.Capture(style);
        _theme = ui.Theme;
        _accent = ui.Accent;
        _captured = true;
    }

    private void SetTheme(Ui ui, Theme theme)
    {
        if (_followSystem)
        {
            _followSystem = false;
            ui.Window?.SetFollowSystemTheme(false);
        }

        _theme = theme;
        ui.Theme = theme;
        _codeDirty = true;
    }

    private void DrawHeader(Ui ui)
    {
        using (ui.TitleBar("chrome", title: default))
        {
            using (ui.Box(new Box
            {
                Width = 26,
                Height = 26,
                Radius = 8,
                Bg = Color.Foreground,
                Align = Align.Center,
                Justify = Justify.Center,
            }))
            {
                ui.Text("T", new TextOpts { Font = Font.Display, Size = 15, Color = Color.Surface, LineHeight = 1f });
            }

            using (ui.Column(new Box { Gap = 0, Align = Align.Start }))
            {
                ui.Text(_title, new TextOpts { Font = Font.Medium, Size = 13, NoWrap = true });
                ui.Muted($"{_theme} · {_accent} accent");
            }

            ui.Spacer();

            int mode = (int)_theme;
            if (ui.Segmented("mode-header", Modes, ref mode, new SegmentedOpts { Size = ControlSize.Sm, Icons = ModeIcons }))
            {
                SetTheme(ui, (Theme)mode);
            }

            if (ui.Button("Export code", new ButtonOpts
            {
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
                Icon = Icons.Code,
                Tooltip = "The app options and the design tokens, as C#",
                Shortcut = "Ctrl E",
            }))
            {
                _codeOpen = true;
            }

            using OpenScope menu = ui.Menu("Reset", new MenuOpts
            {
                Icon = Icons.RotateCcw,
                IconOnly = true,
                Variant = ButtonVariant.Ghost,
                Placement = Placement.BottomEnd,
            });
            if (menu)
            {
                if (ui.MenuItem("Reset the palette", new MenuItemOpts { Icon = Icons.Palette }))
                {
                    ResetPalette();
                }

                if (ui.MenuItem("Reset every token", new MenuItemOpts { Icon = Icons.RotateCcw }))
                {
                    ResetTokens();
                }

                ui.MenuSeparator();

                if (ui.MenuItem("Reset the window", new MenuItemOpts { Icon = Icons.Monitor }))
                {
                    ResetWindow(ui);
                }
            }
        }
    }

    private void DrawBody(Ui ui)
    {
        using (ui.Row(new Box { Width = Size.Fill, Height = Size.Fill, Align = Align.Stretch }))
        {
            DrawEditorColumn(ui);
            ui.Separator();
            DrawPreviewColumn(ui);
        }
    }

    private void DrawFooter(Ui ui)
    {
        using (ui.Row(new Box
        {
            Width = Size.Fill,
            PadX = 14,
            PadY = 6,
            Gap = 8,
            Align = Align.Center,
        }))
        {
            ui.Badge(BackdropNames[_backdropIndex], new BadgeOpts { Size = ControlSize.Sm, Dot = true });
            if (_requested != _applied)
            {
                ui.Muted($"{BackdropNames[_backdropIndex]} is not available here, {BackdropLabel(_applied)} is in use");
            }

            ui.Spacer();

            int overrides = _tokens.CountPaletteOverrides();
            ui.Muted(overrides == 1 ? "1 palette override" : $"{overrides} palette overrides");
            if (FrameStats.IsLive)
            {
                ui.Muted($"{FrameStats.Fps:0} fps");
            }
        }
    }

    private static string BackdropLabel(Backdrop backdrop)
    {
        int index = Array.IndexOf(BackdropValues, backdrop);
        return index >= 0 ? BackdropNames[index] : BackdropNames[^1];
    }

    // ---- 2. Left editor ---------------------------------------------------

    private void DrawEditorColumn(Ui ui)
    {
        using (ui.Column(new Box { Width = Size.Px(352), Height = Size.Fill }))
        {
            using (ui.Column(new Box { Pad = 8, Gap = 1, Width = Size.Fill }))
            {
                for (int i = 0; i < SectionNames.Length; i++)
                {
                    EditorSection item = (EditorSection)i;
                    if (ui.ListItem(SectionNames[i], new ListItemOpts { Icon = SectionIcons[i], Selected = _section == item }))
                    {
                        _section = item;
                    }
                }
            }

            ui.Separator();

            using (ui.Scroll(new ScrollOpts { Id = "tokens", Width = Size.Fill, FadeEdges = true }))
            using (ui.Column(new Box { Pad = 16, Gap = 16, PadBottom = 56, Width = Size.Fill }))
            {
                switch (_section)
                {
                    case EditorSection.Shape:
                        DrawShapeSection(ui);
                        break;
                    case EditorSection.Type:
                        DrawTypeSection(ui);
                        break;
                    case EditorSection.Palette:
                        DrawPaletteSection(ui);
                        break;
                    case EditorSection.Elevation:
                        DrawElevationSection(ui);
                        break;
                    default:
                        DrawWindowSection(ui);
                        break;
                }
            }
        }
    }

    private static void DrawSectionIntro(Ui ui, string title, string hint)
    {
        using (ui.Column(new Box { Gap = 2 }))
        {
            ui.Heading(title, 4);
            ui.Secondary(hint);
        }
    }

    private static void DrawGroupHeader(Ui ui, string name)
    {
        ui.Gap(2);
        ui.Muted(name);
    }

    /// <summary>
    /// One editor row: a scrub field for a bounded token. Drag sideways to sweep it, hold Shift for
    /// a tenth of a step, or click it and type the exact number. True on the frame the value moved.
    /// </summary>
    private static bool ScrubRow(
        Ui ui,
        UiText label,
        ref float value,
        float min,
        float max,
        float step = 1f,
        string format = "%.0f",
        string? suffix = null) =>
        ui.Scrub(label, ref value, min, max, new ScrubOpts
        {
            Step = step,
            Format = format,
            Suffix = suffix,
            Width = Size.Fill,
        });

    private void DrawWindowSection(Ui ui)
    {
        DrawSectionIntro(ui, "Window", "The frame the theme is drawn in. A material shows through the window, not through the cards.");

        DrawGroupHeader(ui, "Appearance");
        int mode = (int)_theme;
        if (ui.Segmented("mode", Modes, ref mode, new SegmentedOpts { Icons = ModeIcons, FullWidth = true }))
        {
            SetTheme(ui, (Theme)mode);
        }

        int accent = (int)_accent;
        if (ui.Select("accent", AccentNames, ref accent, new SelectOpts { Label = "Accent", Width = Size.Fill }))
        {
            _accent = (Accent)accent;
            ui.Accent = _accent;
            _codeDirty = true;
        }

        if (ui.Switch("Follow the system theme", ref _followSystem))
        {
            ui.Window?.SetFollowSystemTheme(_followSystem);
            _codeDirty = true;
        }

        DrawGroupHeader(ui, "Material");
        int backdrop = _backdropIndex;
        if (ui.Select("backdrop", BackdropNames, ref backdrop, new SelectOpts { Label = "Backdrop", Width = Size.Fill }))
        {
            _backdropIndex = backdrop;
            _requested = BackdropValues[backdrop];
            if (ui.Window is { } window)
            {
                window.SetBackdrop(_requested);
                _applied = window.Backdrop;
                _captionUnavailable = false;
            }

            _codeDirty = true;
        }

        bool translucent = _requested == Backdrop.Translucent;
        using (ui.Disabled(!translucent))
        {
            if (ScrubRow(ui, "Opacity", ref _opacity, 0f, 255f))
            {
                ui.Window?.SetOpacity((byte)_opacity);
                _codeDirty = true;
            }
        }

        if (!translucent)
        {
            ui.Muted("Opacity only shows through a translucent window.");
        }

        if (_captionUnavailable)
        {
            ui.Secondary("This material has no system caption to hand back; Alt+F4 still closes.");
        }

        DrawGroupHeader(ui, "Caption");
        if (ui.Switch("App-drawn title bar", ref _customTitleBar))
        {
            if (ui.Window is { } window)
            {
                _captionUnavailable = !window.SetCustomTitleBar(_customTitleBar);
            }

            _codeDirty = true;
        }

        if (ui.Input("title", ref _title, new InputOpts { Label = "Title", Hint = "The caption, and the code" }).Changed)
        {
            ui.Window?.SetTitle(_title);
            _codeDirty = true;
        }

        DrawGroupHeader(ui, "Startup size");
        float width = _width;
        if (ScrubRow(ui, "Width", ref width, 480f, 2200f, 20f, suffix: "px"))
        {
            _width = (int)width;
            ui.Window?.SetSize(_width, _height);
            _codeDirty = true;
        }

        float height = _height;
        if (ScrubRow(ui, "Height", ref height, 420f, 1400f, 20f, suffix: "px"))
        {
            _height = (int)height;
            ui.Window?.SetSize(_width, _height);
            _codeDirty = true;
        }

        ui.Muted("Sets the window now, and the startup size in the code.");
    }

    private void DrawShapeSection(Ui ui)
    {
        DrawSectionIntro(ui, "Shape and motion", "Every corner, every control height, and how much the theme animates.");

        DrawGroupHeader(ui, "Radius");
        bool changed = ScrubRow(ui, "Control radius", ref _tokens.RadiusControl, 0f, 24f, suffix: "pt");
        changed |= ScrubRow(ui, "Panel radius", ref _tokens.RadiusPanel, 0f, 28f, suffix: "pt");
        changed |= ScrubRow(ui, "Surface radius", ref _tokens.RadiusSurface, 0f, 36f, suffix: "pt");
        ui.Muted("A control radius at or above half the control height draws a pill.");

        DrawGroupHeader(ui, "Control height");
        changed |= ScrubRow(ui, "Small", ref _tokens.ControlSm, 20f, 56f, suffix: "pt");
        changed |= ScrubRow(ui, "Default", ref _tokens.ControlMd, 24f, 64f, suffix: "pt");
        changed |= ScrubRow(ui, "Large", ref _tokens.ControlLg, 28f, 88f, suffix: "pt");

        DrawGroupHeader(ui, "Motion");
        changed |= ScrubRow(ui, "Motion scale", ref _tokens.Motion, 0f, 3f, 0.05f, "%.2f");
        ui.Muted("1 is normal, 0 is reduced motion, above 1 is slow motion: the dial for watching a transition.");

        if (changed)
        {
            _tokens.MarkMetricsDirty();
            _codeDirty = true;
        }
    }

    private void DrawTypeSection(Ui ui)
    {
        DrawSectionIntro(ui, "Type", "Four text sizes, four headings, and the one multiplier that moves all of them.");

        DrawGroupHeader(ui, "Text");
        bool changed = ScrubRow(ui, "Extra small", ref _tokens.TextXs, 8f, 20f, suffix: "pt");
        changed |= ScrubRow(ui, "Small", ref _tokens.TextSm, 8f, 24f, suffix: "pt");
        changed |= ScrubRow(ui, "Body", ref _tokens.TextBody, 9f, 26f, suffix: "pt");
        changed |= ScrubRow(ui, "Large", ref _tokens.TextLg, 10f, 32f, suffix: "pt");

        DrawGroupHeader(ui, "Headings");
        for (int level = 1; level <= 4; level++)
        {
            changed |= ScrubRow(ui, $"Heading {level}", ref _tokens.Heading[level - 1], 12f, 72f, suffix: "pt");
        }

        DrawGroupHeader(ui, "Scale");
        changed |= ScrubRow(ui, "Font scale", ref _tokens.FontScale, 0.5f, 2f, 0.05f, "%.2f");
        ui.Muted("Multiplies every size CUI draws, so a text-size preference is one number, not eleven.");

        if (changed)
        {
            _tokens.MarkMetricsDirty();
            _codeDirty = true;
        }
    }

    private void DrawPaletteSection(Ui ui)
    {
        DrawSectionIntro(ui, "Palette", "A colour left alone follows the theme. One you touch is pinned, in the mode you touched it in.");

        ThemeStyle style = ui.Style;
        for (int group = 0; group < ThemeSpec.PaletteGroups.Length; group++)
        {
            using OpenScope open = ui.Accordion(ThemeSpec.PaletteGroups[group], ref _groupOpen[group]);
            if (!open)
            {
                continue;
            }

            using (ui.Column(new Box { Gap = 8, PadTop = 8, Width = Size.Fill }))
            {
                foreach (ColourSlot slot in _tokens.Slots)
                {
                    if (slot.Group == group)
                    {
                        DrawColourRow(ui, style, slot);
                    }
                }
            }
        }
    }

    private void DrawColourRow(Ui ui, ThemeStyle style, ColourSlot slot)
    {
        Color current = slot[_theme] ?? slot.Read(style);
        bool overridden = slot[_theme] is not null;

        using (ui.Row(new Box { Gap = 8, Align = Align.Center, Width = Size.Fill }))
        {
            Color picked = current;
            if (ui.ColorPicker(slot.Id, ref picked))
            {
                slot[_theme] = picked;
                _codeDirty = true;
            }

            float alpha = current.A;
            if (ScrubRow(ui, slot.Name, ref alpha, 0f, 255f, suffix: "alpha"))
            {
                slot[_theme] = new Color(current.R, current.G, current.B, (byte)alpha);
                _codeDirty = true;
            }

            if (ui.IconButton(Icons.RotateCcw, new ButtonOpts
            {
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
                Disabled = !overridden,
                Tooltip = overridden ? slot.ResetTooltip : slot.DefaultTooltip,
            }))
            {
                slot[_theme] = null;
                _codeDirty = true;
            }
        }
    }

    private void DrawElevationSection(Ui ui)
    {
        DrawSectionIntro(ui, "Elevation", "Three elevations, two shadow layers each: the contact shadow and the wider cast.");

        bool changed = false;
        for (int e = 0; e < ThemeSpec.Elevations.Length; e++)
        {
            Elevation elevation = ThemeSpec.Elevations[e];
            DrawGroupHeader(ui, ThemeSpec.ElevationNames[e]);

            for (int layer = 0; layer < 2; layer++)
            {
                ShadowLayer shadow = _tokens.Shadows[ThemeSpec.LayerIndex(elevation, layer)];
                ui.Muted(LayerNames[layer]);

                using (ui.Id($"shadow-{ThemeSpec.ElevationNames[e]}-{layer}"))
                using (ui.Box(new Box { Dir = Dir.Grid, Columns = 2, Gap = 8, MinColumnWidth = 120, Width = Size.Fill }))
                {
                    changed |= ScrubRow(ui, "y offset", ref shadow.Y, -4f, 48f, suffix: "pt");
                    changed |= ScrubRow(ui, "blur", ref shadow.Blur, 0f, 64f, suffix: "pt");
                    changed |= ScrubRow(ui, "spread", ref shadow.Spread, -24f, 24f, suffix: "pt");
                    changed |= ScrubRow(ui, "alpha", ref shadow.Alpha, 0f, 1f, 0.01f, "%.2f");
                }
            }
        }

        if (changed)
        {
            _codeDirty = true;
        }
    }

    // ---- 3. Right preview -------------------------------------------------

    private void DrawPreviewColumn(Ui ui)
    {
        using (ui.Scroll(new ScrollOpts { Id = "preview", Width = Size.Fill, FadeEdges = true }))
        using (ui.Row(new Box { Justify = Justify.Center, Width = Size.Fill, Align = Align.Start }))
        using (ui.Column(new Box
        {
            Width = Size.Fill,
            MaxWidth = 880,
            PadX = 20,
            PadTop = 16,
            PadBottom = 56,
            Gap = 16,
        }))
        {
            using (ui.Row(new Box { Width = Size.Fill, Align = Align.Center, Gap = 12 }))
            {
                using (ui.Column(new Box { Gap = 2, Width = Size.Fill }))
                {
                    ui.Heading("Preview", 2);
                    ui.Secondary("Drawn from the tokens on the left, on this window's own material.");
                }

                if (ui.Button("Copy design", new ButtonOpts
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Sm,
                    Icon = Icons.Copy,
                    Tooltip = "Copy the design tokens as C#",
                }))
                {
                    RefreshCodeIfNeeded(ui);
                    CopyCode(ui, _codeDesign);
                }
            }

            DrawActionsCard(ui);
            DrawInputsCard(ui);
            DrawSelectionCard(ui);
            DrawTypeCard(ui);
            DrawSurfacesCard(ui);
            DrawStatusCard(ui);
            DrawStyleDemoCard(ui);
        }
    }

    /// <summary>
    /// The preview's last card: the same tokens the cards above draw with, as the block of style
    /// writes that sets them. It prints the string <see cref="RefreshCodeIfNeeded"/> builds, so the
    /// card and the code sheet can never disagree about what the current look is.
    /// </summary>
    private void DrawStyleDemoCard(Ui ui)
    {
        RefreshCodeIfNeeded(ui);

        using (ui.Card(new Card { Pad = 16, Gap = 12, Width = Size.Fill }))
        {
            using (ui.Row(new Box { Gap = 12, Align = Align.Center, Width = Size.Fill }))
            {
                using (ui.Column(new Box { Gap = 2, Width = Size.Fill }))
                {
                    ui.Heading("Style demo", 4);
                    ui.Secondary("The preview as the code that sets it. Every number on the left is one line here.");
                }

                if (ui.IconButton(Icons.Copy, new ButtonOpts
                {
                    Tooltip = "Copy the demo code",
                    Variant = ButtonVariant.Secondary,
                }))
                {
                    CopyCode(ui, _codeStyle);
                }
            }

            ui.CodeBlock("style-demo", _codeStyle, new CodeOpts { Lang = "c", Title = "StyleDemo.cs" });
        }
    }

    private static void DrawActionsCard(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 12, Width = Size.Fill }))
        {
            ui.Heading("Actions", 4);
            ui.Secondary("Every variant at the current control height and radius.");

            using (ui.Row(new Box { Gap = 8, Wrap = true, Width = Size.Fill }))
            {
                ui.Button("Create theme", new ButtonOpts { Variant = ButtonVariant.Primary, Icon = Icons.Sparkles });
                ui.Button("Duplicate");
                ui.Button("Export", new ButtonOpts { Variant = ButtonVariant.Outline, Icon = Icons.Share2 });
                ui.Button("Discard", new ButtonOpts { Variant = ButtonVariant.Ghost });
                ui.Button("Delete", new ButtonOpts { Variant = ButtonVariant.Danger, Icon = Icons.Trash2 });
            }

            using (ui.Row(new Box { Gap = 8, Wrap = true, Align = Align.Center, Width = Size.Fill }))
            {
                ui.IconButton(Icons.Copy, new ButtonOpts { Tooltip = "Copy", Variant = ButtonVariant.Secondary });
                ui.IconButton(Icons.Plus, new ButtonOpts { Tooltip = "Add", Variant = ButtonVariant.Ghost, Size = ControlSize.Sm });
                ui.Button("Selected", new ButtonOpts { Selected = true, Size = ControlSize.Sm });
                ui.Button("Loading", new ButtonOpts { Loading = true, Size = ControlSize.Sm });
                ui.Button("Disabled", new ButtonOpts { Disabled = true, Size = ControlSize.Sm });
            }
        }
    }

    private void DrawInputsCard(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 12, Width = Size.Fill }))
        {
            ui.Heading("Inputs", 4);
            ui.Secondary("Fields, toggles and the slider track share the control height and the control radius.");

            using (ui.Row(new Box { Gap = 16, Wrap = true, Width = Size.Fill, Align = Align.Start }))
            {
                using (ui.Column(new Box { Gap = 10, Width = Size.Grow(1), MinWidth = 220 }))
                {
                    ui.Input("preview-name", ref _previewName, new InputOpts { Label = "Theme name", Icon = Icons.Type });
                    ui.Search("preview-search", ref _previewSearch, new InputOpts { Placeholder = "Search tokens" });
                    ui.Select("preview-density", Densities, ref _previewSelect, new SelectOpts { Width = Size.Fill });
                }

                using (ui.Column(new Box { Gap = 10, Width = Size.Grow(1), MinWidth = 220 }))
                {
                    ui.Switch("Wrap the toolbar", ref _previewSwitch);
                    ui.Checkbox("Snap radii to 2 pt", ref _previewCheck);
                    ui.Slider("Amount", ref _previewSlider, 0f, 100f, new SliderOpts { Format = "%.0f%%", ShowValue = true });
                }
            }
        }
    }

    private void DrawSelectionCard(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 12, Width = Size.Fill }))
        {
            ui.Heading("Selection", 4);
            ui.Secondary("Segmented controls, tabs, chips and radios are drawn from the accent and the radii.");

            using (ui.Row(new Box { Gap = 12, Wrap = true, Width = Size.Fill, Align = Align.Center }))
            {
                ui.Segmented("preview-size", Sizes, ref _previewSegmented);
                ui.RadioGroup("preview-radio", Sizes, ref _previewRadio);
            }

            ui.Tabs("preview-tabs", PreviewTabs, ref _previewTabs);

            using (ui.Row(new Box { Gap = 8, Wrap = true, Width = Size.Fill, Align = Align.Center }))
            {
                ui.Chip("Primary", ref _previewChips[0], new ChipOpts { Icon = Icons.Sparkles });
                ui.Chip("Secondary", ref _previewChips[1]);
                ui.Chip("Disabled", ref _previewChips[2], new ChipOpts { Disabled = true });
            }
        }
    }

    private void DrawTypeCard(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 10, Width = Size.Fill }))
        {
            ui.Heading("Type", 4);
            ui.Secondary("The heading scale, then the four text sizes the rest of an app is written in.");
            ui.Heading("Heading 2", 2);
            ui.Heading("Heading 3", 3);
            ui.Heading("Heading 4", 4);
            ui.Text($"Large — {_tokens.TextLg:0.#} pt", new TextOpts { Size = _tokens.TextLg });
            ui.Text($"Body — {_tokens.TextBody:0.#} pt");
            ui.Secondary($"Secondary — {_tokens.TextSm:0.#} pt");
            ui.Muted($"Muted — {_tokens.TextXs:0.#} pt, at a font scale of {_tokens.FontScale:0.00}");
        }
    }

    private void DrawSurfacesCard(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 12, Width = Size.Fill }))
        {
            ui.Heading("Surfaces", 4);
            ui.Secondary("The surface radius, the three elevations, and a panel holding controls inside it.");

            using (ui.Row(new Box { Gap = 12, Wrap = true, Width = Size.Fill, Align = Align.Stretch }))
            {
                DrawDepthTile(ui, "Resting", Elevation.Resting);
                DrawDepthTile(ui, "Raised", Elevation.Raised);
                DrawDepthTile(ui, "Floating", Elevation.Floating);
            }

            using (ui.Box(new Box
            {
                Pad = 12,
                Gap = 8,
                Radius = _tokens.RadiusPanel,
                Bg = Color.SurfaceRaised,
                Border = 1,
                BorderColor = Color.Border,
                Width = Size.Fill,
            }))
            {
                ui.Muted($"A panel — radius {_tokens.RadiusPanel:0.#} pt");
                using (ui.Row(new Box { Gap = 8, Wrap = true, Align = Align.Center }))
                {
                    ui.Button("Inside it", new ButtonOpts { Size = ControlSize.Sm, Variant = ButtonVariant.Secondary });
                    ui.Button("Concentric", new ButtonOpts { Size = ControlSize.Sm });
                    ui.Segmented("preview-panel", Sizes, ref _previewSegmented, new SegmentedOpts { Size = ControlSize.Sm });
                }
            }
        }
    }

    private void DrawDepthTile(Ui ui, string name, Elevation elevation)
    {
        using (ui.Box(new Box
        {
            Width = Size.Grow(1),
            MinWidth = 150,
            Pad = 14,
            Gap = 2,
            Radius = _tokens.RadiusSurface,
            Bg = Color.Surface,
            Border = 1,
            BorderColor = Color.FromToken(Token.BorderSubtle),
            Elevation = elevation,
        }))
        {
            ui.Label(name);
            ui.Muted($"radius {_tokens.RadiusSurface:0.#}");
        }
    }

    private void DrawStatusCard(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 12, Width = Size.Fill }))
        {
            ui.Heading("Status", 4);
            ui.Secondary("Tones, the accent and the series palette, each read from a token.");

            using (ui.Row(new Box { Gap = 8, Wrap = true, Width = Size.Fill, Align = Align.Center }))
            {
                ui.Badge("Neutral");
                ui.Badge("Info", new BadgeOpts { Tone = Tone.Info, Icon = Icons.Info });
                ui.Badge("Success", new BadgeOpts { Tone = Tone.Success, Icon = Icons.CircleCheck });
                ui.Badge("Warning", new BadgeOpts { Tone = Tone.Warning, Icon = Icons.TriangleAlert });
                ui.Badge("Danger", new BadgeOpts { Tone = Tone.Danger, Icon = Icons.CircleX });
                ui.Badge("Accent", new BadgeOpts { Tone = Tone.Accent, Solid = true });
            }

            ui.Progress(0.62f, new ProgressOpts { Label = "Build", ShowValue = true, Width = Size.Fill });

            using (ui.Row(new Box { Gap = 16, Wrap = true, Width = Size.Fill, Align = Align.Start }))
            {
                DrawStat(ui, "Palette", _tokens.CountPaletteOverrides().ToString(CultureInfo.InvariantCulture), "colours pinned");
                DrawStat(ui, "Body text", $"{_tokens.TextBody:0.#} pt", $"at a {_tokens.FontScale:0.00} scale");
                DrawStat(ui, "Control", $"{_tokens.ControlMd:0.#} pt", $"{_tokens.RadiusControl:0.#} pt corners");
            }
        }
    }

    private static void DrawStat(Ui ui, UiText label, UiText value, UiText hint)
    {
        using (ui.Column(new Box { Gap = 1, Width = Size.Grow(1), MinWidth = 130 }))
        {
            ui.Metric(label, value);
            ui.Muted(hint);
        }
    }

    // ---- 4. Code sheet, C# generator & reset actions ----------------------

    private void DrawCodeSheet(Ui ui)
    {
        using OpenScope sheet = ui.Sheet("Copy the code", ref _codeOpen, new SheetOpts
        {
            Side = Side.Right,
            Size = 620,
            Description = "Paste-ready C# for the window and for the tokens behind this preview.",
        });
        if (!sheet)
        {
            return;
        }

        RefreshCodeIfNeeded(ui);

        bool fresh = FrameStats.Frames < _copiedUntil;
        bool taken = FrameStats.Frames < _appliedUntil;
        float editorHeight = MathF.Max(200f, ui.ViewportSize().Y - 240f);
        using (ui.Column(new Box { Gap = 12, Width = Size.Fill }))
        {
            using (ui.Row(new Box { Gap = 8, Align = Align.Center, Width = Size.Fill }))
            {
                ui.Tabs("code-tabs", CodeTabNames, ref _codeTab);
                ui.Spacer();
                if (ui.Button(fresh ? "Copied" : "Copy", new ButtonOpts
                {
                    Variant = fresh ? ButtonVariant.Secondary : ButtonVariant.Primary,
                    Icon = fresh ? Icons.Check : Icons.Copy,
                    Tooltip = fresh ? "The code is on your clipboard" : "Copy this pane to the clipboard",
                }))
                {
                    CopyCode(ui, _codeTab == 0 ? _codeApp : _codeDesign);
                }

                if (ui.Button(taken ? "Applied" : "Apply", new ButtonOpts
                {
                    Variant = taken ? ButtonVariant.Secondary : ButtonVariant.Outline,
                    Icon = taken ? Icons.Check : Icons.Play,
                    Tooltip = "Read this pane back into the app: change a number here, or paste a theme you keep somewhere else",
                }))
                {
                    ApplyPastedCode(ui);
                }
            }

            if (taken)
            {
                ui.Muted(_appliedCount switch
                {
                    > 1 => $"{_appliedCount} settings came out of this pane, and the editor on the left holds the same numbers.",
                    1 => "One setting came out of this pane, and the editor on the left holds the same number.",
                    _ => "Nothing in this pane read as a setting: the text has to look like the code this sheet prints.",
                });
            }
            else
            {
                ui.Muted(_codeTab == 0
                    ? "Program.cs, beside the design tokens in the other tab. Edit it, or paste one back, then press Apply: it sets the window now."
                    : "Design.cs. The other tab calls ui.ApplyAppTheme() first in Draw. Paste an edited Design.cs here and Apply puts it on screen.");
            }

            if (fresh || taken)
            {
                ui.RequestRedraw();
            }

            if (_codeTab == 0)
            {
                ui.CodeEditor("code-app", ref _codeApp, 8192, new CodeEditorOpts
                {
                    Lang = "c",
                    Width = Size.Fill,
                    Height = editorHeight,
                    Size = 12,
                });
            }
            else
            {
                ui.CodeEditor("code-design", ref _codeDesign, 16384, new CodeEditorOpts
                {
                    Lang = "c",
                    Width = Size.Fill,
                    Height = editorHeight,
                    Size = 12,
                });
            }
        }
    }

    private void CopyCode(Ui ui, string code)
    {
        ui.SetClipboard(code);
        _copiedUntil = FrameStats.Frames + 120;
        ui.RequestRedraw();
    }

    /// <summary>
    /// Read the pane on screen back into the app. Token numbers, colours and shadows go to
    /// <see cref="_tokens"/>, window settings to the live window. Text the app does not recognise is
    /// left alone, so a paste of one edited line is as good as a paste of the whole class.
    /// </summary>
    private void ApplyPastedCode(Ui ui)
    {
        int taken = _codeTab == 0
            ? ReadWindowOptions(ui, _codeApp)
            : _tokens.ReadFromCode(_codeDesign, _theme);

        if (taken > 0)
        {
            // The model now says what the text says, so the text stays as the user wrote it; only a
            // later edit in the left column earns a fresh print over their formatting.
            _codeDirty = false;
        }

        _appliedCount = taken;
        _appliedUntil = FrameStats.Frames + 300;
        ui.RequestRedraw();
    }

    // The App options pane is one object initializer, so a single scan lifts every window setting out
    // of it. The value is matched as text, never compiled: a title keeps its own quotes out of the way
    // with the quoted alternative, and an enum arrives qualified ("Theme.Dark"). The pattern spells a
    // quotation mark as the regex escape \u0022 rather than a doubled one, which is easy to miscount.
    private static readonly Regex OptionPattern = new(
        @"\b(?<name>Title|Width|Height|Theme|Accent|Backdrop|Opacity|CustomTitleBar|FollowSystemTheme)\s*=\s*(?<value>\u0022[^\u0022\r\n]*\u0022|[\w.]+)",
        RegexOptions.CultureInvariant);

    /// <summary>The window settings the App options pane prints, applied to the window being drawn in. How many moved.</summary>
    private int ReadWindowOptions(Ui ui, string code)
    {
        int taken = 0;
        foreach (Match option in OptionPattern.Matches(code))
        {
            if (ApplyWindowOption(ui, option.Groups["name"].Value, option.Groups["value"].Value.Trim('"')))
            {
                taken++;
            }
        }

        return taken;
    }

    /// <summary>One window setting read out of the pane, written the way the editor on the left writes it.</summary>
    private bool ApplyWindowOption(Ui ui, string name, string value)
    {
        CuiWindow? window = ui.Window;
        switch (name)
        {
            case "Title":
                if (value == _title)
                {
                    return false;
                }

                _title = value;
                window?.SetTitle(_title);
                return true;

            case "Width" when TryNumber(value, out int width) && width != _width:
                _width = width;
                window?.SetSize(_width, _height);
                return true;

            case "Height" when TryNumber(value, out int height) && height != _height:
                _height = height;
                window?.SetSize(_width, _height);
                return true;

            case "Opacity" when TryNumber(value, out int opacity) && opacity != (int)_opacity:
                _opacity = opacity;
                window?.SetOpacity((byte)opacity);
                return true;

            case "Theme" when Enum.TryParse(EnumMember(value), ignoreCase: true, out Theme theme) && theme != _theme:
                SetTheme(ui, theme);
                return true;

            case "Accent" when Enum.TryParse(EnumMember(value), ignoreCase: true, out Accent accent)
                && accent != _accent
                && accent != Accent.Count:
                _accent = accent;
                ui.Accent = accent;
                return true;

            case "Backdrop" when Enum.TryParse(EnumMember(value), ignoreCase: true, out Backdrop backdrop):
                _requested = backdrop;
                int index = Array.IndexOf(BackdropValues, backdrop);
                if (index >= 0)
                {
                    _backdropIndex = index;
                }

                if (window is { } material)
                {
                    material.SetBackdrop(backdrop);
                    _applied = material.Backdrop;
                    _captionUnavailable = false;
                }

                return true;

            case "CustomTitleBar" when bool.TryParse(value, out bool custom) && custom != _customTitleBar:
                _customTitleBar = custom;
                if (window is { } caption)
                {
                    _captionUnavailable = !caption.SetCustomTitleBar(custom);
                }

                return true;

            case "FollowSystemTheme" when bool.TryParse(value, out bool follow) && follow != _followSystem:
                _followSystem = follow;
                window?.SetFollowSystemTheme(follow);
                return true;

            default:
                return false;
        }
    }

    /// <summary>"Theme.Dark" and a bare "Dark" both name the member Dark, which is what the enums are keyed by.</summary>
    private static string EnumMember(string value) => value[(value.LastIndexOf('.') + 1)..];

    private static bool TryNumber(string value, out int number) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number);

    private void RefreshCodeIfNeeded(Ui ui)
    {
        if (!_codeDirty)
        {
            return;
        }

        _codeDirty = false;
        _codeApp = BuildAppOptionsCode();
        _codeDesign = _tokens.BuildAppThemeCode();
        _codeStyle = _tokens.BuildStyleDemoCode(ui.Style, _theme);
    }

    private string BuildAppOptionsCode()
    {
        // The minimums follow the window, so a copied app that starts small can still shrink to it.
        int minWidth = Math.Min(MinimumWidth, _width);
        int minHeight = Math.Min(MinimumHeight, _height);

        StringBuilder code = new(720);
        code.AppendLine("// Program.cs: paste beside the design tokens from the other tab.");
        code.AppendLine("using CuiSharp;");
        code.AppendLine();
        code.AppendLine("return CuiApp.Run(");
        code.AppendLine("    new CuiAppOptions");
        code.AppendLine("    {");
        code.AppendLine($"        Title = {Quote(_title)},");
        code.AppendLine($"        Width = {_width},");
        code.AppendLine($"        Height = {_height},");
        code.AppendLine($"        MinWidth = {minWidth},");
        code.AppendLine($"        MinHeight = {minHeight},");
        code.AppendLine($"        Theme = Theme.{_theme},");
        code.AppendLine($"        Accent = Accent.{_accent},");
        if (_followSystem)
        {
            code.AppendLine("        FollowSystemTheme = true,");
        }

        if (_customTitleBar)
        {
            code.AppendLine("        CustomTitleBar = true,");
        }

        code.AppendLine($"        Backdrop = Backdrop.{_requested},");
        if (_requested == Backdrop.Translucent)
        {
            code.AppendLine($"        Opacity = {(int)_opacity},");
        }

        code.AppendLine("    },");
        code.AppendLine("    Draw);");
        code.AppendLine();
        code.AppendLine("static void Draw(Ui ui)");
        code.AppendLine("{");
        code.AppendLine("    ui.ApplyAppTheme();");
        code.AppendLine();
        code.AppendLine("    // Draw the window here.");
        code.AppendLine("}");
        return code.ToString();
    }

    private static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private void ResetPalette()
    {
        _tokens.ResetPalette();
        _codeDirty = true;
    }

    private void ResetTokens()
    {
        _tokens.ResetPalette();
        _tokens.CopyFrom(_baseline);
        _codeDirty = true;
    }

    private void ResetWindow(Ui ui)
    {
        _title = DefaultTitle;
        _width = DefaultWidth;
        _height = DefaultHeight;
        _opacity = DefaultOpacity;
        _backdropIndex = 0;
        _requested = BackdropValues[_backdropIndex];
        _customTitleBar = true;
        _followSystem = false;
        _accent = Accent.Neutral;
        ui.Accent = Accent.Neutral;
        SetTheme(ui, Theme.Light);

        if (ui.Window is { } window)
        {
            window.SetFollowSystemTheme(false);
            window.SetTitle(_title);
            window.SetSize(_width, _height);
            window.SetOpacity((byte)_opacity);
            window.SetBackdrop(_requested);
            _applied = window.Backdrop;
            _captionUnavailable = !window.SetCustomTitleBar(true);
        }

        _codeDirty = true;
    }
}

// ---- 5. Design token model ------------------------------------------------

/// <summary>
/// The design tokens this app edits, and the model behind the AppTheme class the sheet prints.
/// Both sides are generated from the same field list: <see cref="BuildAppThemeCode"/> prints one
/// line per field, and <see cref="ReadFromCode"/> reads those lines back into the same fields, so
/// a paste can never disagree with the editor about what a token is.
/// </summary>
/// <remarks>
/// <para>
/// Shape, control heights and type are written to CUI only when dirty, because CUI keeps them across
/// a theme or accent switch; palette overrides and shadows are written on every frame.
/// </para>
/// <para>
/// A colour is the one part that is not a plain field, since a slot carries an override per mode;
/// <see cref="Slots"/> drives both the printing and the reading of those.
/// </para>
/// </remarks>
internal sealed class ThemeSpec
{
    public static readonly Elevation[] Elevations =
    [
        Elevation.Resting, Elevation.Raised, Elevation.Floating,
    ];

    public static readonly string[] ElevationNames = ["Resting", "Raised", "Floating"];

    public static readonly string[] PaletteGroups =
    [
        "Surfaces", "Text", "Lines", "Accent", "Status", "Controls", "Series", "Tones",
    ];

    // Shape & motion, in the order BuildAppThemeCode prints them: the print and the read walk
    // NumberTokens, the one list of these fields that cannot drift from the declarations.
    public float RadiusControl;
    public float RadiusPanel;
    public float RadiusSurface;
    public float ControlSm;
    public float ControlMd;
    public float ControlLg;
    public float Motion = 1f;

    // Typography
    public float TextXs;
    public float TextSm;
    public float TextBody;
    public float TextLg;
    public readonly float[] Heading = new float[4];
    public float FontScale = 1f;

    // Elevation (2 layers per level: Resting, Raised, Floating)
    public readonly ShadowLayer[] Shadows = [new(), new(), new(), new(), new(), new()];

    // Palette & tone slots (34 tokens + 4 tones)
    public readonly ColourSlot[] Slots = CreateSlots();

    private bool _metricsDirty = true;

    /// <summary>
    /// One number the sheet prints as a field: its name and the pair of accesses that read and write
    /// it on a <see cref="ThemeSpec"/>. Declared once, beside the field it names, and shared by
    /// <see cref="BuildAppThemeCode"/> and <see cref="ReadFromCode"/> — a new token is one entry
    /// here plus the field above, and both sides follow.
    /// </summary>
    public sealed record NumberToken(string Name, Func<ThemeSpec, float> Get, Action<ThemeSpec, float> Set);

    public static readonly NumberToken[] NumberTokens =
    [
        new(nameof(RadiusControl), static theme => theme.RadiusControl, static (theme, value) => theme.RadiusControl = value),
        new(nameof(RadiusPanel), static theme => theme.RadiusPanel, static (theme, value) => theme.RadiusPanel = value),
        new(nameof(RadiusSurface), static theme => theme.RadiusSurface, static (theme, value) => theme.RadiusSurface = value),
        new(nameof(ControlSm), static theme => theme.ControlSm, static (theme, value) => theme.ControlSm = value),
        new(nameof(ControlMd), static theme => theme.ControlMd, static (theme, value) => theme.ControlMd = value),
        new(nameof(ControlLg), static theme => theme.ControlLg, static (theme, value) => theme.ControlLg = value),
        new(nameof(Motion), static theme => theme.Motion, static (theme, value) => theme.Motion = value),
        new(nameof(TextXs), static theme => theme.TextXs, static (theme, value) => theme.TextXs = value),
        new(nameof(TextSm), static theme => theme.TextSm, static (theme, value) => theme.TextSm = value),
        new(nameof(TextBody), static theme => theme.TextBody, static (theme, value) => theme.TextBody = value),
        new(nameof(TextLg), static theme => theme.TextLg, static (theme, value) => theme.TextLg = value),
        new("Heading1", static theme => theme.Heading[0], static (theme, value) => theme.Heading[0] = value),
        new("Heading2", static theme => theme.Heading[1], static (theme, value) => theme.Heading[1] = value),
        new("Heading3", static theme => theme.Heading[2], static (theme, value) => theme.Heading[2] = value),
        new("Heading4", static theme => theme.Heading[3], static (theme, value) => theme.Heading[3] = value),
        new(nameof(FontScale), static theme => theme.FontScale, static (theme, value) => theme.FontScale = value),
    ];

    public static int LayerIndex(Elevation elevation, int layer) => ((int)elevation - 1) * 2 + layer;

    public void MarkMetricsDirty() => _metricsDirty = true;

    public void Capture(ThemeStyle style)
    {
        RadiusControl = style.RadiusControl;
        RadiusPanel = style.RadiusPanel;
        RadiusSurface = style.RadiusSurface;
        ControlSm = style.ControlSm;
        ControlMd = style.ControlMd;
        ControlLg = style.ControlLg;
        Motion = style.Motion;

        TextXs = style.TextXs;
        TextSm = style.TextSm;
        TextBody = style.TextBody;
        TextLg = style.TextLg;
        FontScale = style.FontScale;
        for (int level = 1; level <= 4; level++)
        {
            Heading[level - 1] = style.GetHeading(level);
        }

        for (int e = 0; e < Elevations.Length; e++)
        {
            for (int layer = 0; layer < 2; layer++)
            {
                Shadows[LayerIndex(Elevations[e], layer)].Set(style.GetShadow(Elevations[e], layer));
            }
        }

        _metricsDirty = true;
    }

    public void CopyFrom(ThemeSpec other)
    {
        foreach (NumberToken token in NumberTokens)
        {
            token.Set(this, token.Get(other));
        }

        for (int i = 0; i < Shadows.Length; i++)
        {
            Shadows[i].Set(other.Shadows[i].ToShadow());
        }

        _metricsDirty = true;
    }

    public void Apply(Ui ui)
    {
        ThemeStyle style = ui.Style;

        if (_metricsDirty)
        {
            ApplyShape(style);
            ApplyTypography(style);
            _metricsDirty = false;
        }

        ApplyPalette(style, ui.Theme);
        ApplyElevation(style);
    }

    private void ApplyShape(ThemeStyle style)
    {
        style.RadiusControl = RadiusControl;
        style.RadiusPanel = RadiusPanel;
        style.RadiusSurface = RadiusSurface;
        style.ControlSm = ControlSm;
        style.ControlMd = ControlMd;
        style.ControlLg = ControlLg;
        style.Motion = Motion;
    }

    private void ApplyTypography(ThemeStyle style)
    {
        style.TextXs = TextXs;
        style.TextSm = TextSm;
        style.TextBody = TextBody;
        style.TextLg = TextLg;
        for (int level = 1; level <= 4; level++)
        {
            style.SetHeading(level, Heading[level - 1]);
        }

        style.FontScale = FontScale;
    }

    private void ApplyPalette(ThemeStyle style, Theme theme)
    {
        foreach (ColourSlot slot in Slots)
        {
            if (slot[theme] is { } colour)
            {
                slot.Write(style, colour);
            }
        }
    }

    private void ApplyElevation(ThemeStyle style)
    {
        for (int e = 0; e < Elevations.Length; e++)
        {
            for (int layer = 0; layer < 2; layer++)
            {
                style.SetShadow(Elevations[e], layer, Shadows[LayerIndex(Elevations[e], layer)].ToShadow());
            }
        }
    }

    public int CountPaletteOverrides()
    {
        int count = 0;
        foreach (ColourSlot slot in Slots)
        {
            if (slot[Theme.Light] is not null)
            {
                count++;
            }

            if (slot[Theme.Dark] is not null)
            {
                count++;
            }
        }

        return count;
    }

    public void ResetPalette()
    {
        foreach (ColourSlot slot in Slots)
        {
            slot[Theme.Light] = null;
            slot[Theme.Dark] = null;
        }
    }

    // The tokens the style demo shows. The demo is a scratch pad, not the full dump the Design
    // tokens tab prints, so it carries a representative line per group and the reader takes any
    // token name anyway.
    private static readonly string[] DemoNumbers =
    [
        "RadiusControl", "RadiusSurface", "ControlMd", "TextBody", "Motion", "FontScale",
    ];

    /// <summary>
    /// The style demo: the preview's current look as a short block of <c>style.…</c> writes, the
    /// same calls <see cref="BuildAppThemeCode"/>'s ApplyAppTheme makes. Copy it into an app, or
    /// paste it back through <see cref="ReadFromCode"/>, which takes these lines as readily as the
    /// generated ones.
    /// </summary>
    public string BuildStyleDemoCode(ThemeStyle style, Theme editing)
    {
        StringBuilder code = new(1024);
        code.AppendLine("// The style writes behind the preview, one token per line.");
        code.AppendLine("// Paste this into an app's Apply, or into the code sheet and press Apply.");
        code.AppendLine();
        foreach (string name in DemoNumbers)
        {
            foreach (NumberToken token in NumberTokens)
            {
                if (token.Name == name)
                {
                    code.AppendLine($"style.{name} = {FormatFloat(token.Get(this))};");
                    break;
                }
            }
        }

        foreach (ColourSlot slot in Slots)
        {
            if (slot.Token == Token.Accent)
            {
                code.AppendLine();
                code.AppendLine("// Pin a colour for the mode on screen; the reset arrow in the Palette section follows the theme again.");
                code.AppendLine(slot.Assignment("style", slot[editing] ?? slot.Read(style)));
                break;
            }
        }

        ShadowLayer shadow = Shadows[LayerIndex(Elevation.Raised, 0)];
        code.AppendLine();
        code.AppendLine("// One shadow: the raised contact layer.");
        code.AppendLine(
            $"style.SetShadow(Elevation.Raised, 0, new Shadow(y: {FormatFloat(shadow.Y)}, blur: {FormatFloat(shadow.Blur)}, spread: {FormatFloat(shadow.Spread)}, alpha: {FormatFloat(shadow.Alpha)}));");
        return code.ToString();
    }

    public string BuildAppThemeCode()
    {
        StringBuilder code = new(4096);
        code.AppendLine("// Design.cs: paste beside Program.cs, then call ui.ApplyAppTheme() at the top of");
        code.AppendLine("// Draw, on every frame.");
        code.AppendLine("using CuiSharp;");
        code.AppendLine();
        code.AppendLine("internal static class AppTheme");
        code.AppendLine("{");
        code.AppendLine("    // Shape & motion and typography: one line per number in NumberTokens.");
        foreach (NumberToken token in NumberTokens)
        {
            code.AppendLine($"    public static float {token.Name} => {FormatFloat(token.Get(this))};");
        }
        code.AppendLine("    private static bool _initialized;");
        code.AppendLine();
        code.AppendLine("    public static void ApplyAppTheme(this Ui ui)");
        code.AppendLine("    {");
        code.AppendLine("        ThemeStyle style = ui.Style;");
        code.AppendLine();
        code.AppendLine("        if (!_initialized)");
        code.AppendLine("        {");
        code.AppendLine("            ApplyShape(style);");
        code.AppendLine("            ApplyTypography(style);");
        code.AppendLine("            // Comment below line out for hot reload to work");
        code.AppendLine("            _initialized = true;");
        code.AppendLine("        }");
        code.AppendLine();
        code.AppendLine("        if (ui.Theme == Theme.Dark)");
        code.AppendLine("        {");
        code.AppendLine("            ApplyDarkPalette(style);");
        code.AppendLine("        }");
        code.AppendLine("        else");
        code.AppendLine("        {");
        code.AppendLine("            ApplyLightPalette(style);");
        code.AppendLine("        }");
        code.AppendLine();
        code.AppendLine("        // Rebuilt by a theme switch and not kept by CUI, unlike the metrics above.");
        code.AppendLine("        ApplyElevation(style);");
        code.AppendLine("    }");
        code.AppendLine();
        code.AppendLine("    private static void ApplyShape(ThemeStyle style)");
        code.AppendLine("    {");
        code.AppendLine("        style.RadiusControl = RadiusControl;");
        code.AppendLine("        style.RadiusPanel = RadiusPanel;");
        code.AppendLine("        style.RadiusSurface = RadiusSurface;");
        code.AppendLine("        style.ControlSm = ControlSm;");
        code.AppendLine("        style.ControlMd = ControlMd;");
        code.AppendLine("        style.ControlLg = ControlLg;");
        code.AppendLine("        style.Motion = Motion;");
        code.AppendLine("    }");
        code.AppendLine();
        code.AppendLine("    private static void ApplyTypography(ThemeStyle style)");
        code.AppendLine("    {");
        code.AppendLine("        style.TextXs = TextXs;");
        code.AppendLine("        style.TextSm = TextSm;");
        code.AppendLine("        style.TextBody = TextBody;");
        code.AppendLine("        style.TextLg = TextLg;");
        for (int level = 1; level <= 4; level++)
        {
            code.AppendLine($"        style.SetHeading({level}, Heading{level});");
        }

        code.AppendLine("        style.FontScale = FontScale;");
        code.AppendLine("    }");

        AppendPaletteMethod(code, Theme.Light, "ApplyLightPalette");
        AppendPaletteMethod(code, Theme.Dark, "ApplyDarkPalette");

        code.AppendLine();
        code.AppendLine("    private static void ApplyElevation(ThemeStyle style)");
        code.AppendLine("    {");
        foreach (Elevation elevation in Elevations)
        {
            for (int layer = 0; layer < 2; layer++)
            {
                ShadowLayer shadow = Shadows[LayerIndex(elevation, layer)];
                code.AppendLine(
                    $"        style.SetShadow(Elevation.{elevation}, {layer}, new Shadow(y: {FormatFloat(shadow.Y)}, blur: {FormatFloat(shadow.Blur)}, spread: {FormatFloat(shadow.Spread)}, alpha: {FormatFloat(shadow.Alpha)}));");
            }
        }

        code.AppendLine("    }");
        code.AppendLine("}");
        return code.ToString();
    }

    private void AppendPaletteMethod(StringBuilder code, Theme theme, string methodName)
    {
        code.AppendLine();
        code.AppendLine($"    private static void {methodName}(ThemeStyle style)");
        code.AppendLine("    {");

        bool any = false;
        foreach (ColourSlot slot in Slots)
        {
            if (slot[theme] is { } colour)
            {
                code.AppendLine($"        {slot.Assignment("style", colour)}");
                any = true;
            }
        }

        if (!any)
        {
            code.AppendLine("        // Untouched tokens follow CUI's palette and active accent.");
        }

        code.AppendLine("    }");
    }

    private static string FormatFloat(float value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture) + "f";

    // The printed numbers are static get-only properties, not fields or constants: dotnet watch
    // replaces method bodies live but never re-runs a field initializer, so a field edit shows
    // nothing until restart (ENC0118). An edit to the literal in a property body reaches the
    // running app on the next frame — with the _initialized line commented out, that is the whole
    // iteration loop. Static, so any code in the app reads AppTheme.RadiusControl directly.

    // Reading the generated code back, as a set of patterns that mirror what the NumberTokens
    // printing, ColourSlot.Assignment and ApplyElevation write. Each one stands alone, so a pane
    // holding a single edited line applies the same way as a paste of the whole class, and a
    // hand-written variant of either still reads.
    private static readonly Regex NumberPattern = new(
        @"public\s+(?:(?:readonly|const|static)\s+)*float\s+(?<name>\w+)\s*(?:=\s*(?<assign>[-+0-9.eE]+)f?\s*;|=>\s*(?<arrow>[-+0-9.eE]+)f?\s*;)",
        RegexOptions.CultureInvariant);

    // The style-demo form: one write per line, exactly as ApplyAppTheme makes them. Reads the same
    // way a hand-edited line inside ApplyShape or ApplyTypography would.
    private static readonly Regex StyleAssignPattern = new(
        @"style\s*\.\s*(?<name>\w+)\s*=\s*(?<value>[-+0-9.eE]+)f?\s*;",
        RegexOptions.CultureInvariant);

    private static readonly Regex ColourPattern = new(
        @"style\s*(?:\[\s*Token\.(?<token>\w+)\s*\]|\.(?<tone>Tone\w+))\s*=\s*Color\.(?:Rgb|Rgba)\(\s*0x(?<hex>[0-9a-fA-F]+)\s*\)",
        RegexOptions.CultureInvariant);

    private static readonly Regex ShadowPattern = new(
        @"style\.SetShadow\(\s*Elevation\.(?<elevation>\w+)\s*,\s*(?<layer>[01])\s*,\s*new\s+Shadow\(\s*"
        + @"y:\s*(?<y>[-+0-9.eE]+)f?\s*,\s*blur:\s*(?<blur>[-+0-9.eE]+)f?\s*,\s*"
        + @"spread:\s*(?<spread>[-+0-9.eE]+)f?\s*,\s*alpha:\s*(?<alpha>[-+0-9.eE]+)f?\s*\)",
        RegexOptions.CultureInvariant);

    // A colour belongs to the mode block it is written in: the definitions, never the calls, since a
    // call names both palettes from Apply and would claim every colour after it.
    private static readonly Regex PaletteBlockPattern = new(
        @"Apply(?<mode>Light|Dark)Palette\s*\(\s*ThemeStyle",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Read generated design-token code back into the tokens: a number wherever it appears, a colour
    /// or a shadow in the mode block that holds it. Whatever the text does not mention keeps the value
    /// it has, so pasting one changed line moves one setting. How many settings moved.
    /// </summary>
    public int ReadFromCode(string code, Theme editing)
    {
        int taken = 0;
        foreach (Match number in NumberPattern.Matches(code))
        {
            string value = number.Groups["assign"].Success ? number.Groups["assign"].Value : number.Groups["arrow"].Value;
            if (TrySetNumber(number.Groups["name"].Value, value))
            {
                taken++;
            }
        }

        foreach (Match assign in StyleAssignPattern.Matches(code))
        {
            if (TrySetNumber(assign.Groups["name"].Value, assign.Groups["value"].Value))
            {
                taken++;
            }
        }

        if (taken > 0)
        {
            // Shape, heights and type are the metrics CUI keeps, so they only reach the screen when
            // the model says they changed.
            MarkMetricsDirty();
        }

        foreach (Match colour in ColourPattern.Matches(code))
        {
            if (FindSlot(colour) is { } slot
                && TryColour(colour.Groups["hex"].Value, out Color value))
            {
                slot[ModeAt(code, colour.Index, editing)] = value;
                taken++;
            }
        }

        foreach (Match shadow in ShadowPattern.Matches(code))
        {
            if (TryElevation(shadow.Groups["elevation"].Value, out Elevation elevation)
                && TryFloat(shadow.Groups["y"].Value, out float y)
                && TryFloat(shadow.Groups["blur"].Value, out float blur)
                && TryFloat(shadow.Groups["spread"].Value, out float spread)
                && TryFloat(shadow.Groups["alpha"].Value, out float alpha))
            {
                ShadowLayer layer = Shadows[LayerIndex(elevation, int.Parse(shadow.Groups["layer"].Value, CultureInfo.InvariantCulture))];
                layer.Y = y;
                layer.Blur = blur;
                layer.Spread = spread;
                layer.Alpha = alpha;
                taken++;
            }
        }

        return taken;
    }

    /// <summary>Set the number a line names, through the one token table the printing also walks.</summary>
    private bool TrySetNumber(string name, string text)
    {
        if (!TryFloat(text, out float value))
        {
            return false;
        }

        foreach (NumberToken token in NumberTokens)
        {
            if (token.Name == name)
            {
                token.Set(this, value);
                return true;
            }
        }

        return false;
    }

    private ColourSlot? FindSlot(Match colour)
    {
        string token = colour.Groups["token"].Value;
        string tone = colour.Groups["tone"].Value;
        foreach (ColourSlot slot in Slots)
        {
            if ((token.Length > 0 && token == slot.Token.ToString())
                || (tone.Length > 0 && tone == $"Tone{slot.Tone}"))
            {
                return slot;
            }
        }

        return null;
    }

    /// <summary>#RRGGBB and #RRGGBBAA, the two literals the generator prints.</summary>
    private static bool TryColour(string hex, out Color colour)
    {
        colour = default;
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint packed))
        {
            return false;
        }

        colour = hex.Length == 8
            ? new Color((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed)
            : new Color((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed, 255);
        return true;
    }

    private static Theme ModeAt(string code, int index, Theme editing)
    {
        Theme mode = editing;
        foreach (Match block in PaletteBlockPattern.Matches(code))
        {
            if (block.Index > index)
            {
                break;
            }

            mode = block.Groups["mode"].Value == "Dark" ? Theme.Dark : Theme.Light;
        }

        return mode;
    }

    private static bool TryElevation(string name, out Elevation elevation)
    {
        elevation = name switch
        {
            "Raised" => Elevation.Raised,
            "Floating" => Elevation.Floating,
            _ => Elevation.Resting,
        };
        return name is "Resting" or "Raised" or "Floating";
    }

    private static bool TryFloat(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static ColourSlot[] CreateSlots() =>
    [
        // Surfaces
        new(0, "Background", Token.Background),
        new(0, "Surface", Token.Surface),
        new(0, "Raised surface", Token.SurfaceRaised),
        new(0, "Muted surface", Token.SurfaceMuted),
        // Text
        new(1, "Foreground", Token.Foreground),
        new(1, "Secondary text", Token.TextSecondary),
        new(1, "Muted text", Token.TextMuted),
        // Lines
        new(2, "Border", Token.Border),
        new(2, "Subtle border", Token.BorderSubtle),
        new(2, "Strong border", Token.BorderStrong),
        // Accent
        new(3, "Accent", Token.Accent),
        new(3, "Strong accent", Token.AccentStrong),
        new(3, "Subtle accent", Token.AccentSubtle),
        new(3, "Accent foreground", Token.AccentForeground),
        // Status
        new(4, "Success", Token.Success),
        new(4, "Warning", Token.Warning),
        new(4, "Danger", Token.Danger),
        new(4, "Info", Token.Info),
        // Controls
        new(5, "Control on", Token.ControlOn),
        new(5, "Control glyph", Token.ControlGlyph),
        new(5, "Control track", Token.ControlTrack),
        new(5, "Control track hover", Token.ControlTrackHover),
        new(5, "Control thumb", Token.ControlThumb),
        new(5, "Control thumb on", Token.ControlThumbOn),
        new(5, "Hover wash", Token.Hover),
        new(5, "Active wash", Token.Active),
        new(5, "Scrim", Token.Scrim),
        new(5, "Focus ring", Token.FocusRing),
        // Series
        new(6, "Series 1", Token.Series1),
        new(6, "Series 2", Token.Series2),
        new(6, "Series 3", Token.Series3),
        new(6, "Series 4", Token.Series4),
        new(6, "Series 5", Token.Series5),
        new(6, "Series 6", Token.Series6),
        // Tones (theme fields rather than palette tokens)
        new(7, "Info tone", Token.None, Tone.Info),
        new(7, "Teal tone", Token.None, Tone.Teal),
        new(7, "Violet tone", Token.None, Tone.Violet),
        new(7, "Rose tone", Token.None, Tone.Rose),
    ];
}

/// <summary>Mutable mirror of <see cref="Shadow"/> so scrub fields can bind its numbers by reference.</summary>
internal sealed class ShadowLayer
{
    public float Y;
    public float Blur;
    public float Spread;
    public float Alpha;

    public Shadow ToShadow() => new(Y, Blur, Spread, Alpha);

    public void Set(Shadow shadow)
    {
        Y = shadow.Y;
        Blur = shadow.Blur;
        Spread = shadow.Spread;
        Alpha = shadow.Alpha;
    }
}

/// <summary>
/// One editable colour: a palette token or one of the four tone fields, with a nullable override
/// per mode so untouched slots continue following the active theme and accent.
/// </summary>
internal sealed class ColourSlot(int group, string name, Token token, Tone tone = Tone.Neutral)
{
    private Color? _light;
    private Color? _dark;

    public int Group { get; } = group;
    public string Name { get; } = name;
    public Token Token { get; } = token;
    public Tone Tone { get; } = tone;
    public string Id { get; } = $"swatch:{name}";
    public string ResetTooltip { get; } = $"Follow the theme again for {name}";
    public string DefaultTooltip { get; } = $"{name} follows the theme";

    public Color? this[Theme theme]
    {
        get => theme == Theme.Dark ? _dark : _light;
        set
        {
            if (theme == Theme.Dark)
            {
                _dark = value;
            }
            else
            {
                _light = value;
            }
        }
    }

    public Color Read(ThemeStyle style) => Tone switch
    {
        Tone.Info => style.ToneInfo,
        Tone.Teal => style.ToneTeal,
        Tone.Violet => style.ToneViolet,
        Tone.Rose => style.ToneRose,
        _ => style[Token],
    };

    public void Write(ThemeStyle style, Color colour)
    {
        switch (Tone)
        {
            case Tone.Info:
                style.ToneInfo = colour;
                break;
            case Tone.Teal:
                style.ToneTeal = colour;
                break;
            case Tone.Violet:
                style.ToneViolet = colour;
                break;
            case Tone.Rose:
                style.ToneRose = colour;
                break;
            default:
                style[Token] = colour;
                break;
        }
    }

    public string Assignment(string target, Color colour) => Tone switch
    {
        Tone.Info => $"{target}.ToneInfo = {FormatLiteral(colour)};",
        Tone.Teal => $"{target}.ToneTeal = {FormatLiteral(colour)};",
        Tone.Violet => $"{target}.ToneViolet = {FormatLiteral(colour)};",
        Tone.Rose => $"{target}.ToneRose = {FormatLiteral(colour)};",
        _ => $"{target}[Token.{Token}] = {FormatLiteral(colour)};",
    };

    private static string FormatLiteral(Color colour) => colour.A == 255
        ? $"Color.Rgb(0x{colour.R:X2}{colour.G:X2}{colour.B:X2})"
        : $"Color.Rgba(0x{colour.R:X2}{colour.G:X2}{colour.B:X2}{colour.A:X2})";
}
