#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property LangVersion=latest
#:property PublishAot=false
#:property NoWarn=$(NoWarn);CA2266
#:include gallery-pages.cs

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// Walks every gallery page and measures what the app costs while it shows each one.
//
// One headless process, every page in turn: the tool clicks the page, lets it settle, parks the
// pointer off the content, and dwells — keeping the app drawing for -Each seconds with the silent
// `pulse` command, so the measurement does not pay for serialising the tree it is measuring. Per
// page it reports the CPU the process burned, the frames it got through, and the memory it holds
// (managed heap, working set, private bytes). The numbers go into docs/PERFORMANCE.md, where the
// frame-time budget also lives.
//
// The dwell answers what a page costs to LOOK at; the --fps 900 harness still answers what a frame
// costs to BUILD. The two are not the same number: a dwell includes the headless round trips around
// the drawing, so treat its ms/frame as an upper bound of the frame's own.
//
//   dotnet run tools/page-costs.cs
//   dotnet run tools/page-costs.cs -- -Each 5 -Csv .tmp/page-costs.csv

try
{
    return PageCosts.Run(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

internal static class PageCosts
{
    private const string Help = """
        Walks every gallery page and measures what the app costs while it shows each one.

        Usage:
          dotnet run tools/page-costs.cs [options]

        Options:
          -Each <seconds>   Seconds each page stays on screen, drawing (default 3).
          -Csv <path>       Also write the measurements as CSV.
          -Theme <light|dark>  What CUI_THEME the app runs with (default light).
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
        string gallery = Path.Combine(root, "samples", "CuiSharp.Gallery");
        string cui = Path.Combine(root, "src", "CuiSharp.Tools", "bin", "Release", "net10.0", "CuiSharp.Tools.dll");

        Console.WriteLine("==> building");
        Build(root, gallery);
        if (!File.Exists(cui))
        {
            throw new InvalidOperationException($"page-costs: no tool at {cui}");
        }

        StringBuilder script = new();
        foreach (GalleryPage page in GalleryPages.All)
        {
            script.AppendLine("wheel 120 400 400");
            script.AppendLine("frame 25");
            if (page.Scrolled)
            {
                // The nav list scrolls by a fixed number of pixels per notch, so a page's nudge
                // grows with its position: page 16 needs a small one, page 33 most of the list.
                int notches = 8 + (int.Parse(page.Number, CultureInfo.InvariantCulture) - 16) * 2;
                script.AppendLine($"wheel 120 400 -{notches}");
                script.AppendLine("frame 25");
            }
            script.AppendLine($"click NavItem \"{page.Label}\"");
            script.AppendLine("frame 4");
            script.AppendLine($"find Heading \"{page.Heading}\"");
            script.AppendLine("move 5 5");
            script.AppendLine("frame 2");
            script.AppendLine("dwell " + options.Each.ToString(CultureInfo.InvariantCulture));
        }
        script.AppendLine("faults");
        script.AppendLine("quit");

        Console.WriteLine(FormattableString.Invariant(
            $"==> dwelling on {GalleryPages.All.Length} page(s), {options.Each}s each, {options.Theme}"));
        (int code, string stdout, string stderr) = Session(root, gallery, cui, script.ToString(), options.Theme);
        if (code != 0)
        {
            throw new InvalidOperationException(
                $"page-costs: dotnet cui failed:{Environment.NewLine}{Tail(stdout + stderr, 12)}");
        }

        string[] output = stdout.Replace("\r\n", "\n").Split('\n');
        string[] stats = [.. output.Where(line => line.StartsWith("STATS ", StringComparison.Ordinal))];
        if (stats.Length != GalleryPages.All.Length)
        {
            throw new InvalidOperationException(
                $"page-costs: expected {GalleryPages.All.Length} STATS lines, got {stats.Length}");
        }

        // The script's last two commands are `faults` and `quit`, and quit's answer is empty: the
        // lines after the final STATS are the fault list, or nothing.
        int lastStats = Array.LastIndexOf(output, stats[^1]);
        string[] tail = [.. output.Skip(lastStats + 1).Where(line => line.Trim().Length > 0)];
        if (tail.Length > 0)
        {
            throw new InvalidOperationException(
                $"page-costs: the app threw while walking the pages:{Environment.NewLine}{string.Join(Environment.NewLine, tail)}");
        }

        List<PageCostRow> rows = [];
        for (int i = 0; i < GalleryPages.All.Length; i++)
        {
            Match match = Regex.Match(
                stats[i],
                @"STATS wall (\d+) cpu (\d+) frames (\d+) fps ([\d.]+) heap (\d+) ws (\d+) private (\d+)",
                RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                throw new InvalidOperationException($"page-costs: unparsable STATS line: {stats[i]}");
            }

            double fps = Double(match.Groups[4].Value);
            rows.Add(new PageCostRow(
                GalleryPages.All[i].Number,
                GalleryPages.All[i].Label,
                Int(match.Groups[2].Value),
                Int(match.Groups[1].Value),
                fps,
                Math.Round(1000 / fps, 2),
                (long)Math.Round(Int(match.Groups[5].Value) / 1024.0),
                Math.Round(Int(match.Groups[6].Value) / 1048576.0, 1),
                Math.Round(Int(match.Groups[7].Value) / 1048576.0, 1)));
        }

        PrintTable(rows);
        if (options.Csv.Length > 0)
        {
            WriteCsv(options.Csv, rows, root);
        }

        int cpu = rows.Sum(row => row.CpuMs);
        double meanFps = rows.Average(row => row.Fps);
        Console.WriteLine(FormattableString.Invariant(
            $"total cpu {cpu} ms over {rows.Count} dwells; mean fps {meanFps:0.0}"));
        return 0;
    }

    private static void Build(string root, string gallery)
    {
        Run("dotnet", [
            "build", Path.Combine(gallery, "CuiSharp.Gallery.csproj"),
            "-c", "Release", "--nologo", "-v", "quiet"], root);
        Run("dotnet", [
            "build", Path.Combine(root, "src", "CuiSharp.Tools", "CuiSharp.Tools.csproj"),
            "-c", "Release", "--nologo", "-v", "quiet"], root);
    }

    private static (int Code, string Stdout, string Stderr) Session(
        string root,
        string gallery,
        string cui,
        string script,
        string theme)
    {
        ProcessStartInfo start = new("dotnet")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(cui);
        start.ArgumentList.Add("session");
        start.ArgumentList.Add("--no-build");
        start.ArgumentList.Add("--project");
        start.ArgumentList.Add(gallery);
        start.Environment["CUI_THEME"] = theme;
        return Execute(start, script);
    }

    private static void PrintTable(List<PageCostRow> rows)
    {
        Console.WriteLine();
        Console.WriteLine(FormattableString.Invariant(
            $"{"Number",-6} {"Page",-22} {"cpu ms",6} {"wall ms",7} {"fps",6} {"ms/frame",8} {"heap KB",7} {"ws MB",6} {"priv MB",7}"));
        Console.WriteLine(FormattableString.Invariant(
            $"{"------",-6} {"----------------------",-22} {"------",6} {"-------",7} {"------",6} {"--------",8} {"-------",7} {"------",6} {"-------",7}"));
        foreach (PageCostRow row in rows)
        {
            Console.WriteLine(FormattableString.Invariant(
                $"{row.Number,-6} {row.Page,-22} {row.CpuMs,6} {row.WallMs,7} {row.Fps,6:0.0} {row.MsPerFrame,8:0.00} {row.HeapKb,7} {row.WsMb,6:0.0} {row.PrivMb,7:0.0}"));
        }
        Console.WriteLine();
    }

    private static void WriteCsv(string path, List<PageCostRow> rows, string root)
    {
        string full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
        string? folder = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        StringBuilder csv = new();
        csv.AppendLine(string.Join(',',
            Quote("Number"),
            Quote("Page"),
            Quote("cpu ms"),
            Quote("wall ms"),
            Quote("fps"),
            Quote("ms/frame"),
            Quote("heap KB"),
            Quote("ws MB"),
            Quote("priv MB")));
        foreach (PageCostRow row in rows)
        {
            csv.AppendLine(string.Join(',',
                Quote(row.Number),
                Quote(row.Page),
                Quote(row.CpuMs.ToString(CultureInfo.InvariantCulture)),
                Quote(row.WallMs.ToString(CultureInfo.InvariantCulture)),
                Quote(row.Fps.ToString(CultureInfo.InvariantCulture)),
                Quote(row.MsPerFrame.ToString(CultureInfo.InvariantCulture)),
                Quote(row.HeapKb.ToString(CultureInfo.InvariantCulture)),
                Quote(row.WsMb.ToString(CultureInfo.InvariantCulture)),
                Quote(row.PrivMb.ToString(CultureInfo.InvariantCulture))));
        }
        File.WriteAllText(full, csv.ToString());
        Console.WriteLine($"wrote {full}");
    }

    private static string Quote(string value)
    {
        return "\"" + value.Replace("\"", "\"\"") + "\"";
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
        (int code, string stdout, string stderr) = Execute(start);
        if (code != 0)
        {
            throw new InvalidOperationException(
                $"page-costs: {file} {string.Join(' ', arguments)} failed:{Environment.NewLine}{Tail(stdout + stderr, 12)}");
        }
    }

    private static (int Code, string Stdout, string Stderr) Execute(ProcessStartInfo start, string? stdin = null)
    {
        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"page-costs: could not start {start.FileName}");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (stdin is not null)
        {
            process.StandardInput.Write(stdin);
            process.StandardInput.Close();
        }
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string Tail(string text, int lines)
    {
        string[] all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int start = Math.Max(0, all.Length - lines);
        return string.Join(Environment.NewLine, all[start..]);
    }

    private static int Int(string text)
    {
        return int.Parse(text, CultureInfo.InvariantCulture);
    }

    private static double Double(string text)
    {
        return double.Parse(text, CultureInfo.InvariantCulture);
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

    private sealed class Options
    {
        public double Each { get; init; } = 3;
        public string Csv { get; init; } = "";
        public string Theme { get; init; } = "light";

        public static Options Parse(string[] args)
        {
            double each = 3;
            string csv = "";
            string theme = "light";

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg.ToLowerInvariant())
                {
                    case "-each":
                    case "--each":
                        each = Seconds(Value(args, ref i, arg), arg);
                        break;
                    case "-csv":
                    case "--csv":
                        csv = Value(args, ref i, arg);
                        break;
                    case "-theme":
                    case "--theme":
                        theme = Value(args, ref i, arg).ToLowerInvariant();
                        if (theme != "light" && theme != "dark")
                        {
                            throw new InvalidOperationException("page-costs: -Theme must be light or dark");
                        }
                        break;
                    default:
                        throw new InvalidOperationException($"page-costs: unknown argument {arg}");
                }
            }

            return new Options { Each = each, Csv = csv, Theme = theme };
        }

        private static string Value(string[] args, ref int i, string option)
        {
            if (i + 1 >= args.Length)
            {
                throw new InvalidOperationException($"page-costs: {option} needs a value");
            }
            return args[++i];
        }

        private static double Seconds(string text, string option)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || value <= 0)
            {
                throw new InvalidOperationException($"page-costs: {option} must be a positive number of seconds");
            }
            return value;
        }
    }

    private sealed record PageCostRow(
        string Number,
        string Page,
        int CpuMs,
        int WallMs,
        double Fps,
        double MsPerFrame,
        long HeapKb,
        double WsMb,
        double PrivMb);
}
