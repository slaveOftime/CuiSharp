// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@1.6.*
#:property PublishAot=true
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property OutputType=WinExe
#:property ApplicationIcon=disk.ico

using System.Diagnostics;
using System.Globalization;
using CuiSharp;
using CuiSharp.Hosting;

// ---------------------------------------------------------------------------
// Disk Usage — a native treemap over the file system: rectangles whose area is
// size, beside the same entries as a ranked list.
//
//   run     dotnet run disk.cs [-- <folder>...]
//   ship    dotnet publish disk.cs -c Release -o .
//   drive   dotnet cui tree|png|session -p disk.cs
//
// STRUCTURE (top to bottom)
//   Entry          Arguments -> Browser -> DiskApp -> CuiApp.Run
//   DiskApp        the window: wide and narrow layouts
//   Browser        where the view is and how it got there
//   HeaderView     title, Back / Up / Rescan / Choose folder, close
//   PathView       the breadcrumb
//   SummaryView    total, items, largest, free space
//   MapPanel       the treemap
//   RankingPanel   the largest items as rows
//   FooterView     what was measured and how long it took
//   UiExtensions   Stat, VLine, SizeRow, FooterTime
//   Format         sizes and counts
//   Palette        treemap colours
//   Location       one folder, or a group of paths
//   DiskScanner    runs the scan and publishes it as it arrives
//   FileTree       reads a folder and measures a tree
//   Arguments      the paths that exist
//   PathText       breadcrumb segments
//
// CRITICAL
//   - A frame is synchronous; the scan runs through Progressive<ScanResult>.
//   - Ui and every scope are ref structs: `using`, never capture, never await.
//   - The folder chooser is the OS's modal dialog; call it only from the click.
//   - The map shows the largest 28 entries; the rest are one "smaller" tile.
//   - A folder that denies access keeps the size it already reported.
// ---------------------------------------------------------------------------

string[] targets = Arguments.Existing(args);

Location start = targets.Length switch
{
    0 => Location.Folder(Environment.CurrentDirectory),
    1 when Directory.Exists(targets[0]) => Location.Folder(targets[0]),
    _ => Location.Group(targets),
};

using DiskScanner scanner = new();
Browser browser = new(scanner, start);
DiskApp app = new(browser, scanner);

return CuiApp.Run(app.Options, app.Draw);

// ---------------------------------------------------------------------------
// The window. Map and list side by side on a wide screen; one scrolling column
// on a narrow one.
// ---------------------------------------------------------------------------

internal sealed class DiskApp(Browser browser, DiskScanner scanner)
{
    private const float WideBreakpoint = 1000f;

    private readonly MapPanel _map = new();
    private bool _started;

    public CuiAppOptions Options { get; } = new()
    {
        Title = "Disk Usage",
        Width = 1360,
        Height = 920,
        Theme = Theme.Dark,
        Accent = Accent.Blue,
        Renderer = Renderer.Software,
        Backdrop = Backdrop.Window,
        CustomTitleBar = true,
    };

    public void Draw(Ui ui)
    {
        if (!_started)
        {
            _started = true;
            browser.Refresh();
        }

        SquareCorners(ui);

        // Folder and file names come from whatever the disk holds: any script, and emoji; the
        // bundled faces are Latin, and a missing glyph draws nothing. Cached after the first call.
        ui.UseSystemFontFallbacks();

        ThemeStyle theme = ui.Style;
        theme[Token.Surface] = new Color(18, 18, 18, 50);

        // Esc closes the window, the way the title bar's button does.
        if (ui.KeyPressed(Key.Escape))
        {
            ui.Window?.RequestClose();
        }

        ScanResult? result = scanner.Current;
        (float width, float height) = ui.ViewportSize();

        if (width >= WideBreakpoint)
        {
            DrawWide(ui, result, width, height);
        }
        else
        {
            DrawNarrow(ui, result, height);
        }
    }

    private static void SquareCorners(Ui ui)
    {
        ThemeStyle theme = ui.Style;
        theme.RadiusPanel = 0;
        theme.RadiusControl = 0;
        theme.RadiusSurface = 0;
    }

