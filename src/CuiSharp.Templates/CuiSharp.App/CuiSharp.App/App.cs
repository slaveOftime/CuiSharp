// Explicit, not inherited from the enclosing namespace: `dotnet new` renames
// CuiSharp.App to the chosen name, and then `Ui` no longer resolves through nesting.
using CuiSharp;
using CuiSharp.Hosting;

namespace CuiSharp.App;

/// <summary>
/// Application shell: top-level page tabs, theme switch, active page, and frame stats footer.
/// </summary>
/// <remarks>
/// The three region containers are named — <c>header</c>, <c>page</c>, <c>footer</c> — so a frame
/// reads as three regions: <c>dotnet cui tree</c> nests each control under the one it belongs to,
/// and the layout state behind each region has an id that survives a resize.
/// </remarks>
public sealed class App : Component
{
    private static readonly string[] Modes = ["Light", "Dark"];
    private static readonly string[] ModeIcons = [Icons.Sun, Icons.Moon];

    private readonly Lazy<Component>[] _pages;
    private readonly string[] _pageTitles;
    private int _pageIndex;

    /// <summary>Names the tabs without constructing their pages until first shown.</summary>
    public App(params ReadOnlySpan<(string Title, Func<Component> Create)> pages)
    {
        if (pages.IsEmpty)
        {
            throw new ArgumentException("The shell needs at least one page.", nameof(pages));
        }

        _pages = new Lazy<Component>[pages.Length];
        _pageTitles = new string[pages.Length];
        for (int i = 0; i < pages.Length; i++)
        {
            (string title, Func<Component> create) = pages[i];
            _pageTitles[i] = title;
            _pages[i] = new Lazy<Component>(create);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (Lazy<Component> page in _pages)
            {
                if (page.IsValueCreated)
                {
                    page.Value.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }

    protected override void Draw(Ui ui)
    {
        if (_pages.Length > 1 && !ui.WantsKeyboard && ui.Shortcut(Mods.Ctrl, Key.Tab))
        {
            _pageIndex = (_pageIndex + 1) % _pages.Length;
        }

        if (!ui.WantsKeyboard && ui.Shortcut(Mods.Ctrl, Key.J))
        {
            ui.ToggleTheme();
        }

        using (ui.Column(new() { Width = Size.Fill, Height = Size.Fill, Pad = 20, Gap = 14 }))
        {
            DrawHeader(ui);

            using (ui.Column(new() { Id = "page", Width = Size.Fill, Height = Size.Fill, Gap = 10, Pad = 20 }))
            {
                ui.Component(_pages[_pageIndex].Value);
            }

            DrawFooter(ui);
        }
    }

    private void DrawHeader(Ui ui)
    {
        using (ui.Row(new() { Id = "header", Gap = 12, Align = Align.Center }))
        {
            ui.Heading("CuiSharp starter", 3);
            ui.Spacer();

            if (_pages.Length > 1)
            {
                ui.Tabs("pages", _pageTitles, ref _pageIndex, new() { Variant = TabsVariant.Pill });
            }

            DrawThemeSwitch(ui);
        }

        ui.Separator();
    }

    private static void DrawThemeSwitch(Ui ui)
    {
        int mode = ui.Theme == Theme.Dark ? 1 : 0;
        if (ui.Segmented("theme", Modes, ref mode, new() { Icons = ModeIcons, Size = ControlSize.Sm }))
        {
            ui.Theme = mode == 1 ? Theme.Dark : Theme.Light;
        }
    }

    private void DrawFooter(Ui ui)
    {
        // FrameStats is updated around every Draw call; CUI_TRACE=trace.txt logs the same numbers.
        using (ui.Row(new() { Id = "footer", Gap = 12, Align = Align.Center }))
        {
            // Two branches rather than a ternary string: a ternary evaluates to a managed string
            // before UiText sees it, which would allocate on every live frame.
            if (FrameStats.IsLive)
            {
                ui.Badge($"{FrameStats.Fps:0} fps", StatusBadge(accent: true));
            }
            else
            {
                ui.Badge("idle", StatusBadge(accent: false));
            }

            ui.Secondary($"draw {FrameStats.DrawMs:0.00} ms");
            ui.Secondary($"frame {FrameStats.FrameMs:0.0} ms");
            ui.Secondary($"alloc {FrameStats.AllocatedBytes} B");
            ui.Spacer();
            ui.Secondary(_pages.Length > 1 ? "Ctrl+Tab next page · Ctrl+J theme" : "Ctrl+J theme");
        }
    }

    private static BadgeOpts StatusBadge(bool accent) => new()
    {
        Tone = accent ? Tone.Accent : Tone.Neutral,
        Size = ControlSize.Sm,
        Dot = accent,
    };
}
