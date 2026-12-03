#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property LangVersion=latest
#:property PublishAot=false

using System.Diagnostics;

// Applies the repository's .editorconfig to every C# file: the solution, the samples, the tools.
//
// `dotnet format CuiSharp.slnx` covers the solution only. The samples in samples/*.cs and the tools
// in tools/*.cs are their own file-based projects, so the solution run never sees them; this is the
// one command that covers all three, with the same workspace arguments CI uses.
//
// Each workspace is formatted until it verifies clean, at most a few rounds: a style fix can leave a
// new fixable diagnostic behind (an explicit type becomes a `var` that another rule then wants
// written differently), and the loop exists so a fix that opens a second one converges instead of
// leaving the tree dirty. Workspaces are independent, so they run concurrently, which keeps the
// whole sweep near the cost of its slowest member — the solution — instead of the sum.
//
// Pass -Verify to check instead of writing: it reports the files that would change and exits
// non-zero, which is the review gate.
//
//   dotnet run tools/format.cs
//   dotnet run tools/format.cs -- -Verify

try
{
    return FormatTool.Run(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

internal static class FormatTool
{
    // gallery-pages.cs is included by page-costs.cs and snapshots.cs; it has no entry point of its
    // own, so dotnet format cannot treat it as a workspace. The two apps that include it format it,
    // and IncludeGates keeps them from writing it at the same time.
    private const string SharedSource = "gallery-pages.cs";

    private static readonly Dictionary<string, SemaphoreSlim> IncludeGates = new(StringComparer.OrdinalIgnoreCase);

    private const string Help = """
        Applies the repository's .editorconfig to every C# file: the solution, the samples, the tools.

        Usage:
          dotnet run tools/format.cs [options]

        Options:
          -Verify, --verify  Check instead of writing; report dirty workspaces and exit non-zero.
          -h, --help         Show this help.
        """;

    public static int Run(string[] args)
    {
        bool verify = false;
        foreach (string arg in args)
        {
            switch (arg.ToLowerInvariant())
            {
                case "-verify":
                case "--verify":
                    verify = true;
                    break;
                case "-h":
                case "--help":
                    Console.WriteLine(Help);
                    return 0;
                default:
                    throw new InvalidOperationException($"format: unknown argument {arg}");
            }
        }

        string root = RepoRoot();
        List<string> workspaces = Workspaces(root);
        Result[] results = new Result[workspaces.Count];

        Parallel.For(0, workspaces.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            using (AcquireIncludes(workspaces[i]))
            {
                results[i] = RunWorkspace(workspaces[i], verify, root);
            }
        });

        bool failed = false;
        foreach (Result result in results)
        {
            Console.WriteLine($"format: {result.Text}");
            if (result.Failed)
            {
                failed = true;
            }
        }
        if (failed)
        {
            return 1;
        }
        Console.WriteLine(verify ? "format: clean" : "format: done");
        return 0;
    }

    private static List<string> Workspaces(string root)
    {
        List<string> workspaces = [Path.Combine(root, "CuiSharp.slnx")];
        AddCsFiles(workspaces, Path.Combine(root, "samples"), skip: null);
        AddCsFiles(workspaces, Path.Combine(root, "tools"), skip: SharedSource);
        return workspaces;
    }

    private static void AddCsFiles(List<string> workspaces, string directory, string? skip)
    {
        foreach (string file in Directory.GetFiles(directory, "*.cs").OrderBy(path => path, StringComparer.Ordinal))
        {
            if (skip is not null && string.Equals(Path.GetFileName(file), skip, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            workspaces.Add(file);
        }
    }

    private static Result RunWorkspace(string workspace, bool verify, string root)
    {
        Stopwatch timer = Stopwatch.StartNew();
        (int code, _) = InvokeFormat([workspace, "--verify-no-changes"], root);
        if (verify)
        {
            return code == 0
                ? new Result($"clean: {Display(workspace, root)} ({Seconds(timer)} s)", false)
                : new Result($"dirty: {Display(workspace, root)}", true);
        }
        if (code == 0)
        {
            return new Result($"clean: {Display(workspace, root)} ({Seconds(timer)} s)", false);
        }

        // Three rounds is more than a style fix has ever needed; the loop exists so a fix that opens
        // a second one converges instead of leaving the workspace dirty.
        for (int round = 1; round <= 3; round++)
        {
            (code, string output) = InvokeFormat([workspace], root);
            if (code != 0)
            {
                Console.Error.Write(output);
                return new Result($"error: dotnet format failed for {Display(workspace, root)}", true);
            }
            (code, _) = InvokeFormat([workspace, "--verify-no-changes"], root);
            if (code == 0)
            {
                return new Result(
                    $"fixed: {Display(workspace, root)} ({Seconds(timer)} s, {round} round(s))", false);
            }
        }
        return new Result(
            $"error: {Display(workspace, root)} still differs after 3 rounds; run dotnet format {Display(workspace, root)} to see what changes",
            true);
    }

    private static (int Code, string Output) InvokeFormat(IReadOnlyList<string> arguments, string root)
    {
        ProcessStartInfo start = new("dotnet")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("format");
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("format: could not start dotnet");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }

    private static int Seconds(Stopwatch timer)
    {
        return (int)timer.Elapsed.TotalSeconds;
    }

    private static string Display(string workspace, string root)
    {
        return Path.GetRelativePath(root, workspace).Replace('\\', '/');
    }

    private static IDisposable AcquireIncludes(string workspace)
    {
        List<SemaphoreSlim> gates = [];
        foreach (string include in Includes(workspace))
        {
            SemaphoreSlim gate;
            lock (IncludeGates)
            {
                if (!IncludeGates.TryGetValue(include, out gate!))
                {
                    gate = new SemaphoreSlim(1, 1);
                    IncludeGates[include] = gate;
                }
            }
            gate.Wait();
            gates.Add(gate);
        }
        return new Releaser(gates);
    }

    private static List<string> Includes(string workspace)
    {
        List<string> includes = [];
        string directory = Path.GetDirectoryName(workspace)!;
        foreach (string line in File.ReadLines(workspace))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("#:include ", StringComparison.Ordinal))
            {
                string include = trimmed["#:include ".Length..].Trim().Trim('"');
                includes.Add(Path.GetFullPath(Path.Combine(directory, include)));
            }
            else if (trimmed.Length == 0
                || trimmed.StartsWith("//", StringComparison.Ordinal)
                || trimmed.StartsWith("#:property", StringComparison.Ordinal))
            {
                continue;
            }
            else
            {
                // Directives are at the top; once code starts, stop scanning.
                break;
            }
        }
        return includes;
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        // A file-based app on a Windows runner can hand [CallerFilePath] a synthetic root, so the
        // directory the command was started in wins. The source path stays as the fallback for a
        // tool invoked by absolute path from outside the repository.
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

    private sealed class Releaser : IDisposable
    {
        private readonly List<SemaphoreSlim> _gates;

        public Releaser(List<SemaphoreSlim> gates)
        {
            _gates = gates;
        }

        public void Dispose()
        {
            for (int i = _gates.Count - 1; i >= 0; i--)
            {
                _gates[i].Release();
            }
        }
    }

    private sealed record Result(string Text, bool Failed);
}