    private void DrawWide(Ui ui, ScanResult? result, float width, float height)
    {
        float listWidth = Math.Clamp(width * 0.28f, 320, 420);
        float mapHeight = Math.Max(280, height - 332);

        using (ui.Column(new Box { PadBottom = 8, Height = Size.Fill }))
        {
            HeaderView.Draw(ui, browser, result, wide: true);
            using (ui.Column(new Box { PadX = 8, Gap = 8, Height = Size.Fill }))
            {
                PathView.Draw(ui, browser);
                SummaryView.Draw(ui, result, wide: true);

                using (ui.Row(new Box { Gap = 12, Width = Size.Fill, Height = Size.Fill, Align = Align.Stretch }))
                {
                    _map.Draw(ui, result, browser, wide: true, mapHeight);
                    RankingPanel.Draw(ui, result, browser, Size.Fill, Size.Px(listWidth));
                }

                FooterView.Draw(ui, result, wide: true);
            }
        }
    }

    private void DrawNarrow(Ui ui, ScanResult? result, float height)
    {
        float mapHeight = Math.Clamp(height * 0.40f, 240, 420);

        using (ui.Column(new Box { PadBottom = 8, Gap = 8 }))
        {
            HeaderView.Draw(ui, browser, result, wide: false);
            using (ui.Column(new Box { PadX = 8, Gap = 8 }))
            {
                using (ui.Scroll(new ScrollOpts { Height = Size.Fill, FadeEdges = true }))
                {
                    PathView.Draw(ui, browser);
                    SummaryView.Draw(ui, result, wide: false);
                    _map.Draw(ui, result, browser, wide: false, mapHeight);
                    RankingPanel.Draw(ui, result, browser, Size.Px(440), Size.Fill);
                }
                FooterView.Draw(ui, result, wide: false);
            }
        }
    }
}

// ---------------------------------------------------------------------------
// Where the view is and how it got there.
// ---------------------------------------------------------------------------

internal sealed class Browser
{
    private readonly DiskScanner _scanner;
    private readonly Stack<Location> _history = new();

    public Browser(DiskScanner scanner, Location start)
    {
        _scanner = scanner;
        Current = start;
    }

    public Location Current { get; private set; }
    public bool CanGoBack => _history.Count > 0;

    public void Open(Location location)
    {
        _history.Push(Current);
        Current = location;
        _scanner.Scan(location);
    }

    public void Back()
    {
        if (_history.Count == 0)
        {
            return;
        }

        Current = _history.Pop();
        _scanner.Scan(Current);
    }

    public void Up()
    {
        if (Current.Parent() is { } parent)
        {
            Open(parent);
        }
    }

    public void Refresh() => _scanner.Scan(Current);

    public void OpenPath(string path)
    {
        if (Directory.Exists(path))
        {
            Open(Location.Folder(path));
        }
        else if (File.Exists(path))
        {
            Open(Location.Group([path]));
        }
    }
}

// ---------------------------------------------------------------------------
// Header: what is being measured, and the four things you can do about it.
// ---------------------------------------------------------------------------

internal static class HeaderView
{
    public static void Draw(Ui ui, Browser browser, ScanResult? result, bool wide)
    {
        if (wide)
        {
            using (ui.Row(new Box { PadLeft = 8, Align = Align.Start, Gap = 12, Wrap = true }))
            {
                using (ui.TitleBarDragRegion(new() { Width = Size.Fill }))
                {
                    DrawTitle(ui, browser, result);
                }
                DrawControls(ui, browser, result);
                ui.TitleBarButton(WindowButton.Close);
            }
        }
        else
        {
            using (ui.Row(new() { PadLeft = 8, Align = Align.Start }))
            {
                using (ui.Column(new Box { Gap = 10, Width = Size.Fill }))
                {
                    using (ui.TitleBarDragRegion(new() { Width = Size.Fill }))
                    {
                        DrawTitle(ui, browser, result);
                    }

                    using (ui.Row(new Box { Align = Align.Center, Gap = 8, Wrap = true }))
                    {
                        DrawControls(ui, browser, result);
                    }
                }
                ui.TitleBarButton(WindowButton.Close);
            }
        }
    }

    private static void DrawTitle(Ui ui, Browser browser, ScanResult? result)
    {
        using (ui.Row(new Box { Gap = 10, Align = Align.Center }))
        {
            ui.Text(browser.Current.Title, new TextOpts { Color = Color.Accent, Size = 32, Font = Font.Medium });
            using (ui.Column(new Box { Gap = 2 }))
            {
                ui.Text("DISK USAGE", new TextOpts
                {
                    Font = Font.Medium,
                    Size = 10,
                    Color = Color.Accent,
                });
                ui.Badge(Subtitle(result), new BadgeOpts
                {
                    Tone = Tone.Neutral,
                    Size = ControlSize.Sm,
                });
            }
        }
    }

