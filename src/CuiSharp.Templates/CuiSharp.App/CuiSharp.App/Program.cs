using CuiSharp;
using CuiSharp.App;
using CuiSharp.App.Pages;
using CuiSharp.App.Services;
using CuiSharp.Hosting;
using Microsoft.Extensions.DependencyInjection;

// `--check` reports the active renderer, backend, display, and native ABI floor without opening a window.
if (args.Contains("--check"))
{
    Console.WriteLine(CuiDiagnostics.Report());
    return 0;
}

CuiApplicationBuilder builder = CuiApplication.CreateBuilder(args);

builder.Services.AddSingleton<TodoService>();
builder.Services.AddSingleton<TodoPage>();
#if (!NoMarkets)
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PriceFeed>();
builder.Services.AddSingleton<MarketFeed>();
builder.Services.AddSingleton<MarketsPage>();
#endif
builder.Services.AddSingleton<App>(services => new App([
    (TodoPage.PageTitle, () => services.GetRequiredService<TodoPage>()),
#if (!NoMarkets)
    (MarketsPage.PageTitle, () => services.GetRequiredService<MarketsPage>()),
#endif
]));

builder.Window.Title = "CuiSharp.App";
builder.Window.Width = 980;
builder.Window.Height = 780;
builder.Window.MinWidth = 560;
builder.Window.MinHeight = 480;
builder.Window.Accent = Accent.Violet;
builder.Window.Theme = Theme.Light;
builder.Window.WindowCreated = window => Console.WriteLine(CuiDiagnostics.Report(window));

// `dotnet cui tree -p CuiSharp.App` builds and runs a fresh headless app for each invocation;
// `dotnet cui session -p CuiSharp.App --script todo.steps.txt` keeps the Todo flow in one app.
// `dotnet cui tree -a` instead drives the existing window, preserving its state between commands.
// LiveAttach enables that listener; it does not open another window.
builder.Window.LiveAttach = true;

using CuiApplication app = builder.Build();
return app.Run(app.Services.GetRequiredService<App>());
