using System.Globalization;
using CuiSharp.Interop;

// Hand-written value types. Enums, structs, functions and icons are generated:
// see bindings/api.json and tools/bindgen.cs.
namespace CuiSharp;

/// <summary>cui_color. Either four channels or a semantic token that follows the theme.</summary>
public readonly struct Color : IEquatable<Color>
{
    public readonly byte R, G, B, A;

    public Color(byte r, byte g, byte b, byte a = 255) { R = r; G = g; B = b; A = a; }

    /// <summary>CUI_RGB(0xRRGGBB).</summary>
    public static Color Rgb(uint hex) =>
        new((byte)((hex >> 16) & 0xff), (byte)((hex >> 8) & 0xff), (byte)(hex & 0xff));

    /// <summary>CUI_RGBA(0xRRGGBBAA).</summary>
    public static Color Rgba(uint hex) =>
        new((byte)((hex >> 24) & 0xff), (byte)((hex >> 16) & 0xff), (byte)((hex >> 8) & 0xff), (byte)(hex & 0xff));

    public static readonly Color Transparent = new(0, 0, 0, 0);

    public static Color FromToken(Token t) => new((byte)t, 0xC5, 0x1D, 0);

    public static Color Background => FromToken(Token.Background);
    public static Color Surface => FromToken(Token.Surface);
    public static Color SurfaceRaised => FromToken(Token.SurfaceRaised);
    public static Color SurfaceMuted => FromToken(Token.SurfaceMuted);
    public static Color Foreground => FromToken(Token.Foreground);
    public static Color TextSecondary => FromToken(Token.TextSecondary);
    public static Color TextMuted => FromToken(Token.TextMuted);
    public static Color Border => FromToken(Token.Border);
    public static Color BorderStrong => FromToken(Token.BorderStrong);
    public static Color Accent => FromToken(Token.Accent);
    public static Color AccentForeground => FromToken(Token.AccentForeground);
    public static Color Success => FromToken(Token.Success);
    public static Color Warning => FromToken(Token.Warning);
    public static Color Danger => FromToken(Token.Danger);
    public static Color Info => FromToken(Token.Info);

    /// <summary>
    /// The theme color a semantic tone stands for, for the primitives that take a
    /// <see cref="Color"/> rather than a <see cref="Tone"/> (charts, sparklines,
    /// custom canvas drawing). <see cref="Tone.Accent"/> and the extra palette tones
    /// all resolve to the accent color.
    /// </summary>
    public static Color For(Tone tone) => tone switch
    {
        Tone.Success => Success,
        Tone.Warning => Warning,
        Tone.Danger => Danger,
        Tone.Info => Info,
        Tone.Neutral => TextSecondary,
        _ => Accent,
    };

    /// <summary>CUI_COLOR_SERIES(n): cycles through the six chart colors.</summary>
    public static Color Series(int n) => FromToken(Token.Series1 + ((n % 6) + 6) % 6);

    /// <summary>
    /// A color from an OKLCH triple: perceptual lightness 0..1, chroma, hue in degrees.
    /// </summary>
    /// <remarks>
    /// The space the built-in themes are built in, so a custom color of the same lightness
    /// as the theme reads as a member of it instead of a bolt-on.
    /// </remarks>
    public static Color Oklch(float lightness, float chroma, float hueDegrees, float alpha = 1f) =>
        UiMarshal.FromNative(Native.Oklch(lightness, chroma, hueDegrees, alpha));

    /// <summary>Blends two colors: <paramref name="t"/> 0 is <paramref name="a"/>, 1 is <paramref name="b"/>.</summary>
    public static Color Mix(Color a, Color b, float t) =>
        UiMarshal.FromNative(Native.Mix(UiMarshal.ToNative(a), UiMarshal.ToNative(b), t));

    /// <summary>Multiplies the color's alpha, for a disabled or washed-out variant.</summary>
    /// <remarks>
    /// A theme token has no channels to multiply until CUI resolves it, so a token is returned
    /// unchanged. Resolve it in a frame first when the tint itself has to be translucent:
    /// <c>ui.TokenColor(Token.Accent).WithAlpha(0.14f)</c>.
    /// </remarks>
    public Color WithAlpha(float multiplier) =>
        IsToken ? this : UiMarshal.FromNative(Native.Alpha(UiMarshal.ToNative(this), multiplier));

    /// <summary>
    /// Whether this is a semantic token rather than four channels. CUI marks tokens with an alpha
    /// of zero and a fixed G/B pair, so the whole marker is checked; the RGB it will draw is
    /// known only while a frame is drawing.
    /// </summary>
    public bool IsToken => A == 0 && G == 0xC5 && B == 0x1D && R != 0;

    /// <summary>
    /// The same four channels, or the same token. A token compares equal to itself and not to the
    /// channels it resolves to, because a token is what a widget draws with.
    /// </summary>
    public bool Equals(Color other) => R == other.R && G == other.G && B == other.B && A == other.A;

    public override bool Equals(object? obj) => obj is Color other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(R, G, B, A);

    public static bool operator ==(Color left, Color right) => left.Equals(right);

    public static bool operator !=(Color left, Color right) => !left.Equals(right);

    /// <summary>
    /// <c>#rrggbb</c>, the token's name, or <c>#rrggbbaa</c> — whichever says the colour in a debugger
    /// or a failed assertion most usefully.
    /// </summary>
    public override string ToString() =>
        IsToken && Enum.IsDefined(typeof(Token), (int)R) && (Token)R != Token.None && R < NativeLimits.TokenCount
            ? $"Token.{Enum.GetName(typeof(Token), (int)R)}"
            : A == 255 ? $"#{R:x2}{G:x2}{B:x2}" : $"#{R:x2}{G:x2}{B:x2}{A:x2}";
}

