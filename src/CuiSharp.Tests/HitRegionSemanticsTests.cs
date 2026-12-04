using CuiSharp.Hosting;
using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// A custom hit region reports the role, id and tooltip it was given, and the rectangle the app
/// supplied is a verified fact even though CUI laid nothing out under an id for it. The input it
/// reports has to be as honest as the node: a region inside a disabled scope takes no clicks, and
/// a drag belongs to the region it started in, not to every region it passes over.
/// </summary>
public class HitRegionSemanticsTests
{
    private static readonly RectF CellRect = new(10, 10, 80, 30);

    private static void DrawCell(Ui ui) =>
        ui.HitRegion("cell-1", CellRect, new HitRegionOpts
        {
            Label = "Cell 1",
            Role = SemanticRole.GridCell,
            Tooltip = "A custom cell",
        });

    /// <summary>Two neighbouring cells that count what their own callbacks were asked to do.</summary>
    private sealed class Cells : Component
    {
        public int Clicks;
        public int DragsLeft;
        public int DragsRight;
        public bool Disabled;

        protected override void Draw(Ui ui)
        {
            if (Disabled)
            {
                using (ui.Disabled(true))
                {
                    DrawCellPair(ui);
                }

                return;
            }

            DrawCellPair(ui);
        }

        private void DrawCellPair(Ui ui)
        {
            ui.HitRegion("left", new RectF(10, 10, 80, 40), new HitRegionOpts
            {
                Label = "Left",
                Role = SemanticRole.GridCell,
                OnClick = () => Clicks++,
                OnDrag = () => DragsLeft++,
            });
            ui.HitRegion("right", new RectF(120, 10, 80, 40), new HitRegionOpts
            {
                Label = "Right",
                Role = SemanticRole.GridCell,
                OnClick = () => Clicks++,
                OnDrag = () => DragsRight++,
            });
        }
    }

    [Fact]
    public void ACustomRegionCarriesItsRoleIdAndTooltip()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(DrawCell, 320, 200);

        SemanticNode node = app.Find("HitRegion", "Cell 1").Node;
        Assert.Equal(SemanticRole.GridCell, node.Role);
        Assert.Equal("cell-1", node.AutomationId);
        Assert.Equal("A custom cell", node.Tooltip);
        Assert.True(node.IsEnabled);
        Assert.True(node.HasOwnRect);
        Assert.Equal(CellRect, node.Rect);
    }

    [Fact]
    public void AnExplicitRegionRectIsVerifiedInLayout()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(DrawCell, 320, 200);

        string? line = null;
        foreach (string candidate in app.PrintLayout().ReplaceLineEndings("\n").Split('\n'))
        {
            if (candidate.Contains("Cell 1", StringComparison.Ordinal))
            {
                line = candidate;
                break;
            }
        }

        Assert.NotNull(line);
        Assert.Contains($"[{CellRect}]", line, StringComparison.Ordinal);
        Assert.DoesNotContain("[rect:none]", line, StringComparison.Ordinal);
    }

    [Fact]
    public void ARegionIsAClickTargetLikeAnyOtherControl()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Cells cells = new();
        using TestApp app = TestApp.Start(cells, 320, 200);

        app.Find("HitRegion", "Left").Click();

        Assert.Equal(1, cells.Clicks);
    }

    [Fact]
    public void ADragBelongsToTheRegionItStartedIn()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Cells cells = new();
        using TestApp app = TestApp.Start(cells, 320, 200);

        // Press inside Left, drag across Right, release: the cell the pointer crossed must not
        // be pressed on the way, which is what a month grid or a week calendar needs.
        app.MoveTo(50, 30);
        app.Press();
        app.MoveTo(160, 30);
        app.Release();

        Assert.True(cells.DragsLeft > 0, "the region the drag began in follows it");
        Assert.Equal(0, cells.DragsRight);
        Assert.Equal(0, cells.Clicks);
    }

    [Fact]
    public void ARegionInsideADisabledScopeTakesNoInput()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Cells cells = new() { Disabled = true };
        using TestApp app = TestApp.Start(cells, 320, 200);

        app.MoveTo(50, 30);
        app.Press();
        app.Release();

        Assert.Equal(0, cells.Clicks);
        Assert.False(app.Find("HitRegion", "Left").Node.IsEnabled);
    }

    private static void DrawSemanticCell(Ui ui) =>
        ui.Semantic("HeatCell", "heat-3", CellRect, new HitRegionOpts { Value = "42" });

    [Fact]
    public void ANodeThatTakesNoInputKeepsTheKindTheAppGaveIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(DrawSemanticCell, 320, 200);

        SemanticNode node = app.Find("HeatCell", "heat-3").Node;
        Assert.Equal("heat-3", node.AutomationId);
        Assert.Equal(CellRect, node.Rect);
        Assert.Equal("42", node.Value);
        Assert.True(node.IsEnabled);
        Assert.True(node.HasOwnRect);
    }

    [Fact]
    public void RecordingARegionCostsTheFrameNothing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(320, 200);
        surface.RecordWidgets = true;
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        DrawFn draw = DrawCell;

        // The label, the automation id and the role are frame memory until the tree is built, so
        // the frames that record a region cost what the frames that do not record one cost.
        for (int i = 0; i < 3; i++)
        {
            surface.Draw(draw, pixels);
        }

        for (int i = 0; i < 10; i++)
        {
            surface.Draw(draw, pixels);
            Assert.Equal(0, surface.LastFrame.AllocatedBytes);
        }

        Assert.Single(surface.Widgets);
    }
}