    private static string Subtitle(ScanResult? result) => result switch
    {
        null => "reading…",
        { Error: { } error } => error,
        { Complete: false } => "scanning…",
        var done => $"{Format.Size(done.Total)} · {Format.Count(done.Count)} items",
    };

    private static void DrawControls(Ui ui, Browser browser, ScanResult? result)
    {
        bool busy = result is { Complete: false };

        if (ui.Button("Back", new ButtonOpts
        {
            Icon = Icons.ArrowLeft,
            Size = ControlSize.Sm,
            Variant = ButtonVariant.Secondary,
            Disabled = !browser.CanGoBack,
        }))
        {
            browser.Back();
        }

        if (ui.Button("Up", new ButtonOpts
        {
            Icon = Icons.ArrowUp,
            Size = ControlSize.Sm,
            Variant = ButtonVariant.Secondary,
            Disabled = browser.Current.IsGroup,
        }))
        {
            browser.Up();
        }

        if (ui.Button("Rescan", new ButtonOpts
        {
            Icon = Icons.RefreshCw,
            Size = ControlSize.Sm,
            Variant = busy ? ButtonVariant.Secondary : ButtonVariant.Default,
            Loading = busy,
        }))
        {
            browser.Refresh();
        }

        if (ui.Button("Choose folder", new ButtonOpts
        {
            Icon = Icons.FolderOpen,
            Size = ControlSize.Sm,
            Variant = ButtonVariant.Secondary,
        }))
        {
            ChooseFolder(ui, browser);
        }
    }

    /// <summary>
    /// The OS folder chooser. Modal and blocking, so it runs on the button's click and nowhere
    /// else; a headless surface has no window and nothing to show.
    /// </summary>
    private static void ChooseFolder(Ui ui, Browser browser)
    {
        if (ui.Window is not { } window)
        {
            return;
        }

        FilePickResult pick = window.PickFile(new FileDialogOpts
        {
            Kind = FileDialogKind.Folder,
            Title = "Choose a folder",
        });

        if (pick.Picked)
        {
            browser.OpenPath(pick.Path);
        }
        else if (pick.Error is { } error)
        {
            ui.Toast("Could not open the folder chooser", new ToastOpts
            {
                Description = error,
                Tone = Tone.Warning,
            });
        }
    }
}

// ---------------------------------------------------------------------------
// Breadcrumb. Click a segment to go there, or type a path (Ctrl+L).
// ---------------------------------------------------------------------------

internal static class PathView
{
    public static void Draw(Ui ui, Browser browser)
    {
        Location location = browser.Current;

        if (location.IsGroup)
        {
            ui.Muted("Grouped: " + string.Join(" · ", location.Paths));
            return;
        }

        (string[]? labels, string[]? paths) = PathText.Segments(location.Paths[0]);

        PathBarResult bar = ui.PathBar("path", labels, new PathBarOpts
        {
            Size = ControlSize.Sm,
            Icon = Icons.Folder,
            Placeholder = "Type a path",
        });

        if (bar.Clicked >= 0 && bar.Clicked < paths.Length)
        {
            browser.Open(Location.Folder(paths[bar.Clicked]));
        }
        else if (bar.Submitted is { Length: > 0 } typed)
        {
            browser.OpenPath(typed);
        }
    }
}

// ---------------------------------------------------------------------------
// Summary: the four numbers worth knowing before you look at the map.
// ---------------------------------------------------------------------------

internal static class SummaryView
{
    public static void Draw(Ui ui, ScanResult? result, bool wide)
    {
        if (result is null)
        {
            return;
        }

        if (wide)
        {
            DrawRow(ui, result);
        }
        else
        {
            DrawGrid(ui, result);
        }
    }

    private static void DrawRow(Ui ui, ScanResult result)
    {
        using (ui.Card(new Card { PadY = 12, PadX = 0.1f, Dir = Dir.Row, Gap = 0 }))
        {
            ui.Stat("Total size", Format.Size(result.Total), StatusDetail(result));
            ui.VLine();
            ui.Stat("Items", Format.Count(result.Count), Breakdown(result));
            ui.VLine();
            ui.Stat("Largest", LargestValue(result), LargestDetail(result));
            ui.VLine();
            ui.Stat("Free space", FreeValue(result), FreeDetail(result));
        }
    }

    private static void DrawGrid(Ui ui, ScanResult result)
    {
        using (ui.Box(new Box { Dir = Dir.Grid, Columns = 2, MinColumnWidth = 190, Gap = 10 }))
        {
            ui.StatCard("Total size", Format.Size(result.Total), StatusDetail(result));
            ui.StatCard("Items", Format.Count(result.Count), Breakdown(result));
            ui.StatCard("Largest", LargestValue(result), LargestDetail(result));
            ui.StatCard("Free space", FreeValue(result), FreeDetail(result));
        }
    }

