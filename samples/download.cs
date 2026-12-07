// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@0.6.0-preview.8
#:package MonoTorrent@3.0.2

// The properties below are what make `dotnet publish download.cs -c Release -o .`
// leave one small native executable beside this file, with no .NET on the target.
#:property PublishAot=true
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property OutputType=WinExe
#:property ApplicationIcon=download.ico

// Mono.Nat is MonoTorrent's optional UPnP helper. This app leaves port mapping
// off (outbound peers, DHT and trackers are enough), so the package's trim
// annotations are never reached; keep a clean publish by silencing the
// assembly-level report.
#:property NoWarn=IL2104

using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using CuiSharp;
using CuiSharp.Hosting;
using Microsoft.Win32.SafeHandles;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Dht;

// ---------------------------------------------------------------------------
// Downloads — a native download manager for magnet links and plain HTTP files.
// The queue is newest first; the selected item opens a details pane with its
// real progress, peers and speed.
//
//   run     dotnet run download.cs
//   ship    dotnet publish download.cs -c Release -o .
//   drive   dotnet cui tree|png|session -p download.cs
//
// STRUCTURE (top to bottom)
//   Entry           StateStore.Load -> WindowPlacementStore -> CuiApp.Run
//   DownloadApp     window shell: layout shapes, picker, details page, notices
//   AppTheme        the design tokens this app draws with
//   DownloadView    draft link, error, selection, filter, details flag
//   HeaderBar       title, live totals, sparkline, folder, close
//   AddBar          paste a link, then Add
//   QueuePanel      the queue card: filter, virtual list, empty state
//   QueueRow        one row: icon, name, progress, badges, actions
//   DetailsPanel    the right pane: ring, charts, facts
//   ItemActions     the primary action, then copy and remove
//   ItemText        the words for each status
//   DownloadManager the list, the tick, the sampling, the save
//   TorrentEngine   MonoTorrent, DHT bootstrap, per-torrent lifecycle
//   HttpJob         probe, then ranged fetch in parallel
//   Models          DownloadItem, SavedState, SavedItem
//   StateStore      the small JSON file beside the cache
//   Format          sizes, times and names
//   Shell           reveal a finished file
//
// CRITICAL
//   - A frame is synchronous; the engine and the HTTP jobs write, the frame reads.
//   - Ui and every scope are ref structs: `using`, never capture, never await.
//   - A row's widgets sit in ui.Id(item.Id): native ids are global.
//   - Pause keeps the completed byte ranges, so resume does not redownload.
//   - MonoTorrent's own DHT bootstrap host is dead; the engine seeds live nodes.
//   - The window's place is saved by Observe every frame and by Closed on exit.
//   - The folder chooser is the OS's modal dialog; call it only from the click,
//     after every scope has closed.
// ---------------------------------------------------------------------------

SavedState state = StateStore.Load();
WindowPlacementStore placement = new(Path.Combine(StateStore.Home, "window.txt"));
await using DownloadManager downloads = new(state);
DownloadApp app = new(downloads, placement);

return CuiApp.Run(app.Options, app.Draw);

// ---------------------------------------------------------------------------
// The window: header, the one-line add bar, the queue and its details pane.
// ---------------------------------------------------------------------------

internal sealed class DownloadApp(DownloadManager downloads, WindowPlacementStore placement)
{
    private const float WideWidth = 900f;
    private const float CompactWidth = 520f;

    private readonly DownloadManager _downloads = downloads;
    private readonly WindowPlacementStore _placement = placement;
    private readonly DownloadView _view = new();
    private readonly QueuePanel _queue = new();
    private readonly DetailsPanel _details = new();

    public CuiAppOptions Options { get; } = new()
    {
        Title = "Downloads",
        Width = 1160,
        Height = 800,
        MinWidth = 200,
        MinHeight = 100,
        Theme = Theme.Dark,
        Accent = Accent.Green,
        Renderer = Renderer.Software,
        CustomTitleBar = true,
        Backdrop = Backdrop.BlurAlways,
        Placement = placement.Placement,
        Closed = placement.Closed,
    };

    public void Draw(Ui ui)
    {
        // The window reopens where it was left; a headless surface makes this a no-op.
        _placement.Observe(ui);

        // A download's name and its folder can be written in any script, and a name may carry
        // an emoji; the bundled faces are Latin, and a missing glyph draws nothing.
        ui.UseSystemFontFallbacks();
        AppTheme.Apply(ui);

        (float width, float height) = ui.ViewportSize();
        bool wide = width >= WideWidth && height >= 400f;
        bool compact = width < CompactWidth;
        bool detailsPage = !wide && _view.DetailsOpen;

        _downloads.Tick();
        Notices(ui);
        _view.EnsureSelection(_downloads.Items);

        // Escape walks back through the transient UI instead of closing the window
        // from underneath an open panel.
        if (ui.KeyPressed(Key.Escape))
        {
            if (_view.DetailsOpen)
            {
                _view.DetailsOpen = false;
            }
            else if (_view.AddOpen || _view.FiltersOpen || _view.StatsOpen)
            {
                _view.ClosePanels();
            }
            else
            {
                ui.Window?.RequestClose();
            }

            detailsPage = false;
        }

        bool pickFolder = false;

        using (ui.Column(new Box { Gap = 0, Height = Size.Fill }))
        {
            pickFolder = HeaderBar.Draw(ui, _downloads, _view, compact, showTools: !detailsPage);

            using (ui.Column(new() { PadX = compact ? 8 : 12, PadY = compact ? 8 : 10, Gap = 8, Height = Size.Fill }))
            {
                if (detailsPage)
                {
                    _details.DrawPage(ui, _downloads, _view, height, compact);
                }
                else
                {
                    if (_view.AddOpen)
                    {
                        AddBar.Draw(ui, _downloads, _view, compact);
                    }

                    if (_view.StatsOpen)
                    {
                        TransferBar.Draw(ui, _downloads, wide, compact);
                    }

                    if (wide && _view.DetailsOpen)
                    {
                        float detailsWidth = Math.Clamp(width * 0.32f, 330f, 420f);

                        using (ui.Row(new Box
                        {
                            Width = Size.Fill,
                            Height = Size.Fill,
                            Gap = 10,
                            Align = Align.Stretch,
                        }))
                        {
                            _queue.Draw(ui, _downloads, _view, Size.Fill, Size.Fill, wide: true, compact: false);
                            _details.Draw(ui, _downloads, _view, Size.Px(detailsWidth), Size.Fill, height);
                        }
                    }
                    else
                    {
                        _queue.Draw(ui, _downloads, _view, Size.Fill, Size.Fill, wide, compact);
                    }
                }
            }
        }

        // The OS folder chooser is modal and blocking, and a frame is synchronous: run it once
        // every scope has closed, the click recorded as a flag inside HeaderBar.Draw, rather than
        // blocking mid-layout with a frame half-built.
        if (pickFolder)
        {
            PickDestination(ui);
        }

        ui.RequestWakeup(_downloads.IsBusy ? 1f / 10f : 1f);
    }

    private void Notices(Ui ui)
    {
        while (_downloads.TryTakeCompleted(out string? name))
        {
            ui.Toast("Download complete", new ToastOpts
            {
                Description = name,
                Tone = Tone.Success,
                Duration = 6,
            });
        }
    }

    /// <summary>
    /// The OS folder chooser. Modal and blocking, so it runs once a frame, on the button's click
    /// recorded as a flag and after every scope has closed; a headless surface has no window and
    /// nothing to show.
    /// </summary>
    private void PickDestination(Ui ui)
    {
        if (ui.Window is not { } window)
        {
            return;
        }

        FilePickResult pick = window.PickFile(new FileDialogOpts
        {
            Kind = FileDialogKind.Folder,
            Title = "Choose download folder",
        });

        if (pick.Error is { } error)
        {
            ui.Toast("Could not open the folder chooser", new ToastOpts
            {
                Description = error,
                Tone = Tone.Warning,
            });

            return;
        }

        if (pick.Picked && pick.Path.Length > 0)
        {
            _downloads.SetDestination(pick.Path);
        }
    }
}

// ---------------------------------------------------------------------------
// The design tokens: kanban's palette and elevation, on a dense rhythm.
// ---------------------------------------------------------------------------

internal static class AppTheme
{
    public static void Apply(Ui ui)
    {
        ThemeStyle style = ui.Style;

        // Crisp terminal corners on a dense rhythm; one control size keeps rows compact.
        style.RadiusControl = 4;
        style.RadiusPanel = 6;
        style.RadiusSurface = 6;
        style.ControlSm = 26;
        style.ControlMd = 28;
        style.ControlLg = 34;
        style.Motion = 1;

        style.TextXs = 8.5f;
        style.TextSm = 9.5f;
        style.TextBody = 10.5f;
        style.TextLg = 13;
        style.SetHeading(1, 18);
        style.SetHeading(2, 15);
        style.SetHeading(3, 13);
        style.SetHeading(4, 12);
        style.FontScale = 1;

        if (ui.Theme == Theme.Dark)
        {
            ApplyDarkPalette(style);
        }
        else
        {
            ApplyLightPalette(style);
        }

        ApplyElevation(style);
    }

    private static void ApplyLightPalette(ThemeStyle style)
    {
        style[Token.Background] = Color.Rgba(0xEDF6F1D8);
        style[Token.Surface] = Color.Rgba(0xFFFFFFD8);
        style[Token.SurfaceRaised] = Color.Rgba(0xFFFFFFFF);
        style[Token.SurfaceMuted] = Color.Rgba(0xDDF0E7A8);
        style[Token.Foreground] = Color.Rgb(0x071A13);
        style[Token.TextSecondary] = Color.Rgb(0x315C4C);
        style[Token.TextMuted] = Color.Rgb(0x5B7F70);
        style[Token.Border] = Color.Rgba(0x0C49343D);
        style[Token.BorderSubtle] = Color.Rgba(0x0C49341F);
        style[Token.BorderStrong] = Color.Rgba(0x087A544F);
        style[Token.Accent] = Color.Rgb(0x067F5A);
        style[Token.AccentStrong] = Color.Rgb(0x046A4A);
        style[Token.AccentSubtle] = Color.Rgba(0x067F5A1F);
        style[Token.AccentForeground] = Color.Rgb(0xFFFFFF);
        style[Token.Success] = Color.Rgb(0x067F5A);
        style[Token.Warning] = Color.Rgb(0xA86600);
        style[Token.Danger] = Color.Rgb(0xC42A44);
        style[Token.Info] = Color.Rgb(0x006F9E);
        style[Token.Hover] = Color.Rgba(0x067F5A12);
        style[Token.Active] = Color.Rgba(0x067F5A22);
        style[Token.Scrim] = Color.Rgba(0x071A1333);
        style[Token.FocusRing] = Color.Rgba(0x067F5A4D);
    }

    private static void ApplyDarkPalette(ThemeStyle style)
    {
        // Deep ink with a mint terminal accent: quiet glass, crisp hairlines, one neon voice.
        style[Token.Background] = Color.Rgba(0x07100EF2);
        style[Token.Surface] = Color.Rgba(0x0C1915D9);
        style[Token.SurfaceRaised] = Color.Rgba(0x10211CFA);
        style[Token.SurfaceMuted] = Color.Rgba(0x11241E8C);
        style[Token.Foreground] = Color.Rgb(0xEAFFF5);
        style[Token.TextSecondary] = Color.Rgb(0x9DC3B3);
        style[Token.TextMuted] = Color.Rgb(0x668C7C);
        style[Token.Border] = Color.Rgba(0x2A5A4778);
        style[Token.BorderSubtle] = Color.Rgba(0x57D8A526);
        style[Token.BorderStrong] = Color.Rgba(0x4AF2A1A6);
        style[Token.Accent] = Color.Rgb(0x4AF2A1);
        style[Token.AccentStrong] = Color.Rgb(0x7EF8C3);
        style[Token.AccentSubtle] = Color.Rgba(0x4AF2A124);
        style[Token.AccentForeground] = Color.Rgb(0x03150D);
        style[Token.Success] = Color.Rgb(0x4AF2A1);
        style[Token.Warning] = Color.Rgb(0xFFC857);
        style[Token.Danger] = Color.Rgb(0xFF6B82);
        style[Token.Info] = Color.Rgb(0x58D7FF);
        style[Token.Hover] = Color.Rgba(0x4AF2A114);
        style[Token.Active] = Color.Rgba(0x4AF2A126);
        style[Token.Scrim] = Color.Rgba(0x020806B8);
        style[Token.FocusRing] = Color.Rgba(0x4AF2A14D);
    }

    private static void ApplyElevation(ThemeStyle style)
    {
        style.SetShadow(Elevation.Resting, 0, new Shadow(y: 0f, blur: 1f, spread: 0f, alpha: 0.06f));
        style.SetShadow(Elevation.Resting, 1, new Shadow(y: 1f, blur: 2f, spread: -1f, alpha: 0.05f));
        style.SetShadow(Elevation.Raised, 0, new Shadow(y: 0f, blur: 2f, spread: 0f, alpha: 0.08f));
        style.SetShadow(Elevation.Raised, 1, new Shadow(y: 4f, blur: 12f, spread: -3f, alpha: 0.1f));
        style.SetShadow(Elevation.Floating, 0, new Shadow(y: 2f, blur: 6f, spread: -1f, alpha: 0.1f));
        style.SetShadow(Elevation.Floating, 1, new Shadow(y: 14f, blur: 40f, spread: -12f, alpha: 0.18f));
    }
}

