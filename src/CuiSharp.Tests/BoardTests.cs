namespace CuiSharp.Tests;

public class BoardTests
{
    [Fact]
    public void TheBoardWritesZoomBackToTheCallersView()
    {
        using CuiSurface surface = CuiSurface.Create(420, 300);
        NodeView view = default;

        void Frame()
        {
            surface.BeginFrame();
            using (OpenScope board = surface.Ui.Board("board", ref view, new BoardOpts { Height = Size.Fill }))
            {
                Assert.True(board.Open);
            }

            surface.EndFrame();
        }

        Frame();
        Assert.Equal(1f, view.Zoom);
        surface.MouseMove(120, 80);
        surface.Scroll(1);
        Frame();
        float zoom = view.Zoom;
        Assert.True(zoom > 1f);
        Assert.True(view.X < 0f);
        Assert.True(view.Y < 0f);
        Frame();
        Assert.Equal(zoom, view.Zoom);
    }

    [Fact]
    public void EditingOneBoardLinkReportsItsIdAndKeepsTheOtherLabel()
    {
        using CuiSurface surface = CuiSurface.Create(480, 300);
        surface.Focus(true);
        NodeView view = default;
        RectF a = new(20, 25, 100, 60), b = new(340, 25, 100, 60);
        RectF c = new(20, 150, 100, 60), d = new(340, 150, 100, 60);
        string first = "Équipe 🚀", second = "Résumé";
        uint firstLabel = 0;
        int? keptLink = null;

        void Frame()
        {
            surface.BeginFrame();
            Ui ui = surface.Ui;
            using (OpenScope board = ui.Board("board", ref view, new BoardOpts { Height = Size.Fill }))
            {
                if (board)
                {
                    if (ui.BoardLabelChanged(out int changed))
                    {
                        keptLink = changed;
                    }

                    using (OpenScope item = ui.BoardItem(1, ref a))
                    {
                        if (item)
                        {
                            ui.Label("A");
                        }
                    }
                    using (OpenScope item = ui.BoardItem(2, ref b))
                    {
                        if (item)
                        {
                            ui.Label("B");
                        }
                    }
                    using (OpenScope item = ui.BoardItem(3, ref c))
                    {
                        if (item)
                        {
                            ui.Label("C");
                        }
                    }
                    using (OpenScope item = ui.BoardItem(4, ref d))
                    {
                        if (item)
                        {
                            ui.Label("D");
                        }
                    }
                    ui.BoardLink(10, 1, 2, ref first, new BoardLinkOpts { Path = BoardPath.Straight });
                    firstLabel = ui.LastId;
                    ui.BoardLink(20, 3, 4, ref second, new BoardLinkOpts { Path = BoardPath.Straight });
                }
            }
            surface.EndFrame();
        }

        for (int i = 0; i < 14; i++)
        {
            Frame();
        }

        AllocationStats.RetireAllocationContext();
        Frame();
        Assert.Equal(0, surface.LastFrame.AllocatedBytes);
        RectF label = surface.Ui.RectOf(firstLabel);
        Assert.True(label.W > 0 && label.H > 0);
        surface.MouseMove(label.X + label.W / 2, label.Y + label.H / 2);
        surface.MouseDown();
        Frame();
        surface.MouseUp();
        Frame();
        Frame();
        surface.Type("Edited");
        Frame();
        surface.KeyDown(Key.Enter);
        Frame();
        surface.KeyUp(Key.Enter);
        Frame();
        Assert.Equal("Edited", first);
        Assert.Equal("Résumé", second);
        Assert.Equal(10, keptLink);
    }
}
