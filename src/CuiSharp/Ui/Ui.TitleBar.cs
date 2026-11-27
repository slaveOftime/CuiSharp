using CuiSharp.Interop;

namespace CuiSharp;

public unsafe ref partial struct Ui
{
    /// <summary>True when this app window uses an app-drawn caption. False on headless surfaces.</summary>
    public bool HasCustomTitleBar => _frame.HasCustomTitleBar;

    /// <summary>Draws CUI's standard title bar with a title and any available window buttons.</summary>
    public void TitleBar(UiText title)
    {
        using var bar = TitleBar("#window-title-bar"u8, title);
    }

    /// <summary>Opens a title-bar row for app controls. Dispose it with <c>using</c>.</summary>
    /// <remarks>
    /// The optional text (pass <c>default</c> to omit it) and <see cref="TitleBarOpts.Icon"/> precede
    /// the body. Add <c>ui.Spacer()</c> where you want flexible space. CUI adds any window buttons
    /// after the body, leaving app controls clickable and turning the empty space into a caption
    /// when <see cref="CuiAppOptions.CustomTitleBar"/> is active. Elsewhere it draws a regular bar.
    /// Give each of up to four non-nested segments its own ID and use
    /// <see cref="TitleBarOpts.NoWindowButtons"/> on all but one.
    /// </remarks>
    public LayoutScope TitleBar(UiText id, UiText title, TitleBarOpts o = default)
    {
        var native = o.ToNative();
        native.Title = Utf8.Get(title);
        nint label = Utf8.Get(id);
        // CUI pushes the segment's id in begin. Its own rectangle is keyed in the parent's scope.
        uint key = WidgetRecorder.Enabled ? Native.MakeId(Handle, label) : 0;
        Native.TitleBarBegin(Handle, label, in native);
        return new LayoutScope(Handle, &Native.TitleBarEnd, "TitleBar", id, nativeId: key);
    }
}