/// <summary>
/// <c>cui_size</c>: fit the content, grow into the space available, a fixed size in points, or a
/// percentage of the parent.
/// </summary>
public readonly struct Size : IEquatable<Size>
{
    internal readonly SizeKind Kind;
    internal readonly float Value;

    private Size(SizeKind kind, float value) { Kind = kind; Value = value; }

    /// <summary>As large as the content needs.</summary>
    public static readonly Size Fit = new(SizeKind.Fit, 0);

    /// <summary>Grow to fill the space available, sharing it with other growing siblings.</summary>
    public static readonly Size Fill = new(SizeKind.Grow, 1);

    /// <summary>Grow to fill, with this share of the available space among growing siblings.</summary>
    public static Size Grow(float weight) => new(SizeKind.Grow, weight);

    /// <summary>A fixed size in points.</summary>
    public static Size Px(float points) => new(SizeKind.Fixed, points);

    /// <summary><paramref name="percent"/> of the parent's size, from 0 to 100.</summary>
    public static Size Percent(float percent) => new(SizeKind.Percent, percent);

    /// <summary>Whether this is <see cref="Fit"/>.</summary>
    public bool IsFit => Kind == SizeKind.Fit;

    /// <summary>
    /// Whether this grows into the available space: true for <see cref="Fill"/> and for every
    /// <see cref="Grow"/> weight.
    /// </summary>
    public bool IsFill => Kind == SizeKind.Grow;

    /// <summary>Whether this is a fixed number of points.</summary>
    public bool IsFixed => Kind == SizeKind.Fixed;

    /// <summary>Whether this is a percentage of the parent.</summary>
    public bool IsPercent => Kind == SizeKind.Percent;

    /// <summary>The fixed size, when <see cref="IsFixed"/> is true.</summary>
    public bool TryGetPoints(out float points)
    {
        points = IsFixed ? Value : 0;
        return IsFixed;
    }

    /// <summary>The percentage of the parent, when <see cref="IsPercent"/> is true.</summary>
    public bool TryGetPercent(out float percent)
    {
        percent = IsPercent ? Value : 0;
        return IsPercent;
    }

    /// <summary>
    /// A bare number is a fixed size in points, so <c>Width = 240</c> reads like
    /// every other layout value. Use <see cref="Fill"/>, <see cref="Fit"/> or
    /// <see cref="Percent"/> when the size is relative.
    /// </summary>
    public static implicit operator Size(float points) => Px(points);

    internal static Size FromParts(SizeKind kind, float value) => new(kind, value);

    public bool Equals(Size other) => Kind == other.Kind && Value.Equals(other.Value);
    public override bool Equals(object? obj) => obj is Size other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Kind, Value);
    public static bool operator ==(Size left, Size right) => left.Equals(right);
    public static bool operator !=(Size left, Size right) => !left.Equals(right);

    /// <summary><c>Fit</c>, <c>Fill</c>, <c>240px</c> or <c>50%</c> — what a debugger should show.</summary>
    public override string ToString() => Kind switch
    {
        SizeKind.Fit => "Fit",
        SizeKind.Grow => Value == 1 ? "Fill" : $"Grow({Value.ToString("0.###", CultureInfo.InvariantCulture)})",
        SizeKind.Fixed => $"{Value.ToString("0.###", CultureInfo.InvariantCulture)}px",
        SizeKind.Percent => $"{Value.ToString("0.###", CultureInfo.InvariantCulture)}%",
        _ => $"{Kind} {Value.ToString("0.###", CultureInfo.InvariantCulture)}",
    };
}