// ---------------------------------------------------------------------------
// What the window is editing: the draft link, the selection and the filter.
// ---------------------------------------------------------------------------

internal sealed class DownloadView
{
    public string Url = "";
    public string Error = "";
    public string Selected = "";
    public bool DetailsOpen;
    public bool AddOpen;
    public bool FiltersOpen;
    public bool StatsOpen;
    public int Filter;

    /// <summary>Details follow a real click; the home list never auto-opens the first row.</summary>
    public void EnsureSelection(List<DownloadItem> items)
    {
        if (items.Count == 0)
        {
            DetailsOpen = false;
        }
        else if (DetailsOpen && Find(items) is null)
        {
            Selected = items[0].Id;
        }
    }

    public DownloadItem? Find(List<DownloadItem> items)
    {
        foreach (DownloadItem item in items)
        {
            if (item.Id == Selected)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>A row click opens details as a narrow page or beside a wide queue.</summary>
    public void Select(DownloadItem item)
    {
        Selected = item.Id;
        DetailsOpen = true;
        ClosePanels();
    }

    public void ClosePanels()
    {
        AddOpen = false;
        FiltersOpen = false;
        StatsOpen = false;
    }

    public void Add(DownloadManager downloads)
    {
        if (!downloads.TryAdd(Url, out DownloadItem? item, out string? error))
        {
            Error = error;
            return;
        }

        Url = "";
        Error = "";
        Selected = item!.Id;
        DetailsOpen = true;
        ClosePanels();
    }
}

// ---------------------------------------------------------------------------
// Header: a quiet terminal strip. Every command expands on demand; none of the
// input, filter or network chrome takes space from the list by default.
// ---------------------------------------------------------------------------

internal static class HeaderBar
{
    /// <summary>Returns true when the folder button was pressed.</summary>
    public static bool Draw(Ui ui, DownloadManager downloads, DownloadView view, bool compact, bool showTools)
    {
        int active = 0;

        foreach (DownloadItem item in downloads.Items)
        {
            if (item.IsActive)
            {
                active++;
            }
        }

        bool folderClicked = false;

        using (ui.Column(new Box { Width = Size.Fill, Gap = 0 }))
        {
            using (ui.Row(new Box
            {
                Gap = compact ? 4 : 6,
                PadX = compact ? 8 : 12,
                PadY = compact ? 6 : 7,
                Align = Align.Center,
                Width = Size.Fill,
            }))
            {
                // The title block is the caption: it moves the window, the controls beside it do not.
                using (ui.TitleBarDragRegion(new Box
                {
                    Dir = Dir.Row,
                    Gap = 8,
                    Align = Align.Center,
                    Width = Size.Fill,
                    Height = Size.Fill,
                }))
                {
                    using (ui.Box(new Box
                    {
                        Width = Size.Px(25),
                        Height = Size.Px(25),
                        Bg = Color.SurfaceMuted,
                        BorderColor = ui.TokenColor(Token.Accent).WithAlpha(0.30f),
                        Border = 1,
                        Radius = 5,
                        Align = Align.Center,
                        Justify = Justify.Center,
                    }))
                    {
                        ui.Icon(Icons.SquareTerminal, 13, Color.Accent);
                    }

                    using (ui.Column(new Box { Gap = 0, MinWidth = 0 }))
                    {
                        using (ui.Row(new Box { Gap = 6, Align = Align.Center, MinWidth = 0 }))
                        {
                            ui.Text("downloads", new TextOpts
                            {
                                Font = Font.Mono,
                                Size = compact ? 12 : 13,
                                NoWrap = true,
                            });

                            ui.Text($"[{downloads.Items.Count:00}]", new TextOpts
                            {
                                Font = Font.Mono,
                                Size = 8.5f,
                                Color = active > 0 ? Color.Accent : Color.TextMuted,
                                NoWrap = true,
                            });
                        }

                        if (!compact)
                        {
                            using (ui.Row(new Box { Gap = 5, Align = Align.Center }))
                            {
                                using (ui.Box(new Box
                                {
                                    Width = Size.Px(5),
                                    Height = Size.Px(5),
                                    Radius = 3,
                                    Bg = active > 0 ? Color.Accent : Color.TextMuted,
                                }))
                                {
                                }

                                ui.Text(active > 0
                                    ? $"{active} active · {Format.Downloads(downloads.Items.Count)}"
                                    : $"idle · {Format.Downloads(downloads.Items.Count)}", new TextOpts
                                    {
                                        Font = Font.Mono,
                                        Size = 8.5f,
                                        Color = Color.TextMuted,
                                        NoWrap = true,
                                    });
                            }
                        }
                    }
                }

                if (showTools)
                {
                    using (ui.Row(new Box { Gap = 2, Align = Align.Center }))
                    {
                        if (ui.IconButton(Icons.Plus, new ButtonOpts
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Add download",
                            Selected = view.AddOpen,
                        }))
                        {
                            bool open = !view.AddOpen;
                            view.ClosePanels();
                            view.AddOpen = open;
                        }

                        if (ui.IconButton(Icons.Filter, new ButtonOpts
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Filter queue",
                            Selected = view.FiltersOpen || view.Filter != 0,
                        }))
                        {
                            bool open = !view.FiltersOpen;
                            view.ClosePanels();
                            view.FiltersOpen = open;
                        }

                        if (ui.IconButton(Icons.Activity, new ButtonOpts
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Network activity",
                            Selected = view.StatsOpen,
                        }))
                        {
                            bool open = !view.StatsOpen;
                            view.ClosePanels();
                            view.StatsOpen = open;
                        }

                        folderClicked = ui.IconButton(Icons.FolderOpen, new ButtonOpts
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = $"Downloads go to {downloads.Destination}",
                        });
                    }

                    using (ui.Box(new Box
                    {
                        Width = Size.Px(1),
                        Height = Size.Px(16),
                        Bg = Color.Border,
                    }))
                    {
                    }
                }

                ui.TitleBarButton(WindowButton.Close);
            }

            using (ui.Box(new Box
            {
                Width = Size.Fill,
                Height = Size.Px(1),
                Bg = ui.TokenColor(Token.Accent).WithAlpha(0.12f),
            }))
            {
            }
        }

        return folderClicked;
    }
}

// ---------------------------------------------------------------------------
// Network activity: hidden until the waveform button asks for it.
// ---------------------------------------------------------------------------

internal static class TransferBar
{
    public static void Draw(Ui ui, DownloadManager downloads, bool wide, bool compact)
    {
        long down = 0;
        long up = 0;

        foreach (DownloadItem item in downloads.Items)
        {
            down += item.Rate;
            up += item.UploadRate;
        }

        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Bg = Color.Surface,
            BorderColor = Color.Border,
            Border = 1,
            Radius = 6,
            PadX = 10,
            PadY = 6,
            Gap = 8,
            Dir = Dir.Row,
            Align = Align.Center,
        }))
        {
            using (ui.Row(new Box { Gap = 5, Align = Align.Center }))
            {
                using (ui.Box(new Box
                {
                    Width = Size.Px(5),
                    Height = Size.Px(5),
                    Radius = 3,
                    Bg = down > 0 ? Color.Accent : Color.TextMuted,
                }))
                {
                }

                ui.Text("net", new TextOpts { Font = Font.Mono, Size = 9, Color = Color.Accent });
            }

            ui.Badge(Format.Rate(down), new BadgeOpts
            {
                Icon = Icons.ArrowDown,
                Tone = Tone.Accent,
                Size = ControlSize.Sm,
            });

            ui.Badge(Format.Rate(up), new BadgeOpts
            {
                Icon = Icons.ArrowUp,
                Tone = Tone.Neutral,
                Size = ControlSize.Sm,
            });

            if (wide && Format.HasSignal(downloads.TotalHistory))
            {
                ui.Sparkline(downloads.TotalHistory, Size.Grow(1), 22f, Color.Accent);
            }
            else
            {
                ui.Spacer();
            }

            if (!compact)
            {
                ui.Text($"dht {downloads.DhtLabel}", new TextOpts
                {
                    Font = Font.Mono,
                    Size = 8.5f,
                    Color = Color.TextMuted,
                    NoWrap = true,
                });
            }
        }
    }
}

// ---------------------------------------------------------------------------
// Add bar: paste a link and press Enter, or click Add.
// ---------------------------------------------------------------------------

internal static class AddBar
{
    public static void Draw(Ui ui, DownloadManager downloads, DownloadView view, bool compact)
    {
        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Bg = Color.Surface,
            BorderColor = Color.Border,
            Border = 1,
            Radius = 6,
            PadX = compact ? 8 : 10,
            PadY = 6,
            Gap = 6,
            Dir = Dir.Row,
            Align = Align.Center,
        }))
        {
            ui.Text(">", new TextOpts { Font = Font.Mono, Size = 12, Color = Color.Accent });

            InputResult input = ui.Input("url", ref view.Url, new InputOpts
            {
                Placeholder = compact ? "magnet: or https://" : "paste a magnet link or an HTTP URL",
                Clearable = true,
                AutoFocus = true,
                Error = view.Error.Length > 0 ? view.Error : null,
                Size = ControlSize.Sm,
                Width = Size.Fill,
            });

            if (input.Changed)
            {
                view.Error = "";
            }

            bool add = input.Submitted;
            if (ui.Button("Add", new ButtonOpts
            {
                Icon = Icons.Plus,
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Primary,
                Tooltip = "Add download",
                Disabled = view.Url.Trim().Length == 0,
            }))
            {
                add = true;
            }

            if (add)
            {
                view.Add(downloads);
            }
        }
    }
}

// ---------------------------------------------------------------------------
// Queue: the list, newest first, filtered by All / Active / Done.
// ---------------------------------------------------------------------------

internal sealed class QueuePanel
{
    public const float RowHeight = 56f;
    public const float RowCompactHeight = 54f;
    public const float SideWidth = 88f;
    public const float ProgressWidth = 76f;
    public const float ActionsWidth = 84f;

    private static readonly string[] Filters = ["All", "Active", "Done"];

    private readonly List<DownloadItem> _visible = [];
    private int _active;

    public void Draw(Ui ui, DownloadManager downloads, DownloadView view, Size width, Size height, bool wide, bool compact)
    {
        float rowHeight = compact ? RowCompactHeight : RowHeight;

        // The queue is the home screen at every width. Its filter is another
        // on-demand strip rather than a permanent header inside a heavy card.
        using (ui.Column(new Box { Width = width, Height = height, Gap = 8 }))
        {
            if (view.FiltersOpen)
            {
                using (ui.Box(new Box
                {
                    Width = Size.Fill,
                    Bg = Color.Surface,
                    BorderColor = Color.Border,
                    Border = 1,
                    Radius = 6,
                    PadX = 10,
                    PadY = 5,
                    Gap = 8,
                    Dir = Dir.Row,
                    Align = Align.Center,
                }))
                {
                    ui.Text("filter", new TextOpts { Font = Font.Mono, Size = 9, Color = Color.Accent });
                    ui.Spacer();
                    ui.Segmented("filter", Filters, ref view.Filter, new SegmentedOpts
                    {
                        Size = ControlSize.Sm,
                    });
                }
            }

            Fill(downloads, view.Filter);

            if (_visible.Count == 0)
            {
                using (ui.Box(new Box
                {
                    Width = Size.Fill,
                    Height = Size.Grow(1),
                    Bg = Color.Surface,
                    BorderColor = Color.Border,
                    Border = 1,
                    Radius = 6,
                    Align = Align.Center,
                    Justify = Justify.Center,
                }))
                {
                    Empty(ui, downloads, view.Filter);
                }

                return;
            }

            using (ui.Box(new Box
            {
                Width = Size.Fill,
                Height = Size.Grow(1),
                Bg = Color.Surface,
                BorderColor = Color.Border,
                Border = 1,
                Radius = 6,
                Clip = true,
                Dir = Dir.Column,
                Gap = 0,
            }))
            {
                if (wide)
                {
                    ColumnHeader(ui);
                }

                using (ui.VirtualList(
                    "queue",
                    _visible.Count,
                    rowHeight,
                    Size.Grow(1),
                    out int first,
                    out int last))
                {
                    for (int i = first; i < last && i < _visible.Count; i++)
                    {
                        QueueRow.Draw(ui, downloads, view, _visible[i], wide, compact);
                    }
                }

                StatusFooter(ui, downloads, compact);
            }
        }
    }

    private void StatusFooter(Ui ui, DownloadManager downloads, bool compact)
    {
        using (ui.Column(new Box { Width = Size.Fill, Gap = 0 }))
        {
            using (ui.Box(new Box
            {
                Width = Size.Fill,
                Height = Size.Px(1),
                Bg = Color.FromToken(Token.BorderSubtle),
            }))
            {
            }

            using (ui.Row(new Box
            {
                Width = Size.Fill,
                PadX = 10,
                PadY = 4,
                Gap = 6,
                Align = Align.Center,
            }))
            {
                using (ui.Box(new Box
                {
                    Width = Size.Px(5),
                    Height = Size.Px(5),
                    Radius = 3,
                    Bg = _active > 0 ? Color.Accent : Color.TextMuted,
                }))
                {
                }

                ui.Text(_active > 0 ? $"{_active} active" : "idle", new TextOpts
                {
                    Font = Font.Mono,
                    Size = 8,
                    Color = _active > 0 ? Color.Accent : Color.TextMuted,
                    NoWrap = true,
                });

                if (!compact)
                {
                    ui.Text("·", new TextOpts { Font = Font.Mono, Size = 8, Color = Color.TextMuted });
                    ui.Text(Format.Downloads(downloads.Items.Count), new TextOpts
                    {
                        Font = Font.Mono,
                        Size = 8,
                        Color = Color.TextMuted,
                        NoWrap = true,
                    });
                }

                ui.Spacer();

                if (!compact)
                {
                    ui.Text(Format.Leaf(downloads.Destination), new TextOpts
                    {
                        Font = Font.Mono,
                        Size = 8,
                        Color = Color.TextMuted,
                        NoWrap = true,
                    });
                    ui.Text("·", new TextOpts { Font = Font.Mono, Size = 8, Color = Color.TextMuted });
                }

                ui.Text($"dht {downloads.DhtLabel}", new TextOpts
                {
                    Font = Font.Mono,
                    Size = 8,
                    Color = Color.TextMuted,
                    NoWrap = true,
                });
            }
        }
    }

