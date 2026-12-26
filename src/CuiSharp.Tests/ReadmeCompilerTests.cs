using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CuiSharp.Tests;

public class ReadmeCompilerTests
{
    [Fact]
    public void AllReadmeCSharpRecipesCompileAgainstTheShippedApi()
    {
        string readme = File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot, "README.md"));
        MatchCollection examples = Regex.Matches(readme, @"(?m)^```csharp\r?\n(?<code>[\s\S]*?)^```");
        Assert.Equal(5, examples.Count);
        string[] wrappers =
        [
            "{code}",
            "using CuiSharp; class Recipe { bool open, pinned; string draft = \"\"; int tone; string[] Tones = [\"Light\"]; void Save() {} void Draw(Ui ui) { {code} } }",
            "{code}",
            "{code}",
            "using CuiSharp; using CuiSharp.Hosting; using CuiSharp.Testing; using Xunit; object service = new(); {code} sealed class TodoPage(object service) : Component { public string Draft = \"\"; protected override void Draw(Ui ui) { ui.Input(\"draft\", ref Draft); ui.Button(\"Add\"); } }",
        ];
        IEnumerable<MetadataReference> references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Concat([typeof(Ui).Assembly.Location, typeof(CuiSharp.Testing.TestApp).Assembly.Location, typeof(Assert).Assembly.Location])
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => MetadataReference.CreateFromFile(path));
        for (int i = 0; i < examples.Count; i++)
        {
            string code = wrappers[i].Replace("{code}", examples[i].Groups["code"].Value, StringComparison.Ordinal);
            CSharpCompilation compilation = CSharpCompilation.Create("Readme" + i,
                [CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview))], references,
                new CSharpCompilationOptions(i is 0 or 4 ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable));
            Diagnostic[] errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, $"README recipe {i + 1}: {string.Join(Environment.NewLine, errors.Select(d => d.ToString()))}");
        }
    }
}
