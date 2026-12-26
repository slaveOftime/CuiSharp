using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace CuiSharp.Tests;

public sealed class NativePackagingTests
{
    [Theory]
    [InlineData("win-x64", "cui.lib", "user32.lib")]
    [InlineData("win-arm64", "cui.lib", "user32.lib")]
    [InlineData("linux-x64", "libcui.a", "-lX11")]
    [InlineData("linux-arm64", "libcui.a", "-lX11")]
    [InlineData("osx-arm64", "libcui.a", "-framework Cocoa")]
    public async Task AnAotConsumerSelectsOnlyItsOwnArchiveAndBackend(string rid, string archive, string linkerArg)
    {
        using NativeFixture fixture = new();
        string project = fixture.Consumer();
        (int Exit, string Output) result = await RunAsync("msbuild", project, $"-p:RuntimeIdentifier={rid}", "-p:PublishAot=true",
            "-getItem:NativeLibrary,LinkerArg,DirectPInvoke");
        Assert.Equal(0, result.Exit);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement items = json.RootElement.GetProperty("Items");
        JsonElement[] libraries = items.GetProperty("NativeLibrary").EnumerateArray().ToArray();
        Assert.Single(libraries);
        Assert.Equal(Path.GetFullPath(Path.Combine(fixture.Root, "runtimes", rid, "native", archive)),
            libraries[0].GetProperty("FullPath").GetString());
        Assert.Contains(items.GetProperty("LinkerArg").EnumerateArray(),
            item => item.GetProperty("Identity").GetString() == linkerArg);
        Assert.Equal("cui", Assert.Single(items.GetProperty("DirectPInvoke").EnumerateArray()).GetProperty("Identity").GetString());
    }

    [Theory]
    [InlineData("win-arm64")]
    [InlineData("linux-arm64")]
    public async Task AConsumerWithoutAnExplicitRidUsesTheSdkArchitecture(string rid)
    {
        using NativeFixture fixture = new();
        (int Exit, string Output) result = await RunAsync("msbuild", fixture.Consumer(), $"-p:NETCoreSdkRuntimeIdentifier={rid}",
            "-p:PublishAot=true", "-getProperty:_CuiSharpRid");
        Assert.Equal(0, result.Exit);
        Assert.Equal(rid, result.Output.Trim());
    }

