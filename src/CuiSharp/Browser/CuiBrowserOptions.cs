namespace CuiSharp.Browser;

/// <summary>Application configuration for the browser host; page transport and test fixtures are not application API.</summary>
public sealed class CuiBrowserOptions
{
    /// <summary>The theme the surface starts with.</summary>
    public Theme Theme { get; set; } = Theme.Light;

    /// <summary>The accent the surface starts with.</summary>
    public Accent Accent { get; set; } = Accent.Neutral;

    /// <summary>Base reading direction inherited by the whole page. Default left to right.</summary>
    public Direction Direction { get; set; } = Direction.Inherit;

    /// <summary>The document title, or null to keep the page's title.</summary>
    public string? Title { get; set; }

    /// <summary>Optional CJK fallback font URL, relative to the site root.</summary>
    public string? CjkFontUrl { get; set; }

    /// <summary>Optional emoji fallback font URL, relative to the site root.</summary>
    public string? EmojiFontUrl { get; set; }

    /// <summary>Called with the page's path, query and fragment at startup or client-side navigation.</summary>
    /// <remarks>The application owns routing. The framework does not assign meaning to a page index or query key.</remarks>
    public Action<string>? LocationChanged { get; set; }

    /// <summary>Whether the software surface rasterizes only damaged rectangles.</summary>
    public bool Incremental { get; set; } = true;
}
