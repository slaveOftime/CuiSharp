// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@0.6.0-preview.8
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
// Theme Generator — edit every CUI design token live and copy the C# that
// reproduces it.
//
//   run     dotnet run theme-generator.cs
//   ship    dotnet publish theme-generator.cs -c Release -o .
//   drive   dotnet cui tree|png|session -p theme-generator.cs
//
// STRUCTURE (top to bottom)
//   Entry          ThemeGenerator.Run -> CuiApp.Run
//   ThemeGenerator window shell: header, body, footer, shortcuts
//   EditorState    the model: window, tokens, code sheet, and its mutations
//   EditorPanel    left column: Window / Shape / Type / Palette / Elevation
//   PreviewPanel   right column: the controls the tokens draw
//   CodeSheet      right sheet: App options / Design tokens, copy and apply
//   AppOptionsCode builds and reads the CuiAppOptions C#
//   ThemeSpec      tokens + the Design.cs generator/reader
//   ShadowLayer    mutable shadow for scrub fields
//   ColourSlot     one editable colour, pinned per mode
//   ThemePreset    one design system as tokens
//   Presets        the built-in start points
//
// CRITICAL
//   - Ui and every scope are ref structs: `using`, never capture, never await.
//   - A frame allocates 0 B in steady state: hoist labels and ids.
//   - Structural tokens apply only when dirty; palette and shadows every frame.
//   - Untouched colours follow the theme; a touched colour pins one mode.
//   - The code sheet writes and reads one token table, so they cannot disagree.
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

/// <summary>Every default the window and the reset actions share.</summary>
internal static class ThemeDefaults
{
    public const string Title = "Theme generator";
    public const int Width = 1280;
    public const int Height = 840;
    public const int MinWidth = 880;
    public const int MinHeight = 600;
    public const float Opacity = 235f;
}

// ---- 1. Window shell ------------------------------------------------------

/// <summary>
/// Token editor on the left, live control preview on the right, and a sheet that exports the
/// current window options and design system as paste-ready C#.
/// </summary>
internal sealed class ThemeGenerator
{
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

    internal static readonly Backdrop[] BackdropValues =
    [
        Backdrop.Window, Backdrop.Sidebar, Backdrop.Popover,
        Backdrop.Blur, Backdrop.BlurAlways, Backdrop.Translucent, Backdrop.None,
    ];

    internal static readonly string[] BackdropNames =
    [
        "Window (Mica)", "Sidebar (Mica Alt)", "Popover (Acrylic)",
        "Blur while focused", "Blur always", "Translucent", "Opaque",
    ];

    private readonly EditorState _state = new();
    private readonly EditorPanel _editor;
    private readonly PreviewPanel _preview;
    private readonly CodeSheet _sheet;

    public ThemeGenerator()
    {
        _editor = new EditorPanel(_state);
        _preview = new PreviewPanel(_state);
        _sheet = new CodeSheet(_state);
    }

    public static int Run()
    {
        ThemeGenerator app = new();

        return CuiApp.Run(
            new CuiAppOptions
            {
                Title = app._state.Title,
                Width = app._state.Width,
                Height = app._state.Height,
                MinWidth = ThemeDefaults.MinWidth,
                MinHeight = ThemeDefaults.MinHeight,
                CustomTitleBar = true,
                FollowSystemTheme = true,
                Backdrop = app._state.Requested,
                BackdropOpacity = (byte)app._state.Opacity,
            },
            app.Draw);
    }