    [Theory]
    [InlineData("linux")]
    [InlineData("win")]
    [InlineData("linux-musl-arm64")]
    [InlineData("win-arm64x")]
    public async Task APrefixOrAnUnsupportedRidFailsBeforeLinking(string rid)
    {
        using NativeFixture fixture = new();
        (int Exit, string Output) result = await RunAsync("msbuild", fixture.Consumer(), $"-p:RuntimeIdentifier={rid}",
            "-p:PublishAot=true", "-t:CuiSharpRequireStaticArchive");
        Assert.NotEqual(0, result.Exit);
        Assert.Contains("carries no native library", result.Output, StringComparison.Ordinal);
        Assert.Contains(rid, result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("win-arm64", "cui.lib")]
    [InlineData("linux-arm64", "libcui.a")]
    public async Task AMissingArmArchiveDoesNotFallBackToTheX64Archive(string rid, string archive)
    {
        using NativeFixture fixture = new();
        string project = fixture.Consumer();
        File.Delete(Path.Combine(fixture.Root, "runtimes", rid, "native", archive));
        (int Exit, string Output) result = await RunAsync("msbuild", project, $"-p:RuntimeIdentifier={rid}", "-p:PublishAot=true",
            "-t:CuiSharpRequireStaticArchive");
        Assert.NotEqual(0, result.Exit);
        Assert.Contains("has no static archive", result.Output, StringComparison.Ordinal);
        Assert.Contains(rid, result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("win-arm64")]
    [InlineData("linux-arm64")]
    public async Task AFlatArmBuildIsNotPackagedAsX64(string rid)
    {
        using NativeFixture fixture = new();
        string native = Path.Combine(fixture.Root, "flat");
        Directory.CreateDirectory(native);
        foreach (string file in NativeFixture.Files(rid))
        {
            File.WriteAllText(Path.Combine(native, file), rid + file);
        }

        string package = await fixture.PackAsync($"-p:CuiNativeDir={native}{Path.DirectorySeparatorChar}", $"-p:CuiNativeRid={rid}");
        using ZipArchive zip = ZipFile.OpenRead(package);
        ZipArchiveEntry[] packaged = zip.Entries.Where(e => e.FullName.StartsWith("runtimes/", StringComparison.Ordinal) &&
            e.FullName.Contains("/native/", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, packaged.Length);
        Assert.All(packaged, e => Assert.StartsWith($"runtimes/{rid}/native/", e.FullName, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("win-arm64", "win-x64")]
    [InlineData("linux-arm64", "linux-x64")]
    public async Task ABuildStampPreventsRelabelingAnArmArchiveAsX64(string builtRid, string packagedRid)
    {
        using NativeFixture fixture = new();
        string native = Path.Combine(fixture.Root, "flat");
        Directory.CreateDirectory(native);
        foreach (string file in NativeFixture.Files(builtRid))
        {
            File.WriteAllText(Path.Combine(native, file), builtRid + file);
        }

        File.WriteAllText(Path.Combine(native, "native-provenance.txt"), "rid=" + builtRid);
        (int Exit, string Output) result = await RunAsync("pack", Path.Combine(TestPaths.RepositoryRoot, "src", "CuiSharp", "CuiSharp.csproj"),
            "-c", "Release", "--no-build", "-o", fixture.Root, "-p:IncludeSymbols=false",
            $"-p:CuiNativeDir={native}{Path.DirectorySeparatorChar}", $"-p:CuiNativeRid={packagedRid}");
        Assert.NotEqual(0, result.Exit);
        Assert.Contains($"declares rid={builtRid}, but would be packaged as {packagedRid}", result.Output, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.nupkg"));
    }

    [Theory]
    [InlineData("win-x64", null, "false", "false", "true")]
    [InlineData(null, null, "true", "true", "")]
    // A published app that a tool should drive asks for the channel back, and the size profile is
    // not what provides it: the two switches answer separately.
    [InlineData("win-x64", "-p:CuiSharpHeadless=true", "true", "false", "true")]
    [InlineData("win-x64", "-p:CuiSharpLive=true", "false", "true", "true")]
    [InlineData(null, "-p:CuiSharpLive=false", "true", "false", "")]
    public async Task TheSizeProfileAppliesToASelfContainedPublishAndToNothingElse(
        string? rid, string? overrides, string headless, string live, string profile)
    {
        using NativeFixture fixture = new();
        List<string> arguments = new()
        { "msbuild", fixture.Consumer(), "-p:PublishAot=true" };
        if (rid is not null)
        {
            arguments.Add($"-p:RuntimeIdentifier={rid}");
        }

        if (overrides is not null)
        {
            arguments.Add(overrides);
        }

        arguments.AddRange(["-getProperty:CuiSharpHeadless", "-getProperty:CuiSharpLive", "-getProperty:CuiSharpSizeProfile",
            "-getItem:RuntimeHostConfigurationOption"]);
        (int Exit, string Output) result = await RunAsync([.. arguments]);
        Assert.Equal(0, result.Exit);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement properties = json.RootElement.GetProperty("Properties");
        Assert.Equal(headless, properties.GetProperty("CuiSharpHeadless").GetString());
        Assert.Equal(live, properties.GetProperty("CuiSharpLive").GetString());
        Assert.Equal(profile, properties.GetProperty("CuiSharpSizeProfile").GetString());

        // The property is only worth anything if it reaches the trimmer as a feature switch: a
        // build that set it and then never wrote the switch would look identical from here.
        JsonElement[] switches = json.RootElement.GetProperty("Items")
            .GetProperty("RuntimeHostConfigurationOption").EnumerateArray().ToArray();
        foreach ((string? name, string? value) in new[] { ("CuiSharp.Headless", headless), ("CuiSharp.Live", live) })
        {
            JsonElement item = Assert.Single(switches, item => item.GetProperty("Identity").GetString() == name);
            Assert.Equal(value, item.GetProperty("Value").GetString());
            Assert.Equal("true", item.GetProperty("Trim").GetString());
        }
    }

    /// <summary>
    /// The framework switches the profile owns are only set while it is on, so an app that turns it
    /// off gets the object a plain AOT publish would have had. Left empty, the SDK's own default
    /// applies — which is the point: the package stays out of a decision it was told to leave alone.
    /// </summary>
    [Fact]
    public async Task TurningTheProfileOffLeavesTheFrameworkSwitchesToTheSdk()
    {
        using NativeFixture fixture = new();
        (int Exit, string Output) result = await RunAsync("msbuild", fixture.Consumer(), "-p:PublishAot=true",
            "-p:RuntimeIdentifier=win-x64", "-p:CuiSharpSizeProfile=false",
            "-getProperty:StackTraceSupport", "-getProperty:UseSystemResourceKeys",
            "-getProperty:EventSourceSupport", "-getProperty:CuiSharpHeadless", "-getProperty:CuiSharpLive");
        Assert.Equal(0, result.Exit);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement properties = json.RootElement.GetProperty("Properties");
        Assert.Empty(properties.GetProperty("StackTraceSupport").GetString()!);
        Assert.Empty(properties.GetProperty("UseSystemResourceKeys").GetString()!);
        Assert.Empty(properties.GetProperty("EventSourceSupport").GetString()!);

        // The channel is not part of the diagnostic set: turning telemetry back on must not quietly
        // put the IO stack back into every binary.
        Assert.Equal("false", properties.GetProperty("CuiSharpHeadless").GetString());
        Assert.Equal("false", properties.GetProperty("CuiSharpLive").GetString());
    }

    /// <summary>
    /// CuiSharpVerboseErrors is the app saying it would rather read <c>Argument out of range</c>
    /// than <c>Arg_ResourceKey</c>, and see where it came from. It keeps those two and nothing else.
    /// </summary>
    [Fact]
    public async Task AVerboseAppKeepsItsExceptionMessages()
    {
        using NativeFixture fixture = new();
        (int Exit, string Output) result = await RunAsync("msbuild", fixture.Consumer(), "-p:PublishAot=true",
            "-p:RuntimeIdentifier=win-x64", "-p:CuiSharpVerboseErrors=true",
            "-getProperty:StackTraceSupport", "-getProperty:UseSystemResourceKeys",
            "-getProperty:EventSourceSupport");
        Assert.Equal(0, result.Exit);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement properties = json.RootElement.GetProperty("Properties");
        Assert.Empty(properties.GetProperty("StackTraceSupport").GetString()!);
        Assert.Empty(properties.GetProperty("UseSystemResourceKeys").GetString()!);
        Assert.Equal("false", properties.GetProperty("EventSourceSupport").GetString());
    }

    [Fact]
    public async Task AReleasePackageKeepsFiveDifferentArchivesInTheirOwnRids()
    {
        using NativeFixture fixture = new();
        fixture.Consumer();
        string Dir(string rid) => Path.Combine(fixture.Root, "runtimes", rid, "native") + Path.DirectorySeparatorChar;
        string package = await fixture.PackAsync(
            $"-p:CuiNativeWinDir={Dir("win-x64")}", $"-p:CuiNativeWinArm64Dir={Dir("win-arm64")}",
            $"-p:CuiNativeLinuxDir={Dir("linux-x64")}", $"-p:CuiNativeLinuxArm64Dir={Dir("linux-arm64")}",
            $"-p:CuiNativeOsxDir={Dir("osx-arm64")}");
        using ZipArchive zip = ZipFile.OpenRead(package);
        foreach (string rid in CuiNative.RidList)
        {
            foreach (string file in NativeFixture.Files(rid))
            {
                ZipArchiveEntry? entry = zip.GetEntry($"runtimes/{rid}/native/{file}");
                Assert.NotNull(entry);
                using StreamReader reader = new(entry.Open());
                Assert.Equal(rid + file, await reader.ReadToEndAsync());
            }
        }

        using StreamReader provenance = new(zip.GetEntry("runtimes/native-provenance.txt")!.Open());
        string recorded = await provenance.ReadToEndAsync();
        foreach (string rid in CuiNative.RidList)
        {
            Assert.Contains($"{rid} compiler=fixture-{rid}", recorded, StringComparison.Ordinal);
            foreach (string file in NativeFixture.Files(rid))
            {
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rid + file)));
                Assert.Contains($"{rid} {file} {hash}", recorded, StringComparison.OrdinalIgnoreCase);
            }
        }
        ZipArchiveEntry? fixes = zip.GetEntry("analyzers/dotnet/cs/CuiSharp.CodeFixes.dll");
        Assert.NotNull(fixes);
        // Identity, not bytes: the package is packed in Release whatever configuration the test ran
        // in, so comparing it with the loaded assembly would only compare build configurations.
        Assert.Equal("CuiSharp.CodeFixes", await PackedAssemblyName(zip, "analyzers/dotnet/cs/CuiSharp.CodeFixes.dll"));
        Assert.Equal("CuiSharp.Analyzers", await PackedAssemblyName(zip, "analyzers/dotnet/cs/CuiSharp.Analyzers.dll"));
        using StreamReader manifest = new(Assert.Single(zip.Entries, e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open());
        Assert.DoesNotContain("<dependency id=\"CuiSharp.CodeFixes\"", await manifest.ReadToEndAsync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A Wayland app links the client libraries and not Xlib. The archive and the linker arguments
    /// are one decision, so they are read back together: an app that got the Wayland archive and
    /// Xlib's flags would fail deep inside the linker, which is the failure this switch exists to
    /// avoid.
    /// </summary>
    [Theory]
    [InlineData("linux-x64")]
    [InlineData("linux-arm64")]
    public async Task AnAotConsumerThatAsksForWaylandLinksTheWaylandArchiveAndItsLibraries(string rid)
    {
        using NativeFixture fixture = new();
        (int Exit, string Output) result = await RunAsync("msbuild", fixture.Consumer(), $"-p:RuntimeIdentifier={rid}",
            "-p:PublishAot=true", "-p:CuiSharpBackend=wayland", "-getItem:NativeLibrary,LinkerArg");
        Assert.Equal(0, result.Exit);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement items = json.RootElement.GetProperty("Items");
        Assert.Equal(Path.GetFullPath(Path.Combine(fixture.Root, "native", rid, "wayland", "libcui.a")),
            Assert.Single(items.GetProperty("NativeLibrary").EnumerateArray()).GetProperty("FullPath").GetString());
        string[] linkerArgs = items.GetProperty("LinkerArg").EnumerateArray()
            .Select(item => item.GetProperty("Identity").GetString()!).ToArray();
        Assert.Contains("-lwayland-client", linkerArgs);
        Assert.Contains("-lwayland-egl", linkerArgs);
        Assert.Contains("-lwayland-cursor", linkerArgs);
        Assert.Contains("-lxkbcommon", linkerArgs);
        Assert.DoesNotContain("-lX11", linkerArgs);
    }

    /// <summary>
    /// A cross-platform project says `wayland` once and builds everywhere: the property names a Linux
    /// window backend, so a build that is not producing for Linux ignores it instead of failing. A
    /// publish that names a non-Linux RID asked for something impossible, and says so.
    /// </summary>
    [Fact]
    public async Task WaylandIsIgnoredByANonLinuxBuildAndRejectedByANonLinuxRid()
    {
        using NativeFixture fixture = new();
        string project = fixture.Consumer();

        (int Exit, string Output) ignored = await RunAsync("msbuild", project, "-p:CuiSharpBackend=wayland",
            "-p:NETCoreSdkRuntimeIdentifier=win-x64", "-getProperty:_CuiSharpWantsWayland,_CuiSharpThisBuildIsWayland");
        Assert.Equal(0, ignored.Exit);
        using JsonDocument json = JsonDocument.Parse(ignored.Output);
        JsonElement properties = json.RootElement.GetProperty("Properties");
        Assert.Equal("true", properties.GetProperty("_CuiSharpWantsWayland").GetString());
        Assert.Empty(properties.GetProperty("_CuiSharpThisBuildIsWayland").GetString()!);

        (int Exit, string Output) rejected = await RunAsync("msbuild", project, "-p:CuiSharpBackend=wayland",
            "-p:RuntimeIdentifier=win-x64", "-p:PublishAot=true", "-t:CuiSharpCheckWindowBackend");
        Assert.NotEqual(0, rejected.Exit);
        Assert.Contains("linux-x64 and linux-arm64 only", rejected.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// The name is read, not assumed: " Wayland " is the same answer as "wayland", and a backend the
    /// package does not carry is refused before a build starts rather than silently leaving X11 in
    /// the output.
    /// </summary>
    [Theory]
    [InlineData("musl", false)]
    [InlineData(" Wayland ", true)]
    [InlineData("X11", true)]
    public async Task TheBackendNameIsReadAndAnUnknownOneIsRejected(string backend, bool accepted)
    {
        using NativeFixture fixture = new();
        (int Exit, string Output) = await RunAsync("msbuild", fixture.Consumer(), $"-p:CuiSharpBackend={backend}",
            "-t:CuiSharpCheckWindowBackend");
        if (accepted)
        {
            Assert.Equal(0, Exit);
        }
        else
        {
            Assert.NotEqual(0, Exit);
            Assert.Contains($"CuiSharpBackend is \"{backend.Trim()}\"", Output, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The package carries the second Linux pair, and the X11 one stays where NuGet looks for it: an
    /// app that says nothing must keep the library it always got.
    /// </summary>
    [Fact]
    public async Task TheWaylandPairTravelsBesideTheX11OneAndLeavesTheRuntimeAssetAlone()
    {
        using NativeFixture fixture = new();
        fixture.Consumer();
        string dir = Path.Combine(fixture.Root, "flat") + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(dir);
        foreach (string file in NativeFixture.Files("linux-x64").Concat(NativeFixture.WaylandFiles()))
        {
            File.WriteAllText(Path.Combine(dir, file), "linux-x64 " + file);
        }

        File.WriteAllText(Path.Combine(dir, "native-provenance.txt"), "rid=linux-x64");
        string package = await fixture.PackAsync($"-p:CuiNativeLinuxDir={dir}", "-p:CuiNativeRid=linux-x64");
        using ZipArchive zip = ZipFile.OpenRead(package);
        foreach (string file in NativeFixture.Files("linux-x64"))
        {
            Assert.NotNull(zip.GetEntry($"runtimes/linux-x64/native/{file}"));
        }

        // Packed under the library's own name: the file that will replace the X11 asset is called
        // what [DllImport("cui")] makes the loader ask for.
        foreach (string file in new[] { "libcui.so", "libcui.a" })
        {
            using StreamReader wayland = new(Assert.Single(zip.Entries, e => e.FullName == $"native/linux-x64/wayland/{file}").Open());
            Assert.Equal("linux-x64 libcui-wayland" + Path.GetExtension(file), await wayland.ReadToEndAsync());
        }

        using StreamReader provenance = new(zip.GetEntry("runtimes/native-provenance.txt")!.Open());
        string recorded = await provenance.ReadToEndAsync();
        Assert.Contains("linux-x64 wayland/libcui.so ", recorded, StringComparison.Ordinal);
        Assert.Contains("linux-x64 wayland/libcui.a ", recorded, StringComparison.Ordinal);
    }

    /// <summary>
    /// A ProjectReference consumer runs the pair its switch names, under the name it loads — the
    /// package is not the only way to consume this project, and the two must not disagree.
    /// </summary>
    [Theory]
    [InlineData("", "libcui.so")]
    [InlineData("wayland", "libcui-wayland.so")]
    public async Task AProjectReferenceConsumerRunsThePairItsSwitchNames(string backend, string copied)
    {
        using NativeFixture fixture = new();
        fixture.Consumer();
        // Both pairs in one directory, the way the native build writes them into native/.
        string pair = Path.Combine(fixture.Root, "pair");
        Directory.CreateDirectory(pair);
        foreach (string file in NativeFixture.Files("linux-x64").Concat(NativeFixture.WaylandFiles()))
        {
            File.WriteAllText(Path.Combine(pair, file), file);
        }

        List<string> arguments = new()
        {
            "msbuild", Path.Combine(TestPaths.RepositoryRoot, "src", "CuiSharp", "CuiSharp.csproj"),
            "-p:TargetFramework=net10.0", $"-p:CuiNativeLinuxDir={pair}{Path.DirectorySeparatorChar}",
            "-p:CuiNativeRid=linux-x64", "-getItem:None",
        };
        if (backend != "")
        {
            arguments.Add($"-p:CuiSharpBackend={backend}");
        }

        (int Exit, string Output) result = await RunAsync([.. arguments]);
        Assert.Equal(0, result.Exit);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement[] copiedItems = json.RootElement.GetProperty("Items").GetProperty("None").EnumerateArray()
            .Where(item => item.GetProperty("Identity").GetString()!.EndsWith(copied, StringComparison.Ordinal) &&
                           item.TryGetProperty("CopyToOutputDirectory", out _))
            .ToArray();
        JsonElement item = Assert.Single(copiedItems);
        // The name the app loads stays libcui: which pair it is is the only thing that changed.
        Assert.Equal("libcui.so", item.GetProperty("Link").GetString());
    }

    /// <summary>
    /// A portable app loads each RID's asset from <c>runtimes/&lt;rid&gt;/native/</c> and a build for
    /// one RID loads the copy beside the executable, so asking for Wayland has to replace the library
    /// in two different places. Both are checked against a package built here, because the item that
    /// carries the answer is the SDK's, not this repository's.
    /// </summary>
    [Fact]
    public async Task WaylandReplacesTheX11LibraryWhereverTheAppLoadsIt()
    {
        using NativeFixture fixture = new();
        string feed = fixture.FakePackageFeed();
        string app = fixture.ConsumerApp(feed);
        // No apphost: it is a RID-specific package, and this test is about the native library, so
        // it runs from a feed that holds nothing else.
        string[] backend = ["-c", "Release", "-p:UseAppHost=false", "-p:CuiSharpBackend=wayland"];

        (int Exit, string Output) build = await RunAsync(["build", app, .. backend, "-p:NETCoreSdkRuntimeIdentifier=linux-x64"]);
        Assert.True(build.Exit == 0, build.Output);
        Assert.Equal("wayland", await File.ReadAllTextAsync(
            Path.Combine(fixture.Root, "app", "bin", "Release", "net10.0", "runtimes", "linux-x64", "native", "libcui.so")));

        string portable = Path.Combine(fixture.Root, "pub-portable");
        (int Exit, string Output) published = await RunAsync(["publish", app, .. backend, "-o", portable]);
        Assert.True(published.Exit == 0, published.Output);
        Assert.Equal("wayland", await File.ReadAllTextAsync(Path.Combine(portable, "runtimes", "linux-x64", "native", "libcui.so")));
        Assert.Equal("wayland", await File.ReadAllTextAsync(Path.Combine(portable, "runtimes", "linux-arm64", "native", "libcui.so")));

        // The app finds the library through deps.json, which names the path the Wayland file now
        // occupies: a swap that moved the file would leave the app unable to load it.
        using JsonDocument deps = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(portable, "app.deps.json")));
        Assert.Contains("runtimes/linux-x64/native/libcui.so", deps.RootElement.ToString(), StringComparison.Ordinal);

        string oneRid = Path.Combine(fixture.Root, "pub-rid");
        (int Exit, string Output) linked = await RunAsync(["publish", app, .. backend, "-r", "linux-x64", "-o", oneRid]);
        Assert.True(linked.Exit == 0, linked.Output);
        Assert.Equal("wayland", await File.ReadAllTextAsync(Path.Combine(oneRid, "libcui.so")));
        Assert.False(File.Exists(Path.Combine(oneRid, "runtimes")), "a one-RID publish flattens its native assets");
    }

    private static async Task<string> PackedAssemblyName(ZipArchive zip, string path)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cui-packed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, Path.GetFileName(path));
            using (Stream entry = Assert.Single(zip.Entries, e => e.FullName == path).Open())
            using (FileStream copy = File.Create(file))
            {
                await entry.CopyToAsync(copy);
            }

            return AssemblyName.GetAssemblyName(file).Name!;
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static async Task<(int Exit, string Output)> RunAsync(params string[] arguments)
    {
        ProcessStartInfo info = new("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        // MSBuild's node reuse leaves worker processes running after the build
        // exits, and they inherit the redirected pipes: ReadToEnd would wait on
        // handles that never close — fifteen idle minutes, or forever. Reuse off,
        // and every read bounded, so a wedge fails instead of parking a release.
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(info)!;
        using CancellationTokenSource done = new(TimeSpan.FromSeconds(90));
        Task<string> stdout = ReadAsync(process.StandardOutput, done.Token);
        Task<string> stderr = ReadAsync(process.StandardError, done.Token);
        try
        { await process.WaitForExitAsync(done.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
        // The process is gone; its pipes may not be. Ten seconds is enough for
        // the children that die with their parent — partial output still asserts,
        // and a stuck read names itself here instead of hanging the run.
        using CancellationTokenSource drain = new(TimeSpan.FromSeconds(10));
        return (process.HasExited ? process.ExitCode : -1,
            await stdout.WaitAsync(drain.Token) + await stderr.WaitAsync(drain.Token));
    }

    // Partial output is the point: a cancelled read keeps what arrived.
    private static async Task<string> ReadAsync(StreamReader reader, CancellationToken token)
    {
        StringBuilder text = new();
        char[] buffer = new char[4096];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer, token)) > 0)
            {
                text.Append(buffer, 0, read);
            }
        }
        catch (OperationCanceledException) { }
        return text.ToString();
    }

    private sealed class NativeFixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "cui-native-test-" + Guid.NewGuid().ToString("N"));

        internal static string[] Files(string rid) => rid.StartsWith("win", StringComparison.Ordinal)
            ? ["cui.dll", "cui.lib"] : [rid.StartsWith("osx", StringComparison.Ordinal) ? "libcui.dylib" : "libcui.so", "libcui.a"];

        /// <summary>The second Linux pair, which the package keeps outside runtimes/.</summary>
        internal static string[] WaylandFiles() => ["libcui-wayland.so", "libcui-wayland.a"];

        internal string Consumer()
        {
            string build = Path.Combine(Root, "build");
            Directory.CreateDirectory(build);
            // The whole folder, not one file: the package's build targets import each other, and a
            // fixture that copied only the entry point would test a package nobody can use.
            foreach (string file in Directory.GetFiles(Path.Combine(TestPaths.RepositoryRoot, "src", "CuiSharp", "build")))
            {
                File.Copy(file, Path.Combine(build, Path.GetFileName(file)));
            }

            foreach (string rid in CuiNative.RidList)
            {
                string native = Path.Combine(Root, "runtimes", rid, "native");
                Directory.CreateDirectory(native);
                foreach (string file in Files(rid))
                {
                    File.WriteAllText(Path.Combine(native, file), rid + file);
                }

                File.WriteAllText(Path.Combine(native, "native-provenance.txt"), $"compiler=fixture-{rid}\nrid={rid}");

                // Only Linux has a second window backend; the fixture carries it where the package
                // does, so a consumer asking for it finds a file rather than an error about one.
                if (rid.StartsWith("linux", StringComparison.Ordinal))
                {
                    string wayland = Path.Combine(Root, "native", rid, "wayland");
                    Directory.CreateDirectory(wayland);
                    foreach (string file in Files(rid))
                    {
                        File.WriteAllText(Path.Combine(wayland, file), rid + "wayland-" + file);
                    }
                }
            }
            string project = Path.Combine(Root, "consumer.proj");
            File.WriteAllText(project, "<Project><Import Project=\"build/CuiSharp.targets\" /></Project>");
            return project;
        }

        /// <summary>
        /// A package carrying nothing but the native assets, written here so a test of what a
        /// consumer receives needs no feed and no network. Its libraries say which pair they are.
        /// </summary>
        internal string FakePackageFeed()
        {
            string feed = Path.Combine(Root, "feed");
            Directory.CreateDirectory(feed);
            using (ZipArchive zip = ZipFile.Open(Path.Combine(feed, "CuiSharp.9.9.9.nupkg"), ZipArchiveMode.Create))
            {
                void Write(string path, string content)
                {
                    using StreamWriter writer = new(zip.CreateEntry(path).Open());
                    writer.Write(content);
                }

                Write("CuiSharp.nuspec", """
                    <?xml version="1.0" encoding="utf-8"?>
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata>
                        <id>CuiSharp</id>
                        <version>9.9.9</version>
                        <authors>fixture</authors>
                        <description>native assets only</description>
                      </metadata>
                    </package>
                    """);
                // A package with only runtimes/ is not compatible with any framework on its own.
                Write("lib/net10.0/_._", string.Empty);
                foreach (string rid in CuiNative.RidList)
                {
                    foreach (string file in Files(rid))
                    {
                        Write($"runtimes/{rid}/native/{file}", "x11");
                    }
                }
            }

            return feed;
        }

        /// <summary>An app that consumes that package and imports the shipped targets.</summary>
        internal string ConsumerApp(string feed)
        {
            string app = Path.Combine(Root, "app");
            Directory.CreateDirectory(app);
            File.WriteAllText(Path.Combine(Root, "NuGet.config"), $"""
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="fixture" value="{feed}" />
                    <!-- SDK reference packs are genuine framework inputs, not part of the fake UI package. -->
                    <add key="framework" value="https://api.nuget.org/v3/index.json" />
                  </packageSources>
                </configuration>
                """);
            File.WriteAllText(Path.Combine(app, "app.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net10.0</TargetFramework>
                    <RestorePackagesPath>../packages</RestorePackagesPath>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="CuiSharp" Version="9.9.9" />
                  </ItemGroup>
                  <Import Project="../build/CuiSharp.targets" />
                </Project>
                """);
            File.WriteAllText(Path.Combine(app, "Program.cs"), "System.Console.WriteLine(\"fixture\");");
            Consumer();
            // The Wayland pair lives where the package puts it, beside the X11 assets' parent.
            foreach (string rid in new[] { "linux-x64", "linux-arm64" })
            {
                string wayland = Path.Combine(Root, "native", rid, "wayland");
                Directory.CreateDirectory(wayland);
                foreach (string file in Files(rid))
                {
                    File.WriteAllText(Path.Combine(wayland, file), "wayland");
                }
            }

            return Path.Combine(app, "app.csproj");
        }

        internal async Task<string> PackAsync(params string[] nativeArguments)
        {
            Directory.CreateDirectory(Root);
            (int Exit, string Output) result = await RunAsync(["pack", Path.Combine(TestPaths.RepositoryRoot, "src", "CuiSharp", "CuiSharp.csproj"),
                "-c", "Release", "--no-build", "-o", Root, "-p:IncludeSymbols=false", .. nativeArguments]);
            Assert.True(result.Exit == 0, result.Output);
            return Assert.Single(Directory.GetFiles(Root, "*.nupkg"));
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
