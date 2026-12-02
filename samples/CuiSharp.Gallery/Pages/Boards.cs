// Page 33 of 33: a freeform board whose tiles, rectangles and lines belong to the app. The board
// moves and resizes them in place, joins them from their handles and reports every one of those
// back, so BoardModel is the whole of the state and BoardDrawing is the whole of the frame code.
// Part of the CuiSharp.Gallery sample: Boards
using CuiSharp;

namespace CuiSharp.Gallery;

/// <summary>What a board page owns: the tiles, their rectangles and the lines between them.</summary>
internal sealed class BoardModel
{
    internal sealed class Tile
    {
        public int Id;
        public RectF Rect;
        public string Title = "";
        public string Detail = "";
        public Tone Tone;
        public bool Locked;
    }

    internal sealed class Edge
    {
        public int Id;
        public int From;
        public int To;
        public string Label = "";
        public bool Dashed;
    }

    private readonly Tile[] _tiles = new Tile[16];
    private readonly Edge[] _edges = new Edge[16];
    private int _nextTile = 1;
    private int _nextEdge = 1;

    /// <summary>How many tiles the board holds, in drawing order.</summary>
    public int TileCount { get; private set; }

    /// <summary>How many lines the board holds, in drawing order.</summary>
    public int EdgeCount { get; private set; }

    /// <summary>The line the user last had selected; the app only reads it back for its own styling.</summary>
    public int SelectedEdge { get; private set; }

    /// <summary>The tile a double click or Enter asked for, until the page consumes it.</summary>
    public int RenameRequest { get; set; } = -1;

    /// <summary>What the last frame reported, for the line of text above the board.</summary>
    public string Note { get; private set; } = "";

    public Tile this[int index] => _tiles[index];

    public Edge EdgeAt(int index) => _edges[index];

    public Tile? TileById(int id)
    {
        for (int i = 0; i < TileCount; i++)
        {
            if (_tiles[i].Id == id)
            {
                return _tiles[i];
            }
        }

        return null;
    }

    public Edge? EdgeById(int id)
    {
        for (int i = 0; i < EdgeCount; i++)
        {
            if (_edges[i].Id == id)
            {
                return _edges[i];
            }
        }

        return null;
    }

    /// <summary>The line between two tiles, in either direction: CUI never reports a second one.</summary>
    public Edge? EdgeBetween(int from, int to)
    {
        for (int i = 0; i < EdgeCount; i++)
        {
            if ((_edges[i].From == from && _edges[i].To == to) || (_edges[i].From == to && _edges[i].To == from))
            {
                return _edges[i];
            }
        }

        return null;
    }

    public int Add(float x, float y, string title, string detail = "", Tone tone = Tone.Neutral)
    {
        Tile tile = new()
        {
            Id = _nextTile++,
            Rect = new RectF(x, y, 190, 104),
            Title = title,
            Detail = detail,
            Tone = tone,
        };

        if (TileCount < _tiles.Length)
        {
            _tiles[TileCount++] = tile;
        }

        return tile.Id;
    }

    /// <summary>Deletes a tile and the lines that touched it, which is what the board does natively.</summary>
    public void Remove(int tileId)
    {
        for (int i = 0; i < TileCount; i++)
        {
            if (_tiles[i].Id != tileId)
            {
                continue;
            }

            for (int j = i; j < TileCount - 1; j++)
            {
                _tiles[j] = _tiles[j + 1];
            }

            _tiles[--TileCount] = null!;
            break;
        }

        for (int i = EdgeCount - 1; i >= 0; i--)
        {
            if (_edges[i].From == tileId || _edges[i].To == tileId)
            {
                RemoveEdge(_edges[i].Id);
            }
        }
    }

    public void Duplicate(int tileId)
    {
        if (TileById(tileId) is not { } tile)
        {
            return;
        }

        int copy = Add(tile.Rect.X + 24, tile.Rect.Y + 24, tile.Title, tile.Detail, tile.Tone);
        Join(tileId, copy);
        Note = "the menu copied a tile and joined the copy to the original";
    }

    public void Join(int from, int to)
    {
        if (from == to || EdgeCount == _edges.Length || EdgeBetween(from, to) is not null)
        {
            return;
        }

        _edges[EdgeCount++] = new Edge { Id = _nextEdge++, From = from, To = to };
    }

