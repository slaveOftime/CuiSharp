namespace CuiSharp.Tests;

/// <summary>
/// The instruments CUI 1.4 added. Each draws a real headless frame, so a wrapper that passes the
/// wrong pointer, count or option field fails here rather than in an app, and what the component
/// reports back is checked against what was passed in.
/// </summary>
// The warm-up allocation assertion in this class reads the thread's allocation counter and retires
// its allocation context before measuring (see AllocationStats). GalleryPageTests shares the
// collection for parallel-run counter noise.
[Collection("ProcessWindowState")]
public class InstrumentTests
{
    private const int Width = 900;
    private const int Height = 700;

    private static byte[] Frame(CuiSurface surface, DrawFn draw)
    {
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        surface.Draw(draw, pixels);
        Assert.Empty(surface.Faults);
        return pixels;
    }

    [Fact]
    public void TheInstrumentsDrawAndReportNothingWhenNobodyTouchedThem()
    {
        using CuiSurface surface = CuiSurface.Create(Width, Height);
        // Out of order on purpose: the track keeps its events sorted, so this is also the
        // input to the ordering test below.
        double[] times = new[] { 12.25, 8.0, 11.0, 0, 0, 0, 0, 0 };
        int count = 3;
        int selected = -1;

        byte[] pixels = Frame(surface, ui =>
        {
            DotChartResult chart = ui.DotChart("mg", [new DotSeries([10f, 40f, 90f, 130f], "Caffeine", accent: true)], 4,
                new DotChartOpts { XMin = 6, XMax = 30, Unit = "mg", XUnits = AxisUnits.Hours });
            Assert.Equal(-1, chart.Hovered);
            Assert.False(chart.Clicked);

            EventTrackResult track = ui.EventTrack("cups", times, ref count, 6, 30, ref selected, new EventTrackOpts { Step = 0.25 });
            Assert.False(track.Changed);
            Assert.Equal(-1, selected);

            ui.Readout("STILL IN YOU AT 23:00", "54", new ReadoutOpts { Unit = "MG", Detail = "under the line by 00:10" });
            ui.DotDisplay("23:00", new DotDisplayOpts { Pitch = 5 });
        });

        Assert.Contains(pixels, b => b != 0);
    }

    [Fact]
    public void TheEventTrackSortsAndClampsTheEventsItWasGiven()
    {
        using CuiSurface surface = CuiSurface.Create(Width, Height);
        // 40 is off the end of the 6..30 axis and 12.25 comes before 8. Native does both
        // before it draws anything, and reports neither as a change, so the wrapper has to
        // copy the array back anyway or the caller keeps a copy native no longer agrees with.
        double[] times = new[] { 12.25, 8.0, 40.0, 0, 0 };
        int count = 3;
        int selected = -1;

        Frame(surface, ui => ui.EventTrack("cups", times, ref count, 6, 30, ref selected));

        Assert.Equal(3, count);
        Assert.Equal([8.0, 12.25, 30.0], times[..count]);
    }

    [Fact]
    public void TheDotChartSpreadsTheSamplesOverTheSampleCountItWasGiven()
    {
        // The number of samples is the call's: half as many over the same axis spreads them
        // twice as far apart, so the two frames cannot match. A wrapper that derived the
        // count from the series instead would draw both identically. A series shorter than
        // the count is the shape an unfinished feed has, and it draws without a fault: the
        // wrapper pads it, which the arena being zeroed makes invisible to a pixel test.
        byte[] four = Render(ui => ui.DotChart("spread", [new DotSeries([5f, 90f])], 4));
        byte[] eight = Render(ui => ui.DotChart("spread", [new DotSeries([5f, 90f])], 8));

        Assert.NotEqual(four, eight);
    }