    private static void ColumnHeader(Ui ui)
    {
        using (ui.Row(new Box
        {
            Width = Size.Fill,
            PadX = 10,
            PadY = 5,
            Gap = 10,
            Align = Align.Center,
        }))
        {
            using (ui.Box(new Box { Width = Size.Px(40) }))
            {
            }

            ui.Text("name", new TextOpts { Width = Size.Fill, Font = Font.Mono, Size = 8, Color = Color.TextMuted });
            ui.Text("state", new TextOpts
            {
                Width = Size.Px(SideWidth),
                Font = Font.Mono,
                Size = 8,
                Color = Color.TextMuted,
            });
            ui.Text("progress", new TextOpts
            {
                Width = Size.Px(ProgressWidth),
                Font = Font.Mono,
                Size = 8,
                Color = Color.TextMuted,
                Align = TextAlign.End,
            });
            ui.Text("actions", new TextOpts
            {
                Width = Size.Px(ActionsWidth),
                Font = Font.Mono,
                Size = 8,
                Color = Color.TextMuted,
                Align = TextAlign.End,
            });
        }

        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Height = Size.Px(1),
            Bg = Color.FromToken(Token.BorderSubtle),
        }))
        {
        }
    }

    /// <summary>Filter in place, so a frame with a stable queue allocates nothing.</summary>
    private void Fill(DownloadManager downloads, int filter)
    {
        _visible.Clear();
        _active = 0;

        foreach (DownloadItem item in downloads.Items)
        {
            if (item.IsActive)
            {
                _active++;
            }

            if (filter == 1 && !item.IsActive)
            {
                continue;
            }

            if (filter == 2 && item.Status != DownloadStatus.Completed)
            {
                continue;
            }

            _visible.Add(item);
        }
    }

    private static void Empty(Ui ui, DownloadManager downloads, int filter)
    {
        (string title, string description) = downloads.Items.Count == 0
            ? ("Queue is empty", "Press + to paste a magnet link or an HTTP URL.")
            : filter switch
            {
                1 => ("Nothing active", "Everything here has finished or is paused."),
                2 => ("Nothing finished yet", "Completed downloads appear here."),
                _ => ("Nothing to show", "Try another filter."),
            };

        ui.EmptyState(title, new EmptyOpts
        {
            Description = description,
            Icon = Icons.Terminal,
        });
    }
}

// ---------------------------------------------------------------------------
// One row: what it is, how far along, and the actions that fit the width.
// ---------------------------------------------------------------------------

internal static class QueueRow
{
    public static void Draw(Ui ui, DownloadManager downloads, DownloadView view, DownloadItem item, bool wide, bool compact)
    {
        Tone tone = ItemText.ToneOf(item);
        Color color = Color.For(tone);
        float rowHeight = compact ? QueuePanel.RowCompactHeight : QueuePanel.RowHeight;
        bool selected = item.Id == view.Selected;

        // Selection is a quiet wash, a neon gutter and a terminal marker, never the
        // stock focus rectangle. Card corners are squared so rows form one continuous list.
        using StyleScope rowStyle = ui.OverrideStyle();
        rowStyle.RadiusSurface = 0;
        rowStyle.RadiusPanel = 0;
        rowStyle.RadiusControl = 4;
        rowStyle[Token.Surface] = selected
            ? ui.TokenColor(Token.Accent).WithAlpha(0.11f)
            : Color.Transparent;

        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Height = Size.Px(rowHeight),
            Dir = Dir.Column,
            Gap = 0,
        }))
        // The row's own widgets must not collide with the same labels in another
        // row. Without this scope every Pause button shares one native id and a
        // click lands on all of them.
        using (ui.Id(item.Id))
        {
            using (ui.Card(new Card
            {
                Id = "row:" + item.Id,
                Width = Size.Fill,
                Height = Size.Px(rowHeight - 1),
                PadX = compact ? 8 : 10,
                PadY = 0,
                Gap = compact ? 8 : 10,
                Dir = Dir.Row,
                Align = Align.Center,
                Hoverable = true,
                Muted = true,
            }, out bool clicked))
            {
                using (ui.Box(new Box
                {
                    Width = Size.Px(2),
                    Height = Size.Px(compact ? 22 : 26),
                    Bg = selected ? Color.Accent : Color.Transparent,
                    Radius = 1,
                }))
                {
                }

                IconChip(ui, item, color, compact);

                using (ui.Column(new Box
                {
                    Width = Size.Fill,
                    MinWidth = 0,
                    Gap = compact ? 2 : 3,
                    Justify = Justify.Center,
                }))
                {
                    ui.Text(item.Name, new TextOpts
                    {
                        Width = Size.Fill,
                        Font = Font.Medium,
                        Size = compact ? 11 : 12,
                        NoWrap = true,
                    });
                    ui.Tooltip(item.Name);

                    if (compact && item.Status != DownloadStatus.Completed)
                    {
                        ui.Progress((float)item.Progress, new ProgressOpts
                        {
                            Width = Size.Fill,
                            Height = 3,
                            Tone = tone,
                            Indeterminate = (item.Status is DownloadStatus.Connecting or DownloadStatus.Metadata)
                                            && !item.MetadataStalled,
                        });
                    }

                    ui.Text(ItemText.Meta(item), new TextOpts
                    {
                        Font = Font.Mono,
                        Size = 8.5f,
                        Color = selected ? Color.TextSecondary : Color.TextMuted,
                        NoWrap = true,
                    });
                }

                bool acted = false;

                if (wide)
                {
                    StatusCell(ui, item, color);
                    ProgressCell(ui, item, tone, color);

                    using (ui.Row(new Box
                    {
                        Width = Size.Px(QueuePanel.ActionsWidth),
                        Gap = 2,
                        Align = Align.Center,
                        Justify = Justify.End,
                    }))
                    {
                        if (ui.IconButton(Icons.Copy, new ButtonOpts
                        {
                            Tooltip = "Copy original link",
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                        }))
                        {
                            acted = true;
                            CopyLink(ui, item);
                        }

                        if (ui.IconButton(item.Status switch
                        {
                            DownloadStatus.Completed => Icons.FolderOpen,
                            DownloadStatus.Paused or DownloadStatus.Failed => Icons.Play,
                            _ => Icons.Pause,
                        }, new ButtonOpts
                        {
                            Tooltip = item.Status switch
                            {
                                DownloadStatus.Completed => "Show in Explorer",
                                DownloadStatus.Paused or DownloadStatus.Failed => "Resume",
                                _ => "Pause",
                            },
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                        }))
                        {
                            acted = true;

                            if (item.Status == DownloadStatus.Completed)
                            {
                                Shell.Reveal(item.SavePath);
                            }
                            else
                            {
                                downloads.Toggle(item);
                            }
                        }

                        if (ui.IconButton(Icons.X, new ButtonOpts
                        {
                            Tooltip = "Remove from list",
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                        }))
                        {
                            acted = true;
                            downloads.Remove(item);
                        }
                    }
                }
                else if (item.Status == DownloadStatus.Completed)
                {
                    using (ui.Box(new Box
                    {
                        Width = Size.Px(26),
                        Height = Size.Px(26),
                        Align = Align.Center,
                        Justify = Justify.Center,
                    }))
                    {
                        ui.Icon(Icons.ChevronRight, 14, selected ? Color.Accent : Color.TextMuted);
                    }
                }
                else if (ui.IconButton(item.Status is DownloadStatus.Paused or DownloadStatus.Failed
                    ? Icons.Play
                    : Icons.Pause, new ButtonOpts
                    {
                        Tooltip = item.Status is DownloadStatus.Paused or DownloadStatus.Failed ? "Resume" : "Pause",
                        Size = ControlSize.Sm,
                        Variant = ButtonVariant.Ghost,
                    }))
                {
                    acted = true;
                    downloads.Toggle(item);
                }

                if (clicked && !acted)
                {
                    view.Select(item);
                }
            }

            using (ui.Box(new Box
            {
                Width = Size.Fill,
                Height = Size.Px(1),
                Bg = Color.FromToken(Token.BorderSubtle),
            }))
            {
            }
        }
    }

    private static void IconChip(Ui ui, DownloadItem item, Color color, bool compact)
    {
        float size = compact ? 26 : 28;
        Color resolved = ui.ColorOf(color);

        using (ui.Box(new Box
        {
            Width = Size.Px(size),
            Height = Size.Px(size),
            Bg = resolved.WithAlpha(0.12f),
            BorderColor = resolved.WithAlpha(0.26f),
            Border = 1,
            Radius = 6,
            Align = Align.Center,
            Justify = Justify.Center,
        }))
        {
            ui.Icon(item.Kind == DownloadKind.Torrent ? Icons.Download : Icons.Globe, compact ? 13.5f : 14.5f, color);
        }
    }

    private static void StatusCell(Ui ui, DownloadItem item, Color color)
    {
        using (ui.Row(new Box
        {
            Width = Size.Px(QueuePanel.SideWidth),
            Gap = 5,
            Align = Align.Center,
        }))
        {
            using (ui.Box(new Box
            {
                Width = Size.Px(5),
                Height = Size.Px(5),
                Radius = 3,
                Bg = item.Status == DownloadStatus.Paused ? Color.TextMuted : color,
            }))
            {
            }

            ui.Text(ItemText.Status(item), new TextOpts
            {
                Font = Font.Mono,
                Size = 9,
                Color = color,
                NoWrap = true,
            });
        }
    }

    private static void ProgressCell(Ui ui, DownloadItem item, Tone tone, Color color)
    {
        if (item.Status == DownloadStatus.Completed)
        {
            ui.Text("100%", new TextOpts
            {
                Width = Size.Px(QueuePanel.ProgressWidth),
                Font = Font.Mono,
                Size = 9,
                Color = Color.TextMuted,
                Align = TextAlign.End,
                Tabular = true,
            });

            return;
        }

        using (ui.Column(new Box
        {
            Width = Size.Px(QueuePanel.ProgressWidth),
            Gap = 3,
        }))
        {
            ui.Text($"{item.Progress * 100:0}%", new TextOpts
            {
                Width = Size.Fill,
                Font = Font.Mono,
                Size = 9,
                Color = color,
                Align = TextAlign.End,
                Tabular = true,
            });

            ui.Progress((float)item.Progress, new ProgressOpts
            {
                Width = Size.Fill,
                Height = 3,
                Tone = tone,
                Indeterminate = (item.Status is DownloadStatus.Connecting or DownloadStatus.Metadata)
                                && !item.MetadataStalled,
            });
        }
    }

    public static void CopyLink(Ui ui, DownloadItem item)
    {
        ui.SetClipboard(item.Source);
        ui.Toast("Link copied", new ToastOpts
        {
            Description = Format.Clip(item.Source, 64),
            Tone = Tone.Success,
            Duration = 3,
        });
    }
}

// ---------------------------------------------------------------------------
// Details: the selected download in full, as a wide pane or a narrow page.
// ---------------------------------------------------------------------------

internal sealed class DetailsPanel
{
    private static readonly string[] SwarmLabels = ["Seeds", "Leechers", "Known"];

    private readonly Series[] _rateSeries = new Series[2];
    private readonly float[] _swarmValues = new float[3];

    public void Draw(Ui ui, DownloadManager downloads, DownloadView view, Size width, Size height, float viewportHeight)
    {
        using (ui.Box(new Box
        {
            Width = width,
            Height = height,
            Bg = Color.Surface,
            BorderColor = Color.Border,
            Border = 1,
            Radius = 6,
            Pad = 12,
            Gap = 8,
            Dir = Dir.Column,
        }))
        {
            DownloadItem? selected = view.Find(downloads.Items);

            using (ui.Row(new Box { Gap = 5, Align = Align.Center, Width = Size.Fill }))
            {
                ui.Text("//", new TextOpts { Font = Font.Mono, Size = 9, Color = Color.Accent });
                ui.Text("details", new TextOpts { Font = Font.Mono, Size = 9, Color = Color.TextMuted });
                ui.Spacer();

                if (selected is not null)
                {
                    if (ui.IconButton(Icons.Copy, new ButtonOpts
                    {
                        Tooltip = "Copy original link",
                        Size = ControlSize.Sm,
                        Variant = ButtonVariant.Ghost,
                    }))
                    {
                        QueueRow.CopyLink(ui, selected);
                    }

                    ui.Badge(selected.Kind == DownloadKind.Torrent ? "MAGNET" : "HTTP", new BadgeOpts
                    {
                        Tone = Tone.Accent,
                        Size = ControlSize.Sm,
                    });
                }

                if (ui.IconButton(Icons.X, new ButtonOpts
                {
                    Tooltip = "Close details",
                    Size = ControlSize.Sm,
                    Variant = ButtonVariant.Ghost,
                }))
                {
                    view.DetailsOpen = false;
                }
            }

            using (ui.Box(new Box
            {
                Width = Size.Fill,
                Height = Size.Px(1),
                Bg = Color.FromToken(Token.BorderSubtle),
            }))
            {
            }

            if (selected is null)
            {
                using (ui.Box(new Box
                {
                    Width = Size.Fill,
                    Height = Size.Grow(1),
                    Align = Align.Center,
                    Justify = Justify.Center,
                }))
                {
                    ui.EmptyState("Select a download", new EmptyOpts
                    {
                        Description = "Its progress, peers and destination appear here.",
                        Icon = Icons.Activity,
                    });
                }

                return;
            }

            using (ui.Scroll(new ScrollOpts
            {
                Id = "details",
                Width = Size.Fill,
                Height = Size.Grow(1),
                Gap = 8,
                FadeEdges = true,
            }))
            using (ui.Column(new Box { Gap = 10, Width = Size.Fill }))
            {
                Body(ui, downloads, selected, viewportHeight, page: false);
            }

            // The actions stay put while the details scroll: pausing a download
            // should never require finding the bottom of a long pane.
            using (ui.Box(new Box
            {
                Width = Size.Fill,
                Height = Size.Px(1),
                Bg = Color.FromToken(Token.BorderSubtle),
            }))
            {
            }

            ItemActions.Draw(ui, downloads, selected);
        }
    }

