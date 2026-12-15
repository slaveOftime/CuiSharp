#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property LangVersion=latest
#:property PublishAot=false

using System.Diagnostics;
using System.Runtime.InteropServices;

// Publishes every file-based sample app in samples/*.cs as a release, native-AOT, single-file
// binary, one output directory per app. Each sample already carries PublishAot=true; it is passed
// again so a pinned sample cannot silently drop AOT.
//
// NativeAOT needs a target runtime identifier and a platform linker: on Windows a C/C++ toolchain
// (Visual Studio Build Tools / MSVC), on Linux clang + zlib, on macOS the Xcode command line tools.
// The apps are single-file binaries with no .NET runtime on the target. CUI itself is linked
// statically (CuiSharp.targets supplies DirectPInvoke + cui.lib and drops the shared library), so
// no cui.dll is loaded at runtime or shipped; a sample like music can still load its own native
// libraries. Close any running app first anyway: a rebuild rewrites outputs, and on Windows a
// running app holds locks on files in its output directory.
//
//   dotnet run samples/publish.cs                          every samples/*.cs app, current RID
//   dotnet run samples/publish.cs -- -r win-x64            target a runtime identifier
//   dotnet run samples/publish.cs -- -o artifacts/publish  output root (artifacts/publish)
//   dotnet run samples/publish.cs -- kanban download       publish a named subset
//   dotnet run samples/publish.cs -- -h                    help

try
{
    return PublishTool.Run(args);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

internal static class PublishTool
{
    private const string SamplesDirectory = "samples";
    private const string DefaultOutput = "artifacts/publish";
    private const string SelfName = "publish";

    private const string Help = """
        Publishes every samples/*.cs app as a release native-AOT single-file binary.

        Usage:
          dotnet run samples/publish.cs [app ...] [options]

        Options:
          -r, --rid <rid>      Target runtime identifier (default: this machine's).
          -o, --output <dir>   Output root; one directory per app (default: artifacts/publish).
          app                  Limit to named apps (file name without .cs); repeatable.
          -h, --help           Show this help.
        """;

    public static int Run(string[] args)
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        string output = DefaultOutput;
        List<string> names = new();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "-r":
                case "--rid":
                    rid = Value(args, ref i, arg);
                    break;
                case "-o":
                case "--output":
                    output = Value(args, ref i, arg);
                    break;
                case "-h":
                case "--help":
                    Console.WriteLine(Help);
                    return 0;
                default:
                    if (arg.StartsWith('-'))
                    {
                        throw new InvalidOperationException($"publish: unknown argument {arg}");
                    }

                    names.Add(Path.GetFileNameWithoutExtension(arg));
                    break;
            }
        }

        string root = RepoRoot();
        string samples = Path.Combine(root, SamplesDirectory);
        string outputRoot = Path.GetFullPath(output, root);

        List<string> apps = Apps(samples, names);
        if (apps.Count == 0)
        {
            throw new InvalidOperationException(
                names.Count == 0
                    ? $"publish: no .cs apps found in {samples}"
                    : $"publish: no matching app in {samples} for {string.Join(", ", names)}");
        }

        Console.WriteLine($"publish: {apps.Count} app(s), Release native AOT, rid {rid}, to {outputRoot}");

        int failed = 0;
        foreach (string app in apps)
        {
            string name = Path.GetFileNameWithoutExtension(app);
            string appOutput = Path.Combine(outputRoot, name);

            (int code, string outputText) = Publish(app, appOutput, rid, root);
            if (code == 0)
            {
                Console.WriteLine($"publish: ok {name} -> {appOutput}");
            }
            else
            {
                failed++;
                Console.Error.WriteLine($"publish: FAILED {name} (exit {code})");
                Console.Error.WriteLine(outputText);
            }
        }

        if (failed > 0)
        {
            Console.Error.WriteLine($"publish: {failed} of {apps.Count} app(s) failed");
            return 1;
        }

        return 0;
    }

    /// <summary>Every top-level samples/*.cs app, ordered; a named subset filters it. Self is skipped.</summary>
    private static List<string> Apps(string samples, List<string> names)
    {
        List<string> apps = new();
        foreach (string file in Directory.GetFiles(samples, "*.cs", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (name.Equals(SelfName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (names.Count > 0 && !names.Exists(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            apps.Add(file);
        }

        apps.Sort(StringComparer.Ordinal);
        return apps;
    }

    private static (int Code, string Output) Publish(string app, string appOutput, string rid, string root)
    {
        ProcessStartInfo start = new("dotnet")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("publish");
        start.ArgumentList.Add(app);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("Release");
        start.ArgumentList.Add("-r");
        start.ArgumentList.Add(rid);
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add(appOutput);
        start.ArgumentList.Add("-p:PublishAot=true");

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"publish: could not start dotnet for {app}");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    }

    private static string Value(string[] args, ref int i, string arg)
    {
        if (i + 1 >= args.Length)
        {
            throw new InvalidOperationException($"publish: {arg} needs a value");
        }

        return args[++i];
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
}