    public void RemoveEdge(int edgeId)
    {
        for (int i = 0; i < EdgeCount; i++)
        {
            if (_edges[i].Id != edgeId)
            {
                continue;
            }

            for (int j = i; j < EdgeCount - 1; j++)
            {
                _edges[j] = _edges[j + 1];
            }

            _edges[--EdgeCount] = null!;
            return;
        }
    }

    public void Reverse(int edgeId)
    {
        if (EdgeById(edgeId) is not { } edge)
        {
            return;
        }

        (edge.From, edge.To) = (edge.To, edge.From);
        Note = "the line now runs the other way";
    }

    public void SetSelectedEdge(int edgeId) => SelectedEdge = edgeId;

    public void SetNote(string note) => Note = note;

    /// <summary>
    /// Reads what the board reported, right after it opens: CUI weighs a press against the frame it
    /// happened in and answers in the next one, so these are one-shot reports, never flags.
    /// </summary>
    public void ReadReports(Ui ui)
    {
        while (ui.BoardItemDeleted(out int deleted))
        {
            Remove(deleted);
            Note = "a tile was deleted, and the lines that touched it went with it";
        }

        while (ui.BoardLinkRemoved(out int removed))
        {
            RemoveEdge(removed);
            Note = "a line was removed";
        }

        while (ui.BoardLinkCreated(out int from, out int to))
        {
            Join(from, to);
            Note = "two tiles were joined from a handle";
        }

        while (ui.BoardLinkDropped(out int from, out float x, out float y))
        {
            int added = Add(x, y, "From a line");
            Join(from, added);
            Note = "a line dropped on the canvas made the tile it joins";
        }

        while (ui.BoardActivated(out int activated, out _, out _))
        {
            if (activated >= 0)
            {
                RenameRequest = activated;
                Note = "a double click or Enter on a tile asks the page to rename it";
            }
            else
            {
                Note = "a double click on the canvas is where the menu's Add tile here puts one";
            }
        }

        while (ui.BoardLabelChanged(out int relabelled))
        {
            Note = $"line {relabelled} now reads «{EdgeById(relabelled)?.Label}»";
        }
    }
}

/// <summary>The frame code for one board: the board, its tiles, its lines and its context menu.</summary>
internal static class BoardDrawing
{
    /// <summary>Draws the board and everything in it, and reads what it reported.</summary>
    public static void Draw(Ui ui, BoardModel model, ref NodeView view)
    {
        using (OpenScope board = ui.Board("project", ref view, new BoardOpts
        {
            Height = Size.Px(420),
            Snap = 8,
            Minimap = true,
            DragSelects = true,
            MinZoom = 0.4f,
            MaxZoom = 2f,
        }))
        {
            if (!board)
            {
                return;
            }

            model.ReadReports(ui);
            for (int i = 0; i < model.TileCount; i++)
            {
                DrawTile(ui, model[i]);
            }

            for (int i = 0; i < model.EdgeCount; i++)
            {
                DrawEdge(ui, model, model.EdgeAt(i));
            }
        }
    }

