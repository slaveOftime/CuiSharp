using System.Runtime.CompilerServices;
using CuiSharp;
using CuiSharp.Browser;

namespace CuiSharp.Gallery;

/// <summary>Browser host: configures the gallery for <see cref="CuiBrowserHost"/>.</summary>
internal static class Program
{
    private static GalleryApp? _browserApp;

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

        _browserApp = new GalleryApp();
        CuiBrowserHost.Configure(
            _browserApp.Frame,
            _browserApp.Dispose,
            new CuiBrowserOptions
            {
                Theme = Theme.Light,
                Accent = Accent.Violet,
                Title = "CUI Gallery — C# / WebAssembly",
                CjkFontUrl = "fonts/GallerySansSC-Regular.otf",
                EmojiFontUrl = "fonts/GalleryEmoji-Regular.ttf",
                LocationChanged = Navigate,
            });
    }

    private static void Navigate(string pathAndQuery)
    {
        int query = pathAndQuery.IndexOf('?');
        if (query < 0 || _browserApp is null)
        {
            return;
        }
        ReadOnlySpan<char> parameters = pathAndQuery.AsSpan(query + 1);
        int fragment = parameters.IndexOf('#');
        if (fragment >= 0)
        {
            parameters = parameters[..fragment];
        }
        foreach (Range pair in parameters.Split('&'))
        {
            ReadOnlySpan<char> value = parameters[pair];
            if (value.StartsWith("page=") && int.TryParse(value[5..], out int page)
                && page >= 0 && page < GalleryApp.PageCount)
            {
                _browserApp.Page = page;
            }
        }
    }
}
