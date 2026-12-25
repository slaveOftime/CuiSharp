using CuiSharp.Hosting;
using CuiSharp.Interop;

namespace CuiSharp;

public unsafe ref partial struct Ui
{
    /// <summary>The OS window drawing this frame, or null on a headless <see cref="CuiSurface"/>.</summary>
    public CuiWindow? Window => _frame.Window;

    /// <summary>True when this app window uses an app-drawn caption. False on headless surfaces.</summary>
    public bool HasCustomTitleBar => _frame.HasCustomTitleBar;

    /// <summary>Draws CUI's standard title bar with a title and any available window buttons.</summary>
    public void TitleBar(UiText title)
    {
        using LayoutScope bar = TitleBar("#window-title-bar"u8, title);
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
        NativeTitleBarOpts native = o.ToNative();
        native.Title = Utf8.Get(title);
        nint label = Utf8.Get(id);
        // CUI pushes the segment's id in begin. Its own rectangle is keyed in the parent's scope.
        uint key = WidgetRecorder.Enabled ? Native.MakeId(Handle, label) : 0;
        Native.TitleBarBegin(Handle, label, in native);
        return new LayoutScope(Handle, &Native.TitleBarEnd, "TitleBar", id, nativeId: key);
    }

    private ComposedTitleBar ComposedCaption =>
        (ComposedTitleBar)(_frame.ComposedTitleBar ??= new ComposedTitleBar());

    /// <summary>Opens a box whose laid-out bounds act as a draggable caption.</summary>
    /// <remarks>
    /// Use for static content or empty space. Keep interactive controls, scroll areas, and native
    /// title-bar segments outside the region. Without custom chrome, inside <see cref="Disabled(bool)"/>,
    /// or while fullscreen, it is an ordinary box. Draw it each frame while it should be draggable.
    /// </remarks>
    public LayoutScope TitleBarDragRegion(Box o = default)
    {
        if (_frame.CaptionWindow is not { IsFullscreen: false } || IsDisabled)
        {
            return this.Box(o);
        }

        ComposedTitleBar chrome = ComposedCaption;
        NativeBox native = o.ToNative();
        uint id;
        if (native.Id == 0)
        {
            // Only named boxes have queryable rectangles. Use distinct internal IDs for unnamed
            // regions without overriding the caller's automation scope.
            Native.PushIdInt(Handle, chrome.DragRegionCount);
            using IdScope key = new(Handle);
            native.Id = Utf8.Get("#window-drag-region"u8);
            id = Native.BoxBegin(Handle, in native);
        }
        else
        {
            id = Native.BoxBegin(Handle, in native);
        }

        chrome.AddDragRegion(id);
        return new LayoutScope(Handle, &Native.BoxEnd, "Box", o.Id, nativeId: id);
    }

    /// <summary>Draws and handles an individual window button where the app places it.</summary>
    /// <remarks>
    /// Does not draw outside custom chrome. <see cref="WindowButton.Maximize"/> toggles between
    /// maximize and restore; <see cref="WindowButton.Restore"/> draws only when maximized or fullscreen.
    /// Neither draws on a fixed-size window. An enabled maximize or restore button is a Windows
    /// Snap Layout target except in fullscreen. Use one set of window buttons per window.
    /// </remarks>
    public void TitleBarButton(WindowButton button, ButtonOpts? o = null, UiText icon = default)
    {
        bool resize = button is WindowButton.Maximize or WindowButton.Restore;
        if (_frame.CaptionWindow is not { } window || (resize && _frame.CaptionFixedSize))
        {
            return;
        }

        bool fullscreen = window.IsFullscreen;
        bool restore = resize && (fullscreen || window.IsMaximized);
        if (button == WindowButton.Restore && !restore)
        {
            return;
        }

        (string? glyph, string? tooltip) = button switch
        {
            WindowButton.Minimize => (Icons.Minus, "Minimize window"),
            WindowButton.Restore or WindowButton.Maximize when restore => (Icons.Copy, "Restore window"),
            WindowButton.Maximize => (Icons.Square, "Maximize window"),
            WindowButton.Close => (Icons.X, "Close window"),
            _ => throw new ArgumentOutOfRangeException(nameof(button)),
        };
        ButtonOpts options = o ?? new ButtonOpts { Size = ControlSize.Sm };
        options.Tooltip ??= tooltip;
        // The glyph is also the native button ID. Don't collide with app buttons using that icon.
        Native.PushId(Handle, Utf8.Get("#window-button"u8));
        using IdScope group = new(Handle);
        Native.PushIdInt(Handle, (int)button);
        using IdScope key = new(Handle);
        bool clicked = this.IconButton(icon.IsEmpty ? glyph : icon, options);
        if (resize && !fullscreen && !options.Disabled && !options.Loading && !IsDisabled)
        {
            ComposedCaption.MaximizeId = LastId;
        }

        if (!clicked)
        {
            return;
        }

        switch (button)
        {
            case WindowButton.Minimize:
                window.Minimize();
                break;
            case WindowButton.Maximize or WindowButton.Restore:
                if (restore)
                {
                    window.Restore();
                }
                else
                {
                    window.ToggleMaximize();
                }
                break;
            case WindowButton.Close:
                window.RequestClose();
                break;
        }
    }
}
