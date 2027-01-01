namespace CuiSharp.Tests;

/// <summary>
/// The baseline test approves a whole file; these tests state what the file must be able to say.
/// Each one pins an exact, real line for API that exists today — a <see cref="Ui"/> signature,
/// an enum value, a protected hook — so a rename, a dropped default, a flipped visibility or a
/// lost constraint fails here with the sentence it broke, not somewhere in a 10 000-line diff.
/// The pins are the contract, so they drift only when the contract drifts; none of them parses
/// the surface with invented rules, and none of them names a generated carrier, which is
/// exactly the kind of spelling the framework is moving away from.
/// </summary>
public class PublicSurfaceFormatTests
{
    private static readonly string[] Lines = PublicSurfaceTests.Surface().Split('\n');

    [Fact]
    public void ValueTypesSayOnTheirOwnLineWhetherTheyAreRefOrReadonly()
    {
        Assert.Contains("public ref struct CuiSharp.Ui", Lines);
        Assert.Contains("public ref struct CuiSharp.UiText", Lines);
        Assert.Contains("public readonly struct CuiSharp.InputResult", Lines);
        Assert.Contains("public readonly ref struct CuiSharp.StyleScope : System.IDisposable", Lines);
        Assert.Contains("public ref struct CuiSharp.LayoutScope : System.IDisposable", Lines);
    }

    [Fact]
    public void SignaturesNameTheirTypesAndTheirParametersInFull()
    {
        AssertLists(
            "public ref struct CuiSharp.Ui",
            "public CuiSharp.InputResult Input(CuiSharp.UiText id, ref System.String value, CuiSharp.InputOpts o = default)");
        Assert.Contains("public delegate void CuiSharp.DrawFn(CuiSharp.Ui ui)", Lines);
    }

    [Fact]
    public void BorrowedSpanInputsAreScopedToTheCall()
    {
        AssertLists(
            "public ref struct CuiSharp.Ui",
            "public CuiSharp.CanvasEvents CanvasControls(CuiSharp.UiText id, ref CuiSharp.NodeView view, scoped System.Span<CuiSharp.CanvasToggle> toggles, CuiSharp.CanvasControlsOpts o = default)");
    }

    [Fact]
    public void EnumMembersAndConstantsCarryTheirValues()
    {
        AssertLists("public enum CuiSharp.Accent : System.Int32", "Neutral = 0", "Blue = 2", "Violet = 1");
        AssertLists("public enum CuiSharp.Mods : System.Int32 [flags]", "Shift = 1", "Ctrl = 2", "Super = 8");
        AssertLists(
            "public static class CuiSharp.Hosting.HeadlessLoop",
            "public const System.String EnvironmentVariable = \"CUISHARP_HEADLESS\"");
        AssertLists(
            "public sealed class CuiSharp.Hosting.WindowPlacementStore",
            "public const System.Single DefaultSettleSeconds = 0.5f");

        // Glyph constants prove the file stays ASCII: the approval diff must not depend on encoding.
        AssertLists("public static class CuiSharp.Icons", "public const System.String Check = \"\\uE06C\"");
    }

    [Fact]
    public void OperatorsAreApprovedAsOperators()
    {
        AssertLists(
            "public ref struct CuiSharp.UiText",
            "public static implicit operator CuiSharp.UiText(System.String? text)",
            "public static implicit operator CuiSharp.UiText(System.ReadOnlySpan<System.Byte> text)");
        AssertLists(
            "public ref struct CuiSharp.OpenScope : System.IDisposable",
            "public static implicit operator System.Boolean(CuiSharp.OpenScope scope)");

        // Record equality operators are metadata special names: a formatter that skips special
        // names would silently drop them from the approved contract.
        AssertLists(
            "public sealed record CuiSharp.MonitorInfo : System.IEquatable<CuiSharp.MonitorInfo>",
            "public static System.Boolean operator ==(CuiSharp.MonitorInfo? left, CuiSharp.MonitorInfo? right)",
            "public static System.Boolean operator !=(CuiSharp.MonitorInfo? left, CuiSharp.MonitorInfo? right)");
    }

    [Fact]
    public void AccessorsShowRequiredAndInitAndTheirOwnVisibility()
    {
        AssertLists(
            "public sealed record CuiSharp.MonitorInfo : System.IEquatable<CuiSharp.MonitorInfo>",
            "public required System.String Id { get; init; }",
            "public System.String Name { get; init; }");
    }

