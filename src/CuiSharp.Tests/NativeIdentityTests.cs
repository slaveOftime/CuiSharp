using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CuiSharp.Tests;

public class NativeIdentityTests
{
    [Fact]
    public void DiagnosticsAndAssemblyMetadataIdentifyThePinnedNativeSource()
    {
        string root = TestPaths.RepositoryRoot;
        string nativeVersion = Regex.Match(File.ReadAllText(Path.Combine(root, "native", "CUI", "CMakeLists.txt")),
            @"(?m)^\s*VERSION\s+(\d+\.\d+\.\d+)\s*$").Groups[1].Value;
        ProcessStartInfo start = new("git") { RedirectStandardOutput = true, WorkingDirectory = root };
        foreach (string argument in new[] { "-C", "native/CUI", "rev-parse", "HEAD" })
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        string revision = process.StandardOutput.ReadToEnd().Trim();
        Assert.True(process.WaitForExit(5000));
        Assert.Equal(0, process.ExitCode);
        string version = XDocument.Load(Path.Combine(root, "Directory.Build.props")).Descendants("Version").Single().Value;
        Assembly assembly = typeof(CuiDiagnostics).Assembly;
        Dictionary<string, string?> metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(item => item.Key, item => item.Value);
        Assert.Equal(nativeVersion, metadata["CuiNativeVersion"]);
        Assert.Equal(revision, metadata["CuiNativeRevision"]);
        CuiDiagnostics report = CuiDiagnostics.Report();
        Assert.Equal(version, report.Version);
        Assert.Equal(nativeVersion, report.NativeVersion);
        Assert.Equal(revision, report.NativeRevision);
        Assert.Contains(nativeVersion + " @ " + revision, report.Report());
    }
}
