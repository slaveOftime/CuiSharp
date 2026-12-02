using CuiSharp.Interop;

namespace CuiSharp;

/// <summary>
/// The design tokens borrowed for a block: what <see cref="Ui.OverrideStyle"/> returns and what
/// closing it puts back.
/// </summary>
/// <remarks>
/// <para>
/// It exposes <see cref="ThemeStyle"/>'s members so a block is written the same way as a change to
/// the theme, but the write lasts only as long as the block. Reading is always allowed; writing is
/// refused once a scope opened inside it, because that write would be undone by the inner close
/// rather than drawn with.
/// </para>
/// <para>
/// A handle names one opening, so a copy kept past its <c>using</c> block throws instead of reaching
/// a later override that happens to sit at the same depth. The frame abandons any scope still open
/// when the frame ends, which is what keeps a forgotten close out of paint and out of the next frame.
/// </para>
/// <para>
/// Everything CUI resolves while painting — a focus ring, an elevation's shadows, a link's
/// underline — reads the restored theme, so this scope styles what the block builds, not the paint
/// that follows it.
/// </para>
/// </remarks>
/// <example><code>
/// using (var style = ui.OverrideStyle())
/// {
///     style.RadiusControl = 4;
///     style.ControlMd = 30;
///     style[Token.Danger] = Color.Rgb(0xB42318);
///
///     ui.Button("Delete", new ButtonOpts { Variant = ButtonVariant.Danger });
/// }
///
/// ui.Button("Cancel");    // the app's own tokens again
/// </code></example>
public readonly unsafe ref struct StyleScope : IDisposable
{
    private readonly UiFrameState? _owner;
    private readonly int _index;
    private readonly ulong _id;

    internal StyleScope(UiFrameState owner, int index, ulong id)
    {
        _owner = owner;
        _index = index;
        _id = id;
    }

    /// <inheritdoc cref="ThemeStyle.RadiusControl"/>
    public float RadiusControl
    {
        get => Read().RadiusControl;
        set { ThemeStyle style = Write(); style.RadiusControl = value; }
    }

    /// <inheritdoc cref="ThemeStyle.RadiusPanel"/>
    public float RadiusPanel
    {
        get => Read().RadiusPanel;
        set { ThemeStyle style = Write(); style.RadiusPanel = value; }
    }

    /// <inheritdoc cref="ThemeStyle.RadiusSurface"/>
    public float RadiusSurface
    {
        get => Read().RadiusSurface;
        set { ThemeStyle style = Write(); style.RadiusSurface = value; }
    }

    /// <inheritdoc cref="ThemeStyle.ControlSm"/>
    public float ControlSm
    {
        get => Read().ControlSm;
        set { ThemeStyle style = Write(); style.ControlSm = value; }
    }

    /// <inheritdoc cref="ThemeStyle.ControlMd"/>
    public float ControlMd
    {
        get => Read().ControlMd;
        set { ThemeStyle style = Write(); style.ControlMd = value; }
    }

    /// <inheritdoc cref="ThemeStyle.ControlLg"/>
    public float ControlLg
    {
        get => Read().ControlLg;
        set { ThemeStyle style = Write(); style.ControlLg = value; }
    }

    /// <inheritdoc cref="ThemeStyle.TextXs"/>
    public float TextXs
    {
        get => Read().TextXs;
        set { ThemeStyle style = Write(); style.TextXs = value; }
    }

    /// <inheritdoc cref="ThemeStyle.TextSm"/>
    public float TextSm
    {
        get => Read().TextSm;
        set { ThemeStyle style = Write(); style.TextSm = value; }
    }

    /// <inheritdoc cref="ThemeStyle.TextBody"/>
    public float TextBody
    {
        get => Read().TextBody;
        set { ThemeStyle style = Write(); style.TextBody = value; }
    }

    /// <inheritdoc cref="ThemeStyle.TextLg"/>
    public float TextLg
    {
        get => Read().TextLg;
        set { ThemeStyle style = Write(); style.TextLg = value; }
    }

    /// <inheritdoc cref="ThemeStyle.FontScale"/>
    public float FontScale
    {
        get => Read().FontScale;
        set { ThemeStyle style = Write(); style.FontScale = value; }
    }

    /// <inheritdoc cref="ThemeStyle.Motion"/>
    public float Motion
    {
        get => Read().Motion;
        set { ThemeStyle style = Write(); style.Motion = value; }
    }

    /// <summary>Reads or overrides a semantic colour for widgets built in the scope.</summary>
    public Color this[Token token]
    {
        get => Read()[token];
        set { ThemeStyle style = Write(); style[token] = value; }
    }

    /// <inheritdoc cref="ThemeStyle.GetHeading"/>
    public float GetHeading(int level) => Read().GetHeading(level);

    /// <inheritdoc cref="ThemeStyle.SetHeading"/>
    public void SetHeading(int level, float points) => Write().SetHeading(level, points);

    /// <inheritdoc cref="ThemeStyle.ToneInfo"/>
    public Color ToneInfo
    {
        get => Read().ToneInfo;
        set { ThemeStyle style = Write(); style.ToneInfo = value; }
    }

    /// <inheritdoc cref="ThemeStyle.ToneTeal"/>
    public Color ToneTeal
    {
        get => Read().ToneTeal;
        set { ThemeStyle style = Write(); style.ToneTeal = value; }
    }

    /// <inheritdoc cref="ThemeStyle.ToneViolet"/>
    public Color ToneViolet
    {
        get => Read().ToneViolet;
        set { ThemeStyle style = Write(); style.ToneViolet = value; }
    }

    /// <inheritdoc cref="ThemeStyle.ToneRose"/>
    public Color ToneRose
    {
        get => Read().ToneRose;
        set { ThemeStyle style = Write(); style.ToneRose = value; }
    }

    /// <inheritdoc cref="ThemeStyle.GetShadow"/>
    public Shadow GetShadow(Elevation elevation, int layer = 0) => Read().GetShadow(elevation, layer);

    /// <inheritdoc cref="ThemeStyle.SetShadow"/>
    public void SetShadow(Elevation elevation, int layer, Shadow shadow) => Write().SetShadow(elevation, layer, shadow);

    /// <summary>Restores the saved tokens. Closing an outer scope before its inner scope throws.</summary>
    public void Dispose() => _owner?.PopStyle(_index, _id);

    private ThemeStyle Read() => View(writable: false);
    private ThemeStyle Write() => View(writable: true);

    private ThemeStyle View(bool writable) => _owner is { } owner
        ? new ThemeStyle(owner.StyleTheme(_index, _id, writable))
        : throw new InvalidOperationException("this style scope is not open");
}