    public void Draw(Ui ui)
    {
        ui.UseSystemFontFallbacks();

        if (!_state.Captured)
        {
            _state.Capture(ui);
        }

        if (_state.FollowSystem && _state.Theme != ui.Theme)
        {
            _state.Theme = ui.Theme;
            _state.CodeDirty = true;
        }

        _state.Tokens.Apply(ui);

        if (!ui.WantsKeyboard)
        {
            if (ui.Shortcut(KeyMods.Primary, Key.J))
            {
                _state.SetTheme(ui, _state.Theme == Theme.Light ? Theme.Dark : Theme.Light);
            }

            if (ui.Shortcut(KeyMods.Primary, Key.E))
            {
                _state.CodeOpen = !_state.CodeOpen;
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
            using (ui.Disabled(_state.CodeOpen))
            {
                DrawHeader(ui);
                DrawBody(ui);
                ui.Separator();
                DrawFooter(ui);
            }
        }

        _sheet.Draw(ui);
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
                Gap = 8,
                Bg = Color.Foreground,
                Align = Align.Center,
                Justify = Justify.Center,
            }))
            {
                ui.Text("T", new TextOpts { Font = Font.Display, Size = 15, Color = Color.Surface, LineHeight = 1f });
            }

            ui.Heading(_state.Title, 3);
            ui.Muted($"{_state.Theme} · {_state.Accent} accent");

            ui.Spacer();

            int mode = (int)_state.Theme;
            if (ui.Segmented("mode-header", Modes, ref mode, new SegmentedOpts { Size = ControlSize.Sm, Icons = ModeIcons }))
            {
                _state.SetTheme(ui, (Theme)mode);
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
                _state.CodeOpen = true;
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
                    _state.ResetPalette();
                }

                if (ui.MenuItem("Reset every token", new MenuItemOpts { Icon = Icons.RotateCcw }))
                {
                    _state.ResetTokens();
                }

                ui.MenuSeparator();

                if (ui.MenuItem("Reset the window", new MenuItemOpts { Icon = Icons.Monitor }))
                {
                    _state.ResetWindow(ui);
                }
            }
        }
    }

    private void DrawBody(Ui ui)
    {
        using (ui.Row(new Box { Width = Size.Fill, Height = Size.Fill, Align = Align.Stretch }))
        {
            _editor.Draw(ui, SectionNames, SectionIcons);
            ui.Separator();
            _preview.Draw(ui);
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
            ui.Badge(BackdropNames[_state.BackdropIndex], new BadgeOpts { Size = ControlSize.Sm, Dot = true });
            if (_state.Requested != _state.Applied)
            {
                ui.Muted($"{BackdropNames[_state.BackdropIndex]} is not available here, {BackdropLabel(_state.Applied)} is in use");
            }

            ui.Spacer();

            int overrides = _state.Tokens.CountPaletteOverrides();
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

    public static string[] Themes => Modes;
    public static string[] ThemeIcons => ModeIcons;
    public static string[] Accents => AccentNames;
}

// ---- 2. Editor state ------------------------------------------------------

/// <summary>
/// The one model behind the editor, the preview and the code sheet: the live window settings, the
/// token state, and the mutations that keep them consistent. Panels read it; only its own methods
/// write it.
/// </summary>
internal sealed class EditorState
{
    // Window.
    public string Title = ThemeDefaults.Title;
    public int Width = ThemeDefaults.Width;
    public int Height = ThemeDefaults.Height;
    public float Opacity = ThemeDefaults.Opacity;
    public Theme Theme = Theme.Light;
    public Accent Accent = CuiSharp.Accent.Neutral;
    public int BackdropIndex;
    public bool CustomTitleBar = true;
    public bool FollowSystem = true;
    public bool CaptionUnavailable;
    public Backdrop Requested = Backdrop.Window;
    public Backdrop Applied = Backdrop.Window;
    public ThemePreset? Preset;

    // Design tokens: the live state and the baseline captured from CUI on the first frame.
    public readonly ThemeSpec Tokens = new();
    public readonly ThemeSpec Baseline = new();
    public bool Captured;

    // Editor navigation.
    public EditorSection Section = EditorSection.Window;
    public readonly bool[] GroupOpen = [true, true, false, false, false, false, false, false];

    // Code sheet.
    public bool CodeOpen;
    public int CodeTab;
    public long CopiedUntil;
    public long AppliedUntil;
    public int AppliedCount;
    public string CodeApp = "";
    public string CodeDesign = "";
    public string CodeStyle = "";
    public bool CodeDirty = true;

    public void Capture(Ui ui)
    {
        ThemeStyle style = ui.Style;
        Tokens.Capture(style);
        Baseline.Capture(style);
        Theme = ui.Theme;
        Accent = ui.Accent;
        Captured = true;
    }

    public void SetTheme(Ui ui, Theme theme)
    {
        if (FollowSystem)
        {
            FollowSystem = false;
            ui.Window?.SetFollowSystemTheme(false);
        }

        Theme = theme;
        ui.Theme = theme;
        CodeDirty = true;
    }

    public void ResetPalette()
    {
        Tokens.ResetPalette();
        CodeDirty = true;
    }

    public void ResetTokens()
    {
        Preset = null;
        Tokens.ResetPalette();
        Tokens.CopyFrom(Baseline);
        CodeDirty = true;
    }

    /// <summary>
    /// Start from a design system: its numbers, shadows and palette go onto the tokens, its accent
    /// goes on the window, and the start-point picker itself is left showing the system you started
    /// from, since that is what the tokens now hold. The palette is cleared first, so a row a system
    /// does not name follows CUI again instead of keeping the previous system's colour.
    /// </summary>
    public void ApplyPreset(Ui ui, ThemePreset preset)
    {
        Preset = preset;
        Tokens.ResetPalette();
        preset.ApplyTo(Tokens);
        Accent = preset.Accent;
        ui.Accent = Accent;
        CodeDirty = true;
    }

    public void ResetWindow(Ui ui)
    {
        Title = ThemeDefaults.Title;
        Width = ThemeDefaults.Width;
        Height = ThemeDefaults.Height;
        Opacity = ThemeDefaults.Opacity;
        BackdropIndex = 0;
        Requested = ThemeGenerator.BackdropValues[BackdropIndex];
        CustomTitleBar = true;
        FollowSystem = false;
        Accent = CuiSharp.Accent.Neutral;
        ui.Accent = CuiSharp.Accent.Neutral;
        SetTheme(ui, Theme.Light);

        if (ui.Window is { } window)
        {
            window.SetFollowSystemTheme(false);
            window.SetTitle(Title);
            window.SetSize(Width, Height);
            window.SetBackdropOpacity((byte)Opacity);
            window.SetBackdrop(Requested);
            Applied = window.Backdrop;
            CaptionUnavailable = !window.SetCustomTitleBar(true);
        }

        CodeDirty = true;
    }

    public void RefreshCode(Ui ui)
    {
        if (!CodeDirty)
        {
            return;
        }

        CodeDirty = false;
        CodeApp = AppOptionsCode.Build(this);
        CodeDesign = Tokens.BuildAppThemeCode();
        CodeStyle = Tokens.BuildStyleDemoCode(ui.Style, Theme);
    }

    public void Copy(Ui ui, string code)
    {
        ui.SetClipboard(code);
        CopiedUntil = FrameStats.Frames + 120;
        ui.RequestRedraw();
    }

    /// <summary>
    /// Read the pane on screen back into the app. Token numbers, colours and shadows go to
    /// <see cref="Tokens"/>, window settings to the live window. Text the app does not recognise is
    /// left alone, so a paste of one edited line is as good as a paste of the whole class.
    /// </summary>
    public void ApplyCode(Ui ui)
    {
        int taken = CodeTab == 0
            ? AppOptionsCode.Read(this, ui, CodeApp)
            : Tokens.ReadFromCode(CodeDesign, Theme);

        if (taken > 0)
        {
            // The model now says what the text says, so the text stays as the user wrote it; only a
            // later edit in the left column earns a fresh print over their formatting.
            CodeDirty = false;
        }

        AppliedCount = taken;
        AppliedUntil = FrameStats.Frames + 300;
        ui.RequestRedraw();
    }
}

// ---- 3. Left editor -------------------------------------------------------

/// <summary>The token editor: the section list, the scroll column, and one section at a time.</summary>
internal sealed class EditorPanel(EditorState state)
{
    private static readonly string[] LayerNames = ["Contact shadow", "Cast shadow"];

    public void Draw(Ui ui, string[] sectionNames, string[] sectionIcons)
    {
        using (ui.Column(new Box { Width = Size.Px(352), Height = Size.Fill }))
        {
            using (ui.Column(new Box { Pad = 8, Gap = 1, Width = Size.Fill }))
            {
                for (int i = 0; i < sectionNames.Length; i++)
                {
                    EditorSection item = (EditorSection)i;
                    if (ui.ListItem(sectionNames[i], new ListItemOpts { Icon = sectionIcons[i], Selected = state.Section == item }))
                    {
                        state.Section = item;
                    }
                }
            }

            ui.Separator();

            using (ui.Scroll(new ScrollOpts { Id = "tokens", Width = Size.Fill, FadeEdges = true }))
            using (ui.Column(new Box { Pad = 16, Gap = 16, PadBottom = 56, Width = Size.Fill }))
            {
                switch (state.Section)
                {
                    case EditorSection.Shape:
                        DrawShape(ui);
                        break;
                    case EditorSection.Type:
                        DrawType(ui);
                        break;
                    case EditorSection.Palette:
                        DrawPalette(ui);
                        break;
                    case EditorSection.Elevation:
                        DrawElevation(ui);
                        break;
                    default:
                        DrawWindow(ui);
                        break;
                }
            }
        }
    }

    private void DrawWindow(Ui ui)
    {
        DrawIntro(ui, "Window", "The frame the theme is drawn in. A material shows through the window, not through the cards.");

        DrawGroupHeader(ui, "Start from");
        int preset = state.Preset is { } chosen ? Array.IndexOf(Presets.All, chosen) : -1;
        if (ui.Select("start-from", Presets.Names, ref preset, new SelectOpts { Label = "A design system", Width = Size.Fill }))
        {
            state.ApplyPreset(ui, Presets.All[preset]);
        }

        ui.Muted($"{state.Preset?.Note ?? "Pick one to overwrite the numbers, the shadows and the palette below."} — {state.Preset?.Origin ?? "the editor stays as it is"}.");

        DrawGroupHeader(ui, "Appearance");
        int mode = (int)state.Theme;
        if (ui.Segmented("mode", ThemeGenerator.Themes, ref mode, new SegmentedOpts { Icons = ThemeGenerator.ThemeIcons, FullWidth = true }))
        {
            state.SetTheme(ui, (Theme)mode);
        }

        int accent = (int)state.Accent;
        if (ui.Select("accent", ThemeGenerator.Accents, ref accent, new SelectOpts { Label = "Accent", Width = Size.Fill }))
        {
            state.Accent = (Accent)accent;
            ui.Accent = state.Accent;
            state.CodeDirty = true;
        }

        if (ui.Switch("Follow the system theme", ref state.FollowSystem))
        {
            ui.Window?.SetFollowSystemTheme(state.FollowSystem);
            state.CodeDirty = true;
        }

        DrawGroupHeader(ui, "Material");
        int backdrop = state.BackdropIndex;
        if (ui.Select("backdrop", ThemeGenerator.BackdropNames, ref backdrop, new SelectOpts { Label = "Backdrop", Width = Size.Fill }))
        {
            state.BackdropIndex = backdrop;
            state.Requested = ThemeGenerator.BackdropValues[backdrop];
            if (ui.Window is { } window)
            {
                window.SetBackdrop(state.Requested);
                state.Applied = window.Backdrop;
                state.CaptionUnavailable = false;
            }

            state.CodeDirty = true;
        }

        bool translucent = state.Requested == Backdrop.Translucent;
        using (ui.Disabled(!translucent))
        {
            if (ScrubRow(ui, "Opacity", ref state.Opacity, 0f, 255f))
            {
                ui.Window?.SetBackdropOpacity((byte)state.Opacity);
                state.CodeDirty = true;
            }
        }

        if (!translucent)
        {
            ui.Muted("Opacity only shows through a translucent window.");
        }

        if (state.CaptionUnavailable)
        {
            ui.Secondary("This material has no system caption to hand back; Alt+F4 still closes.");
        }

        DrawGroupHeader(ui, "Caption");
        if (ui.Switch("App-drawn title bar", ref state.CustomTitleBar))
        {
            if (ui.Window is { } window)
            {
                state.CaptionUnavailable = !window.SetCustomTitleBar(state.CustomTitleBar);
            }

            state.CodeDirty = true;
        }

        if (ui.Input("title", ref state.Title, new InputOpts { Label = "Title", Hint = "The caption, and the code" }).Changed)
        {
            ui.Window?.SetTitle(state.Title);
            state.CodeDirty = true;
        }

        DrawGroupHeader(ui, "Startup size");
        float width = state.Width;
        if (ScrubRow(ui, "Width", ref width, 480f, 2200f, 20f, suffix: "px"))
        {
            state.Width = (int)width;
            ui.Window?.SetSize(state.Width, state.Height);
            state.CodeDirty = true;
        }

        float height = state.Height;
        if (ScrubRow(ui, "Height", ref height, 420f, 1400f, 20f, suffix: "px"))
        {
            state.Height = (int)height;
            ui.Window?.SetSize(state.Width, state.Height);
            state.CodeDirty = true;
        }

        ui.Muted("Sets the window now, and the startup size in the code.");
    }

    private void DrawShape(Ui ui)
    {
        DrawIntro(ui, "Shape and motion", "Every corner, every control height, and how much the theme animates.");

        DrawGroupHeader(ui, "Radius");
        bool changed = ScrubRow(ui, "Control radius", ref state.Tokens.RadiusControl, 0f, 24f, suffix: "pt");
        changed |= ScrubRow(ui, "Panel radius", ref state.Tokens.RadiusPanel, 0f, 28f, suffix: "pt");
        changed |= ScrubRow(ui, "Surface radius", ref state.Tokens.RadiusSurface, 0f, 36f, suffix: "pt");
        ui.Muted("A control radius at or above half the control height draws a pill.");

        DrawGroupHeader(ui, "Control height");
        changed |= ScrubRow(ui, "Small", ref state.Tokens.ControlSm, 20f, 56f, suffix: "pt");
        changed |= ScrubRow(ui, "Default", ref state.Tokens.ControlMd, 24f, 64f, suffix: "pt");
        changed |= ScrubRow(ui, "Large", ref state.Tokens.ControlLg, 28f, 88f, suffix: "pt");

        DrawGroupHeader(ui, "Motion");
        changed |= ScrubRow(ui, "Motion scale", ref state.Tokens.Motion, 0f, 3f, 0.05f, "%.2f");
        ui.Muted("1 is normal, 0 is reduced motion, above 1 is slow motion: the dial for watching a transition.");

        if (changed)
        {
            state.Tokens.MarkMetricsDirty();
            state.CodeDirty = true;
        }
    }

    private void DrawType(Ui ui)
    {
        DrawIntro(ui, "Type", "Four text sizes, four headings, and the one multiplier that moves all of them.");

        DrawGroupHeader(ui, "Text");
        bool changed = ScrubRow(ui, "Extra small", ref state.Tokens.TextXs, 8f, 20f, suffix: "pt");
        changed |= ScrubRow(ui, "Small", ref state.Tokens.TextSm, 8f, 24f, suffix: "pt");
        changed |= ScrubRow(ui, "Body", ref state.Tokens.TextBody, 9f, 26f, suffix: "pt");
        changed |= ScrubRow(ui, "Large", ref state.Tokens.TextLg, 10f, 32f, suffix: "pt");

        DrawGroupHeader(ui, "Headings");
        for (int level = 1; level <= 4; level++)
        {
            changed |= ScrubRow(ui, $"Heading {level}", ref state.Tokens.Heading[level - 1], 12f, 72f, suffix: "pt");
        }

        DrawGroupHeader(ui, "Scale");
        changed |= ScrubRow(ui, "Font scale", ref state.Tokens.FontScale, 0.5f, 2f, 0.05f, "%.2f");
        ui.Muted("Multiplies every size CUI draws, so a text-size preference is one number, not eleven.");

        if (changed)
        {
            state.Tokens.MarkMetricsDirty();
            state.CodeDirty = true;
        }
    }

    private void DrawPalette(Ui ui)
    {
        DrawIntro(ui, "Palette", "A colour left alone follows the theme. One you touch is pinned, in the mode you touched it in.");

        ThemeStyle style = ui.Style;
        for (int group = 0; group < ThemeSpec.PaletteGroups.Length; group++)
        {
            using OpenScope open = ui.Accordion(ThemeSpec.PaletteGroups[group], ref state.GroupOpen[group]);
            if (!open)
            {
                continue;
            }

            using (ui.Column(new Box { Gap = 8, PadTop = 8, Width = Size.Fill }))
            {
                foreach (ColourSlot slot in state.Tokens.Slots)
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
        Color current = slot[state.Theme] ?? slot.Read(style);
        bool overridden = slot[state.Theme] is not null;

        using (ui.Row(new Box { Gap = 8, Align = Align.Center, Width = Size.Fill }))
        {
            Color picked = current;
            if (ui.ColorPicker(slot.Id, ref picked))
            {
                slot[state.Theme] = picked;
                state.CodeDirty = true;
            }

            float alpha = current.A;
            if (ScrubRow(ui, slot.Name, ref alpha, 0f, 255f, suffix: "alpha"))
            {
                slot[state.Theme] = new Color(current.R, current.G, current.B, (byte)alpha);
                state.CodeDirty = true;
            }

            if (ui.IconButton(Icons.RotateCcw, new ButtonOpts
            {
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
                Disabled = !overridden,
                Tooltip = overridden ? slot.ResetTooltip : slot.DefaultTooltip,
            }))
            {
                slot[state.Theme] = null;
                state.CodeDirty = true;
            }
        }
    }

    private void DrawElevation(Ui ui)
    {
        DrawIntro(ui, "Elevation", "Three elevations, two shadow layers each: the contact shadow and the wider cast.");

        bool changed = false;
        for (int e = 0; e < ThemeSpec.Elevations.Length; e++)
        {
            Elevation elevation = ThemeSpec.Elevations[e];
            DrawGroupHeader(ui, ThemeSpec.ElevationNames[e]);

            for (int layer = 0; layer < 2; layer++)
            {
                ShadowLayer shadow = state.Tokens.Shadows[ThemeSpec.LayerIndex(elevation, layer)];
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
            state.CodeDirty = true;
        }
    }

    private static void DrawIntro(Ui ui, string title, string hint)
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
}

// ---- 4. Right preview -----------------------------------------------------

/// <summary>The controls the tokens draw: cards for actions, inputs, selection, type, surfaces and status.</summary>
internal sealed class PreviewPanel(EditorState state)
{
    private static readonly string[] Sizes = ["Small", "Default", "Large"];
    private static readonly string[] Densities = ["Compact", "Comfortable", "Spacious"];
    private static readonly string[] PreviewTabs = ["Overview", "Tokens", "Window"];

    // Preview widget state, isolated from the theme tokens.
    private string _name = "Aurora";
    private string _search = "";
    private bool _switch = true;
    private bool _check;
    private float _slider = 62f;
    private int _segmented = 1;
    private int _radio = 1;
    private int _select = 1;
    private int _tabs;
    private readonly bool[] _chips = [true, false, false];

    public void Draw(Ui ui)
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
            DrawIntro(ui);
            DrawActions(ui);
            DrawInputs(ui);
            DrawSelection(ui);
            DrawType(ui);
            DrawSurfaces(ui);
            DrawStatus(ui);
            DrawStyleDemo(ui);
        }
    }

    private void DrawIntro(Ui ui)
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
                CopyDesign(ui);
            }
        }
    }

    private void CopyDesign(Ui ui)
    {
        state.RefreshCode(ui);
        state.Copy(ui, state.CodeDesign);
    }

    private void DrawActions(Ui ui)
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

    private void DrawInputs(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 12, Width = Size.Fill }))
        {
            ui.Heading("Inputs", 4);
            ui.Secondary("Fields, toggles and the slider track share the control height and the control radius.");

            using (ui.Row(new Box { Gap = 16, Wrap = true, Width = Size.Fill, Align = Align.Start }))
            {
                using (ui.Column(new Box { Gap = 10, Width = Size.Grow(1), MinWidth = 220 }))
                {
                    ui.Input("preview-name", ref _name, new InputOpts { Label = "Theme name", Icon = Icons.Type });
                    ui.Search("preview-search", ref _search, new InputOpts { Placeholder = "Search tokens" });
                    ui.Select("preview-density", Densities, ref _select, new SelectOpts { Width = Size.Fill });
                }

                using (ui.Column(new Box { Gap = 10, Width = Size.Grow(1), MinWidth = 220 }))
                {
                    ui.Switch("Wrap the toolbar", ref _switch);
                    ui.Checkbox("Snap radii to 2 pt", ref _check);
                    ui.Slider("Amount", ref _slider, 0f, 100f, new SliderOpts { Format = "%.0f%%", ShowValue = true });
                }
            }
        }
    }

    private void DrawSelection(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 12, Width = Size.Fill }))
        {
            ui.Heading("Selection", 4);
            ui.Secondary("Segmented controls, tabs, chips and radios are drawn from the accent and the radii.");

            using (ui.Row(new Box { Gap = 12, Wrap = true, Width = Size.Fill, Align = Align.Center }))
            {
                ui.Segmented("preview-size", Sizes, ref _segmented);
                ui.RadioGroup("preview-radio", Sizes, ref _radio);
            }

            ui.Tabs("preview-tabs", PreviewTabs, ref _tabs);

            using (ui.Row(new Box { Gap = 8, Wrap = true, Width = Size.Fill, Align = Align.Center }))
            {
                ui.Chip("Primary", ref _chips[0], new ChipOpts { Icon = Icons.Sparkles });
                ui.Chip("Secondary", ref _chips[1]);
                ui.Chip("Disabled", ref _chips[2], new ChipOpts { Disabled = true });
            }
        }
    }

    private void DrawType(Ui ui)
    {
        using (ui.Card(new Card { Pad = 16, Gap = 10, Width = Size.Fill }))
        {
            ui.Heading("Type", 4);
            ui.Secondary("The heading scale, then the four text sizes the rest of an app is written in.");
            ui.Heading("Heading 2", 2);
            ui.Heading("Heading 3", 3);
            ui.Heading("Heading 4", 4);
            ui.Text($"Large — {state.Tokens.TextLg:0.#} pt", new TextOpts { Size = state.Tokens.TextLg });
            ui.Text($"Body — {state.Tokens.TextBody:0.#} pt");
            ui.Secondary($"Secondary — {state.Tokens.TextSm:0.#} pt");
            ui.Muted($"Muted — {state.Tokens.TextXs:0.#} pt, at a font scale of {state.Tokens.FontScale:0.00}");
        }
    }

    private void DrawSurfaces(Ui ui)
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
                Radius = state.Tokens.RadiusPanel,
                Bg = Color.SurfaceRaised,
                Border = 1,
                BorderColor = Color.Border,
                Width = Size.Fill,
            }))
            {
                ui.Muted($"A panel — radius {state.Tokens.RadiusPanel:0.#} pt");
                using (ui.Row(new Box { Gap = 8, Wrap = true, Align = Align.Center }))
                {
                    ui.Button("Inside it", new ButtonOpts { Size = ControlSize.Sm, Variant = ButtonVariant.Secondary });
                    ui.Button("Concentric", new ButtonOpts { Size = ControlSize.Sm });
                    ui.Segmented("preview-panel", Sizes, ref _segmented, new SegmentedOpts { Size = ControlSize.Sm });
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
            Radius = state.Tokens.RadiusSurface,
            Bg = Color.Surface,
            Border = 1,
            BorderColor = Color.FromToken(Token.BorderSubtle),
            Elevation = elevation,
        }))
        {
            ui.Label(name);
            ui.Muted($"radius {state.Tokens.RadiusSurface:0.#}");
        }
    }

    private void DrawStatus(Ui ui)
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
                DrawStat(ui, "Palette", state.Tokens.CountPaletteOverrides().ToString(CultureInfo.InvariantCulture), "colours pinned");
                DrawStat(ui, "Body text", $"{state.Tokens.TextBody:0.#} pt", $"at a {state.Tokens.FontScale:0.00} scale");
                DrawStat(ui, "Control", $"{state.Tokens.ControlMd:0.#} pt", $"{state.Tokens.RadiusControl:0.#} pt corners");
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

    private void DrawStyleDemo(Ui ui)
    {
        state.RefreshCode(ui);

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
                    state.Copy(ui, state.CodeStyle);
                }
            }

            ui.CodeBlock("style-demo", state.CodeStyle, new CodeOpts { Lang = "c", Title = "StyleDemo.cs" });
        }
    }
}