    private static string StatusDetail(ScanResult result) => result switch
    {
        { Error: { } error } => error,
        { Complete: false } => "scanning…",
        var done => $"scanned in {done.Elapsed.TotalSeconds:0.0} s",
    };

    private static string Breakdown(ScanResult result) =>
        $"{Format.Count(result.Files)} files · {Format.Count(result.Folders)} folders";

    private static string LargestValue(ScanResult result) =>
        result.Entries.Length == 0 ? "—" : Format.Size(result.Entries[0].Size);

    private static string LargestDetail(ScanResult result) =>
        result.Entries.Length == 0 ? "nothing measured yet" : result.Entries[0].Name;

    private static string FreeValue(ScanResult result) =>
        Volume(result) is { } volume ? Format.Size(volume.Available) : "—";

    private static string FreeDetail(ScanResult result) =>
        Volume(result) is { } volume
            ? $"{Format.Size(volume.Total)} on the volume"
            : "not a single folder";

    private static VolumeInfo? Volume(ScanResult result)
    {
        if (result.Location.IsGroup)
        {
            return null;
        }

        try
        {
            DriveInfo drive = new(Path.GetPathRoot(result.Location.Paths[0]) ?? "");
            return drive.IsReady ? new(drive.AvailableFreeSpace, drive.TotalSize) : null;
        }
        catch
        {
            return null;
        }
    }
}

internal readonly record struct VolumeInfo(long Available, long Total);

// ---------------------------------------------------------------------------
// Map: rectangles whose area is size. Click a folder to go in.
// ---------------------------------------------------------------------------

internal sealed class MapPanel
{
    private VizItem[] _items = [];
    private string _format = "%.0f bytes";

    public void Draw(Ui ui, ScanResult? result, Browser browser, bool wide, float height)
    {
        using (ui.Card(new Card
        {
            Width = wide ? Size.Fill : Size.Fit,
            Height = wide ? Size.Fill : Size.Fit,
            Pad = 12,
            Gap = 12,
            Dir = Dir.Column,
        }))
        {
            DrawHeading(ui, result);

            if (result is null)
            {
                DrawLoading(ui, height);
                return;
            }

            if (result.Entries.Length == 0 || result.Total <= 0)
            {
                DrawEmpty(ui, result, height);
                return;
            }

            Fill(result);

            int clicked = ui.Treemap("map", _items, new TreemapOpts { Height = height, Format = _format });
            if (clicked >= 0 && clicked < result.Entries.Length)
            {
                DiskEntry entry = result.Entries[clicked];
                if (entry.IsDirectory)
                {
                    browser.Open(Location.Folder(entry.Path));
                }
            }

            DrawCaption(ui, result, wide);
        }
    }

    private static void DrawHeading(Ui ui, ScanResult? result)
    {
        using (ui.Row(new Box { Align = Align.Center, Gap = 10, Wrap = true }))
        {
            using (ui.Column(new Box { Gap = 3 }))
            {
                ui.Text("Treemap", new TextOpts { Font = Font.Medium, Size = 15 });
                ui.Muted("Area is size · click a folder to open it");
            }

            ui.Spacer();

            ui.Badge(result is null ? "—" : Format.Size(result.Total), new BadgeOpts
            {
                Tone = Tone.Neutral,
                Size = ControlSize.Sm,
            });
        }
    }

    private static void DrawLoading(Ui ui, float height)
    {
        using (ui.Row(new Box { Height = height, Align = Align.Center, Justify = Justify.Center, Gap = 10 }))
        {
            ui.Spinner(18);
            ui.Muted("Reading the folder...");
        }
    }

    private static void DrawEmpty(Ui ui, ScanResult result, float height)
    {
        using (ui.Box(new Box { Height = height, Align = Align.Center, Justify = Justify.Center }))
        {
            ui.EmptyState(result.Error is null ? "Nothing to measure" : "Cannot read this folder", new EmptyOpts
            {
                Description = result.Error
                    ?? (result.Complete ? "The folder is empty." : "Sizes are still arriving."),
                Icon = Icons.Folder,
            });
        }
    }

