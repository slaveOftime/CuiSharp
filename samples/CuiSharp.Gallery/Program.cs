using System.Runtime.CompilerServices;
using CuiSharp;
using CuiSharp.Browser;

namespace CuiSharp.Gallery;

/// <summary>
/// The whole host. Desktop CUI creates the window and owns the message loop; a browser target
/// configures the same <see cref="GalleryApp"/> for <see cref="CuiBrowserHost"/>.
/// </summary>
internal static class Program
{
#if CUISHARP_BROWSER
    private static GalleryApp? _browserApp;

#pragma warning disable CA2255 // Module initializers are how a JsModule registers its app factory.
    [ModuleInitializer]
    internal static void ConfigureBrowser()
    {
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
                SmokeInputId = "name",
                SmokeInputPage = 2,
                SmokeEmojiId = "emoji",
                SmokeEmojiPage = 10,
                PageSelected = page =>
                {
                    if (_browserApp is not null)
                    {
                        _browserApp.Page = page;
                    }
                },
            });
    }
#pragma warning restore CA2255

    public static int Main(string[] args) => 0;
#else
    private static readonly GalleryApp Gallery = new();
    private static string? _failure;

    public static int Main(string[] args)
    {
        foreach (string arg in args)
        {
            if (arg.StartsWith("--page=", StringComparison.Ordinal)
                && int.TryParse(arg.AsSpan(7), out int page))
            {
                Gallery.Page = page;
            }
        }

        return CuiApp.Run(
            new CuiAppOptions
            {
                Title = "CUI Gallery - C# / NativeAOT",
                Width = 1240,
                Height = 820,
                MinWidth = 720,
                MinHeight = 480,
                CustomTitleBar = true,
                Backdrop = Backdrop.Window,
                Accent = Accent.Violet,
                // The theme is the window's to start with and the app's to change: the sidebar
                // switch and Ctrl+J assign `ui.Theme`, and CUI animates the change.
                Theme = string.Equals(Environment.GetEnvironmentVariable("CUI_THEME"), "dark", StringComparison.OrdinalIgnoreCase)
                    ? Theme.Dark
                    : Theme.Light,
            },
            Draw);
    }

    // Kept separate from Main so `dotnet watch` can hot reload the UI.
    private static void Draw(Ui ui)
    {
        if (_failure is not null)
        {
            return;
        }

        ui.UseSystemFontFallbacks();

        try
        {
            Gallery.Frame(ui);
        }
        catch (Exception ex)
        {
            // A throw here would take down the window; report it and stop
            // drawing so the message stays readable in the watch console.
            _failure = ex.ToString();
            Console.Error.WriteLine(_failure);
        }
    }
#endif
}