// ---- 5. Code sheet --------------------------------------------------------

/// <summary>The right-hand sheet that prints and reads the app options and the design tokens.</summary>
internal sealed class CodeSheet(EditorState state)
{
    private static readonly string[] TabNames = ["App options", "Design tokens"];

    public void Draw(Ui ui)
    {
        using OpenScope sheet = ui.Sheet("Copy the code", ref state.CodeOpen, new SheetOpts
        {
            Side = Side.Right,
            Size = 620,
            Description = "Paste-ready C# for the window and for the tokens behind this preview.",
        });
        if (!sheet)
        {
            return;
        }

        state.RefreshCode(ui);

        bool fresh = FrameStats.Frames < state.CopiedUntil;
        bool taken = FrameStats.Frames < state.AppliedUntil;
        float editorHeight = MathF.Max(200f, ui.ViewportSize().Y - 240f);
        using (ui.Column(new Box { Gap = 12, Width = Size.Fill }))
        {
            using (ui.Row(new Box { Gap = 8, Align = Align.Center, Width = Size.Fill }))
            {
                ui.Tabs("code-tabs", TabNames, ref state.CodeTab);
                ui.Spacer();
                if (ui.Button(fresh ? "Copied" : "Copy", new ButtonOpts
                {
                    Variant = fresh ? ButtonVariant.Secondary : ButtonVariant.Primary,
                    Icon = fresh ? Icons.Check : Icons.Copy,
                    Tooltip = fresh ? "The code is on your clipboard" : "Copy this pane to the clipboard",
                }))
                {
                    state.Copy(ui, state.CodeTab == 0 ? state.CodeApp : state.CodeDesign);
                }

                if (ui.Button(taken ? "Applied" : "Apply", new ButtonOpts
                {
                    Variant = taken ? ButtonVariant.Secondary : ButtonVariant.Outline,
                    Icon = taken ? Icons.Check : Icons.Play,
                    Tooltip = "Read this pane back into the app: change a number here, or paste a theme you keep somewhere else",
                }))
                {
                    state.ApplyCode(ui);
                }
            }

            if (taken)
            {
                ui.Muted(state.AppliedCount switch
                {
                    > 1 => $"{state.AppliedCount} settings came out of this pane, and the editor on the left holds the same numbers.",
                    1 => "One setting came out of this pane, and the editor on the left holds the same number.",
                    _ => "Nothing in this pane read as a setting: the text has to look like the code this sheet prints.",
                });
            }
            else
            {
                ui.Muted(state.CodeTab == 0
                    ? "Program.cs, beside the design tokens in the other tab. Edit it, or paste one back, then press Apply: it sets the window now."
                    : "Design.cs. The other tab calls ui.ApplyAppTheme() first in Draw. Paste an edited Design.cs here and Apply puts it on screen.");
            }

            if (fresh || taken)
            {
                ui.RequestRedraw();
            }

            if (state.CodeTab == 0)
            {
                ui.CodeEditor("code-app", ref state.CodeApp, 8192, new CodeEditorOpts
                {
                    Lang = "c",
                    Width = Size.Fill,
                    Height = editorHeight,
                    Size = 12,
                });
            }
            else
            {
                ui.CodeEditor("code-design", ref state.CodeDesign, 16384, new CodeEditorOpts
                {
                    Lang = "c",
                    Width = Size.Fill,
                    Height = editorHeight,
                    Size = 12,
                });
            }
        }
    }
}

