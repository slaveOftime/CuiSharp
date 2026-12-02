using CuiSharp.Gallery;
using CuiSharp.Testing;

namespace CuiSharp.Tests;

public class BoardGalleryTests
{
    [Fact]
    public void TheBoardsContextMenuDeletesTheTileItWasOpenedOn()
    {
        BoardModel board = new();
        int first = board.Add(100, 100, "Audit the colour tokens", "Design");
        int second = board.Add(320, 100, "Virtualize the activity feed", "Performance");
        board.Join(first, second);
        NodeView view = new(0, 0, 1);

        using TestApp app = TestApp.Start(ui =>
        {
            BoardDrawing.Draw(ui, board, ref view);
            BoardDrawing.Menu(ui, board, ref view);
        }, 620, 480);

        // The app owns the rectangle, so a canvas point is what a caller knows: (100, 100) is the
        // first tile's corner at zoom 1, and the board starts at the frame's own origin.
        app.MoveTo(150, 150);
        app.Surface.MouseDown(MouseButton.Right);
        app.Frame();
        app.Surface.MouseUp(MouseButton.Right);
        app.Frame(2);
        app.Find("MenuItem", "Delete tile").Click();
        app.Frame(2);

        Assert.Equal(1, board.TileCount);
        Assert.Equal(second, board[0].Id);
        Assert.Equal(0, board.EdgeCount);
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void EnterOnASelectedTileAsksThePageToRenameIt()
    {
        BoardModel board = new();
        int first = board.Add(100, 100, "Audit the colour tokens", "Design");
        NodeView view = new(0, 0, 1);

        using TestApp app = TestApp.Start(ui =>
        {
            BoardDrawing.Draw(ui, board, ref view);
            BoardDrawing.Menu(ui, board, ref view);
        }, 620, 480);

        app.MoveTo(150, 150);
        app.Press();
        app.Release();
        app.Key(Key.Enter);

        Assert.Equal(first, board.RenameRequest);
        Assert.Empty(app.Faults);
    }
}