/// <summary>A CUI calendar date. The all-zero value is the native unspecified-date sentinel.</summary>
public struct Date : IEquatable<Date>
{
    public int Year, Month, Day;
    public Date(int y, int m, int d) { Year = y; Month = m; Day = d; }

    /// <summary>Today's local calendar date, independent of a UI frame.</summary>
    public static Date Today => UiMarshal.FromNative(Native.DateToday());

    /// <summary>Converts a valid calendar date; the unspecified sentinel cannot become a DateOnly.</summary>
    public readonly DateOnly ToDateOnly() => new(Year, Month, Day);

    public static implicit operator Date(DateOnly value) => new(value.Year, value.Month, value.Day);
    public static explicit operator DateOnly(Date value) => value.ToDateOnly();
    public readonly bool Equals(Date other) => Year == other.Year && Month == other.Month && Day == other.Day;
    public override readonly bool Equals(object? obj) => obj is Date other && Equals(other);
    public override readonly int GetHashCode() => HashCode.Combine(Year, Month, Day);
    public static bool operator ==(Date left, Date right) => left.Equals(right);
    public static bool operator !=(Date left, Date right) => !left.Equals(right);
    public override readonly string ToString() => $"{Year:D4}-{Month:D2}-{Day:D2}";

    /// <summary>Days since 1970-01-01, which is what date arithmetic in CUI uses.</summary>
    public readonly int DayNumber => Native.DateToDays(UiMarshal.ToNative(this));

    /// <summary>The date that many days after 1970-01-01.</summary>
    public static Date FromDayNumber(int days) =>
        UiMarshal.FromNative(Native.DateFromDays(days));

    /// <summary>A copy moved by <paramref name="days"/>, positive or negative.</summary>
    public readonly Date AddDays(int days) => FromDayNumber(DayNumber + days);

    /// <summary>Days from this date to <paramref name="other"/>; negative when it is earlier.</summary>
    public readonly int DaysUntil(Date other) => other.DayNumber - DayNumber;
}

/// <summary>A rectangle in points, top-left origin.</summary>
public readonly struct RectF : IEquatable<RectF>
{
    public readonly float X, Y, W, H;
    public RectF(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }
    public bool Equals(RectF other) => X.Equals(other.X) && Y.Equals(other.Y) && W.Equals(other.W) && H.Equals(other.H);
    public override bool Equals(object? obj) => obj is RectF other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y, W, H);
    public static bool operator ==(RectF left, RectF right) => left.Equals(right);
    public static bool operator !=(RectF left, RectF right) => !left.Equals(right);
    public override string ToString() => $"({X}, {Y}) {W}x{H}";
}