// ---- 6. App options code --------------------------------------------------

/// <summary>Builds the <c>CuiAppOptions</c> pane and reads it back into the live window.</summary>
internal static class AppOptionsCode
{
    // The App options pane is one object initializer, so a single scan lifts every window setting out
    // of it. The value is matched as text, never compiled: a title keeps its own quotes out of the way
    // with the quoted alternative, and an enum arrives qualified ("Theme.Dark"). The pattern spells a
    // quotation mark as the regex escape \u0022 rather than a doubled one, which is easy to miscount.
    private static readonly Regex OptionPattern = new(
        @"\b(?<name>Title|Width|Height|Theme|Accent|Backdrop|Opacity|CustomTitleBar|FollowSystemTheme)\s*=\s*(?<value>\u0022[^\u0022\r\n]*\u0022|[\w.]+)",
        RegexOptions.CultureInvariant);

    public static string Build(EditorState state)
    {
        // The minimums follow the window, so a copied app that starts small can still shrink to it.
        int minWidth = Math.Min(ThemeDefaults.MinWidth, state.Width);
        int minHeight = Math.Min(ThemeDefaults.MinHeight, state.Height);

        StringBuilder code = new(720);
        code.AppendLine("// Program.cs: paste beside the design tokens from the other tab.");
        code.AppendLine("using CuiSharp;");
        code.AppendLine();
        code.AppendLine("return CuiApp.Run(");
        code.AppendLine("    new CuiAppOptions");
        code.AppendLine("    {");
        code.AppendLine($"        Title = {Quote(state.Title)},");
        code.AppendLine($"        Width = {state.Width},");
        code.AppendLine($"        Height = {state.Height},");
        code.AppendLine($"        MinWidth = {minWidth},");
        code.AppendLine($"        MinHeight = {minHeight},");
        code.AppendLine($"        Theme = Theme.{state.Theme},");
        code.AppendLine($"        Accent = Accent.{state.Accent},");
        if (state.FollowSystem)
        {
            code.AppendLine("        FollowSystemTheme = true,");
        }

        if (state.CustomTitleBar)
        {
            code.AppendLine("        CustomTitleBar = true,");
        }

        code.AppendLine($"        Backdrop = Backdrop.{state.Requested},");
        if (state.Requested == Backdrop.Translucent)
        {
            code.AppendLine($"        BackdropOpacity = {(int)state.Opacity},");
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

    /// <summary>The window settings the App options pane prints, applied to the window being drawn in. How many moved.</summary>
    public static int Read(EditorState state, Ui ui, string code)
    {
        int taken = 0;
        foreach (Match option in OptionPattern.Matches(code))
        {
            if (Apply(state, ui, option.Groups["name"].Value, option.Groups["value"].Value.Trim('"')))
            {
                taken++;
            }
        }

        return taken;
    }

    /// <summary>One window setting read out of the pane, written the way the editor on the left writes it.</summary>
    private static bool Apply(EditorState state, Ui ui, string name, string value)
    {
        CuiWindow? window = ui.Window;
        switch (name)
        {
            case "Title":
                if (value == state.Title)
                {
                    return false;
                }

                state.Title = value;
                window?.SetTitle(state.Title);
                return true;

            case "Width" when TryNumber(value, out int width) && width != state.Width:
                state.Width = width;
                window?.SetSize(state.Width, state.Height);
                return true;

            case "Height" when TryNumber(value, out int height) && height != state.Height:
                state.Height = height;
                window?.SetSize(state.Width, state.Height);
                return true;

            case "Opacity" when TryNumber(value, out int opacity) && opacity != (int)state.Opacity:
                state.Opacity = opacity;
                window?.SetBackdropOpacity((byte)opacity);
                return true;

            case "Theme" when Enum.TryParse(EnumMember(value), ignoreCase: true, out Theme theme) && theme != state.Theme:
                state.SetTheme(ui, theme);
                return true;

            case "Accent" when Enum.TryParse(EnumMember(value), ignoreCase: true, out Accent accent)
                && accent != state.Accent
                && accent != CuiSharp.Accent.Count:
                state.Accent = accent;
                ui.Accent = accent;
                return true;

            case "Backdrop" when Enum.TryParse(EnumMember(value), ignoreCase: true, out Backdrop backdrop):
                state.Requested = backdrop;
                int index = Array.IndexOf(ThemeGenerator.BackdropValues, backdrop);
                if (index >= 0)
                {
                    state.BackdropIndex = index;
                }

                if (window is { } material)
                {
                    material.SetBackdrop(backdrop);
                    state.Applied = material.Backdrop;
                    state.CaptionUnavailable = false;
                }

                return true;

            case "CustomTitleBar" when bool.TryParse(value, out bool custom) && custom != state.CustomTitleBar:
                state.CustomTitleBar = custom;
                if (window is { } caption)
                {
                    state.CaptionUnavailable = !caption.SetCustomTitleBar(custom);
                }

                return true;

            case "FollowSystemTheme" when bool.TryParse(value, out bool follow) && follow != state.FollowSystem:
                state.FollowSystem = follow;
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

    private static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

// ---- 7. Design token model ------------------------------------------------

/// <summary>
/// The design tokens this app edits, and the model behind the AppTheme class the sheet prints.
/// Both sides are generated from the same token table: <see cref="BuildAppThemeCode"/> writes one
/// style assignment per token, and <see cref="ReadFromCode"/> reads those assignments back into the
/// same fields, so a paste can never disagree with the editor about what a token is.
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

    // Shape & motion, in the order BuildAppThemeCode writes them: NumberTokens is the one list of
    // these fields, shared by the reader, the presets and the style demo.
    public float RadiusControl;
    public float RadiusPanel;
    public float RadiusSurface;
    public float ControlSm;
    public float ControlMd;
    public float ControlLg;
    public float Motion = 1f;

    // Typography.
    public float TextXs;
    public float TextSm;
    public float TextBody;
    public float TextLg;
    public readonly float[] Heading = new float[4];
    public float FontScale = 1f;

    // Elevation (2 layers per level: Resting, Raised, Floating).
    public readonly ShadowLayer[] Shadows = [new(), new(), new(), new(), new(), new()];

    // Palette & tone slots (34 tokens + 4 tones).
    public readonly ColourSlot[] Slots = CreateSlots();

    private bool _metricsDirty = true;

    /// <summary>
    /// One number the sheet inlines into a style assignment: its name and the pair of accesses that
    /// read and write it on a <see cref="ThemeSpec"/>. Declared once, beside the field it names, and
    /// shared by <see cref="BuildAppThemeCode"/> and <see cref="ReadFromCode"/> — a new token is one
    /// entry here plus the field above, and both sides follow.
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

    /// <summary>The slot a start point row names, or null when no slot carries that token.</summary>
    public ColourSlot? SlotOf(Token token)
    {
        foreach (ColourSlot slot in Slots)
        {
            if (slot.Token == token)
            {
                return slot;
            }
        }

        return null;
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
    /// same calls the generated ApplyShape and ApplyTypography make. Copy it into an app, or paste
    /// it back through <see cref="ReadFromCode"/>, which takes these lines as readily as the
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
        code.AppendLine("            #if !DEBUG");
        code.AppendLine("            _initialized = true;");
        code.AppendLine("            #endif");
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
        code.AppendLine("        ApplyElevation(style);");
        code.AppendLine("    }");
        code.AppendLine();
        code.AppendLine("    private static void ApplyShape(ThemeStyle style)");
        code.AppendLine("    {");
        code.AppendLine($"        style.RadiusControl = {FormatFloat(RadiusControl)};");
        code.AppendLine($"        style.RadiusPanel = {FormatFloat(RadiusPanel)};");
        code.AppendLine($"        style.RadiusSurface = {FormatFloat(RadiusSurface)};");
        code.AppendLine($"        style.ControlSm = {FormatFloat(ControlSm)};");
        code.AppendLine($"        style.ControlMd = {FormatFloat(ControlMd)};");
        code.AppendLine($"        style.ControlLg = {FormatFloat(ControlLg)};");
        code.AppendLine($"        style.Motion = {FormatFloat(Motion)};");
        code.AppendLine("    }");
        code.AppendLine();
        code.AppendLine("    private static void ApplyTypography(ThemeStyle style)");
        code.AppendLine("    {");
        code.AppendLine($"        style.TextXs = {FormatFloat(TextXs)};");
        code.AppendLine($"        style.TextSm = {FormatFloat(TextSm)};");
        code.AppendLine($"        style.TextBody = {FormatFloat(TextBody)};");
        code.AppendLine($"        style.TextLg = {FormatFloat(TextLg)};");
        for (int level = 1; level <= 4; level++)
        {
            code.AppendLine($"        style.SetHeading({level}, {FormatFloat(Heading[level - 1])});");
        }

        code.AppendLine($"        style.FontScale = {FormatFloat(FontScale)};");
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

    // The numbers are literal method-body writes, not fields or constants: dotnet watch replaces
    // method bodies live but never re-runs a field initializer, so a field edit shows nothing until
    // restart (ENC0118). With the _initialized line commented out, editing a literal here is the
    // whole iteration loop.

    // Reading the generated code back, as a set of patterns that mirror the style writes
    // BuildAppThemeCode, ColourSlot.Assignment and ApplyElevation make. Each one stands alone, so a
    // pane holding a single edited line applies the same way as a paste of the whole class.

    // Older exports kept each number in a public static property; a theme pasted from one still
    // reads, so it does not have to be retyped in the inline form.
    private static readonly Regex NumberPattern = new(
        @"public\s+(?:(?:readonly|const|static)\s+)*float\s+(?<name>\w+)\s*(?:=\s*(?<assign>[-+0-9.eE]+)f?\s*;|=>\s*(?<arrow>[-+0-9.eE]+)f?\s*;)",
        RegexOptions.CultureInvariant);

    // The inline form: one style write per line, exactly as ApplyShape and ApplyTypography make
    // them, and the same shape the style demo prints.
    private static readonly Regex StyleAssignPattern = new(
        @"style\s*\.\s*(?<name>\w+)\s*=\s*(?<value>[-+0-9.eE]+)f?\s*;",
        RegexOptions.CultureInvariant);

    // Headings have no property to assign on the style, so the writer emits and the reader takes a
    // SetHeading call.
    private static readonly Regex HeadingPattern = new(
        @"style\s*\.\s*SetHeading\(\s*(?<level>[1-4])\s*,\s*(?<value>[-+0-9.eE]+)f?\s*\)",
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
    /// Read generated design-token code back into the tokens: a number wherever a style line writes
    /// it, a colour or a shadow in the mode block that holds it. Whatever the text does not mention
    /// keeps the value it has, so pasting one changed line moves one setting. How many settings moved.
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

        foreach (Match heading in HeadingPattern.Matches(code))
        {
            if (TrySetNumber("Heading" + heading.Groups["level"].Value, heading.Groups["value"].Value))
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

    /// <summary>Set the number a style line names, through the one token table the rest of the model walks.</summary>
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
        // Surfaces.
        new(0, "Background", Token.Background),
        new(0, "Surface", Token.Surface),
        new(0, "Raised surface", Token.SurfaceRaised),
        new(0, "Muted surface", Token.SurfaceMuted),
        // Text.
        new(1, "Foreground", Token.Foreground),
        new(1, "Secondary text", Token.TextSecondary),
        new(1, "Muted text", Token.TextMuted),
        // Lines.
        new(2, "Border", Token.Border),
        new(2, "Subtle border", Token.BorderSubtle),
        new(2, "Strong border", Token.BorderStrong),
        // Accent.
        new(3, "Accent", Token.Accent),
        new(3, "Strong accent", Token.AccentStrong),
        new(3, "Subtle accent", Token.AccentSubtle),
        new(3, "Accent foreground", Token.AccentForeground),
        // Status.
        new(4, "Success", Token.Success),
        new(4, "Warning", Token.Warning),
        new(4, "Danger", Token.Danger),
        new(4, "Info", Token.Info),
        // Controls.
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
        // Series.
        new(6, "Series 1", Token.Series1),
        new(6, "Series 2", Token.Series2),
        new(6, "Series 3", Token.Series3),
        new(6, "Series 4", Token.Series4),
        new(6, "Series 5", Token.Series5),
        new(6, "Series 6", Token.Series6),
        // Tones (theme fields rather than palette tokens).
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

    /// <summary>Take a row straight from a start point: y, blur, spread, alpha, in that order.</summary>
    public void SetRow(float[] row)
    {
        Y = row[0];
        Blur = row[1];
        Spread = row[2];
        Alpha = row[3];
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

// ---- 8. Start points ------------------------------------------------------

/// <summary>
/// A start point: one design system reduced to the tokens this editor holds. Picking one writes its
/// numbers, its shadows and the colours below over whatever is on screen, and leaves every colour it
/// does not name to follow CUI's palette and that system's accent. Everything it wrote stays
/// editable, because a start point is meant to be moved away from.
/// </summary>
/// <remarks>
/// <para>
/// The values come from what each system ships, read on 2026-12-02: out of the CSS served by
/// vercel.com, stripe.com, notion.so, raycast.com, supabase.com and github.com for those six, and out
/// of the published token sources for Carbon and Material. Linear and macOS keep their palettes
/// inside the app rather than on a stylesheet, so those two are the ones to double-check first.
/// </para>
/// <para>
/// Every system carries both modes, since the app has a Light and a Dark half and a start point
/// should look right whichever it is picked in. A row colour is always <c>0xRRGGBBAA</c> — eight
/// digits, even when the alpha is FF — the same packing the code sheet reads.
/// </para>
/// </remarks>
internal sealed class ThemePreset(
    string name,
    string origin,
    string note,
    Accent accent,
    float[] numbers,
    float[][] shadows,
    PaletteRow[] palette)
{
    public string Name { get; } = name;
    public string Origin { get; } = origin;
    public string Note { get; } = note;
    public Accent Accent { get; } = accent;

    /// <summary>
    /// Write the system over the tokens. The numbers land by position in
    /// <see cref="ThemeSpec.NumberTokens"/>, which is why their count is checked rather than trusted:
    /// the order of that table is the one contract this class cannot have the compiler verify.
    /// </summary>
    public void ApplyTo(ThemeSpec spec)
    {
        if (numbers.Length != ThemeSpec.NumberTokens.Length)
        {
            throw new InvalidOperationException($"{Name} writes {numbers.Length} numbers, not {ThemeSpec.NumberTokens.Length}");
        }

        for (int i = 0; i < numbers.Length; i++)
        {
            ThemeSpec.NumberTokens[i].Set(spec, numbers[i]);
        }

        for (int i = 0; i < shadows.Length; i++)
        {
            spec.Shadows[i].SetRow(shadows[i]);
        }

        foreach (PaletteRow row in palette)
        {
            // A preset is compiled with tokens this editor holds, so a miss would be an authoring
            // error; failing loudly is kinder than silently dropping a colour.
            ColourSlot slot = spec.SlotOf(row.Token) ?? throw new InvalidOperationException($"{Name} names {row.Token}, which no palette group holds");
            slot[Theme.Light] = Pack(row.Light);
            slot[Theme.Dark] = Pack(row.Dark);
        }

        spec.MarkMetricsDirty();
    }

    /// <summary>#RRGGBBAA, always: a row that wrote only six digits would make a black alpha
    /// indistinguishable from a dark blue, so every literal carries its alpha.</summary>
    private static Color Pack(uint value) =>
        new((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
}

/// <summary>One token a start point pins, and the colour it gives it in each mode.</summary>
internal sealed record PaletteRow(Token Token, uint Light, uint Dark);

internal static class Presets
{
    // The numbers are, in order: the control, panel and surface radius, the small, default and large
    // control height, the motion scale, the extra small, small, body and large text sizes, the four
    // heading sizes, and the font scale. The six shadow rows are resting, raised and floating, each a
    // contact layer then a cast layer, written as y, blur, spread, alpha. Colours are 0xRRGGBBAA,
    // eight digits even when opaque, so a black at low alpha can never be mistaken for a dark blue:
    // the systems that live on blur keep their surfaces and lines translucent, the paper ones stay
    // near-opaque, and the hover, active and scrim rows are translucent in every system because
    // that is what a wash is.
    public static readonly ThemePreset[] All =
    [
        new("Geist", "Vercel", "One hue, 6 pt corners, and a shadow you have to look for.", Accent.Blue,
            [6, 8, 12, 32, 40, 48, 1, 12, 14, 14, 16, 32, 24, 20, 16, 1],
            [
                [0, 1, 0, 0.05f], [1, 3, -1, 0.04f],
                [0, 2, 0, 0.06f], [3, 8, -2, 0.07f],
                [2, 4, 0, 0.07f], [8, 24, -6, 0.12f],
            ],
            [
                Row(Token.Background, 0xFFFFFFFF, 0x0A0A0AE6),
                Row(Token.Surface, 0xFFFFFFFF, 0x141414E6),
                Row(Token.SurfaceRaised, 0xFFFFFFFF, 0x1F1F1FF0),
                Row(Token.SurfaceMuted, 0xF5F5F5F2, 0x1A1A1AE0),
                Row(Token.Foreground, 0x171717FF, 0xEDEDEDFF),
                Row(Token.TextSecondary, 0x4D4D4DFF, 0xA1A1A1FF),
                Row(Token.TextMuted, 0x8F8F8FFF, 0x7D7D7DFF),
                Row(Token.Border, 0xEAEAEAFF, 0x383838FF),
                Row(Token.BorderSubtle, 0xF0F0F0FF, 0x2A2A2ACC),
                Row(Token.BorderStrong, 0xA1A1A1FF, 0x5E5E5EFF),
                Row(Token.Accent, 0x0070F3FF, 0x3291FFFF),
                Row(Token.AccentStrong, 0x0761D1FF, 0x50A7FFFF),
                Row(Token.AccentSubtle, 0xEAF4FFFF, 0x0C1B2FFF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0xFFFFFFFF),
                Row(Token.Scrim, 0x1C1C1E1E, 0x0000001E),
                Row(Token.Hover, 0x1717170D, 0xEDEDED14),
                Row(Token.Active, 0x1717171F, 0xEDEDED24),
            ]),

        new("Linear", "Linear", "Dark first, border-led, and an indigo used only where it means something.", Accent.Violet,
            [6, 8, 8, 28, 34, 42, 1, 11, 12, 13, 15, 22, 18, 15, 14, 1],
            [
                [0, 1, 0, 0.10f], [1, 3, -1, 0.08f],
                [0, 2, 0, 0.14f], [4, 12, -3, 0.16f],
                [2, 6, 0, 0.18f], [12, 32, -10, 0.28f],
            ],
            [
                Row(Token.Background, 0xF7F8F9F2, 0x08090AE6),
                Row(Token.Surface, 0xFFFFFFE8, 0x101113CC),
                Row(Token.SurfaceRaised, 0xFFFFFFF0, 0x16171AD9),
                Row(Token.SurfaceMuted, 0xEFEFF1DC, 0x0F1011BF),
                Row(Token.Foreground, 0x16181DFF, 0xE2E4E7FF),
                Row(Token.TextSecondary, 0x5B6168FF, 0x9C9DA1FF),
                Row(Token.TextMuted, 0x8A8F98FF, 0x62666DFF),
                Row(Token.Border, 0xE2E3E6E6, 0xFFFFFF2E),
                Row(Token.BorderSubtle, 0xEDEDEFCC, 0xFFFFFF1A),
                Row(Token.BorderStrong, 0xC4C6CCFF, 0xFFFFFF47),
                Row(Token.Accent, 0x5E6AD2FF, 0x8FA4FFFF),
                Row(Token.AccentStrong, 0x4C56C0FF, 0xA3B3FFFF),
                Row(Token.AccentSubtle, 0xEEF0FDFF, 0x171A2EFF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0x0A0B14FF),
                Row(Token.Scrim, 0x16181D1E, 0x0000001E),
                Row(Token.Hover, 0x16181D0D, 0xE2E4E714),
                Row(Token.Active, 0x16181D1F, 0xE2E4E726),
            ]),

        new("Stripe", "Stripe", "Navy ink, blurple for the one action, 4 pt corners, long soft shadows.", Accent.Violet,
            [4, 8, 8, 30, 38, 46, 1, 12, 13, 14, 17, 32, 24, 20, 16, 1],
            [
                [0, 1, 0, 0.06f], [1, 3, -1, 0.05f],
                [0, 2, 0, 0.08f], [6, 16, -4, 0.12f],
                [3, 8, -2, 0.10f], [12, 32, -10, 0.18f],
            ],
            [
                Row(Token.Background, 0xF6F9FCF2, 0x061B31F0),
                Row(Token.Surface, 0xFFFFFFFF, 0x0B2540E6),
                Row(Token.SurfaceRaised, 0xFFFFFFFF, 0x123054E8),
                Row(Token.SurfaceMuted, 0xEFF4F9F0, 0x08213BE0),
                Row(Token.Foreground, 0x061B31FF, 0xF0F5FAFF),
                Row(Token.TextSecondary, 0x425466FF, 0xA8BACDFF),
                Row(Token.TextMuted, 0x8792A2FF, 0x7A93ACFF),
                Row(Token.Border, 0xE5EDF5E6, 0x1D3A5CFF),
                Row(Token.BorderSubtle, 0xEFF4F9CC, 0x14304EFF),
                Row(Token.BorderStrong, 0xAEBECDFF, 0x3E5F82FF),
                Row(Token.Accent, 0x635BFFFF, 0x8C86FFFF),
                Row(Token.AccentStrong, 0x533AFDFF, 0xA5A0FFFF),
                Row(Token.AccentSubtle, 0xF0EEFFFF, 0x191B3AFF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0xFFFFFFFF),
                Row(Token.Scrim, 0x061B311E, 0x0000001E),
                Row(Token.Hover, 0x061B310D, 0xF0F5FA14),
                Row(Token.Active, 0x061B311F, 0xF0F5FA26),
            ]),

        new("Notion", "Notion", "Warm paper, sharp 4 pt corners, and a blue kept aside for links.", Accent.Blue,
            [4, 6, 8, 28, 34, 44, 1, 12, 13, 14, 16, 30, 24, 20, 16, 1],
            [
                [0, 1, 0, 0.06f], [1, 2, -1, 0.05f],
                [0, 2, 0, 0.08f], [4, 12, -3, 0.10f],
                [2, 6, -1, 0.10f], [14, 40, -12, 0.18f],
            ],
            [
                Row(Token.Background, 0xF7F6F3FF, 0x191918F6),
                Row(Token.Surface, 0xFFFFFFFF, 0x202020F2),
                Row(Token.SurfaceRaised, 0xFFFFFFFF, 0x2A2A28F4),
                Row(Token.SurfaceMuted, 0xF1F0EEFF, 0x232322F0),
                Row(Token.Foreground, 0x37352FFF, 0xEDEDECFF),
                Row(Token.TextSecondary, 0x615D59FF, 0xA39E98FF),
                Row(Token.TextMuted, 0x78736FFF, 0x6F6B66FF),
                Row(Token.Border, 0xDFDCD9FF, 0x333331FF),
                Row(Token.BorderSubtle, 0xEDEBE8FF, 0xFFFFFF14),
                Row(Token.BorderStrong, 0xCFCBC6FF, 0x4A4A47FF),
                Row(Token.Accent, 0x2383E2FF, 0x3EA5E8FF),
                Row(Token.AccentStrong, 0x1A7AC0FF, 0x6BBBF0FF),
                Row(Token.AccentSubtle, 0xEAF3FCFF, 0x12283AFF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0xFFFFFFFF),
                Row(Token.Scrim, 0x37352F1E, 0x0000001E),
                Row(Token.Hover, 0x37352F0D, 0xFFFFFF0F),
                Row(Token.Active, 0x37352F1F, 0xFFFFFF1A),
            ]),

        new("macOS", "Apple", "System grey, 13 pt body, and depth that comes from shadow, not border.", Accent.Blue,
            [8, 10, 12, 28, 34, 44, 1, 11, 12, 13, 15, 26, 22, 17, 15, 1],
            [
                [0, 1, -1, 0.07f], [2, 6, -2, 0.06f],
                [0, 2, -1, 0.10f], [6, 18, -4, 0.12f],
                [4, 10, -2, 0.12f], [18, 48, -14, 0.24f],
            ],
            [
                Row(Token.Background, 0xF5F5F7E6, 0x1C1C1ED9),
                Row(Token.Surface, 0xFFFFFFB3, 0x262629CC),
                Row(Token.SurfaceRaised, 0xFFFFFFE6, 0x333336E0),
                Row(Token.SurfaceMuted, 0xE8E8EDCC, 0x222225C4),
                Row(Token.Foreground, 0x1D1D1FFF, 0xF5F5F7FF),
                Row(Token.TextSecondary, 0x6E6E73FF, 0xA1A1A6FF),
                Row(Token.TextMuted, 0x86868BFF, 0x7C7C81FF),
                Row(Token.Border, 0x86868B4D, 0xFFFFFF29),
                Row(Token.BorderSubtle, 0x86868B26, 0xFFFFFF14),
                Row(Token.BorderStrong, 0x86868B80, 0xFFFFFF52),
                Row(Token.Accent, 0x0071E3FF, 0x0A84FFFF),
                Row(Token.AccentStrong, 0x0062C4FF, 0x409CFFFF),
                Row(Token.AccentSubtle, 0xE5F1FDFF, 0x0F2E52FF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0xFFFFFFFF),
                Row(Token.Scrim, 0x1D1D1F1E, 0x0000001E),
                Row(Token.Hover, 0x1D1D1F0D, 0xF5F5F714),
                Row(Token.Active, 0x1D1D1F1F, 0xF5F5F726),
            ]),

        new("Carbon", "IBM", "Square corners, grey on grey, and a blue that never rounds off.", Accent.Blue,
            [0, 0, 0, 32, 40, 48, 1, 12, 12, 14, 16, 42, 32, 26, 20, 1],
            [
                [0, 0, 0, 0], [0, 0, 0, 0],
                [0, 0, 0, 0], [0, 2, 0, 0.28f],
                [0, 0, 0, 0], [0, 8, -4, 0.36f],
            ],
            [
                Row(Token.Background, 0xF4F4F4FF, 0x161616F2),
                Row(Token.Surface, 0xFFFFFFFF, 0x262626EA),
                Row(Token.SurfaceRaised, 0xFFFFFFFF, 0x393939EC),
                Row(Token.SurfaceMuted, 0xE0E0E0F2, 0x1C1C1CE6),
                Row(Token.Foreground, 0x161616FF, 0xF4F4F4FF),
                Row(Token.TextSecondary, 0x525252FF, 0xC6C6C6FF),
                Row(Token.TextMuted, 0x6F6F6FFF, 0xA8A8A8FF),
                Row(Token.Border, 0xC6C6C6FF, 0x6F6F6FFF),
                Row(Token.BorderSubtle, 0xE0E0E0FF, 0x393939FF),
                Row(Token.BorderStrong, 0x8D8D8DFF, 0xA8A8A8FF),
                Row(Token.Accent, 0x0F62FEFF, 0x78A9FFFF),
                Row(Token.AccentStrong, 0x0043CEFF, 0xA5C5FFFF),
                Row(Token.AccentSubtle, 0xD0E2FFFF, 0x0F2D63FF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0x001D6CFF),
                Row(Token.Danger, 0xDA1E28FF, 0xFA4D5DFF),
                Row(Token.Scrim, 0x0000001E, 0x0000001E),
                Row(Token.Hover, 0x1616160F, 0xF4F4F414),
                Row(Token.Active, 0x1616161F, 0xF4F4F426),
            ]),

        new("Material", "Google", "Tonal surfaces, 12–16 pt corners, and buttons that are full pills.", Accent.Violet,
            [20, 12, 16, 32, 40, 48, 1.4f, 11, 12, 14, 16, 28, 24, 20, 18, 1],
            [
                [0, 1, 0, 0.10f], [1, 3, -1, 0.08f],
                [0, 2, 0, 0.12f], [2, 6, -1, 0.10f],
                [1, 4, -1, 0.14f], [6, 20, -2, 0.20f],
            ],
            [
                Row(Token.Background, 0xFEF7FFF2, 0x141218E8),
                Row(Token.Surface, 0xFFFFFFF2, 0x1D1B20E8),
                Row(Token.SurfaceRaised, 0xF3EDF7F2, 0x2B2930EA),
                Row(Token.SurfaceMuted, 0xF3EDF7F2, 0x211F26EB),
                Row(Token.Foreground, 0x1D1B20FF, 0xE6E0E9FF),
                Row(Token.TextSecondary, 0x49454FFF, 0xCAC4D0FF),
                Row(Token.TextMuted, 0x79747EFF, 0x938F99FF),
                Row(Token.Border, 0xCAC4D0FF, 0x49454FFF),
                Row(Token.BorderSubtle, 0xE7E0ECFF, 0x36343BFF),
                Row(Token.BorderStrong, 0x98939CFF, 0x625F6DFF),
                Row(Token.Accent, 0x6750A4FF, 0xD0BCFFFF),
                Row(Token.AccentStrong, 0x7F67BEFF, 0xEADDFFFF),
                Row(Token.AccentSubtle, 0xEADDFFFF, 0x2A1A47FF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0x381E72FF),
                Row(Token.Danger, 0xB3261EFF, 0xF2B8B5FF),
                Row(Token.Scrim, 0x0000001E, 0x0000001E),
                Row(Token.Hover, 0x1D1B200F, 0xE6E0E91F),
                Row(Token.Active, 0x1D1B201F, 0xE6E0E929),
            ]),

        new("Raycast", "Raycast", "Near-black chrome, a coral command colour, and small dense rows.", Accent.Coral,
            [6, 10, 12, 28, 34, 42, 1, 11, 12, 13, 15, 24, 20, 17, 15, 1],
            [
                [0, 1, 0, 0.20f], [1, 4, -1, 0.16f],
                [0, 2, 0, 0.26f], [8, 24, -5, 0.30f],
                [6, 14, -3, 0.34f], [20, 56, -14, 0.44f],
            ],
            [
                Row(Token.Background, 0xF6F6F8E6, 0x07080AE0),
                Row(Token.Surface, 0xFFFFFFCC, 0x0C0D0FBF),
                Row(Token.SurfaceRaised, 0xFFFFFFE6, 0x111214D9),
                Row(Token.SurfaceMuted, 0xEDEFF1D9, 0x0F1012B3),
                Row(Token.Foreground, 0x111214FF, 0xD9D9D9FF),
                Row(Token.TextSecondary, 0x45454AFF, 0x9B9DA1FF),
                Row(Token.TextMuted, 0x8E8E93FF, 0x62646AFF),
                Row(Token.Border, 0xE1E1E5CC, 0xFFFFFF2E),
                Row(Token.BorderSubtle, 0xECECEFB3, 0xFFFFFF1A),
                Row(Token.BorderStrong, 0xC0C0C6FF, 0xFFFFFF52),
                Row(Token.Accent, 0xFF6363FF, 0xFF6363FF),
                Row(Token.AccentStrong, 0xE14B4BFF, 0xFF8A8AFF),
                Row(Token.AccentSubtle, 0xFFEEEEFF, 0x2C1617FF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0xFFFFFFFF),
                Row(Token.Info, 0x0A84FFFF, 0x56C2FFFF),
                Row(Token.Success, 0x008A46FF, 0x59D499FF),
                Row(Token.Scrim, 0x1112141E, 0x0000001E),
                Row(Token.Hover, 0x1112140D, 0xD9D9D914),
                Row(Token.Active, 0x1112141F, 0xD9D9D926),
            ]),

        new("Supabase", "Supabase", "Green on charcoal, code-editor calm, with a four-colour series.", Accent.Green,
            [6, 8, 10, 30, 36, 44, 1, 11, 12, 13, 16, 26, 22, 18, 16, 1],
            [
                [0, 1, 0, 0.14f], [1, 4, -1, 0.10f],
                [0, 2, 0, 0.18f], [6, 18, -4, 0.20f],
                [4, 12, -2, 0.22f], [16, 44, -12, 0.32f],
            ],
            [
                Row(Token.Background, 0xFFFFFFFF, 0x0F1517F0),
                Row(Token.Surface, 0xF7F8F9F2, 0x161D1FE6),
                Row(Token.SurfaceRaised, 0xFFFFFFFF, 0x1C2527E8),
                Row(Token.SurfaceMuted, 0xEEF0F2F2, 0x131A1CD9),
                Row(Token.Foreground, 0x1C1C1CFF, 0xEDEDEDFF),
                Row(Token.TextSecondary, 0x5F6673FF, 0xA0A0A0FF),
                Row(Token.TextMuted, 0x747D88FF, 0x6B7378FF),
                Row(Token.Border, 0xE3E6E8FF, 0x2A3336E6),
                Row(Token.BorderSubtle, 0xEDEFF1FF, 0x1E2628CC),
                Row(Token.BorderStrong, 0xB9BFC6FF, 0x414B4FFF),
                Row(Token.Accent, 0x3ECF8EFF, 0x3ECF8EFF),
                Row(Token.AccentStrong, 0x009A63FF, 0x7BE0AEFF),
                Row(Token.AccentSubtle, 0xE3F9EFFF, 0x10231CFF),
                Row(Token.AccentForeground, 0x00301FFF, 0x00301FFF),
                Row(Token.Series1, 0x16A97AFF, 0x3ECF8EFF),
                Row(Token.Series2, 0x8B6FE0FF, 0xBDA4FFFF),
                Row(Token.Series3, 0xE89A63FF, 0xFFCDA1FF),
                Row(Token.Series4, 0xD08C00FF, 0xF1A10DFF),
                Row(Token.Scrim, 0x1C1C1C1E, 0x0000001E),
                Row(Token.Hover, 0x1C1C1C0D, 0xEDEDED14),
                Row(Token.Active, 0x1C1C1C1F, 0xEDEDED26),
            ]),

        new("GitHub", "GitHub", "6 pt corners, subtle grey on white, and the blue of a primary button.", Accent.Blue,
            [6, 6, 12, 28, 32, 40, 1, 12, 12, 14, 16, 26, 22, 18, 16, 1],
            [
                [0, 0, 0, 0], [1, 1, 0, 0.04f],
                [0, 1, 0, 0.08f], [2, 8, -2, 0.10f],
                [4, 12, -4, 0.12f], [8, 24, -6, 0.16f],
            ],
            [
                Row(Token.Background, 0xF6F8FAF2, 0x0D1117F2),
                Row(Token.Surface, 0xFFFFFFFF, 0x161B22EA),
                Row(Token.SurfaceRaised, 0xFFFFFFFF, 0x21262DEC),
                Row(Token.SurfaceMuted, 0xEFF2F5F2, 0x010409E6),
                Row(Token.Foreground, 0x1F2328FF, 0xE6EDF3FF),
                Row(Token.TextSecondary, 0x59636EFF, 0x8B949EFF),
                Row(Token.TextMuted, 0x6E7781FF, 0x6E7681FF),
                Row(Token.Border, 0xD1D9E0FF, 0x30363DFF),
                Row(Token.BorderSubtle, 0xDDE3E9FF, 0xFFFFFF14),
                Row(Token.BorderStrong, 0xAFB8C1FF, 0x484F58FF),
                Row(Token.Accent, 0x0969DAFF, 0x1F6FEBFF),
                Row(Token.AccentStrong, 0x0550AEFF, 0x388BFDFF),
                Row(Token.AccentSubtle, 0xDDF4FFFF, 0x121D2BFF),
                Row(Token.AccentForeground, 0xFFFFFFFF, 0xFFFFFFFF),
                Row(Token.Success, 0x1F883DFF, 0x3FB950FF),
                Row(Token.Warning, 0x9A6700FF, 0xD29922FF),
                Row(Token.Danger, 0xCF222EFF, 0xF85149FF),
                Row(Token.Scrim, 0x1F23281E, 0x0000001E),
                Row(Token.Hover, 0x1F23280D, 0xE6EDF314),
                Row(Token.Active, 0x1F23281F, 0xE6EDF326),
            ]),
    ];

    /// <summary>The picker labels, in the same order as <see cref="All"/>.</summary>
    public static readonly string[] Names = BuildNames();

    private static string[] BuildNames()
    {
        string[] names = new string[All.Length];
        for (int i = 0; i < All.Length; i++)
        {
            names[i] = All[i].Name;
        }

        return names;
    }

    private static PaletteRow Row(Token token, uint light, uint dark) => new(token, light, dark);
}
