using CuiSharp.Interop;

namespace CuiSharp;

public unsafe ref partial struct Ui
{
    /// <summary>Draws CUI's own window title bar, with the window buttons when the window has none.</summary>
    /// <remarks>
    /// Draw at the top of the window. On Windows with <see cref="CuiAppOptions.CustomTitleBar"/>,
    /// empty space in the bar drags the window and the native maximize button supports snap layouts.
    /// On other platforms and on headless surfaces, the bar draws without window buttons.
    /// CUI draws the title before either callback; a flexible gap separates <paramref name="leading"/>
    /// from <paramref name="trailing"/>. Interactive controls keep their own hit targets.
    /// </remarks>
    public void TitleBar(UiText title, DrawFn? leading = null, DrawFn? trailing = null) =>
        TitleBar(default, title, leading, trailing);

    /// <summary>As <see cref="TitleBar(UiText, DrawFn?, DrawFn?)"/>, with an icon and the bar's options.
    /// Give separate segments distinct <see cref="Id(UiText)"/> scopes, and draw window buttons in only one.</summary>
    public void TitleBar(in TitleBarOpts options, UiText title, DrawFn? leading = null, DrawFn? trailing = null)
    {
        var native = options.ToNative();
        native.Title = (nint)Utf8.Get(title);

        Native.TitleBarBegin(Handle, Utf8.Get("#window-title-bar"), in native);
        try
        {
            leading?.Invoke(this);
            this.Spacer();
            trailing?.Invoke(this);
        }
        finally
        {
            // CUI closes the segment even when a child threw, so the next frame's layout starts clean.
            Native.TitleBarEnd(Handle);
        }
    }
}