    /// <summary>This page's context menu itself: right click, or Shift+F10 on the selected tile.</summary>
    public static void Menu(Ui ui, BoardModel model, ref NodeView view)
    {
        BoardTarget target = default;
        using (OpenScope menu = ui.BoardMenu("project", ref target))
        {
            if (!menu)
            {
                return;
            }

            if (target.Item >= 0)
            {
                BoardModel.Tile? tile = model.TileById(target.Item);
                ui.MenuLabel(tile?.Title ?? "Tile");
                if (ui.MenuItem("Rename…", new MenuItemOpts { Shortcut = "Enter" }))
                {
                    model.RenameRequest = target.Item;
                }

                if (ui.MenuItem(tile?.Locked == true ? "Unlock tile" : "Lock tile", new MenuItemOpts
                {
                    Icon = tile?.Locked == true ? Icons.Unlock : Icons.Lock,
                }) && tile is not null)
                {
                    tile.Locked = !tile.Locked;
                }
                if (ui.MenuItem("Duplicate tile", new MenuItemOpts { Icon = Icons.Copy }))
                {
                    model.Duplicate(target.Item);
                }

                ui.MenuSeparator();
                if (ui.MenuItem("Delete tile", new MenuItemOpts { Icon = Icons.Trash2, Danger = true }))
                {
                    model.Remove(target.Item);
                    model.SetNote("the menu deleted a tile and the lines that touched it");
                }
            }
            else if (target.Link >= 0)
            {
                ui.MenuLabel($"Line {target.Link}");
                if (ui.MenuItem("Reverse it"))
                {
                    model.Reverse(target.Link);
                }

                if (ui.MenuItem("Dashed", new MenuItemOpts { Checked = model.EdgeById(target.Link)?.Dashed == true })
                    && model.EdgeById(target.Link) is { } edge)
                {
                    edge.Dashed = !edge.Dashed;
                }
                ui.MenuSeparator();
                if (ui.MenuItem("Remove line", new MenuItemOpts { Icon = Icons.Trash2, Danger = true }))
                {
                    model.RemoveEdge(target.Link);
                    model.SetNote("the menu removed a line");
                }
            }
            else
            {
                if (ui.MenuItem("Add tile here", new MenuItemOpts { Icon = Icons.Plus }))
                {
                    model.Add(target.X, target.Y, "New tile");
                    model.SetNote("the menu put a tile where it was opened");
                }
                if (ui.MenuItem("Reset view", new MenuItemOpts { Icon = Icons.RefreshCw }))
                {
                    view = new NodeView(0, 0, 1);
                    model.SetNote("the view is back at 100%, at the canvas origin");
                }
            }
        }
    }

    private static void DrawTile(Ui ui, BoardModel.Tile tile)
    {
        using (OpenScope item = ui.BoardItem(tile.Id, ref tile.Rect, new BoardItemOpts
        {
            Tone = tile.Tone,
            Locked = tile.Locked,
            Radius = 10,
            Pad = 12,
        }))
        {
            if (!item)
            {
                return;
            }

            // The tile's own widgets need ids of their own, scoped to the tile they belong to.
            using (ui.Id(tile.Id))
            using (ui.Column(new Box { Gap = 4 }))
            {
                ui.Text(tile.Title, new TextOpts { Font = Font.Medium });
                ui.Secondary(tile.Detail);
                using (ui.Row(new Box { Gap = 4, Wrap = true }))
                {
                    if (tile.Locked)
                    {
                        ui.Badge("locked", new BadgeOpts { Size = ControlSize.Sm, Tone = Tone.Warning });
                    }

                    if (ui.BoardSelected(tile.Id))
                    {
                        ui.Badge("selected", new BadgeOpts { Size = ControlSize.Sm, Tone = tile.Tone, Dot = true });
                    }
                }
            }
        }
    }

    private static void DrawEdge(Ui ui, BoardModel model, BoardModel.Edge edge)
    {
        // The label the user edits lives in the model, so the next frame draws what they kept.
        bool selected = ui.BoardLink(edge.Id, edge.From, edge.To, ref edge.Label, new BoardLinkOpts
        {
            Path = BoardPath.Curve,
            Dash = edge.Dashed ? BoardDash.Dashed : BoardDash.Solid,
            EndCap = BoardCap.Arrow,
            Width = model.SelectedEdge == edge.Id ? 2.5f : 1.5f,
        });

        if (selected)
        {
            model.SetSelectedEdge(edge.Id);
        }
        else if (model.SelectedEdge == edge.Id)
        {
            model.SetSelectedEdge(0);
        }
    }
}

internal sealed partial class GalleryApp
{
    private readonly BoardModel _project = new();
    private NodeView _projectView = new(0, 0, 1);
    private NodeView _roadmapView = new(0, 0, 1);

    private bool _renameOpen;
    private int _renameTile;
    private string _renameTitle = "";

    // The roadmap: a board nobody can edit, which is what ReadOnly and NoConnect are for.
    private readonly RectF[] _milestones = [new(24, 40, 160, 64), new(244, 40, 160, 64), new(464, 40, 160, 64)];
    private static readonly string[] MilestoneTitles = ["Alpha", "Beta", "1.0"];
    private static readonly string[] MilestoneDates = ["shipped 2026-06", "shipped 2026-09", "due 2026-12"];