    private void Fill(ScanResult result)
    {
        long largest = Math.Max(result.Entries[0].Size, result.OtherBytes);
        (float divisor, string? format) = UnitFor(largest);
        _format = format;

        int count = result.Entries.Length + (result.OtherCount > 0 ? 1 : 0);
        if (_items.Length != count)
        {
            _items = new VizItem[count];
        }

        for (int i = 0; i < result.Entries.Length; i++)
        {
            DiskEntry entry = result.Entries[i];
            _items[i] = new VizItem(Label(entry), entry.Size / divisor, Palette.ColorOf(i, entry.IsDirectory));
        }

        if (result.OtherCount > 0)
        {
            _items[^1] = new VizItem(
                $"{Format.Count(result.OtherCount)} smaller items",
                result.OtherBytes / divisor,
                Palette.Other);
        }
    }

    private static string Label(DiskEntry entry) => entry switch
    {
        { IsDirectory: true, Files: > 0 } => $"{entry.Name} · {Format.Count(entry.Files)} files",
        { IsDirectory: true } => entry.Name,
        _ => $"{entry.Name} · File",
    };

    private static (float Divisor, string Format) UnitFor(long bytes) => bytes switch
    {
        >= 1L << 40 => ((float)(1L << 40), "%.4g TB"),
        >= 1L << 30 => ((float)(1L << 30), "%.4g GB"),
        >= 1L << 20 => ((float)(1L << 20), "%.4g MB"),
        >= 1L << 10 => ((float)(1L << 10), "%.4g KB"),
        _ => (1f, "%.0f bytes"),
    };

    private static void DrawCaption(Ui ui, ScanResult result, bool wide)
    {
        string left = $"{Format.Count(result.Count)} items · {Format.Size(result.Total)}";
        string right = result.Complete ? "scan complete" : "sizes still arriving";

        if (wide)
        {
            using (ui.Row(new Box { Align = Align.Center, Gap = 10 }))
            {
                ui.Muted(left + " · hover to inspect");
                ui.Spacer();
                ui.Muted(right);
            }
        }
        else
        {
            using (ui.Column(new Box { Gap = 2 }))
            {
                ui.Muted(left);
                ui.Muted(right);
            }
        }
    }
}

// ---------------------------------------------------------------------------
// Ranking: the same entries as a table, largest first.
// ---------------------------------------------------------------------------

internal static class RankingPanel
{
    public static void Draw(Ui ui, ScanResult? result, Browser browser, Size height, Size width)
    {
        using (ui.Card(new Card
        {
            Width = width,
            Height = height,
            Pad = 12,
            Dir = Dir.Column,
        }))
        {
            using (ui.Column(new Box { Gap = 2 }))
            {
                ui.Text("Largest items", new TextOpts { Font = Font.Medium, Size = 15 });
                ui.Muted("Click a folder to open it");
            }

            ui.Separator();

            if (result is null || result.Entries.Length == 0)
            {
                DrawEmpty(ui, result);
                return;
            }

            using (ui.Scroll(new ScrollOpts { Height = Size.Fill, Width = Size.Fill, Pad = 0, Gap = 0 }))
            using (ui.Column(new Box { Gap = 4, Width = Size.Fill }))
            {
                for (int i = 0; i < result.Entries.Length; i++)
                {
                    DiskEntry entry = result.Entries[i];
                    float share = result.Total > 0 ? entry.Size * 100f / result.Total : 0;

                    if (ui.SizeRow(i + 1, entry, Palette.ColorOf(i, entry.IsDirectory), share) && entry.IsDirectory)
                    {
                        browser.Open(Location.Folder(entry.Path));
                    }
                }
            }
        }
    }

