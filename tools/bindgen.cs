#:property PublishAot=false
#:property AllowUnsafeBlocks=true
#:package ClangSharp@20.1.2
#:package ClangSharp.Interop@20.1.2
// libclang itself. Windows is the development platform; the resolver below
// finds the matching runtime package from the NuGet cache on any OS.
#:package libclang.runtime.win-x64@20.1.2
#:package libclangsharp.runtime.win-x64@20.1.2

// CuiSharp binding generator.
//
// Reads the CUI C headers with libclang and emits every layer of the binding:
//
//   bindings/api.json                      intermediate representation (checked in)
//   src/CuiSharp/Interop/Native.g.cs       [LibraryImport] for every CUI_API function
//   src/CuiSharp/Interop/Structs.g.cs      blittable structs
//   src/CuiSharp/Interop/Enums.g.cs        enums
//   src/CuiSharp/Interop/Constants.g.cs    anonymous-enum flag values
//   src/CuiSharp/Icons.g.cs                icon glyph constants
//   src/CuiSharp.Tests/Abi.g.cs            size/offset assertions taken from libclang
//
// Usage (from the repository root):
//   dotnet run tools/bindgen.cs
//
// Nothing here is clever on purpose. An unsupported C construct stops the run
// and names the declaration, so every gap is explicit.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ClangSharp;
using ClangSharp.Interop;

bool selfTest = args.SequenceEqual(["--self-test"]);
bool planOnly = args.SequenceEqual(["--plan"]);
if (args.Length != 0 && !selfTest && !planOnly)
{
    throw new ArgumentException("Usage: dotnet run tools/bindgen.cs [--plan|--self-test]");
}

string root = FindRepoRoot(Environment.CurrentDirectory);
string includeDir = StageHeaders(root);
// Hermetic parsing: the C standard headers CUI needs come from tools/clang-include
// rather than whatever toolchain happens to be installed.
string clangInclude = Path.Combine(root, "tools", "clang-include");
string bindingsDir = Path.Combine(root, "bindings");
string overridesPath = Path.Combine(bindingsDir, "overrides.json");
Directory.CreateDirectory(bindingsDir);

Overrides overrides = File.Exists(overridesPath)
    ? JsonSerializer.Deserialize<Overrides>(File.ReadAllText(overridesPath), Json.Options) ?? new Overrides()
    : new Overrides();

// Where CUI documents itself when a header does not: the comment above the definition, and the
// comment it writes beside the declaration instead of above it.
ImplementationDocs sources = ImplementationDocs.Scan(Path.Combine(root, "native", "CUI", "src"));
string[] headers =
[
    Path.Combine(includeDir, "cui", "cui.h"),
    Path.Combine(includeDir, "cui", "cui_app.h"),
    Path.Combine(includeDir, "cui", "cui_render.h"),
];

sources = sources.WithBeside(headers);

HeaderReader reader = new(includeDir, clangInclude, overrides, sources);
foreach (string header in headers)
{
    reader.Read(header);
}

reader.ReadIcons(Path.Combine(includeDir, "cui", "cui_icons.h"));

Api api = reader.Build(overrides);
reader.Dispose();
Idiomatic idiomatic = new(api, overrides);
if (selfTest)
{
    BindgenChecks.Run(api, overrides);
    return 0;
}
string coverage = idiomatic.Coverage();
string[] pending = coverage.Split('\n').Where(line => line.StartsWith("PENDING ", StringComparison.Ordinal)).ToArray();
if (planOnly || pending.Length != 0)
{
    string baseline = Path.Combine(bindingsDir, "api.json");
    if (planOnly && File.Exists(baseline))
    {
        PrintFieldChanges(JsonSerializer.Deserialize<Api>(File.ReadAllText(baseline), Json.Options)!, api);
    }

    Console.WriteLine($"bindgen plan: {api.Functions.Length} non-variadic functions; {pending.Length} pending");
    foreach (string line in pending)
    {
        Console.WriteLine(line);
    }

    Console.WriteLine("No generated files written.");
    return pending.Length == 0 ? 0 : 1;
}
Write(Path.Combine(bindingsDir, "api.json"), JsonSerializer.Serialize(api, Json.Options));
Write(Path.Combine(root, "src", "CuiSharp", "Interop", "Native.g.cs"), Emit.Native(api));
Write(Path.Combine(root, "src", "CuiSharp", "Interop", "Structs.g.cs"), Emit.Structs(api, overrides, rendering: false));
Write(Path.Combine(root, "src", "CuiSharp", "Rendering", "DrawTypes.g.cs"), Emit.Structs(api, overrides, rendering: true));
Write(Path.Combine(root, "src", "CuiSharp", "Interop", "Enums.g.cs"), Emit.Enums(api, overrides));
Write(Path.Combine(root, "src", "CuiSharp", "Interop", "Constants.g.cs"), Emit.Constants(api, overrides));
Write(Path.Combine(root, "src", "CuiSharp", "Interop", "Provenance.g.cs"), Emit.Provenance(root));
Write(Path.Combine(root, "src", "CuiSharp", "Icons.g.cs"), Emit.Icons(api, includeDir));
Write(Path.Combine(root, "src", "CuiSharp.Tests", "Abi.g.cs"), Emit.AbiTests(api));
Write(Path.Combine(root, "src", "CuiSharp", "Ui", "Options.g.cs"), idiomatic.Options());
Write(Path.Combine(root, "src", "CuiSharp", "Ui", "Records.g.cs"), idiomatic.Records());
Write(Path.Combine(root, "src", "CuiSharp.Tests", "OptionMappings.g.cs"), idiomatic.OptionTests());
string uiDir = Path.Combine(root, "src", "CuiSharp", "Ui");
Dictionary<string, string> widgets = idiomatic.Widgets();
foreach ((string? module, string? code) in widgets)
{
    Write(Path.Combine(uiDir, module + ".g.cs"), code);
}

RemoveStaleOutputs(uiDir, "*.g.cs", widgets.Keys.Select(k => k + ".g.cs").Append("Options.g.cs").Append("Records.g.cs"),
    "// Generated by tools/bindgen.cs from native/CUI/include/cui/*.h.");
Write(Path.Combine(bindingsDir, "coverage.txt"), coverage);
// One home for everything a consumer reads: the skill folder is what the package ships, so the
// reference and the per-section pages are written there and link to each other relatively.
string bundle = Path.Combine(root, "skills", "cui-dotnet");
(string Path, string Text)[] docs = idiomatic.ApiDocs().ToArray();
foreach ((string? path, string? text) in docs)
{
    Write(Path.Combine(bundle, path), text);
}
// bindgen writes only the two structural pages it owns. The per-section widget pages are
// rendered from the BUILT assembly by tools/export-api.cs, guided by the plan written here,
// so the pages and `dotnet cui api` quote the same summaries from the same XML documentation.
RemoveStaleOutputs(Path.Combine(bundle, "api"), "*.md", docs.Select(d => Path.GetFileName(d.Path)),
    "Generated by `tools/bindgen.cs` from the CUI headers. Do not edit.");
Write(Path.Combine(bundle, "llms.txt"), idiomatic.LlmsTxt(ManualMembers.Scan(root)));
Write(Path.Combine(bindingsDir, "docs-plan.json"), idiomatic.DocsPlan());

Console.WriteLine($"{api.Functions.Length} functions, {api.Structs.Length} structs, {api.Enums.Length} enums, " +
                  $"{api.Constants.Length} constants, {api.Icons.Length} icons, {api.Skipped.Length} skipped");
foreach (string skipped in api.Skipped)
{
    Console.WriteLine("  skipped: " + skipped);
}

return 0;

static void RemoveStaleOutputs(string directory, string pattern, IEnumerable<string> current, string marker)
{
    HashSet<string> retained = current.ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (string path in Directory.EnumerateFiles(directory, pattern))
    {
        // Only retire files this emitter owns, never unrelated partials or docs.
        if (retained.Contains(Path.GetFileName(path)) ||
            !File.ReadLines(path).Take(4).Contains(marker, StringComparer.Ordinal))
        {
            continue;
        }

        File.Delete(path);
        Console.WriteLine($"removed obsolete generated file: {Path.GetFileName(path)}");
    }
}

static void PrintFieldChanges(Api before, Api after)
{
    Dictionary<string, StructModel> previous = before.Structs.ToDictionary(s => s.CName, StringComparer.Ordinal);
    foreach (StructModel current in after.Structs)
    {
        if (!previous.TryGetValue(current.CName, out StructModel? old))
        {
            continue;
        }

        Dictionary<string, FieldModel> oldFields = old.Fields.ToDictionary(f => f.CName, StringComparer.Ordinal);
        Dictionary<string, FieldModel> newFields = current.Fields.ToDictionary(f => f.CName, StringComparer.Ordinal);
        IEnumerable<string> changes = current.Fields.Where(f => !oldFields.ContainsKey(f.CName)).Select(f => "+" + f.CName)
            .Concat(old.Fields.Where(f => !newFields.ContainsKey(f.CName)).Select(f => "-" + f.CName))
            .Concat(current.Fields.Where(f => oldFields.TryGetValue(f.CName, out FieldModel? p) && p.CType != f.CType)
                .Select(f => $"{f.CName}: {oldFields[f.CName].CType} -> {f.CType}"));
        string details = string.Join(", ", changes);
        if (details.Length != 0)
        {
            Console.WriteLine($"fields {current.CName}: {details}");
        }
    }
}

static void Write(string path, string text)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);

    // Deterministic bytes: LF endings, no trailing whitespace lines.
    File.WriteAllText(path, text.Replace("\r\n", "\n").TrimEnd() + "\n");
}

static string FindRepoRoot(string start)
{
    for (DirectoryInfo? dir = new(start); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "CuiSharp.slnx")))
        {
            return dir.FullName;
        }
    }

    throw new InvalidOperationException("Run from inside the CuiSharp repository.");
}

/// <summary>
/// Stages the pinned submodule headers and applies <c>native/patches/*.patch</c>
/// so <c>bindgen</c> always parses the exact headers the native build compiles,
/// even on a clean checkout where <c>artifacts/native-src</c> does not exist yet.
/// </summary>
static string StageHeaders(string root)
{
    string upstream = Path.Combine(root, "native", "CUI", "include", "cui");
    string patchDir = Path.Combine(root, "native", "patches");
    string[] patches = Directory.Exists(patchDir)
        ? Directory.GetFiles(patchDir, "*.patch").OrderBy(p => p, StringComparer.Ordinal).ToArray()
        : [];
    if (patches.Length == 0)
    {
        return Path.Combine(root, "native", "CUI", "include");
    }

    string stageRoot = Path.Combine(root, "artifacts", "bindgen-headers");
    string stagedCui = Path.Combine(stageRoot, "include", "cui");
    if (Directory.Exists(stageRoot))
    {
        Directory.Delete(stageRoot, recursive: true);
    }

    Directory.CreateDirectory(stagedCui);
    foreach (string file in Directory.GetFiles(upstream))
    {
        File.Copy(file, Path.Combine(stagedCui, Path.GetFileName(file)), overwrite: true);
    }

    foreach (string patch in patches)
    {
        ProcessStartInfo psi = new("git")
        {
            WorkingDirectory = root,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("apply");
        psi.ArgumentList.Add("--directory=artifacts/bindgen-headers");
        psi.ArgumentList.Add("--include=artifacts/bindgen-headers/include/*");
        psi.ArgumentList.Add(patch);
        using Process proc = Process.Start(psi)!;
        string err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Failed to apply {Path.GetFileName(patch)}: {err}");
        }
    }

    return Path.Combine(stageRoot, "include");
}

/// <summary>
/// Comments that sit above a function's definition. Many CUI functions are declared with no
/// documentation at all and explained where they are implemented; a wrapper that only says
/// <c>cui_button_ex</c> makes a reader open the C source, which is the cost this removes.
/// </summary>
internal sealed class ImplementationDocs
{
    private readonly Dictionary<string, string> _comments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _beside = new(StringComparer.Ordinal);

    public static ImplementationDocs Scan(string directory)
    {
        ImplementationDocs docs = new();
        if (!Directory.Exists(directory))
        {
            return docs;
        }

        foreach (string file in Directory.EnumerateFiles(directory, "*.c", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}third_party{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            docs.Read(File.ReadAllLines(file));
        }

        return docs;
    }

    /// <summary>
    /// The comment CUI writes beside a declaration rather than above it:
    /// <c>CUI_API int cui_breadcrumb(...);   /* returns clicked index or -1 */</c>. libclang only
    /// attaches a leading comment to the declaration, so this one is read off the source line.
    /// </summary>
    public ImplementationDocs WithBeside(IEnumerable<string> headers)
    {
        foreach (string header in headers)
        {
            ReadBeside(File.ReadAllLines(header));
        }

        return this;
    }

    public string CommentFor(string function) =>
        _comments.TryGetValue(function, out string? text) ? text : "";

    public string BesideFor(string function) =>
        _beside.TryGetValue(function, out string? text) ? text : "";

    private void ReadBeside(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (!line.Contains("CUI_API", StringComparison.Ordinal))
            {
                continue;
            }

            // A declaration may wrap; the comment follows the `;` wherever that lands.
            StringBuilder text = new(line);
            for (int j = i + 1; j < Math.Min(lines.Length, i + 6) && !text.ToString().Contains(';', StringComparison.Ordinal); j++)
            {
                text.Append(' ').Append(lines[j]);
            }

            if (!text.ToString().Contains(';', StringComparison.Ordinal))
            {
                continue;
            }

            Match name = Regex.Match(text.ToString(), @"\b(cui_[a-z0-9_]+)\s*\(");
            Match comment = Regex.Match(text.ToString(), @";\s*/\*(?<c>.*?)\*/\s*$");
            if (!name.Success || !comment.Success)
            {
                continue;
            }

            string? prose = PublicNote(comment.Groups["c"].Value);
            if (prose is null || _beside.ContainsKey(name.Groups[1].Value))
            {
                continue;
            }

            _beside[name.Groups[1].Value] = prose;
        }
    }

    /// <summary>
    /// A comment as a sentence about the API, or null when it is written for us and not for a
    /// caller. CUI's sources carry notes to their next reader — `left to right in any interface:
    /// see cui__keep_ltr`, `keep the id stable so focus survives` — and a summary that says that
    /// tells an app developer nothing they can act on, while hiding the description the header
    /// would have supplied instead.
    /// </summary>
    private static string? PublicNote(string raw)
    {
        string text = Regex.Replace(raw.Replace("/*", " ").Replace("*/", " "), @"\s+", " ").Trim().TrimStart('*').Trim();
        return text.Contains("cui__", StringComparison.Ordinal) ? null : text.Length == 0 ? null : text;
    }