    [Fact]
    public void DerivedComponentsSeeExactlyTheirHooks()
    {
        AssertLists(
            "public abstract class CuiSharp.Hosting.Component : System.IDisposable",
            "protected abstract void Draw(CuiSharp.Ui ui)",
            "protected virtual void OnInitialized()",
            "protected virtual void Dispose(System.Boolean disposing)",
            "protected virtual System.Boolean WantsFrames { get; }",
            "protected System.Threading.CancellationToken ComponentToken { get; }");
        AssertLists(
            "public class CuiSharp.Hosting.HeadlessApp : System.IDisposable",
            "protected ctor(CuiSharp.CuiSurface surface, CuiSharp.Hosting.Component? root, CuiSharp.DrawFn? draw = null)");
    }

    [Fact]
    public void GenericConstraintsRideAlongWithTheirDeclaration()
    {
        Assert.Contains(
            "public sealed class CuiSharp.Hosting.Progressive<T> : System.IDisposable where T : class", Lines);
        AssertLists(
            "public ref struct CuiSharp.UiText",
            "public void AppendFormatted<T>(T value) where T : System.IUtf8SpanFormattable");
    }

    [Fact]
    public void CompilerPlumbingIsNeverApprovedAsApi()
    {
        Assert.DoesNotContain(Lines, line => line.Contains("e__FixedBuffer", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines, line => IsTypeLine(line) && line.Contains('$'));
        Assert.DoesNotContain(Lines, line => IsTypeLine(line) && line.Contains("CuiFlags", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines, line => IsTypeLine(line) && line.Contains("Utf8Handler", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines, line => IsTypeLine(line) && line.Contains("UiFrameState", StringComparison.Ordinal));

        Assert.DoesNotContain(Lines, line => IsTypeLine(line) && line.Contains("CuiSharp.Interop.", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines, line => IsTypeLine(line) && line.Contains("UiExtensions", StringComparison.Ordinal));
        Assert.Contains("public struct CuiSharp.Rendering.DrawData", Lines);
    }

    [Fact]
    public void EveryShippedAssemblyHasItsOwnSection()
    {
        Assert.Contains("# assembly CuiSharp", Lines);
        Assert.Contains("# assembly CuiSharp.Browser.Api", Lines);
        Assert.Contains("# assembly CuiSharp.Testing", Lines);
        Assert.Contains("public static class CuiSharp.Browser.CuiBrowserHost", Lines);
        Assert.Contains("public sealed class CuiSharp.Testing.TestApp : CuiSharp.Hosting.HeadlessApp", Lines);
        AssertLists(
            "public static class CuiSharp.Browser.CuiBrowserHost",
            "public static void Configure(CuiSharp.DrawFn draw, System.Action? dispose = null, CuiSharp.Browser.CuiBrowserOptions? options = null)");
        AssertLists(
            "public sealed class CuiSharp.Testing.TestApp : CuiSharp.Hosting.HeadlessApp",
            "public static CuiSharp.Testing.TestApp Start(CuiSharp.DrawFn draw, System.Int32 width = 1024, System.Int32 height = 768, System.Single scale = 1.0f, CuiSharp.Theme theme = CuiSharp.Theme.Light, CuiSharp.Accent accent = CuiSharp.Accent.Neutral, System.Boolean loadSystemCjk = false, CuiSharp.Direction direction = CuiSharp.Direction.Inherit)",
            "public static CuiSharp.Testing.TestApp Start(CuiSharp.Hosting.Component root, System.Int32 width = 1024, System.Int32 height = 768, System.Single scale = 1.0f, CuiSharp.Theme theme = CuiSharp.Theme.Light, CuiSharp.Accent accent = CuiSharp.Accent.Neutral, System.Boolean loadSystemCjk = false, CuiSharp.Direction direction = CuiSharp.Direction.Inherit)");
    }

    [Fact]
    public void TheSameAssemblyRendersTheSameSurfaceTwice()
    {
        Assert.Equal(PublicSurfaceTests.Surface(), PublicSurfaceTests.Surface());
    }

    private static bool IsTypeLine(string line) => line.Length > 0 && !line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith('#');

    /// <summary>Every named member must appear, exactly as written, in the section under the given type line.</summary>
    private static void AssertLists(string typeLine, params string[] members)
    {
        int at = System.Array.IndexOf(Lines, typeLine);
        Assert.True(at >= 0, $"the surface has no line '{typeLine}'");
        List<string> section = [];
        for (int i = at + 1; i < Lines.Length && Lines[i].StartsWith("  ", StringComparison.Ordinal); i++)
        {
            section.Add(Lines[i][2..]);
        }

        foreach (string member in members)
        {
            Assert.Contains(member, section);
        }
    }
}
