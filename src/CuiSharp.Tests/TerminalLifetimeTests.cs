using System.Runtime.CompilerServices;

namespace CuiSharp.Tests;

[Collection("ProcessWindowState")]
public class TerminalLifetimeTests
{
    [Fact]
    public void DeferredTerminalPaintKeepsScrollbackThroughCompactingCollections()
    {
        using Terminal terminal = new(maxLines: 32, maxChars: 4096);
        terminal.WriteLine("Stable descriptor, stable scrollback.");
        using CuiSurface surface = CuiSurface.Create(420, 220);
        byte[] pixels = new byte[420 * 220 * 4];
        byte[]? expected = null;
        for (int frame = 0; frame < 12; frame++)
        {
            surface.BeginFrame();
            Submit(surface, terminal);
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            surface.EndFrame();
            surface.Render(pixels);
            expected ??= (byte[])pixels.Clone();
            Assert.Equal(expected, pixels);
            Assert.Equal(2, terminal.LineCount);
            Assert.Equal(2ul, terminal.TotalLines);
            Assert.Empty(surface.Faults);
        }
        // Independent empty scrollback must not produce the same text pixels.
        terminal.Clear();
        surface.BeginFrame();
        Submit(surface, terminal);
        surface.EndFrame();
        surface.Render(pixels);
        Assert.False(expected!.AsSpan().SequenceEqual(pixels));
    }

    // Return before collecting, so an inlined P/Invoke's temporary pin cannot protect the descriptor.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Submit(CuiSurface surface, Terminal terminal) =>
        surface.Ui.Terminal("terminal", terminal, new TerminalOpts { Height = 180, NoInput = true });

    [Fact]
    public void RepeatedContextTeardownAndDeferredPaintSurviveCollectionPressure()
    {
        for (int context = 0; context < 24; context++)
        {
            using Terminal terminal = new(maxLines: 16, maxChars: 4096);
            using CuiSurface surface = CuiSurface.Create(420, 220);
            byte[] pixels = new byte[420 * 220 * 4];
            for (int frame = 0; frame < 32; frame++)
            {
                terminal.WriteLine("retained scrollback");
                surface.BeginFrame();
                Submit(surface, terminal);
                byte[][] pressure = new byte[128][];
                for (int i = 0; i < pressure.Length; i++)
                {
                    pressure[i] = new byte[1024];
                }

                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                surface.EndFrame();
                surface.Render(pixels);
                GC.KeepAlive(pressure);
                Assert.InRange(terminal.LineCount, 1, 16);
                Assert.Empty(surface.Faults);
            }
            terminal.Clear();
            surface.BeginFrame();
            Submit(surface, terminal);
            surface.EndFrame();
            byte[] blank = new byte[pixels.Length];
            surface.Render(blank);
            Assert.False(pixels.AsSpan().SequenceEqual(blank));
        }
    }

    [Fact]
    public void TerminalReleaseIsIdempotentAndRejectsFurtherWrites()
    {
        Terminal terminal = new();
        terminal.Dispose();
        terminal.Dispose();
        Assert.Equal(0, terminal.LineCount);
        Assert.Throws<ObjectDisposedException>(() => terminal.Write("not retained"));
        Assert.Throws<ObjectDisposedException>(terminal.Clear);
    }
}