    /// <summary>
    /// One frame on a surface that has already drawn a chart, so the layout, the theme and the
    /// arena have all been through a frame before this one.
    /// </summary>
    private static byte[] Render(DrawFn draw)
    {
        using CuiSurface surface = CuiSurface.Create(Width, Height);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        surface.Draw(ui => ui.LineChart("loud", Enumerable.Repeat(99f, 16).ToArray(), new ChartOpts { Height = 200 }), pixels);
        surface.Draw(draw, pixels);
        Assert.Empty(surface.Faults);
        return pixels;
    }

    [Fact]
    public void TheChartAnnotationsCountThemselves()
    {
        // The array and its count were two fields a caller had to keep in step; CUI 1.4's
        // annotations made that worth fixing, so the count is the array's length.
        DotChartOpts opts = new()
        {
            Annotations =
            [
                new ChartAnnotation(AnnotationKind.X, 12, 0, Label: "NOW"),
                new ChartAnnotation(AnnotationKind.Y, 0, 100, Label: "LIMIT", Accent: true),
            ],
        };

        Assert.Equal(2, opts.ToNative().AnnotationCount);
        Assert.Null(typeof(DotChartOpts).GetField("AnnotationCount"));
    }

    [Fact]
    public void TheDotChartWritesItsXLabelsWithTheFrameCallbackBridge()
    {
        // A label function that writes a constant glyph must change what the axis shows:
        // if the pointer or the user data were misbound, native would fall back to the
        // "%g" numbers and the two renders would come out identical.
        byte[] plain = Render(ui => ui.DotChart("mg", [new DotSeries([10f, 40f, 90f])], 3,
            new DotChartOpts { XMin = 1, XMax = 3 }));
        byte[] labeled = Render(ui => ui.DotChart("mg", [new DotSeries([10f, 40f, 90f])], 3,
            new DotChartOpts { XMin = 1, XMax = 3, XLabel = _ => "X" }));
        Assert.NotEqual(plain, labeled);

        // A label longer than CUI's buffer is truncated to fit, not a fault.
        byte[] overlong = Render(ui => ui.DotChart("mg", [new DotSeries([10f, 40f, 90f])], 3,
            new DotChartOpts { XMin = 1, XMax = 3, XLabel = _ => new string('x', 400) }));
        Assert.NotEqual(plain, overlong);
    }

    [Fact]
    public void TheDotChartWritesItsReadoutValueWithTheFrameCallbackBridge()
    {
        // The readout exists only under the pointer, so park it over the plot first; the
        // captured invocations prove native called the managed delegate through the bridge.
        List<double> calls = new();
        using CuiSurface surface = CuiSurface.Create(Width, Height);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        surface.Draw(ui => ui.DotChart("mg", [new DotSeries([10f, 40f, 90f])], 3,
            new DotChartOpts { XMin = 1, XMax = 3 }), pixels);
        byte[] plain, labeled;
        surface.MouseMove(450, 60);
        surface.Draw(ui => ui.DotChart("mg", [new DotSeries([10f, 40f, 90f])], 3,
            new DotChartOpts { XMin = 1, XMax = 3 }), pixels);
        plain = (byte[])pixels.Clone();
        surface.Draw(ui => ui.DotChart("mg", [new DotSeries([10f, 40f, 90f])], 3,
            new DotChartOpts { XMin = 1, XMax = 3, ValueLabel = v => { calls.Add(v); return "!?"; } }), pixels);
        labeled = (byte[])pixels.Clone();

        Assert.NotEmpty(calls);
        Assert.NotEqual(plain, labeled);
    }

    [Fact]
    public void TheEventTrackWritesItsAxisLabelsWithTheFrameCallbackBridge()
    {
        double[] times = new[] { 8.0, 11.0, 12.25 };
        int count = 3, selected = -1;
        byte[] plain = null!, labeled = null!;
        using (CuiSurface surface = CuiSurface.Create(Width, Height))
        {
            plain = Frame(surface, ui =>
            {
                int c = count, s = selected;
                ui.EventTrack("cups", times, ref c, 6, 30, ref s);
            });
        }
        using (CuiSurface surface = CuiSurface.Create(Width, Height))
        {
            labeled = Frame(surface, ui =>
            {
                int c = count, s = selected;
                ui.EventTrack("cups", times, ref c, 6, 30, ref s, new EventTrackOpts { Label = _ => "T" });
            });
        }
        Assert.NotEqual(plain, labeled);
    }

