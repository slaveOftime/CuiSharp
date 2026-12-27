using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// A widget that edits the array it is handed reports the edit by editing it, and the wrapper has to
/// bring it back. The return value is not that signal: `cui_week_calendar_ex` returns the event it
/// activated, and a drag returns -1, so a wrapper that copied back only when the call named something
/// dropped every drag (issue 44). These are the tests that can tell the two apart.
/// </summary>
// The allocation check reads the frame's own accounting, and a parallel test's GC noise is not part
// of it; the collection is the one the other allocation tests joined.
[Collection("ProcessWindowState")]
public class InOutArrayWriteBackTests
{
    private const int Width = 900;
    private const int Height = 700;

    [Fact]
    public void ADraggedWeekEventComesBackInTheCallersSpan()
    {
        using CuiSurface surface = CuiSurface.Create(Width, Height);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        const string untouchedTitle = "Review\0caller-only suffix";
        CalendarEvent[] events =
        [
            new("Standup", "Zoom", 0, 9.5f, 9.75f, Tone.Info),
            new(untouchedTitle, "Office", 5, 10, 11, Tone.Teal),
        ];

        int Calendar()
        {
            int result = 0;
            surface.Draw(ui => result = ui.WeekCalendar("week", new Date(2026, 11, 14), events, new WeekOpts
            {
                StartHour = 8,
                EndHour = 19,
                Height = Size.Px(420),
            }), pixels);
            Assert.Empty(surface.Faults);
            return result;
        }

        Calendar();
        Calendar();

        // The first event's card: a 60 point gutter, seven columns of (898 - 60) / 7, the grid under a
        // 56 point header and a 1 point rule, 52 points an hour from 8:00.
        const float dayWidth = (898 - 60) / 7f;
        float cardX = 1 + 60 + 3 + 40;
        float cardY = 1 + 57 + (9.5f - 8) * 52 + 9;

        // A press and release on the card is an activation, which says the pointer found it.
        surface.MouseMove(cardX, cardY);
        surface.MouseDown();
        Assert.Equal(-1, Calendar());
        surface.MouseUp();
        Assert.Equal(0, Calendar());

        // Now drag the same card three days to the right and let go. The call reports -1 for the
        // whole of it: a drag is not an activation.
        surface.MouseMove(cardX, cardY);
        surface.MouseDown();
        Calendar();
        surface.MouseMove(cardX + 3 * dayWidth, cardY);
        Calendar();
        surface.MouseUp();
        Assert.Equal(-1, Calendar());

        Assert.Equal(3, events[0].Day);
        // Native only sees the C-string prefix; editing the first event must not round-trip the second.
        Assert.Same(untouchedTitle, events[1].Title);
        Assert.Equal(5, events[1].Day);
    }

    [Fact]
    public void ADraggedGanttBarComesBackInTheCallersTasks()
    {
        using CuiSurface surface = CuiSurface.Create(Width, Height);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        GanttTask[] tasks = [new("Research", "Maya", 0, 5, 0.2f, Tone.Teal, -1)];
        Date origin = new(2026, 11, 14);

        int Gantt()
        {
            int result = 0;
            surface.Draw(ui => result = ui.Gantt("plan", tasks, origin, 42), pixels);
            Assert.Empty(surface.Faults);
            return result;
        }

        Gantt();
        Gantt();

        // The bar: a 230 point task list and a 1 point rule to its right, 30 points a day, the body
        // under a 52 point header (24 for the months, 28 for the days) and a 1 point rule, rows 40
        // points tall with 8 above.
        const float dayWidth = 30;
        float barX = 1 + 230 + 1 + 2;
        float barY = 1 + 52 + 1 + 8;

        // A click on the bar is an activation, which says the pointer found it.
        surface.MouseMove(barX + 10, barY + 12);
        surface.MouseDown();
        Assert.Equal(-1, Gantt());
        surface.MouseUp();
        Assert.Equal(0, Gantt());

        // Dragging the bar three days right reschedules it, and the call reports -1 throughout.
        surface.MouseMove(barX + 10, barY + 12);
        surface.MouseDown();
        Gantt();
        surface.MouseMove(barX + 10 + 3 * dayWidth, barY + 12);
        Gantt();
        surface.MouseUp();
        Assert.Equal(-1, Gantt());

        Assert.Equal(3, tasks[0].Start);
        Assert.Equal(8, tasks[0].End);
    }

