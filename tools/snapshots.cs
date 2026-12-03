#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property LangVersion=latest
#:property PublishAot=false
#:property NoWarn=$(NoWarn);CA2266
#:include gallery-pages.cs

using System.Diagnostics;
using System.Globalization;

// Takes the gallery's screenshots, one PNG per page, straight from the app.
//
// The images in docs/images/gallery are not drawn by a mock-up: this tool runs the gallery headless
// with the requested page selected and checks its heading before capturing. It builds once and
// stages the PNGs; a failed page leaves existing images untouched.
//
//   dotnet run tools/snapshots.cs
//   dotnet run tools/snapshots.cs -- -Theme dark -Suffix -dark -Pages overview,charts

try
{
    return Snapshots.Run(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

internal static class Snapshots
{
    private const string Help = """
        Takes the gallery's screenshots, one PNG per page, straight from the app.

        Usage:
          dotnet run tools/snapshots.cs [options]

        Options:
          -Theme <light|dark>  What CUI_THEME the app runs with (default light).
          -Suffix <text>       Appended to each file name, e.g. -dark for 01-overview-dark.png.
          -Settle <frames>     Frames drawn before capture, so an entrance animation has settled
                               (default 6, range 1..600).
          -Out <folder>        Where the PNGs go, relative to the repository root or absolute
                               (default docs/images/gallery).
          -Pages <keys>        Which pages, by key, e.g. -Pages overview,charts. Empty means all.
          -h, --help           Show this help.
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
        string outDir = Path.GetFullPath(Path.IsPathRooted(options.Out) ? options.Out : Path.Combine(root, options.Out));
        string cui = Path.Combine(root, "src", "CuiSharp.Tools", "bin", "Release", "net10.0", "CuiSharp.Tools.dll");

        Directory.CreateDirectory(outDir);

        HashSet<string> wanted = new(options.Pages, StringComparer.OrdinalIgnoreCase);
        foreach (string key in wanted)
        {
            if (!GalleryPages.All.Any(page => string.Equals(page.Key, key, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"snapshots: no page called {key}");
            }
        }
        List<GalleryPage> chosen = wanted.Count == 0
            ? [.. GalleryPages.All]
            : [.. GalleryPages.All.Where(page => wanted.Contains(page.Key))];

        Console.WriteLine("==> building");
        Build(root, gallery);
        if (!File.Exists(cui))
        {
            throw new InvalidOperationException($"snapshots: no tool at {cui}");
        }

        Console.WriteLine(FormattableString.Invariant($"==> drawing {chosen.Count} page(s), {options.Theme}"));
        string stage = Path.Combine(outDir, ".snapshots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            long total = 0;
            foreach (GalleryPage page in chosen)
            {
                int index = int.Parse(page.Number, CultureInfo.InvariantCulture) - 1;
                string path = Path.Combine(stage, $"{page.Number}-{page.Key}{options.Suffix}.png");
                string[] commands = [
                    $"pulse {options.Settle}",
                    $"find Heading \"{page.Heading}\"",
                    $"png {path}",
                    "faults",
                    "quit",
                ];
                (int code, string stdout, string stderr) = Session(
                    root, gallery, cui, string.Join('\n', commands) + "\n", options.Theme, index);
                if (code != 0)
                {
                    throw new InvalidOperationException(
                        $"snapshots: dotnet cui failed for {page.Key} ({options.Theme}):{Environment.NewLine}{Tail(stdout + stderr, 12)}");
                }
                if (!File.Exists(path))
                {
                    throw new InvalidOperationException($"snapshots: no PNG for {page.Key} ({options.Theme})");
                }

                string[] output = stdout.Replace("\r\n", "\n").Split('\n');
                int answer = Array.FindIndex(
                    output, line => string.Equals(line.Trim(), path, StringComparison.OrdinalIgnoreCase));
                if (answer < 0)
                {
                    throw new InvalidOperationException($"snapshots: no PNG reply for {page.Key} ({options.Theme})");
                }
                string[] faults = [.. output.Skip(answer + 1).Where(line => line.Trim().Length > 0)];
                if (faults.Length > 0)
                {
                    throw new InvalidOperationException(
                        $"snapshots: {page.Key} reported faults: {string.Join("; ", faults)}");
                }
                total += new FileInfo(path).Length;
            }

            foreach (string file in Directory.GetFiles(stage, "*.png"))
            {
                File.Move(file, Path.Combine(outDir, Path.GetFileName(file)), overwrite: true);
            }
            Console.WriteLine(FormattableString.Invariant($"    wrote {chosen.Count} PNG(s), {total / 1024.0:N0} KB"));
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                Directory.Delete(stage, true);
            }
        }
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
        string commands,
        string theme,
        int page)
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
        start.ArgumentList.Add("--env");
        start.ArgumentList.Add($"CUI_THEME={theme}");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add($"--page={page}");
        return Execute(start, commands);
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
                $"snapshots: {file} {string.Join(' ', arguments)} failed:{Environment.NewLine}{Tail(stdout + stderr, 12)}");
        }
    }

    private static (int Code, string Stdout, string Stderr) Execute(ProcessStartInfo start, string? stdin = null)
    {
        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"snapshots: could not start {start.FileName}");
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
        public string Theme { get; init; } = "light";
        public string Suffix { get; init; } = "";
        public int Settle { get; init; } = 6;
        public string Out { get; init; } = "docs/images/gallery";
        public IReadOnlyList<string> Pages { get; init; } = [];

        public static Options Parse(string[] args)
        {
            string theme = "light";
            string suffix = "";
            int settle = 6;
            string output = "docs/images/gallery";
            List<string> pages = [];

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg.ToLowerInvariant())
                {
                    case "-theme":
                    case "--theme":
                        theme = Value(args, ref i, arg).ToLowerInvariant();
                        if (theme != "light" && theme != "dark")
                        {
                            throw new InvalidOperationException("snapshots: -Theme must be light or dark");
                        }
                        break;
                    case "-suffix":
                    case "--suffix":
                        suffix = Value(args, ref i, arg);
                        break;
                    case "-settle":
                    case "--settle":
                        settle = Integer(Value(args, ref i, arg), arg, 1, 600);
                        break;
                    case "-out":
                    case "--out":
                        output = Value(args, ref i, arg);
                        break;
                    case "-pages":
                    case "--pages":
                        foreach (string key in Value(args, ref i, arg)
                            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            pages.Add(key);
                        }
                        break;
                    default:
                        throw new InvalidOperationException($"snapshots: unknown argument {arg}");
                }
            }

            return new Options
            {
                Theme = theme,
                Suffix = suffix,
                Settle = settle,
                Out = output,
                Pages = pages,
            };
        }

        private static string Value(string[] args, ref int i, string option)
        {
            if (i + 1 >= args.Length)
            {
                throw new InvalidOperationException($"snapshots: {option} needs a value");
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
                    $"snapshots: {option} must be an integer from {min} to {max}");
            }
            return value;
        }
    }
}
