using CuiSharp.Hosting;
using CuiSharp.Testing;

namespace CuiSharp.Tests;

[Collection("ProcessWindowState")]
public class ReorderScopeTests
{
    private static readonly string[] Labels = ["first", "second", "third"];

    [Fact]
    public void ADragCommitsTheOrderAndFinishReportsItOnce()
    {
        int[] order = [0, 1, 2];
        int moves = 0;
        using TestApp app = TestApp.Start(ui =>
        {
            using ReorderScope list = ui.Reorder("rows", order);
            for (int position = 0; position < order.Length; position++)
            {
                using (ui.ReorderItem(position))
                using (ui.Box(new Box { Id = Labels[order[position]], Height = 32, Width = Size.Fill }))
                {
                    ui.Text(Labels[order[position]]);
                }
            }
            if (list.Finish())
            {
                moves++;
            }
        }, 400, 320);

        RectF first = app.Find("Box", "first").Rect;
        RectF third = app.Find("Box", "third").Rect;
        float x = first.X + first.W / 2;
        float y = first.Y + first.H / 2;
        app.MoveTo(x, y).Press();
        for (int step = 1; step <= 4; step++)
        {
            // Native changes slots only after crossing their midpoint, not on equality.
            app.MoveTo(x, y + (third.Y + third.H - y) * step / 4);
        }
        app.Release();

        Assert.Equal([1, 2, 0], order);
        Assert.Equal(1, moves);
        Assert.Empty(app.Faults);
        app.Frame();
        Assert.Equal(1, moves);
    }

    [Fact]
    public void AClosedCopyCannotCloseALaterListAtTheSameDepth()
    {
        using TestApp app = TestApp.Start(ui =>
        {
            int[] order = [0];
            using ReorderScope first = ui.Reorder("old", order);
            ReorderScope copy = first;
            Assert.False(first.Finish());
            using ReorderScope second = ui.Reorder("new", order);
            copy.Dispose();
            ui.Button("inside new");
        });

        SemanticNode button = app.Tree.Find("inside new");
        Assert.Equal("new", button.Parent!.Text);
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void NestedListsRejectAnOutOfOrderFinishAndStayBalanced()
    {
        using TestApp app = TestApp.Start(ui =>
        {
            int[] order = [0];
            using ReorderScope outer = ui.Reorder("outer", order);
            using ReorderScope inner = ui.Reorder("inner", order);
            Assert.IsType<InvalidOperationException>(TryFinish(outer));
            Assert.False(inner.Finish());
            Assert.False(outer.Finish());
            ui.Button("sibling");
        });

        Assert.Equal("Frame", app.Tree.Find("sibling").Parent!.Kind);
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void AStaleListCannotFinishInAnotherFrameOrTouchADestroyedContext()
    {
        CuiSurface surface = CuiSurface.Create(200, 160);
        surface.BeginFrame();
        using ReorderScope stale = surface.Ui.Reorder("old", []);
        surface.EndFrame();
        surface.BeginFrame();
        Assert.IsType<InvalidOperationException>(TryFinish(stale));
        using ReorderScope current = surface.Ui.Reorder("current", []);
        Assert.False(current.Finish());
        surface.EndFrame();
        surface.Dispose();
        Assert.IsType<ObjectDisposedException>(TryFinish(stale));
    }

    [Fact]
    public void AReorderListReusesItsFrameStorageAfterWarmup()
    {
        int[] order = [0];
        using TestApp app = TestApp.Start(ui =>
        {
            using ReorderScope list = ui.Reorder("rows", order);
            using (ui.ReorderItem(0))
            {
                ui.Label("row");
            }
        });
        app.AssertSteadyStateAllocatesNothing();
        Assert.Equal([0], order);
        Assert.Empty(app.Faults);
    }

    private static Exception? TryFinish(ReorderScope scope)
    {
        try
        {
            scope.Finish();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }
}