    [Fact]
    public void ClickingAChecklistCircleMarksTheStepDone()
    {
        CheckStep[] steps =
        [
            new("Create your workspace", "Pick a name and invite your team.", "Create"),
            new("Import your data", "Bring tasks over from a CSV.", "Import"),
        ];
        using TestApp app = TestApp.Start(ui => ui.Checklist("onboarding", steps), 720, 520);
        app.Frame(2);

        // The circle is the first focusable the card draws, so one Tab reaches it and Space presses
        // it: no coordinates, and the same path a keyboard user takes.
        app.Key(Key.Tab);
        app.Key(Key.Space);

        Assert.True(steps[0].Done);
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void FoldingATraceLaneComesBackInTheCallersTracks()
    {
        TraceTrack[] tracks = [new("main"), new("worker")];
        TraceSpan[] spans = [new("request", 0, 0.6, 0, 0), new("router", 0.02, 0.1, 0, 1)];
        TraceViewState view = new(0);
        int selected = -1;
        using TestApp app = TestApp.Start(ui =>
            ui.TraceView("trace", tracks, spans, ref view, ref selected, new TraceOpts { Height = 220 }), Width, Height);
        app.Frame(2);

        // A press on a lane's name folds it: inside the 150 point gutter, on the first row, which the
        // 24 point ruler and a 1 point rule push 4 points down.
        RectF trace = app.Find("TraceView", "trace").Rect;
        app.MoveTo(trace.X + 20, trace.Y + 24 + 1 + 4 + 5);
        app.Press();
        app.Release();

        Assert.True(tracks[0].Collapsed);
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void ANewlyLiveQueryRootComesBackEvenWhenItsBytesAlreadyMatch()
    {
        // The unused slot encodes exactly the empty root that native creates. An empty managed
        // string and a null both encode to an empty buffer; copy-back decodes that buffer as null.
        QueryNode[] nodes = [new(0, Group: true, Value: "")];
        int count = 0;
        using TestApp app = TestApp.Start(ui => ui.QueryBuilder("query", [], nodes, ref count));
        app.Frame();

        Assert.Equal(1, count);
        Assert.True(nodes[0].Group);
        Assert.Null(nodes[0].Value);
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void AnIdleFrameOverEveryInOutArrayAllocatesNothing()
    {
        using CuiSurface surface = CuiSurface.Create(720, 520);
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        Date week = new(2026, 11, 14);

        CalendarEvent[] events = [new("Standup", "Zoom", 0, 9.5f, 9.75f, Tone.Info)];
        GanttTask[] tasks = [new("Research", "Maya", 0, 5, 0.2f, Tone.Teal, -1)];
        CheckStep[] steps = [new("Create", "Pick a name.", "Create", true), new("Import", "Bring data.", "Import")];
        TraceTrack[] tracks = [new("main")];
        TraceSpan[] spans = [new("request", 0, 0.6, 0, 0), new("router", 0.02, 0.1, 0, 1)];
        TraceViewState view = new(0);
        int traceSelected = -1;
        Reaction[] reactions = [new("happy", 2, true)];
        CurveKey[] keys = [new(0, 0), new(1, 1)];
        int keyCount = 2, keySelected = -1;
        GradientStop[] stops = [new(0), new(1)];
        int stopCount = 2, stopSelected = -1;
        // Native clears its scratch row each frame; the caller's inactive slot is not an output.
        const string spareKey = "unused";
        KeyValue[] pairs = [new("Content-Type", "text/plain", true), new(spareKey, "spare capacity", true)];
        int pairCount = 1;
        QueryField[] fields = [new("State", QueryType.Choice, ["open", "closed"])];
        QueryNode[] nodes = [new(0, Group: true), new(1, Field: 0, Value: "open")];
        int nodeCount = 2;
        FeatureFlag[] flags = [new("beta", "Beta", [true], [50])];
        double[] times = [1.0, 2.0, 3.0];
        int timeCount = 2, timeSelected = -1;

        (string Name, DrawFn Draw)[] widgets =
        [
            ("WeekCalendar", ui => ui.WeekCalendar("week", week, events)),
            ("Gantt", ui => ui.Gantt("gantt", tasks, week, 40)),
            ("Checklist", ui => ui.Checklist("steps", steps)),
            ("TraceView", ui => ui.TraceView("trace", tracks, spans, ref view, ref traceSelected)),
            ("Reactions", ui => ui.Reactions("reactions", reactions)),
            ("CurveEditor", ui => ui.CurveEditor("curve", keys, ref keyCount, ref keySelected)),
            ("GradientEditor", ui => ui.GradientEditor("gradient", stops, ref stopCount, ref stopSelected)),
            ("KvEditor", ui => ui.KvEditor("pairs", pairs, ref pairCount)),
            ("QueryBuilder", ui => ui.QueryBuilder("query", fields, nodes, ref nodeCount)),
            ("FeatureFlags", ui => ui.FeatureFlags("flags", flags, ["Development"])),
            ("EventTrack", ui => ui.EventTrack("track", times, ref timeCount, 0, 4, ref timeSelected)),
        ];

        foreach ((string name, DrawFn draw) in widgets)
        {
            // The copy-back compares the block handed over with the block the call left, so a frame
            // that changed nothing must not convert a record either: that is what makes the byte
            // comparison a fix rather than a slower version of copying everything back.
            int quiet = 0;
            for (int i = 0; i < 120 && quiet < 2; i++)
            {
                surface.Draw(draw, pixels);
                Assert.Empty(surface.Faults);
                quiet = surface.LastFrame.AllocatedBytes == 0 ? quiet + 1 : 0;
            }

            Assert.True(quiet == 2, $"{name} never settled: two consecutive frames allocated nothing in 120");
            long allocated = 0;
            int firstNonzero = -1;
            long firstBytes = 0;
            for (int i = 0; i < 10; i++)
            {
                AllocationStats.RetireAllocationContext();
                surface.Draw(draw, pixels);
                long bytes = surface.LastFrame.AllocatedBytes;
                if (bytes != 0)
                {
                    if (firstNonzero < 0)
                    {
                        firstNonzero = i;
                        firstBytes = bytes;
                    }

                    allocated += bytes;
                }
            }

            Assert.Empty(surface.Faults);
            Assert.True(allocated == 0,
                $"{name} allocated {allocated} bytes after settling (first nonzero: frame {firstNonzero}, {firstBytes} bytes)");
        }

        Assert.Equal(1, pairCount);
        Assert.Same(spareKey, pairs[1].Key);
    }
}
