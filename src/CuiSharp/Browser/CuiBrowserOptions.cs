namespace CuiSharp.Browser;

/// <summary>
/// Settings for the browser host. The defaults are enough for an app with no configuration; fonts and
/// smoke-test hooks are opted into by the app that ships them.
/// </summary>
public sealed class CuiBrowserOptions
{
    /// <summary>The theme the surface starts with.</summary>
    public Theme Theme { get; set; } = Theme.Light;

    /// <summary>The accent the surface starts with.</summary>
    public Accent Accent { get; set; } = Accent.Neutral;

    /// <summary>The document title, or null to keep the page's own title.</summary>
    public string? Title { get; set; }

    /// <summary>
    /// URL of the CJK fallback face, relative to the site root. Null skips loading a fallback when
    /// CJK text is typed.
    /// </summary>
    public string? CjkFontUrl { get; set; }

    /// <summary>
    /// URL of the emoji fallback face, relative to the site root. Null skips loading a fallback when
    /// emoji are entered or the picker draws.
    /// </summary>
    public string? EmojiFontUrl { get; set; }

    /// <summary>Called when the page asks for a page index (for example <c>?page=23</c>).</summary>
    public Action<int>? PageSelected { get; set; }

    /// <summary>
    /// The input widget id the browser smoke run targets, or null for a frame-only smoke run. The
    /// matching widget should be an <c>Input</c> whose recorder text is this id.
    /// </summary>
    public string? SmokeInputId { get; set; }

    /// <summary>The page index the smoke run starts on, or -1 to stay on the current page.</summary>
    public int SmokeInputPage { get; set; } = -1;

    /// <summary>
    /// The emoji picker widget id the smoke run scrolls to, or null to stop after the input checks.
    /// </summary>
    public string? SmokeEmojiId { get; set; }

    /// <summary>The page index holding the emoji picker, or -1 to stay on the current page.</summary>
    public int SmokeEmojiPage { get; set; } = -1;

    /// <summary>Whether the software surface rasterizes only damaged rectangles.</summary>
    public bool Incremental { get; set; } = true;
}