    [Fact]
    public void AxisLabelTruncationKeepsTheLongestCompleteUtf8Prefix()
    {
        Span<byte> bytes = stackalloc byte[7];
        bytes.Fill(0xCC);
        FrameCallbacks.WriteAxisLabel("A😀éZ", bytes[..6]);
        Assert.True("A😀\0"u8.SequenceEqual(bytes[..6]));
        Assert.Equal(0xCC, bytes[6]);
        FrameCallbacks.WriteAxisLabel("é", bytes[..2]);
        Assert.Equal(0, bytes[0]);
        FrameCallbacks.WriteAxisLabel("123456", bytes[..6]);
        Assert.True("12345\0"u8.SequenceEqual(bytes[..6]));
    }

    [Fact]
    public void AnAxisLabelExceptionIsReportedWithoutCrossingNativeCode()
    {
        using CuiSurface surface = CuiSurface.Create(Width, Height);
        InvalidOperationException failure = new("axis label failed");
        surface.BeginFrame();
        surface.Ui.DotChart("chart", [new DotSeries([1f, 2f])], 2,
            new DotChartOpts { XLabel = _ => throw failure });
        surface.EndFrame();
        Assert.Contains(failure, surface.Faults);
    }

    [Fact]
    public void CachedAxisLabelsAllocateNothingAfterWarmup()
    {
        using CuiSurface surface = CuiSurface.Create(Width, Height);
        DotSeries[] series = [new([1f, 2f])];
        double[] times = [0.5, 1.5];
        int count = times.Length, selected = -1;
        int calls = 0;
        string Label(double _)
        { calls++; return "é"; }
        DotChartOpts chart = new()
        { XLabel = Label };
        EventTrackOpts track = new()
        { Label = Label };
        void Draw()
        {
            surface.BeginFrame();
            surface.Ui.DotChart("chart", series, 2, chart);
            surface.Ui.EventTrack("track", times, ref count, 0, 2, ref selected, track);
            surface.EndFrame();
        }
        for (int i = 0; i < 40; i++)
        {
            Draw();
        }

        // The old few-thousand-frame charge was background GC losing an allocation context's
        // unused tail (dotnet/runtime#134724, fixed by dotnet/runtime#134855). Retire the context
        // before measuring so the strict per-frame zero is the draw's own cost.
        int quiet = 0;
        for (int i = 0; i < 120 && quiet < 2; i++)
        {
            Draw();
            quiet = surface.LastFrame.AllocatedBytes == 0 ? quiet + 1 : 0;
        }

        Assert.True(quiet == 2, "the instrument frames never settled: two consecutive frames allocated nothing");

        int beforeCalls = calls;
        long allocatedTotal = 0;
        int firstNonzero = -1;
        long firstBytes = 0;
        for (int frame = 0; frame < 90; frame++)
        {
            AllocationStats.RetireAllocationContext();
            Draw();
            long allocated = surface.LastFrame.AllocatedBytes;
            if (allocated != 0)
            {
                if (firstNonzero < 0)
                {
                    firstNonzero = frame;
                    firstBytes = allocated;
                }

                allocatedTotal += allocated;
            }
        }

        Assert.True(calls > beforeCalls);
        Assert.True(allocatedTotal == 0,
            $"the cache drew {allocatedTotal} bytes across 90 frames (first nonzero: frame {firstNonzero}, {firstBytes} bytes)");
        Assert.Empty(surface.Faults);
    }
}
