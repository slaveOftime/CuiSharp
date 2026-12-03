#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property LangVersion=latest
#:property PublishAot=false

using System.Text.RegularExpressions;

// Prints the CHANGELOG section for one version — the body the GitHub release publishes.
//
// The changelog is the only place release notes are written. This pulls the section for a tag out of
// it, so the release page and the repository cannot say different things, and fails when the section
// is missing or still sitting under [Unreleased] — the two ways a release ships without notes.
//
//   dotnet run tools/release-notes.cs -- -Version v0.1.0
//   dotnet run tools/release-notes.cs -- -Version 0.2.0 -OutFile release-notes.md

try
{
    return ReleaseNotes.Run(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

internal static class ReleaseNotes
{
    private const string Help = """
        Prints the CHANGELOG section for one version — the body the GitHub release publishes.

        Usage:
          dotnet run tools/release-notes.cs -- -Version <version> [options]

        Options:
          -Version <version>  The version or tag to publish: 0.1.0 and v0.1.0 are the same release.
          -OutFile <path>     Write here instead of the pipeline.
          -Path <file>        The changelog to read (default CHANGELOG.md beside the repository).
          -h, --help          Show this help.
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
        string changelog = options.Path.Length == 0
            ? Path.Combine(root, "CHANGELOG.md")
            : Path.GetFullPath(options.Path);
        if (!File.Exists(changelog))
        {
            throw new InvalidOperationException($"release-notes: no changelog at {changelog}");
        }

        string wanted = options.Version.TrimStart('v', 'V');
        string[] lines = File.ReadAllText(changelog)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');

        // A section starts at `## [` and runs to the next one.
        int start = -1;
        int end = lines.Length;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("## [", StringComparison.Ordinal))
            {
                continue;
            }

            if (start < 0)
            {
                Match match = Regex.Match(lines[i], @"^## \[([^\]]+)\]");
                if (match.Success && match.Groups[1].Value == wanted)
                {
                    start = i;
                }
                continue;
            }

            end = i;
            break;
        }

        if (start < 0)
        {
            throw new InvalidOperationException(
                $"release-notes: {Path.GetFileName(changelog)} has no section for {wanted}. Add '## [{wanted}] — <date>' with what changed, then release.");
        }

        // A section still marked unreleased is work in progress: publishing it would ship notes
        // nobody agreed were finished. Asking for Unreleased itself is the draft view.
        if (wanted != "Unreleased" && Regex.IsMatch(lines[start], @"^## \[[^\]]+\] — unreleased$"))
        {
            throw new InvalidOperationException(
                $"release-notes: the section for {wanted} is unreleased. Date it ('## [{wanted}] — <date>') when the release is cut.");
        }

        string body = string.Join("\n", lines[(start + 1)..end]).Trim();
        if (body.Length == 0)
        {
            throw new InvalidOperationException($"release-notes: the section for {wanted} is empty.");
        }
        if (Regex.IsMatch(body, @"^- (nothing yet|tbd)", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            throw new InvalidOperationException($"release-notes: the section for {wanted} says nothing yet.");
        }

        if (options.OutFile.Length > 0)
        {
            string output = Path.GetFullPath(options.OutFile);
            File.WriteAllText(output, body + "\n");
            Console.WriteLine($"release-notes: wrote {wanted} to {options.OutFile}");
        }
        else
        {
            Console.WriteLine(body);
        }
        return 0;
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
        public string Version { get; init; } = "";
        public string OutFile { get; init; } = "";
        public string Path { get; init; } = "";

        public static Options Parse(string[] args)
        {
            string version = "";
            string outFile = "";
            string path = "";

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                switch (arg.ToLowerInvariant())
                {
                    case "-version":
                    case "--version":
                        version = Value(args, ref i, arg);
                        break;
                    case "-outfile":
                    case "--outfile":
                        outFile = Value(args, ref i, arg);
                        break;
                    case "-path":
                    case "--path":
                        path = Value(args, ref i, arg);
                        break;
                    default:
                        throw new InvalidOperationException($"release-notes: unknown argument {arg}");
                }
            }

            if (version.Length == 0)
            {
                throw new InvalidOperationException("release-notes: -Version is required");
            }
            return new Options { Version = version, OutFile = outFile, Path = path };
        }

        private static string Value(string[] args, ref int i, string option)
        {
            if (i + 1 >= args.Length)
            {
                throw new InvalidOperationException($"release-notes: {option} needs a value");
            }
            return args[++i];
        }
    }
}
