using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// A custom hit region reports the role, id and tooltip it was given, and the rectangle the app
/// supplied is a verified fact even though CUI laid nothing out under an id for it.
/// </summary>
public class HitRegionSemanticsTests
{
    private static readonly RectF CellRect = new(10, 10, 80, 30);

    private static void DrawCell(Ui ui) =>
        ui.HitRegion("cell-1", CellRect, new HitRegionOpts
        {
            Label = "Cell 1",
            Role = "gridcell",
            Tooltip = "A custom cell",
        });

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
    public void AFrameThatRecordsNothingDoesNotAllocateForARegion()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(320, 200);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        DrawFn draw = DrawCell;

        for (int i = 0; i < 3; i++)
        {
            surface.Draw(draw, pixels);
        }

        long[] batches = new long[5];
        for (int b = 0; b < batches.Length; b++)
        {
            long reported = 0;
            for (int i = 0; i < 10; i++)
            {
                surface.Draw(draw, pixels);
                reported += surface.LastFrame.AllocatedBytes;
            }

            batches[b] = reported;
        }

        Assert.Equal(0, batches.Median());
    }
}
