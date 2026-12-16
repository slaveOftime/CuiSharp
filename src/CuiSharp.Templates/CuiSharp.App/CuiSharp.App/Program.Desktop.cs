using CuiSharp;
using CuiSharp.Hosting;

namespace CuiSharp.App;

internal static partial class Program
{
    public static int Main(string[] args)
    {
        // `--check` reports the active renderer, backend, display, and native ABI floor without opening a window.
        if (args.Contains("--check"))
        {
            Console.WriteLine(CuiDiagnostics.Report());
            return 0;
        }

        CuiApplicationBuilder builder = CuiApplication.CreateBuilder(args);
        PageGraph.AddServices(builder.Services);
        builder.Window = new()
        {
            Title = Title,
            Width = 980,
            Height = 780,
            MinWidth = 560,
            MinHeight = 480,
            Accent = DefaultAccent,
            Theme = DefaultTheme,
            WindowCreated = static window => Console.WriteLine(CuiDiagnostics.Report(window)),
            // `dotnet cui tree -p CuiSharp.App` builds and runs a fresh headless app for each invocation;
            // `dotnet cui session -p CuiSharp.App --script todo.steps.txt` keeps the Todo flow in one app.
            // `dotnet cui tree -a` instead drives the existing window, preserving its state between commands.
            // LiveAttach enables that listener; it does not open another window.
            LiveAttach = true,
        };

        using CuiApplication app = builder.Build();
        return app.Run<App>();
    }
}