    /// <summary>
    /// The narrow details page: a back button, the scrolling body and a pinned footer.
    /// A page, not a dialog, so the footer can never be clipped by a fixed scroll height.
    /// </summary>
    public void DrawPage(Ui ui, DownloadManager downloads, DownloadView view, float height, bool compact)
    {
        DownloadItem? item = view.Find(downloads.Items);
        if (item is null)
        {
            view.DetailsOpen = false;
            return;
        }

        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Height = Size.Fill,
            Bg = Color.Surface,
            BorderColor = Color.Border,
            Border = 1,
            Radius = 6,
            Pad = compact ? 8 : 12,
            Gap = compact ? 6 : 8,
            Dir = Dir.Column,
        }))
        {
            using (ui.Row(new Box { Gap = 6, Align = Align.Center, Width = Size.Fill }))
            {
                if (ui.IconButton(Icons.ChevronLeft, new ButtonOpts
                {
                    Tooltip = "Back to downloads",
                    Size = ControlSize.Sm,
                    Variant = ButtonVariant.Ghost,
                }))
                {
                    view.DetailsOpen = false;
                }

                ui.Text(item.Name, new TextOpts
                {
                    Width = Size.Fill,
                    Font = Font.Medium,
                    Size = 12,
                    NoWrap = true,
                });
                ui.Tooltip(item.Name);

                if (ui.IconButton(Icons.Copy, new ButtonOpts
                {
                    Tooltip = "Copy original link",
                    Size = ControlSize.Sm,
                    Variant = ButtonVariant.Ghost,
                }))
                {
                    QueueRow.CopyLink(ui, item);
                }

                ui.Badge(item.Kind == DownloadKind.Torrent ? "MAGNET" : "HTTP", new BadgeOpts
                {
                    Tone = Tone.Accent,
                    Size = ControlSize.Sm,
                });
            }

            using (ui.Box(new Box
            {
                Width = Size.Fill,
                Height = Size.Px(1),
                Bg = Color.FromToken(Token.BorderSubtle),
            }))
            {
            }

            using (ui.Scroll(new ScrollOpts
            {
                Id = "details-page",
                Width = Size.Fill,
                Height = Size.Grow(1),
                Gap = 8,
                FadeEdges = true,
            }))
            using (ui.Column(new Box { Gap = 8, Width = Size.Fill }))
            {
                Body(ui, downloads, item, height, page: true);
            }

            using (ui.Box(new Box
            {
                Width = Size.Fill,
                Height = Size.Px(1),
                Bg = Color.FromToken(Token.BorderSubtle),
            }))
            {
            }

            ItemActions.Draw(ui, downloads, item);
        }
    }

    /// <summary>Terminal hero, throughput, metadata and swarm. Shared by pane and page.</summary>
    private void Body(Ui ui, DownloadManager downloads, DownloadItem item, float height, bool page)
    {
        if (!page)
        {
            using (ui.Column(new Box { Gap = 3, Width = Size.Fill }))
            {
                ui.Text(item.Name, new TextOpts
                {
                    Font = Font.Medium,
                    Size = 14,
                    NoWrap = true,
                    Width = Size.Fill,
                });
                ui.Tooltip(item.Name);

                StateLine(ui, item);
            }
        }
        else
        {
            StateLine(ui, item);
        }

        if (item.Status is DownloadStatus.Connecting or DownloadStatus.Metadata)
        {
            DrawWaiting(ui, downloads, item);
        }
        else
        {
            DrawProgress(ui, item);
        }

        Section(ui, "metadata");
        Fact(ui, "peers", ItemText.Peers(item));
        Fact(ui, "type", item.Kind == DownloadKind.Torrent
            ? item.FileCount > 0
                ? $"BitTorrent · {Format.Files(item.FileCount)}"
                : "BitTorrent"
            : item.Connections > 1 ? $"HTTP · {item.Connections} connections" : "HTTP");

        if (item.Kind == DownloadKind.Torrent && item.InfoHash.Length > 0)
        {
            Fact(ui, "info hash", Format.ShortHash(item.InfoHash), item.InfoHash);
        }

        if (item.Kind == DownloadKind.Torrent)
        {
            Fact(ui, "tracker", item.Tracker.Length > 0 ? item.Tracker : "DHT + public trackers");
        }

        Fact(ui, "folder", Format.Leaf(item.SaveDirectory), item.SaveDirectory);
        Fact(ui, "added", Format.Ago(item.AddedAt));

        if (!page && item.Status == DownloadStatus.Completed && item.CompletedAt is { } completed)
        {
            Fact(ui, "finished", Format.Ago(completed));
        }

        if (!page && height >= 640f && item.Kind == DownloadKind.Http)
        {
            Fact(ui, "source", Format.Host(item.Source), item.Source);
        }

        if (item.Kind == DownloadKind.Torrent && item.Peers + item.Seeds + item.Available > 0)
        {
            DrawSwarm(ui, item);
        }
    }

    private static void StateLine(Ui ui, DownloadItem item)
    {
        using (ui.Row(new Box { Gap = 6, Align = Align.Center, Width = Size.Fill }))
        {
            using (ui.Box(new Box
            {
                Width = Size.Px(5),
                Height = Size.Px(5),
                Radius = 3,
                Bg = item.Status == DownloadStatus.Paused ? Color.TextMuted : Color.For(ItemText.ToneOf(item)),
            }))
            {
            }

            ui.Text(ItemText.Line(item), new TextOpts
            {
                Size = 9.5f,
                Color = item.Status == DownloadStatus.Failed ? Color.Danger : Color.TextSecondary,
                NoWrap = true,
                Width = Size.Fill,
            });
        }
    }

    private static void Section(Ui ui, string title)
    {
        using (ui.Row(new Box { Gap = 5, Align = Align.Center, Width = Size.Fill }))
        {
            ui.Text("//", new TextOpts { Font = Font.Mono, Size = 8, Color = Color.Accent });
            ui.Text(title, new TextOpts { Font = Font.Mono, Size = 8, Color = Color.TextMuted });
        }
    }

    /// <summary>Still finding the swarm: a spinner, or the reason it cannot.</summary>
    private static void DrawWaiting(Ui ui, DownloadManager downloads, DownloadItem item)
    {
        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Height = Size.Px(106),
            Bg = Color.SurfaceMuted,
            BorderColor = Color.FromToken(Token.BorderSubtle),
            Border = 1,
            Radius = 5,
            Align = Align.Center,
            Justify = Justify.Center,
        }))
        using (ui.Column(new Box
        {
            Width = Size.Fill,
            Align = Align.Center,
            Justify = Justify.Center,
            Gap = 5,
        }))
        {
            using (ui.Row(new Box { Gap = 8, Align = Align.Center, Justify = Justify.Center }))
            {
                if (item.MetadataStalled)
                {
                    ui.Icon(Icons.CircleAlert, 16, Color.Warning);
                }
                else
                {
                    ui.Spinner(16);
                }

                ui.Text(ItemText.Status(item), new TextOpts
                {
                    Font = Font.Mono,
                    Size = 10,
                    Color = item.MetadataStalled ? Color.Warning : Color.TextSecondary,
                });
            }

            if (item.MetadataStalled)
            {
                ui.Text($"no peer answered in {item.MetadataAge.TotalSeconds:0}s", new TextOpts
                {
                    Font = Font.Mono,
                    Size = 8.5f,
                    Color = Color.Warning,
                });
                ui.Text("The swarm may be empty — retry, or copy the link to check it.", new TextOpts
                {
                    Size = 9,
                    Color = Color.TextMuted,
                    Align = TextAlign.Center,
                    Width = Size.Fill,
                    NoWrap = true,
                });
            }
            else
            {
                ui.Text($"dht {downloads.DhtLabel} · asking trackers and peers", new TextOpts
                {
                    Font = Font.Mono,
                    Size = 8.5f,
                    Color = Color.TextMuted,
                    NoWrap = true,
                });
            }
        }
    }

    /// <summary>The terminal hero, the throughput section and its last-minute chart.</summary>
    private void DrawProgress(Ui ui, DownloadItem item)
    {
        Tone tone = ItemText.ToneOf(item);

        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Bg = Color.SurfaceMuted,
            BorderColor = Color.FromToken(Token.BorderSubtle),
            Border = 1,
            Radius = 5,
            Pad = 8,
            Gap = 6,
            Dir = Dir.Column,
        }))
        {
            using (ui.Row(new Box { Width = Size.Fill, Align = Align.End, Gap = 10 }))
            {
                using (ui.Column(new Box { Width = Size.Fill, MinWidth = 0, Gap = 0 }))
                {
                    ui.Text("downloaded", new TextOpts
                    {
                        Font = Font.Mono,
                        Size = 8,
                        Color = Color.TextMuted,
                    });

                    ui.Text(Format.Size(item.DoneBytes), new TextOpts
                    {
                        Font = Font.Mono,
                        Size = 18,
                        Color = Color.Foreground,
                        Tabular = true,
                        NoWrap = true,
                    });
                }

                using (ui.Column(new Box { Gap = 1, Align = Align.End }))
                {
                    ui.Text($"{item.Progress * 100:0}%", new TextOpts
                    {
                        Font = Font.Mono,
                        Size = 18,
                        Color = Color.Accent,
                        Tabular = true,
                        NoWrap = true,
                        Align = TextAlign.Right,
                    });

                    ui.Text("of " + Format.Size(item.TotalBytes), new TextOpts
                    {
                        Font = Font.Mono,
                        Size = 8,
                        Color = Color.TextMuted,
                        NoWrap = true,
                        Align = TextAlign.Right,
                    });
                }
            }

            ui.Progress((float)item.Progress, new ProgressOpts
            {
                Width = Size.Fill,
                Height = 6,
                Tone = tone,
                Indeterminate = (item.Status is DownloadStatus.Connecting or DownloadStatus.Metadata)
                                && !item.MetadataStalled,
            });

            using (ui.Row(new Box { Width = Size.Fill, Gap = 12 }))
            {
                Stat(ui, "down", Format.Rate(item.Rate), Color.Success);
                Stat(ui, "up", Format.Rate(item.UploadRate), Color.TextMuted);

                if (item.Status == DownloadStatus.Completed)
                {
                    Stat(ui, "finished", Format.Ago(item.CompletedAt ?? item.AddedAt), Color.TextSecondary);
                }
                else
                {
                    Stat(ui, "eta", Format.Eta(item), Color.TextSecondary);
                }
            }
        }

        Section(ui, "throughput");
        if (Format.HasSignal(item.History) || Format.HasSignal(item.UploadHistory))
        {
            RateChart(ui, item);
        }
        else
        {
            EmptyChart(ui);
        }
    }

    private static void Stat(Ui ui, string label, string value, Color color)
    {
        using (ui.Column(new Box { Width = Size.Fill, MinWidth = 0, Gap = 1 }))
        {
            ui.Text(label, new TextOpts
            {
                Font = Font.Mono,
                Size = 8,
                Color = Color.TextMuted,
                NoWrap = true,
            });

            ui.Text(value, new TextOpts
            {
                Font = Font.Mono,
                Size = 9.5f,
                Color = color,
                NoWrap = true,
                Tabular = true,
            });
        }
    }

    /// <summary>A live download/upload chart in KB/s. Reuses its series array every frame.</summary>
    private void RateChart(Ui ui, DownloadItem item)
    {
        _rateSeries[0] = new Series("Download", item.History, 0, Color.Accent);
        _rateSeries[1] = new Series("Upload", item.UploadHistory, 0, Color.Success);

        ui.LineChart("rate:" + item.Id, _rateSeries, new ChartOpts
        {
            Width = Size.Fill,
            Height = 92,
            Area = true,
            Smooth = true,
            Format = "%.0f",
        });
    }

    private static void EmptyChart(Ui ui)
    {
        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Height = Size.Px(40),
            Bg = Color.SurfaceMuted,
            BorderColor = Color.FromToken(Token.BorderSubtle),
            Border = 1,
            Radius = 5,
            Align = Align.Center,
            Justify = Justify.Center,
        }))
        {
            ui.Text("waiting for traffic samples…", new TextOpts
            {
                Font = Font.Mono,
                Size = 8.5f,
                Color = Color.TextMuted,
            });
        }
    }

    /// <summary>How the swarm around this torrent is split: seeds, leechers and known peers.</summary>
    private void DrawSwarm(Ui ui, DownloadItem item)
    {
        int seeds = Math.Max(0, item.Seeds);
        int leechers = Math.Max(0, item.Peers - seeds);
        int known = Math.Max(0, item.Available - item.Peers);

        _swarmValues[0] = seeds;
        _swarmValues[1] = leechers;
        _swarmValues[2] = known;

        Section(ui, "swarm");
        ui.DonutChart("swarm:" + item.Id, _swarmValues, SwarmLabels, new ChartOpts
        {
            Width = Size.Fill,
            Height = 118,
        });
    }

    private static void Fact(Ui ui, string label, string value, string? tooltip = null)
    {
        using (ui.Row(new Box { Width = Size.Fill, Align = Align.Center, Gap = 10 }))
        {
            ui.Text(label, new TextOpts
            {
                Width = Size.Px(62),
                Font = Font.Mono,
                Size = 8.5f,
                Color = Color.TextMuted,
                NoWrap = true,
            });

            ui.Text(value, new TextOpts
            {
                Width = Size.Fill,
                Font = Font.Mono,
                Size = 9.5f,
                NoWrap = true,
                Color = Color.TextSecondary,
            });

            if (tooltip is not null)
            {
                ui.Tooltip(tooltip);
            }
        }
    }
}