    private static void DrawEmpty(Ui ui, ScanResult? result)
    {
        using (ui.Box(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
        {
            ui.EmptyState(result is null ? "Reading the folder" : "No entries", new EmptyOpts
            {
                Description = result is null ? "The scan has not started yet." : "Nothing to list here.",
            });
        }
    }
}

// ---------------------------------------------------------------------------
// Footer: what was measured, and how long it took.
// ---------------------------------------------------------------------------

internal static class FooterView
{
    public static void Draw(Ui ui, ScanResult? result, bool wide)
    {
        string left = result is null ? "" : Describe(result.Location);
        string right = result switch
        {
            null => "",
            { Error: { } error } => error,
            { Complete: false } => "scanning…",
            var done => $"scanned in {done.Elapsed.TotalSeconds:0.0} s",
        };

        if (wide)
        {
            using (ui.Row(new Box { Align = Align.Center, Gap = 10 }))
            {
                ui.Muted(left);
                ui.Spacer();
                if (right.Length > 0)
                {
                    ui.FooterTime(right);
                }
            }
        }
        else
        {
            using (ui.Column(new Box { Gap = 3 }))
            {
                ui.Muted(left);
                if (right.Length > 0)
                {
                    ui.FooterTime(right);
                }
            }
        }
    }

    private static string Describe(Location location) =>
        location.IsGroup
            ? $"{location.Paths.Length} paths grouped"
            : location.Paths[0];
}

// ---------------------------------------------------------------------------
// The pieces the sections share.
// ---------------------------------------------------------------------------

internal static class UiExtensions
{
    public static void Stat(this Ui ui, string label, string value, string detail)
    {
        using (ui.Column(new Box { Width = Size.Fill, PadX = 14, Gap = 2 }))
        {
            ui.StatText(label, value, detail);
        }
    }

    public static void StatCard(this Ui ui, string label, string value, string detail)
    {
        using (ui.Card(new Card { MinWidth = 190, PadX = 14, PadY = 10 }))
        using (ui.Column(new Box { Gap = 2 }))
        {
            ui.StatText(label, value, detail);
        }
    }

    public static void VLine(this Ui ui)
    {
        using (ui.Box(new Box
        {
            Width = Size.Px(1),
            Height = Size.Px(42),
            Bg = Color.Border,
        }))
        { }
    }

    public static void FooterTime(this Ui ui, string text)
    {
        ui.Text(text, new TextOpts
        {
            Size = 11,
            Tabular = true,
            Color = Color.TextMuted,
        });
    }

    public static bool SizeRow(this Ui ui, int rank, DiskEntry entry, Color color, float share)
    {
        using (ui.Card(new Card
        {
            Id = "row:" + entry.Path,
            Hoverable = true,
            Width = Size.Fill,
            PadX = 10,
            PadY = 5,
            Dir = Dir.Row,
            Gap = 9,
            Align = Align.Center,
        }, out bool clicked))
        {
            ui.Text(rank.ToString(CultureInfo.InvariantCulture), new TextOpts
            {
                Size = 11,
                Tabular = true,
                Align = TextAlign.Right,
                Color = Color.TextMuted,
                Width = Size.Px(18),
            });

            using (ui.Box(new Box
            {
                Width = Size.Px(8),
                Height = Size.Px(8),
                Radius = 4,
                Bg = color,
            }))
            { }

            using (ui.Column(new Box { Width = Size.Fill, MinWidth = 0, Gap = 1 }))
            {
                ui.Text(entry.Name, new TextOpts
                {
                    Font = Font.Medium,
                    Size = 13,
                    NoWrap = true,
                    Color = Color.Foreground,
                });

                ui.Text(Detail(entry), new TextOpts
                {
                    Size = 11,
                    NoWrap = true,
                    Color = Color.TextSecondary,
                });
            }

            using (ui.Column(new Box { Width = Size.Px(84), Gap = 1, Align = Align.End }))
            {
                ui.Text(Format.Size(entry.Size), new TextOpts
                {
                    Size = 13,
                    Font = Font.Medium,
                    Tabular = true,
                    Align = TextAlign.Right,
                    Color = Color.Foreground,
                });

                ui.Text(share.ToString("0.0", CultureInfo.InvariantCulture) + "%", new TextOpts
                {
                    Size = 11,
                    Tabular = true,
                    Align = TextAlign.Right,
                    Color = Color.TextMuted,
                });
            }

            return clicked;
        }
    }

    private static string Detail(DiskEntry entry) => entry.IsDirectory
        ? $"Folder · {Format.Count(entry.Files)} files"
        : "File";

    private static void StatText(this Ui ui, string label, string value, string detail)
    {
        ui.Text(label, new TextOpts { Size = 11, Color = Color.TextMuted });

        ui.Text(value, new TextOpts
        {
            Font = Font.Medium,
            Size = 21,
            Tabular = true,
        });

        ui.Text(detail, new TextOpts { Size = 11, Color = Color.TextSecondary, NoWrap = true });
    }
}

// ---------------------------------------------------------------------------
// Numbers and colours.
// ---------------------------------------------------------------------------

internal static class Format
{
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.##} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.##} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0.#} KB",
        1 => "1 byte",
        _ => $"{bytes} bytes",
    };

    public static string Count(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
}

internal static class Palette
{
    public static readonly Color Other = Color.Oklch(0.58f, 0.02f, 250f);

    /// <summary>Folders a shade brighter than files, so the two read apart in one map.</summary>
    public static Color ColorOf(int index, bool folder)
    {
        float hue = (22f + index * 137.50776f) % 360f;
        return folder
            ? Color.Oklch(0.74f, 0.16f, hue)
            : Color.Oklch(0.62f, 0.10f, hue);
    }
}

// ---------------------------------------------------------------------------
// Model.
// ---------------------------------------------------------------------------

/// <summary>One folder, or a group of paths shown as if they were one folder.</summary>
internal sealed class Location
{
    public required string Title { get; init; }
    public required string[] Paths { get; init; }
    public required bool IsGroup { get; init; }

    public static Location Folder(string path)
    {
        string full = Path.GetFullPath(path);
        string name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        return new()
        {
            Title = name.Length > 0 ? name : full,
            Paths = [full],
            IsGroup = false,
        };
    }

    public static Location Group(IReadOnlyList<string> paths) => new()
    {
        Title = paths.Count == 1 ? Path.GetFileName(paths[0]) : $"{paths.Count} selected items",
        Paths = [.. paths],
        IsGroup = true,
    };

    public Location? Parent()
    {
        if (IsGroup)
        {
            return null;
        }

        DirectoryInfo? parent = Directory.GetParent(Paths[0]);
        return parent is null ? null : Folder(parent.FullName);
    }
}

internal sealed class DiskEntry
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required bool IsDirectory { get; init; }

    // Written by the scan threads while the UI reads them. A long write is
    // atomic on the 64-bit targets this app publishes for.
    public long Size;
    public int Files;
    public int Folders;
}

/// <summary>An immutable view of the scan at one moment; replaced, never mutated.</summary>
internal sealed class ScanResult
{
    public required Location Location { get; init; }
    public DiskEntry[] Entries { get; init; } = [];
    public long Total { get; init; }
    public long OtherBytes { get; init; }
    public int OtherCount { get; init; }
    public int Files { get; init; }
    public int Folders { get; init; }
    public bool Complete { get; init; }
    public TimeSpan Elapsed { get; init; }
    public string? Error { get; init; }

