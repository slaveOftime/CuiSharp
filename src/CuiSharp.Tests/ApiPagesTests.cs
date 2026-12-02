using System.Text.Json;
using CuiSharp.Tools;

namespace CuiSharp.Tests;

/// <summary>
/// The generated widget pages (<c>skills/cui-dotnet/api/*.md</c> except Options and Records, which
/// bindgen writes) are rendered by <c>tools/export-api.cs</c> from the catalog and the page plan
/// bindgen wrote. Three artifacts, one promise: what a page shows is what the catalog carries and
/// what the plan grouped — so these tests read the checked-in files back and compare them, per
/// signature and per summary. A page edited by hand, a catalog regenerated without the pages, or
/// a plan drifted from the assembly is a red test here rather than a quiet disagreement between
/// <c>dotnet cui api</c> and <c>dotnet cui docs</c>.
/// </summary>
public class ApiPagesTests
{
    private static readonly Lazy<ApiCatalog> Catalog = new(() => ApiCatalog.Load(
        File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot, "skills", "cui-dotnet", "api", "catalog.json"))));

    private static string ApiDir => Path.Combine(TestPaths.RepositoryRoot, "skills", "cui-dotnet", "api");

    private static List<(string File, string Title, List<string> Widgets)> Plan()
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot, "bindings", "docs-plan.json")));
        List<(string File, string Title, List<string> Widgets)> pages = new();
        foreach (JsonElement page in document.RootElement.GetProperty("pages").EnumerateArray())
        {
            string file = page.GetProperty("file").GetString()!;
            string title = page.GetProperty("title").GetString()!;
            List<string> widgets = new();
            foreach (JsonElement widget in page.GetProperty("widgets").EnumerateArray())
            {
                widgets.Add(widget.GetProperty("name").GetString()!);
            }

            pages.Add((file, title, widgets));
        }

        return pages;
    }

    /// <summary>Every page the plan names exists, carries its title, and names its planned widgets.</summary>
    [Fact]
    public void EveryPlannedPageExistsAndNamesItsWidgets()
    {
        foreach ((string file, string title, List<string> widgets) in Plan())
        {
            string path = Path.Combine(ApiDir, file + ".md");
            Assert.True(File.Exists(path), $"the plan names page {file}, but the skill folder has no such page");

            string text = File.ReadAllText(path);
            Assert.StartsWith("# " + title, text.TrimStart(), StringComparison.Ordinal);
            List<string> missing = widgets.Where(w => !text.Contains($"## `{w}`", StringComparison.Ordinal)).ToList();
            Assert.True(missing.Count == 0, $"{file}.md is missing sections for: {string.Join(", ", missing)}");
        }
    }

    /// <summary>
    /// The acceptance rule for a page's body: every signature it shows is a member of `Ui` in the
    /// catalog, and the summary under it is the summary the catalog carries for that member. This
    /// is the paragraph a reader acts on; when the two disagree, one of them is wrong.
    /// </summary>
    [Fact]
    public void EverySignatureAPageShowsIsInTheCatalogWithTheSameSummary()
    {
        CatalogType ui = Catalog.Value.Types.Single(t => t.Name == "CuiSharp.Ui");
        List<string> problems = [];

        foreach (string file in Directory.EnumerateFiles(ApiDir, "*.md")
                     .Select(f => Path.GetFileName(f)!)
                     .Where(f => f != "Options.md" && f != "Records.md")
                     .OrderBy(f => f, StringComparer.Ordinal))
        {
            string[] lines = File.ReadAllLines(Path.Combine(ApiDir, file));
            for (int i = 0; i < lines.Length; i++)
            {
                if (!lines[i].StartsWith("## `", StringComparison.Ordinal))
                {
                    continue;
                }

                string name = lines[i]["## `".Length..].TrimEnd('`');

                // The signatures of one section, then the summary line under each.
                List<(string Signature, string Summary)> blocks = new();
                for (int j = i + 1; j < lines.Length && !lines[j].StartsWith("## `", StringComparison.Ordinal); j++)
                {
                    if (lines[j] != "```csharp")
                    {
                        continue;
                    }

                    int close = Array.FindIndex(lines, j + 1, l => l == "```");
                    Assert.True(close > j, $"{file}: section {name} has an unterminated signature block");
                    string signature = lines[j + 1];
                    string summary = "";
                    int at = close + 1;
                    while (at < lines.Length && lines[at].Length == 0)
                    {
                        at++;
                    }

                    if (at < lines.Length && !lines[at].StartsWith("## `", StringComparison.Ordinal)
                        && !lines[at].StartsWith("```", StringComparison.Ordinal))
                    {
                        summary = lines[at];
                    }

                    blocks.Add((signature, summary));
                    i = close;
                }

                if (blocks.Count == 0)
                {
                    problems.Add($"{file}: section {name} shows no signature");
                    continue;
                }

                foreach ((string signature, string summary) in blocks)
                {
                    string bare = signature.StartsWith("public ", StringComparison.Ordinal) ? signature["public ".Length..] : signature;
                    CatalogMember? member = ui.Members.FirstOrDefault(m =>
                        (m.Kind is "extension" or "method" or "property")
                        && (m.Signature == bare || m.Signature == signature));
                    if (member is null)
                    {
                        problems.Add($"{file}: {name} shows `{signature}`, which the catalog does not carry on Ui");
                        continue;
                    }

                    if (member.Summary != summary)
                    {
                        problems.Add($"{file}: {name} summary is \"{summary}\" but the catalog carries \"{member.Summary}\"");
                    }
                }
            }
        }

        Assert.True(problems.Count == 0, "the generated pages disagree with the catalog:\n  " + string.Join("\n  ", problems));
    }

    /// <summary>
    /// Nothing on `Ui` is undocumented: every extension, method and property the catalog carries
    /// appears on a planned page or on the hand-written `Ui` page. A member added to the framework
    /// without a doc page is invisible to `dotnet cui docs search` — this is the test that fails.
    /// </summary>
    [Fact]
    public void EveryMemberOfUiAppearsOnAGeneratedPage()
    {
        HashSet<string> shown = new(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(ApiDir, "*.md"))
        {
            if (Path.GetFileName(file) is "Options.md" or "Records.md")
            {
                continue;
            }

            foreach (string line in File.ReadLines(file))
            {
                if (line.StartsWith("```csharp", StringComparison.Ordinal) == false && line.StartsWith("public ", StringComparison.Ordinal))
                {
                    shown.Add(line["public ".Length..]);
                }
            }
        }

        CatalogType ui = Catalog.Value.Types.Single(t => t.Name == "CuiSharp.Ui");
        List<string> missing = ui.Members
            .Where(m => m.Kind is "extension" or "method" or "property")
            .Where(m => !shown.Contains(m.Signature) && !shown.Contains(m.Signature["public ".Length..]))
            .Select(m => m.Signature)
            .ToList();
        Assert.True(missing.Count == 0, "Ui members documented on no generated page: " + string.Join("; ", missing));
    }
}
