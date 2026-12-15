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
        App root = PageGraph.Create();
        _browserApp = root;
        CuiAppOptions window = CreateWindowOptions();
        CuiBrowserHost.Configure(
            ui => root.Render(ui),
            () => root.Dispose(),
            new CuiBrowserOptions
            {
                Title = window.Title,
                Theme = window.Theme,
                Accent = window.Accent,
            });
    }
}
