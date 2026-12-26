using CuiSharp.Testing;

namespace CuiSharp.Tests;

[Collection("ProcessWindowState")]
public class SurfaceContractTests
{
    [Theory]
    [InlineData(0, 64, 1f)]
    [InlineData(64, -1, 1f)]
    [InlineData(64, 64, 0f)]
    [InlineData(64, 64, float.NaN)]
    [InlineData(64, 64, float.PositiveInfinity)]
    [InlineData(int.MaxValue, 64, 1f)]
    public void InvalidViewportsAreRejectedBeforeAllocatingNativeState(int width, int height, float scale) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CuiSurface.Create(width, height, scale));

    [Fact]
    public void ResizeIsValidatedAndCannotRasterizeAnOldViewportIntoANewTarget()
    {
        using CuiSurface surface = CuiSurface.Create(64, 64);
        surface.Draw(ui => ui.Label("first"), new byte[64 * 64 * 4]);
        Assert.Throws<ArgumentOutOfRangeException>(() => surface.Resize(0, 64));
        Assert.Equal(64, surface.Width);
        surface.Resize(128, 96);
        Assert.Throws<InvalidOperationException>(() => surface.Render(new byte[128 * 96 * 4]));
        surface.Draw(ui => ui.Label("resized"), new byte[128 * 96 * 4]);
        Assert.Equal(128, surface.PixelWidth);
        Assert.Equal(96, surface.PixelHeight);
    }

    [Fact]
    public void DefaultAndDestroyedUiValuesFailInManagedCode()
    {
        Assert.IsType<InvalidOperationException>(TryButton(default));
        CuiSurface surface = CuiSurface.Create(64, 64);
        Ui previous = surface.Ui;
        surface.Dispose();
        Assert.IsType<ObjectDisposedException>(TryButton(previous));
        Assert.Throws<ObjectDisposedException>(() => surface.Resize(64, 64));
        Assert.Throws<ObjectDisposedException>(() => surface.RecordWidgets = true);
    }

    [Fact]
    public void SurfaceAccessAndDisposalCannotMoveToAWorkerThread()
    {
        using CuiSurface surface = CuiSurface.Create(64, 64);
        Exception? begin = null, dispose = null;
        Thread worker = new(() =>
        {
            begin = Record.Exception(() => surface.BeginFrame());
            dispose = Record.Exception(surface.Dispose);
        })
        { IsBackground = true };
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.IsType<InvalidOperationException>(begin);
        Assert.IsType<InvalidOperationException>(dispose);
        surface.Draw(ui => ui.Label("owner still alive"), new byte[64 * 64 * 4]);
    }

    [Fact]
    public void AThrowingDrawUnwindsItsFrameAndTheNextFrameStillWorks()
    {
        using CuiSurface surface = CuiSurface.Create(64, 64);
        Assert.Throws<InvalidOperationException>(() => surface.Draw(ui =>
        {
            using (ui.Column())
            {
                ui.Label("partial");
                throw new InvalidOperationException("fixture");
            }
        }, new byte[64 * 64 * 4]));
        surface.Draw(ui => ui.Button("next frame"), new byte[64 * 64 * 4]);
        Assert.Empty(surface.Faults);
    }

    [Fact]
    public void AStateDisposerCannotRecursivelyDestroyASurface()
    {
        int freed = 0;
        CuiSurface surface = CuiSurface.Create(64, 64);
        surface.BeginFrame();
        surface.Ui.State<int>("owned", () => { freed++; surface.Dispose(); })[0] = 7;
        surface.EndFrame();
        surface.Dispose();
        Assert.Equal(1, freed);
        surface.Dispose();
    }

    [Fact]
    public void DonutSlicesAcceptSpansAndRefuseAnUndersizedLabelTable()
    {
        float[] slices = [99, 2, 3];
        string[] labels = ["unused", "two", "three"];
        using TestApp app = TestApp.Start(ui => ui.DonutChart("pie", slices.AsSpan(1), labels.AsSpan(1)));
        Assert.True(app.PaintedAnything());
        Assert.Empty(app.Faults);
        using CuiSurface surface = CuiSurface.Create(64, 64);
        surface.BeginFrame();
        Assert.Throws<ArgumentException>(() => surface.Ui.DonutChart("bad", slices, ["short"]));
        surface.EndFrame();
    }

    private static Exception? TryButton(Ui ui)
    {
        try
        {
            ui.Button("checked context");
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }
}
