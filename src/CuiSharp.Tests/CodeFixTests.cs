using System.Collections.Immutable;
using System.Reflection;
using CuiSharp.Analyzers;
using CuiSharp.CodeFixes;
using CuiSharp.Hosting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Formatting;

namespace CuiSharp.Tests;

public sealed class CodeFixTests
{
    private const string Prologue = "using System.Threading.Tasks; using CuiSharp; using CuiSharp.Hosting;\n";

    [Theory]
    [InlineData("ui.Column(new Box { Pad = 32 });")]
    [InlineData("var container = ui.Column(new Box { Pad = 32 });")]
    public async Task FixingADroppedLayoutKeepsItsChildrenInsideAndClosesIt(string scope)
    {
        string source = Prologue + "public static class Probe { public static void Draw(Ui ui) { " + scope + " ui.Button(\"body\"); } }";
        CSharpCompilation fixedCompilation = await FixAsync(source, "CUI002");
        using HeadlessApp app = HeadlessApp.Start(DrawFrom(fixedCompilation), 480, 320);
        Assert.Empty(app.Faults);
        Assert.InRange(app.Find("body").Rect.X, 32, 33);
        app.Frame();
        Assert.Empty(app.Faults);
    }

    [Theory]
    [InlineData("ui.Dialog(\"details\", ref Open);", "CUI002")]
    [InlineData("var dialog = ui.Dialog(\"details\", ref Open);", "CUI002")]
    [InlineData("using var dialog = ui.Dialog(\"details\", ref Open);", "CUI003")]
    public async Task FixingAConditionalDeclarationDoesNotDrawItsClosedBody(string scope, string id)
    {
        string source = Prologue + "public static class Probe { public static bool Open; public static int Calls; " +
            "public static void Draw(Ui ui) { " + scope + " Calls++; ui.Text(\"body\"); } }";
        CSharpCompilation fixedCompilation = await FixAsync(source, id);
        DrawFn draw = DrawFrom(fixedCompilation);
        Type probe = draw.Method.DeclaringType!;
        using HeadlessApp app = HeadlessApp.Start(draw, 480, 320);
        Assert.Empty(app.Faults);
        Assert.Equal(0, probe.GetField("Calls")!.GetValue(null));
        probe.GetField("Open")!.SetValue(null, true);
        app.Frame();
        Assert.Empty(app.Faults);
        Assert.Equal(1, probe.GetField("Calls")!.GetValue(null));
    }

    [Theory]
    [InlineData("dialog")]
    [InlineData("@event")]
    public async Task FixingAConditionalUsingStatementGuardsOnlyItsOwnBody(string name)
    {
        string source = Prologue + "public static class Probe { public static bool Open; public static int Calls; public static int After; " +
            "public static void Draw(Ui ui) { using (var " + name + " = ui.Dialog(\"details\", ref Open)) { Calls++; } After++; } }";
        CSharpCompilation fixedCompilation = await FixAsync(source, "CUI003");
        DrawFn draw = DrawFrom(fixedCompilation);
        Type probe = draw.Method.DeclaringType!;
        using HeadlessApp app = HeadlessApp.Start(draw, 480, 320);
        Assert.Empty(app.Faults);
        Assert.Equal(0, probe.GetField("Calls")!.GetValue(null));
        Assert.Equal(1, probe.GetField("After")!.GetValue(null));
    }

    [Fact]
    public async Task AGeneratedScopeNameDoesNotShadowAnUnusedParameterOrALaterLocal()
    {
        string source = Prologue + "public static class Probe { public static void Draw(Ui ui, int scope) { " +
            "ui.Column(); int scope1 = 1; ui.Text($\"{scope1}\"); } }";
        await FixAsync(source, "CUI002");
    }