// ---------------------------------------------------------------------------
// ItemActions: the primary action, then copy and remove.
// ---------------------------------------------------------------------------

internal static class ItemActions
{
    public static void Draw(Ui ui, DownloadManager downloads, DownloadItem item)
    {
        // One row: the primary action takes what is left, the two secondary
        // actions stay icon-only so nothing wraps at the minimum width.
        using (ui.Row(new Box { Gap = 6, Width = Size.Fill, Align = Align.Center }))
        {
            Primary(ui, downloads, item);

            if (ui.IconButton(Icons.Copy, new ButtonOpts
            {
                Tooltip = "Copy original link",
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Secondary,
            }))
            {
                QueueRow.CopyLink(ui, item);
            }

            if (ui.IconButton(Icons.Trash2, new ButtonOpts
            {
                Tooltip = "Remove from list",
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
                Color = Color.Danger,
            }))
            {
                downloads.Remove(item);
            }
        }
    }

    private static void Primary(Ui ui, DownloadManager downloads, DownloadItem item)
    {
        if (item.Status == DownloadStatus.Completed)
        {
            if (ui.Button("Show in Explorer", new ButtonOpts
            {
                Icon = Icons.FolderOpen,
                Size = ControlSize.Sm,
                Width = Size.Fill,
                Variant = ButtonVariant.Primary,
            }))
            {
                Shell.Reveal(item.SavePath);
            }
        }
        else if (item.Status == DownloadStatus.Failed || item.MetadataStalled)
        {
            if (ui.Button("Try again", new ButtonOpts
            {
                Icon = Icons.RotateCcw,
                Size = ControlSize.Sm,
                Width = Size.Fill,
                Variant = ButtonVariant.Primary,
            }))
            {
                downloads.Retry(item);
            }
        }
        else if (ui.Button(item.UserPaused ? "Resume" : "Pause", new ButtonOpts
        {
            Icon = item.UserPaused ? Icons.Play : Icons.Pause,
            Size = ControlSize.Sm,
            Width = Size.Fill,
            Variant = ButtonVariant.Primary,
        }))
        {
            downloads.Toggle(item);
        }
    }
}

// ---------------------------------------------------------------------------
// ItemText: the words a row and a pane use for the same state.
// ---------------------------------------------------------------------------

internal static class ItemText
{
    public static string Status(DownloadItem item) => item.Status switch
    {
        DownloadStatus.Queued => "Queued",
        DownloadStatus.Connecting => item.Kind == DownloadKind.Torrent ? "Connecting" : "Resolving",
        DownloadStatus.Metadata => item.MetadataStalled ? "No peers" : "Metadata",
        DownloadStatus.Downloading => "Downloading",
        DownloadStatus.Checking => "Checking",
        DownloadStatus.Paused => "Paused",
        DownloadStatus.Completed => "Completed",
        _ => "Failed",
    };

    public static string Line(DownloadItem item) => item.Status switch
    {
        DownloadStatus.Failed => item.Error ?? "The download stopped unexpectedly.",
        DownloadStatus.Completed => $"Finished {Format.Ago(item.CompletedAt ?? item.AddedAt)}",
        DownloadStatus.Metadata when item.MetadataStalled =>
            $"No peer answered in {item.MetadataAge.TotalSeconds:0}s. The swarm may be empty, or this link may need a tracker.",
        DownloadStatus.Metadata => item.Tracker.Length > 0
            ? $"Fetching metadata via {item.Tracker} and the DHT…"
            : "Fetching metadata from DHT peers…",
        DownloadStatus.Connecting => item.Kind == DownloadKind.Torrent
            ? "Contacting trackers and the DHT…"
            : "Asking the server for the file size…",
        DownloadStatus.Downloading => item.Kind == DownloadKind.Torrent
            ? "Downloading from the swarm"
            : "Downloading over HTTP",
        DownloadStatus.Checking => "Checking the files already on disk…",
        DownloadStatus.Paused => "Paused · resume whenever you like",
        DownloadStatus.Queued => "Waiting to start…",
        _ => item.Kind == DownloadKind.Torrent ? "BitTorrent · magnet link" : "HTTP file",
    };

    public static string Meta(DownloadItem item) => item.Status switch
    {
        DownloadStatus.Completed =>
            $"{Format.Size(item.TotalBytes)} · completed {Format.Ago(item.CompletedAt ?? item.AddedAt)}",
        DownloadStatus.Failed =>
            $"Failed · {item.Error ?? "unknown error"}",
        DownloadStatus.Paused =>
            $"{item.Progress * 100:0}% · {Format.Size(item.DoneBytes)} of {Format.Size(item.TotalBytes)} · paused",
        DownloadStatus.Metadata when item.MetadataStalled =>
            $"{Format.Size(item.TotalBytes)} · no peers after {item.MetadataAge.TotalSeconds:0}s",
        DownloadStatus.Metadata =>
            $"{Format.Size(item.TotalBytes)} · fetching metadata · {Format.Number(item.Peers)} peers",
        DownloadStatus.Connecting =>
            item.Kind == DownloadKind.Torrent ? "Contacting trackers…" : "Resolving link…",
        DownloadStatus.Checking =>
            "Checking existing data…",
        DownloadStatus.Queued =>
            "Queued",
        _ => Downloading(item),
    };

    private static string Downloading(DownloadItem item)
    {
        string percent = item.TotalBytes > 0 ? $"{item.Progress * 100:0}% · " : "";
        string size = item.TotalBytes > 0
            ? $"{Format.Size(item.DoneBytes)} of {Format.Size(item.TotalBytes)}"
            : Format.Size(item.DoneBytes);

        string rate = item.Rate > 0 ? $" · {Format.Rate(item.Rate)}" : "";
        string peers = item.Kind == DownloadKind.Torrent && item.Peers > 0
            ? $" · {Format.Number(item.Peers)} peers"
            : "";
        string eta = item.Rate > 0 ? $" · {Format.Eta(item)}" : "";

        return percent + size + rate + peers + eta;
    }

    public static string Peers(DownloadItem item)
    {
        if (item.Status is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Paused)
        {
            return "—";
        }

        if (item.Kind == DownloadKind.Http)
        {
            return $"{Math.Max(1, item.Connections)} connections";
        }

        if (item.Status == DownloadStatus.Metadata)
        {
            return item.Peers > 0
                ? $"{Format.Number(item.Peers)} connected · fetching metadata"
                : item.MetadataStalled ? "No peers yet" : "Searching DHT and trackers";
        }

        if (item.Peers == 0 && item.Seeds == 0)
        {
            return "Waiting for peers";
        }

        return $"{Format.Number(item.Peers)} connected · {Format.Number(item.Seeds)} seeds";
    }

    public static Tone ToneOf(DownloadItem item) => item.Status switch
    {
        DownloadStatus.Completed => Tone.Success,
        DownloadStatus.Failed => Tone.Danger,
        DownloadStatus.Paused => Tone.Neutral,
        DownloadStatus.Metadata when item.MetadataStalled => Tone.Warning,
        DownloadStatus.Connecting or DownloadStatus.Metadata or DownloadStatus.Checking =>
            Tone.Info,
        _ => Tone.Accent,
    };
}

// ---------------------------------------------------------------------------
// The list: what is queued, the tick that samples it, and the save behind it.
// ---------------------------------------------------------------------------

internal sealed class DownloadManager : IAsyncDisposable
{
    private const int HistoryLength = 60;
    private static readonly long SaveEvery = Stopwatch.Frequency * 5;

    private readonly SavedState _state;
    private readonly List<DownloadItem> _items = [];
    private readonly Queue<string> _completed = new();
    private readonly float[] _totalHistory = new float[HistoryLength];
    private readonly TorrentEngine _torrent = new();

    private long _lastSample;
    private long _lastSave;
    private bool _dirty;
    private bool _closed;

    public DownloadManager(SavedState state)
    {
        _state = state;
        Destination = state.Destination;

        foreach (SavedItem saved in state.Items)
        {
            DownloadItem? item = DownloadItem.Restore(saved);
            if (item is not null)
            {
                _items.Add(item);
            }
        }

        _items.Sort(static (a, b) => b.AddedAt.CompareTo(a.AddedAt));

        long now = Stopwatch.GetTimestamp();
        _lastSample = now;
        _lastSave = now;
    }

    public string Destination { get; private set; }

    public List<DownloadItem> Items => _items;

    public bool IsBusy => _items.Exists(static item => item.IsActive);

    public bool DhtReady => _torrent.Ready;

    public string DhtLabel => _torrent.Label(IsBusy);

    public float[] TotalHistory => _totalHistory;

    public void SetDestination(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string? full = Format.FullPath(path);
        if (full is null)
        {
            return;
        }

        Destination = full;
        _state.Destination = full;
        _dirty = true;
    }

    public bool TryAdd(string source, out DownloadItem? item, out string error)
    {
        item = null;
        error = "";
        source = source.Trim();

        if (source.Length == 0)
        {
            error = "Paste a magnet link or an HTTP URL first.";
            return false;
        }

        foreach (DownloadItem existing in _items)
        {
            if (string.Equals(existing.Source, source, StringComparison.OrdinalIgnoreCase))
            {
                item = existing;
                error = "That download is already in the list.";
                return false;
            }
        }

        DownloadKind kind;
        string name;
        string infoHash = "";
        string tracker = "";
        long total = 0L;

        if (source.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
        {
            if (!MagnetLink.TryParse(source, out MagnetLink? magnet) || magnet is null)
            {
                error = "That magnet link is not valid.";
                return false;
            }

            magnet = TorrentEngine.WithTrackers(magnet);

            kind = DownloadKind.Torrent;
            name = Format.Display(magnet.Name, "Magnet download");
            infoHash = magnet.InfoHashes.V1OrV2?.ToHex() ?? "";
            tracker = Format.Host(magnet.AnnounceUrls.FirstOrDefault() ?? "");
            total = magnet.Size ?? 0;
        }
        else if (Uri.TryCreate(source, UriKind.Absolute, out Uri? uri)
                 && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            kind = DownloadKind.Http;
            name = Format.FromUrl(uri);
        }
        else
        {
            error = "Use an http(s) link or a magnet link.";
            return false;
        }

        string directory = Destination;
        if (!Format.TryCreateFolder(directory, out error))
        {
            return false;
        }

        item = new DownloadItem
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Source = source,
            Name = name,
            Kind = kind,
            SaveDirectory = directory,
            SavePath = Path.Combine(directory, Format.SafeName(name)),
            AddedAt = DateTime.Now,
            TotalBytes = total,
            InfoHash = infoHash,
            Tracker = tracker,
            Status = DownloadStatus.Queued,
            UserPaused = false,
            History = new float[HistoryLength],
        };

        _items.Insert(0, item);
        _dirty = true;
        Start(item);
        return true;
    }

    public void Toggle(DownloadItem item)
    {
        if (item.Status == DownloadStatus.Completed)
        {
            return;
        }

        if (item.Status == DownloadStatus.Paused)
        {
            Resume(item);
        }
        else if (item.Status == DownloadStatus.Failed)
        {
            Retry(item);
        }
        else
        {
            Pause(item);
        }
    }

    /// <summary>Drop the current engine entry and ask the swarm again.</summary>
    public void Retry(DownloadItem item)
    {
        if (item.Status is DownloadStatus.Completed or DownloadStatus.Connecting || item.Removed)
        {
            return;
        }

        item.Error = null;
        item.UserPaused = false;
        item.MetadataSince = null;
        _dirty = true;

        if (item.Kind == DownloadKind.Http)
        {
            Resume(item);
            return;
        }

        item.Status = DownloadStatus.Connecting;
        _ = _torrent.RestartAsync(item);
    }

    public void Pause(DownloadItem item)
    {
        if (item.Status == DownloadStatus.Completed)
        {
            return;
        }

        item.UserPaused = true;
        item.Status = DownloadStatus.Paused;
        item.Rate = 0;
        _dirty = true;

        if (item.Torrent is { } manager)
        {
            _torrent.Pause(manager);
        }

        item.Http?.Pause();
    }

