using System.Collections.Immutable;
using CuiSharp.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace CuiSharp.Tests;

/// <summary>
/// The analyzer rules: each one fires on the shape it describes and stays quiet on the
/// idiomatic version of the same code. A rule that only ever fires is as useless as one that
/// never does, so every case checks both directions.
/// </summary>
public class AnalyzerTests
{
    internal static readonly MetadataReference[] References = BuildReferences();

    private static MetadataReference[] BuildReferences()
    {
        IEnumerable<string> paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p => p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        List<MetadataReference> references = new();
        foreach (string path in paths)
        {
            try
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
            catch (BadImageFormatException)
            {
                // Native images and the like: not a managed reference.
            }
        }

        string cuiSharp = Path.Combine(AppContext.BaseDirectory, "CuiSharp.dll");
        references.Add(MetadataReference.CreateFromFile(cuiSharp));
        return [.. references];
    }

    private static async Task<string[]> AnalyzeAsync(string source, bool requireValidCompilation = false)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "AnalyzerProbe",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        if (requireValidCompilation)
        {
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        }

        ImmutableArray<DiagnosticAnalyzer> analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(
            new FrameAnalyzer(), new ScopeAnalyzer(), new WidgetIdAnalyzer());

        ImmutableArray<Diagnostic> diagnostics = await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics
            .Where(d => d.Id.StartsWith("CUI", StringComparison.Ordinal))
            .OrderBy(d => d.Id, StringComparer.Ordinal)
            .Select(d => d.Id + ": " + d.GetMessage())];
    }

    private const string Prologue = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using CuiSharp;
        using CuiSharp.Hosting;

        """;

    [Fact]
    public async Task AGridScopeMustBeDisposedAndItsBodyGuarded()
    {
        string[] dropped = await AnalyzeAsync(Prologue + """
            public class Page
            {
                public void Draw(Ui ui) { ui.DataGrid("rows", [], 0, new GridState()); }
            }
            """);
        Assert.Contains(dropped, d => d.StartsWith("CUI002", StringComparison.Ordinal));

        string[] unguarded = await AnalyzeAsync(Prologue + """
            public class Page
            {
                public void Draw(Ui ui)
                {
                    using var grid = ui.DataGrid("rows", [], 0, new GridState());
                    ui.Text("outside");
                }
            }
            """);
        Assert.Contains(unguarded, d => d.StartsWith("CUI003", StringComparison.Ordinal));

        string[] guarded = await AnalyzeAsync(Prologue + """
            public class Page
            {
                public void Draw(Ui ui)
                {
                    using var grid = ui.DataGrid("rows", [], 0, new GridState());
                    if (grid) ui.Text("inside");
                }
            }
            """);
        Assert.DoesNotContain(guarded, d => d.StartsWith("CUI002", StringComparison.Ordinal) || d.StartsWith("CUI003", StringComparison.Ordinal));

        string[] droppedAutomation = await AnalyzeAsync(Prologue + """
            public class Page
            {
                public void Draw(Ui ui) { ui.Automation("save:1"); }
            }
            """);
        Assert.Contains(droppedAutomation, d => d.StartsWith("CUI002", StringComparison.Ordinal));
    }

    // ---- CUI001 -------------------------------------------------------------

    [Fact]
    public async Task ABlockingCallInADrawMethodIsReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public sealed class Page : Component
            {
                private Task<int> _work = Task.FromResult(1);

                public override void Draw(Ui ui)
                {
                    int value = _work.Result;
                    _work.Wait();
                    Thread.Sleep(10);
                }
            }
            """);

        // .Result, .Wait() and Thread.Sleep: three blocking calls, three reports.
        Assert.Equal(3, found.Count(f => f.StartsWith("CUI001", StringComparison.Ordinal)));
        Assert.All(found.Where(f => f.StartsWith("CUI001", StringComparison.Ordinal)), f =>
        {
            // The advice names types that exist: a Mutation for one result, a Progressive for
            // reports that arrive as the work runs. "Query" used to name nothing.
            Assert.Contains("Mutation", f, StringComparison.Ordinal);
            Assert.Contains("Progressive", f, StringComparison.Ordinal);
            Assert.DoesNotContain("Query", f, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DiskAndPoolWorkStartedInAFrameIsReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public sealed class Page : Component
            {
                public override void Draw(Ui ui)
                {
                    File.WriteAllText("out.txt", "x");
                    _ = Directory.Exists(".");
                    _ = Task.Run(() => 1);
                }
            }
            """);

        string[] reported = [.. found.Where(f => f.StartsWith("CUI001", StringComparison.Ordinal))];

        // The disk and a frame-started task are the two ways work lands back on the frame thread.
        Assert.Equal(3, reported.Length);
        Assert.Contains(reported, f => f.Contains("File.WriteAllText", StringComparison.Ordinal));
        Assert.Contains(reported, f => f.Contains("Task.Run", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AwaitingTheSameWorkIsNotReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public sealed class Page : Component
            {
                private Task<int> _work = Task.FromResult(1);

                public override async void Draw(Ui ui)
                {
                    int value = await _work;
                    _ = value;
                }
            }
            """);

        Assert.DoesNotContain(found, f => f.StartsWith("CUI001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BackgroundWorkInsideAMutationOrProgressiveIsNotReportedAsInFrame()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public sealed class Page : Component
            {
                private readonly Progressive<string> _scan = new((token, publish) =>
                {
                    if (Directory.Exists(".")) publish(new string('a', 3) + "!");
                    return Task.CompletedTask;
                });

                public override void Draw(Ui ui)
                {
                    if (ui.Button("Scan"))
                    {
                        _scan.Run((token, publish) =>
                        {
                            if (File.Exists("a.txt")) publish(new string('b', 3) + "!");
                            return Task.CompletedTask;
                        });
                    }
                }

                private Task<string> LoadAsync(System.Threading.CancellationToken token)
                {
                    _ = Directory.Exists(".");
                    return Task.FromResult(new string('c', 3) + "!");
                }
            }
            """);

        Assert.DoesNotContain(found, f => f.StartsWith("CUI001", StringComparison.Ordinal));
        Assert.DoesNotContain(found, f => f.StartsWith("CUI007", StringComparison.Ordinal));
    }

    // ---- CUI008 -------------------------------------------------------------

    [Fact]
    public async Task ReflectionSerializationIsReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public sealed class Page : Component
            {
                public override void Draw(Ui ui)
                {
                    _ = System.Text.Json.JsonSerializer.Serialize(42);
                    ui.Label("done");
                }
            }
            """);

        string[] reported = [.. found.Where(f => f.StartsWith("CUI008", StringComparison.Ordinal))];
        Assert.Single(reported);
        Assert.Contains("JsonSerializerContext", reported[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task SerializingThroughAGeneratedContextIsFine()
    {
        // The overload that takes a JsonTypeInfo carries the metadata the trimmer needs.
        string[] found = await AnalyzeAsync(Prologue + """
            public sealed class Page : Component
            {
                public override void Draw(Ui ui)
                {
                    var info = new System.Text.Json.Serialization.Metadata.JsonTypeInfo<int>(null!, null);
                    _ = System.Text.Json.JsonSerializer.Serialize(42, info);
                    ui.Label("done");
                }
            }
            """);

        Assert.DoesNotContain(found, f => f.StartsWith("CUI008", StringComparison.Ordinal));
    }

    // ---- CUI002 -------------------------------------------------------------

    [Fact]
    public async Task ADiscardedScopeIsReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static void Draw(Ui ui)
                {
                    ui.Card(new Card());
                    ui.Column(new Box { Gap = 4 });
                }
            }
            """);

        Assert.Equal(2, found.Count(f => f.StartsWith("CUI002", StringComparison.Ordinal)));
        Assert.All(found.Where(f => f.StartsWith("CUI002", StringComparison.Ordinal)),
            f => Assert.Contains("using", f, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADiscardedBorrowedStyleIsReported()
    {
        // A dropped StyleScope leaves the block's tokens in place for everything after it, which is
        // the same leak a dropped container is, so it is the same rule.
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static void Draw(Ui ui)
                {
                    ui.OverrideStyle();
                }
            }
            """, requireValidCompilation: true);

        Assert.Equal("CUI002", Assert.Single(found).Split(':')[0]);
        Assert.Contains("OverrideStyle", found[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABorrowedStyleInAUsingIsNotReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static void Draw(Ui ui)
                {
                    using var style = ui.OverrideStyle();
                    style.ControlMd = 20;
                }
            }
            """, requireValidCompilation: true);

        Assert.DoesNotContain(found, d => d.StartsWith("CUI002", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADiscardedScopeInAnExpressionBodyIsReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static void Draw(Ui ui) => ui.Card(new Card());
                public static void Keep(Ui ui) => ui.Text("not a scope");
            }
            """);

        Assert.Equal("CUI002", Assert.Single(found).Split(':')[0]);
        Assert.Contains("Card", found[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnExpressionBodyThatReturnsItsScopeIsNotReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static LayoutScope Card(Ui ui) => ui.Card(new Card());
            }
            """);

        Assert.DoesNotContain(found, f => f.StartsWith("CUI002", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AScopeInAUsingIsNotReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static void Draw(Ui ui)
                {
                    using (ui.Card(new Card()))
                    using (ui.Column(new Box { Gap = 4 }))
                    {
                        ui.Text("hello");
                    }
                }
            }
            """);

        Assert.DoesNotContain(found, f => f.StartsWith("CUI002", StringComparison.Ordinal));
    }

    // ---- CUI003 -------------------------------------------------------------

    [Fact]
    public async Task AnOpenScopeWhoseOpenIsNeverCheckedIsReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                private static bool _open = true;

                public static void Draw(Ui ui)
                {
                    using (var sheet = ui.Sheet("details", ref _open))
                    {
                        ui.Text("body that never shows");
                    }
                }
            }
            """);

        Assert.Single(found, f => f.StartsWith("CUI003", StringComparison.Ordinal));
        Assert.Contains("if (sheet)", found.Single(f => f.StartsWith("CUI003", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGuardedOpenScopeIsNotReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                private static bool _open = true;

                public static void Draw(Ui ui)
                {
                    using (var sheet = ui.Sheet("details", ref _open))
                    {
                        if (sheet.Open) ui.Text("body");
                    }
                }
            }
            """);

        Assert.DoesNotContain(found, f => f.StartsWith("CUI003", StringComparison.Ordinal));
    }

    // ---- CUI004 -------------------------------------------------------------

    [Fact]
    public async Task AConstantIdInALoopIsReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static void Draw(Ui ui, string[] rows)
                {
                    foreach (string row in rows)
                    {
                        ui.Text(row);
                        if (ui.Button("Open")) { }
                    }
                }
            }
            """);

        // The id argument of each widget call: a widget's first UiText argument is what CUI keys
        // the widget's state by, so a constant label in a row loop is exactly the bug CUI004 names.
        string[] constantIds = found.Where(f => f.StartsWith("CUI004", StringComparison.Ordinal)).ToArray();
        Assert.Equal("CUI004", Assert.Single(constantIds).Split(':')[0]);
        Assert.Contains("'Open'", constantIds[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSameIdInsideAnIdScopeIsNotReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static void Draw(Ui ui, string[] rows)
                {
                    for (int i = 0; i < rows.Length; i++)
                    {
                        using (ui.Id(i)) ui.Input("name", ref rows[i]);
                    }

                    for (int i = 0; i < rows.Length; i++)
                    {
                        using var _ = ui.Id(i);
                        ui.Input("name", ref rows[i]);
                    }
                }
            }
            """);

        Assert.DoesNotContain(found, f => f.StartsWith("CUI004", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ui.Text(\"same\");")]
    [InlineData("ui.Heading(\"same\");")]
    [InlineData("ui.Label(\"same\");")]
    [InlineData("ui.Secondary(\"same\");")]
    [InlineData("ui.Muted(\"same\");")]
    [InlineData("ui.Code(\"same\");")]
    [InlineData("ui.Kbd(\"same\");")]
    [InlineData("ui.Badge(\"same\");")]
    [InlineData("ui.Avatar(\"same\");")]
    [InlineData("ui.Icon(\"same\");")]
    [InlineData("ui.MeasureText(\"same\");")]
    [InlineData("ui.DrawText(\"same\", 0, 0, Color.Foreground);")]
    [InlineData("ui.NavSection(\"same\");")]
    [InlineData("ui.Metric(\"same\", \"1\");")]
    [InlineData("ui.TimelineItem(\"same\");")]
    [InlineData("ui.MenuLabel(\"same\");")]
    [InlineData("ui.Tooltip(\"same\");")]
    [InlineData("ui.Toast(\"same\");")]
    [InlineData("ui.ScrollTo(\"same\", 0);")]
    [InlineData("ui.RectOf(\"same\");")]
    [InlineData("ui.MakeId(\"same\");")]
    [InlineData("ui.PopoverOpen(\"same\");")]
    [InlineData("ui.PopoverClose(\"same\");")]
    [InlineData("ui.PopoverToggle(\"same\");")]
    [InlineData("ui.PopoverIsOpen(\"same\");")]
    [InlineData("ui.CodeEditorGoto(\"same\", 0, 0);")]
    [InlineData("ui.CodeEditorSelect(\"same\", 0, 0);")]
    [InlineData("ui.CodeEditorFind(\"same\", \"query\");")]
    [InlineData("ui.HexViewGoto(\"same\", 0);")]
    [InlineData("ui.SignatureClear(\"same\");")]
    public async Task DisplayTextAndExistingIdTargetsAreNotRowState(string call)
    {
        string[] found = await AnalyzeAsync(Prologue + "public static class Page { public static void Draw(Ui ui) { " +
            "for (int i = 0; i < 3; i++) { " + call + " } } }", requireValidCompilation: true);
        Assert.DoesNotContain(found, f => f.StartsWith("CUI004", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ui.Button(\"same\");")]
    [InlineData("ui.Input(\"same\", ref text);")]
    [InlineData("ui.Gauge(\"same\", .5f);")]
    [InlineData("ui.Meter(\"same\", 1, 2);")]
    [InlineData("ui.ProgressRing(\"same\", .5f);")]
    public async Task InteractiveAndAnimatedLabelsStillNeedRowKeys(string call)
    {
        string[] found = await AnalyzeAsync(Prologue + "public static class Page { public static void Draw(Ui ui) { string text = \"\"; " +
            "for (int i = 0; i < 3; i++) { " + call + " } } }", requireValidCompilation: true);
        Assert.Single(found, f => f.StartsWith("CUI004", StringComparison.Ordinal));
    }

    // ---- CUI006 -------------------------------------------------------------

    [Fact]
    public async Task AsyncVoidInsideAComponentIsReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public sealed class Page : Component
            {
                protected override void Draw(Ui ui) { }
                private async void Load() => await Task.Delay(1);
            }
            """, requireValidCompilation: true);

        Assert.Single(found, f => f.StartsWith("CUI006", StringComparison.Ordinal));
        Assert.Contains("Mutation", found.Single(f => f.StartsWith("CUI006", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfiguringAWorkerAwaitDoesNotImplyFrameThreadAffinity()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public sealed class Page : Component
            {
                private readonly Mutation _load = new(async token => await Task.Delay(1, token).ConfigureAwait(false));
                protected override void Draw(Ui ui)
                {
                    if (ui.Button("Load")) _load.Run();
                }
            }
            """, requireValidCompilation: true);

        Assert.Empty(found);
    }

    // ---- CUI007 -------------------------------------------------------------

    [Fact]
    public async Task AnAllocationInADrawMethodIsReportedAsInfo()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Page
            {
                public static void Draw(Ui ui, int count, System.Collections.Generic.IReadOnlyList<int> items)
                {
                    var values = new float[count];
                    var label = "rows: " + count;
                    ui.Text(label);
                    _ = values;

                    foreach (int item in items)
                    {
                        _ = item;
                    }

                    foreach (int item in ui.Keyed(items, static x => x))
                    {
                        _ = item;
                    }
                }
            }
            """);

        // Array, string concatenation and interface-enumerator foreach: three reports; ui.Keyed is 0 B.
        Assert.Equal(3, found.Count(f => f.StartsWith("CUI007", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AllocationOutsideAFrameIsNotReported()
    {
        string[] found = await AnalyzeAsync(Prologue + """
            public static class Model
            {
                public static float[] Build(int count) => new float[count];

                public static string Describe(int count) => "rows: " + count;
            }
            """);

        Assert.DoesNotContain(found, f => f.StartsWith("CUI007", StringComparison.Ordinal));
    }
}
