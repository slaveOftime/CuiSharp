// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@0.6.0-preview.*
#:property PublishAot=true
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property OutputType=WinExe
#:property CuiSharpStaticLink=true
#:property DebugType=none
#:property DebugSymbols=false
#:property AllowedReferenceRelatedFileExtensions=.none

using System.Globalization;
using System.Text;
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
    private bool _followSystem;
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
    private string _codeApp = "";
    private string _codeDesign = "";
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

    /// <summary>One editor row: a labelled slider that shows its value. True on the frame it moved.</summary>
    private static bool SliderRow(
        Ui ui,
        UiText label,
        ref float value,
        float min,
        float max,
        float step = 1f,
        string format = "%.0f") =>
        ui.Slider(label, ref value, min, max, new SliderOpts { Step = step, Format = format, ShowValue = true });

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
            if (SliderRow(ui, "Opacity", ref _opacity, 0f, 255f, 1f, "%.0f"))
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
        if (SliderRow(ui, "Width", ref width, 480f, 2200f, 20f, "%.0f"))
        {
            _width = (int)width;
            ui.Window?.SetSize(_width, _height);
            _codeDirty = true;
        }

        float height = _height;
        if (SliderRow(ui, "Height", ref height, 420f, 1400f, 20f, "%.0f"))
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
        bool changed = SliderRow(ui, "Control radius", ref _tokens.RadiusControl, 0f, 24f);
        changed |= SliderRow(ui, "Panel radius", ref _tokens.RadiusPanel, 0f, 28f);
        changed |= SliderRow(ui, "Surface radius", ref _tokens.RadiusSurface, 0f, 36f);
        ui.Muted("A control radius at or above half the control height draws a pill.");

        DrawGroupHeader(ui, "Control height");
        changed |= SliderRow(ui, "Small", ref _tokens.ControlSm, 20f, 56f);
        changed |= SliderRow(ui, "Default", ref _tokens.ControlMd, 24f, 64f);
        changed |= SliderRow(ui, "Large", ref _tokens.ControlLg, 28f, 88f);

        DrawGroupHeader(ui, "Motion");
        changed |= SliderRow(ui, "Motion scale", ref _tokens.Motion, 0f, 3f, 0.05f, "%.2f");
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
        bool changed = SliderRow(ui, "Extra small", ref _tokens.TextXs, 8f, 20f);
        changed |= SliderRow(ui, "Small", ref _tokens.TextSm, 8f, 24f);
        changed |= SliderRow(ui, "Body", ref _tokens.TextBody, 9f, 26f);
        changed |= SliderRow(ui, "Large", ref _tokens.TextLg, 10f, 32f);

        DrawGroupHeader(ui, "Headings");
        for (int level = 1; level <= 4; level++)
        {
            changed |= SliderRow(ui, $"Heading {level}", ref _tokens.Heading[level - 1], 12f, 72f);
        }

        DrawGroupHeader(ui, "Scale");
        changed |= SliderRow(ui, "Font scale", ref _tokens.FontScale, 0.5f, 2f, 0.05f, "%.2f");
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
            if (SliderRow(ui, slot.Name, ref alpha, 0f, 255f, 1f, "alpha %.0f"))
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
                    changed |= SliderRow(ui, "y offset", ref shadow.Y, -4f, 48f);
                    changed |= SliderRow(ui, "blur", ref shadow.Blur, 0f, 64f);
                    changed |= SliderRow(ui, "spread", ref shadow.Spread, -24f, 24f);
                    changed |= SliderRow(ui, "alpha", ref shadow.Alpha, 0f, 1f, 0.01f, "%.2f");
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
                    RefreshCodeIfNeeded();
                    CopyCode(ui, _codeDesign);
                }
            }

            DrawActionsCard(ui);
            DrawInputsCard(ui);
            DrawSelectionCard(ui);
            DrawTypeCard(ui);
            DrawSurfacesCard(ui);
            DrawStatusCard(ui);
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

        RefreshCodeIfNeeded();

        bool fresh = FrameStats.Frames < _copiedUntil;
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
            }

            ui.Muted(_codeTab == 0
                ? "Program.cs, beside the design tokens in the other tab. Opacity is only printed for a translucent backdrop."
                : "Design.cs. The other tab calls AppTheme.Apply(ui) first in Draw: metrics run once, colours stay pinned across theme switches.");

            if (fresh)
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

    private void RefreshCodeIfNeeded()
    {
        if (!_codeDirty)
        {
            return;
        }

        _codeDirty = false;
        _codeApp = BuildAppOptionsCode();
        _codeDesign = _tokens.BuildAppThemeCode();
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
        code.AppendLine("    AppTheme.Apply(ui);");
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
/// Live design tokens and per-mode palette overrides. Uses the same <see cref="Apply"/> split
/// that <see cref="BuildAppThemeCode"/> emits for consumer applications: static metrics are
/// written only when dirty, while mode-specific palette overrides and shadows stay synced.
/// </summary>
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

    // Shape & motion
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
        RadiusControl = other.RadiusControl;
        RadiusPanel = other.RadiusPanel;
        RadiusSurface = other.RadiusSurface;
        ControlSm = other.ControlSm;
        ControlMd = other.ControlMd;
        ControlLg = other.ControlLg;
        Motion = other.Motion;

        TextXs = other.TextXs;
        TextSm = other.TextSm;
        TextBody = other.TextBody;
        TextLg = other.TextLg;
        FontScale = other.FontScale;
        Array.Copy(other.Heading, Heading, Heading.Length);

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

    public string BuildAppThemeCode()
    {
        StringBuilder code = new(4096);
        code.AppendLine("// Design.cs: paste beside Program.cs, then call AppTheme.Apply(ui) at the top of Draw.");
        code.AppendLine("using CuiSharp;");
        code.AppendLine();
        code.AppendLine("/// <summary>");
        code.AppendLine("/// The app's design system: every token CUI draws with, in one place.");
        code.AppendLine("/// </summary>");
        code.AppendLine("/// <remarks>");
        code.AppendLine("/// <para>");
        code.AppendLine("/// Call <see cref=\"Apply\"/> before drawing, on every frame. In the steady state it writes");
        code.AppendLine("/// only the palette overrides for the mode on screen and the elevation shadows, because");
        code.AppendLine("/// CUI rebuilds both when the theme or the accent changes; with no colour pinned it writes");
        code.AppendLine("/// the shadows alone.");
        code.AppendLine("/// </para>");
        code.AppendLine("/// <para>");
        code.AppendLine("/// Shape, control heights and type are written once: CUI keeps them across a theme or");
        code.AppendLine("/// accent switch, and an app does not change them at run time. Change a constant here and");
        code.AppendLine("/// the whole app follows on its next frame.");
        code.AppendLine("/// </para>");
        code.AppendLine("/// <para>");
        code.AppendLine("/// A colour that is not pinned stays CUI's, following the theme and the accent.");
        code.AppendLine("/// </para>");
        code.AppendLine("/// </remarks>");
        code.AppendLine("internal static class AppTheme");
        code.AppendLine("{");
        code.AppendLine("    private static bool _initialized;");
        code.AppendLine();
        code.AppendLine("    // Shape & motion");
        AppendConst(code, "RadiusControl", RadiusControl);
        AppendConst(code, "RadiusPanel", RadiusPanel);
        AppendConst(code, "RadiusSurface", RadiusSurface);
        AppendConst(code, "ControlSm", ControlSm);
        AppendConst(code, "ControlMd", ControlMd);
        AppendConst(code, "ControlLg", ControlLg);
        AppendConst(code, "Motion", Motion);
        code.AppendLine();
        code.AppendLine("    // Typography");
        AppendConst(code, "TextXs", TextXs);
        AppendConst(code, "TextSm", TextSm);
        AppendConst(code, "TextBody", TextBody);
        AppendConst(code, "TextLg", TextLg);
        for (int level = 1; level <= 4; level++)
        {
            AppendConst(code, $"Heading{level}", Heading[level - 1]);
        }

        AppendConst(code, "FontScale", FontScale);
        code.AppendLine();
        code.AppendLine("    public static void Apply(Ui ui)");
        code.AppendLine("    {");
        code.AppendLine("        ThemeStyle style = ui.Style;");
        code.AppendLine();
        code.AppendLine("        if (!_initialized)");
        code.AppendLine("        {");
        code.AppendLine("            ApplyShape(style);");
        code.AppendLine("            ApplyTypography(style);");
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

    private static void AppendConst(StringBuilder code, string name, float value) =>
        code.AppendLine($"    public const float {name} = {FormatFloat(value)};");

    private static string FormatFloat(float value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture) + "f";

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

/// <summary>Mutable mirror of <see cref="Shadow"/> so sliders can bind its fields by reference.</summary>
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
