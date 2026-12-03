#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property LangVersion=latest

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

// Measures how long the smallest NativeAOT CuiSharp app takes to show its first frame. The numbers
// in docs/PERFORMANCE.md come from here.
//
// Each row publishes tools/startup-matrix.cs as a single-file NativeAOT exe — for this checkout or
// for a NuGet package that is already in the package cache — and runs it repeatedly. The app raises
// a named event at the start of its second draw callback. CUI presents a frame after the callback
// returns, so by then the first frame has been handed to the OS. The timer starts just before
// CreateProcess and stops when this process observes the event, so the number covers process start,
// CUI's window and renderer setup, the first layout and paint, and the pacing wait that follows the
// first present (at most one 120 Hz period).
//
// The app pins Renderer.Software, so the number is CUI's own startup; an Auto app adds the GL
// driver's first-use initialization on top, which is machine-dependent and can cost more than the
// startup measured here.
//
// The first runs are discarded: the file cache and the antivirus scan make the first start of a
// fresh executable slower than every run after it. The rows are then interleaved, so a machine that
// gets busier or hotter during the run hits every row instead of the last one.
//
//   dotnet run tools/startup-report.cs
//   dotnet run tools/startup-report.cs -- -Version 0.5.1,local -Runs 15
//   dotnet run tools/startup-report.cs -- -Csv artifacts/startup.csv
//
// Needs native/cui.lib for the target RID: run native/build-native.ps1 first. The windows are real
// and visible for a moment on each run.