    private void PageBoards(Ui ui)
    {
        SeedBoard();

        Section(ui, "Project board", "The tiles, their rectangles and the lines between them are fields " +
            "here: the board moves and resizes them in place, joins them from their handles and reports the " +
            "deletions, the labels the user kept and the double clicks. Right click a tile, a line or the canvas.");
        ui.Secondary(_project.Note);
        using (ui.Row(new Box { Gap = 8, Wrap = true, Align = Align.Center }))
        {
            if (ui.Button("Add tile", new ButtonOpts { Size = ControlSize.Sm, Icon = Icons.Plus }))
            {
                _project.Add(40, 40, "New tile");
                _project.SetNote("Add tile put one at the top left of the canvas");
            }
            if (ui.Button("Reset view", new ButtonOpts { Size = ControlSize.Sm, Icon = Icons.RefreshCw }))
            {
                _projectView = new NodeView(0, 0, 1);
                _project.SetNote("the view is back at 100%, at the canvas origin");
            }
            ui.Muted($"{_project.TileCount} tiles · {_project.EdgeCount} lines · zoom {_projectView.Zoom:0.00}");
        }

        BoardDrawing.Draw(ui, _project, ref _projectView);
        BoardDrawing.Menu(ui, _project, ref _projectView);
        if (_project.RenameRequest >= 0)
        {
            _renameTile = _project.RenameRequest;
            _renameTitle = _project.TileById(_renameTile)?.Title ?? "";
            _renameOpen = true;
            _project.RenameRequest = -1;
        }
        DrawRenameDialog(ui);

        Section(ui, "Read only", "A board that pans, zooms and selects and does nothing else: nothing moves, " +
            "nothing is joined, and the tiles keep the size the app gave them.");
        using (OpenScope board = ui.Board("roadmap", ref _roadmapView, new BoardOpts
        {
            Height = Size.Px(180),
            ReadOnly = true,
            NoConnect = true,
            NoGrid = true,
        }))
        {
            if (!board)
            {
                return;
            }

            for (int i = 0; i < _milestones.Length; i++)
            {
                using (OpenScope item = ui.BoardItem(100 + i, ref _milestones[i], new BoardItemOpts
                {
                    FixedSize = true,
                    Tone = i == _milestones.Length - 1 ? Tone.Info : Tone.Success,
                }))
                {
                    if (!item)
                    {
                        continue;
                    }

                    using (ui.Id(100 + i))
                    using (ui.Column(new Box { Gap = 2 }))
                    {
                        ui.Text(MilestoneTitles[i], new TextOpts { Font = Font.Medium });
                        ui.Secondary(MilestoneDates[i]);
                    }
                }
            }

            for (int i = 1; i < _milestones.Length; i++)
            {
                ui.BoardLink(200 + i, 99 + i, 100 + i, new BoardLinkOpts { EndCap = BoardCap.Arrow });
            }
        }
    }

    private void DrawRenameDialog(Ui ui)
    {
        using OpenScope dialog = ui.Dialog("Rename tile", ref _renameOpen);
        if (!dialog)
        {
            return;
        }

        ui.Input("rename-title", ref _renameTitle, new InputOpts { Label = "Tile title", Width = Size.Fill });
        using (ui.DialogFooter())
        {
            if (ui.Button("Cancel##rename"))
            {
                _renameOpen = false;
            }

            if (ui.Button("Rename", new ButtonOpts { Variant = ButtonVariant.Primary }))
            {
                if (_project.TileById(_renameTile) is { } tile)
                {
                    tile.Title = _renameTitle;
                }

                _renameOpen = false;
                _project.SetNote("the dialog renamed a tile");
            }
        }
    }

    private void SeedBoard()
    {
        if (_project.TileCount > 0)
        {
            return;
        }

        int tokens = _project.Add(40, 32, "Audit the colour tokens", "Design · 3 days", Tone.Violet);
        int feed = _project.Add(264, 136, "Virtualize the activity feed", "Performance · 2 days", Tone.Teal);
        int shots = _project.Add(488, 32, "Dark mode screenshots", "Docs · 1 day", Tone.Rose);
        int picker = _project.Add(488, 152, "Keyboard nav in the picker", "Accessibility · 5 days", Tone.Info);

        _project.Join(tokens, feed);
        _project.Join(tokens, shots);
        _project.Join(shots, picker);
        if (_project.EdgeBetween(tokens, feed) is { } blocks)
        {
            blocks.Label = "blocks";
        }

        if (_project.EdgeBetween(shots, picker) is { } later)
        {
            later.Dashed = true;
        }

        _project.SetNote("drag a tile, pull its handle onto another, or right click the canvas");
    }
}
