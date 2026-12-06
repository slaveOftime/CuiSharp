using System.Diagnostics;
using System.Text.Json.Nodes;

namespace CuiSharp.Tests;

/// <summary>
/// The sync runbook uses tools/api-diff.cs to read CUI's own export instead of scanning headers.
/// These fixtures pin the part that matters: declaration sets, fields, docs and array entries.
/// </summary>
public class CuiApiJsonDiffTests
{
    [Fact]
    public void TheDiffReportsAddedRemovedAndChangedFunctions()
    {
        using Fixture fixture = new();
        JsonNode old = Base();
        old["functions"]!["cui_a"] = Function("bool");
        old["functions"]!["cui_b"] = Function("bool");
        JsonNode next = Base();
        next["functions"]!["cui_a"] = Function("int");
        next["functions"]!["cui_c"] = Function("bool");

        (int code, string output) = Run("-From", fixture.Write("old.json", old), "-To", fixture.Write("new.json", next));

        Assert.Equal(0, code);
        Assert.Contains("functions: +1 -1 ~1", output, StringComparison.Ordinal);
        Assert.Contains("  + cui_c", output, StringComparison.Ordinal);
        Assert.Contains("  - cui_b", output, StringComparison.Ordinal);
        Assert.Contains("  ~ cui_a", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDiffReadsFieldsDocsAndArrayEntries()
    {
        using Fixture fixture = new();
        JsonNode old = Base();
        old["functions"]!["cui_a"] = Function("bool");
        old["opts_structs"]!["cui_x_opts"] = Options(false);
        old["icons"] = new JsonArray(Icon(1));
        JsonNode next = Base();
        next["functions"]!["cui_a"] = Function("bool", "a new doc");
        next["opts_structs"]!["cui_x_opts"] = Options(true);
        next["icons"] = new JsonArray(Icon(2));

        (int code, string output) = Run("-From", fixture.Write("old.json", old), "-To", fixture.Write("new.json", next));

        Assert.Equal(0, code);
        Assert.Contains("functions: +0 -0 ~1", output, StringComparison.Ordinal);
        Assert.Contains("opts_structs: +0 -0 ~1", output, StringComparison.Ordinal);
        Assert.Contains("  ~ cui_x_opts", output, StringComparison.Ordinal);
        Assert.Contains("icons: +0 -0 ~1", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInsertionInAnUnnamedEnumOrCategoryDoesNotCascade()
    {
        using Fixture fixture = new();
        JsonNode old = Base();
        old["unnamed_enums"] = new JsonArray(
            UnnamedEnum("CUI_A1", "CUI_A2"),
            UnnamedEnum("CUI_C1", "CUI_C2"));
        old["categories"] = new JsonArray(
            Category("basics", "Basics"),
            Category("actions", "Actions"));
        JsonNode next = Base();
        next["unnamed_enums"] = new JsonArray(
            UnnamedEnum("CUI_A1", "CUI_A2"),
            UnnamedEnum("CUI_B1", "CUI_B2"),
            UnnamedEnum("CUI_C1", "CUI_C2"));
        next["categories"] = new JsonArray(
            Category("basics", "Basics"),
            Category("actions", "Actions and input"));

        (int code, string output) = Run("-From", fixture.Write("old.json", old), "-To", fixture.Write("new.json", next));

        Assert.Equal(0, code);
        Assert.Contains("unnamed_enums: +1 -0 ~0", output, StringComparison.Ordinal);
        Assert.Contains("  + CUI_B1", output, StringComparison.Ordinal);
        Assert.Contains("categories: +0 -0 ~1", output, StringComparison.Ordinal);
        Assert.Contains("  ~ actions", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDiffReadsConstantsAndTypedefs()
    {
        using Fixture fixture = new();
        JsonNode old = Base();
        old["constants"]!["CUI_A"] = Constant(1);
        old["typedefs"]!["cui_a"] = Typedef("int");
        JsonNode next = Base();
        next["constants"]!["CUI_A"] = Constant(1);
        next["constants"]!["CUI_B"] = Constant(2);
        next["typedefs"]!["cui_a"] = Typedef("uint32_t");

        (int code, string output) = Run("-From", fixture.Write("old.json", old), "-To", fixture.Write("new.json", next));

        Assert.Equal(0, code);
        Assert.Contains("constants: +1 -0 ~0", output, StringComparison.Ordinal);
        Assert.Contains("  + CUI_B", output, StringComparison.Ordinal);
        Assert.Contains("typedefs: +0 -0 ~1", output, StringComparison.Ordinal);
        Assert.Contains("  ~ cui_a", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AnIdenticalApiReportsNoChanges()
    {
        using Fixture fixture = new();
        string path = fixture.Write("same.json", Base());

        (int code, string output) = Run("-From", path, "-To", path);

        Assert.Equal(0, code);
        Assert.Contains("no API changes", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingExportFailsWithAUsefulMessage()
    {
        using Fixture fixture = new();
        string path = fixture.Write("old.json", Base());

        (int code, string output) = Run("-From", path, "-To", Path.Combine(fixture.Root, "missing.json"));

        Assert.NotEqual(0, code);
        Assert.Contains("api-diff:", output, StringComparison.Ordinal);
    }

    private static JsonNode Base() => JsonNode.Parse(
        """
        {
          "schema_version": 1,
          "cui_version": "1.5.0",
          "headers": [],
          "functions": {},
          "calls": {},
          "opts_structs": {},
          "data_structs": {},
          "enums": {},
          "unnamed_enums": [],
          "constants": {},
          "typedefs": {},
          "colors": [],
          "icons": [],
          "pages": {},
          "categories": []
        }
        """)!;

    private static JsonObject Function(string returns, string doc = "") => new()
    {
        ["params"] = new JsonArray(),
        ["returns"] = returns,
        ["variadic"] = false,
        ["deprecated"] = false,
        ["doc"] = doc,
        ["summary"] = "",
        ["header"] = "include/cui/cui.h",
        ["section"] = "Test",
    };

    private static JsonObject Options(bool withPlain) => new()
    {
        ["header"] = "include/cui/cui.h",
        ["doc"] = "",
        ["fields"] = withPlain
            ? new JsonArray(new JsonObject
            {
                ["name"] = "plain",
                ["type"] = "bool",
                ["default"] = null,
                ["doc"] = "no surface",
            })
            : new JsonArray(),
    };

    private static JsonObject Icon(int codepoint) => new()
    {
        ["name"] = "CUI_ICON_A",
        ["lucide"] = "a",
        ["codepoint"] = codepoint,
    };

    private static JsonObject UnnamedEnum(string first, string second) => new()
    {
        ["doc"] = "",
        ["header"] = "include/cui/cui.h",
        ["values"] = new JsonArray(EnumValue(first), EnumValue(second)),
    };

    private static JsonObject EnumValue(string name) => new()
    {
        ["name"] = name,
        ["value"] = 1,
        ["doc"] = "",
    };

    private static JsonObject Category(string id, string title) => new()
    {
        ["id"] = id,
        ["title"] = title,
    };

    private static JsonObject Constant(int value) => new()
    {
        ["header"] = "include/cui/cui.h",
        ["definition"] = value.ToString(),
        ["value"] = value,
    };

    private static JsonObject Typedef(string type) => new()
    {
        ["header"] = "include/cui/cui.h",
        ["declaration"] = "typedef " + type + " cui_a;",
        ["kind"] = "alias",
        ["type"] = type,
        ["doc"] = "",
    };

    private static (int Code, string Output) Run(params string[] arguments)
    {
        ProcessStartInfo info = new("dotnet")
        {
            WorkingDirectory = TestPaths.RepositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.ArgumentList.Add("run");
        info.ArgumentList.Add("tools/api-diff.cs");
        info.ArgumentList.Add("--");
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(info)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(120_000), "tools/api-diff.cs did not exit within 120 s");
        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("cui-api-json-diff-").FullName;

        public string Write(string name, JsonNode node)
        {
            string path = Path.Combine(Root, name);
            File.WriteAllText(path, node.ToJsonString());
            return path;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