    [Fact]
    public async Task AGuardThatWouldRemoveTheOnlyReturnIsNotOffered()
    {
        string source = Prologue + "public static class Probe { public static bool Open; public static int Count(Ui ui) { " +
            "using var dialog = ui.Dialog(\"details\", ref Open); return 7; } }";
        using AdhocWorkspace workspace = new();
        Document document = DocumentFor(workspace, source);
        Diagnostic diagnostic = Assert.Single((await AnalyzeAsync(document)).Where(d => d.Id == "CUI003"));
        List<CodeAction> actions = new();
        await new ScopeCodeFixProvider().RegisterCodeFixesAsync(
            new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None));
        Assert.Empty(actions);
    }

    [Theory]
    [InlineData("for (int i = 0; i < 3; i++)", "i")]
    [InlineData("foreach (int i in new[] { 0, 1, 2 })", "i")]
    public async Task KeyingARepeatedWidgetGivesEveryRowItsOwnState(string loop, string key)
    {
        string source = Prologue + "public static class Probe { public static void Draw(Ui ui) { string[] names = [\"a\", \"b\", \"c\"]; " +
            loop + " { ui.Input(\"name\", ref names[i]); } } }";
        CSharpCompilation fixedCompilation = await FixAsync(source, "CUI004");
        string fixedText = fixedCompilation.SyntaxTrees.Single().ToString();
        Assert.Contains($"using (ui.Id({key}))", fixedText, StringComparison.Ordinal);
        // The wrap must not drop or duplicate what the loop drew.
        using HeadlessApp app = HeadlessApp.Start(DrawFrom(fixedCompilation), 480, 320);
        Assert.Empty(app.Faults);
        SemanticNode[] inputs = app.Tree.Descendants().Where(n => n.Kind == "Input" && n.Text == "name").ToArray();
        Assert.Equal(3, inputs.Length);
        Assert.Equal(3, inputs.Select(n => n.Id).Distinct().Count());
        app.Frame();
        Assert.Empty(app.Faults);
    }

    [Fact]
    public async Task AWhileLoopHasNoPerRowKeySoItsConstantIdIsNotRewritten()
    {
        string source = Prologue + "public static class Probe { public static void Draw(Ui ui) { int i = 0; string text = \"\"; " +
            "while (i++ < 3) { ui.Input(\"name\", ref text); } } }";
        using AdhocWorkspace workspace = new();
        Document document = DocumentFor(workspace, source);
        Diagnostic diagnostic = Assert.Single((await AnalyzeAsync(document)).Where(d => d.Id == "CUI004"));
        List<CodeAction> actions = new();
        await new WidgetIdCodeFixProvider().RegisterCodeFixesAsync(
            new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None));
        Assert.Empty(actions);
    }

    [Fact]
    public async Task KeyingAUsingDeclarationKeepsItsChildrenInTheContainer()
    {
        string source = Prologue + "public static class Probe { public static float Ratio = .5f; public static void Draw(Ui ui) { " +
            "for (int i = 0; i < 2; i++) { using var split = ui.Split(\"row\", ref Ratio); ui.Button($\"child{i}\"); } } }";
        CSharpCompilation fixedCompilation = await FixAsync(source, "CUI004");
        using HeadlessApp app = HeadlessApp.Start(DrawFrom(fixedCompilation), 480, 320);
        SemanticNode[] children = app.Tree.Descendants().Where(n => n.Kind == "Button").ToArray();
        Assert.Equal(2, children.Length);
        Assert.All(children, child => Assert.Equal("Split", child.Parent!.Kind));
        SemanticNode[] splits = app.Tree.Descendants().Where(n => n.Kind == "Split").ToArray();
        Assert.Equal(2, splits.Select(n => n.Id).Distinct().Count());
        app.Frame();
        Assert.Empty(app.Faults);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("@event")]
    public async Task TheIdScopeUsesTheReceiverOfTheReportedWidget(string receiver)
    {
        string source = Prologue + "public static class Probe { public static void Draw(Ui ui, Ui " + receiver + ") { " +
            "for (int i = 0; i < 3; i++) { " + receiver + ".Button(\"same\"); } } }";
        CSharpCompilation fixedCompilation = await FixAsync(source, "CUI004");
        Assert.Contains($"using ({receiver}.Id(i))", fixedCompilation.SyntaxTrees.Single().ToString(), StringComparison.Ordinal);
        DrawTwo draw = Emit(fixedCompilation).GetType("Probe")!.GetMethod("Draw")!.CreateDelegate<DrawTwo>();
        using CuiSurface first = CuiSurface.Create(480, 320);
        using CuiSurface second = CuiSurface.Create(480, 320);
        first.RecordWidgets = second.RecordWidgets = true;
        first.BeginFrame();
        second.BeginFrame();
        draw(first.Ui, second.Ui);
        second.EndFrame();
        first.EndFrame();
        Assert.Empty(first.Widgets);
        Assert.Equal(3, second.Widgets.Count);
        Assert.Equal(3, second.Widgets.Select(w => w.Id).Distinct().Count());
        Assert.Empty(first.Faults);
        Assert.Empty(second.Faults);
    }

    private delegate void DrawTwo(Ui first, Ui second);

    [Theory]
    [InlineData("for (int i = 0; i < 3; i++) {", "}")]
    [InlineData("int i = 0; for (i = 0; i < 3; i++) {", "}")]
    [InlineData("for (int @event = 0; @event < 3; @event++) {", "}")]
    public async Task OnlyAChangingCounterIsUsedAsTheForLoopKey(string before, string after)
    {
        string source = Prologue + "public static class Probe { public static void Draw(Ui ui) { " +
            before + " ui.Button(\"same\"); " + after + " } }";
        await FixAsync(source, "CUI004");
    }

    [Theory]
    [InlineData("int i = 0; for (int key = 42; i < 3; i++) {")]
    [InlineData("for (int i = 0; i < 3;) {")]
    [InlineData("for (int i = 0; i < 2; i++) { for (int j = 0; j < 3; j++) {", "} }")]
    [InlineData("int i = 0; do {", "} while (i++ < 3);")]
    public async Task ALoopWithoutAnUnambiguousChangingKeyHasNoFix(string before, string after = "}")
    {
        string source = Prologue + "public static class Probe { public static void Draw(Ui ui) { " +
            before + " ui.Button(\"same\"); " + after + " } }";
        using AdhocWorkspace workspace = new();
        Document document = DocumentFor(workspace, source);
        Compilation compilation = (await document.Project.GetCompilationAsync())!;
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Diagnostic diagnostic = Assert.Single(await AnalyzeAsync(document), d => d.Id == "CUI004");
        List<CodeAction> actions = new();
        await new WidgetIdCodeFixProvider().RegisterCodeFixesAsync(
            new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None));
        Assert.Empty(actions);
    }

    private static async Task<CSharpCompilation> FixAsync(string source, string id)
    {
        using AdhocWorkspace workspace = new();
        Document document = DocumentFor(workspace, source);
        Compilation compilation = (await document.Project.GetCompilationAsync())!;
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Diagnostic diagnostic = (await AnalyzeAsync(document)).First(d => d.Id == id);
        CodeFixProvider provider = id switch
        {
            "CUI004" => new WidgetIdCodeFixProvider(),
            _ => new ScopeCodeFixProvider(),
        };
        List<CodeAction> actions = new();
        await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None));
        CodeAction action = Assert.Single(actions);
        ImmutableArray<CodeActionOperation> operations = await action.GetOperationsAsync(CancellationToken.None);
        ApplyChangesOperation change = Assert.Single(operations.OfType<ApplyChangesOperation>());
        Document fixedDocument = change.ChangedSolution.GetDocument(document.Id)!;
        fixedDocument = await Formatter.FormatAsync(fixedDocument);
        CSharpCompilation fixedCompilation = (CSharpCompilation)(await fixedDocument.Project.GetCompilationAsync())!;
        Assert.Empty(fixedCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.DoesNotContain(await AnalyzeAsync(fixedDocument), d => d.Id is "CUI002" or "CUI003" or "CUI004");
        return fixedCompilation;
    }

    private static Document DocumentFor(AdhocWorkspace workspace, string source)
    {
        Project project = workspace.AddProject("CodeFixProbe" + Guid.NewGuid().ToString("N"), LanguageNames.CSharp)
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.CSharp14))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithMetadataReferences(AnalyzerTests.References);
        return project.AddDocument("Probe.cs", source);
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(Document document) =>
        await (await document.Project.GetCompilationAsync())!.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new ScopeAnalyzer(), new FrameAnalyzer(), new WidgetIdAnalyzer())).GetAnalyzerDiagnosticsAsync();

    private static Assembly Emit(CSharpCompilation compilation)
    {
        using MemoryStream image = new();
        EmitResult result = compilation.Emit(image);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return Assembly.Load(image.ToArray());
    }

    private static DrawFn DrawFrom(CSharpCompilation compilation) => Emit(compilation).GetType("Probe")!.GetMethod("Draw")!.CreateDelegate<DrawFn>();
}