    private void Read(string[] lines)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];

            // A definition starts at column zero and opens a body; a prototype ends in `;`.
            if (line.Length == 0 || line[0] is ' ' or '	' or '/' or '*' or '#')
            {
                continue;
            }

            if (!line.Contains('(') || line.TrimEnd().EndsWith(';'))
            {
                continue;
            }

            string? name = FunctionName(line);
            if (name is null || _comments.ContainsKey(name))
            {
                continue;
            }

            string comment = CommentAbove(lines, i);
            if (comment.Length > 0)
            {
                _comments[name] = comment;
            }
        }
    }

    /// <summary>The CUI function a definition line defines, or null when it defines something else.</summary>
    private static string? FunctionName(string line)
    {
        int open = line.IndexOf('(');
        if (open <= 0)
        {
            return null;
        }

        int start = open;
        while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] == '_'))
        {
            start--;
        }

        string name = line[start..open];
        // `cui__x` is an internal helper: its comment describes implementation, not the API.
        return name.StartsWith("cui_", StringComparison.Ordinal) && name.Length > 4 && name[4] != '_' ? name : null;
    }

    /// <summary>A section banner: `/* ---- */` and the title bar under it describe a region, not a function.</summary>
    private static bool IsRule(string line)
    {
        if (line.Contains("---", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (char c in line)
        {
            if (c is not ('*' or '=' or '-' or '/' or ' '))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The block or line comments immediately above <paramref name="index"/>.</summary>
    private static string CommentAbove(string[] lines, int index)
    {
        List<string> collected = new();
        int i = index - 1;
        while (i >= 0)
        {
            string line = lines[i].Trim();
            if (line.Length == 0)
            {
                if (collected.Count > 0)
                {
                    break;
                }

                i--;
                continue;
            }

            if (line.StartsWith('*') || line.StartsWith("/*", StringComparison.Ordinal) || line.StartsWith("//", StringComparison.Ordinal))
            {
                collected.Add(CommentText(line));
                i--;
                continue;
            }

            break;
        }

        // A block with a rule in it is a section banner: it names a region of the file, and
        // attaching "Public" or "Chat" to a function documents nothing.
        if (collected.Exists(IsRule))
        {
            return "";
        }

        collected.Reverse();
        string text = string.Join(" ", collected.Where(l => l.Length > 0)).Trim();
        return PublicNote(text) ?? "";
    }

    /// <summary>
    /// One comment line without its delimiters. The order matters: <c>/* x */</c> starts with a
    /// slash, so trimming stars before slashes leaves the star of the opener inside the text.
    /// </summary>
    private static string CommentText(string line)
    {
        string text = line.Trim();
        if (text.StartsWith("/*", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal))
        {
            text = text[2..];
        }
        else if (text.StartsWith('*'))
        {
            text = text[1..];
        }

        int close = text.IndexOf("*/", StringComparison.Ordinal);
        return (close >= 0 ? text[..close] : text).Trim();
    }
}

// ---------------------------------------------------------------------------
// Model
// ---------------------------------------------------------------------------

internal sealed record Api(
    string[] Headers,
    StructModel[] Structs,
    EnumModel[] Enums,
    FunctionModel[] Functions,
    ConstantModel[] Constants,
    IconModel[] Icons,
    string[] Skipped);

internal sealed record StructModel(string CName, string CsName, long Size, HelperType[] Helpers, FieldModel[] Fields, string Doc);

/// <summary>An [InlineArray] wrapper for a C array of structs, which `fixed` cannot express.</summary>
internal sealed record HelperType(string CsName, string ElementType, int Length);

internal sealed record FieldModel(
    string CName,
    string CsName,
    string CsType,
    string CType,
    long Offset,
    bool IsFixedBuffer,
    int ArrayLength,
    CType Type,
    string Doc);

internal sealed record EnumModel(string CName, string CsName, bool IsFlags, EnumValueModel[] Values, string Doc);

internal sealed record EnumValueModel(string CName, string CsName, string Value, string Doc);

internal sealed record FunctionModel(string CName, string CsName, string CsReturn, ParamModel[] Params, bool NoGcTransition,
    CType ReturnType, string Module, string Doc);

internal sealed record ParamModel(string CName, string CsName, string CsType, CType Type);

// Preserve pointer/const/bool/typedef information for the idiomatic emitter.
// An address alone cannot distinguish a string, an array, and an out-value.
internal sealed record CType(string Spelling, string Kind, bool IsConst, CType? Element);

internal sealed record NameOverride(string Name, string Why);
internal sealed record DefaultOverride(string Value, string Why);
internal sealed record ScopeOverride(string End, bool Clicked, string Why, bool DeriveNamedId = false);
internal sealed record InjectedField(string Type, string Why)
{
    /// <summary>The wrapper parameter name, e.g. "sort".</summary>
    public string? Param { get; init; }

    /// <summary>The public record the wrapper exchanges, when the C type is not itself a record.</summary>
    public string? Record { get; init; }
}
/// <summary>
/// How a parameter crosses the boundary. <c>Enum</c> converts an <c>int</c> the caller holds as a
/// typed enum, so a wrapper reads <c>ref Mods</c> rather than <c>ref int</c>.
/// </summary>
internal sealed record StorageOverride(string Storage, string Why, string? Type = null);

/// <summary>
/// An option field that is a pointer to a primitive the widget reads and writes. The
/// wrapper takes it as a `ref` parameter and converts for the call, so the option
/// itself never holds an address.
/// </summary>
internal sealed record PointerFieldOverride(string Type, string Why);

/// <summary>
/// A pointer parameter that is an array even though its name is singular, so the native
/// signature takes an address rather than a single value in place.
/// </summary>
internal sealed record ArrayParamOverride(string Why);

/// <summary>
/// An option array whose length is one of the widget's own parameters. The wrapper
/// checks the length before the call, so a short array cannot be over-read.
/// </summary>
internal sealed record OptionArrayCheck(string AtLeast, string Why, string[]? Prepare = null);

/// <summary>
/// A record array the widget edits in place: the wrapper copies it into the frame arena, hands the
/// block over, and converts only edited or newly live records back.
/// </summary>
/// <remarks>
/// <c>ChangedWhen</c> is retired. It named the condition a widget reported an edit by, which is a
/// claim about what native means by its return value: <c>cui_week_calendar_ex</c> returns the event
/// it <em>activated</em>, so a gate of <c>__result &gt;= 0</c> dropped every drag (issue 44). The
/// wrapper now asks its own copy — <c>UiMarshal.BlockChanged</c> compares the bytes it sent with the
/// bytes the call left behind — so no return value can contradict it and no upstream rename can
/// point it at another meaning. A key that is still present fails the run.
/// </remarks>
internal sealed record InOutArrayOverride(string Count, string Why, string? ChangedWhen = null);


/// <summary>
/// An `int capacity` the widget writes up to. The array's length is that number, so supplying
/// both lets them disagree and the widget writes past the span the caller passed. The wrapper
/// passes the length and the parameter leaves the signature.
/// </summary>
internal sealed record CapacityOverride(string Array, string Why);

/// <summary>Where an array parameter's length comes from, and what to cast it to.</summary>
internal sealed record ArrayLengthOverride(string Length, string Why, string? Cast = null, bool Emit = true);

/// <summary>
/// A `char * buf, size_t cap` pair the caller sees as one `ref string`: the wrapper
/// rents a pooled buffer for the id, hands it to CUI, and copies the text back when
/// the widget says it changed.
/// </summary>
internal sealed record TextFieldOverride(string Capacity, string Why, string? ChangedWhen = null, string? Id = null);

/// <summary>
/// An option field that is a `char * buf` the widget reads and writes, e.g. the emoji
/// picker's recent list. It becomes a `ref string` parameter beside the options, backed
/// by the same pooled buffer the input widgets use.
/// </summary>
internal sealed record OptionTextField(int Capacity, string Why, string? CapacityField = null, string? IdParameter = null);

/// <summary>The option field that holds an array's length when its name does not say so.</summary>
internal sealed record CountFieldOverride(string Count, string Why);

/// <summary>
/// A parameter whose value is fixed by the wrapper, e.g. a length of -1 meaning
/// "up to the terminator" for a string the wrapper already NUL-terminated.
/// </summary>
internal sealed record ConstantArg(string Value, string Why);

/// <summary>
/// A `begin` whose `end` reports something. The wrapper only emits the body overload,
/// which closes the scope and returns what the end call reported.
/// </summary>
internal sealed record ScopeResultOverride(string Type, string Why, string? Out = null);

/// <summary>
/// A widget that draws one control per item, so each item is recorded as a control: the strip
/// becomes a container and item <c>k</c> is a node a test or an agent can click.
/// </summary>
internal sealed record ItemListOverride(string Kind, string Items, string Index, string Why);

/// <summary>
/// A container whose <c>begin</c> also draws a control of its own - the button that opens a menu.
/// The trigger is recorded as a widget before the body the scope records, so a frame names the
/// thing a person clicks even while the body is closed.
/// </summary>
internal sealed record TriggerOverride(string Kind, string Why);

internal sealed record ReasonOverride(string Why);

internal sealed record ConstantModel(string CName, long Value);

internal sealed record IconModel(string CName, string CsName);

/// <summary>
/// Hand-written exceptions. Every entry is a deliberate deviation from the
/// mechanical mapping, justified by something the header cannot express.
/// </summary>
internal sealed class Overrides
{
    /// <summary>cui_enum_name to the C# type name, e.g. cui_theme_mode to Theme.</summary>
    public Dictionary<string, string> EnumRenames { get; set; } = new();

    /// <summary>cui_struct_name to the C# type name.</summary>
    public Dictionary<string, string> StructRenames { get; set; } = new();

    /// <summary>The only raw C records exposed as the advanced renderer/host ABI, with a public name and reason.</summary>
    public Dictionary<string, NameOverride> RendererStructs { get; set; } = new();

    /// <summary>C enumerands that are internal bounds rather than values an app may select.</summary>
    public Dictionary<string, ReasonOverride> InternalEnumMembers { get; set; } = new();

    /// <summary>CUI_VALUE to a different C# member name, e.g. CUI_RENDERER_OPENGL to OpenGL.</summary>
    public Dictionary<string, string> MemberRenames { get; set; } = new();

    /// <summary>Enum members that exist only in C# (platform macros): enum name to ["Name = Value"].</summary>
    public Dictionary<string, string[]> ExtraEnumMembers { get; set; } = new();

    /// <summary>
    /// Anonymous C enums promoted to a named C# enum, keyed by their first member:
    /// {"CUI_FONT_BODY": "Font"} turns the CUI_FONT_* flag block into Font.
    /// </summary>
    public Dictionary<string, string> AnonymousEnumNames { get; set; } = new();

    /// <summary>Enums that carry [Flags].</summary>
    public string[] FlagsEnums { get; set; } = [];

    public string[] SkipFunctions { get; set; } = [];

    public string[] SkipStructs { get; set; } = [];

    /// <summary>Functions safe for [SuppressGCTransition]: no callbacks, no blocking.</summary>
    public string[] SuppressGcTransition { get; set; } = [];

    public Dictionary<string, NameOverride> TypeAliases { get; set; } = new();
    public Dictionary<string, NameOverride> OptionNames { get; set; } = new();
    public Dictionary<string, NameOverride> OptionFieldNames { get; set; } = new();
    public Dictionary<string, DefaultOverride> ParameterDefaults { get; set; } = new();
    public Dictionary<string, StorageOverride> ParameterStorage { get; set; } = new();
    public Dictionary<string, ScopeOverride> Scopes { get; set; } = new();
    public Dictionary<string, InjectedField> InjectedFields { get; set; } = new();

    /// <summary>
    /// Injections that are optional in the API, keyed by
    /// function.param, e.g. cui_table_begin_ex.sort. The wrapper then also emits an
    /// overload without that parameter, which passes a null pointer: for
    /// cui_table_begin_ex that means "this table is not sortable", so callers do not
    /// have to declare a throwaway sort value.
    /// </summary>
    public Dictionary<string, ReasonOverride> OptionalInjectedParams { get; set; } = new();
    public Dictionary<string, ReasonOverride> ManualWidgets { get; set; } = new();

    /// <summary>Native record structs used as const array items, e.g. cui_choice to Choice.</summary>
    public Dictionary<string, NameOverride> RecordNames { get; set; } = new();

    /// <summary>Explicit input-only record arrays whose counts derive from their length.</summary>
    public Dictionary<string, CountFieldOverride> RecordFieldCounts { get; set; } = new();

    /// <summary>Parameters the header documents as filled, e.g. virtual_list first/last.</summary>
    public Dictionary<string, ReasonOverride> OutParams { get; set; } = new();

    /// <summary>
    /// Array parameters whose length is not the adjacent `count` parameter: a matrix
    /// (`rows * cols`), or a value named differently (`size`, `days`). The wrapper
    /// derives the length from the named expression instead of trusting the caller.
    /// </summary>
    public Dictionary<string, ArrayLengthOverride> ArrayLengths { get; set; } = new();

    /// <summary>Functions that return a C string, which the wrapper copies into a managed one.</summary>
    public Dictionary<string, ReasonOverride> StringResults { get; set; } = new();

    /// <summary>
    /// Functions whose <c>int</c> return is a named enum: the wrapper casts it, so a caller reads
    /// <c>(events &amp; PlayerEvents.Next) != 0</c> instead of comparing against a C constant.
    /// </summary>
    public Dictionary<string, NameOverride> ReturnTypes { get; set; } = new();

    /// <summary>`char * buf` parameters that become a `ref string` text field.</summary>
    public Dictionary<string, TextFieldOverride> TextFields { get; set; } = new();

    /// <summary>Scopes whose end call returns a value the caller wants.</summary>
    public Dictionary<string, ScopeResultOverride> ScopeResults { get; set; } = new();

    /// <summary>
    /// Widgets whose items are controls of their own: a tab strip or a segmented control. The
    /// wrapper names each item, so a recorded frame offers <c>Tab "Markets"</c> rather than only
    /// the strip, and a click on an item is a click on the item.
    /// </summary>
    public Dictionary<string, ItemListOverride> ItemLists { get; set; } = new();

    /// <summary>
    /// Containers that draw their own trigger: a menu's button. The wrapper records that trigger
    /// under its own kind, because the body it returns is a floating layer and the trigger is not.
    /// </summary>
    public Dictionary<string, TriggerOverride> Triggers { get; set; } = new();

    /// <summary>Option fields that are pointers to primitives, exposed as `ref` parameters.</summary>
    public Dictionary<string, PointerFieldOverride> OptionPointers { get; set; } = new();

    /// <summary>Array parameters whose names are singular (`left`, `right`, `stages`).</summary>
    public Dictionary<string, ArrayParamOverride> ArrayParams { get; set; } = new();

    /// <summary>Option arrays whose length is a widget parameter.</summary>
    public Dictionary<string, OptionArrayCheck> OptionArrayChecks { get; set; } = new();

    /// <summary>Record arrays the widget edits in place.</summary>
    public Dictionary<string, InOutArrayOverride> InOutArrays { get; set; } = new();

    /// <summary>
    /// Non-const array parameters the widget never writes. Native qualifies an array it only reads
    /// with <c>const</c>, so anything else is state the widget may edit, and mapping it read-only
    /// drops those edits: <c>cui_checklist_ex</c> flips a step's <c>done</c> in the array it is
    /// given, and <c>cui_trace_view_ex</c> folds a lane in its <c>tracks</c>.
    /// </summary>
    public Dictionary<string, ReasonOverride> InputOnlyArrays { get; set; } = new();

    /// <summary>A `capacity` parameter that is the array's own length, and so leaves the signature.</summary>
    public Dictionary<string, CapacityOverride> CapacityParams { get; set; } = new();

    /// <summary>Option fields that never cross the boundary: callbacks and their user pointers.</summary>
    public Dictionary<string, ReasonOverride> HiddenOptionFields { get; set; } = new();

    public Dictionary<string, AxisLabelOverride> AxisLabels { get; set; } = new();

    /// <summary>Option array fields whose count field is not named after them.</summary>
    public Dictionary<string, CountFieldOverride> OptionFieldCounts { get; set; } = new();

    /// <summary>Option text buffers the widget edits, exposed as a `ref string` beside the options.</summary>
    public Dictionary<string, OptionTextField> OptionTextFields { get; set; } = new();

    /// <summary>Parameters the wrapper fills with a constant, so the caller never sees them.</summary>
    public Dictionary<string, ConstantArg> ConstantArgs { get; set; } = new();


    /// <summary>Header sections that never become Ui members (lifecycle, platform input, app, renderer).</summary>
    public Dictionary<string, ReasonOverride> ExcludedModules { get; set; } = new();

    /// <summary>
    /// Functions deliberately not wrapped, one reason each. Used for the C helpers that
    /// are not UI-context calls (a diff, a date conversion, a log writer): they are
    /// covered by the raw layer and would be a static API, not a `Ui` member.
    /// </summary>
    public Dictionary<string, ReasonOverride> ExcludedFunctions { get; set; } = new();

    /// <summary>Fields that exist only in C#, keyed by option struct, e.g. ChartOpts.MaxPoints.</summary>
    public Dictionary<string, ExtraField[]> ExtraOptionFields { get; set; } = new();
}

internal sealed record ExtraField(string Name, string Type, string Why);

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

// ---------------------------------------------------------------------------
// Header reading: a two-pass build, because a field's C# type depends on names
// that are only known once every declaration has been seen.
// ---------------------------------------------------------------------------

internal sealed class HeaderReader(string includeDir, string clangInclude, Overrides overrides, ImplementationDocs sources) : IDisposable
{
    private readonly List<(string CName, long Size, FieldDecl[] Fields, string Doc)> _structs = [];
    private readonly List<(string CName, EnumDecl Decl)> _enums = [];
    private readonly List<FunctionDecl> _functions = [];
    private readonly List<ConstantModel> _constants = [];
    private readonly List<(string CName, string CsName, EnumDecl Decl)> _promoted = [];
    private readonly Dictionary<string, string> _promotedTypedefs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenConstants = new(StringComparer.Ordinal);
    private readonly List<(string CName, string CsName)> _icons = [];
    private readonly List<string> _skipped = [];

    private readonly HashSet<string> _seenEnums = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenStructs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenFunctions = new(StringComparer.Ordinal);

    // Cursors are only valid while their translation unit is alive, and the model
    // is built after every header has been read, so the units stay open.
    private readonly List<(CXIndex Index, CXTranslationUnit Unit)> _units = [];

    public void Read(string header)
    {
        CXIndex index = CXIndex.Create();
        string[] args = ["-x", "c", "-std=c99", "-fparse-all-comments", "-nostdinc", $"-I{clangInclude}", $"-I{includeDir}"];
        CXTranslationUnit handle = CXTranslationUnit.Parse(index, header, args, default,
            CXTranslationUnit_Flags.CXTranslationUnit_SkipFunctionBodies);
        if (handle.Handle == 0)
        {
            throw new InvalidOperationException($"libclang could not parse {header}");
        }

        _units.Add((index, handle));
        Collect(TranslationUnit.GetOrCreate(handle).TranslationUnitDecl);
    }

    public void Dispose()
    {
        foreach ((CXIndex index, CXTranslationUnit unit) in _units)
        {
            unit.Dispose();
            index.Dispose();
        }

        _units.Clear();
    }

    private void Collect(Cursor cursor)
    {
        switch (cursor)
        {
            case EnumDecl e when e.Spelling.StartsWith("cui_", StringComparison.Ordinal):
                if (_seenEnums.Add(e.Spelling))
                {
                    _enums.Add((e.Spelling, e));
                }

                break;

            case EnumDecl anonymous when anonymous.Spelling.StartsWith("enum (unnamed", StringComparison.Ordinal):
                // `enum { CUI_CHANGED = 1, CUI_SUBMITTED = 2, ... }`
                // Each header includes cui.h, so the same enum is seen once per unit.
                if (!_seenEnums.Add(anonymous.Spelling))
                {
                    break;
                }

                if (overrides.AnonymousEnumNames.TryGetValue(anonymous.Enumerators[0].Name, out string? promoted))
                {
                    _promoted.Add((anonymous.Enumerators[0].Name, promoted, anonymous));
                    // `typedef enum { CUI_FONT_BODY, ... } cui_font;` arrives as an
                    // anonymous enum whose fields are spelled cui_font.
                    if (anonymous.TypedefNameForAnonDecl is { Spelling.Length: > 0 } alias)
                    {
                        _promotedTypedefs[alias.Spelling] = promoted;
                    }

                    break;
                }

                foreach (EnumConstantDecl member in anonymous.Enumerators)
                {
                    if (_seenConstants.Add(member.Name))
                    {
                        _constants.Add(new ConstantModel(member.Name, member.InitVal));
                    }
                }
                break;

            case RecordDecl r when r.Spelling.StartsWith("cui_", StringComparison.Ordinal):
                if (!_seenStructs.Add(r.Spelling) || r.Fields.Count == 0)
                {
                    break;
                }

                if (r.Fields.Any(f => f.IsBitField || f.IsUnnamedBitfield))
                {
                    _skipped.Add($"struct {r.Spelling}: bit-field");
                    break;
                }

                if (r.Fields.Any(f => f.Name.Length == 0))
                {
                    _skipped.Add($"struct {r.Spelling}: anonymous field");
                    break;
                }

                _structs.Add((r.Spelling, r.Handle.Type.SizeOf, [.. r.Fields], Doc(r.Handle)));
                break;

            case FunctionDecl f when f.Spelling.StartsWith("cui_", StringComparison.Ordinal):
                if (!_seenFunctions.Add(f.Spelling))
                {
                    break;
                }

                if (f.IsVariadic)
                {
                    _skipped.Add($"function {f.Spelling}: variadic");
                    break;
                }

                _functions.Add(f);
                break;
        }

        foreach (Cursor child in cursor.CursorChildren)
        {
            Collect(child);
        }
    }

    public void ReadIcons(string path)
    {
        Regex pattern = new("#define\\s+CUI_ICON_(\\w+)\\s+\"((?:\\\\x[0-9a-fA-F]{2})+)\"");
        foreach (Match match in pattern.Matches(File.ReadAllText(path)))
        {
            _icons.Add((match.Groups[1].Value, match.Groups[1].Value));
        }
    }

    public Api Build(Overrides overrides)
    {
        foreach (string name in overrides.AnonymousEnumNames.Keys)
        {
            if (!_promoted.Any(e => e.CName == name))
            {
                throw new InvalidOperationException($"Unknown anonymous enum: {name}; use its first enumerator's full C name.");
            }
        }

        foreach (string name in overrides.SkipStructs)
        {
            if (!_seenStructs.Contains(name))
            {
                throw new InvalidOperationException($"Unknown struct in skipStructs: {name}.");
            }
        }

        // Enum names first, then struct names, then everything that refers to them.
        Dictionary<string, string> enumNames = new(StringComparer.Ordinal);
        foreach ((string? cname, EnumDecl _) in _enums)
        {
            enumNames[cname] = overrides.EnumRenames.TryGetValue(cname, out string? renamed)
                ? renamed
                : Names.Pascal(cname[4..]);
        }

        foreach ((string? typedef, string? csName1) in _promotedTypedefs)
        {
            enumNames[typedef] = csName1;
        }

        foreach ((string? typedef, NameOverride? alias) in overrides.TypeAliases)
        {
            enumNames[typedef] = alias.Name;
        }

        Dictionary<string, string> structNames = new(StringComparer.Ordinal);
        foreach ((string? cname, long _, FieldDecl[] _, string _) in _structs)
        {
            if (overrides.SkipStructs.Contains(cname))
            {
                continue;
            }

            structNames[cname] = overrides.StructRenames.TryGetValue(cname, out string? renamed)
                ? renamed
                : "Native" + Names.Pascal(cname[4..]);
        }

        Mapper mapper = new(enumNames, structNames, overrides);

        EnumModel[] enums = _enums
            .Select(e => ReadEnum(e.CName, CsEnumName(e.CName, overrides), e.Decl, overrides))
            .Concat(_promoted.Select(p => ReadEnum(p.CName, p.CsName, p.Decl, overrides)))
            .ToArray();

        List<StructModel> structs = new();
        foreach ((string? cname, long size, FieldDecl[]? fields, string? doc) in _structs)
        {
            if (overrides.SkipStructs.Contains(cname))
            {
                continue;
            }

            try
            { structs.Add(ReadStruct(cname, size, fields, mapper, doc)); }
            catch (NotSupportedException error)
            {
                throw new NotSupportedException($"{cname}: {error.Message}", error);
            }
        }

        return new Api(
            ["cui.h", "cui_app.h", "cui_render.h", "cui_icons.h"],
            [.. structs],
            enums,
            ReadFunctions(mapper, overrides),
            [.. _constants],
            [.. _icons.Select(i => new IconModel("CUI_ICON_" + i.CName, i.CName))],
            [.. _skipped]);
    }

    private static string CsEnumName(string cname, Overrides overrides) =>
        overrides.EnumRenames.TryGetValue(cname, out string? renamed) ? renamed : Names.Pascal(cname[4..]);

    private static EnumModel ReadEnum(string cname, string csName, EnumDecl decl, Overrides overrides)
    {
        string prefix = CommonPrefix([.. decl.Enumerators.Select(e => e.Name)]);

        List<EnumValueModel> values = new();
        foreach (EnumConstantDecl member in decl.Enumerators)
        {
            // A rename is used verbatim; otherwise the C name is word-cased.
            string shortName = overrides.MemberRenames.TryGetValue(member.Name, out string? rename)
                ? rename
                : Names.Identifier(member.Name[prefix.Length..]);
            values.Add(new EnumValueModel(member.Name, shortName, member.InitVal.ToString(), Doc(member.Handle)));
        }

        if (overrides.ExtraEnumMembers.TryGetValue(cname, out string[]? extra))
        {
            foreach (string text in extra)
            {
                int eq = text.IndexOf('=');
                EnumValueModel member = eq < 0
                    ? new EnumValueModel(text, text, "", "")
                    : new EnumValueModel(text[..eq].Trim(), text[..eq].Trim(), text[(eq + 1)..].Trim(), "");
                // A named zero is the "nothing set" member of a flags enum: it reads first,
                // the way Mods and every other C# flag type in the binding declares it.
                if (member.Value == "0")
                {
                    values.Insert(0, member);
                }
                else
                {
                    values.Add(member);
                }
            }
        }

        return new EnumModel(cname, csName, overrides.FlagsEnums.Contains(cname), [.. values], Doc(decl.Handle));
    }

    private static StructModel ReadStruct(string cname, long size, FieldDecl[] fields, Mapper mapper, string doc)
    {
        string csName = mapper.StructNames[cname];
        List<HelperType> helpers = new();
        List<FieldModel> models = new();

        foreach (FieldDecl field in fields)
        {
            CXType type = field.Handle.Type;
            long offset = clang.Cursor_getOffsetOfField(field.Handle) / 8;
            string ctype = clang.getTypeSpelling(type).ToString();
            string csField = field.Name == "_" ? "Sentinel" : Names.Pascal(field.Name);

            if (type.kind == CXTypeKind.CXType_ConstantArray)
            {
                int length = (int)clang.getArraySize(type);
                CXType element = clang.getArrayElementType(type);

                // A nested array (char name[CUI_REGEX_GROUPS][24]) has no `fixed` spelling: one
                // [InlineArray] per dimension, innermost first, so the C run of bytes and the
                // managed one are the same and the size/offset assertions can prove it.
                if (Mapper.Strip(element).kind == CXTypeKind.CXType_ConstantArray)
                {
                    List<int> dimensions = new();
                    CXType leaf = type;
                    while (Mapper.Strip(leaf).kind == CXTypeKind.CXType_ConstantArray)
                    {
                        leaf = Mapper.Strip(leaf);
                        dimensions.Add((int)clang.getArraySize(leaf));
                        leaf = clang.getArrayElementType(leaf);
                    }

                    string nested = mapper.Value(leaf);
                    for (int i = dimensions.Count - 1; i >= 0; i--)
                    {
                        string helperName = $"{csName}{csField}Array{i + 1}";
                        helpers.Add(new HelperType(helperName, nested, dimensions[i]));
                        nested = helperName;
                    }

                    models.Add(new FieldModel(field.Name, csField, nested, ctype, offset, false, length, Describe(type), Doc(field.Handle)));
                    continue;
                }

                string mapped = mapper.Value(element);
                if (IsPrimitive(mapped))
                {
                    models.Add(new FieldModel(field.Name, csField, mapped, ctype, offset, true, length, Describe(type), Doc(field.Handle)));
                    continue;
                }

                // An array of structs: an [InlineArray] wrapper, since `fixed` takes primitives only.
                string helper = csName + csField + "Array";
                helpers.Add(new HelperType(helper, mapped, length));
                models.Add(new FieldModel(field.Name, csField, helper, ctype, offset, false, length, Describe(type), Doc(field.Handle)));
                continue;
            }

            models.Add(new FieldModel(field.Name, csField, mapper.Field(type), ctype, offset, false, 0, Describe(type), Doc(field.Handle)));
        }

        return new StructModel(cname, csName, size, [.. helpers], [.. models], doc);
    }

    /// <summary>Drops a trailing <c>_ex</c> (the options variant), and nothing else.</summary>
    private static string WithoutEx(string name) =>
        name.EndsWith("_ex", StringComparison.Ordinal) ? name[..^3] : name;

    /// <summary>
    /// The documentation of the longest documented function this one is a member of:
    /// <c>cui_data_grid_row</c> is documented by <c>cui_data_grid_begin</c>.
    /// </summary>
    private static string ScopeDoc(Dictionary<string, string> documented, string name)
    {
        string best = "";
        foreach ((string other, string text) in documented)
        {
            if (other.Length >= name.Length || !name.StartsWith(other, StringComparison.Ordinal))
            {
                continue;
            }

            if (name[other.Length] != '_' || other.Length <= best.Length)
            {
                continue;
            }

            best = other;
        }

        return best.Length == 0 ? "" : "Part of " + best + " — " + documented[best];
    }

    /// <summary>
    /// The comment a header did not carry. CUI documents most of its behaviour next to the code that
    /// implements it, and a wrapper whose only documentation is `cui_button_ex` sends a reader into
    /// the C source — so when the declaration says nothing, the definition's own comment is used.
    /// </summary>
    private static string FirstSentence(string fromHeader, string fromBeside, string fromSource, string fromScope)
    {
        string text = fromHeader.Length > 0 ? fromHeader : fromBeside.Length > 0 ? fromBeside : fromSource;
        if (text.Length == 0)
        {
            text = fromScope;
        }

        if (text.Length == 0)
        {
            return "";
        }

        // One line, because a summary is read as a tooltip and grepped by an agent.
        return string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private FunctionModel[] ReadFunctions(Mapper mapper, Overrides overrides)
    {
        // Two C functions collapse to one C# name only when one is the `_ex` twin
        // of the other. Keep the suffix in that case rather than inventing a name.
        // Only a trailing `_ex` is a suffix: `cui_path_has_extension` contains `_ex`
        // inside the word and must keep it (it became `PathHastension` once).
        Dictionary<string, int> counts = _functions
            .GroupBy(f => Names.Pascal(WithoutEx(f.Spelling[4..])))
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        // A scope's members (`data_grid_row`, `data_grid_cell`) carry no comment of their own;
        // the behaviour is documented on the function that opens the scope. Saying "part of X,
        // which documents …" points a reader at the managed API instead of the C source.
        Dictionary<string, string> documented = [];
        foreach (FunctionDecl candidate in _functions)
        {
            string text = Doc(candidate.Handle);
            if (text.Length == 0)
            {
                text = sources.CommentFor(candidate.Spelling);
            }

            if (text.Length > 0)
            {
                documented[candidate.Spelling] = text;
            }
        }

        List<FunctionModel> result = new();
        foreach (FunctionDecl function in _functions)
        {
            string scopeDoc = ScopeDoc(documented, function.Spelling);
            if (overrides.SkipFunctions.Contains(function.Spelling))
            {
                continue;
            }

            string bare = Names.Pascal(WithoutEx(function.Spelling[4..]));
            string csName = counts[bare] == 1 ? bare : Names.Pascal(function.Spelling[4..]);

            mapper.CurrentFunction = function.Spelling;
            ParamModel[] parameters = function.Parameters
                .Select((p, i) => new ParamModel(
                    p.Name,
                    Names.Escape(Names.Camel(p.Name)),
                    mapper.Parameter(p.Handle.Type, p.Name,
                        i + 1 < function.Parameters.Count ? function.Parameters[i + 1].Name : null),
                    Describe(p.Handle.Type)))
                .ToArray();

            result.Add(new FunctionModel(
                function.Spelling,
                csName,
                mapper.Return(function.Handle.ResultType),
                parameters,
                overrides.SuppressGcTransition.Contains(function.Spelling),
                Describe(function.Handle.ResultType), Module(function.Handle),
                FirstSentence(Doc(function.Handle), sources.BesideFor(function.Spelling),
                    sources.CommentFor(function.Spelling), scopeDoc)));
        }

        return [.. result];
    }

    private static CType Describe(CXType type)
    {
        CXType canonical = Mapper.Strip(type);
        string kind = canonical.kind.ToString()["CXType_".Length..];
        CType? element = canonical.kind switch
        {
            CXTypeKind.CXType_Pointer => Describe(clang.getPointeeType(canonical)),
            CXTypeKind.CXType_ConstantArray => Describe(clang.getArrayElementType(canonical)),
            _ => null,
        };
        return new CType(clang.getTypeSpelling(type).ToString(), kind,
            // Elaborated/typedef canonicalization can discard the qualifier;
            // preserve const from the original pointee as well.
            clang.isConstQualifiedType(type) != 0 || clang.isConstQualifiedType(canonical) != 0, element);
    }

    private static string Doc(CXCursor cursor) => CleanComment(clang.Cursor_getRawCommentText(cursor).ToString());

    /// <summary>
    /// A comment's text with any section title bar removed. CUI separates sections with a ruled
    /// title bar — <c>---- Terminal ----</c> — and libclang attaches that block to the declaration
    /// under it, so without this an options struct's summary opens with the ruler.
    /// </summary>
    internal static string CleanComment(string raw)
    {
        string[] lines = raw.Replace("/*", " ").Replace("*/", " ")
            .Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().TrimStart('*').Trim())
            .ToArray();

        // A ruler means the block is a section's title bar, not a sentence about the declaration.
        bool banner = lines.Any(line => line.Length >= 3 && line.All(c => c is '-' or '=' or '*' or '/' or ' '));

        List<string> kept = new();
        foreach (string line in lines)
        {
            // The prose ends at the first blank line: what follows is the usage example, which
            // belongs in the docs page, not in a summary a tooltip shows.
            if (line.Length == 0)
            {
                break;
            }

            string text = Regex.Replace(line, @"^(?:[-=]{2,}\s*[^-=]*?\s*[-=]{2,}\s*)+", "").Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (text.All(c => c is '-' or '=' or '*' or '/' or ' '))
            {
                continue;
            }

            kept.Add(text);
        }

        string joined = string.Join(" ", kept).Trim();

        // What is left of a banner is the section's name (`Selection controls`), which describes no
        // declaration and would be a lie above one.
        return banner && joined.Length < 60 && !joined.Contains('.', StringComparison.Ordinal)
            && !joined.Contains(':', StringComparison.Ordinal) ? "" : joined;
    }

    private static unsafe string Module(CXCursor cursor)
    {
        void* file;
        uint line;
        clang.getExpansionLocation(clang.getCursorLocation(cursor), &file, &line, null, null);
        string path = clang.getFileName(file).ToString();
        string[] lines = File.ReadAllLines(path);
        string module = Path.GetFileNameWithoutExtension(path);
        int limit = Math.Max(0, Math.Min((int)line - 1, lines.Length));

        // CUI titles a section two ways: on its own line between two rules, and inside a single
        // rule (`/* ---- Keymap ---- */`). Both name the module. Reading a rule as a title is what
        // put every section after `Developer tools` in "", so a rule is never taken as one.
        for (int i = 0; i < limit; i++)
        {
            if (Titled(lines[i]) is { Length: > 0 } titled)
            {
                module = titled;
                continue;
            }

            if (i > 0 && i + 1 < lines.Length && IsRule(lines[i - 1]) && IsRule(lines[i + 1])
                && !IsRule(lines[i]) && Comment(lines[i]) is { Length: > 0 } fenced)
            {
                module = fenced;
            }
        }

        return module;
    }

    /// <summary>The text inside one-line <c>/* ... */</c>, or null when the line is not just that.</summary>
    private static string? Comment(string line)
    {
        string text = line.Trim();
        if (text.Length < 4 || !text.StartsWith("/*", StringComparison.Ordinal)
            || !text.EndsWith("*/", StringComparison.Ordinal))
        {
            return null;
        }

        return text[2..^2].Trim();
    }

    /// <summary>A section rule: a one-line comment whose only content is dashes.</summary>
    private static bool IsRule(string line) =>
        Comment(line) is { Length: > 0 } text && text.Trim('-', ' ').Length == 0;

    /// <summary>A section title written on one line: <c>/* ---- Keymap ---- */</c>.</summary>
    private static string? Titled(string line)
    {
        string text = line.Trim();
        if (!text.StartsWith("/*", StringComparison.Ordinal))
        {
            return null;
        }

        text = text[2..].Trim();
        if (!text.StartsWith("----", StringComparison.Ordinal))
        {
            return null;
        }
        // The Emoji section opens a block comment on the title line, so it may not close here.
        if (text.EndsWith("*/", StringComparison.Ordinal))
        {
            text = text[..^2];
        }

        return text.Trim('-', ' ').Trim();
    }

    private static bool IsPrimitive(string csType) =>
        csType is "float" or "int" or "uint" or "byte" or "sbyte" or "double" or "ushort" or "short";

    /// <summary>The longest prefix shared by every value name, ending at a '_'.</summary>
    private static string CommonPrefix(string[] names)
    {
        if (names.Length == 0)
        {
            return "";
        }

        string prefix = names[0];
        foreach (string name in names)
        {
            int i = 0;
            while (i < prefix.Length && i < name.Length && prefix[i] == name[i])
            {
                i++;
            }

            prefix = prefix[..i];
        }

        int cut = prefix.LastIndexOf('_');
        return cut < 0 ? "" : prefix[..(cut + 1)];
    }
}

// ---------------------------------------------------------------------------
// C type to C# type
// ---------------------------------------------------------------------------

internal sealed class Mapper(Dictionary<string, string> enumNames, Dictionary<string, string> structNames, Overrides overrides)
{
    /// <summary>Strips typedefs and sugar; the mapper has the same rule internally.</summary>
    public static CXType Strip(CXType type)
    {
        for (int guard = 0; guard < 8; guard++)
        {
            switch (type.kind)
            {
                case CXTypeKind.CXType_Typedef:
                    type = clang.getCanonicalType(type);
                    continue;
                case CXTypeKind.CXType_Elaborated:
                    type = clang.Type_getNamedType(type);
                    continue;
                case CXTypeKind.CXType_Attributed:
                    type = clang.Type_getModifiedType(type);
                    continue;
            }

            break;
        }

        return type;
    }


    public Dictionary<string, string> StructNames => structNames;

    /// <summary>A field inside a struct. Pointers become integers, so every struct stays blittable.</summary>
    public string Field(CXType type)
    {
        CXType t = Strip(type);
        return t.kind switch
        {
            CXTypeKind.CXType_Pointer => "nint",
            CXTypeKind.CXType_ConstantArray => Field(clang.getArrayElementType(t)),
            _ => Value(type),
        };
    }

    /// <summary>
    /// A parameter, following CUI's own convention: an options struct is a single
    /// value (<c>const cui_x_opts *opts</c>), a plural name is an array, and
    /// anything else is one value written in place (a checkbox's bool, a slider's
    /// float). Everything ambiguous stays an address.
    /// </summary>
    /// <summary>The function whose parameters are being mapped right now.</summary>
    internal string CurrentFunction = "";

    public string Parameter(CXType type, string name, string? next = null)
    {
        CXType t = Strip(type);
        if (t.kind != CXTypeKind.CXType_Pointer)
        {
            return Value(type);
        }

        CXType pointee = clang.getPointeeType(t);
        CXType inner = Strip(pointee);
        bool isConst = clang.isConstQualifiedType(pointee) != 0;

        // Callbacks are passed as an address; the wrapper in the idiomatic layer
        // owns the delegate type.
        if (inner.kind is CXTypeKind.CXType_FunctionProto or CXTypeKind.CXType_FunctionNoProto)
        {
            return "nint";
        }

        // const char *const *items: an array of pointers.
        if (inner.kind == CXTypeKind.CXType_Pointer)
        {
            return "nint";
        }

        // A plural name is an array (points, columns, labels); everything else is
        // one value written in place. `followedByCount` alone is not enough: a
        // checkbox takes bool *value and then int option.
        // An array is named in the plural. A trailing `_count` is not proof: pagination
        // takes `int *page, int page_count`, where the second is a total, not a length.
        // An array is also const, because the widget only reads it. A non-const pointer to
        // one scalar is a value the widget moves: `float *pos` and `float *progress` end in
        // an s and are still one number, not a list.
        bool scalar = inner.kind is CXTypeKind.CXType_Float or CXTypeKind.CXType_Double
            or CXTypeKind.CXType_Int or CXTypeKind.CXType_UInt;
        bool plural = name.EndsWith('s') && !name.EndsWith("opts", StringComparison.Ordinal)
            && !(scalar && !isConst);
        // An override is a decision, not a guess: `double *times` is not const, ends in an s
        // and is still the array the widget edits in place.
        bool namedArray = overrides.ArrayParams.ContainsKey(name + "@" + CurrentFunction)
            || overrides.InOutArrays.ContainsKey(CurrentFunction + "." + name);
        if (plural || namedArray)
        {
            return "nint";
        }

        if (structNames.TryGetValue(TagName(inner) ?? "", out string? structName))
        {
            return isConst ? $"in {structName}" : $"ref {structName}";
        }

        // An incomplete record (cui_ctx, cui_sw_renderer) is an opaque handle.
        if (inner.kind == CXTypeKind.CXType_Record)
        {
            return "nint";
        }

        string primitive = Value(pointee);
        if (primitive is "sbyte" or "byte" or "void")
        {
            return "nint";
        }

        return isConst ? $"in {primitive}" : $"ref {primitive}";
    }

    public string Return(CXType type)
    {
        CXType t = Strip(type);
        return t.kind == CXTypeKind.CXType_Pointer ? "nint" : Value(type);
    }

    /// <summary>A non-pointer value: a primitive, a struct or an enum.</summary>
    public string Value(CXType type)
    {
        // Typedef'd enums (cui_font) lose their name when canonicalised; size_t is
        // pointer-sized (32-bit on wasm32, 64-bit on desktop), not fixed 64-bit ulong.
        string spelling = clang.getTypeSpelling(type).ToString();
        if (enumNames.TryGetValue(spelling, out string? spelledEnum))
        {
            return spelledEnum;
        }

        if (structNames.TryGetValue(spelling, out string? spelledStruct))
        {
            return spelledStruct;
        }

        if (spelling is "size_t" or "const size_t" or "uintptr_t" or "const uintptr_t" or "cui_texture" or "const cui_texture")
        {
            return "nuint";
        }

        CXType t = Strip(type);
        switch (t.kind)
        {
            case CXTypeKind.CXType_Void:
                return "void";
            case CXTypeKind.CXType_Bool:
                return "byte";
            case CXTypeKind.CXType_Float:
                return "float";
            case CXTypeKind.CXType_Double:
                return "double";
            case CXTypeKind.CXType_Char_S:
            case CXTypeKind.CXType_SChar:
                return "sbyte";
            case CXTypeKind.CXType_Char_U:
            case CXTypeKind.CXType_UChar:
                return "byte";
            case CXTypeKind.CXType_Short:
                return "short";
            case CXTypeKind.CXType_UShort:
                return "ushort";
            case CXTypeKind.CXType_Int:
                return "int";
            case CXTypeKind.CXType_UInt:
                return "uint";
            case CXTypeKind.CXType_Long:
            case CXTypeKind.CXType_ULong:
                throw new NotSupportedException($"{spelling} changes width between Windows and Unix. " +
                    "Use a reviewed platform-specific mapping and ABI test, or skip an unused platform-only struct.");
            case CXTypeKind.CXType_LongLong:
                return "long";
            case CXTypeKind.CXType_ULongLong:
                return "ulong";
            case CXTypeKind.CXType_Enum:
                return enumNames.TryGetValue(TagName(t) ?? "", out string? enumName) ? enumName : "int";
            case CXTypeKind.CXType_Record:
                return structNames.TryGetValue(TagName(t) ?? "", out string? structName) ? structName : "nint";
            case CXTypeKind.CXType_Pointer:
                return "nint";
            default:
                throw new NotSupportedException($"type {t.kind} '{clang.getTypeSpelling(t)}'");
        }
    }

    private string FunctionPointer(CXType prototype)
    {
        StringBuilder sb = new("delegate* unmanaged[Cdecl]<");
        int count = clang.getNumArgTypes(prototype);
        for (int i = 0; i < count; i++)
        {
            sb.Append(Return(clang.getArgType(prototype, (uint)i))).Append(", ");
        }

        sb.Append(Return(clang.getResultType(prototype))).Append('>');
        return sb.ToString();
    }

    /// <summary>The tag name of a record or enum, e.g. "cui_button_opts".</summary>
    private static string? TagName(CXType type)
    {
        if (type.kind is not (CXTypeKind.CXType_Record or CXTypeKind.CXType_Enum))
        {
            return null;
        }

        CXCursor declaration = clang.getTypeDeclaration(type);
        string name = clang.getCursorSpelling(declaration).ToString();
        return string.IsNullOrEmpty(name) ? null : name;
    }

}

// ---------------------------------------------------------------------------
// Emission
// ---------------------------------------------------------------------------

internal static class Emit
{
    internal const string Header = """
        // <auto-generated>
        // Generated by tools/bindgen.cs from native/CUI/include/cui/*.h.
        // Do not edit: change the generator or bindings/overrides.json and run
        //     dotnet run tools/bindgen.cs
        // </auto-generated>
        #nullable enable

        """;

    public static string Provenance(string root)
    {
        string native = Path.Combine(root, "native", "CUI");
        Match version = Regex.Match(File.ReadAllText(Path.Combine(native, "CMakeLists.txt")),
            @"(?m)^\s*VERSION\s+(\d+\.\d+\.\d+)\s*$");
        if (!version.Success)
        {
            throw new InvalidOperationException("Native CMake version is missing.");
        }

        ProcessStartInfo start = new("git") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-C", native, "rev-parse", "HEAD" })
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        string revision = process.StandardOutput.ReadToEnd().Trim();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !Regex.IsMatch(revision, "^[0-9a-f]{40}$"))
        {
            throw new InvalidOperationException("Cannot identify the native pin: " + error);
        }

        return Header + $$"""
            [assembly: System.Reflection.AssemblyMetadata("CuiNativeVersion", "{{version.Groups[1].Value}}")]
            [assembly: System.Reflection.AssemblyMetadata("CuiNativeRevision", "{{revision}}")]

            namespace CuiSharp.Interop;

            internal static class NativeProvenance
            {
                internal const string Version = "{{version.Groups[1].Value}}";
                internal const string Revision = "{{revision}}";
            }
            """;
    }

    public static string Native(Api api)
    {
        StringBuilder sb = new(Header);
        sb.AppendLine("using System.Runtime.CompilerServices;");
        sb.AppendLine("using System.Runtime.InteropServices;");
        sb.AppendLine();
        sb.AppendLine("namespace CuiSharp.Interop;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>Raw P/Invoke for cui.dll: one method per CUI_API function.</summary>");
        sb.AppendLine("internal static unsafe partial class Native");
        sb.AppendLine("{");
        foreach (FunctionModel function in api.Functions)
        {
            string parameters = string.Join(", ", function.Params.Select(p => $"{p.CsType} {p.CsName}"));
            // The raw layer is where an expert lands when the friendly wrapper is not enough, so it
            // carries the same sentence rather than only the C name.
            string rawDoc = Names.OneLine(function.Doc);
            sb.AppendLine($"    /// <summary>{System.Security.SecurityElement.Escape(rawDoc.Length > 0 ? rawDoc : function.CName)}</summary>");
            sb.AppendLine($"    [LibraryImport(\"cui\", EntryPoint = \"{function.CName}\")]");
            if (function.NoGcTransition)
            {
                sb.AppendLine("    [SuppressGCTransition]");
            }

            sb.AppendLine($"    public static partial {function.CsReturn} {function.CsName}({parameters});");
            sb.AppendLine();
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string Structs(Api api, Overrides overrides, bool rendering)
    {
        foreach ((string name, NameOverride setting) in overrides.RendererStructs)
        {
            if (!api.Structs.Any(s => s.CName == name) || string.IsNullOrWhiteSpace(setting.Why))
            {
                throw new InvalidOperationException($"rendererStructs {name}: expected a known C record and an ownership reason");
            }
        }
        string visibility = rendering ? "public" : "internal";
        StringBuilder sb = new(Header);
        sb.AppendLine("using System.Runtime.CompilerServices;");
        sb.AppendLine("using System.Runtime.InteropServices;");
        sb.AppendLine();
        sb.AppendLine(rendering ? "namespace CuiSharp.Rendering;" : "namespace CuiSharp.Interop;");
        sb.AppendLine();
        foreach (StructModel str in api.Structs.Where(s => overrides.RendererStructs.ContainsKey(s.CName) == rendering))
        {
            foreach (HelperType helper in str.Helpers)
            {
                sb.AppendLine($"/// <summary>[{helper.Length}] array of {helper.ElementType}, for {str.CName}.</summary>");
                sb.AppendLine($"[InlineArray({helper.Length})]");
                sb.AppendLine($"{visibility} struct {helper.CsName}");
                sb.AppendLine("{");
                sb.AppendLine($"    private {helper.ElementType} _element0;");
                sb.AppendLine("}");
                sb.AppendLine();
            }

            string structDoc = Names.OneLine(str.Doc).Length > 0 ? Names.OneLine(str.Doc) : str.CName;
            sb.AppendLine($"/// <summary>{System.Security.SecurityElement.Escape(structDoc)} ({str.Size} bytes)</summary>");
            sb.AppendLine("[StructLayout(LayoutKind.Sequential)]");
            string typeName = rendering ? overrides.RendererStructs[str.CName].Name : str.CsName;
            sb.AppendLine($"{visibility} unsafe struct {typeName}");
            sb.AppendLine("{");
            foreach (FieldModel field in str.Fields)
            {
                string fieldDoc = Names.OneLine(field.Doc).Length > 0 ? Names.OneLine(field.Doc) : field.CType;
                sb.AppendLine($"    /// <summary>{System.Security.SecurityElement.Escape(fieldDoc)} (offset {field.Offset})</summary>");
                string fieldType = field.CsType;
                if (rendering)
                {
                    foreach (StructModel exposed in api.Structs.Where(s => overrides.RendererStructs.ContainsKey(s.CName)))
                    {
                        fieldType = Regex.Replace(fieldType, $@"\b{Regex.Escape(exposed.CsName)}\b", overrides.RendererStructs[exposed.CName].Name);
                    }
                }
                sb.AppendLine(field.IsFixedBuffer
                    ? $"    public fixed {fieldType} {field.CsName}[{field.ArrayLength}];"
                    : $"    public {fieldType} {field.CsName};");
            }

            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string Enums(Api api, Overrides overrides)
    {
        StringBuilder sb = new(Header);
        sb.AppendLine("namespace CuiSharp;");
        sb.AppendLine();
        foreach (EnumModel e in api.Enums)
        {
            sb.AppendLine($"/// <summary>{System.Security.SecurityElement.Escape(Names.OneLine(e.Doc).Length > 0 ? Names.OneLine(e.Doc) : e.CName)}</summary>");
            if (e.IsFlags)
            {
                sb.AppendLine("[System.Flags]");
            }

            sb.AppendLine($"public enum {e.CsName}");
            sb.AppendLine("{");
            foreach (EnumValueModel v in e.Values.Where(v => !overrides.InternalEnumMembers.ContainsKey(v.CName)))
            {
                // CUI writes the meaning of a constant beside it (`CUI_AXIS_HOURS, /* 12.25 is
                // 12:15 */`); a dev hovering the member should see that sentence, not the C name.
                string memberDoc = Names.OneLine(v.Doc);
                if (memberDoc.Length > 0)
                {
                    sb.AppendLine($"    /// <summary>{System.Security.SecurityElement.Escape(memberDoc)}</summary>");
                }

                sb.AppendLine(v.Value.Length == 0 ? $"    {v.CsName}," : $"    {v.CsName} = {v.Value},");
            }

            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string Constants(Api api, Overrides overrides)
    {
        StringBuilder sb = new(Header);
        sb.AppendLine("namespace CuiSharp.Interop;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>Flag values from anonymous C enums (CUI_CHANGED, CUI_SUBMITTED, ...).</summary>");
        sb.AppendLine("internal static class CuiFlags");
        sb.AppendLine("{");
        foreach (ConstantModel c in api.Constants)
        {
            sb.AppendLine($"    internal const int {c.CName} = {c.Value};");
        }

        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("// Native array bounds are not selectable enum values in the managed API.");
        sb.AppendLine("internal static class NativeLimits");
        sb.AppendLine("{");
        foreach ((string name, ReasonOverride setting) in overrides.InternalEnumMembers)
        {
            EnumModel owner = api.Enums.SingleOrDefault(e => e.Values.Any(v => v.CName == name))
                ?? throw new InvalidOperationException($"internalEnumMembers {name}: expected a known C enumerand");
            if (string.IsNullOrWhiteSpace(setting.Why))
            {
                throw new InvalidOperationException($"internalEnumMembers {name}: expected a reason");
            }
            EnumValueModel value = owner.Values.Single(v => v.CName == name);
            sb.AppendLine($"    internal const int {owner.CsName}{value.CsName} = {value.Value};");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string Icons(Api api, string includeDir)
    {
        StringBuilder sb = new(Header);
        sb.AppendLine("namespace CuiSharp;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>");
        sb.AppendLine("/// The Lucide glyphs CUI embeds, one private-use code point each, from");
        sb.AppendLine("/// CUI_ICON_* in cui_icons.h.");
        sb.AppendLine("/// </summary>");
        sb.AppendLine("public static class Icons");
        sb.AppendLine("{");
        Regex pattern = new("#define\\s+CUI_ICON_(\\w+)\\s+\"((?:\\\\x[0-9a-fA-F]{2})+)\"");
        foreach (Match match in pattern.Matches(File.ReadAllText(Path.Combine(includeDir, "cui", "cui_icons.h"))))
        {
            byte[] raw = [.. Regex.Matches(match.Groups[2].Value, "\\\\x([0-9a-fA-F]{2})")
                .Select(m => Convert.ToByte(m.Groups[1].Value, 16))];
            string text = Encoding.UTF8.GetString(raw);
            // Icons are public members: PascalCase, so Icons.ChevronDown rather
            // than the C macro spelling.
            sb.AppendLine($"    public const string {Names.Pascal(match.Groups[1].Value)} = \"{string.Concat(text.Select(c => $"\\u{(int)c:X4}"))}\";");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string AbiTests(Api api)
    {
        StringBuilder sb = new(Header);
        sb.AppendLine("using System.Runtime.CompilerServices;");
        sb.AppendLine("using System.Runtime.InteropServices;");
        sb.AppendLine("using CuiSharp.Interop;");
        sb.AppendLine();
        sb.AppendLine("namespace CuiSharp.Tests;");
        sb.AppendLine();
        sb.AppendLine("/// <summary>");
        sb.AppendLine("/// Every managed struct must match the C one byte for byte. The expected");
        sb.AppendLine("/// sizes and offsets come from libclang, so a CUI release that changes a");
        sb.AppendLine("/// struct fails here before it can corrupt a frame.");
        sb.AppendLine("/// </summary>");
        sb.AppendLine("public class GeneratedAbiTests");
        sb.AppendLine("{");
        sb.AppendLine("    [Fact]");
        sb.AppendLine("    public void AllRecordSizesAndOffsetsMatchTheNativeHeader()");
        sb.AppendLine("    {");
        sb.AppendLine("        List<string> errors = [];");
        foreach (StructModel str in api.Structs)
        {
            sb.AppendLine($"        Check(\"{str.CsName}.size\", {str.Size}, Unsafe.SizeOf<{str.CsName}>(), errors);");
            foreach (FieldModel field in str.Fields)
            {
                // A fixed buffer has no name Marshal.OffsetOf can take; its size and
                // the offsets of the fields around it pin the layout instead.
                if (field.IsFixedBuffer)
                {
                    continue;
                }

                sb.AppendLine($"        Check(\"{str.CsName}.{field.CsName}\", {field.Offset}, (int)Marshal.OffsetOf<{str.CsName}>(nameof({str.CsName}.{field.CsName})), errors);");
            }
        }

        sb.AppendLine("        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    private static void Check(string member, int expected, int actual, List<string> errors)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (expected != actual) errors.Add($\"{member}: native {expected}, managed {actual}\");");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }
}

// ---------------------------------------------------------------------------
// Idiomatic layer. Only mappings justified by type metadata are automatic.
// Unresolved pointers/arrays are reported, never guessed into a public API.
// ---------------------------------------------------------------------------

internal sealed record OptionField(FieldModel Native, string Name, string Type, string Expression,
    bool Hidden = false, string? InjectedType = null, string[]? Prepare = null);
internal sealed record AxisLabelOverride(string User, string Why);
internal sealed record AxisLabelPlan(FieldModel Callback, FieldModel User, string Name);
internal sealed record OptionPlan(StructModel Native, string Name, OptionField[] Fields, ExtraField[] Extra, AxisLabelPlan[] AxisLabels);
internal sealed record WidgetParam(string Name, string Type, string Mode, string? Default);
internal sealed record WidgetPlan(FunctionModel Native, string Name, string Return, WidgetParam[] Params,
    string[] Prepare, string[] Arguments, string[] WriteBack, FunctionModel? End, bool Clicked, InjectedParam[]? Injected = null,
    string? ReturnStatement = null)
{
    public InjectedParam[] InjectedParams => Injected ?? [];
}

/// <summary>One injected native record: the parameter, and the lines that own it.</summary>
internal sealed record InjectedParam(string Param, string Prepare, string Argument, string WriteBack, string? Capacity = null);

internal sealed record RecordPlan(StructModel Native, string Name, OptionField[] Fields, bool CanReadBack)
{
    /// <summary>True when the record can be handed back after the call.</summary>
    public bool CanWriteBack => Fields.All(f => f.Type is not ("string[]?" or "float[]?"));

    /// <summary>
    /// Every record gets a positional constructor. Native sentinels are skipped above, so
    /// the first field is always real data, and `new Candle(101, 106, 99, 105, 1200)` reads
    /// better than five assignments.
    /// </summary>
    public bool NeedsConstructor => Fields.Length > 0;
}

internal sealed class Idiomatic
{
    private readonly Api _api;
    private readonly Overrides _overrides;
    private readonly Dictionary<string, OptionPlan> _options = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pendingOptions = new(StringComparer.Ordinal);
    private readonly List<WidgetPlan> _widgets = [];

    // The widget wrappers as emitted, per header section: what the doc pages are planned from.
    // A plan that said what bindgen intended rather than what it wrote could make the rendered
    // reference describe a wrapper that does not exist, so the signatures are recorded at the
    // same emission sites that produce the code.
    private Dictionary<string, string>? _widgetCode;
    private Dictionary<string, List<(WidgetPlan W, string Signature)>>? _emitted;
    private readonly Dictionary<string, string> _pendingWidgets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _excludedWidgets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RecordPlan> _records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _recordByCs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _covered = new(StringComparer.Ordinal);

    // How widely a declaration's paragraph is used, which is what decides whether it describes the
    // component or the declaration: a record one function takes is the component's, a record six
    // functions take describes itself (`cui_viz_item`).
    private readonly Dictionary<string, int> _paramUsers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _fieldUsers = new(StringComparer.Ordinal);

    // The sentence an options struct took from the component around it, for the page that
    // documents the struct: `BlameOpts` should not say `cui_blame_opts` once the widget knows.
    private readonly Dictionary<string, string> _optionDocFallback = new(StringComparer.Ordinal);

    // Staged migration. Expanding this list must pass native behavior and
    // lifetime tests before another section's manual wrappers are removed.
    private static readonly string[] WidgetModules =
    [
        "Layout", "Text", "Buttons", "Selection controls", "Text input", "Navigation",
        "Menus and popovers", "Dialogs, sheets, toasts, alerts", "Feedback and display",
        "Data display", "Select, combobox, date picker", "More components", "Command palette (block)",
        "More actions", "More feedback", "Disclosure", "More inputs", "Pickers", "More charts",
        "Planning", "Code", "Media", "Motion and text effects", "Data grid", "AI interfaces",
        "Conversation", "Capture", "App chrome: menu bar, toolbar, status bar, document tabs",
        "Docking", "Terminal", "Emoji", "Hex viewer", "Flame graph", "Curve and gradient editors",
        "Tree table and path bar", "Markdown view", "Code editor", "Diff viewer", "Node editor",
        "Timeline", "Developer tools", "Key-value editor", "Problems panel", "Pipeline",
        "Query builder", "Schedule picker", "Keymap", "Commit graph", "Dependency graph",
        "Network waterfall", "Trace viewer", "Regular expressions and the regex tester",
        "Test explorer", "Stack trace", "HTTP request bar", "Uptime bars", "Time histogram",
        "Coverage", "Blame", "Feature flags", "API explorer",
        "Instruments: dot-matrix chart, event track, readout, dot-matrix display",
        "Voice", "Creative controls", "Board",
    ];

    public Idiomatic(Api api, Overrides overrides)
    {
        _api = api;
        _overrides = overrides;
        ValidateOverrides();
        CountDeclarationUsers();
        // A record may contain another record (a hex result holds a selection), so plan
        // in passes until nothing new resolves, then report whatever is left.
        List<KeyValuePair<string, NameOverride>> pendingRecords = overrides.RecordNames.ToList();
        while (pendingRecords.Count > 0)
        {
            int planned = 0;
            for (int i = pendingRecords.Count - 1; i >= 0; i--)
            {
                (string? cname, NameOverride? value) = pendingRecords[i];
                StructModel str = api.Structs.Single(s => s.CName == cname);
                RecordPlan record;
                try
                { record = PlanRecord(str, value.Name); }
                catch (NotSupportedException) { continue; }   // maybe a nested record is not planned yet

                _records.Add(cname, record);
                _recordByCs.Add(record.Name, cname);
                pendingRecords.RemoveAt(i);
                planned++;
            }

            if (planned > 0)
            {
                continue;
            }

            (string? left, NameOverride _) = pendingRecords[0];
            string reason;
            try
            { PlanRecord(api.Structs.Single(s => s.CName == left), overrides.RecordNames[left].Name); reason = "unknown"; }
            catch (NotSupportedException e) { reason = e.Message; }
            throw new InvalidOperationException($"Record {left} cannot be mapped: {reason}");
        }
        foreach (StructModel? str in api.Structs.Where(s => s.CName.EndsWith("_opts", StringComparison.Ordinal) || s.CName == "cui_box"))
        {
            if (_records.ContainsKey(str.CName))
            {
                continue;
            }

            try
            { _options.Add(str.CName, PlanOption(str)); }
            catch (NotSupportedException e) { _pendingOptions.Add(str.CName, e.Message); }
        }
        foreach (FunctionModel f in api.Functions)
        {
            // An explicit manual entry wins: a section can be excluded while one
            // reviewed hand-written wrapper (e.g. Ui.RequestRedraw) still exists.
            if (_overrides.ManualWidgets.ContainsKey(f.CName))
            {
                _excludedWidgets.Remove(f.CName);
                continue;
            }
            if (_overrides.ExcludedFunctions.TryGetValue(f.CName, out ReasonOverride? excludedFunction))
            {
                _excludedWidgets.Add(f.CName, excludedFunction.Why);
                continue;
            }

            if (overrides.ExcludedModules.TryGetValue(f.Module, out ReasonOverride? module))
            {
                _excludedWidgets.Add(f.CName, module.Why);
                continue;
            }
            if (!WidgetModules.Contains(f.Module))
            {
                continue;
            }

            if (f.CName.EndsWith("_end", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                WidgetPlan widget = PlanWidget(f);
                _widgets.Add(widget);
                _covered.Add(f.CName);
                if (widget.End is not null)
                {
                    _covered.Add(widget.End.CName);
                }
            }
            catch (NotSupportedException e) { _pendingWidgets.Add(f.CName, e.Message); }
        }
    }

    /// <summary>
    /// How many functions take each C record as a parameter, and how many structs hold a field of
    /// each C type. Both counts answer the same question later: is the paragraph attached to this
    /// declaration about the component, or about the declaration itself?
    /// </summary>
    private void CountDeclarationUsers()
    {
        foreach (FunctionModel function in _api.Functions)
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (ParamModel parameter in function.Params)
            {
                if (Pointee(parameter) is not { } spelling || !seen.Add(spelling))
                {
                    continue;
                }

                _paramUsers[spelling] = _paramUsers.GetValueOrDefault(spelling) + 1;
            }
        }

        foreach (StructModel str in _api.Structs)
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (FieldModel field in str.Fields)
            {
                if (!seen.Add(field.CType))
                {
                    continue;
                }

                _fieldUsers[field.CType] = _fieldUsers.GetValueOrDefault(field.CType) + 1;
            }
        }
    }

    private void ValidateOverrides()
    {
        foreach ((string? key, NameOverride? value) in _overrides.TypeAliases)
        {
            RequireReason(key, value.Why);
            if (!_api.Enums.Any(e => e.CsName == value.Name))
            {
                throw new InvalidOperationException($"Unknown enum for typedef alias: {key} / {value.Name}");
            }

            if (!_api.Structs.Any(s => s.Fields.Any(f => f.Type.Spelling == key))
                && !_api.Functions.Any(f => f.ReturnType.Spelling == key || f.Params.Any(p => p.Type.Spelling == key)))
            {
                throw new InvalidOperationException($"Unknown typedef alias: {key}");
            }
        }
        foreach ((string? key, NameOverride? value) in _overrides.OptionNames)
        {
            RequireReason(key, value.Why);
            if (!_api.Structs.Any(s => s.CName == key))
            {
                throw new InvalidOperationException($"Unknown option override: {key}");
            }
        }
        foreach ((string? key, NameOverride? value) in _overrides.OptionFieldNames)
        {
            RequireReason(key, value.Why);
            RequireField(key);
        }
        foreach ((string? key, InjectedField? value) in _overrides.InjectedFields)
        {
            RequireReason(key, value.Why);
            RequireField(key);
            if (value.Type != "nint")
            {
                throw new InvalidOperationException($"Unsupported injected field type: {key}");
            }
        }
        foreach ((string? key, ReasonOverride? value) in _overrides.OptionalInjectedParams)
        {
            RequireReason(key, value.Why);
            int dot = key.LastIndexOf('.');
            string function = key[..dot], param = key[(dot + 1)..];
            FunctionModel target = _api.Functions.SingleOrDefault(f => f.CName == function)
                ?? throw new InvalidOperationException($"Unknown function for optional injected parameter: {key}");
            // A matching name on some other widget is not an injection this signature owns.
            bool UsesOption(string fieldKey) => target.Params.Any(p => p.Type.Element is { } element
                && Trim(element.Spelling) == fieldKey[..fieldKey.IndexOf('.')]);
            if (!_overrides.InjectedFields.Any(e => UsesOption(e.Key) && ComponentParamName(e.Key, e.Value) == param)
                && !_overrides.OptionTextFields.Keys.Any(k => UsesOption(k) && OptionTextParam(k) == param)
                && !IsOptionPointerParam(target, param))
            {
                throw new InvalidOperationException($"Optional injected parameter needs a matching injected field: {key}");
            }
        }
        foreach ((string? key, DefaultOverride? value) in _overrides.ParameterDefaults)
        {
            RequireReason(key, value.Why);
            if (!_api.Functions.Any(f => f.Params.Any(p => f.CName + "." + p.CName == key)))
            {
                throw new InvalidOperationException($"Unknown parameter default: {key}");
            }
        }
        foreach ((string? key, StorageOverride? value) in _overrides.ParameterStorage)
        {
            RequireReason(key, value.Why);
            ParamModel? param = _api.Functions.SelectMany(f => f.Params.Select(p => (Key: f.CName + "." + p.CName, Param: p)))
                .SingleOrDefault(p => p.Key == key).Param;
            bool primitive = value.Storage == "frame" && param?.Type.Element?.Kind is "Float" or "Double" or "Int"
                && param.CsType.StartsWith("ref ", StringComparison.Ordinal);
            bool nativeValue = value.Storage == "value" && param is not null
                && (param.CsType.StartsWith("ref Native", StringComparison.Ordinal)
                    || param.CsType.StartsWith("in Native", StringComparison.Ordinal));
            // An enum the caller holds over a C int*: the parameter must be an int and the
            // override must name the type, or the wrapper would pass `ref int` to a typed call.
            bool enumValue = value.Storage == "enum" && value.Type is { Length: > 0 }
                && param?.CsType.StartsWith("ref int", StringComparison.Ordinal) == true;
            if (!primitive && !nativeValue && !enumValue)
            {
                throw new InvalidOperationException($"Unsupported parameter storage override: {key}");
            }
        }
        foreach ((string? key, NameOverride? value) in _overrides.RecordNames)
        {
            RequireReason(key, value.Why);
            if (!_api.Structs.Any(s => s.CName == key))
            {
                throw new InvalidOperationException($"Unknown record: {key}");
            }
        }
        foreach ((string? key, CountFieldOverride? value) in _overrides.RecordFieldCounts)
        {
            RequireReason(key, value.Why);
            RequireField(key);
            string structName = key[..key.IndexOf('.')];
            StructModel str = _api.Structs.Single(s => s.CName == structName);
            FieldModel array = str.Fields.Single(f => structName + "." + f.CName == key);
            if (!_overrides.RecordNames.ContainsKey(structName) || array.Type.Kind != "Pointer"
                || !str.Fields.Any(f => f.CName == value.Count && f.Type.Kind == "Int"))
            {
                throw new InvalidOperationException($"Unsupported input record count: {key} -> {value.Count}");
            }
        }
        foreach ((string? key, ReasonOverride? value) in _overrides.OutParams)
        {
            RequireReason(key, value.Why);
            ParamModel param = _api.Functions.SelectMany(f => f.Params.Select(p => (Key: f.CName + "." + p.CName, Param: p)))
                .SingleOrDefault(p => p.Key == key).Param;
            if (param?.Type.Element is not { Kind: "Int" or "Bool" or "Float" or "UInt" })
            {
                throw new InvalidOperationException($"Unsupported out parameter: {key}");
            }
        }
        foreach ((string? key, ArrayLengthOverride? value) in _overrides.ArrayLengths)
        {
            RequireReason(key, value.Why);
            if (!_api.Functions.Any(f => f.CName + "." + f.Params.FirstOrDefault(p => f.CName + "." + p.CName == key)?.CName == key))
            {
                throw new InvalidOperationException($"Unknown array parameter: {key}");
            }

            if (value.Length.Length == 0)
            {
                throw new InvalidOperationException($"Array length without an expression: {key}");
            }
        }
        foreach ((string? key, InOutArrayOverride? value) in _overrides.InOutArrays)
        {
            RequireReason(key, value.Why);
            if (!_api.Functions.Any(f => f.CName + "." + f.Params.FirstOrDefault(p => f.CName + "." + p.CName == key)?.CName == key))
            {
                throw new InvalidOperationException($"Unknown parameter: {key}");
            }

            if (value.ChangedWhen is not null)
            {
                throw new InvalidOperationException($"{key}: changedWhen is retired. The wrapper compares the block it sent with the block the call left, so a widget's return value cannot contradict it; drop the key.");
            }
        }
        foreach ((string? key, ReasonOverride? value) in _overrides.InputOnlyArrays)
        {
            RequireReason(key, value.Why);
            int dot = key.IndexOf('.');
            FunctionModel? function = dot < 0 ? null : _api.Functions.SingleOrDefault(f => f.CName == key[..dot]);
            ParamModel? parameter = function?.Params.SingleOrDefault(p => p.CName == key[(dot + 1)..]);
            if (function is null || parameter is null)
            {
                throw new InvalidOperationException($"Unknown parameter: {key}");
            }

            if (parameter.Type.Kind != "Pointer")
            {
                throw new InvalidOperationException($"{key}: inputOnlyArrays names an array parameter, and this one is not a pointer");
            }
        }
        foreach ((string? key, CapacityOverride? value) in _overrides.CapacityParams)
        {
            RequireReason(key, value.Why);
            int dot = key.IndexOf('.');
            FunctionModel? function = dot < 0 ? null : _api.Functions.SingleOrDefault(f => f.CName == key[..dot]);
            ParamModel? capacity = function?.Params.SingleOrDefault(p => p.CName == key[(dot + 1)..]);
            if (function is null || capacity is null)
            {
                throw new InvalidOperationException($"Unknown parameter: {key}");
            }

            // The pointer being described has to be in the same signature, and the length it derives
            // from has to be somewhere in the call: a typo in the array name would otherwise pass a
            // length meant for nothing and leave the pointer under-described at run time.
            ParamModel? derived = function.Params.SingleOrDefault(p => p.CName == value.Array) ?? throw new InvalidOperationException($"Capacity override names an array the signature does not take: {key} -> {value.Array}");
            if (capacity.Type.Kind != "Int" || derived.Type.Kind != "Pointer")
            {
                throw new InvalidOperationException($"Capacity override needs an int count beside a pointer: {key} -> {value.Array}");
            }
        }
        foreach ((string? key, OptionArrayCheck? value) in _overrides.OptionArrayChecks)
        {
            RequireReason(key, value.Why);
            if (!_api.Structs.Any(s => s.Fields.Any(f => s.CName + "." + f.CName == key)))
            {
                throw new InvalidOperationException($"Unknown option field: {key}");
            }
        }
        foreach ((string? key, PointerFieldOverride? value) in _overrides.OptionPointers)
        {
            RequireReason(key, value.Why);
            if (!_api.Structs.Any(s => s.Fields.Any(f => s.CName + "." + f.CName == key)))
            {
                throw new InvalidOperationException($"Unknown option field: {key}");
            }
        }
        foreach ((string? key, ScopeResultOverride? value) in _overrides.ScopeResults)
        {
            RequireReason(key, value.Why);
            if (!_api.Functions.Any(f => f.CName == key))
            {
                throw new InvalidOperationException($"Unknown scope: {key}");
            }

            if (value.Type.Length == 0)
            {
                throw new InvalidOperationException($"Scope result without a type: {key}");
            }
        }
        foreach ((string? key, ItemListOverride? value) in _overrides.ItemLists)
        {
            RequireReason(key, value.Why);
            FunctionModel function = _api.Functions.FirstOrDefault(f => f.CName == key)
                ?? throw new InvalidOperationException($"Unknown item list: {key}");
            if (value.Kind.Length == 0)
            {
                throw new InvalidOperationException($"Item list without a kind: {key}");
            }

            foreach (string parameter in (string[])[value.Items, value.Index])
            {
                if (!function.Params.Any(p => p.CName == parameter))
                {
                    throw new InvalidOperationException($"Item list {key} has no parameter {parameter}");
                }
            }
        }
        foreach ((string? key, TriggerOverride? value) in _overrides.Triggers)
        {
            RequireReason(key, value.Why);
            FunctionModel function = _api.Functions.FirstOrDefault(f => f.CName == key)
                ?? throw new InvalidOperationException($"Unknown trigger: {key}");
            // The trigger is named by the same text the app gives the container; a begin
            // without one draws no trigger that could carry a name.
            if (!function.Params.Any(p => p.Type.Kind == "Pointer" && p.Type.Element is { Kind: "Char_S" or "Char_U" }))
            {
                throw new InvalidOperationException($"Trigger without a text parameter: {key}");
            }

            if (value.Kind.Length == 0)
            {
                throw new InvalidOperationException($"Trigger without a kind: {key}");
            }
        }
        foreach ((string? key, TextFieldOverride? value) in _overrides.TextFields)
        {
            RequireReason(key, value.Why);
            if (!_api.Functions.Any(f => f.CName + "." + f.Params.FirstOrDefault(p => f.CName + "." + p.CName == key)?.CName == key))
            {
                throw new InvalidOperationException($"Unknown text field parameter: {key}");
            }

            if (value.Capacity.Length == 0)
            {
                throw new InvalidOperationException($"Text field without a capacity: {key}");
            }
        }
        foreach ((string? key, ReasonOverride? value) in _overrides.StringResults)
        {
            RequireReason(key, value.Why);
            if (!_api.Functions.Any(f => f.CName == key))
            {
                throw new InvalidOperationException($"Unknown function: {key}");
            }
        }
        foreach ((string? key, NameOverride? value) in _overrides.ReturnTypes)
        {
            RequireReason(key, value.Why);
            FunctionModel function = _api.Functions.SingleOrDefault(f => f.CName == key)
                ?? throw new InvalidOperationException($"Unknown function: {key}");
            // The result is cast, so it has to be a value the cast can apply to.
            if (function.ReturnType.Kind != "Int")
            {
                throw new InvalidOperationException($"Return type override needs an int return: {key}");
            }
        }
        foreach ((string? key, ReasonOverride? value) in _overrides.ExcludedFunctions)
        {
            if (!_api.Functions.Any(f => f.CName == key))
            {
                throw new InvalidOperationException($"Unknown function: {key}");
            }

            if (value.Why.Length == 0)
            {
                throw new InvalidOperationException($"Reasonless exclusion: {key}");
            }
        }

        foreach ((string? key, ReasonOverride? value) in _overrides.ExcludedModules)
        {
            RequireReason(key, value.Why);
            if (!_api.Functions.Any(f => f.Module == key))
            {
                throw new InvalidOperationException($"Unknown module: {key}");
            }
        }
        foreach ((string? key, ExtraField[]? fields) in _overrides.ExtraOptionFields)
        {
            if (!_api.Structs.Any(s => s.CName == key))
            {
                throw new InvalidOperationException($"Unknown option for extra fields: {key}");
            }

            foreach (ExtraField field in fields)
            {
                RequireReason(key + "." + field.Name, field.Why);
                if (_api.Structs.Single(s => s.CName == key).Fields.Any(f => f.CsName == field.Name))
                {
                    throw new InvalidOperationException($"Extra field {key}.{field.Name} already exists in C");
                }
            }
        }
        foreach ((string? key, ScopeOverride? value) in _overrides.Scopes)
        {
            RequireReason(key, value.Why);
            FunctionModel? begin = _api.Functions.SingleOrDefault(f => f.CName == key);
            FunctionModel? end = _api.Functions.SingleOrDefault(f => f.CName == value.End);
            if (begin is null || end is null)
            {
                throw new InvalidOperationException($"Unknown scope pair: {key} / {value.End}");
            }

            if (end.CsReturn != "void" || end.Params.Length != 1 || value.Clicked && begin.ReturnType.Kind != "Bool")
            {
                throw new InvalidOperationException($"Unsupported scope semantics: {key} / {value.End}");
            }
            // deriveNamedId stands in for a begin that hides the id it derived from the app's
            // name; a begin that returns or reports more has other rules, so fail if the pair
            // ever changes shape.
            if (value.DeriveNamedId && (begin.ReturnType.Kind != "Void" || value.Clicked))
            {
                throw new InvalidOperationException($"deriveNamedId needs a void, always-open begin: {key}");
            }
        }
        foreach ((string? key, ReasonOverride? reason) in _overrides.ManualWidgets)
        {
            RequireReason(key, reason.Why);
            if (_overrides.ExcludedFunctions.ContainsKey(key))
            {
                throw new InvalidOperationException($"{key} cannot be both manual and excluded; keep the manual entry.");
            }

            if (!_api.Functions.Any(f => f.CName == key))
            {
                throw new InvalidOperationException($"Unknown manual widget: {key}");
            }
        }
        foreach ((string? key, ReasonOverride? value) in _overrides.HiddenOptionFields)
        {
            RequireReason(key, value.Why);
            RequireField(key);
        }
        HashSet<string> axisUserFields = new(StringComparer.Ordinal);
        foreach ((string? key, AxisLabelOverride? value) in _overrides.AxisLabels)
        {
            RequireReason(key, value.Why);
            RequireField(key);
            int dot = key.IndexOf('.');
            StructModel options = _api.Structs.Single(s => s.CName == key[..dot]);
            FieldModel callback = options.Fields.Single(f => f.CName == key[(dot + 1)..]);
            string userKey = options.CName + "." + value.User;
            if (!options.CName.EndsWith("_opts", StringComparison.Ordinal)
                || callback.Type.Spelling != "cui_axis_label_fn"
                || callback.Type.Element is not
                {
                    Kind: "FunctionProto", Spelling:
                    "void (void *, double, char *, unsigned long long)" or "void (void *, double, char *, unsigned long)"
                }
                || !options.Fields.Any(f => f.CName == value.User && f.CType == "void *")
                || !axisUserFields.Add(userKey)
                || _overrides.HiddenOptionFields.ContainsKey(key) || _overrides.HiddenOptionFields.ContainsKey(userKey))
            {
                throw new InvalidOperationException($"Axis label {key} needs the CUI axis callback ABI and its own void * user field: {userKey}");
            }
        }
        foreach ((string? key, CountFieldOverride? value) in _overrides.OptionFieldCounts)
        {
            RequireReason(key, value.Why);
            RequireField(key);
            string structName = key[..key.IndexOf('.')];
            if (!_api.Structs.Single(s => s.CName == structName).Fields.Any(f => f.CName == value.Count))
            {
                throw new InvalidOperationException($"Unknown count field: {key} -> {value.Count}");
            }
        }
        foreach ((string? key, ConstantArg? value) in _overrides.ConstantArgs)
        {
            RequireReason(key, value.Why);
            if (!_api.Functions.Any(f => f.Params.Any(p => f.CName + "." + p.CName == key)))
            {
                throw new InvalidOperationException($"Unknown parameter: {key}");
            }
        }
        HashSet<string> textCapacities = new(StringComparer.Ordinal);
        foreach ((string? key, OptionTextField? value) in _overrides.OptionTextFields)
        {
            RequireReason(key, value.Why);
            RequireField(key);
            if (value.Capacity <= 0)
            {
                throw new InvalidOperationException($"Option text field {key} needs a positive capacity");
            }

            int dot = key.IndexOf('.');
            FieldModel[] fields = _api.Structs.Single(s => s.CName == key[..dot]).Fields;
            FieldModel text = fields.Single(f => f.CName == key[(dot + 1)..]);
            if (text.Type.Kind != "Pointer" || text.Type.Element is not { Kind: "Char_S" or "Char_U", IsConst: false })
            {
                throw new InvalidOperationException($"Option text field {key} needs a mutable char pointer");
            }

            string capacity = TextCapacityName(text.CName, value);
            if (!fields.Any(f => f.CName == capacity && f.CsType == "nuint")
                || !textCapacities.Add(key[..(dot + 1)] + capacity))
            {
                throw new InvalidOperationException($"Option text field {key} needs a distinct size_t capacity field: {capacity}");
            }
        }
    }

    private string OptionTextParam(string key) => Names.Escape(Names.Camel(
        _overrides.OptionFieldNames.TryGetValue(key, out NameOverride? rename) ? rename.Name : key[(key.IndexOf('.') + 1)..]));

    private static string TextCapacityName(string textField, OptionTextField value) =>
        value.CapacityField ?? textField + "_cap";

    // The capacity field need not follow the buffer or have its name (label_edit / label_cap).
    private string? OptionTextForCapacity(string structName, string fieldName)
    {
        foreach ((string? key, OptionTextField? value) in _overrides.OptionTextFields)
        {
            if (!key.StartsWith(structName + ".", StringComparison.Ordinal))
            {
                continue;
            }

            string textField = key[(structName.Length + 1)..];
            if (TextCapacityName(textField, value) == fieldName)
            {
                return textField;
            }
        }
        return null;
    }

    /// <summary>Matches an optional injected parameter to the scalar pointer option that supplies it.</summary>
    private bool IsOptionPointerParam(FunctionModel function, string param) =>
        _overrides.OptionPointers.Keys.Any(key =>
        {
            int dot = key.LastIndexOf('.');
            if (dot < 0 || !function.Params.Any(p => p.Type.Element is { } element
                && Trim(element.Spelling) == key[..dot]))
            {
                return false;
            }

            StructModel? str = _api.Structs.FirstOrDefault(s => s.CName == key[..dot]);
            FieldModel? field = str?.Fields.FirstOrDefault(f => f.CName == key[(dot + 1)..]);
            string name = _overrides.OptionFieldNames.TryGetValue(key, out NameOverride? rename) ? rename.Name : field?.CsName ?? "";
            return field is not null && Names.Escape(Names.Camel(name)) == param;
        });

    private void RequireField(string key)
    {
        if (!_api.Structs.Any(s => s.Fields.Any(f => s.CName + "." + f.CName == key)))
        {
            throw new InvalidOperationException($"Unknown option field: {key}");
        }
    }

    private static void RequireReason(string key, string why)
    {
        if (string.IsNullOrWhiteSpace(why))
        {
            throw new InvalidOperationException($"Override {key} needs a why.");
        }
    }

    /// <summary>
    /// The parameter name an injected option field becomes in the wrapper: the name it was given,
    /// or the camel-cased record it is stored in, which is what <see cref="WidgetPlan"/> emits.
    /// </summary>
    private static string ComponentParamName(string fieldKey, InjectedField field) =>
        field.Param ?? (field.Record is { } record
            ? Names.Camel(record)
            : fieldKey[(fieldKey.LastIndexOf('.') + 1)..]);

    private OptionPlan PlanOption(StructModel str)
    {
        string name = _overrides.OptionNames.TryGetValue(str.CName, out NameOverride? rename)
            ? rename.Name : Names.Pascal(str.CName[4..]);
        List<OptionField> fields = new();
        AxisLabelPlan[] callbacks = _overrides.AxisLabels.Where(e => e.Key.StartsWith(str.CName + ".", StringComparison.Ordinal))
            .Select(e =>
            {
                FieldModel callback = str.Fields.Single(f => f.CName == e.Key[(str.CName.Length + 1)..]);
                return new AxisLabelPlan(callback, str.Fields.Single(f => f.CName == e.Value.User),
                    _overrides.OptionFieldNames.TryGetValue(e.Key, out NameOverride? rename) ? rename.Name : callback.CsName);
            }).ToArray();
        // An options struct may hold any array whose length native reads separately: strings,
        // floats, or records (chart annotations). All three derive the count the same way.
        FieldModel[] arrays = str.Fields.Where(f => IsArrayField(f.Type)).ToArray();
        foreach (FieldModel f in str.Fields)
        {
            string key = str.CName + "." + f.CName;
            string fieldName = _overrides.OptionFieldNames.TryGetValue(key, out NameOverride? fieldRename) ? fieldRename.Name : f.CsName;
            if (f.CName == "_")
            {
                fields.Add(new(f, fieldName, "int", "0", Hidden: true));
                continue;
            }
            if (_overrides.HiddenOptionFields.ContainsKey(key) || callbacks.Any(c => c.Callback == f || c.User == f))
            {
                // A callback or its user pointer: nothing the caller can set through the
                // struct, and native treats the zero as "not provided".
                fields.Add(new(f, fieldName, f.CsType, "default", Hidden: true));
                continue;
            }
            if (_overrides.OptionTextFields.ContainsKey(key))
            {
                // A buffer the wrapper rents for the caller: it is a `ref string` parameter
                // beside the options, so ToNative takes the rented pointer (and the hidden
                // capacity field that follows it takes its size).
                string textType = f.Type.Element?.Kind is "Char_S" or "Char_U" ? "string" : "int";
                fields.Add(new(f, fieldName, textType, Names.Escape(Names.Camel(f.CName)), true, textType));
                continue;
            }
            if (_overrides.InjectedFields.TryGetValue(key, out InjectedField? injected))
            {
                fields.Add(new(f, fieldName, injected.Type, Names.Escape(Names.Camel(f.CName)), true, injected.Type));
                continue;
            }
            if (_overrides.OptionPointers.TryGetValue(key, out PointerFieldOverride? pointer))
            {
                // A pointer to one value: the wrapper owns the storage for the call.
                fields.Add(new(f, fieldName, pointer.Type, Names.Escape(Names.Camel(f.CName)), true, pointer.Type));
                continue;
            }
            if (OptionTextForCapacity(str.CName, f.CName) is not null)
            {
                // The capacity of that rented buffer: the wrapper passes the size it
                // actually allocated, so the widget cannot overrun it.
                fields.Add(new(f, fieldName, "nuint", Names.Escape(Names.Camel(f.CName)), true, "nuint"));
                continue;
            }
            FieldModel? countedArray = arrays.FirstOrDefault(a => CountsFor(str.CName, a.CName, f.CName));
            if (countedArray is not null)
            {
                string arrayName = _overrides.OptionFieldNames.TryGetValue(str.CName + "." + countedArray.CName, out NameOverride? ar)
                    ? ar.Name : countedArray.CsName;
                fields.Add(new(f, fieldName, "int", $"{arrayName}?.Length ?? 0", Hidden: true));
                continue;
            }
            (string? type, string? expression) = MapValue(f, fieldName);
            if (f.CName is "icons" or "item_icons")
            {
                // Icon arrays are checked against the widget's item count by the wrapper.
            }
            else if (IsArrayField(f.Type)
                && !str.Fields.Any(c => CountsFor(str.CName, f.CName, c.CName))
                && !_overrides.OptionArrayChecks.ContainsKey(key))
            {
                // No count field: either the widget derives the length (with a guard the
                // wrapper emits) or nothing can check it, which is not acceptable.
                throw new NotSupportedException($"{f.CName}: array length depends on widget parameters");
            }
            fields.Add(new(f, fieldName, type, expression));
        }
        return new(str, name, [.. fields],
            _overrides.ExtraOptionFields.TryGetValue(str.CName, out ExtraField[]? extra) ? extra : [], callbacks);
    }

    /// <summary>
    /// Maps one C field to a friendly C# field and its native expression. Shared
    /// by options and data records so a new upstream field is handled once.
    /// </summary>
    private (string Type, string Expression) MapValue(FieldModel f, string fieldName)
    {
        string type = FriendlyValue(f.Type, f.CsType);
        string expression = ToNativeValue(f.Type, fieldName);
        if (f.Type.Kind != "Pointer" && _records.TryGetValue(Trim(f.Type.Spelling), out RecordPlan? nested))
        {
            return (nested.Name, $"{fieldName}.ToNative()");
        }

        if (IsString(f.Type))
        {
            return ("string?", $"Utf8.Get({fieldName})");
        }

        if (f.Type.Kind == "Pointer" && f.Type.Element?.IsConst == true
            && _records.TryGetValue(Trim(f.Type.Element.Spelling), out RecordPlan? element))
        {
            return ($"{element.Name}[]?", $"{element.Name}.ToFrameArray({fieldName})");
        }

        if (IsStringArray(f.Type) || IsFloatArray(f.Type) || IsDoubleArray(f.Type) || IsByteArray(f.Type))
        {
            return IsStringArray(f.Type)
                ? ("string[]?", $"UiMarshal.Strings({fieldName})")
                : IsDoubleArray(f.Type)
                    ? ("double[]?", $"UiMarshal.Values<double>({fieldName})")
                    : IsByteArray(f.Type)
                        ? ("byte[]?", $"UiMarshal.Values<byte>({fieldName})")
                        : ("float[]?", $"UiMarshal.Values<float>({fieldName})");
        }

        if (IsColorArray(f.Type))
        {
            return ("Color[]?", $"UiMarshal.Colors({fieldName})");
        }

        if (FriendlyEnumElement(f.Type) is { } enumName)
        {
            return ($"{enumName}[]?", $"UiMarshal.Values<{enumName}>({fieldName})");
        }

        if (f.Type.Kind is "Pointer" or "ConstantArray"
            || f.CsType.StartsWith("Native", StringComparison.Ordinal) && type == f.CsType)
        {
            throw new NotSupportedException($"{f.CName}: {f.CType} needs explicit ownership/length semantics");
        }

        return (type, expression);
    }

    private RecordPlan PlanRecord(StructModel str, string name)
    {
        List<OptionField> fields = new();
        foreach (FieldModel f in str.Fields)
        {
            if (f.CName == "_")
            {
                continue;
            }

            string fieldName = _overrides.OptionFieldNames.TryGetValue(str.CName + "." + f.CName, out NameOverride? rename)
                ? rename.Name : f.CsName;
            KeyValuePair<string, CountFieldOverride> countedArray = _overrides.RecordFieldCounts.FirstOrDefault(e =>
                e.Key.StartsWith(str.CName + ".", StringComparison.Ordinal) && e.Value.Count == f.CName);
            if (countedArray.Key is not null)
            {
                FieldModel array = str.Fields.Single(a => str.CName + "." + a.CName == countedArray.Key);
                string arrayName = _overrides.OptionFieldNames.TryGetValue(countedArray.Key, out NameOverride? ar) ? ar.Name : array.CsName;
                fields.Add(new(f, fieldName, "int", $"{arrayName}?.Length ?? 0", Hidden: true));
                continue;
            }
            if (f.IsFixedBuffer)
            {
                fields.Add(FixedArrayField(f, fieldName));
                continue;
            }

            (string? type, string? expression) = MapValue(f, fieldName);
            fields.Add(new(f, fieldName, type, expression));
        }
        // Read-back needs the value to survive the call: a field backed by a C pointer is
        // CUI's memory, while a fixed buffer belongs to the record the caller handed over.
        bool canReadBack = fields.All(f => !(f.Native.Type.Kind == "Pointer" && IsArrayField(f.Native.Type))
            && (f.Type != "string?" || f.Native.IsFixedBuffer));
        return new(str, name, [.. fields], canReadBack);
    }

    /// <summary>
    /// A fixed buffer inside a record: <c>char[N]</c> is text and a primitive <c>T[N]</c> an
    /// array of at most N. The record owns that storage, so it is copied in and out rather
    /// than pointed at, which is why the wrapper needs a statement to fill it.
    /// </summary>
    private static OptionField FixedArrayField(FieldModel f, string name)
    {
        int capacity = f.ArrayLength;
        string target = "n." + f.CsName;
        return f.Type.Element?.Kind switch
        {
            "Char_S" or "Char_U" => new(f, name, "string?", "",
                Prepare: [$"Utf8.WriteFixed({name}, (byte*){target}, {capacity});"]),
            "Bool" => new(f, name, "bool[]?", "",
                Prepare: [$"UiMarshal.WriteBooleans({name}, {target}, {capacity});"]),
            "Int" => new(f, name, "int[]?", "",
                Prepare: [$"UiMarshal.WriteValues({name}, {target}, {capacity});"]),
            "Float" => new(f, name, "float[]?", "",
                Prepare: [$"UiMarshal.WriteValues({name}, {target}, {capacity});"]),
            _ => throw new NotSupportedException($"{f.CName}: fixed array of {f.CType} needs a mapping"),
        };
    }

    public string Records()
    {
        StringBuilder sb = new(Emit.Header);
        sb.AppendLine("using System.Runtime.InteropServices;\nusing CuiSharp.Interop;\n\nnamespace CuiSharp;\n");
        foreach (RecordPlan record in _records.Values)
        {
            string recordDoc = Names.OneLine(record.Native.Doc);
            Summary(sb, (recordDoc.Length > 0 ? recordDoc + " " : "")
                + "Elements are copied into the frame arena by the wrapper.");
            sb.AppendLine($"public unsafe partial struct {record.Name}\n{{");
            foreach (OptionField? f in record.Fields.Where(f => !f.Hidden))
            {
                Summary(sb, f.Native.Doc.Length > 0 ? f.Native.Doc : f.Native.CType + " " + f.Native.CName, "    ");
                sb.AppendLine($"    public {f.Type} {f.Name};");
            }
            if (record.NeedsConstructor)
            {
                string parameters = string.Join(", ", record.Fields.Where(f => !f.Hidden).Select((f, i) =>
                    $"{f.Type} {f.Name}" + (i == 0 ? "" : f.Type == "string?" ? " = null" : " = default")));
                string assignments = string.Join(" ", record.Fields.Where(f => !f.Hidden).Select(f => $"this.{f.Name} = {f.Name};"));
                sb.AppendLine($"\n    public {record.Name}({parameters}) {{ {assignments} }}");
            }
            // A fixed buffer is filled after construction: a `fixed` field cannot appear in an
            // object initializer, and the copy needs a pointer to the record's own storage.
            OptionField[] prepared = record.Fields.Where(f => f.Prepare is not null).ToArray();
            if (prepared.Length == 0)
            {
                // The shape every record had before fixed buffers existed, kept so a new record
                // does not restyle the other sixty in the same diff.
                sb.AppendLine($"\n    internal readonly {record.Native.CsName} ToNative() => new()\n    {{");
                foreach (OptionField f in record.Fields)
                {
                    sb.AppendLine($"        {f.Native.CsName} = {f.Expression},");
                }

                sb.AppendLine("    };");
            }
            else
            {
                sb.AppendLine($"\n    internal readonly {record.Native.CsName} ToNative()");
                sb.AppendLine("    {");
                sb.AppendLine("        var n = new " + record.Native.CsName);
                sb.AppendLine("        {");
                foreach (OptionField? f in record.Fields.Where(f => f.Prepare is null))
                {
                    sb.AppendLine($"            {f.Native.CsName} = {f.Expression},");
                }

                sb.AppendLine("        };");
                foreach (string line in prepared.SelectMany(f => f.Prepare!))
                {
                    sb.AppendLine("        " + line);
                }

                sb.AppendLine("        return n;");
                sb.AppendLine("    }");
            }
            sb.AppendLine($"\n    /// <summary>Copies an array of these into the frame arena; the wrapper hands the pointer to CUI.</summary>");
            sb.AppendLine($"    internal static nint ToFrameArray({record.Name}[]? items)");
            sb.AppendLine("    {");
            sb.AppendLine("        if (items is null || items.Length is 0) return 0;\n        var block = Utf8.AllocFrame<" + record.Native.CsName + ">(items.Length);");
            sb.AppendLine("        for (int i = 0; i < items.Length; i++) block[i] = items[i].ToNative();");
            sb.AppendLine("        return (nint)block;\n    }");

            // Always emitted: a widget that returns one of these by value converts it,
            // including the strings, which are CUI frame memory and therefore copied.
            sb.AppendLine($"\n    internal static {record.Name} FromNative({record.Native.CsName} n) => new()\n    {{");
            foreach (OptionField? f in record.Fields.Where(f => !f.Hidden))
            {
                string value = f.Type switch
                {
                    "bool" => $"n.{f.Native.CsName} != 0",
                    "string?" when f.Native.IsFixedBuffer => $"Utf8.ReadFixed((byte*)n.{f.Native.CsName}, {f.Native.ArrayLength})",
                    "string?" => $"Marshal.PtrToStringUTF8(n.{f.Native.CsName})",
                    "bool[]?" => $"UiMarshal.ReadBooleans(n.{f.Native.CsName}, {f.Native.ArrayLength})",
                    "int[]?" or "float[]?" when f.Native.IsFixedBuffer =>
                        $"UiMarshal.ReadValues(n.{f.Native.CsName}, {f.Native.ArrayLength})",
                    _ when f.Native.Type.Kind == "Pointer" && IsArrayField(f.Native.Type) => "null",
                    "Size" or "Color" or "Date" or "RectF" => $"UiMarshal.FromNative(n.{f.Native.CsName})",
                    _ => f.Native.Type.Kind != "Pointer" && _records.TryGetValue(Trim(f.Native.Type.Spelling), out RecordPlan? nestedField)
                        ? $"{nestedField.Name}.FromNative(n.{f.Native.CsName})"
                        : f.Native.Type.Kind == "Pointer" && _records.ContainsKey(Trim(f.Native.Type.Element?.Spelling ?? ""))
                            ? "null"        // an array of records: the caller owns that memory
                            : $"n.{f.Native.CsName}",
                };
                sb.AppendLine($"        {f.Name} = {value},");
            }
            sb.AppendLine("    };");
            sb.AppendLine("}\n");
        }
        return sb.ToString();
    }

    private static bool IsString(CType t) => t.Kind == "Pointer" && t.Element is { Kind: "Char_S" or "Char_U", IsConst: true };
    private static bool IsStringArray(CType t) => t.Kind == "Pointer" && t.Element is not null && IsString(t.Element);
    private static bool IsFloatArray(CType t) => t.Kind == "Pointer" && t.Element is { Kind: "Float", IsConst: true };

    // `double` arrived with CUI 1.4 (a time axis is in hours, not floats), and an array of
    // it is read the same way: the count says how many, and the pointer says where.
    private static bool IsDoubleArray(CType t) => t.Kind == "Pointer" && t.Element is { Kind: "Double" };
    private static bool IsIntArray(CType t) => t.Kind == "Pointer" && t.Element is { Kind: "Int", IsConst: true };

    /// <summary>
    /// A `const cui_color *` is an array of colors, and `cui_color` is not a data record: it is the
    /// managed <c>Color</c> with a native layout, so the elements convert one at a time.
    /// </summary>
    private static bool IsColorArray(CType t) =>
        t.Kind == "Pointer" && t.Element is { Kind: "Record", IsConst: true } && Trim(t.Element.Spelling) == "cui_color";

    /// <summary>The friendly name of an enum an array points at, when it points at one.</summary>
    private string? FriendlyEnumElement(CType t)
    {
        if (t.Kind != "Pointer" || t.Element is not { Kind: "Enum", IsConst: true })
        {
            return null;
        }

        string spelling = Trim(t.Element.Spelling);
        foreach (EnumModel model in _api.Enums)
        {
            if (model.CName == spelling)
            {
                return model.CsName;
            }
        }

        return null;
    }

    /// <summary>An option field the wrapper turns into an array: strings, floats, doubles, bytes, colors, enums, or records.</summary>
    private bool IsArrayField(CType t) =>
        IsStringArray(t) || IsFloatArray(t) || IsDoubleArray(t) || IsByteArray(t)
        || IsColorArray(t) || FriendlyEnumElement(t) is not null || IsRecordArray(t);

    /// <summary>An array of records the wrapper converts into the frame arena, like `cui_chart_annotation`.</summary>
    private bool IsRecordArray(CType t) =>
        t.Kind == "Pointer" && t.Element?.IsConst == true && _records.ContainsKey(Trim(t.Element.Spelling));

    /// <summary>
    /// The C# type that stands for a primitive C array element in a span. Only the types an
    /// in-place array is made of are listed: a struct that is not a record has no conversion,
    /// and reaching for one should stop the run, not pick a type.
    /// </summary>
    private static string PrimitiveElement(CType element, string function, string param) => element.Kind switch
    {
        "Double" => "double",
        "Float" => "float",
        "Int" => "int",
        "Bool" => "bool",
        _ => throw new NotSupportedException(
            $"{function}: {param} is an in-place array of {element.Spelling}, which has no span type yet"),
    };

    private bool IsArrayParam(FunctionModel function, int index, ParamModel param) =>
        IsStringArray(param.Type) || IsFloatArray(param.Type) || IsDoubleArray(param.Type)
            || IsIntArray(param.Type) || IsByteArray(param.Type)
            || IsVoidBytes(param.Type) || RecordElement(param.Type) is not null
            ? IsAdjacentCount(function, index) || _overrides.ArrayLengths.ContainsKey(function.CName + "." + param.CName)
            : false;

    private static bool IsAdjacentCount(FunctionModel function, int index) =>
        index + 1 < function.Params.Length
        && IsCount(function.Params[index + 1])
        && function.Params[index + 1].CName is "count" or "size" or "len" or "length" or "bytes"
            || index + 1 < function.Params.Length
                && IsCount(function.Params[index + 1])
                && function.Params[index + 1].CName.EndsWith("_count", StringComparison.Ordinal);

    private static bool IsPrimitiveName(string type) => type is "bool" or "int" or "uint" or "float";

    private static bool IsCount(ParamModel p) =>
        p.Type.Kind is "Int" or "UInt" or "Long" or "ULong" or "ULongLong";

    private static bool IsByteArray(CType t) => t.Kind == "Pointer" && t.Element is { Kind: "UChar" or "UInt8", IsConst: true };

    /// <summary>`const void *` with a byte count: the same bytes under a different spelling.</summary>
    private static bool IsVoidBytes(CType t) => t.Kind == "Pointer" && t.Element is { Kind: "Void", IsConst: true };

    /// <summary>The friendly record name for a <c>const T *items</c> pointer, if T is a generated record.</summary>
    private string? RecordElement(CType t) =>
        t.Kind == "Pointer" && t.Element is { Kind: "Record" } element
            && _records.TryGetValue(element.Spelling.Replace("const ", "", StringComparison.Ordinal).Trim(), out RecordPlan? record)
            ? record.Name : null;
    private static bool CountMatches(string array, string count) => count.EndsWith("_count", StringComparison.Ordinal)
        && (array == count[..^6] || array == count[..^6] + "s");

    /// <summary>
    /// Whether `count` holds the length of `array`. Native naming is regular enough for
    /// `x`/`x_count`, but not for every field (`meter`/`meter_channels`), so an override
    /// can name the pair outright.
    /// </summary>
    private bool CountsFor(string structCName, string array, string count) =>
        CountMatches(array, count)
        || (_overrides.OptionFieldCounts.TryGetValue(structCName + "." + array, out CountFieldOverride? alias) && alias.Count == count);

    private static string FriendlyValue(CType type, string raw) => type.Kind == "Bool" ? "bool" : raw switch
    {
        "NativeSize" => "Size",
        "NativeColor" => "Color",
        "NativeDate" => "Date",
        "NativeRect" => "RectF",
        "nuint" => "ulong",
        _ => raw,
    };

    private static string ToNativeValue(CType type, string value) => type.Kind == "Bool" ? $"(byte)({value} ? 1 : 0)"
        : type.Spelling is "cui_size" or "cui_color" or "cui_date" or "cui_rect" ? $"UiMarshal.ToNative({value})"
        : type.Spelling is "size_t" or "const size_t" or "uintptr_t" or "const uintptr_t" or "cui_texture" or "const cui_texture" ? $"(nuint)({value})"
        : value;

    private static void Summary(StringBuilder sb, string text, string indent = "") =>
        sb.AppendLine($"{indent}/// <summary>{System.Security.SecurityElement.Escape(text)}</summary>");

    public string Options()
    {
        StringBuilder sb = new(Emit.Header);
        sb.AppendLine("using CuiSharp.Interop;\n\nnamespace CuiSharp;\n");
        foreach (OptionPlan option in _options.Values)
        {
            // The paragraph above an options struct says what the component is for, which is worth
            // more than the sentence that the fields are optional. When it wrote none there, the
            // widget that reads this struct found the description elsewhere and left it here.
            string componentDoc = Names.OneLine(option.Native.Doc.Length > 0
                ? option.Native.Doc
                : _optionDocFallback.GetValueOrDefault(option.Native.CName, ""));
            const string Optional = "All fields are optional; zero selects the native default.";
            Summary(sb, componentDoc.Length == 0 ? option.Native.CName + ". " + Optional
                : componentDoc.Contains(Optional, StringComparison.Ordinal) ? componentDoc
                : componentDoc + " " + Optional);
            sb.AppendLine($"public partial struct {option.Name}\n{{");
            foreach (OptionField? f in option.Fields.Where(f => !f.Hidden))
            {
                Summary(sb, f.Native.Doc.Length > 0 ? f.Native.Doc : f.Native.CType + " " + f.Native.CName, "    ");
                sb.AppendLine($"    public {f.Type} {f.Name};");
            }
            foreach (ExtraField extra in option.Extra)
            {
                Summary(sb, "C# only: " + extra.Why, "    ");
                sb.AppendLine($"    public {extra.Type} {extra.Name};");
            }
            // A wrapper-provided field arrives as the address of native storage, so the
            // converter takes a pointer even when the public value is a primitive.
            string parameters = string.Join(", ", option.Fields.Where(f => f.InjectedType is not null)
                .Select(f => (f.Native.Type.Kind == "Pointer" ? "nint" : f.InjectedType) + " " + f.Expression));
            sb.AppendLine($"\n    internal readonly {option.Native.CsName} ToNative({parameters}) => new()\n    {{");
            foreach (OptionField f in option.Fields)
            {
                sb.AppendLine($"        {f.Native.CsName} = {f.Expression},");
            }

            sb.AppendLine("    };");
            if (option.AxisLabels.Length > 0)
            {
                foreach (AxisLabelPlan callback in option.AxisLabels)
                {
                    Summary(sb, callback.Callback.Doc, "    ");
                    sb.AppendLine($"    public Func<double, string?>? {callback.Name};");
                }
                sb.AppendLine($"\n    internal readonly void BindCallbacks(UiFrameState frame, ref {option.Native.CsName} options)\n    {{");
                foreach (AxisLabelPlan callback in option.AxisLabels)
                {
                    sb.AppendLine($"        if ({callback.Name} is {{ }} label{callback.Name})\n        {{");
                    sb.AppendLine($"            options.{callback.User.CsName} = FrameCallbacks.RentAxisLabel(frame, label{callback.Name});");
                    sb.AppendLine($"            options.{callback.Callback.CsName} = FrameCallbacks.AxisLabelPointer;\n        }}");
                }
                sb.AppendLine("    }");
            }
            sb.AppendLine("}\n");
        }
        return sb.ToString();
    }

    public string OptionTests()
    {
        // One test, not one per option: a swapped field or a missing sentinel is a
        // single generator bug, so a failure should name the option, not create
        // 119 separately enumerated test cases that all assert the same rule.
        StringBuilder sb = new(Emit.Header);
        sb.AppendLine("using System.Runtime.InteropServices;\nusing CuiSharp.Interop;\n\nnamespace CuiSharp.Tests;\n");
        sb.AppendLine("public unsafe class GeneratedOptionMappingTests\n{");
        sb.AppendLine($"    [Fact]\n    public void EveryGeneratedOptionMapsItsFields()\n    {{\n        Utf8.BeginFrame();");
        foreach (OptionPlan option in _options.Values)
        {
            sb.AppendLine($"\n        // {option.Native.CName}");
            sb.AppendLine($"        {{\n        var value = new {option.Name}\n        {{");
            foreach (OptionField? f in option.Fields.Where(f => !f.Hidden))
            {
                sb.AppendLine($"            {f.Name} = {Sample(f)},");
            }

            sb.AppendLine("        };");
            string args = string.Join(", ", option.Fields.Where(f => f.InjectedType is not null)
                .Select(f => InjectedSample(f)));
            sb.AppendLine($"        var native = value.ToNative({args});");
            foreach (OptionField f in option.Fields)
            {
                string at = "native." + f.Native.CsName;
                if (f.InjectedType is not null)
                {
                    sb.AppendLine($"        Assert.Equal({InjectedSample(f)}, {at});");
                }
                // A hidden field is either a native sentinel or a field the wrapper derives
                // (a count, a callback): the zero block below is its only guarantee, since
                // the friendly struct has nothing to compare it against.
                else if (f.Hidden)
                {
                    continue;
                }
                else if (f.Type == "bool")
                {
                    sb.AppendLine($"        Assert.Equal((byte)1, {at});");
                }
                else if (f.Type == "Size")
                {
                    sb.AppendLine($"        Assert.Equal(SizeKind.Fixed, {at}.Kind);\n        Assert.Equal(24f, {at}.Value);");
                }
                else if (f.Type == "Color")
                {
                    sb.AppendLine($"        Assert.Equal((byte)12, {at}.R);\n        Assert.Equal((byte)34, {at}.G);\n        Assert.Equal((byte)56, {at}.B);\n        Assert.Equal((byte)78, {at}.A);");
                }
                else if (f.Type == "string?")
                {
                    sb.AppendLine($"        Assert.Equal(\"é\", Marshal.PtrToStringUTF8({at}));");
                }
                else if (f.Type is "Date" or "RectF")
                {
                    sb.AppendLine($"        Assert.Equal(UiMarshal.ToNative(value.{f.Name}), {at});");
                }
                else if (f.Type == "string[]?")
                {
                    sb.AppendLine($"        Assert.Equal(\"one\", Marshal.PtrToStringUTF8(((nint*){at})[0]));\n        Assert.Equal(\"two\", Marshal.PtrToStringUTF8(((nint*){at})[1]));");
                }
                else if (f.Type == "float[]?")
                {
                    sb.AppendLine($"        Assert.Equal(3f, ((float*){at})[0]);\n        Assert.Equal(7f, ((float*){at})[1]);");
                }
                else if (f.Type.EndsWith("[]?", StringComparison.Ordinal))
                {
                    sb.AppendLine($"        Assert.NotEqual((nint)0, {at});");
                }
                else if (f.Native.CsType == "nuint")
                {
                    sb.AppendLine($"        Assert.Equal((nuint)value.{f.Name}, {at});");
                }
                else
                {
                    sb.AppendLine($"        Assert.Equal(value.{f.Name}, {at});");
                }
            }
            sb.AppendLine($"        var zero = default({option.Name}).ToNative({args});");
            foreach (OptionField? f in option.Fields.Where(f => f.InjectedType is null && f.Native.Type.Kind is "Pointer" or "Bool"))
            {
                sb.AppendLine($"        Assert.Equal({(f.Native.Type.Kind == "Pointer" ? "(nint)0" : "(byte)0")}, zero.{f.Native.CsName});");
            }

            sb.AppendLine("        }");
        }
        sb.AppendLine("    }\n}");
        return sb.ToString();
    }

    /// <summary>The value a generated test passes for a wrapper-supplied field, typed like the field.</summary>
    /// <summary>
    /// The value a generated test passes for a wrapper-supplied field. ToNative takes a
    /// pointer for any native pointer field, so only the byte-size field differs.
    /// </summary>
    private static string InjectedSample(OptionField field) => field.InjectedType == "nuint" ? "(nuint)123" : "(nint)123";

    private static string Sample(OptionField field) => field.Type switch
    {
        "bool" => "true",
        "Size" => "Size.Px(24)",
        "Color" => "new Color(12, 34, 56, 78)",
        "Date" => "new Date(2026, 11, 14)",
        "RectF" => "new RectF(1, 2, 3, 4)",
        "string?" => "\"é\"",
        "string[]?" => "[\"one\", \"two\"]",
        "float[]?" => "[3f, 7f]",
        "float" => "2.5f",
        "double" => "2.5",
        _ when field.Type.EndsWith("[]?", StringComparison.Ordinal) => $"[new {field.Type[..^3]}()]",
        _ => $"({field.Type})1",
    };

    private WidgetPlan PlanWidget(FunctionModel function)
    {
        if (function.Params.FirstOrDefault()?.Type.Element?.Spelling != "cui_ctx")
        {
            throw new NotSupportedException("not a UI-context function");
        }

        string stem = function.CName[4..];
        if (stem.EndsWith("_ex", StringComparison.Ordinal))
        {
            stem = stem[..^3];
        }

        FunctionModel? end = null;
        bool clicked = false;
        if (stem.EndsWith("_begin", StringComparison.Ordinal))
        {
            string endName = "cui_" + stem[..^6] + "_end";
            if (_overrides.Scopes.TryGetValue(function.CName, out ScopeOverride? scope))
            { endName = scope.End; clicked = scope.Clicked; }
            end = _api.Functions.SingleOrDefault(f => f.CName == endName);
            bool reports = _overrides.ScopeResults.ContainsKey(function.CName);
            if (end is null || (!reports && (end.CsReturn != "void" || end.Params.Length != 1)))
            {
                throw new NotSupportedException("scope end needs explicit result/ownership semantics");
            }

            stem = stem[..^6];
        }
        string? returnStatement = null;
        string returns;
        if (end is not null && _overrides.ScopeResults.TryGetValue(function.CName, out ScopeResultOverride? scopeResult))
        {
            returns = scopeResult.Type;
            returnStatement = "__scopeResult";
        }
        else if (end is not null)
        {
            returns = function.ReturnType.Kind == "Bool" && !clicked ? "OpenScope" : "LayoutScope";
        }
        else if (_records.TryGetValue(Trim(function.ReturnType.Spelling), out RecordPlan? returned))
        {
            // A widget that returns a struct by value: the record is the result, and
            // the wrapper converts it, so callers never see a native type.
            returns = returned.Name;
            returnStatement = $"return {returned.Name}.FromNative(__result);";
        }
        else if (FriendlyValue(function.ReturnType, function.CsReturn) is "Size" or "Color" or "Date" or "RectF")
        {
            returns = FriendlyValue(function.ReturnType, function.CsReturn);
            returnStatement = "return UiMarshal.FromNative(__result);";
        }
        else if (_overrides.StringResults.ContainsKey(function.CName))
        {
            // CUI returns frame memory: the wrapper copies it, so the caller owns a
            // managed string that outlives the frame.
            returns = "string?";
            returnStatement = "return Marshal.PtrToStringUTF8(__result);";
        }
        else if (_overrides.ReturnTypes.TryGetValue(function.CName, out NameOverride? typed))
        {
            // The int carries flag bits or an action code: name the type so the call site does
            // not have to cast, and so the constants travel with the return value.
            returns = typed.Name;
            returnStatement = $"return ({typed.Name})__result;";
        }
        else
        {
            returns = FriendlyValue(function.ReturnType, function.CsReturn);
        }
        if (returnStatement is null
            && (function.ReturnType.Kind == "Pointer" || returns.StartsWith("Native", StringComparison.Ordinal)))
        {
            throw new NotSupportedException("return needs typed result/ownership semantics");
        }

        List<WidgetParam> parameters = new();
        List<string> prepare = new();
        List<string> arguments = new()
        { "ui.Handle" };
        List<string> writeBack = new();
        List<string> stringArrays = new();
        List<InjectedParam> injectedParams = new();
        HashSet<string> consumedArgs = new(StringComparer.Ordinal);
        // Counts an edited array reports back: the parameter is skipped like other consumed
        // ones, but it has to stay writable so the new length reaches the caller.
        HashSet<string> rewrittenCounts = new(StringComparer.Ordinal);
        for (int i = 1; i < function.Params.Length; i++)
        {
            ParamModel p = function.Params[i];

            // A parameter the wrapper fills itself: derived from the data it already
            // has (a length) or a fixed convention, so the caller never supplies it.
            if (_overrides.ConstantArgs.TryGetValue(function.CName + "." + p.CName, out ConstantArg? constant))
            {
                arguments.Add(constant.Value);
                continue;
            }

            // A text field already passed this capacity; keep it in the signature (the
            // caller still says how big a buffer it wants) but not in the call.
            if (consumedArgs.Contains(p.CName))
            {
                // A buffer size the wrapper already used to rent storage still reads
                // well with a default, so the common call omits it. A count an edited
                // array reports back is `ref`, or the write-back would go nowhere.
                string? sizeDefault = _overrides.ParameterDefaults.TryGetValue(function.CName + "." + p.CName, out DefaultOverride? sd) ? sd.Value : null;
                parameters.Add(new(p.CsName, "int", rewrittenCounts.Contains(p.CName) ? "ref " : "", sizeDefault));
                continue;
            }

            // A capacity is the array's own length: letting the caller pass both makes them
            // disagree, and the widget writes up to the number it was told.
            if (_overrides.CapacityParams.TryGetValue(function.CName + "." + p.CName, out CapacityOverride? capacityOf))
            {
                arguments.Add($"({p.CsType})({capacityOf.Array}.Length)");
                continue;
            }

            string name = p.CsName;
            string type = FriendlyValue(p.Type, p.CsType);
            string mode = "";
            string? defaultValue = _overrides.ParameterDefaults.TryGetValue(function.CName + "." + p.CName, out DefaultOverride? d) ? d.Value : null;
            if (p.Type.Kind != "Pointer" && _records.TryGetValue(Trim(p.Type.Spelling), out RecordPlan? byValue))
            {
                type = byValue.Name;
                prepare.Add($"var __{name} = {name}.ToNative();");
                arguments.Add("__" + name);
            }
            else if (p.Type.Kind != "Pointer")
            {
                arguments.Add(ToNativeValue(p.Type, name));
            }
            else if (IsString(p.Type))
            { type = "UiText"; arguments.Add($"Utf8.Get({name})"); }
            else if (p.Type.Element!.IsConst && _options.TryGetValue(p.Type.Element.Spelling.Replace("const ", "", StringComparison.Ordinal).Trim(), out OptionPlan? option))
            {
                type = option.Name;
                name = "o";
                defaultValue = "default";
                List<string> readBack = new();
                List<string> nativeArgs = new();
                foreach (OptionField? field in option.Fields.Where(f => f.InjectedType is not null
                    || _overrides.OptionTextFields.ContainsKey(option.Native.CName + "." + f.Native.CName)))
                {
                    string optionFieldKey = option.Native.CName + "." + field.Native.CName;
                    if (OptionTextForCapacity(option.Native.CName, field.Native.CName) is { } textField)
                    {
                        nativeArgs.Add($"(nuint){OptionTextSlot(option.Native.CName + "." + textField)}.Capacity");
                        continue;
                    }
                    if (_overrides.OptionTextFields.TryGetValue(optionFieldKey, out OptionTextField? optionText))
                    {
                        // Use a separate pooled buffer for each widget so editing one cannot overwrite another.
                        string textParam = OptionTextParam(optionFieldKey);
                        string slot = OptionTextSlot(optionFieldKey);
                        ParamModel? id = function.Params.SingleOrDefault(p => p.CName == (optionText.IdParameter ?? "id"));
                        if (id is null && optionText.IdParameter is not null)
                        {
                            throw new NotSupportedException($"{optionFieldKey}: unknown id parameter {optionText.IdParameter}");
                        }

                        string key = id is not null && IsString(id.Type) ? id.CsName : $"\"{function.CName}\"";
                        string suffix = id is null || IsString(id.Type) ? "" : id.Type.Kind == "Int"
                            ? $" ^ unchecked((uint){id.CsName})"
                            : throw new NotSupportedException($"{optionFieldKey}: expected a text or int id, got {id.CsType}");
                        prepare.Add($"var {slot} = ui.RentText(Native.MakeId(ui.Handle, Utf8.Get({key})) ^ 0x{TextKeySalt(optionFieldKey):x8}u{suffix}, ref {textParam}, {optionText.Capacity});");
                        nativeArgs.Add($"(nint){slot}.Buffer");
                        readBack.Add($"if (Ui.TextChanged({slot})) {textParam} = Ui.DecodeText({slot});");
                        injectedParams.Add(new(textParam, prepare[^1], nativeArgs[^1], readBack[^1], $"(nuint){slot}.Capacity"));
                        parameters.Add(new(textParam, "string", "ref ", null));
                        continue;
                    }

                    if (IsPrimitiveName(field.InjectedType!) || field.InjectedType is "Date" or "Color" || _overrides.OptionPointers.ContainsKey(option.Native.CName + "." + field.Native.CName))
                    {
                        // Named after the option field it fills, so the call reads like the API.
                        string primitiveParam = Names.Escape(Names.Camel(field.Name));
                        string nativeLocal = $"__{primitiveParam}";
                        bool isDate = field.InjectedType == "Date";
                        bool isColor = field.InjectedType == "Color";
                        // A field declared in `optionPointers` with a type that is not a primitive
                        // is an enum: the caller hands over `ref Mods`, and the storage the widget
                        // writes through is that enum itself, whose layout is the C int.
                        bool isEnum = !isDate && !isColor && !IsPrimitiveName(field.InjectedType!);
                        string nativeType = isEnum ? field.InjectedType!
                            : isDate ? "NativeDate"
                            : isColor ? "NativeColor" : field.Native.Type.Element!.Kind switch
                            {
                                "Bool" => "byte",
                                "Float" => "float",
                                "UInt" => "uint",
                                _ => "int",
                            };
                        bool isFlag = nativeType == "byte";
                        prepare.Add(isDate || isColor
                            ? $"{nativeType} {nativeLocal} = UiMarshal.ToNative({primitiveParam});"
                            : isEnum
                                ? $"{nativeType} {nativeLocal} = {primitiveParam};"
                                : $"{nativeType} {nativeLocal} = ({nativeType})({primitiveParam}{(isFlag ? " ? 1 : 0" : "")});");
                        nativeArgs.Add($"(nint)(&{nativeLocal})");
                        readBack.Add(isDate || isColor
                            ? $"{primitiveParam} = UiMarshal.FromNative({nativeLocal});"
                            : isEnum
                                ? $"{primitiveParam} = {nativeLocal};"
                                : $"{primitiveParam} = {nativeLocal}{(isFlag ? " != 0" : "")};");
                        injectedParams.Add(new(primitiveParam, prepare[^1], nativeArgs[^1], readBack[^1]));
                        parameters.Add(new(primitiveParam, field.InjectedType!, "ref ", null));
                        continue;
                    }

                    // The wrapper owns this native record; options must never
                    // expose an address the caller could leave dangling.
                    string fieldKey = option.Native.CName + "." + field.Native.CName;
                    InjectedField injectOverride = _overrides.InjectedFields[fieldKey];
                    string recordCName = Trim(field.Native.Type.Element?.Spelling ?? "");
                    if (injectOverride.Record is { } named)
                    {
                        recordCName = _recordByCs.TryGetValue(named, out string? byCs) ? byCs
                            : _records.FirstOrDefault(r => r.Value.Name == named).Key ?? recordCName;
                    }

                    if (recordCName.Length == 0 || !_records.TryGetValue(recordCName, out RecordPlan? record) || !record.CanWriteBack)
                    {
                        throw new NotSupportedException($"injected field {fieldKey} needs a writable data record");
                    }

                    string param = _overrides.InjectedFields[fieldKey].Param ?? Names.Camel(record.Name);
                    string prepareLine = $"var __{param} = {param}.ToNative();";
                    string argument = $"(nint)(&__{param})";
                    string writeBackLine = $"{param} = {record.Name}.FromNative(__{param});";
                    prepare.Add(prepareLine);
                    nativeArgs.Add(argument);
                    readBack.Add(writeBackLine);
                    injectedParams.Add(new(param, prepareLine, argument, writeBackLine));
                    parameters.Add(new(param, record.Name, "ref ", null));
                }
                foreach (OptionField? checkedArray in option.Fields.Where(f =>
                    _overrides.OptionArrayChecks.ContainsKey(option.Native.CName + "." + f.Native.CName)))
                {
                    OptionArrayCheck check = _overrides.OptionArrayChecks[option.Native.CName + "." + checkedArray.Native.CName];
                    if (check.Prepare is { } prelude)
                    {
                        prepare.AddRange(prelude);
                    }

                    prepare.Add($"if (o.{checkedArray.Name} is {{ }} __{Names.Camel(checkedArray.Name)} && __{Names.Camel(checkedArray.Name)}.Length < {check.AtLeast})");
                    prepare.Add($"    throw new ArgumentException($\"{checkedArray.Name} needs at least {{{check.AtLeast}}} entries.\", nameof(o));");
                }
                foreach (string array in stringArrays)
                {
                    OptionField? icons = option.Fields.SingleOrDefault(f => !f.Hidden && f.Native.CName == "icons");
                    if (icons is not null)
                    {
                        prepare.Add($"if (o.{icons.Name} is {{ }} __icons && __icons.Length < {array}.Length) throw new ArgumentException(\"Icons must contain at least one entry per item.\", nameof(o));");
                    }
                }
                prepare.Add($"var __opts = o.ToNative({string.Join(", ", nativeArgs)});");
                if (option.AxisLabels.Length > 0)
                {
                    prepare.Add("o.BindCallbacks(ui.FrameState, ref __opts);");
                }

                arguments.Add("in __opts");
                writeBack.AddRange(readBack);
            }
            // An array the widget edits in place is not an input: the override wins over the
            // read-only mapping, or a click that toggles a flag would be dropped on the floor.
            else if (IsArrayParam(function, i, p)
                && !_overrides.InOutArrays.ContainsKey(function.CName + "." + p.CName))
            {
                // A non-const array is state the widget may write, and mapping one read-only drops
                // every edit it makes: `cui_checklist_ex` flips a step's `done` in the array it is
                // handed, `cui_trace_view_ex` folds a lane in `tracks`. Native qualifies an array it
                // only reads with `const`, so this is a decision to write down, never a default.
                if (p.Type.Element?.IsConst != true
                    && !_overrides.InputOnlyArrays.ContainsKey(function.CName + "." + p.CName))
                {
                    throw new InvalidOperationException(
                        $"{function.CName}.{p.CName}: a non-const array is state the widget writes. List it in inOutArrays, "
                        + "or in inputOnlyArrays with the reason native never writes it.");
                }

                // The length is derived, never supplied: either the adjacent count
                // parameter (which disappears from the signature) or the expression an
                // override names, e.g. `rows * cols` for a matrix.
                // A count parameter is derived, never supplied, so it leaves the
                // signature. An expression over other parameters (rows * cols) leaves
                // them all in place.
                bool adjacentCount = IsAdjacentCount(function, i)
                    || (_overrides.ArrayLengths.TryGetValue(function.CName + "." + p.CName, out ArrayLengthOverride? declared)
                        && i + 1 < function.Params.Length
                        && declared.Length == function.Params[i + 1].CName);
                string? recordName = RecordElement(p.Type);
                bool strings = IsStringArray(p.Type);
                if (recordName is not null)
                {
                    RecordPlan record = _records[_recordByCs[recordName]];
                    type = $"ReadOnlySpan<{record.Name}>";
                    prepare.Add($"var __{name} = Utf8.AllocFrame<{record.Native.CsName}>({name}.Length);");
                    prepare.Add($"for (int i = 0; i < {name}.Length; i++) __{name}[i] = {name}[i].ToNative();");
                    arguments.Add($"(nint)__{name}");
                }
                else
                {
                    bool bytes = IsByteArray(p.Type) || IsVoidBytes(p.Type);
                    bool ints = IsIntArray(p.Type);
                    bool doubles = IsDoubleArray(p.Type);
                    type = strings ? "ReadOnlySpan<string>" : bytes ? "ReadOnlySpan<byte>"
                        : ints ? "ReadOnlySpan<int>"
                        : doubles ? "ReadOnlySpan<double>" : "ReadOnlySpan<float>";
                    if (strings)
                    {
                        stringArrays.Add(name);
                    }

                    arguments.Add(strings ? $"UiMarshal.Strings({name})"
                        : bytes ? $"UiMarshal.Values<byte>({name})"
                        : ints ? $"UiMarshal.Values<int>({name})"
                        : doubles ? $"UiMarshal.Values<double>({name})"
                        : $"UiMarshal.Values<float>({name})");
                }
                if (adjacentCount)
                {
                    // The count parameter leaves the signature, so the wrapper passes the
                    // length it actually has. The override names where that count came
                    // from; the two agree by contract.
                    arguments.Add($"({function.Params[i + 1].CsType})({name}.Length)");
                    i++;   // Consumed: the count is never independently supplied.
                }
                else
                {
                    // Native code may derive the length itself (a matrix is rows * cols):
                    // then the wrapper passes nothing and checks the length instead.
                    ArrayLengthOverride length = _overrides.ArrayLengths[function.CName + "." + p.CName];
                    if (length.Emit)
                    {
                        arguments.Add($"({(length.Cast ?? "int")})({length.Length})");
                    }
                    else
                    {
                        prepare.Add($"if ({name}.Length < {length.Length}) throw new ArgumentException(\"{name} needs at least {length.Length} entries.\", nameof({name}));");
                    }
                }
            }
            else if (_overrides.TextFields.TryGetValue(function.CName + "." + p.CName, out TextFieldOverride? textField))
            {
                // A `char * buf` pair is one editable string to the caller. The wrapper
                // owns the bytes for the call and copies them back only when the widget
                // reports a change, so a steady frame allocates nothing.
                type = "string";
                mode = "ref ";
                string slot = "__" + name.TrimStart('@') + "Slot";
                string? key = textField.Id
                    ?? (function.Params.Any(q => q.CName == "id") ? "id" : null);
                string keyText = key is not null ? $"Utf8.Get({key})" : $"Utf8.Get(\"{function.CName}\")";
                ParamModel capacity = function.Params.Single(q => q.CName == textField.Capacity);
                prepare.Add($"var {slot} = ui.RentText(Native.MakeId(ui.Handle, {keyText}) ^ 0x{TextKeySalt(function.CName + "." + p.CName):x8}u, ref {name}, (int){capacity.CsName});");
                arguments.Add($"(nint){slot}.Buffer");
                arguments.Add($"(nuint){slot}.Capacity");
                consumedArgs.Add(capacity.CName);
                // Compare bytes by default: a widget without a "changed" flag then costs
                // nothing on a steady frame and still reports real edits.
                string changed = textField.ChangedWhen is { } when ? when : $"Ui.TextChanged({slot})";
                writeBack.Add($"if ({changed}) {name} = Ui.DecodeText({slot});");
            }
            else if (_overrides.InOutArrays.TryGetValue(function.CName + "." + p.CName, out InOutArrayOverride? inOut))
            {
                // The widget edits the array in place: copy in, call, then copy the first
                // count entries back. Who owns the array decides how: a record array is
                // converted field by field and written back through `FromNative`, while a
                // primitive one (`double *times`) is a span of the C type already.
                RecordPlan? element = _records.TryGetValue(Trim(p.Type.Element!.Spelling), out RecordPlan? record)
                    ? record : null;
                string csElement = element?.Native.CsName ?? PrimitiveElement(p.Type.Element!, function.CName, p.CName);
                ParamModel countParam = function.Params.Single(q => q.CName == inOut.Count);
                bool countIsRef = countParam.Type.Kind == "Pointer";
                string block = "__" + name;
                // One spelling for the element: the span the caller passes and the frame block it is
                // copied through are the same type by construction, never by two lookups agreeing.
                type = $"Span<{element?.Name ?? csElement}>";
                prepare.Add($"var {block} = Utf8.AllocFrame<{csElement}>({name}.Length);");
                prepare.Add(element is null
                    ? $"{name}.CopyTo(new Span<{csElement}>({block}, {name}.Length));"
                    : $"for (int i = 0; i < {name}.Length; i++) {block}[i] = {name}[i].ToNative();");
                if (countIsRef)
                {
                    prepare.Add($"int __{name}Count = {countParam.CsName};");
                }

                if (element is not null)
                {
                    // The bytes handed over, kept so the write-back can ask what the call did with
                    // them. A bump allocation in the frame arena: nothing managed, nothing to free.
                    prepare.Add($"var {block}Sent = Utf8.AllocFrame<{csElement}>({name}.Length);");
                    prepare.Add($"new Span<{csElement}>({block}, {name}.Length).CopyTo(new Span<{csElement}>({block}Sent, {name}.Length));");
                    if (countIsRef)
                    {
                        prepare.Add($"int {block}SentCount = __{name}Count;");
                    }
                }

                arguments.Add($"(nint){block}");
                // A pointer count is consumed here (it is the address to write the new length
                // through). A by-value count cannot change, so the wrapper derives it from the
                // array it just filled and the caller stops passing it at all.
                if (countIsRef)
                {
                    arguments.Add($"ref __{name}Count");
                }
                else
                {
                    bool adjacent = i + 1 < function.Params.Length && function.Params[i + 1].CName == countParam.CName;
                    if (!adjacent)
                    {
                        throw new NotSupportedException($"{function.CName}: a by-value {countParam.CName} must follow {p.CName}");
                    }

                    arguments.Add($"({countParam.CsType})({name}.Length)");
                    i++;
                }
                string live = $"{name}.Length";
                if (element is null)
                {
                    // Native sorts and clamps primitive values even without reporting a change.
                    string length = countIsRef ? $"Math.Min(__{name}Count, {live})" : live;
                    writeBack.Add($"new Span<{csElement}>({block}, {length}).CopyTo({name});");
                }
                else
                {
                    // The live prefix excludes native scratch space (e.g. the KV editor's empty row).
                    // Compare the block first to keep idle frames cheap, then convert only changed
                    // records: UTF-8 round-trips can lose managed data as well as allocate strings.
                    if (countIsRef)
                    {
                        live = $"{block}Live";
                        writeBack.Add($"int {live} = Math.Clamp(__{name}Count, 0, {name}.Length);");
                    }

                    string changed = $"UiMarshal.BlockChanged({block}Sent, {block}, {live})";
                    string edited = $"UiMarshal.BlockChanged({block}Sent + i, {block} + i, 1)";
                    if (countIsRef)
                    {
                        // A formerly unused slot becomes output even if it already had these bytes.
                        changed = $"{live} > {block}SentCount || " + changed;
                        edited = $"i >= {block}SentCount || " + edited;
                    }

                    writeBack.Add($"if ({changed})");
                    writeBack.Add("{");
                    writeBack.Add($"    for (int i = 0; i < {live}; i++)");
                    writeBack.Add("    {");
                    writeBack.Add($"        if ({edited}) {name}[i] = {element.Name}.FromNative({block}[i]);");
                    writeBack.Add("    }");
                    writeBack.Add("}");
                }
                if (countIsRef)
                {
                    writeBack.Add($"{countParam.CsName} = __{name}Count;");
                    consumedArgs.Add(countParam.CName);
                    rewrittenCounts.Add(countParam.CName);
                }
            }
            else if (_overrides.OutParams.ContainsKey(function.CName + "." + p.CName))
            {
                // An out-parameter is filled in by the widget: the wrapper takes it as
                // `out`, owns the storage for the call, and copies the result back.
                (string native, string cs, string suffix) = p.Type.Element!.Kind switch
                {
                    "Bool" => ("byte", "bool", " != 0"),
                    "Float" => ("float", "float", ""),
                    "UInt" => ("uint", "uint", ""),
                    "Size" => ("nuint", "nuint", ""),
                    _ => ("int", "int", ""),
                };
                type = cs;
                mode = "out ";
                string local = "__" + name.TrimStart('@');
                prepare.Add($"{native} {local} = 0;");
                arguments.Add(p.CsType.StartsWith("ref ", StringComparison.Ordinal) ? $"ref {local}" : $"(nint)(&{local})");
                writeBack.Add($"{name} = {local}{suffix};");
            }
            else if (p.Type.Element is { Kind: "Bool" })
            {
                type = "bool";
                mode = "ref ";
                string local = "__" + name.TrimStart('@');
                prepare.Add($"byte {local} = (byte)({name} ? 1 : 0);");
                arguments.Add($"(nint)(&{local})");
                writeBack.Add($"{name} = {local} != 0;");
            }
            else if (p.CsType.StartsWith("ref ", StringComparison.Ordinal) || p.CsType.StartsWith("in ", StringComparison.Ordinal))
            {
                type = p.CsType[(p.CsType.IndexOf(' ') + 1)..];
                mode = p.CsType[..(p.CsType.IndexOf(' ') + 1)];
                if (_overrides.ParameterStorage.TryGetValue(function.CName + "." + p.CName, out StorageOverride? storage))
                {
                    if (storage.Storage == "enum" && storage.Type is { } enumType)
                    {
                        // CUI takes an int*: the caller holds the enum, the widget writes the int.
                        type = enumType;
                        string local = "__" + name.TrimStart('@');
                        prepare.Add($"int {local} = (int){name};");
                        arguments.Add($"ref {local}");
                        writeBack.Add($"{name} = ({enumType}){local};");
                    }
                    else if (storage.Storage == "value")
                    {
                        // The value is converted for the call. An `in` value is input
                        // only, so there is nothing to copy back.
                        bool record = _records.ContainsKey(Trim(p.Type.Element!.Spelling));
                        type = record ? _records[Trim(p.Type.Element!.Spelling)].Name : FriendlyValue(p.Type.Element!, type);
                        prepare.Add(record
                            ? $"var __{name} = {name}.ToNative();"
                            : $"var __{name} = UiMarshal.ToNative({name});");
                        arguments.Add((mode == "in " ? "in " : "ref ") + "__" + name);
                        if (mode != "in ")
                        {
                            RecordPlan? plan = record ? _records[Trim(p.Type.Element!.Spelling)] : null;
                            OptionField[] borrowed = plan?.Fields.Where(f => !f.Hidden && f.Native.Type.Kind == "Pointer"
                                && f.Native.Type.Element?.IsConst == true && IsArrayField(f.Native.Type)).ToArray() ?? [];
                            string converted = record ? $"{plan!.Name}.FromNative(__{name})" : $"UiMarshal.FromNative(__{name})";
                            if (borrowed.Length == 0)
                            {
                                writeBack.Add($"{name} = {converted};");
                            }
                            else
                            {
                                // Const arrays are caller-owned input, not output state. FromNative
                                // cannot recover their managed identity from an arena address.
                                writeBack.Add($"var __updated{name} = {converted};");
                                foreach (OptionField? field in borrowed)
                                {
                                    writeBack.Add($"__updated{name}.{field.Name} = {name}.{field.Name};");
                                }

                                writeBack.Add($"{name} = __updated{name};");
                            }
                        }
                    }
                    else
                    {
                        if (type.StartsWith("Native", StringComparison.Ordinal))
                        {
                            throw new NotSupportedException($"{p.CName}: native record needs explicit conversion");
                        }

                        string local = "__" + name.TrimStart('@');
                        prepare.Add($"var {local} = Utf8.AllocFrame<{type}>(1);");
                        prepare.Add($"*{local} = {name};");
                        arguments.Add("ref *" + local);
                        writeBack.Add($"{name} = *{local};");
                    }
                }
                else if (type == "nuint")
                {
                    type = "ulong";
                    string local = "__" + name.TrimStart('@');
                    prepare.Add($"nuint {local} = (nuint){name};");
                    arguments.Add(mode + local);
                    if (mode != "in ")
                    {
                        writeBack.Add($"{name} = {local};");
                    }
                }
                else
                {
                    if (type.StartsWith("Native", StringComparison.Ordinal))
                    {
                        throw new NotSupportedException($"{p.CName}: native record needs conversion/write-back");
                    }

                    arguments.Add(mode + name);
                }
            }
            else
            {
                throw new NotSupportedException($"{p.CName}: {p.Type.Spelling} needs explicit pointer semantics");
            }

            parameters.Add(new(name, type, mode, defaultValue));
        }
        // C# optional parameters must form a suffix. Future overrides must not
        // accidentally place a default ahead of a required argument.
        bool optional = false;
        foreach (WidgetParam p in parameters)
        {
            if (p.Default is not null)
            {
                optional = true;
            }
            else if (optional)
            {
                throw new InvalidOperationException($"Non-trailing default in {function.CName}");
            }
        }
        // The component description can live above its options or item record while the function
        // carries only a usage note. Discover both so the call and options remain findable.
        string doc = ComponentDoc(function);

        return new(function with { Doc = doc }, Names.Pascal(stem), returns, [.. parameters], [.. prepare], [.. arguments], [.. writeBack], end, clicked,
            [.. injectedParams], returnStatement);
    }

    /// <summary>
    /// The sentence a widget's call site shows. Upstream's description of the component may live
    /// apart from a function's own usage note: libclang attaches a
    /// comment to the declaration under it, and CUI writes the component's paragraph above the first
    /// thing its section declares — an item record (`cui_blame_commit`), an enum
    /// (`cui_task_status`) — which sits above the options struct.
    /// <para>
    /// That paragraph is the component's only when the declaration belongs to this widget alone:
    /// `cui_viz_item` opens Treemap but Funnel, Waffle and Bar list take the same record, so its
    /// sentence is about the record and not about every widget that reads it. Hence the count:
    /// one reader means it is the component, several mean it is the record.
    /// </para>
    /// </summary>
    private string ComponentDoc(FunctionModel function)
    {
        if (function.Doc.Length > 0 && !function.Params.Any(p =>
            Pointee(p) is { } spelling && _options.ContainsKey(spelling)))
        {
            return function.Doc;
        }

        // The options struct first: its comment is the component's when it has one that is not
        // about the struct itself (`Options for every container.`).
        foreach (ParamModel parameter in function.Params)
        {
            if (Pointee(parameter) is not { } spelling || !_options.TryGetValue(spelling, out OptionPlan? described))
            {
                continue;
            }

            if (IsComponentDescription(described.Native.Doc))
            {
                string description = Adopt(spelling, described.Native.Doc);
                return function.Doc.Length > 0 ? function.Doc : description;
            }
        }

        // Then the record the widget is handed: its paragraph is the component's when this is the
        // only function that takes it.
        foreach (ParamModel parameter in function.Params)
        {
            if (Pointee(parameter) is not { } spelling || !_records.TryGetValue(spelling, out RecordPlan? record))
            {
                continue;
            }

            if (_paramUsers.GetValueOrDefault(spelling) != 1 || !IsComponentDescription(record.Native.Doc))
            {
                continue;
            }

            // The record keeps its own sentence; the options struct the widget reads takes it too,
            // so `BlameOpts` is documented as the component it configures.
            foreach (ParamModel other in function.Params)
            {
                if (Pointee(other) is { } opts && _options.ContainsKey(opts))
                {
                    Adopt(opts, record.Native.Doc);
                }
            }

            string description = Names.OneLine(record.Native.Doc);
            // A declaration's usage note must not erase the component description or leave its
            // options undocumented (ModelPicker has a separate note about Enter).
            string note = Names.OneLine(function.Doc);
            return note.Length == 0 || note == description ? description : description + " " + note;
        }

        // Then an enum the widget's options name: CUI opens a section with it when the component is
        // built around a closed set of states, and the paragraph describing the component follows.
        foreach (ParamModel parameter in function.Params)
        {
            if (Pointee(parameter) is not { } spelling || !_options.TryGetValue(spelling, out OptionPlan? described))
            {
                continue;
            }

            foreach (OptionField field in described.Fields)
            {
                EnumModel? named = _api.Enums.FirstOrDefault(e => e.CName == field.Native.CType);
                if (named is null || _fieldUsers.GetValueOrDefault(named.CName) != 1)
                {
                    continue;
                }

                if (!IsComponentDescription(named.Doc))
                {
                    continue;
                }

                string description = Adopt(spelling, named.Doc);
                return function.Doc.Length > 0 ? function.Doc : description;
            }
        }

        return function.Doc;
    }

    /// <summary>Records the sentence an options struct was given from the component around it.</summary>
    private string Adopt(string option, string doc)
    {
        _optionDocFallback.TryAdd(option, doc);
        return Names.OneLine(doc);
    }

    /// <summary>
    /// A paragraph that describes a component, rather than naming the declaration it sits on. The
    /// section titles that reach a struct — `Table`, `Charts`, `managed by cui_terminal_*` — are not
    /// sentences, and a tooltip that shows one is worse than the C name it replaced.
    /// </summary>
    private static bool IsComponentDescription(string doc)
    {
        string text = Names.OneLine(doc);
        return text.Length >= 40
            && (text.Contains('.', StringComparison.Ordinal) || text.Contains(':', StringComparison.Ordinal))
            && !text.StartsWith("Options", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The C name of the thing a pointer parameter points at.</summary>
    private static string? Pointee(ParamModel parameter) =>
        parameter.Type.Element?.Spelling.Replace("const ", "", StringComparison.Ordinal).Replace("*", "").Trim();

    /// <summary>
    /// The line that makes a widget findable by a test: its kind and the text that names it.
    /// Widgets without a <c>UiText</c> argument (row and cell builders, drawing primitives) are
    /// not addressable, so they record nothing.
    /// </summary>
    /// <summary>
    /// The pooled-buffer key for one editable string: the widget id mixed with the parameter that
    /// owns the buffer. A widget may edit two strings at once — the regex tester edits a pattern
    /// and the text it searches — and a key made of the widget id alone hands both the same buffer,
    /// so the second one overwrites the first and CUI searches the text in itself. FNV-1a over the
    /// override key, so the salt is fixed at generation time and costs one xor at run time.
    /// </summary>
    private string OptionTextSlot(string key) => $"__{OptionTextParam(key).TrimStart('@')}Slot";

    private static uint TextKeySalt(string overrideKey)
    {
        uint hash = 2166136261;
        foreach (char ch in overrideKey)
        {
            hash ^= ch;
            hash *= 16777619;
        }

        return hash;
    }

    private string? NoteLine(WidgetPlan widget, string[]? skip = null)
    {
        // A container records itself through the scope it returns, which knows where it ends.
        if (widget.End is not null)
        {
            return null;
        }

        WidgetParam? namer = widget.Params.FirstOrDefault(p => p.Type == "UiText" && p.Mode != "out ");
        if (namer is null)
        {
            return null;
        }

        string text = widget.Arguments.FirstOrDefault(a => a == $"Utf8.Get({namer.Name})") ?? "";
        if (text.Length == 0)
        {
            return null;
        }

        if (_overrides.ItemLists.TryGetValue(widget.Native.CName, out ItemListOverride? items) &&
            widget.Params.Any(p => p.Name == items.Items))
        {
            return $"WidgetRecorder.NoteItems(ui.Handle, \"{widget.Name}\", \"{items.Kind}\", {namer.Name}, {items.Items}, {items.Index});";
        }

        // An icon-only button has no label: its tooltip is the name a person and an agent read.
        // Recording the glyph made `tree` print an unreadable icon and left `click Pause` unable
        // to name the button it meant.
        string target = namer.Name;
        if (widget.Name == "IconButton"
            && widget.Params.FirstOrDefault(p => p.Type == "ButtonOpts") is { } options)
        {
            target = $"string.IsNullOrEmpty({options.Name}.Tooltip) ? {namer.Name} : (UiText){options.Name}.Tooltip";
        }

        WidgetParam? Pick(Func<WidgetParam, bool> predicate) =>
            widget.Params.Where(p => skip is null || !skip.Contains(p.Name, StringComparer.Ordinal)).FirstOrDefault(predicate);

        // A widget that edits a value can say what it holds without allocating in the frame:
        // the recorder stores the text or the number and formats it after the draw. A bool
        // ref is also the state (checked/selected/expanded), so a checkbox reads as more than
        // its label without a second API.
        WidgetParam? textValue = Pick(p => p.Mode == "ref " && p.Type == "string");
        WidgetParam? boolValue = Pick(p => p.Mode == "ref " && p.Type == "bool");
        WidgetParam? numberValue = Pick(p =>
            p.Mode == "ref " && p.Type is "float" or "double" or "int" && IsValueName(p.Name));

        // Both variants call cui__button_impl. The option's disabled scope is gone by the
        // time it returns, and a loading button also reports no click independently of that scope.
        if (widget.Native.CName is "cui_button_ex" or "cui_icon_button_ex")
        {
            return $"WidgetRecorder.Note(ui.Handle, \"{widget.Name}\", {target}, o.Disabled || o.Loading);";
        }

        string state = boolValue is { } boolean ? StateFor(boolean.Name, boolean: true) : "";
        string stateArgument = state.Length == 0
            ? ""
            : boolValue is { } stateBool
                ? $", {stateBool.Name} ? SemanticState.{state} : SemanticState.None"
                : $", SemanticState.{state}";

        if (textValue is { } textParam)
        {
            return $"WidgetRecorder.NoteValue(ui.Handle, \"{widget.Name}\", {target}, {textParam.Name}{stateArgument});";
        }

        if (numberValue is { } numeric)
        {
            return $"WidgetRecorder.NoteValue(ui.Handle, \"{widget.Name}\", {target}, (double){numeric.Name}{stateArgument});";
        }

        if (boolValue is { } flag)
        {
            return $"WidgetRecorder.NoteValue(ui.Handle, \"{widget.Name}\", {target}, {flag.Name}{stateArgument});";
        }

        return $"WidgetRecorder.Note(ui.Handle, \"{widget.Name}\", {target}{stateArgument});";
    }

    /// <summary>
    /// The line that records the control a container's own <c>begin</c> draws before it returns —
    /// a menu's trigger. Everything else about a container is recorded through the scope it
    /// hands back, but the trigger is drawn whether or not that scope opened, so it is the one
    /// node a frame can show while the body is closed.
    /// </summary>
    private string? TriggerLine(WidgetPlan widget)
    {
        if (widget.End is null)
        {
            return null;
        }

        if (!_overrides.Triggers.TryGetValue(widget.Native.CName, out TriggerOverride? trigger))
        {
            return null;
        }

        WidgetParam? namer = widget.Params.FirstOrDefault(p => p.Type == "UiText" && p.Mode != "out ");
        if (namer is null)
        {
            return null;
        }

        return $"WidgetRecorder.NoteTrigger(ui.Handle, \"{trigger.Kind}\", {namer.Name}, __enabled, __result != 0);";
    }

    private static bool IsValueName(string name) => name is
        "value" or "selected" or "index" or "progress" or "ratio";

    private static string StateFor(string name, bool boolean) => name.ToLowerInvariant() switch
    {
        "selected" => "Selected",
        "open" or "expanded" => "Expanded",
        "checked" or "on" or "value" when boolean => "Checked",
        _ => "",
    };

    /// <summary>
    /// The scope a container returns, with the name that makes it a node in a recorded tree.
    /// A container the app named (a card, a box, a scroll area with an <c>Id</c>) is what a test
    /// or an agent can address; an unnamed one still nests what is drawn inside it.
    /// </summary>
    private string ScopeNew(WidgetPlan widget, string result, string scopeReturn)
    {
        string extra = scopeReturn == "OpenScope" ? $", {result} != 0" : "";
        bool namedByMarkup = widget.Params.Any(p => p.Type == "UiText" && p.Mode != "out ");
        string id = namedByMarkup
            ? widget.Params.First(p => p.Type == "UiText" && p.Mode != "out ").Name
            : ContainerIdArg(widget);
        // Hand the recorder the id CUI lays this container out under, so it reads back the
        // container's own rect instead of guessing from last_id (which a box begin never
        // touches). A begin that returns a cui_id states it exactly; a deriveNamedId
        // container derives it purely from the app's name (cui_make_id), and the recorder
        // recomputes that hash only while recording, so an idle frame calls nothing new.
        string nativeId = !namedByMarkup && widget.Native.ReturnType.Spelling == "cui_id"
            ? $", nativeId: {result}"
            : _overrides.Scopes.TryGetValue(widget.Native.CName, out ScopeOverride? scope) && scope.DeriveNamedId
                ? ", deriveNamedId: true"
                : "";
        return $"new {scopeReturn}(ui.Handle, &Native.{widget.End!.CsName}, \"{widget.Name}\", {id}{extra}{nativeId})";
    }

    /// <summary>
    /// Where a container's name comes from when it has no markup id: the <c>id</c> option of
    /// its options record (a box, a card and a scroll area all carry one), or <c>null</c>.
    /// </summary>
    private string ContainerIdArg(WidgetPlan widget)
    {
        foreach (WidgetParam p in widget.Params)
        {
            if (p.Mode.Length > 0)
            {
                continue;
            }

            OptionPlan? option = _options.Values.FirstOrDefault(o => o.Name == p.Type);
            if (option?.Fields.FirstOrDefault(f => f.Native.CName == "id" && !f.Hidden) is { } id)
            {
                return $"{p.Name}.{id.Name}";
            }
        }
        return "null";
    }

    private static string Trim(string spelling) =>
        spelling.Replace("const ", "", StringComparison.Ordinal).Replace("*", "", StringComparison.Ordinal).Trim();

    private static string Signature(IEnumerable<WidgetParam> parameters) => string.Join(", ", parameters.Select(p =>
        $"{(p.Type == "UiText" || p.Type.StartsWith("Span<", StringComparison.Ordinal) || p.Type.StartsWith("ReadOnlySpan<", StringComparison.Ordinal) ? "scoped " : "")}{p.Mode}{p.Type} {p.Name}" + (p.Default is null ? "" : " = " + p.Default)));

    /// <summary>
    /// The wrapper code per header section, and — recorded beside it — every public signature
    /// the emission wrote, in emission order. The second is what <see cref="DocsPlan"/> plans the
    /// doc pages from.
    /// </summary>
    public Dictionary<string, string> Widgets()
    {
        if (_widgetCode is not null)
        {
            return _widgetCode;
        }

        Dictionary<string, string> outputs = new();
        Dictionary<string, List<(WidgetPlan W, string Signature)>> emitted = new(StringComparer.Ordinal);
        foreach (IGrouping<string, WidgetPlan> module in _widgets.GroupBy(w => w.Native.Module))
        {
            string name = Names.Pascal(Regex.Replace(module.Key, @"\W+", "_"));
            List<(WidgetPlan W, string Signature)> recorded = new();
            StringBuilder sb = new(Emit.Header);
            sb.AppendLine("using System.Runtime.InteropServices;\nusing CuiSharp.Interop;\n\nnamespace CuiSharp;\n");
            sb.AppendLine("public unsafe ref partial struct Ui\n{");
            foreach (WidgetPlan? w in module)
            {
                void Note(string signature) => recorded.Add((w, signature));

                if (w.End is not null && _overrides.ScopeResults.TryGetValue(w.Native.CName, out ScopeResultOverride? scopeResult))
                {
                    EmitScopeWithResult(sb, w, scopeResult, Note);
                    continue;
                }

                Summary(sb, w.Native.Doc.Length == 0 ? w.Native.CName : w.Native.Doc, "        ");
                string primary = $"{w.Return} {w.Name}({Signature(w.Params)})";
                Note(primary);
                sb.AppendLine("        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                sb.AppendLine($"        public {primary}\n        {{\n            Ui ui = this;");
                foreach (string line in w.Prepare)
                {
                    sb.AppendLine("            " + line);
                }

                string? trigger = TriggerLine(w);
                if (trigger is not null)
                {
                    sb.AppendLine("            var __enabled = WidgetRecorder.IsEnabled(ui.Handle);");
                }

                string call = $"Native.{w.Native.CsName}({string.Join(", ", w.Arguments)})";
                if (w.Native.CsReturn == "void")
                {
                    sb.AppendLine("            " + call + ";");
                }
                else
                {
                    sb.AppendLine($"            var __result = {call};");
                }

                foreach (string line in w.WriteBack)
                {
                    sb.AppendLine("            " + line);
                }

                if (NoteLine(w) is { } note)
                {
                    sb.AppendLine("            " + note);
                }

                if (trigger is not null)
                {
                    sb.AppendLine("            " + trigger);
                }

                if (w.End is not null)
                {
                    sb.AppendLine($"            return {ScopeNew(w, "__result", w.Return)};");
                }
                else if (w.ReturnStatement is { } statement)
                {
                    sb.AppendLine("            " + statement);
                }
                else if (w.Return != "void")
                {
                    sb.AppendLine($"            return __result{(w.Return == "bool" ? " != 0" : "")};");
                }

                sb.AppendLine("        }\n");
                if (w.Clicked)
                {
                    Summary(sb, "Always opens the container; clicked reports its interaction result.", "        ");
                    IEnumerable<WidgetParam> clickedParams = w.Params.Select(p => p with { Default = null }).Append(new WidgetParam("clicked", "bool", "out ", null));
                    string clicked = $"LayoutScope {w.Name}({Signature(clickedParams)})";
                    Note(clicked);
                    sb.AppendLine($"        public {clicked}\n        {{\n            Ui ui = this;");
                    foreach (string line in w.Prepare)
                    {
                        sb.AppendLine("            " + line);
                    }

                    sb.AppendLine($"            clicked = {call} != 0;");
                    sb.AppendLine($"            return {ScopeNew(w, "clicked", "LayoutScope")};\n        }}\n");
                }
                InjectedParam[] optional = w.InjectedParams
                    .Where(i => _overrides.OptionalInjectedParams.ContainsKey(w.Native.CName + "." + i.Param)).ToArray();
                if (optional.Length > 0)
                {
                    string refs = string.Join(", ", optional.Select(i => "ref " + i.Param));
                    Summary(sb, optional.Any(i => i.Capacity is not null)
                        ? $"Same as the overload with {refs}, but without supplying the editable text buffer."
                        : $"Same as the overload with {refs}, but reports nothing back: the state pointer is null, so the widget stores no state the caller could read.", "        ");
                    IEnumerable<WidgetParam> reduced = w.Params.Where(p => optional.All(i => i.Param != p.Name));
                    // The options line carries the address of the injected record, so it
                    // has to be rewritten to a null pointer, not just kept as-is.
                    IEnumerable<string> reducedPrepare = w.Prepare
                        .Where(line => optional.All(i => i.Prepare != line))
                        .Select(line => optional.Aggregate(line, (text, i) =>
                        {
                            text = text.Replace(i.Argument, "0", StringComparison.Ordinal);
                            return i.Capacity is { } capacity ? text.Replace(capacity, "0", StringComparison.Ordinal) : text;
                        }));
                    IEnumerable<string> reducedArguments = w.Arguments.Select(a => optional.Any(i => i.Argument == a) ? "0" : a);
                    IEnumerable<string> reducedWriteBack = w.WriteBack.Where(line => optional.All(i => i.WriteBack != line));
                    string reducedSignature = $"{w.Return} {w.Name}({Signature(reduced)})";
                    Note(reducedSignature);
                    sb.AppendLine("        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
                    sb.AppendLine($"        public {reducedSignature}\n        {{\n            Ui ui = this;");
                    foreach (string line in reducedPrepare)
                    {
                        sb.AppendLine("            " + line);
                    }

                    string reducedCall = $"Native.{w.Native.CsName}({string.Join(", ", reducedArguments)})";
                    if (w.Native.CsReturn == "void")
                    {
                        sb.AppendLine("            " + reducedCall + ";");
                    }
                    else
                    {
                        sb.AppendLine($"            var __result = {reducedCall};");
                    }

                    foreach (string line in reducedWriteBack)
                    {
                        sb.AppendLine("            " + line);
                    }
                    // The optional overload draws the same widget, so it has to be as findable as
                    // the full one: a test that clicks it must see the id it was drawn with.
                    if (NoteLine(w, optional.Select(i => i.Param).ToArray()) is { } reducedNote)
                    {
                        sb.AppendLine("            " + reducedNote);
                    }

                    if (w.End is not null)
                    {
                        sb.AppendLine($"            return {ScopeNew(w, "__result", w.Return)};");
                    }
                    else if (w.ReturnStatement is { } reducedStatement)
                    {
                        sb.AppendLine("            " + reducedStatement);
                    }
                    else if (w.Return != "void")
                    {
                        sb.AppendLine($"            return __result{(w.Return == "bool" ? " != 0" : "")};");
                    }

                    sb.AppendLine("        }\n");
                }
                if (w.Return == "OpenScope")
                {
                    Summary(sb, "Draws the body only when the container opens, and closes it on exceptions.", "        ");
                    IEnumerable<WidgetParam> callbackParams = w.Params.Where(p => p.Default is null)
                        .Append(new WidgetParam("body", "DrawFn", "", null)).Concat(w.Params.Where(p => p.Default is not null));
                    string body = $"void {w.Name}({Signature(callbackParams)})";
                    Note(body);
                    sb.AppendLine($"        public {body}\n        {{\n            Ui ui = this;\n            ArgumentNullException.ThrowIfNull(body);");
                    string args = string.Join(", ", w.Params.Select(p => p.Mode + p.Name));
                    sb.AppendLine($"            using var scope = ui.{w.Name}({args});\n            if (scope) body(ui);\n        }}\n");
                }
            }
            sb.AppendLine("}");
            // Plans still use a local Ui receiver; remove the former extension-block indent.
            string code = Regex.Replace(sb.ToString(), "(?m)^    ", "");
            outputs.Add(name, code);
            emitted[module.Key] = recorded;
        }
        _widgetCode = outputs;
        _emitted = emitted;
        return outputs;
    }

    /// <summary>
    /// The two structural pages: the option fields and the records. These document bindgen's own
    /// marshalling decisions — which field is hidden, what the generated setter writes — knowledge
    /// nobody else has. The per-section widget pages are not here: export-api renders them from
    /// the built assembly, guided by <see cref="DocsPlan"/>, so their summaries come from the same
    /// XML documentation `dotnet cui api` answers from.
    /// </summary>
    public IEnumerable<(string Path, string Text)> ApiDocs()
    {
        // The options reference: the field names an LLM has to guess at otherwise.
        StringBuilder options = new();
        options.AppendLine("# Options");
        options.AppendLine();
        options.AppendLine("Generated by `tools/bindgen.cs` from the CUI headers. Do not edit.");
        options.AppendLine();
        options.AppendLine("Every widget's trailing `...Opts o = default` is one of these. All fields are");
        options.AppendLine("optional; `new() { ... }` sets only what you need.");
        options.AppendLine();
        foreach (OptionPlan? option in _options.Values.OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            options.AppendLine($"## `{option.Name}`");
            options.AppendLine();
            options.AppendLine($"C `{option.Native.CName}`.");
            options.AppendLine();
            foreach (OptionField? field in option.Fields.Where(f => !f.Hidden))
            {
                string type = field.InjectedType ?? field.Type;
                options.AppendLine($"- `{field.Name}`: {type}" + DefaultOf(field));
            }
            foreach (AxisLabelPlan callback in option.AxisLabels)
            {
                options.AppendLine($"- `{callback.Name}`: Func<double, string?> (optional; invoked during paint)");
            }

            options.AppendLine();
        }
        yield return (Path.Combine("api", "Options.md"), options.ToString());

        StringBuilder records = new();
        records.AppendLine("# Records");
        records.AppendLine();
        records.AppendLine("Generated by `tools/bindgen.cs` from the CUI headers. Do not edit.");
        records.AppendLine();
        records.AppendLine("Value types for the widgets that take an array of items.");
        records.AppendLine();
        foreach (RecordPlan? record in _records.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            records.AppendLine($"## `{record.Name}`");
            records.AppendLine();
            foreach (OptionField? field in record.Fields.Where(f => !f.Hidden))
            {
                records.AppendLine($"- `{field.Name}`: {field.Type}");
            }

            records.AppendLine();
        }
        yield return (Path.Combine("api", "Records.md"), records.ToString());
    }

    /// <summary>
    /// The page grouping the per-section widget pages need: one entry per header section, with
    /// the widgets planned for it. tools/export-api.cs renders the pages themselves from the built
    /// assembly and its XML documentation — the same source `dotnet cui api` answers from — so the
    /// reference cannot describe an API that does not exist and cannot disagree with the catalog.
    /// bindgen owns who belongs on a page; export-api owns what the page says.
    /// </summary>
    public string DocsPlan()
    {
        // The plan describes the wrappers as emitted, not as first planned: the body and
        // scope-result forms the generator adds are the API a reader calls.
        Widgets();
        Dictionary<string, List<(WidgetPlan W, string Signature)>> emitted = _emitted!;
        var pages = _widgets.GroupBy(w => w.Native.Module).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new
            {
                file = DocFileName(g.Key),
                title = g.Key,
                // The example in the page preamble names the section's first widget in header
                // order, which is the order a reader meets them in the C file.
                example = g.First().Name,
                widgets = g.OrderBy(w => w.Name, StringComparer.Ordinal)
                    .SelectMany(w => emitted[g.Key].Where(s => ReferenceEquals(s.W, w)))
                    .Select(s => new { name = s.W.Name, signature = s.Signature })
                    .ToArray(),
            });
        return JsonSerializer.Serialize(new { generator = "tools/bindgen.cs", pages },
            new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// The whole API as one flat file an assistant can read in a single call: what
    /// the library is, the rules that make code work, and one line per widget.
    /// </summary>
    public string LlmsTxt(IReadOnlyList<(string Name, string File)> manual)
    {
        StringBuilder sb = new();
        sb.AppendLine("# CuiSharp");
        sb.AppendLine();
        sb.AppendLine("> CuiSharp binds CUI, a C99 immediate-mode UI library, to C#. It draws native");
        sb.AppendLine("> windows with no XAML, no WPF, no Avalonia and no web view. Rebuild the whole UI");
        sb.AppendLine("> every frame from your own fields; there is no control tree, no binding and");
        sb.AppendLine("> nothing to invalidate.");
        sb.AppendLine();
        sb.AppendLine("## Rules");
        sb.AppendLine();
        sb.AppendLine("- `Draw(Ui ui)` runs every frame, synchronously. Never `await`, `.Result`, `.Wait()` or `Thread.Sleep` in it.");
        sb.AppendLine("- `Ui` and every scope are `ref struct`: no fields, no capture, no `await`. State lives in your own fields.");
        sb.AppendLine("- Scopes are `using` blocks; interactive widgets take `ref` and return `bool`.");
        sb.AppendLine("- Text fields take `ref string`; CUI edits the value and returns it on the frames it changed.");
        sb.AppendLine("- A widget id is a stable string. Inside a loop, wrap each row in `using (ui.Id(item.Id))`, or enumerate `ui.Keyed(items, key)`.");
        sb.AppendLine("- Start `Mutation` (one outcome) or `Progressive<T>` (latest snapshot) from a click or `OnInitialized` in the owning frame. The worker runs on the pool and the host requests redraw. See [Hosting](hosting.md#async-work).");
        sb.AppendLine("- Use `WantsFrames => true` for independent animation or a live page, not to redraw for a background operation.");
        sb.AppendLine("- Per-frame code allocates nothing: no LINQ, no `new`, no string concatenation. Interpolate into a widget instead.");
        sb.AppendLine("- Find a control in a frame by a query: a label (`Save`), a kind and a label (`Button \"Save\"`), a semantic role (`role:button`), a value (`value:Milk`), an id (`id:draft`), or a path through its containers (`editor > Save`; only the last step may name a kind).");
        sb.AppendLine();
        sb.AppendLine("## Entry points");
        sb.AppendLine();
        sb.AppendLine("- `CuiApp.Run(options, ui => ...)` — one window, one callback per frame.");
        sb.AppendLine("- `CuiApplication.CreateBuilder(args)` + `Run<TRoot>()` — hosted app with DI and `Component` pages.");
        sb.AppendLine("- `CuiSurface.Create(w, h)` + `surface.Draw(render, pixels)` — headless frame for tests and benchmarks.");
        sb.AppendLine();
        sb.AppendLine("## Testing and tools");
        sb.AppendLine();
        sb.AppendLine("- `TestApp.Start(component, w, h)` — drive a real component with no window: `FindButton(\"Save\").Click()`, `FindInput(\"draft\")` + `Type(\"Milk\")`, `FindById(\"draft\")`, `FindUnique(query)`, `Frame(n)`, `Focus()`, `Key(key)`, `WaitReady(timeout)`, `WaitFor(query, timeout)`, `Faults`, `PaintedAnything()`, `SavePng(path)`.");
        sb.AppendLine("- `app.Tree` / `app.Print(rects, details)` — the frame as the app drew it, nesting included; `SemanticNode` exposes `Kind`, `Text`/`Name`, `Role`, `Value`, `State`, `AutomationId`, `Rect`, `Path`, `Find(query)`, `Descendants()`, and `ToAccessibility()`.");
        sb.AppendLine("- `HeadlessApp` — the same driver in the framework, which `TestApp` names; `dotnet cui` drives it in a real process.");
        sb.AppendLine("- A tab strip and a segmented control record one control per item (`Tab \"Markets\"`, `Segment \"Dark\"`), so an item is found and clicked like any other control.");
        sb.AppendLine("- `surface.LastFrame` -> `FrameSample` — what the last frame that surface drew cost: `DrawMs`, `AllocatedBytes`, `FrameMs`, `Fps`, `IsLive`. `FrameStats` holds the same for the one window in the process, which is what a footer reads.");
        sb.AppendLine("- `dotnet cui tree|layout|find|click|type|key|focus|move|wheel|frame|wait|waittext|faults|png|doctor` — one command per line (`tree --details`, `find`/`click` `--role`/`--value`/`--id`, `--size WxH`, `png --sizes WxH,WxH`, `--state dir`, `--env KEY=VALUE`, `--wait ready`, `--wait-text query`, `-a [pid|title]`); `dotnet cui session --script file.txt` relays a whole script against one build; `--app` for a published build, `--no-build`, `--frames N`. Any app opts in by running headless (`CUISHARP_HEADLESS=1` or `--headless`).");
        sb.AppendLine();
        sb.AppendLine("## Core API (hand-written, in `src/CuiSharp/Ui`)");
        sb.AppendLine();
        sb.AppendLine("- `ui.Input(UiText id, ref string value, InputOpts o = default)` -> `InputResult` — single-line text field.");
        sb.AppendLine("- `ui.TextArea(...)`, `ui.Search(...)` — the same shape, multi-line and search affordances.");
        sb.AppendLine("- `ui.Number(UiText id, ref double value, double min, double max, NumberOpts o = default)` -> `bool`.");
        sb.AppendLine("- `ui.LineChart(UiText id, ReadOnlySpan<float> values, ChartOpts o = default, Color color = default)` — one series, draws nothing when empty.");
        sb.AppendLine("- `ui.BarChart(...)` — the same for bars; `ui.LineChart(id, Series[] series, ...)` for several series.");
        sb.AppendLine("- `ui.DonutChart(UiText id, ReadOnlySpan<float> values, ReadOnlySpan<string> labels = default, ChartOpts o = default)` — supplied labels must cover every slice.");
        sb.AppendLine("- `ui.Canvas(UiText id, Size width, Size height, PaintFn paint)` (or pass `CanvasOpts` as the fifth argument) — custom drawing and input. Resolve IDs with `ui.MakeId(id)` while building; pass those numeric IDs to `ui.WheelRegion` and `ui.IsFocusVisible` in deferred paint. Use `ui.TryTakeWheel`, `ui.RequestComponentFocus`, and `ui.ComponentHasInput` while building. `ui.SignaturePoints` reads strokes from `SignaturePad`.");
        sb.AppendLine("- `ui.Id(int)`, `ui.Id(UiText)` -> `IdScope` — a scope that prefixes every native id and sets the automation id inside it; `ui.Keyed(items, key)` enumerates with ids; `ui.Automation(UiText)` -> `AutomationScope` sets only the automation id without changing native identity.");
        sb.AppendLine("- `ui.Shortcut(Mods mods, Key key)` -> `bool`, `ui.WantsKeyboard` — keyboard input, unmodified when a text field has focus.");
        sb.AppendLine("- `ui.RequestRedraw()`, `ui.NeedsRedraw` — rarely needed directly: the host does this from `WantsFrames` and pending work.");
        sb.AppendLine("- `ui.RequestWakeup(float seconds)` — one more frame this many seconds from now: a timer, a toast timeout, a poll interval.");
        sb.AppendLine("- `ui.MarkReady()` — marks the current frame ready for `WaitReady` / `dotnet cui --wait ready`.");
        sb.AppendLine("- `ui.Window` -> `CuiWindow?` (the window drawing this frame, or null on a headless surface), `ui.HasCustomTitleBar` — whether `CuiAppOptions.CustomTitleBar` is active on this window. Use `ui.TitleBar(title)` for the standard bar or `using (ui.TitleBar(id, title, opts))` for inline app controls.");
        sb.AppendLine("- `ui.LastId` -> `uint` — the id of the widget just drawn; what `TourStep.Target` and the other point-at-this APIs take.");
        sb.AppendLine("- `ui.Terminal(UiText id, Terminal terminal, TerminalOpts o = default)` -> `TerminalResult` — the `Terminal` class owns the scrollback (`Write`, `WriteLine`, `Clear`, `LineCount`).");
        sb.AppendLine("- `ui.LogView(UiText id, LogBuffer log, LogViewOpts o = default)` — `LogBuffer` owns the ring (`Append`, `AppendLine`, `Text`, `Clear`), the view adds level filters, search, follow and copy.");
        sb.AppendLine("- `ui.MeasureText(text, size, font)` -> `TextMetrics`; `ui.Time`, `ui.DeltaTime`, `ui.FrameCount`, `ui.DpiScale`; `ui.MousePosition`, `ui.MouseDown`, `ui.MouseClicked`, `ui.KeyDown`, `ui.KeyPressed`, `ui.Modifiers`, `ui.WantsMouse`, `ui.Cursor`, `ui.FocusedId`, `ui.IsWindowFocused`; `ui.RectOf(id)` reads a named box's rectangle from the latest layout, `ui.LastRect` is the most recent component's, and `ui.ViewportSize()` is the window's size in points; `ui.IsDisabled` and `using (ui.Disabled(flag)) { ... }`.");
        sb.AppendLine("- `ui.DrawRect`, `DrawRectGradient`, `DrawShadow`, `DrawLine`, `DrawPolyline`, `DrawPolygon`, `DrawCircle`, `DrawArc`, `DrawText`, `DrawIcon`, `DrawImage`, `using (ui.Clip(rect))` — the primitives a custom control paints with.");
        sb.AppendLine("- `ui.HexView(id, Span<byte>, ref HexSelection, HexViewOpts)` — the editable hex view; the span is pinned, so a typed byte lands in your array.");
        sb.AppendLine("- `ui.TreeTable(id, columns, TreeNode[], row, [ref TableSort, ref int], TreeTableOpts, label)` -> `TreeTableEvents` — a tree over a flat node array the table rewrites; `events.Load` names the nodes whose children it wants, and `CuiTree.Sort(nodes, root, compare)` relinks siblings.");
        sb.AppendLine("- `ui.State<T>(id)` and `ui.State(id, onFree)` -> `Span<T>` — per-id scratch that survives frames; the second form adds a callback CUI runs when it evicts that id (release a texture, a lease, a pooled buffer).");
        sb.AppendLine("- `ui.DiffRows(id, Span<DiffRow>, first)` — the live diff view's rows, for a custom renderer.");
        sb.AppendLine("- `Color.Oklch(l, c, hue, alpha)`, `Color.Mix(a, b, t)`, `color.WithAlpha(f)`, `color.IsToken`, `ui.ColorOf(color)`, `ui.TokenColor(token)`, `Ui.AccentName(accent)`, `Ui.KeyName(key)`; `Size`: `IsFit`, `IsFill`, `IsFixed`, `IsPercent`, `TryGetPoints(out float)`, `TryGetPercent(out float)`.");
        sb.AppendLine("- `CuiMath.DiffLines(old, new)` / `DiffWords(old, new)` / `EvaluateCurve(keys, x)` / `EvaluateGradient(stops, t)` / `PathMatches(path, filter)`; `MarkdownText.ToggleTask(ref text, offset, result)`; `CuiFiles.ListDirectory(path)`; `CuiSurface` input: `MouseMove`, `MouseDown`, `MouseUp`, `Click`, `Scroll`, `KeyDown`, `KeyUp`, `Type`, `Focus`, `FileDrop`.");
        sb.AppendLine("- `ui.Theme` and `ui.Accent`: assign `Theme.Dark` or `Accent.Blue` from inside any frame and CUI animates the change; `ui.ToggleTheme()` is the dark-mode command.");
        sb.AppendLine("- `ui.Style` -> `ThemeStyle`, the design tokens: `var t = ui.Style;` then `t.RadiusControl`, `t.RadiusPanel`, `t.RadiusSurface`, `t.ControlSm`/`ControlMd`/`ControlLg`, `t.TextXs`/`TextSm`/`TextBody`/`TextLg`, `t.FontScale`, `t.Motion`, `t.GetHeading(level)`/`t.SetHeading(level, points)` for heading levels 1-4. The local is a pointer into CUI's own theme, so nothing is copied and nothing allocates, and an assignment applies from the next frame. A theme or accent switch keeps the radii, the motion multiplier and the font scale.");
        sb.AppendLine("- `ui.Style[token]` is the palette, `t.ToneInfo`/`ToneTeal`/`ToneViolet`/`ToneRose` are the four tone colours a widget reads live (the rest are tokens), and `t.GetShadow(elevation, layer)`/`SetShadow(...)` are the two layers each elevation is drawn with. Padding and gap are not tokens: a container carries its own in its `Box`.");
        sb.AppendLine("- `ui.SetLocalization(table)` and `ui.Localization`: the month, weekday and \"Today\" names the date components show. A `Localization` object holds the names (each nullable, falling back to English), owns the unmanaged table CUI reads every frame, and the surface keeps it alive; null restores English.");
        sb.AppendLine();
        sb.AppendLine("## API");
        sb.AppendLine();
        foreach (IGrouping<string, WidgetPlan>? module in _widgets.GroupBy(w => w.Native.Module).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string file = DocFileName(module.Key);
            foreach (WidgetPlan? w in module.OrderBy(w => w.Name, StringComparer.Ordinal))
            {
                string summary = w.Native.Doc.Length == 0 ? "" : " — " + Names.OneLine(w.Native.Doc);
                sb.AppendLine($"- `ui.{w.Name}({Signature(w.Params)})` → `{w.Return}`{summary}  ([{module.Key}](api/{file}.md))");
            }
        }
        sb.AppendLine();
        sb.AppendLine("## Documents");
        sb.AppendLine();
        sb.AppendLine("- [Options](api/Options.md): every option struct and its fields.");
        sb.AppendLine("- [Records](api/Records.md): item types for the widgets that take arrays.");
        // The page itself is rendered by tools/export-api.cs from the built assembly; the name is
        // fixed here so the folder's own index never points at a file the folder does not carry.
        sb.AppendLine("- [Ui members](api/Ui.md): the hand-written half of `Ui` — input, canvas, drawing, state — each with its doc comment.");
        sb.AppendLine("- [Hosting](hosting.md): components, mutation, dependency injection.");
        sb.AppendLine("- [Rendering](rendering.md): which renderer draws, the draw-data contract, and a renderer of your own.");
        if (manual.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Members with no C function behind them");
            sb.AppendLine();
            sb.AppendLine("Hand-written, because the wrapper needs state a C call cannot carry; they are part of the same `ui`.");
            sb.AppendLine();
            foreach ((string name, string file) in manual)
            {
                // Named, not linked: source files are not part of the package this ships in.
                sb.AppendLine($"- `ui.{name}(...)` — hand-written in `Ui/{file}`");
            }
        }

        sb.AppendLine("- [Widgets](widgets.md) and [more widgets](widgets-more.md): what each component does, and what it does with the keyboard.");
        sb.AppendLine("- [Native ABI](native-abi.md): the RIDs the package carries, and the glibc floor.");
        sb.AppendLine("- [Guide](SKILL.md): the authoring rules, the pitfalls, the component list.");
        sb.AppendLine();
        sb.AppendLine("Every path above is in this folder, which is the whole of what an app needs: it is the same");
        sb.AppendLine("folder in the repository and in the package, and nothing in it points outside itself.");
        return sb.ToString();
    }

    /// <summary>The section name as a file name: the part before the colon, PascalCase.</summary>
    private static string DocFileName(string module)
    {
        int colon = module.IndexOf(':');
        return Names.Pascal(Regex.Replace(colon < 0 ? module : module[..colon], @"\W+", "_"));
    }

    /// <summary>How many entries the coverage report accounts for, for the self-test.</summary>
    public int DocumentedWidgets() => _widgets.Count;

    /// <summary>The status of the `_begin` that owns an `_end`, so a closed pairing is not reported as pending.</summary>
    private (string Status, string Why)? EndOwner(string endName)
    {
        string stem = endName[..^4];
        foreach (FunctionModel f in _api.Functions)
        {
            // `cui_x_begin_ex` owns `cui_x_end`, so strip both suffixes before comparing.
            string begin = f.CName;
            if (begin.EndsWith("_ex", StringComparison.Ordinal))
            {
                begin = begin[..^3];
            }

            if (!begin.EndsWith("_begin", StringComparison.Ordinal) || begin[..^6] != stem)
            {
                continue;
            }

            if (_excludedWidgets.TryGetValue(f.CName, out string? excluded))
            {
                return ("EXCLUDED", $"{f.CName} ({excluded})");
            }

            if (_overrides.ManualWidgets.TryGetValue(f.CName, out ReasonOverride? manual))
            {
                return ("MANUAL", $"{f.CName} ({manual.Why})");
            }
        }
        return null;
    }

    private static string DefaultOf(OptionField field) =>
        field.Expression.Length is 0 || field.Expression == "default" ? "" : $" (default `{field.Expression}`)";

    /// <summary>
    /// A container whose end call reports a value. Only the body overload exists: a
    /// bare `using` would have to throw the result away, and the whole point of these
    /// widgets is the interaction they report.
    /// </summary>
    private void EmitScopeWithResult(StringBuilder sb, WidgetPlan w, ScopeResultOverride result, Action<string> note)
    {
        Summary(sb, (w.Native.Doc.Length == 0 ? w.Native.CName : w.Native.Doc) + " " + result.Why, "        ");
        // The reported record comes back through an `out` parameter named after its type.
        string outName = Names.Camel(result.Out ?? "");
        IEnumerable<WidgetParam> parameters = w.Params.Where(p => p.Default is null)
            .Concat(result.Out is null ? [] : [new WidgetParam(outName, result.Out, "out ", null)])
            .Append(new WidgetParam("body", "DrawFn", "", null))
            .Concat(w.Params.Where(p => p.Default is not null));
        string signature = $"{result.Type} {w.Name}({Signature(parameters)})";
        note(signature);
        sb.AppendLine("        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
        sb.AppendLine($"        public {signature}\n        {{\n            Ui ui = this;");
        sb.AppendLine("            ArgumentNullException.ThrowIfNull(body);");
        foreach (string line in w.Prepare)
        {
            sb.AppendLine("            " + line);
        }

        string begin = $"Native.{w.Native.CsName}({string.Join(", ", w.Arguments)})";
        sb.AppendLine($"            {result.Type} __scopeResult = default;");
        sb.AppendLine("            " + begin + ";");
        sb.AppendLine("            try\n            {\n                body(ui);\n            }");
        sb.AppendLine("            finally\n            {");

        string end = $"Native.{w.End!.CsName}(ui.Handle";
        if (result.Out is { } outType)
        {
            // e.g. cui_kanban_end(ui, cui_kanban_move *move) -> bool moved.
            bool byRef = w.End.Params[1].CsType.StartsWith("ref ", StringComparison.Ordinal);
            string nativeOut = w.End.Params[1].CsType
                .Replace("ref ", "", StringComparison.Ordinal).Replace("in ", "", StringComparison.Ordinal);
            sb.AppendLine($"                var __outRecord = default({nativeOut});");
            sb.AppendLine($"                bool __reported = {end}, {(byRef ? "ref __outRecord" : "(nint)(&__outRecord)")}) != 0;");
            sb.AppendLine($"                {outName} = {outType}.FromNative(__outRecord);");
            sb.AppendLine("                __scopeResult = __reported;");
        }
        else if (w.End.CsReturn == "void")
        {
            sb.AppendLine($"                {end});");
        }
        else
        {
            sb.AppendLine($"                var __reported = {end});");
            sb.AppendLine($"                __scopeResult = {ResultConversion(w.End, result.Type)};");
        }
        sb.AppendLine("            }\n            return __scopeResult;");
        sb.AppendLine("        }\n");
    }

    private string ResultConversion(FunctionModel end, string type)
    {
        if (type == "bool")
        {
            return "__reported != 0";
        }

        if (_records.TryGetValue(Trim(end.ReturnType.Spelling), out RecordPlan? record))
        {
            return $"{record.Name}.FromNative(__reported)";
        }

        return "__reported";
    }

    public string Coverage()
    {
        StringBuilder sb = new("Generated by tools/bindgen.cs. Do not edit.\n\nOPTIONS\n");
        sb.AppendLine($"Generated: {_options.Count}; pending ownership/length semantics: {_pendingOptions.Count}");
        foreach ((string? name, string? reason) in _pendingOptions)
        {
            sb.AppendLine($"PENDING {name}: {reason}");
        }

        sb.AppendLine("\nRECORDS");
        sb.AppendLine($"Data records generated as array items: {_records.Count}");
        foreach (RecordPlan record in _records.Values)
        {
            sb.AppendLine($"GENERATED {record.Native.CName} -> {record.Name}" + (record.CanReadBack ? " (+ write-back)" : ""));
        }

        sb.AppendLine("\nWIDGETS");
        sb.AppendLine("One status per non-variadic C function; RAW-SKIP lists unsupported declarations separately.");
        sb.AppendLine($"Generated wrappers: {_widgets.Count}; raw functions covered including scope ends: {_covered.Count}/{_api.Functions.Length}");
        foreach (FunctionModel f in _api.Functions)
        {
            (string Status, string Why)? begin = f.CName.EndsWith("_end", StringComparison.Ordinal)
                ? EndOwner(f.CName)
                : null;
            if (begin is { } owner)
            {
                sb.AppendLine($"{owner.Status} {f.CName}: the scope closes with {owner.Why}");
                continue;
            }

            if (_covered.Contains(f.CName))
            {
                sb.AppendLine($"GENERATED {f.CName}");
            }
            else if (_overrides.ManualWidgets.TryGetValue(f.CName, out ReasonOverride? manual))
            {
                sb.AppendLine($"MANUAL {f.CName}: {manual.Why}");
            }
            else if (_excludedWidgets.TryGetValue(f.CName, out string? excluded))
            {
                sb.AppendLine($"EXCLUDED {f.CName}: {excluded}");
            }
            else
            {
                sb.AppendLine($"PENDING {f.CName}: {(_pendingWidgets.TryGetValue(f.CName, out string? reason) ? reason : "header section not migrated: " + f.Module)}");
            }
        }
        foreach (string skipped in _api.Skipped)
        {
            sb.AppendLine("RAW-SKIP " + skipped);
        }

        return sb.ToString();
    }
}

// Small generator-contract checks. They mutate isolated IR/config copies,
// never the upstream headers, checked-in overrides, or generated output files.
internal static class BindgenChecks
{
    public static void Run(Api api, Overrides overrides)
    {
        int checks = 0;
        void Check(string name, bool passed)
        {
            if (!passed)
            {
                throw new InvalidOperationException("bindgen check failed: " + name);
            }

            Console.WriteLine("PASS " + name);
            checks++;
        }
        Idiomatic first = new(api, overrides);
        Idiomatic second = new(api, overrides);
        Check("deterministic emission", first.Options() == second.Options() && first.OptionTests() == second.OptionTests()
            && first.Coverage() == second.Coverage()
            && first.Widgets().All(pair => second.Widgets()[pair.Key] == pair.Value));

        // Every C function is accounted for, and every wrapper it produced is
        // documented. A gap in either means the reference and the code disagree.
        string coverage = first.Coverage();
        string widgets = coverage[coverage.IndexOf("\nWIDGETS", StringComparison.Ordinal)..];
        IEnumerable<string> accounted = Lines(widgets)
            .Where(line => Regex.IsMatch(line, "^(GENERATED|MANUAL|EXCLUDED|PENDING) "))
            .Select(line => line.Split(' ', 2)[1].Split(':', 2)[0].TrimEnd());
        Check("coverage accounts for each function once", accounted.Order(StringComparer.Ordinal)
            .SequenceEqual(api.Functions.Select(f => f.CName).Order(StringComparer.Ordinal)));

        // The self-check counts generated wrappers only, so the hand-written list is passed empty.
        string llms = first.LlmsTxt([]);
        string apiSection = llms[llms.IndexOf("\n## API", StringComparison.Ordinal)..];
        apiSection = apiSection[..apiSection.IndexOf("\n## Documents", StringComparison.Ordinal)];
        int documented = Lines(apiSection).Count(line => line.StartsWith("- `ui.", StringComparison.Ordinal));
        Check("every wrapper appears in llms.txt", documented == first.DocumentedWidgets());
        Check("docs are deterministic", first.LlmsTxt([]) == second.LlmsTxt([])
            && first.ApiDocs().SequenceEqual(second.ApiDocs())
            && first.DocsPlan() == second.DocsPlan());

        static IEnumerable<string> Lines(string text) =>
            text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);

        Overrides bad = Clone(overrides);
        bad.OptionNames["cui_box"] = new("Box", "");
        Check("reasonless override rejected", Rejects(() => new Idiomatic(api, bad)));
        bad = Clone(overrides);
        bad.OptionFieldNames["cui_box.missing"] = new("Missing", "Synthetic negative test.");
        Check("stale override rejected", Rejects(() => new Idiomatic(api, bad)));
        bad = Clone(overrides);
        bad.ExcludedFunctions["cui_tree_sort"] = new("Synthetic conflicting status.");
        Check("manual and excluded statuses cannot coexist", Rejects(() => new Idiomatic(api, bad)));
        bad = Clone(overrides);
        bad.AxisLabels["cui_event_track_opts.label"] = new("format", "Synthetic non-user field.");
        Check("axis labels require a void pointer in their own options", Rejects(() => new Idiomatic(api, bad)));
        bad = Clone(overrides);
        bad.InOutArrays.Remove("cui_week_calendar_ex.events");
        Check("an array the widget writes must be declared", Rejects(() => new Idiomatic(api, bad).Widgets()));
        bad = Clone(overrides);
        bad.InOutArrays["cui_week_calendar_ex.events"] = new("count", "Synthetic retired gate.", "__result >= 0");
        Check("a retired changedWhen is rejected rather than ignored", Rejects(() => new Idiomatic(api, bad)));

        StructModel box = api.Structs.Single(s => s.CName == "cui_box");
        FieldModel flag = new("future_flag", "FutureFlag", "byte", "_Bool", 0, false, 0,
            new CType("_Bool", "Bool", false, null), "Future upstream flag.");
        Api added = api with { Structs = api.Structs.Select(s => s == box ? s with { Fields = [.. s.Fields, flag] } : s).ToArray() };
        string code = new Idiomatic(added, overrides).Options();
        Check("new upstream field mapped automatically", code.Contains("public bool FutureFlag;", StringComparison.Ordinal)
            && code.Contains("FutureFlag = (byte)(FutureFlag ? 1 : 0)", StringComparison.Ordinal));
        FieldModel pointer = flag with
        {
            CName = "future_ptr",
            CsName = "FuturePtr",
            CsType = "nint",
            CType = "void *",
            Type = new CType("void *", "Pointer", false, new CType("void", "Void", false, null))
        };
        Api unsupported = added with { Structs = api.Structs.Select(s => s == box ? s with { Fields = [.. s.Fields, pointer] } : s).ToArray() };
        Idiomatic unresolved = new(unsupported, overrides);
        Check("ambiguous pointer reported without a public address", unresolved.Coverage().Contains("PENDING cui_box: future_ptr", StringComparison.Ordinal)
            && !unresolved.Options().Contains("public nint", StringComparison.Ordinal));

        // These checks pin binding behavior, not the source-level lifetime modifier. Consumer
        // compiler tests exercise scoped inputs; normalize that modifier for the legacy snippets.
        Dictionary<string, string> modules = first.Widgets().ToDictionary(pair => pair.Key,
            pair => pair.Value.Replace("scoped ", "", StringComparison.Ordinal), StringComparer.Ordinal);
        Check("only edited or newly live records come back",
            modules["Planning"].Contains("UiMarshal.BlockChanged(__eventsSent, __events, events.Length)", StringComparison.Ordinal)
            && modules["Planning"].Contains("if (UiMarshal.BlockChanged(__eventsSent + i, __events + i, 1))", StringComparison.Ordinal)
            && !modules["Planning"].Contains("if (__result >= 0)", StringComparison.Ordinal)
            && modules["MoreFeedback"].Contains("Checklist(UiText id, Span<CheckStep> steps", StringComparison.Ordinal)
            && modules["TraceViewer"].Contains("Span<TraceTrack> tracks", StringComparison.Ordinal)
            && modules["KeyValueEditor"].Contains("__pairsLive > __pairsSentCount || UiMarshal.BlockChanged(__pairsSent, __pairs, __pairsLive)", StringComparison.Ordinal)
            && modules["KeyValueEditor"].Contains("i >= __pairsSentCount || UiMarshal.BlockChanged(__pairsSent + i, __pairs + i, 1)", StringComparison.Ordinal));
        Check("scope pairing and retained pointer semantics", modules["Layout"].Contains("&Native.BoxEnd", StringComparison.Ordinal)
            && !modules["Layout"].Contains("public OpenScope Card", StringComparison.Ordinal)
            && modules["Layout"].Contains("Utf8.AllocFrame<float>(1)", StringComparison.Ordinal)
            && modules["Layout"].Contains("ref *__ratio", StringComparison.Ordinal)
            && modules["MenusAndPopovers"].Contains("if (scope) body(ui)", StringComparison.Ordinal));
        Check("counts derive from arrays", first.Options().Contains("LabelCount = Labels?.Length ?? 0", StringComparison.Ordinal)
            && !first.Options().Contains("public int LabelCount;", StringComparison.Ordinal)
            && modules["Buttons"].Contains("(int)(items.Length), ref index", StringComparison.Ordinal)
            && first.Records().Contains("ChoiceCount = Choices?.Length ?? 0", StringComparison.Ordinal)
            && first.Records().Contains("ParamCount = Params?.Length ?? 0", StringComparison.Ordinal)
            && first.Records().Contains("DayCount = Days?.Length ?? 0", StringComparison.Ordinal)
            && first.Records().Contains("SourceCount = Source?.Length ?? 0", StringComparison.Ordinal)
            && first.Records().Contains("OptionCount = Options?.Length ?? 0", StringComparison.Ordinal)
            && !first.Records().Contains("public int ChoiceCount;", StringComparison.Ordinal)
            && !first.Records().Contains("public int ParamCount;", StringComparison.Ordinal)
            && !first.Records().Contains("public int DayCount;", StringComparison.Ordinal)
            && !first.Records().Contains("public int SourceCount;", StringComparison.Ordinal)
            && !first.Records().Contains("public int OptionCount;", StringComparison.Ordinal));
        string editors = string.Concat(modules.Values);
        Check("capacity is derived for record and primitive spans",
            editors.Contains("ref __keysCount, (int)(keys.Length)", StringComparison.Ordinal)
            && editors.Contains("ref __timesCount, (int)(times.Length)", StringComparison.Ordinal)
            && editors.Contains("Span<double> times, ref int count, double min", StringComparison.Ordinal));
        Check("C typedef, qualifiers and comments survive the IR", box.Fields.Any(f => f.Doc.Contains("identity", StringComparison.Ordinal))
            && api.Structs.Single(s => s.CName == "cui_text_opts").Fields.Single(f => f.CName == "font").CsType == "Font"
            && api.Functions.Single(f => f.CName == "cui_box_begin").Params.Single(p => p.CName == "opts").Type.Element!.IsConst);
        string nativeInterop = Emit.Native(api);
        string nativeStructs = Emit.Structs(api, overrides, rendering: false) + Emit.Structs(api, overrides, rendering: true);
        string generatedRecords = first.Records();
        Check("size_t and uintptr_t use native-width ABI slots",
            api.Functions.Single(f => f.CName == "cui_input_ex").Params.Single(p => p.CName == "cap").CsType == "nuint"
            && api.Functions.Single(f => f.CName == "cui_avatar_upload").Params.Single(p => p.CName == "image").CsType == "ref nuint"
            && api.Functions.Single(f => f.CName == "cui_image_create").CsReturn == "nuint"
            && nativeInterop.Contains("nint buf, nuint cap", StringComparison.Ordinal)
            && nativeStructs.Contains("public nuint FontAtlas;", StringComparison.Ordinal)
            && generatedRecords.Contains("public ulong Offset;", StringComparison.Ordinal)
            && generatedRecords.Contains("Offset = (nuint)(Offset)", StringComparison.Ordinal));
        Check("optional injected state emits a null-pointer overload", modules["DataDisplay"]
            .Contains("public OpenScope Table(UiText id, ReadOnlySpan<TableColumn> columns, TableOpts o = default)", StringComparison.Ordinal)
            && modules["DataDisplay"].Contains("o.ToNative(0)", StringComparison.Ordinal)
            && modules["DataDisplay"].Contains("o.ToNative((nint)(&__sort))", StringComparison.Ordinal));
        Overrides notInjected = Clone(overrides);
        notInjected.OptionalInjectedParams["cui_table_begin_ex.missing"] = new("Synthetic negative test.");
        Check("optional injected state must name a real injection", Rejects(() => new Idiomatic(api, notInjected)));
        Overrides wrongWidget = Clone(overrides);
        wrongWidget.OptionalInjectedParams["cui_button_ex.selected"] = new("Synthetic negative test.");
        Check("optional scalar state belongs to this widget", Rejects(() => new Idiomatic(api, wrongWidget)));
        wrongWidget = Clone(overrides);
        wrongWidget.OptionalInjectedParams["cui_button_ex.sort"] = new("Synthetic negative test.");
        Check("optional record state belongs to this widget", Rejects(() => new Idiomatic(api, wrongWidget)));

        const string linkLabel = "cui_board_link_opts.label_edit";
        Overrides wrongCapacity = Clone(overrides);
        wrongCapacity.OptionTextFields[linkLabel] = wrongCapacity.OptionTextFields[linkLabel] with { CapacityField = "width" };
        Check("editable option text capacity must be size_t", Rejects(() => new Idiomatic(api, wrongCapacity)));
        Check("optional editable text drops both pointer and capacity", modules["Board"].Contains("o.ToNative(0, 0)", StringComparison.Ordinal));

        Console.WriteLine($"bindgen self-test: {checks} passed (no files written)");
    }

    private static Overrides Clone(Overrides value) =>
        JsonSerializer.Deserialize<Overrides>(JsonSerializer.Serialize(value, Json.Options), Json.Options)!;

    private static bool Rejects(Action action)
    {
        try
        { action(); return false; }
        catch (InvalidOperationException) { return true; }
    }
}

// ---------------------------------------------------------------------------
// Naming
// ---------------------------------------------------------------------------

internal static class Names
{
    /// <summary>The comment as one line: a summary is read as a tooltip and grepped by an agent.</summary>
    internal static string OneLine(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();

    public static string Pascal(string name)
    {
        if (name.Length == 0)
        {
            return name;
        }

        StringBuilder sb = new(name.Length);
        bool upper = true;
        foreach (char ch in name)
        {
            if (ch == '_')
            {
                upper = true;
                continue;
            }

            sb.Append(upper ? char.ToUpperInvariant(ch) : char.ToLowerInvariant(ch));
            upper = false;
        }

        return sb.ToString();
    }

    /// <summary>camelCase, for parameters and locals.</summary>
    public static string Camel(string name)
    {
        if (name.Length == 0)
        {
            return name;
        }

        string pascal = Pascal(name);
        return char.IsUpper(pascal[0]) ? char.ToLowerInvariant(pascal[0]) + pascal[1..] : pascal;
    }

    /// <summary>Prefixes a C# keyword, so a C parameter called out or base still compiles.</summary>
    public static string Escape(string name) => Keywords.Contains(name) ? "@" + name : name;

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
        "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
        "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
        "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
        "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    /// <summary>A valid C# identifier: never empty, never starting with a digit.</summary>
    public static string Identifier(string name)
    {
        string id = Pascal(name);
        if (id.Length == 0)
        {
            return "Value";
        }

        return char.IsDigit(id[0]) ? "D" + id : id;
    }
}

/// <summary>
/// The `ui` members that are written by hand rather than generated from a C function: fonts,
/// frame queries, input and the rest of the `Ui.*.cs` partials. The reference an assistant reads
/// has to list them, or it says the API does not exist while the guide uses it.
/// </summary>
internal static class ManualMembers
{
    public static IReadOnlyList<(string Name, string File)> Scan(string root)
    {
        string directory = Path.Combine(root, "src", "CuiSharp", "Ui");
        if (!Directory.Exists(directory))
        {
            return [];
        }

        // `public <type> <Name>(` inside a file that is not generated.
        Regex member = new(
            @"^\s*public\s+(?:static\s+)?[\w<>\[\],\.\? ]+\s+(\w+)\s*\(",
            System.Text.RegularExpressions.RegexOptions.Multiline);

        SortedDictionary<string, string> found = new(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(directory, "Ui.*.cs").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (file.EndsWith(".g.cs", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (System.Text.RegularExpressions.Match match in member.Matches(File.ReadAllText(file)))
            {
                string name = match.Groups[1].Value;
                // Public members here are PascalCase; the rest is the regex catching a type name.
                if (name.Length == 0 || !char.IsUpper(name[0]))
                {
                    continue;
                }

                found.TryAdd(name, Path.GetFileName(file));
            }
        }

        return [.. found.Select(pair => (pair.Key, pair.Value))];
    }
}
