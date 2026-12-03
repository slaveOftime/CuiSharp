#:property TargetFramework=net10.0
#:property OutputType=WinExe
#:property Nullable=enable
#:property ImplicitUsings=enable
#:property RootNamespace=StartupMatrix
#:property AssemblyName=Startup
#:property PublishAot=true
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property DebugType=none
#:property DebugSymbols=false
#:property AllowedReferenceRelatedFileExtensions=.none
#:property DefineConstants=$(DefineConstants);$(StartupDefine)
#:property CuiSharpStaticLink=true
#:project ../src/CuiSharp/CuiSharp.csproj

// The local row references this checkout. A package row is generated from this file by
// tools/startup-report.cs, which swaps the project for `#:package CuiSharp@<version>` and drops the
// static-link opt-in: the package brings its own build targets.

using System.Threading;
using CuiSharp;

// The app tools/startup-report.cs measures. It draws the smallest useful CUI window and raises a
// named event at the start of the second callback: CUI presents the first frame before it begins
// the next one, so the event marks the first frame being handed to the OS rather than the window
// existing.
//
// The measuring tool creates the events and passes their names in the environment. Without them
// the app is an ordinary window, so it can still be run by hand.

string? readyName = Environment.GetEnvironmentVariable("CUISHARP_STARTUP_READY");
string? quitName = Environment.GetEnvironmentVariable("CUISHARP_STARTUP_QUIT");
using EventWaitHandle? ready = readyName is null
    ? null
    : new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
using EventWaitHandle? quit = quitName is null
    ? null
    : new EventWaitHandle(false, EventResetMode.ManualReset, quitName);

CuiWindow? window = null;
int frames = 0;

return CuiApp.Run(new CuiAppOptions
{
    Title = "Startup",
    Width = 480,
    Height = 320,
    Theme = Theme.Dark,
    Continuous = true,
    // Pin the software path, as samples/file.cs does: with Auto, CUI probes OpenGL first, and that
    // machine-dependent probe costs more than either presentation path and hides the difference
    // this instrument exists to show.
    Renderer = Renderer.Software,
    // Software frames are paced at the display rate either way; asking for 120 Hz keeps the wait
    // after the first present short and the same on every row.
    NoVsync = true,
    WindowCreated = created => window = created,
#if STARTUP_COMPOSED
    RuntimeBackdropSwitching = true,
#endif
}, ui =>
{
    if (frames++ == 1 && ready is not null && quit is not null)
    {
        ready.Set();
        quit.WaitOne(TimeSpan.FromSeconds(30));
        window?.RequestClose();
    }

    using (ui.Column(new Box { Pad = 24, Gap = 12 }))
    {
        ui.Heading("Startup", 1);
        ui.Text("First frame");
    }
});
