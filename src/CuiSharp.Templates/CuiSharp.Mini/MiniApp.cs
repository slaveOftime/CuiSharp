#:sdk CuiSharp@__CUISHARP_VERSION__

// One file, one window, desktop or browser. Needs the .NET 10 SDK.
//   dotnet run MiniApp.cs
//   dotnet publish MiniApp.cs -c Release -p:DebugType=none -o .
//
// That publish leaves one executable with no separate symbols or .NET runtime dependency.
// Keep debug symbols in development builds so `dotnet watch run MiniApp.cs` can hot reload.
// It compiles the two driving channels out to save space: add -p:CuiSharpHeadless=true and
// -p:CuiSharpLive=true when a tool has to drive that executable.
//
// Browser targets use the same file and switch before the build starts:
//   dotnet run MiniApp.cs -p:CuiTarget=netwasm
//   dotnet publish MiniApp.cs -c Release -p:CuiTarget=netwasm -o publish-netwasm
//   dotnet run MiniApp.cs -p:CuiTarget=wasm
//   dotnet publish MiniApp.cs -c Release -p:CuiTarget=wasm -o publish-wasm
//
// Install `dotnet cui` once (dotnet tool install -g CuiSharp.Tools), then drive this app with no
// window of your own — the tool builds it, runs it headless and prints the frame:
//   dotnet cui tree -p MiniApp.cs
//   dotnet cui docs
//
// Create steps.txt with these two lines:
//   click Increment
//   waittext 10 Clicked 1 times
// Run both steps in the same app:
//   dotnet cui session -p MiniApp.cs --script steps.txt
// The click starts a 2-second delay: the button shows a spinner and is disabled, and the count
// stays at 0. When the delay ends, the count reaches 1 and the button is enabled again.
//
// One command is one process, starting at frame 1; a session keeps its lines in one process, so
// state carries from one to the next. `-a` drives the window you are watching instead, left open —
// `dotnet cui quit -a` closes it — which is what LiveAttach below allows. Headless needs no code:
// `CUISHARP_HEADLESS=1 dotnet run MiniApp.cs`, or `-- --headless`.
//
// Replace MiniApp.ico to change the executable and the window icon.
#:property OutputType=WinExe
#:property ApplicationIcon=MiniApp.ico
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true

//-:cnd:noEmit
#if CUISHARP_BROWSER
using System.Runtime.CompilerServices;
using CuiSharp.Browser;
#endif
//+:cnd:noEmit
using CuiSharp;
using CuiSharp.Hosting;

internal static class MiniApp
{
    private const string Title = "MiniApp";

    private static int clicks;

    // Wait without blocking Draw, then update the local counter on the UI thread.
    internal static readonly Mutation Increment = new(
        static token => Task.Delay(TimeSpan.FromSeconds(2), token),
        onSuccess: static () => clicks++);

//-:cnd:noEmit
#if CUISHARP_BROWSER
    // .NET WebAssembly needs a Main entry point; NetWasm loads this file as a page module and
    // starts from the module initializer below.
    public static int Main(string[] args) => 0;

#pragma warning disable CA2255 // Module initializers are how a JsModule registers its app factory.
    [ModuleInitializer]
    internal static void ConfigureBrowser()
    {
        CuiBrowserHost.Configure(
            Draw,
            Increment.Dispose,
            new() { Title = Title });
    }
#pragma warning restore CA2255
#else
    public static int Main(string[] args)
    {
        CuiAppOptions options = new()
        {
            Title = Title,
            Width = 480,
            Height = 320,
            FollowSystemTheme = true,
            CustomTitleBar = true,
            Backdrop = Backdrop.Blur,
            // Lets `dotnet cui -a` drive this window while you look at it. File-based apps run in
            // Release too; published apps still omit the listener unless CuiSharpLive=true.
            LiveAttach = true,
            Renderer = Renderer.Auto,
        };

        using Mutation increment = Increment;
        return CuiApp.Run(options, Draw);
    }
#endif
//+:cnd:noEmit

    internal static void Draw(Ui ui)
    {
        using (ui.Column(new() { Gap = 12, Height = Size.Fill, Bg = ui.IsWindowFocused ? Color.Transparent : Color.Background }))
        {
            using (ui.Row(new() { Align = Align.Start }))
            {
                using (ui.TitleBarDragRegion(new() { Width = Size.Fill, Pad = 24 }))
                {
                    ui.Heading(Title, 1);
                }
                ui.TitleBarButton(WindowButton.Close);
            }
            using (ui.Column(new() { Gap = 12, Pad = 24 }))
            {
                if (ui.Button("Toggle theme"))
                {
                    ui.ToggleTheme();
                }
                using (ui.Row(new() { Align = Align.Center, Gap = 12 }))
                {
                    if (ui.Button("Increment", new()
                    {
                        Icon = Icons.Plus,
                        Variant = ButtonVariant.Primary,
                        Loading = Increment.IsRunning,
                        Disabled = Increment.IsRunning
                    }))
                    {
                        Increment.Run();
                    }
                    if (Increment.IsRunning && ui.Button("Cancel", new()
                    {
                        Icon = Icons.X,
                        Variant = ButtonVariant.Ghost
                    }))
                    {
                        Increment.Cancel();
                    }
                    ui.Text($"Clicked {clicks} times");
                }
            }
        }
    }
}