    public void Resume(DownloadItem item)
    {
        if (item.Status == DownloadStatus.Completed)
        {
            return;
        }

        item.UserPaused = false;
        item.Error = null;
        _dirty = true;

        if (item.Torrent is { } manager)
        {
            item.Status = DownloadStatus.Queued;
            _torrent.Resume(manager);
        }
        else if (item.Http is { } http)
        {
            item.Status = DownloadStatus.Downloading;
            http.Resume();
        }
        else
        {
            Start(item);
        }
    }

    public void Remove(DownloadItem item)
    {
        item.Removed = true;
        _items.Remove(item);
        _dirty = true;

        if (item.Torrent is { } manager)
        {
            _torrent.Forget(manager);
        }

        item.Http?.Dispose();
    }

    private void Start(DownloadItem item)
    {
        item.Status = DownloadStatus.Connecting;
        item.Error = null;

        if (item.Kind == DownloadKind.Torrent)
        {
            _ = _torrent.StartAsync(item);
        }
        else
        {
            StartHttp(item);
        }
    }

    private static void StartHttp(DownloadItem item)
    {
        HttpJob job = new(item.Source, item.SaveDirectory);
        item.Http = job;
        job.Start();
    }

    /// <summary>Pull the engine and the HTTP jobs into the list; sample speed once a second.</summary>
    public void Tick()
    {
        long now = Stopwatch.GetTimestamp();
        bool sample = now - _lastSample >= Stopwatch.Frequency;

        foreach (DownloadItem item in _items)
        {
            Refresh(item);
        }

        if (sample)
        {
            double elapsed = Math.Max(0.001, (now - _lastSample) / (double)Stopwatch.Frequency);
            long totalDown = 0L;

            foreach (DownloadItem item in _items)
            {
                if (item.Kind == DownloadKind.Http && item.Status == DownloadStatus.Downloading)
                {
                    long delta = Math.Max(0L, item.DoneBytes - item.LastDone);
                    item.Rate = (long)(delta / elapsed);
                }

                item.LastDone = item.DoneBytes;
                Push(item.History, item.Rate);
                Push(item.UploadHistory, item.UploadRate);
                totalDown += item.Rate;
            }

            Push(_totalHistory, totalDown);
            _lastSample = now;
        }

        if (_dirty && now - _lastSave >= SaveEvery)
        {
            Save();
        }
    }

    private void Refresh(DownloadItem item)
    {
        if (item.Http is { } http)
        {
            item.Name = http.Name;
            item.TotalBytes = http.Total;
            item.DoneBytes = Math.Min(http.Done, http.Total > 0 ? http.Total : http.Done);
            item.SavePath = http.SavePath;
            item.Error = http.Error;
            item.Status = http.Status;
            item.Connections = http.Status == DownloadStatus.Downloading ? http.Connections : 0;

            if (item.Status == DownloadStatus.Completed)
            {
                Finish(item);
            }

            return;
        }

        if (item.Torrent is not { } manager)
        {
            return;
        }

        long total = manager.Torrent?.Size ?? manager.MagnetLink?.Size ?? item.TotalBytes;
        if (total > 0)
        {
            item.TotalBytes = total;
        }

        string name = manager.Torrent?.Name ?? manager.Name;
        if (!string.IsNullOrWhiteSpace(name))
        {
            item.Name = name;
        }

        if (manager.HasMetadata && manager.Torrent is { } torrent)
        {
            item.FileCount = torrent.Files.Count;
            item.InfoHash = manager.InfoHashes.V1OrV2?.ToHex() ?? item.InfoHash;

            if (manager.Files.Count == 1 && manager.Files[0].FullPath.Length > 0)
            {
                item.SavePath = manager.Files[0].FullPath;
            }
            else
            {
                item.SavePath = manager.ContainingDirectory ?? manager.SavePath;
            }
        }

        item.DoneBytes = (long)Math.Clamp(manager.Progress * item.TotalBytes, 0, item.TotalBytes);
        item.Rate = manager.Monitor.DownloadRate;
        item.UploadRate = manager.Monitor.UploadRate;
        item.Peers = manager.OpenConnections;
        item.Seeds = manager.Peers.Seeds;
        item.Available = manager.Peers.Available;
        item.Error = manager.Error?.Exception?.Message ?? manager.Error?.Reason.ToString();

        if (item.Status != DownloadStatus.Completed)
        {
            DownloadStatus previous = item.Status;
            DownloadStatus next = TorrentEngine.Map(manager, item.UserPaused);

            if (next == DownloadStatus.Metadata)
            {
                if (previous != DownloadStatus.Metadata)
                {
                    item.MetadataSince = DateTime.Now;
                }
            }
            else
            {
                item.MetadataSince = null;
            }

            item.Status = next;
        }

        if (manager.Complete && item.CompletedAt is null)
        {
            Finish(item);
        }
    }

    private void Finish(DownloadItem item)
    {
        bool first = item.CompletedAt is null;

        item.Status = DownloadStatus.Completed;
        item.CompletedAt ??= DateTime.Now;
        item.DoneBytes = item.TotalBytes;
        item.Rate = 0;
        item.UploadRate = 0;
        item.Peers = 0;
        item.Seeds = 0;
        item.Available = 0;
        item.Connections = 0;
        item.MetadataSince = null;
        item.Error = null;
        item.UserPaused = false;

        if (!first)
        {
            return;
        }

        _dirty = true;
        _completed.Enqueue(item.Name);

        if (item.Torrent is { } manager)
        {
            _torrent.Stop(manager);
        }
    }

    private static void Push(float[] history, long rate)
    {
        Array.Copy(history, 1, history, 0, history.Length - 1);

        // Kilobytes per second keeps the chart labels readable while the model
        // still keeps exact byte rates.
        history[^1] = rate / 1024f;
    }

    public bool TryTakeCompleted(out string name)
    {
        if (_completed.Count == 0)
        {
            name = "";
            return false;
        }

        name = _completed.Dequeue();
        return true;
    }

    public void Save()
    {
        _dirty = false;
        _lastSave = Stopwatch.GetTimestamp();
        StateStore.Save(_state, _items);
    }

    public async Task ShutdownAsync()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;

        Save();

        foreach (DownloadItem item in _items)
        {
            item.Http?.Cancel();
        }

        await _torrent.ShutdownAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await ShutdownAsync().ConfigureAwait(false);
}

// ---------------------------------------------------------------------------
// The BitTorrent side: one engine, one DHT, and a torrent's whole lifecycle.
// ---------------------------------------------------------------------------

internal sealed class TorrentEngine
{
    // MonoTorrent 3.0.2 bootstraps from router.bittorrent.com only, which is
    // not reliably reachable. Seeding the engine with live nodes is what makes
    // magnet metadata arrive instead of spinning forever.
    private static readonly (string Host, int Port)[] DhtBootstrap =
    [
        ("dht.transmissionbt.com", 6881),
        ("dht.libtorrent.org", 25401),
        ("dht.aelitis.com", 6881),
        ("router.bittorrent.com", 6881),
        ("router.utorrent.com", 6881),
    ];

    private static readonly string[] FallbackTrackers =
    [
        "udp://tracker.opentrackr.org:1337/announce",
        "udp://open.stealth.si:80/announce",
        "udp://tracker.torrent.eu.org:451/announce",
        "udp://exodus.desync.com:6969/announce",
        "udp://tracker.openbittorrent.com:6969/announce",
        "http://tracker.openbittorrent.com:80/announce",
    ];

    private readonly ClientEngine? _engine;
    private readonly IDhtEngine? _dht;
    private readonly string? _error;
    private readonly TorrentSettings _settings;

    private Task? _dhtSeed;

    public TorrentEngine()
    {
        EngineSettingsBuilder builder = new()
        {
            CacheDirectory = Path.Combine(StateStore.Home, "cache"),
            MaximumConnections = 300,
            MaximumHalfOpenConnections = 16,
            MaximumOpenFiles = 256,
            DiskCacheBytes = 16 << 20,
            ConnectionTimeout = TimeSpan.FromSeconds(10),
            AllowPortForwarding = false,
            AllowLocalPeerDiscovery = true,
            AutoSaveLoadDhtCache = true,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadMagnetLinkMetadata = true,
        };

        _settings = new TorrentSettingsBuilder
        {
            MaximumConnections = 120,
            UploadSlots = 4,
            CreateContainingDirectory = true,
            AllowDht = true,
            AllowPeerExchange = true,
        }.ToSettings();

        DhtEngine dht = new();
        _dht = dht;

        try
        {
            _engine = new ClientEngine(
                builder.ToSettings(),
                Factories.Default.WithDhtCreator(() => dht));
        }
        catch (Exception error)
        {
            _error = error.Message;
            dht.Dispose();
        }

        // Resolve the bootstrap hosts while the window is still starting, so a
        // magnet added a second later does not wait on DNS before it can start.
        _ = EnsureAsync();
    }

    public bool Ready => State == DhtState.Ready;

    /// <summary>What the footer says about the DHT, in the reader's words.</summary>
    public string Label(bool busy)
    {
        int nodes = Nodes;

        return State switch
        {
            DhtState.Ready => nodes > 0 ? $"ready · {Format.Number(nodes)} nodes" : "ready",
            DhtState.Initialising => "bootstrapping",
            _ when !busy => "idle",
            _ => "offline",
        };
    }

    private int Nodes
    {
        get
        {
            try
            {
                return _engine?.Dht?.NodeCount ?? 0;
            }
            catch
            {
                return 0;
            }
        }
    }

    private DhtState State
    {
        get
        {
            try
            {
                return _engine?.Dht?.State ?? DhtState.NotReady;
            }
            catch
            {
                return DhtState.NotReady;
            }
        }
    }

    /// <summary>Keep the user's trackers, then add public ones that may know the swarm.</summary>
    public static MagnetLink WithTrackers(MagnetLink magnet)
    {
        List<string> trackers = new(magnet.AnnounceUrls);
        foreach (string tracker in FallbackTrackers)
        {
            if (!trackers.Contains(tracker, StringComparer.OrdinalIgnoreCase))
            {
                trackers.Add(tracker);
            }
        }

        return trackers.Count == magnet.AnnounceUrls.Count
            ? magnet
            : new MagnetLink(magnet.InfoHashes, magnet.Name, trackers, magnet.Webseeds, magnet.Size);
    }

    /// <summary>Engine state as the status a row shows.</summary>
    public static DownloadStatus Map(TorrentManager manager, bool paused)
    {
        if (paused)
        {
            return DownloadStatus.Paused;
        }

        return manager.State switch
        {
            TorrentState.Metadata or TorrentState.FetchingHashes => DownloadStatus.Metadata,
            TorrentState.Downloading => DownloadStatus.Downloading,
            TorrentState.Seeding => DownloadStatus.Completed,
            TorrentState.Hashing or TorrentState.HashingPaused => DownloadStatus.Checking,
            TorrentState.Starting or TorrentState.Stopping => DownloadStatus.Connecting,
            TorrentState.Paused or TorrentState.Stopped => DownloadStatus.Paused,
            TorrentState.Error => DownloadStatus.Failed,
            _ => DownloadStatus.Queued,
        };
    }

