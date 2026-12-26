using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CuiSharp.Tests;

public class StableApiCompilerTests
{
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(Ui).Assembly.Location).Distinct()
            .Select(path => MetadataReference.CreateFromFile(path)).ToArray();

    [Fact]
    public void AConsumerUsesDirectUiMembersAndTheSmallRenderingContract()
    {
        Assert.Empty(Errors("""
            using CuiSharp;
            using CuiSharp.Rendering;
            public unsafe class Consumer
            {
                public void Frame(Ui ui)
                {
                    using var table = ui.Table("rows", [new TableColumn("Name")]);
                    if (table) { ui.TableRow(false); ui.TableCellText("row"); }
                    float[] slices = [2, 3, 5];
                    string[] labels = ["two", "three", "five"];
                    ui.DonutChart("pie", slices.AsSpan(1), labels.AsSpan(1));
                    int[] order = [0, 1];
                    using var list = ui.Reorder("list", order);
                    using (ui.ReorderItem(0)) { ui.Text("row"); }
                    list.Finish();
                }
                public DrawData Read(CuiSurface surface) => *(DrawData*)surface.GetDrawData();
                public CuiSurface Create(in RendererCallbacks renderer) => CuiSurface.CreateGpu(64, 64, renderer);
                public void Platform(CuiSurface surface, in PlatformCallbacks platform) => surface.SetPlatform(platform);
            }
            """));
    }

    [Theory]
    [InlineData("CuiSharp.Interop.Native")]
    [InlineData("CuiSharp.Interop.NativeBox")]
    [InlineData("CuiSharp.WidgetRecorder")]
    public void RawContextWidgetAndRecorderPlumbingAreNotConsumerApi(string type)
    {
        Assert.Contains(Errors($"public class Consumer {{ public System.Type Read() => typeof({type}); }}"),
            error => error.Id == "CS0122");
    }

    [Fact]
    public void ReorderIsStackOnlyAndMustBeDisposedLikeOtherScopes()
    {
        Assert.Contains(Errors("public class Consumer { CuiSharp.ReorderScope saved; }"), error => error.Id == "CS8345");
    }

    private static Diagnostic[] Errors(string source)
    {
        CSharpCompilation compilation = CSharpCompilation.Create("ExternalConsumer",
            [CSharpSyntaxTree.ParseText("using System;\n" + source, new CSharpParseOptions(LanguageVersion.CSharp14))], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        return compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
    }
}
