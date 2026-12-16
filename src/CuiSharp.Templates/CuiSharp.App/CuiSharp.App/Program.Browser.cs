using System.Runtime.CompilerServices;
using CuiSharp;
using CuiSharp.Browser;

namespace CuiSharp.App;

internal static partial class Program
{
    private static App? _browserApp;

#pragma warning disable CA2255 // Module initializers are how a JsModule registers its app factory.
    [ModuleInitializer]
    internal static void InitializeBrowser() => ConfigureBrowser();
#pragma warning restore CA2255

    // .NET WebAssembly runs Main after loading the module, while NetWasm starts from the module
    // initializer. ConfigureBrowser is idempotent so both paths configure the host once.
    public static void Main() => ConfigureBrowser();

    private static void ConfigureBrowser()
    {
        if (_browserApp is not null)
        {
            return;
        }

        // The browser runtimes do not carry the reflection metadata a validated DI container
        // needs, so the page graph is constructed directly here through the same PageGraph factory.
        _browserApp = PageGraph.Create();

        CuiBrowserHost.Configure(
            DrawBrowser,
            DisposeBrowser,
            new()
            {
                Title = Title,
                Theme = DefaultTheme,
                Accent = DefaultAccent,
            });
    }

    private static void DrawBrowser(Ui ui) => _browserApp?.Render(ui);

    private static void DisposeBrowser()
    {
        _browserApp?.Dispose();
        _browserApp = null;
    }
}