    public int Count => Entries.Length + OtherCount;
}

internal readonly record struct Measurement(long Size, int Files, int Folders);

// ---------------------------------------------------------------------------
// The scan: children first, then their sizes in parallel, published as they
// arrive so the map grows while the disk is still being read.
// ---------------------------------------------------------------------------

internal sealed class DiskScanner : IDisposable
{
    private const int MapEntries = 28;

    private static readonly long PublishEvery = Stopwatch.Frequency / 6;

    // Five frames a second while sizes are still arriving is enough for the map; a completion
    // always draws its final frame before the window sleeps. The name is what `dotnet cui ops`
    // prints for this operation.
    private readonly Progressive<ScanResult> _scan = new() { FrameRate = 5, Name = "scan" };

    private long _publishedAt;

    public ScanResult? Current => _scan.Latest;

    public void Dispose() => _scan.Dispose();

    public void Scan(Location location) =>
        _scan.Restart(
            (token, publish) =>
            {
                Run(location, token, publish);
                return Task.CompletedTask;
            },
            initial: new ScanResult { Location = location });

    private void Run(Location location, CancellationToken token, Action<ScanResult> publish)
    {
        Stopwatch clock = Stopwatch.StartNew();
        List<DiskEntry> entries = new(256);

        Interlocked.Exchange(ref _publishedAt, 0);

        try
        {
            foreach (string path in location.Paths)
            {
                token.ThrowIfCancellationRequested();

                if (Directory.Exists(path))
                {
                    entries.AddRange(FileTree.Children(path));
                }
                else if (File.Exists(path))
                {
                    entries.Add(FileTree.ReadFile(new(path)));
                }
            }

            Publish(location, entries, clock.Elapsed, complete: false, error: null, publish);

            ParallelOptions options = new()
            {
                MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount),
                CancellationToken = token,
            };

            Parallel.ForEach(entries.Where(static entry => entry.IsDirectory), options, entry =>
            {
                Measurement measured = FileTree.Measure(entry.Path, token);
                entry.Size = measured.Size;
                entry.Files = measured.Files;
                entry.Folders = measured.Folders;

                PublishThrottled(location, entries, clock.Elapsed, publish);
            });

            Publish(location, entries, clock.Elapsed, complete: true, error: null, publish);
        }
        catch (OperationCanceledException)
        {
            // Navigated away; the new scan owns the window.
        }
        catch (Exception error)
        {
            Publish(location, entries, clock.Elapsed, complete: true, error: error.Message, publish);
        }
    }


