#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property LangVersion=latest
#:property PublishAot=false
#:property NoWarn=$(NoWarn);CA2266

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;

// Diffs CUI's public API between two revisions using CUI's own export, tools/export_api.py.
//
// The exporter writes cui-api.json: every call, C function, options/data struct field, enum value,
// typedef, constant, color and icon, with the header documentation attached. That is a better delta
// than scanning headers with regexes, because a moved declaration or a reformatted comment is not an
// API change. It does not replace `regen -Plan`: the JSON has C type strings but no ABI layout or
// ownership semantics, which are the decisions bindgen still has to make.
//
// -From/-To accept a JSON file, or a revision in native/CUI. A revision is exported first: its
// source is fetched with `git archive` into artifacts/api-diff/<short-rev> and the upstream script
// runs there. Python 3.8+ is the only extra tool needed.
//
//   dotnet run tools/api-diff.cs -- -From cac9b7d -To 094e16c
//   dotnet run tools/api-diff.cs -- -From artifacts/a.json -To artifacts/b.json

try
{
    return ApiDiff.Run(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine("api-diff: " + ex.Message);
    return 1;
}

internal static class ApiDiff
{
    private const string Help = """
        Lists what CUI's public API gained, lost or changed between two revisions.

        Usage:
          dotnet run tools/api-diff.cs -- -From <rev|file> -To <rev|file> [options]

        Options:
          -From <rev|file>     Old revision or an existing cui-api.json.
          -To <rev|file>       New revision or an existing cui-api.json.
          -Submodule <path>    CUI checkout for revisions (default native/CUI).
          -OutDir <path>       Where exported JSON is staged (default artifacts/api-diff).
          -h, --help           Show this help.
        """;

    // Sections the upstream exporter writes. An unknown key is ignored: schema_version only rises
    // for breaking changes, and new keys should not break an older reader.
    private static readonly string[] Sections =
    [
        "functions", "calls", "opts_structs", "data_structs", "enums",
        "unnamed_enums", "constants", "typedefs", "colors", "icons", "pages", "categories"
    ];

    public static int Run(string[] args)
    {
        string from = "";
        string to = "";
        string submodule = "native/CUI";
        string outDir = "artifacts/api-diff";

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "-from":
                    from = Value(args, ref i);
                    break;
                case "-to":
                    to = Value(args, ref i);
                    break;
                case "-submodule":
                    submodule = Value(args, ref i);
                    break;
                case "-outdir":
                    outDir = Value(args, ref i);
                    break;
                case "-h":
                case "--help":
                    Console.WriteLine(Help);
                    return 0;
                default:
                    throw new InvalidOperationException($"api-diff: unknown argument {args[i]}");
            }
        }

        if (from.Length == 0 || to.Length == 0)
        {
            throw new InvalidOperationException("api-diff: both -From and -To are required");
        }

        string root = FindRepoRoot();
        string fromPath = Resolve(from, root, submodule, outDir);
        string toPath = Resolve(to, root, submodule, outDir);

        using JsonDocument oldDoc = JsonDocument.Parse(File.ReadAllText(fromPath));
        using JsonDocument newDoc = JsonDocument.Parse(File.ReadAllText(toPath));

        Console.WriteLine($"CUI API: {Version(oldDoc)} -> {Version(newDoc)}");

        int changes = 0;
        foreach (string section in Sections)
        {
            Dictionary<string, string> oldEntries = Entries(oldDoc.RootElement, section);
            Dictionary<string, string> newEntries = Entries(newDoc.RootElement, section);

            string[] added = newEntries.Keys.Except(oldEntries.Keys).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            string[] removed = oldEntries.Keys.Except(newEntries.Keys).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            string[] changed = oldEntries.Keys.Intersect(newEntries.Keys)
                .Where(k => oldEntries[k] != newEntries[k])
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToArray();

            if (added.Length == 0 && removed.Length == 0 && changed.Length == 0)
            {
                continue;
            }

            Console.WriteLine($"{section}: +{added.Length} -{removed.Length} ~{changed.Length}");
            foreach (string name in added)
            {
                Console.WriteLine($"  + {name}");
            }

            foreach (string name in removed)
            {
                Console.WriteLine($"  - {name}");
            }

            foreach (string name in changed)
            {
                Console.WriteLine($"  ~ {name}");
            }

            changes += added.Length + removed.Length + changed.Length;
        }

        if (changes == 0)
        {
            Console.WriteLine("no API changes");
        }

        return 0;
    }

    private static string Value(string[] args, ref int index)
    {
        if (++index >= args.Length)
        {
            throw new InvalidOperationException($"api-diff: {args[index - 1]} needs a value");
        }
        return args[index];
    }

    private static string Version(JsonDocument doc)
    {
        return doc.RootElement.TryGetProperty("cui_version", out JsonElement v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()!
            : "unknown";
    }

    private static Dictionary<string, string> Entries(JsonElement root, string section)
    {
        Dictionary<string, string> entries = new(StringComparer.Ordinal);
        if (!root.TryGetProperty(section, out JsonElement value))
        {
            throw new InvalidOperationException($"api-diff: the JSON has no '{section}' section");
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in value.EnumerateObject())
            {
                entries[property.Name] = JsonSerializer.Serialize(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in value.EnumerateArray())
            {
                entries[ArrayKey(section, item, index)] = JsonSerializer.Serialize(item);
                index++;
            }
        }
        else
        {
            throw new InvalidOperationException($"api-diff: '{section}' is not an object or an array");
        }

        return entries;
    }

    // Arrays are keyed by the identity that survives an insertion above them: a named declaration's
    // name, an unnamed enum's first value, a category's id. Index keys would turn one insertion into
    // a cascade of changes for every later entry.
    private static string ArrayKey(string section, JsonElement item, int index)
    {
        string? key = section switch
        {
            "unnamed_enums" => FirstValueName(item),
            "categories" => StringProperty(item, "id"),
            _ => StringProperty(item, "name"),
        };

        return key ?? $"[{index}]";
    }

    private static string? FirstValueName(JsonElement item)
    {
        return item.ValueKind == JsonValueKind.Object &&
               item.TryGetProperty("values", out JsonElement values) &&
               values.ValueKind == JsonValueKind.Array &&
               values.GetArrayLength() > 0
            ? StringProperty(values[0], "name")
            : null;
    }

    private static string? StringProperty(JsonElement item, string name)
    {
        return item.ValueKind == JsonValueKind.Object &&
               item.TryGetProperty(name, out JsonElement value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string Resolve(string value, string root, string submodule, string outDir)
    {
        if (File.Exists(value))
        {
            return Path.GetFullPath(value);
        }

        string besideRoot = Path.GetFullPath(Path.Combine(root, value));
        if (File.Exists(besideRoot))
        {
            return besideRoot;
        }

        return Export(value, root, submodule, outDir);
    }

    private static string Export(string revision, string root, string submodule, string outDir)
    {
        string cui = Path.GetFullPath(Path.Combine(root, submodule));
        if (!File.Exists(Path.Combine(cui, "tools", "export_api.py")))
        {
            throw new InvalidOperationException($"api-diff: no CUI checkout at {cui}");
        }

        string shortRev = Run("git", ["-C", cui, "rev-parse", "--short", revision], cui).Output.Trim();
        if (shortRev.Length == 0)
        {
            throw new InvalidOperationException($"api-diff: cannot resolve {revision}");
        }

        string directory = Path.GetFullPath(Path.Combine(root, outDir, shortRev));
        Directory.CreateDirectory(directory);
        string archive = Path.Combine(directory, "source.tar");
        string json = Path.Combine(directory, "cui-api.json");

        Run("git", ["-C", cui, "archive", "--output=" + archive, revision], cui);
        Run("tar", ["-xf", archive, "-C", directory], directory);
        Run(Python(), ["tools/export_api.py", "-o", json], directory);
        return json;
    }

    private static string Python()
    {
        foreach (string candidate in new[] { "python3", "python" })
        {
            try
            {
                (int code, string _) = Run(candidate, ["--version"], Directory.GetCurrentDirectory());
                if (code == 0)
                {
                    return candidate;
                }
            }
            catch (Exception)
            {
                // Try the next name.
            }
        }
        throw new InvalidOperationException("api-diff: Python 3.8+ is needed for CUI's tools/export_api.py");
    }

    private static (int Code, string Output) Run(string executable, IEnumerable<string> arguments, string workingDirectory)
    {
        ProcessStartInfo start = new(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"api-diff: could not start {executable}");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        string output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{executable} failed: {output.Trim()}");
        }
        return (process.ExitCode, output);
    }

    private static string FindRepoRoot([CallerFilePath] string source = "")
    {
        // A file-based app on a Windows runner can hand [CallerFilePath] a synthetic root, so the
        // directory the command was started in wins. The source path is the fallback for a tool
        // invoked by absolute path from outside the repository.
        for (DirectoryInfo? dir = new(Environment.CurrentDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CuiSharp.slnx")))
            {
                return dir.FullName;
            }
        }

        string besideSource = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, ".."));
        if (File.Exists(Path.Combine(besideSource, "CuiSharp.slnx")))
        {
            return besideSource;
        }

        throw new InvalidOperationException("CuiSharp.slnx was not found above the current directory or beside the tool");
    }
}