    public async Task StartAsync(DownloadItem item)
    {
        if (_engine is null)
        {
            item.Status = DownloadStatus.Failed;
            item.Error = _error ?? "The BitTorrent engine could not start.";
            return;
        }

        try
        {
            await EnsureAsync().ConfigureAwait(false);

            MagnetLink magnet = WithTrackers(MagnetLink.Parse(item.Source));
            if (item.Tracker.Length == 0)
            {
                item.Tracker = Format.Host(magnet.AnnounceUrls.FirstOrDefault() ?? "");
            }

            TorrentManager manager = await _engine
                .AddAsync(magnet, item.SaveDirectory, _settings)
                .ConfigureAwait(false);

            item.Torrent = manager;
            item.InfoHash = manager.InfoHashes.V1OrV2?.ToHex() ?? item.InfoHash;

            if (item.Removed)
            {
                await ForgetAsync(manager).ConfigureAwait(false);
                return;
            }

            if (item.UserPaused)
            {
                await manager.PauseAsync().ConfigureAwait(false);
                return;
            }

            await manager.StartAsync().ConfigureAwait(false);

            // A pause pressed while AddAsync was still registering arrives here.
            if (item.UserPaused)
            {
                await manager.PauseAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            if (item.Removed)
            {
                return;
            }

            item.Status = DownloadStatus.Failed;
            item.Error = error.Message;
        }
    }

    /// <summary>Forget the current manager and add the torrent again from its link.</summary>
    public async Task RestartAsync(DownloadItem item)
    {
        if (item.Torrent is { } manager)
        {
            item.Torrent = null;
            await ForgetAsync(manager).ConfigureAwait(false);
        }

        if (!item.Removed)
        {
            await StartAsync(item).ConfigureAwait(false);
        }
    }

    public void Pause(TorrentManager manager) => _ = PauseAsync(manager);

    public void Resume(TorrentManager manager) => _ = ResumeAsync(manager);

    public void Forget(TorrentManager manager) => _ = ForgetAsync(manager);

    public void Stop(TorrentManager manager) => _ = StopAsync(manager);

    /// <summary>Resolve the live DHT bootstrap hosts once, before the first torrent starts.</summary>
    private Task EnsureAsync()
    {
        if (_engine is null || _dht is null)
        {
            return Task.CompletedTask;
        }

        return _dhtSeed ??= SeedAsync(_dht);
    }

    private static async Task SeedAsync(IDhtEngine dht)
    {
        List<ReadOnlyMemory<byte>> nodes = new(8);

        foreach ((string? host, int port) in DhtBootstrap)
        {
            try
            {
                IPAddress[] addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                foreach (IPAddress address in addresses)
                {
                    if (address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    // DHT "compact node" form: 20-byte id, 4-byte IPv4, 2-byte port.
                    byte[] compact = new byte[26];
                    Random.Shared.NextBytes(compact.AsSpan(0, 20));
                    address.GetAddressBytes().CopyTo(compact, 20);
                    BinaryPrimitives.WriteUInt16BigEndian(compact.AsSpan(24, 2), (ushort)port);
                    nodes.Add(compact);
                }
            }
            catch
            {
                // One dead bootstrap host must not stop the rest.
            }
        }

        if (nodes.Count == 0)
        {
            return;
        }

        try
        {
            dht.Add(nodes);
        }
        catch
        {
            // A cached routing table can still be enough on its own.
        }
    }

    private static async Task PauseAsync(TorrentManager manager)
    {
        try
        {
            await manager.PauseAsync().ConfigureAwait(false);
        }
        catch
        {
            // A manager that has already stopped is fine.
        }
    }

    private static async Task ResumeAsync(TorrentManager manager)
    {
        try
        {
            await manager.StartAsync().ConfigureAwait(false);
        }
        catch
        {
            // The tick reports whatever state the manager lands in.
        }
    }

    private async Task ForgetAsync(TorrentManager manager)
    {
        try
        {
            if (manager.State != TorrentState.Stopped)
            {
                await manager.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }

            if (_engine is not null)
            {
                await _engine.RemoveAsync(manager, RemoveMode.KeepAllData).ConfigureAwait(false);
            }
        }
        catch
        {
            // Removing a download must never take the list down with it.
        }
    }

    private static async Task StopAsync(TorrentManager manager)
    {
        try
        {
            if (manager.State != TorrentState.Stopped)
            {
                await manager.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
        }
        catch
        {
            // The data is already on disk; stopping is only about the network.
        }
    }

    public async Task ShutdownAsync()
    {
        if (_engine is null)
        {
            return;
        }

        try
        {
            await _engine.StopAllAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            // Closing the window wins over a tracker that will not answer.
        }

        _engine.Dispose();
    }
}

// ---------------------------------------------------------------------------
// One row's model. The engine and the HTTP job write into it; the frame reads.
// ---------------------------------------------------------------------------

internal enum DownloadKind
{
    Torrent,
    Http,
}

internal enum DownloadStatus
{
    Queued,
    Connecting,
    Metadata,
    Downloading,
    Checking,
    Paused,
    Completed,
    Failed,
}

internal sealed class DownloadItem
{
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(30);

    public required string Id { get; init; }
    public required string Source { get; init; }
    public required string Name { get; set; }
    public required DownloadKind Kind { get; init; }
    public required string SaveDirectory { get; init; }
    public required float[] History { get; init; }
    public required DateTime AddedAt { get; init; }

    public float[] UploadHistory { get; } = new float[60];

    public string SavePath { get; set; } = "";
    public string InfoHash { get; set; } = "";
    public string Tracker { get; set; } = "";
    public string? Error { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? MetadataSince { get; set; }

    public DownloadStatus Status { get; set; }
    public long TotalBytes { get; set; }
    public long DoneBytes { get; set; }
    public long Rate { get; set; }
    public long UploadRate { get; set; }
    public int Peers { get; set; }
    public int Seeds { get; set; }
    public int Available { get; set; }
    public int Connections { get; set; }
    public int FileCount { get; set; }
    public long LastDone { get; set; }

    public bool UserPaused { get; set; }
    public bool Removed { get; set; }

    public TorrentManager? Torrent { get; set; }
    public HttpJob? Http { get; set; }

    public bool IsActive => Status is
        DownloadStatus.Queued or
        DownloadStatus.Connecting or
        DownloadStatus.Metadata or
        DownloadStatus.Downloading or
        DownloadStatus.Checking;

    public double Progress => Status == DownloadStatus.Completed
        ? 1
        : TotalBytes <= 0
            ? 0
            : Math.Clamp(DoneBytes / (double)TotalBytes, 0, 1);

    public TimeSpan MetadataAge => MetadataSince is { } since ? DateTime.Now - since : TimeSpan.Zero;

    public bool MetadataStalled => Status == DownloadStatus.Metadata
        && Peers == 0
        && Seeds == 0
        && MetadataSince is { } since
        && DateTime.Now - since >= MetadataTimeout;

    public static DownloadItem? Restore(SavedItem saved)
    {
        if (saved.Source.Length == 0)
        {
            return null;
        }

        bool completed = saved.Status == "completed"
                        || (saved.Total > 0 && saved.Done >= saved.Total);

        return new()
        {
            Id = saved.Id.Length > 0 ? saved.Id : Guid.NewGuid().ToString("N")[..12],
            Source = saved.Source,
            Name = saved.Name.Length > 0 ? saved.Name : "Download",
            Kind = saved.Kind == "torrent" ? DownloadKind.Torrent : DownloadKind.Http,
            SaveDirectory = saved.Directory,
            SavePath = saved.Path,
            AddedAt = saved.AddedAt == default ? DateTime.Now : saved.AddedAt,
            TotalBytes = saved.Total,
            DoneBytes = completed ? saved.Total : saved.Done,
            InfoHash = saved.InfoHash,
            Tracker = saved.Tracker,
            FileCount = saved.Files,
            CompletedAt = completed ? saved.CompletedAt ?? saved.AddedAt : null,
            Status = completed
                ? DownloadStatus.Completed
                : saved.Status == "failed"
                    ? DownloadStatus.Failed
                    : DownloadStatus.Paused,
            Error = saved.Error.Length > 0 ? saved.Error : null,
            UserPaused = !completed,
            History = new float[60],
        };
    }
}

// ---------------------------------------------------------------------------
// HTTP: probe the size, then fetch several byte ranges at once. Pause keeps
// the completed ranges, so resuming in the same session does not redownload.
// ---------------------------------------------------------------------------

internal sealed class HttpJob : IDisposable
{
    private const int Workers = 8;
    private const long ChunkSize = 4L << 20;
    private const int BufferSize = 64 << 10;

    private static readonly HttpClient Client = CreateClient();

    private readonly string _url;
    private readonly string _directory;
    private readonly ConcurrentQueue<int> _pending = new();

    private CancellationTokenSource _cancel = new();
    private FileStream? _file;
    private SafeFileHandle? _handle;
    private Task? _work;
    private bool[] _done = [];
    private bool _ranges;
    private bool _resumeWanted;
    private bool _disposed;
    private int _chunks;
    private long _doneBytes;
    private string _target = "";
    private string _part = "";

    public HttpJob(string url, string directory)
    {
        _url = url;
        _directory = directory;
        Name = Format.SafeName(Format.FromUrl(url));
        _target = Path.Combine(directory, Name);
    }

    public string Name { get; private set; }

    public long Total { get; private set; }

    public long Done => Interlocked.Read(ref _doneBytes);

    public DownloadStatus Status { get; private set; } = DownloadStatus.Queued;

    public string? Error { get; private set; }

    public string SavePath => _target;

    public int Connections => _ranges ? Math.Min(Workers, Math.Max(1, _chunks)) : 1;

    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        Status = DownloadStatus.Connecting;
        _work = Task.Run(ProbeAsync);
        Watch(_work);
    }

    public void Pause()
    {
        if (Status == DownloadStatus.Completed)
        {
            return;
        }

        Status = DownloadStatus.Paused;
        _cancel.Cancel();
    }

    public void Resume()
    {
        if (_disposed || Status == DownloadStatus.Completed)
        {
            return;
        }

        if (_work is { IsCompleted: false })
        {
            _resumeWanted = true;
            Status = DownloadStatus.Connecting;
            return;
        }

        ResumeNow();
    }

    public void Cancel() => _cancel.Cancel();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancel.Cancel();

        Task? work = _work;
        _ = Task.Run(async () =>
        {
            if (work is not null)
            {
                try
                {
                    await work.ConfigureAwait(false);
                }
                catch
                {
                    // Cancelled work has nothing left to report.
                }
            }

            _file?.Dispose();
            _file = null;
            Format.TryDelete(_part);
        });
    }

    private void ResumeNow()
    {
        if (_disposed)
        {
            return;
        }

        _cancel = new CancellationTokenSource();
        Status = DownloadStatus.Connecting;

        if (_file is not null && _ranges)
        {
            Recount();
            Status = DownloadStatus.Downloading;
            _work = Task.Run(SegmentLoopAsync);
        }
        else
        {
            _work = Task.Run(ProbeAsync);
        }

        Watch(_work);
    }

    private void Watch(Task work)
    {
        _ = work.ContinueWith(_ =>
        {
            if (_resumeWanted && !_disposed)
            {
                _resumeWanted = false;
                ResumeNow();
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task ProbeAsync()
    {
        try
        {
            Status = DownloadStatus.Connecting;

            using HttpRequestMessage request = new(System.Net.Http.HttpMethod.Get, _url);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));

            using HttpResponseMessage response = await Client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, _cancel.Token).ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            string name = Format.FileName(response);
            if (name is { Length: > 0 })
            {
                Name = Format.SafeName(name);
            }

            ContentRangeHeaderValue? range = response.Content.Headers.ContentRange;
            long total = range?.Length ?? response.Content.Headers.ContentLength ?? 0;

            _ranges = response.StatusCode == HttpStatusCode.PartialContent && range?.Length is > 0;

            if (_disposed)
            {
                return;
            }

            if (_ranges && total > 0)
            {
                Open(total);
                await SegmentLoopAsync().ConfigureAwait(false);
            }
            else
            {
                await SingleAsync(response.Content.Headers.ContentLength ?? 0).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            if (Status != DownloadStatus.Completed)
            {
                Status = DownloadStatus.Paused;
            }
        }
        catch (Exception error)
        {
            Fail(error.Message);
        }
    }

    private async Task SingleAsync(long total)
    {
        _ranges = false;
        Total = total;
        Status = DownloadStatus.Downloading;

        Format.TryCreateFolder(_directory, out _);
        _target = Format.UniqueFinal(Path.Combine(_directory, Name));
        _part = _target + ".part";

        try
        {
            using HttpRequestMessage request = new(System.Net.Http.HttpMethod.Get, _url);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));

            using HttpResponseMessage response = await Client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, _cancel.Token).ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            if (Total <= 0)
            {
                Total = response.Content.Headers.ContentLength ?? 0;
            }

            Stream input = await response.Content.ReadAsStreamAsync(_cancel.Token).ConfigureAwait(false);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

            try
            {
                await using FileStream output = new(
                    _part, FileMode.Create, FileAccess.Write, FileShare.Read,
                    BufferSize, FileOptions.Asynchronous);

                while (true)
                {
                    int read = await input.ReadAsync(buffer, _cancel.Token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), _cancel.Token).ConfigureAwait(false);
                    Interlocked.Add(ref _doneBytes, read);
                }

                await output.FlushAsync(_cancel.Token).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                input.Dispose();
            }

            Finish();
        }
        catch (OperationCanceledException)
        {
            Status = DownloadStatus.Paused;
        }
        catch (Exception error)
        {
            Fail(error.Message);
            Format.TryDelete(_part);
        }
    }

    private void Open(long total)
    {
        Total = total;
        Status = DownloadStatus.Downloading;

        Format.TryCreateFolder(_directory, out _);
        _target = Format.UniqueFinal(Path.Combine(_directory, Name));
        _part = _target + ".part";

        _file = new FileStream(
            _part, FileMode.Create, FileAccess.Write, FileShare.Read, 1, FileOptions.RandomAccess);
        _file.SetLength(total);
        _handle = _file.SafeFileHandle;

        _chunks = (int)((total + ChunkSize - 1) / ChunkSize);
        _done = new bool[_chunks];
        _pending.Clear();

        for (int i = 0; i < _chunks; i++)
        {
            _pending.Enqueue(i);
        }
    }

    private async Task SegmentLoopAsync()
    {
        while (true)
        {
            await RunWorkersAsync().ConfigureAwait(false);

            if (_cancel.IsCancellationRequested)
            {
                if (_resumeWanted && !_disposed)
                {
                    _resumeWanted = false;
                    _cancel = new CancellationTokenSource();
                    Recount();
                    Status = DownloadStatus.Downloading;
                    continue;
                }

                Status = DownloadStatus.Paused;
                return;
            }

            break;
        }

        if (_done.Length > 0 && Array.TrueForAll(_done, static done => done))
        {
            Finish();
        }
        else
        {
            Fail(Error ?? "The server stopped sending data.");
        }
    }

    private Task RunWorkersAsync()
    {
        int count = Math.Max(1, Math.Min(Workers, _chunks));
        CancellationToken token = _cancel.Token;
        Task[] workers = new Task[count];

        for (int i = 0; i < count; i++)
        {
            workers[i] = Task.Run(() => WorkerAsync(token), token);
        }

        return Task.WhenAll(workers);
    }

    private async Task WorkerAsync(CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);