    private void PublishThrottled(Location location, List<DiskEntry> entries, TimeSpan elapsed, Action<ScanResult> publish)
    {
        long now = Stopwatch.GetTimestamp();
        long last = Volatile.Read(ref _publishedAt);

        if (now - last < PublishEvery)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _publishedAt, now, last) != last)
        {
            return;
        }

        Publish(location, entries, elapsed, complete: false, error: null, publish);
    }

    private static void Publish(
        Location location,
        List<DiskEntry> entries,
        TimeSpan elapsed,
        bool complete,
        string? error,
        Action<ScanResult> publish)
    {
        DiskEntry[] sorted = entries.ToArray();
        Array.Sort(sorted, static (a, b) => b.Size.CompareTo(a.Size));

        long total = 0L;
        int files = 0;
        int folders = 0;

        foreach (DiskEntry entry in sorted)
        {
            total += entry.Size;

            if (entry.IsDirectory)
            {
                folders += entry.Folders + 1;
            }
            else
            {
                files += entry.Files;
            }
        }

        int shown = Math.Min(sorted.Length, MapEntries);
        long otherBytes = 0L;

        for (int i = shown; i < sorted.Length; i++)
        {
            otherBytes += sorted[i].Size;
        }

        publish(new ScanResult
        {
            Location = location,
            Entries = sorted[..shown],
            Total = total,
            OtherBytes = otherBytes,
            OtherCount = sorted.Length - shown,
            Files = files,
            Folders = folders,
            Complete = complete,
            Elapsed = elapsed,
            Error = error,
        });
    }
}

// ---------------------------------------------------------------------------
// FileTree: read a folder's children and measure a tree.
// ---------------------------------------------------------------------------

/// <summary>
/// Reads a folder's children and measures a tree. Every call tolerates a folder that vanished or
/// denies access, so one locked branch cannot fail the scan that is walking the rest.
/// </summary>
internal static class FileTree
{
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        RecurseSubdirectories = false,
    };

    public static List<DiskEntry> Children(string folder)
    {
        List<DiskEntry> children = new();

        foreach (FileSystemInfo info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Options))
        {
            if (info is FileInfo file)
            {
                children.Add(ReadFile(file));
            }
            else if (info is DirectoryInfo directory)
            {
                children.Add(ReadDirectory(directory));
            }
        }

        return children;
    }

    public static DiskEntry ReadFile(FileInfo file) => new()
    {
        Name = file.Name,
        Path = file.FullName,
        IsDirectory = false,
        Size = Length(file),
        Files = 1,
    };

    private static DiskEntry ReadDirectory(DirectoryInfo directory) => new()
    {
        Name = directory.Name,
        Path = directory.FullName,
        IsDirectory = true,
    };

    public static Measurement Measure(string folder, CancellationToken token)
    {
        long size = 0L;
        int files = 0;
        int folders = 0;

        try
        {
            foreach (FileSystemInfo info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Options))
            {
                token.ThrowIfCancellationRequested();

                if (info is FileInfo file)
                {
                    size += Length(file);
                    files++;
                }
                else if (info is DirectoryInfo directory)
                {
                    Measurement inner = Measure(directory.FullName, token);
                    size += inner.Size;
                    files += inner.Files;
                    folders += inner.Folders + 1;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // A folder that vanished or denies access keeps what it had.
        }

        return new(size, files, folders);
    }

    private static long Length(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch
        {
            return 0;
        }
    }
}

// ---------------------------------------------------------------------------
// Arguments and paths.
// ---------------------------------------------------------------------------

internal static class Arguments
{
    /// <summary>The paths that exist, made absolute and de-duplicated.</summary>
    public static string[] Existing(string[] args)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> paths = new(args.Length);

        foreach (string argument in args)
        {
            if (AbsolutePath(argument) is not { } full)
            {
                continue;
            }

            if (!Directory.Exists(full) && !File.Exists(full))
            {
                continue;
            }

            if (seen.Add(full))
            {
                paths.Add(full);
            }
        }

        return [.. paths];
    }

    private static string? AbsolutePath(string argument)
    {
        try
        {
            return Path.GetFullPath(argument);
        }
        catch
        {
            return null;
        }
    }
}

internal static class PathText
{
    /// <summary>One label and one full path per segment, so a click can jump to it.</summary>
    public static (string[] Labels, string[] Paths) Segments(string path)
    {
        string normal = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        string root = Path.GetPathRoot(normal) ?? normal;

        List<string> labels = new()
        { Trim(root) };
        List<string> paths = new()
        { root };

        string current = root;

        foreach (string part in normal[root.Length..].Split(
                     Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            labels.Add(part);
            paths.Add(current);
        }

        return ([.. labels], [.. paths]);
    }

    private static string Trim(string root)
    {
        string trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length > 0 ? trimmed : root;
    }
}
