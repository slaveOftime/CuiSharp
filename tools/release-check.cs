#:property TargetFramework=net10.0
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property PublishAot=false

using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

// Validate release identity before expensive builds, and without trusting shell interpolation.
// A tag/input must equal every stamp; it is not a -p:Version override that hides stale content.
try
{
    return ReleaseCheck.Run(args);
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

internal static class ReleaseCheck
{
    internal static int Run(string[] args)
    {
        if (args is ["--self-test"])
        {
            string root = Path.Combine(Path.GetTempPath(), "cui-release-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                const string version = "1.6.0-rc.1";
                File.WriteAllText(Path.Combine(root, "Directory.Build.props"), $"<Project><PropertyGroup><Version>{version}</Version></PropertyGroup></Project>");
                File.WriteAllText(Path.Combine(root, "README.md"), $"Sdk=\"CuiSharp/{version}\"");
                File.WriteAllText(Path.Combine(root, "CHANGELOG.md"), $"## [{version}] — 2026-12-25\n\nRelease facts.\n");
                foreach (string template in new[] { "CuiSharp.App", "CuiSharp.Mini" })
                {
                    string file = Path.Combine(root, "src", "CuiSharp.Templates", template, ".template.config", "template.json");
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, """{"symbols":{"CuiSharpVersion":{"defaultValue":"VERSION"}}}""".Replace("VERSION", version, StringComparison.Ordinal));
                }
                string gallery = Path.Combine(root, "samples", "CuiSharp.Gallery", "GalleryApp.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(gallery)!);
                File.WriteAllText(gallery, $"internal const string ReleaseVersion = \"{version}\";");
                string catalog = Path.Combine(root, "skills", "cui-dotnet", "api", "catalog.json");
                Directory.CreateDirectory(Path.GetDirectoryName(catalog)!);
                File.WriteAllText(catalog, $$"""{"version":"{{version}}"}""");
                string native = Path.Combine(root, "native", "CUI");
                Directory.CreateDirectory(native);
                File.WriteAllText(Path.Combine(native, "CMakeLists.txt"), "project(cui\n VERSION 1.6.0\n)\n");
                Check(root, "v" + version);
                MustFail(() => Check(root, "1.6.0-rc.2"));
                File.WriteAllText(Path.Combine(native, "CMakeLists.txt"), "project(cui\n VERSION 1.7.0\n)\n");
                MustFail(() => Check(root, version));
                File.WriteAllText(Path.Combine(native, "CMakeLists.txt"), "project(cui\n VERSION 1.6.0\n)\n");
                MustFail(() => Check(root, "not a version"));
                File.WriteAllText(catalog, "{\"version\":\"0.0.0\"}");
                MustFail(() => Check(root, version));
                File.WriteAllText(catalog, $$"""{"version":"{{version}}"}""");
                File.WriteAllText(Path.Combine(root, "CHANGELOG.md"), $"## [{version}] — unreleased\n");
                MustFail(() => Check(root, version));
                Console.WriteLine("release-check: valid identity accepted; mismatched, invalid, stale and undated releases rejected");
                return 0;
            }
            finally { Directory.Delete(root, recursive: true); }
        }
        string requested = args.Length == 1 ? args[0] : Environment.GetEnvironmentVariable("RELEASE_VERSION") ?? "";
        string versionChecked = Check(Directory.GetCurrentDirectory(), requested);
        Console.WriteLine($"release-check: {versionChecked}; templates, gallery, README, catalog and dated notes agree");
        string? output = Environment.GetEnvironmentVariable("GITHUB_OUTPUT");
        if (output is not null)
        { File.AppendAllText(output, $"version={versionChecked}\n"); }
        return 0;
    }

    private static void MustFail(Action check)
    {
        try
        { check(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("release-check self-test accepted an invalid fixture");
    }

    private static string Check(string root, string requested)
    {
        string version = requested.StartsWith('v') ? requested[1..] : requested;
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)?$"))
        {
            throw new InvalidOperationException("name a SemVer tag vX.Y.Z[-prerelease] or explicit version");
        }
        string props = XDocument.Load(Path.Combine(root, "Directory.Build.props")).Descendants("Version").Single().Value;
        Require(version == props, $"requested {version}, but Directory.Build.props says {props}");
        Match native = Regex.Match(File.ReadAllText(Path.Combine(root, "native", "CUI", "CMakeLists.txt")),
            @"(?m)^\s*VERSION\s+(\d+\.\d+\.\d+)\s*$");
        Require(native.Success, "native CMake version is missing");
        Version managedVersion = Version.Parse(version.Split('-')[0]);
        Version nativeVersion = Version.Parse(native.Groups[1].Value);
        Require(managedVersion.Major == nativeVersion.Major && managedVersion.Minor == nativeVersion.Minor,
            $"CuiSharp {version} does not target the native {nativeVersion.Major}.{nativeVersion.Minor} family");
        foreach (string template in new[] { "CuiSharp.App", "CuiSharp.Mini" })
        {
            using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src", "CuiSharp.Templates", template, ".template.config", "template.json")));
            Require(json.RootElement.GetProperty("symbols").GetProperty("CuiSharpVersion").GetProperty("defaultValue").GetString() == version, $"{template} pins a different version");
        }
        using JsonDocument catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "skills", "cui-dotnet", "api", "catalog.json")));
        Require(catalog.RootElement.GetProperty("version").GetString() == version, "regenerate the stale API catalog");
        Require(File.ReadAllText(Path.Combine(root, "README.md")).Contains($"Sdk=\"CuiSharp/{version}\"", StringComparison.Ordinal), "README SDK version is stale");
        Require(File.ReadAllText(Path.Combine(root, "samples", "CuiSharp.Gallery", "GalleryApp.cs")).Contains($"ReleaseVersion = \"{version}\"", StringComparison.Ordinal), "gallery version is stale");
        string notes = File.ReadAllText(Path.Combine(root, "CHANGELOG.md"));
        Require(Regex.IsMatch(notes, @"(?m)^## \[" + Regex.Escape(version) + @"\] [—-] \d{4}-\d{2}-\d{2}\r?$"), "release notes must exist and be dated");
        return version;
    }

    private static void Require(bool valid, string message)
    {
        if (!valid)
        { throw new InvalidOperationException(message); }
    }
}
