using System.Runtime.CompilerServices;
using CuiSharp;
using CuiSharp.App.Pages;
using CuiSharp.App.Services;
using CuiSharp.Browser;

namespace CuiSharp.App;

internal static partial class Program
{
#pragma warning disable CA2255 // Module initializers are how a JsModule registers its app factory.
    [ModuleInitializer]
    internal static void ConfigureBrowser()
    {
        // The browser runtimes do not carry the reflection metadata a validated DI container
        // needs, so the small page graph is constructed directly here.
        TodoService todos = new();
        TodoPage? todoPage = null;
#if (!NoMarkets)
        MarketsPage? marketsPage = null;
#endif
        App root = new([
            (TodoPage.PageTitle, () => todoPage ??= new TodoPage(todos)),
#if (!NoMarkets)
            (MarketsPage.PageTitle, () => marketsPage ??= new MarketsPage(new MarketFeed(new PriceFeed(), TimeProvider.System))),
#endif
        ]);

        CuiAppOptions window = CreateWindowOptions();
        CuiBrowserHost.Configure(
            ui => root.Render(ui),
            () =>
            {
                root.Dispose();
                todoPage?.Dispose();
#if (!NoMarkets)
                marketsPage?.Dispose();
#endif
            },
            new CuiBrowserOptions
            {
                Title = window.Title,
                Theme = window.Theme,
                Accent = window.Accent,
            });
    }
#pragma warning restore CA2255

    private static partial int Run(string[] args) => 0;
}
