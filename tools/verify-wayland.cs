#:property TargetFramework=net10.0
#:property PublishAot=false

using System.Diagnostics;

if (!OperatingSystem.IsLinux())
{
    throw new PlatformNotSupportedException("A Linux Wayland compositor is required.");
}

string runtime = Path.Combine(Path.GetTempPath(), "cui-wayland-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(runtime);
File.SetUnixFileMode(runtime, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
string evidence = Path.GetFullPath("artifacts/wayland");
Directory.CreateDirectory(evidence);
ProcessStartInfo compositor = new("weston")
{
    UseShellExecute = false,
    RedirectStandardOutput = true,
    RedirectStandardError = true,
};
foreach (string value in new[] { "--backend=headless-backend.so", "--use-pixman", "--socket=cui-test", "--idle-time=0", "--width=1280", "--height=800" })
{
    compositor.ArgumentList.Add(value);
}

compositor.Environment["XDG_RUNTIME_DIR"] = runtime;
using Process weston = Process.Start(compositor)!;
Task<string> stdout = weston.StandardOutput.ReadToEndAsync(), stderr = weston.StandardError.ReadToEndAsync();
try
{
    Stopwatch wait = Stopwatch.StartNew();
    while (!File.Exists(Path.Combine(runtime, "cui-test")))
    {
        if (weston.HasExited)
        {
            throw new InvalidOperationException("Weston exited before creating its socket.");
        }

        if (wait.Elapsed > TimeSpan.FromSeconds(30))
        {
            throw new TimeoutException("Weston did not create a Wayland socket.");
        }

        Thread.Sleep(50);
    }
    ProcessStartInfo test = new("dotnet") { UseShellExecute = false };
    foreach (string value in new[]
    {
        "test", "src/CuiSharp.Tests/CuiSharp.Tests.csproj", "-c", "Release", "--no-build",
        "--filter", "FullyQualifiedName~TheWaylandFixture|FullyQualifiedName~CallbackFailuresLeaveNoNativeWindow|FullyQualifiedName~AnAcceptedCloseDoesNotPresent|FullyQualifiedName~AnEndedManualLoopCannotCapture|FullyQualifiedName~AStateDisposerCannotDestroyTheSameNativeApp|FullyQualifiedName~ALongIntervalWorkerCompletion|FullyQualifiedName~AReloadNotificationWakes|FullyQualifiedName~TerminalLifetimeTests|FullyQualifiedName~SensitiveValueTests",
        "--blame-crash", "--blame-hang-timeout", "2m", "--logger", "trx;LogFileName=wayland.trx", "--results-directory", evidence,
    })
    {
        test.ArgumentList.Add(value);
    }

    test.Environment["XDG_RUNTIME_DIR"] = runtime;
    test.Environment["WAYLAND_DISPLAY"] = "cui-test";
    test.Environment.Remove("DISPLAY");
    test.Environment["CUISHARP_WINDOW_TESTS"] = "1";
    test.Environment["CUISHARP_TEST_BACKEND"] = "wayland";
    using Process process = Process.Start(test)!;
    if (!process.WaitForExit(300000))
    {
        process.Kill(entireProcessTree: true);
        throw new TimeoutException("Wayland tests exceeded five minutes.");
    }
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException("Wayland test failure: " + process.ExitCode);
    }

    Console.WriteLine("wayland-execution-ok");
}
finally
{
    if (!weston.HasExited)
    {
        weston.Kill(entireProcessTree: true);
    }

    weston.WaitForExit();
    File.WriteAllText(Path.Combine(evidence, "weston.log"), stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
    Directory.Delete(runtime, recursive: true);
}