        try
        {
            while (!token.IsCancellationRequested && _pending.TryDequeue(out int index))
            {
                if (_done[index])
                {
                    continue;
                }

                long start = index * ChunkSize;
                long end = Math.Min(start + ChunkSize, Total) - 1;
                int attempts = 0;
                bool ok = false;

                while (!ok && !token.IsCancellationRequested)
                {
                    try
                    {
                        using HttpRequestMessage request = new(System.Net.Http.HttpMethod.Get, _url);
                        request.Headers.Range = new RangeHeaderValue(start, end);
                        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));

                        using HttpResponseMessage response = await Client.SendAsync(
                            request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

                        response.EnsureSuccessStatusCode();

                        if (response.StatusCode != HttpStatusCode.PartialContent)
                        {
                            throw new IOException("The server ignored the range request.");
                        }

                        Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                        SafeFileHandle? handle = _handle;

                        try
                        {
                            long offset = start;

                            while (offset <= end)
                            {
                                int want = (int)Math.Min(buffer.Length, end - offset + 1);
                                int read = await stream.ReadAsync(buffer.AsMemory(0, want), token)
                                    .ConfigureAwait(false);

                                if (read <= 0)
                                {
                                    break;
                                }

                                RandomAccess.Write(handle!, buffer.AsSpan(0, read), offset);
                                offset += read;
                                Interlocked.Add(ref _doneBytes, read);
                            }

                            if (offset <= end)
                            {
                                throw new IOException("The connection closed early.");
                            }
                        }
                        finally
                        {
                            stream.Dispose();
                        }

                        _done[index] = true;
                        ok = true;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception error) when (++attempts < 3)
                    {
                        _ = error;
                        await Task.Delay(200 * attempts, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        Error ??= error.Message;
                    }
                }

                if (!ok)
                {
                    if (token.IsCancellationRequested)
                    {
                        _pending.Enqueue(index);
                    }
                    else
                    {
                        Error ??= "A part of the file could not be downloaded.";
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void Recount()
    {
        long done = 0L;

        for (int i = 0; i < _chunks; i++)
        {
            if (_done[i])
            {
                done += Math.Min(ChunkSize, Total - i * ChunkSize);
            }
        }

        Interlocked.Exchange(ref _doneBytes, done);
    }

    private void Finish()
    {
        if (Status == DownloadStatus.Completed)
        {
            return;
        }

        try
        {
            _file?.Dispose();
            _file = null;

            if (File.Exists(_part))
            {
                _target = Format.UniqueFinal(_target);
                File.Move(_part, _target);
            }

            if (Total <= 0)
            {
                Total = Done;
            }

            Interlocked.Exchange(ref _doneBytes, Total);
            Status = DownloadStatus.Completed;
            Error = null;
        }
        catch (Exception error)
        {
            Fail(error.Message);
        }
    }

    private void Fail(string message)
    {
        Error = message;
        Status = DownloadStatus.Failed;
    }

    private static HttpClient CreateClient()
    {
        SocketsHttpHandler handler = new()
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 16,
        };

        HttpClient client = new(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CuiDownload/1.0");
        return client;
    }
}

// ---------------------------------------------------------------------------
// State: a small JSON file beside the cache. Manual reads and writes keep the
// app free of reflection-based serializers under Native AOT.
// ---------------------------------------------------------------------------

internal sealed class SavedState
{
    public string Destination { get; set; } = StateStore.DefaultDestination();

    public List<SavedItem> Items { get; } = [];
}

internal sealed class SavedItem
{
    public string Id = "";
    public string Source = "";
    public string Name = "";
    public string Directory = "";
    public string Path = "";
    public string Kind = "http";
    public string Status = "paused";
    public string InfoHash = "";
    public string Tracker = "";
    public string Error = "";
    public DateTime AddedAt;
    public DateTime? CompletedAt;
    public long Total;
    public long Done;
    public int Files;
}

internal static class StateStore
{
    private static readonly string Folder = StateFolder();

    private static readonly string StatePath = Path.Combine(Folder, "state.json");

    public static string Home => Folder;

    private static string StateFolder()
    {
        if (Environment.GetEnvironmentVariable("CUIDOWNLOAD_HOME") is { Length: > 0 } custom)
        {
            return Format.FullPath(custom) ?? custom;
        }

        if (Environment.GetEnvironmentVariable("CUISHARP_STATE_HOME") is { Length: > 0 } root)
        {
            return Path.Combine(root, "CuiDownload");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuiDownload");
    }

    public static string DefaultDestination()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
        {
            home = Environment.CurrentDirectory;
        }

        return Path.Combine(home, "Downloads");
    }

    public static SavedState Load()
    {
        SavedState state = new();

        try
        {
            if (!File.Exists(StatePath))
            {
                return state;
            }

            using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(StatePath));
            JsonElement root = json.RootElement;

            if (Str(root, "destination") is { Length: > 0 } destination
                && Format.FullPath(destination) is { } full)
            {
                state.Destination = full;
            }

            if (!root.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
            {
                return state;
            }

            foreach (JsonElement element in items.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string source = Str(element, "source");
                if (source.Length == 0)
                {
                    continue;
                }

                SavedItem saved = new()
                {
                    Id = Str(element, "id"),
                    Source = source,
                    Name = Str(element, "name"),
                    Directory = Str(element, "directory"),
                    Path = Str(element, "path"),
                    Kind = Str(element, "kind"),
                    Status = Str(element, "status"),
                    InfoHash = Str(element, "hash"),
                    Tracker = Str(element, "tracker"),
                    Error = Str(element, "error"),
                    AddedAt = Time(element, "added"),
                    CompletedAt = NullableTime(element, "completed"),
                    Total = Number(element, "total"),
                    Done = Number(element, "done"),
                    Files = (int)Number(element, "files"),
                };

                if (saved.Directory.Length == 0)
                {
                    saved.Directory = state.Destination;
                }

                state.Items.Add(saved);
            }
        }
        catch
        {
            // A state file from an older build is worth less than a clean start.
        }

        return state;
    }

    public static void Save(SavedState state, IReadOnlyList<DownloadItem> items)
    {
        try
        {
            Directory.CreateDirectory(Folder);

            using MemoryStream buffer = new();
            using (Utf8JsonWriter json = new(buffer, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteNumber("v", 1);
                json.WriteString("destination", state.Destination);

                json.WriteStartArray("items");
                foreach (DownloadItem item in items)
                {
                    json.WriteStartObject();
                    json.WriteString("id", item.Id);
                    json.WriteString("source", item.Source);
                    json.WriteString("name", item.Name);
                    json.WriteString("directory", item.SaveDirectory);
                    json.WriteString("path", item.SavePath);
                    json.WriteString("kind", item.Kind == DownloadKind.Torrent ? "torrent" : "http");
                    json.WriteString("status", SaveStatus(item));
                    json.WriteString("hash", item.InfoHash);
                    json.WriteString("tracker", item.Tracker);
                    json.WriteString("error", item.Error ?? "");
                    json.WriteString("added", item.AddedAt.ToString("O", CultureInfo.InvariantCulture));
                    if (item.CompletedAt is { } completed)
                    {
                        json.WriteString("completed", completed.ToString("O", CultureInfo.InvariantCulture));
                    }

                    json.WriteNumber("total", item.TotalBytes);
                    json.WriteNumber("done", item.DoneBytes);
                    json.WriteNumber("files", item.FileCount);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            string temporary = StatePath + ".tmp";
            File.WriteAllBytes(temporary, buffer.ToArray());
            File.Move(temporary, StatePath, true);
        }
        catch
        {
            // Losing the state file must never take the downloads down with it.
        }
    }

    private static string SaveStatus(DownloadItem item) => item.Status switch
    {
        DownloadStatus.Completed => "completed",
        DownloadStatus.Failed => "failed",
        DownloadStatus.Paused => "paused",
        _ => "active",
    };

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out long number)
            ? number
            : 0;

    private static DateTime Time(JsonElement element, string name) =>
        DateTime.TryParse(
            Str(element, name), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime time)
            ? time
            : default;

    private static DateTime? NullableTime(JsonElement element, string name) =>
        DateTime.TryParse(
            Str(element, name), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime time)
            ? time
            : null;
}

// ---------------------------------------------------------------------------
// Small helpers: sizes, times, names and the one process launch we need.
// ---------------------------------------------------------------------------

internal static class Format
{
    public static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Items(int count) => $"{Number(count)} {(count == 1 ? "item" : "items")}";

    public static string Files(int count) => $"{Number(count)} {(count == 1 ? "file" : "files")}";

    public static string Downloads(int count) =>
        $"{Number(count)} {(count == 1 ? "download" : "downloads")}";

    public static string Size(long bytes) => bytes switch
    {
        <= 0 => "0 B",
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.##} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.##} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes} B",
    };

    public static string Rate(long bytes) => bytes <= 0 ? "0 B/s" : $"{Size(bytes)}/s";

    public static bool HasSignal(float[] values)
    {
        foreach (float value in values)
        {
            if (value > 0.01f)
            {
                return true;
            }
        }

        return false;
    }

    public static string Eta(DownloadItem item)
    {
        if (item.TotalBytes <= 0 || item.Rate <= 0)
        {
            return "—";
        }

        double seconds = Math.Max(0, item.TotalBytes - item.DoneBytes) / (double)item.Rate;
        if (seconds < 1)
        {
            return "Done";
        }

        if (seconds < 60)
        {
            return $"{seconds:0}s";
        }

        if (seconds < 3600)
        {
            return $"{(int)(seconds / 60)}m {seconds % 60:0}s";
        }

        if (seconds < 86400)
        {
            return $"{(int)(seconds / 3600)}h {(int)(seconds % 3600 / 60)}m";
        }

        return "> 1 day";
    }

    public static string Ago(DateTime time)
    {
        TimeSpan delta = DateTime.Now - time;
        if (delta < TimeSpan.Zero || delta.TotalSeconds < 20)
        {
            return "just now";
        }

        if (delta.TotalMinutes < 1)
        {
            return $"{(int)delta.TotalSeconds}s ago";
        }

        if (delta.TotalHours < 1)
        {
            return $"{(int)delta.TotalMinutes}m ago";
        }

        if (delta.TotalDays < 1)
        {
            return $"{(int)delta.TotalHours}h ago";
        }

        if (delta.TotalDays < 30)
        {
            return $"{(int)delta.TotalDays}d ago";
        }

        return time.ToString("MMM d", CultureInfo.InvariantCulture);
    }

    public static string Leaf(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string leaf = Path.GetFileName(trimmed);
        return leaf.Length > 0 ? leaf : trimmed;
    }

    public static string Clip(string text, int length) =>
        text.Length <= length ? text : text[..(length - 1)] + "…";

    public static string Host(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ? uri.Host : url;

    public static string ShortHash(string hash) =>
        hash.Length <= 16 ? hash : hash[..16] + "…";

    public static string Display(string? name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        string clean = name.ReplaceLineEndings(" ").Trim();
        return clean.Length > 0 ? clean : fallback;
    }

    public static string FromUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ? FromUrl(uri) : "download";

    public static string FromUrl(Uri uri)
    {
        string name = Path.GetFileName(uri.LocalPath);
        if (!string.IsNullOrWhiteSpace(name))
        {
            return SafeName(Uri.UnescapeDataString(name));
        }

        return SafeName(uri.Host + "-download");
    }

    public static string FileName(HttpResponseMessage response)
    {
        ContentDispositionHeaderValue? disposition = response.Content.Headers.ContentDisposition;
        string? name = disposition?.FileNameStar ?? disposition?.FileName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return "";
        }

        name = name.Trim().Trim('"');
        if (name.StartsWith("UTF-8''", StringComparison.OrdinalIgnoreCase))
        {
            name = name[7..];
        }

        return Uri.UnescapeDataString(name);
    }

    public static string SafeName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        char[] buffer = new char[name.Length];

        for (int i = 0; i < name.Length; i++)
        {
            buffer[i] = Array.IndexOf(invalid, name[i]) >= 0 ? '_' : name[i];
        }

        string clean = new string(buffer).Trim().TrimEnd('.');
        if (clean.Length == 0)
        {
            clean = "download";
        }

        if (clean.Length > 120)
        {
            string extension = Path.GetExtension(clean);
            string stem = Path.GetFileNameWithoutExtension(clean);
            int room = Math.Max(1, 120 - extension.Length);
            clean = stem[..Math.Min(stem.Length, room)] + extension;
        }

        return clean;
    }

    public static string UniqueFinal(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        string directory = Path.GetDirectoryName(path) ?? "";
        string stem = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);

        for (int i = 1; i < 10_000; i++)
        {
            string candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return path;
    }

    public static string? FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
    }

    public static bool TryCreateFolder(string path, out string error)
    {
        error = "";

        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch (Exception exception)
        {
            error = "Cannot use that folder: " + exception.Message;
            return false;
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (path.Length > 0 && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // A locked partial file is not worth failing the app over.
        }
    }
}

internal static class Shell
{
    public static void Reveal(string path)
    {
        try
        {
            if (path.Length == 0)
            {
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                RevealOnWindows(path);
                return;
            }

            if (OperatingSystem.IsMacOS())
            {
                if (Directory.Exists(path))
                {
                    Start("open", path);
                }
                else if (File.Exists(path))
                {
                    Start("open", "-R", path);
                }
                else if (Path.GetDirectoryName(path) is { Length: > 0 } parent && Directory.Exists(parent))
                {
                    Start("open", parent);
                }

                return;
            }

            // Linux and the BSDs: xdg-open cannot select a file, so reveal its folder.
            string? folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (folder is { Length: > 0 } && Directory.Exists(folder))
            {
                Start("xdg-open", folder);
            }
        }
        catch
        {
            // The desktop refusing to open a folder is not a download failure.
        }
    }

    private static void RevealOnWindows(string path)
    {
        if (Directory.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }

        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true,
            });
            return;
        }

        if (Path.GetDirectoryName(path) is { Length: > 0 } folder && Directory.Exists(folder))
        {
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
    }

    private static void Start(string program, params string[] arguments)
    {
        ProcessStartInfo info = new(program) { UseShellExecute = false };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        Process.Start(info);
    }
}