try
{
    return Report.Run(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

internal static class Report
{
    private static readonly string[] DefaultVersions = ["0.5.1", "0.6.0-preview.5", "local", "local+composed"];

    private const string Help = """
        Measures how long the smallest NativeAOT CuiSharp app takes to show its first frame.

        Usage:
          dotnet run tools/startup-report.cs [options]

        Options:
          -Version <list>   Builds to measure, comma separated. A package version must already be
                            in the NuGet cache; "local" is this checkout; "local+composed" adds
                            RuntimeBackdropSwitching. Default: 0.5.1,0.6.0-preview.5,local,local+composed
          -Runs <n>         Measured runs per build (default 9).
          -Warmup <n>       Discarded runs per build before the measured ones (default 2).
          -Csv <path>       Also write the summary as CSV.
          -Rid <rid>        Runtime identifier to publish for (default win-x64).
          -h, --help        Show this help.
        """;

    public static int Run(string[] args)
    {
        if (args.Contains("-h") || args.Contains("--help"))
        {
            Console.WriteLine(Help);
            return 0;
        }

        Options options = Options.Parse(args);
        string root = RepoRoot();
        string matrix = Path.Combine(root, "tools", "startup-matrix.cs");
        string native = Path.Combine(root, "native", "cui.lib");
        string outRoot = Path.Combine(root, "artifacts", "startup");

        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("startup-report: this tool runs the Windows executable");
        }
        if (!options.Rid.StartsWith("win-", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"startup-report: {options.Rid} is not a Windows RID");
        }
        if (!File.Exists(matrix))
        {
            throw new InvalidOperationException($"startup-report: no matrix app at {matrix}");
        }

        List<Row> rows = Rows(options.Versions);
        if (rows.Any(row => row.Package == "local") && !File.Exists(native))
        {
            throw new InvalidOperationException(
                "startup-report: no native/cui.lib. Run pwsh native/build-native.ps1 -Configuration Release first.");
        }

        foreach (Row row in rows)
        {
            Console.WriteLine($"==> publish {row.Name}");
            Publish(row, options, root, matrix, outRoot);
        }

        for (int i = 1; i <= options.Warmup; i++)
        {
            foreach (Row row in rows)
            {
                Console.WriteLine($"==> warm-up {i}/{options.Warmup}  {row.Name}");
                MeasureFirstFrame(row.Exe);
            }
        }

        for (int i = 1; i <= options.Runs; i++)
        {
            foreach (Row row in rows)
            {
                double ms = MeasureFirstFrame(row.Exe);
                row.Times.Add(ms);
                Console.WriteLine(FormattableString.Invariant($"    {row.Name,-24} {ms,8:N1} ms"));
            }
        }

        List<Summary> summary = [];
        foreach (Row row in rows)
        {
            summary.Add(Summarize(row));
        }

        PrintSummary(summary);
        PrintComparison(summary);

        if (options.Csv.Length > 0)
        {
            WriteCsv(options.Csv, summary, root);
        }
        return 0;
    }

    private static List<Row> Rows(IReadOnlyList<string> versions)
    {
        List<Row> rows = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string wanted in versions)
        {
            bool composed = wanted.EndsWith("+composed", StringComparison.Ordinal);
            string package = composed ? wanted[..^"+composed".Length] : wanted;
            if (composed && package != "local")
            {
                throw new InvalidOperationException(
                    $"startup-report: +composed is a local build only; {wanted} names a package");
            }
            string name = composed ? $"{package} (composed)" : package;
            if (!seen.Add(name))
            {
                continue;
            }
            rows.Add(new Row(name, package, composed));
        }
        if (rows.Count == 0)
        {
            throw new InvalidOperationException("startup-report: no builds to measure");
        }
        return rows;
    }

    private static void Publish(Row row, Options options, string root, string matrix, string outRoot)
    {
        string slug = Slug(row.Name);
        string outDir = Path.Combine(outRoot, slug);
        DeleteDirectory(outDir);

        string source = matrix;
        if (row.Package != "local")
        {
            string sourceDir = Path.Combine(outRoot, "src", slug);
            Directory.CreateDirectory(sourceDir);
            source = Path.Combine(sourceDir, "Startup.cs");
            File.WriteAllText(source, PackageSource(matrix, row.Package));
        }

        List<string> arguments = ["publish", source, "-c", "Release", "-r", options.Rid, "--nologo", "-o", outDir];
        if (row.Composed)
        {
            arguments.Add("-p:StartupDefine=STARTUP_COMPOSED");
        }
        Run("dotnet", arguments, root);

        string exe = Path.Combine(outDir, "Startup.exe");
        if (!File.Exists(exe))
        {
            throw new InvalidOperationException($"startup-report: no Startup.exe for {row.Name} at {exe}");
        }
        row.Exe = exe;
        row.Bytes = new FileInfo(exe).Length;
    }

    // A package row must not see this checkout's static archive: it would link an old package's
    // managed code against the current CUI. The package brings its own build targets, so the
    // static-link opt-in goes away with the project reference.
    private static string PackageSource(string matrix, string version)
    {
        StringBuilder source = new();
        foreach (string line in File.ReadLines(matrix))
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("#:project", StringComparison.Ordinal))
            {
                source.AppendLine($"#:package CuiSharp@{version}");
                continue;
            }
            if (trimmed.StartsWith("#:property CuiSharpStaticLink=", StringComparison.Ordinal))
            {
                continue;
            }
            source.AppendLine(line);
        }
        return source.ToString();
    }

    private static double MeasureFirstFrame(string exe)
    {
        string id = Guid.NewGuid().ToString("N");
        string readyName = $"CuiSharp.Startup.{id}.Ready";
        string quitName = $"CuiSharp.Startup.{id}.Quit";
        using EventWaitHandle ready = new(false, EventResetMode.ManualReset, readyName);
        using EventWaitHandle quit = new(false, EventResetMode.ManualReset, quitName);

        ProcessStartInfo start = new(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        start.Environment["CUISHARP_STARTUP_READY"] = readyName;
        start.Environment["CUISHARP_STARTUP_QUIT"] = quitName;

        Stopwatch timer = Stopwatch.StartNew();
        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"startup-report: could not start {exe}");
        try
        {
            bool signaled = ready.WaitOne(TimeSpan.FromSeconds(30));
            timer.Stop();
            if (!signaled)
            {
                if (process.HasExited)
                {
                    throw new InvalidOperationException(
                        $"startup-report: {exe} exited with code {process.ExitCode} before its first frame");
                }
                throw new InvalidOperationException(
                    $"startup-report: {exe} did not present a first frame within 30 s");
            }
            return timer.Elapsed.TotalMilliseconds;
        }
        finally
        {
            quit.Set();
            if (!process.WaitForExit(10000))
            {
                process.Kill();
                process.WaitForExit();
            }
        }
    }

    private static Summary Summarize(Row row)
    {
        List<double> sorted = [.. row.Times];
        sorted.Sort();
        int n = sorted.Count;
        double median = n % 2 == 1
            ? sorted[(n - 1) / 2]
            : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
        int p95Index = Math.Min(n - 1, (int)Math.Ceiling(n * 0.95) - 1);
        return new Summary(
            row.Name,
            n,
            median,
            sorted[0],
            sorted[p95Index],
            (long)Math.Round(row.Bytes / 1024.0));
    }

    private static void PrintSummary(List<Summary> summary)
    {
        Console.WriteLine();
        Console.WriteLine(FormattableString.Invariant(
            $"{"Build",-24} {"Runs",4} {"Median ms",9} {"Min ms",7} {"p95 ms",7} {"Exe KB",6}"));
        Console.WriteLine(FormattableString.Invariant(
            $"{"-----",-24} {"----",4} {"---------",9} {"------",7} {"------",7} {"------",6}"));
        foreach (Summary row in summary)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"{row.Build,-24} {row.Runs,4} {row.Median,9:N1} {row.Min,7:N1} {row.P95,7:N1} {row.ExeKb,6}"));
        }
        Console.WriteLine();
    }

    private static void PrintComparison(List<Summary> summary)
    {
        Summary? baseline = summary.Find(row => row.Build == "0.5.1");
        if (baseline is null)
        {
            return;
        }
        foreach (Summary row in summary)
        {
            if (row.Build == "0.5.1")
            {
                continue;
            }
            Console.WriteLine(FormattableString.Invariant(
                $"vs 0.5.1: {row.Build,-24} {row.Median - baseline.Median,8:+0.0;-0.0;0.0} ms"));
        }
    }

    private static void WriteCsv(string path, List<Summary> summary, string root)
    {
        string full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
        string? folder = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        StringBuilder csv = new();
        csv.AppendLine("Build,Runs,Median ms,Min ms,p95 ms,Exe KB");
        foreach (Summary row in summary)
        {
            csv.AppendLine(string.Join(',',
                Escape(row.Build),
                row.Runs.ToString(CultureInfo.InvariantCulture),
                row.Median.ToString("0.0", CultureInfo.InvariantCulture),
                row.Min.ToString("0.0", CultureInfo.InvariantCulture),
                row.P95.ToString("0.0", CultureInfo.InvariantCulture),
                row.ExeKb.ToString(CultureInfo.InvariantCulture)));
        }
        File.WriteAllText(full, csv.ToString());
        Console.WriteLine($"wrote {full}");
    }

    private static string Escape(string value)
    {
        return value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }

    private static void Run(string file, IReadOnlyList<string> arguments, string workingDirectory)
    {
        ProcessStartInfo start = new(file)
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
            ?? throw new InvalidOperationException($"startup-report: could not start {file}");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        string output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"startup-report: {file} {string.Join(' ', arguments)} failed:{Environment.NewLine}{Tail(output, 12)}");
        }
    }

    private static string Tail(string text, int lines)
    {
        string[] all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int start = Math.Max(0, all.Length - lines);
        return string.Join(Environment.NewLine, all[start..]);
    }

    private static string Slug(string name)
    {
        StringBuilder slug = new(name.Length);
        bool dash = false;
        foreach (char c in name)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '.' || c == '_' || c == '-')
            {
                slug.Append(c);
                dash = false;
            }
            else if (!dash)
            {
                slug.Append('-');
                dash = true;
            }
        }
        return slug.ToString().Trim('-');
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
    }

    private static string RepoRoot([CallerFilePath] string source = "")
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

    private sealed class Options
    {
        public IReadOnlyList<string> Versions { get; init; } = DefaultVersions;
        public int Runs { get; init; } = 9;
        public int Warmup { get; init; } = 2;
        public string Csv { get; init; } = "";
        public string Rid { get; init; } = "win-x64";

        public static Options Parse(string[] args)
        {
            List<string> versions = [];
            bool sawVersion = false;
            int runs = 9;
            int warmup = 2;
            string csv = "";
            string rid = "win-x64";

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg)
                {
                    case "-Version":
                    case "--version":
                        sawVersion = true;
                        versions.AddRange(Value(args, ref i, arg)
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                        break;
                    case "-Runs":
                    case "--runs":
                        runs = Integer(Value(args, ref i, arg), arg, 1, 200);
                        break;
                    case "-Warmup":
                    case "--warmup":
                        warmup = Integer(Value(args, ref i, arg), arg, 0, 20);
                        break;
                    case "-Csv":
                    case "--csv":
                        csv = Value(args, ref i, arg);
                        break;
                    case "-Rid":
                    case "--rid":
                        rid = Value(args, ref i, arg);
                        break;
                    default:
                        throw new InvalidOperationException($"startup-report: unknown argument {arg}");
                }
            }

            return new Options
            {
                Versions = sawVersion ? versions : DefaultVersions,
                Runs = runs,
                Warmup = warmup,
                Csv = csv,
                Rid = rid,
            };
        }

        private static string Value(string[] args, ref int i, string option)
        {
            if (i + 1 >= args.Length)
            {
                throw new InvalidOperationException($"startup-report: {option} needs a value");
            }
            return args[++i];
        }

        private static int Integer(string text, string option, int min, int max)
        {
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                || value < min
                || value > max)
            {
                throw new InvalidOperationException(
                    $"startup-report: {option} must be an integer from {min} to {max}");
            }
            return value;
        }
    }

    private sealed class Row
    {
        public Row(string name, string package, bool composed)
        {
            Name = name;
            Package = package;
            Composed = composed;
        }

        public string Name { get; }
        public string Package { get; }
        public bool Composed { get; }
        public string Exe { get; set; } = "";
        public long Bytes { get; set; }
        public List<double> Times { get; } = [];
    }

    private sealed record Summary(string Build, int Runs, double Median, double Min, double P95, long ExeKb);
}
