using CuiSharp.App.Pages;
using CuiSharp.App.Services;
using CuiSharp.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace CuiSharp.App;

/// <summary>The one place a page is named, shared by the desktop and browser hosts.</summary>
internal static class PageGraph
{
    public static void AddServices(IServiceCollection services)
    {
        services.AddSingleton<TodoService>();
        services.AddSingleton<TodoPage>();
#if (!NoMarkets)
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<PriceFeed>();
        services.AddSingleton<MarketFeed>();
        services.AddSingleton<MarketsPage>();
#endif
        services.AddSingleton<App>(static provider => Create(provider));
    }

    /// <summary>Builds the shell from the container on desktop, or directly in the browser.</summary>
    public static App Create(IServiceProvider? services = null) => new([
        (TodoPage.PageTitle, () => services?.GetService<TodoPage>() ?? CreateTodoPage(services)),
#if (!NoMarkets)
        (MarketsPage.PageTitle, () => services?.GetService<MarketsPage>() ?? CreateMarketsPage(services)),
#endif
    ]);

    private static TodoPage CreateTodoPage(IServiceProvider? services) =>
        new(services?.GetService<TodoService>() ?? new TodoService());

#if (!NoMarkets)
    private static MarketsPage CreateMarketsPage(IServiceProvider? services) =>
        new(new MarketFeed(
            services?.GetService<PriceFeed>() ?? new PriceFeed(),
            services?.GetService<TimeProvider>() ?? TimeProvider.System));
#endif
}
