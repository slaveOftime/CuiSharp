using System.Text;
using CuiSharp.Hosting;
using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// A password field's text is the app's business only: the semantic recording keeps the widget
/// in the tree but drops its value, so the tree, a <c>value:</c> query, <c>dotnet cui</c> and the
/// accessibility projection can neither retain the secret nor reveal its length. Every fixture
/// string here is an obviously fake placeholder; no real credential appears in these tests.
/// </summary>
public class SensitiveValueTests
{
    // The ordinary text shares no character with the secret's first letter on purpose: a
    // `value:` query is a substring match, so the negative assertions below are only
    // meaningful while no prefix of the secret can be found inside the ordinary value.
    private const string OrdinaryText = "plain-letter-42";
    private const string SecretText = "sunflow3r-mock-phrase";

    private sealed class SignUp : Component
    {
        public string User = "";
        public string Secret = "";
        public string RecoveryNote = "";

        protected override void Draw(Ui ui)
        {
            using (ui.Column(new() { Pad = 12, Gap = 8, Width = Size.Fill }))
            {
                ui.Input("user", ref User, new InputOpts { AutoFocus = true });
                ui.Input("secret", ref Secret, new InputOpts { Password = true });
                ui.TextArea("recovery", ref RecoveryNote, new InputOpts { Password = true });
            }
        }
    }

    /// <summary>Draws a real page, types into all three fields, and leaves the text settled.</summary>
    private static TestApp TypedInto(out SignUp page)
    {
        page = new SignUp();
        TestApp app = TestApp.Start(page, 480, 360);
        app.Focus(); // the window has the keyboard; AutoFocus puts it in "user"

        app.Type(OrdinaryText);
        app.Find("Input", "secret").Click();
        app.Frame();
        app.Type(SecretText);
        app.Find("TextArea", "recovery").Click();
        app.Frame();
        app.Type(SecretText);
        return app;
    }

    [Fact]
    public void TheAppStillHoldsWhatWasTypedIntoAPasswordField()
    {
        using TestApp app = TypedInto(out SignUp page);

        // The privacy rule is about the recording, never about the widget: the app's own
        // ref receives every edit, password or not.
        Assert.Equal(OrdinaryText, page.User);
        Assert.Equal(SecretText, page.Secret);
        Assert.Equal(SecretText, page.RecoveryNote);
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void APasswordFieldStaysInTheTreeWithNoValueWhileItsOrdinaryNeighbourCarriesItsText()
    {
        using TestApp app = TypedInto(out _);

        // The control is findable and laid out - privacy does not erase it - but it exposes
        // no value on the target a test or `dotnet cui` reads.
        WidgetTarget secret = app.Find("Input", "secret");
        Assert.Null(secret.Value);
        Assert.True((secret.State & SemanticState.Protected) != 0);
        Assert.True(secret.Rect.W > 0f);

        // The ordinary field is the control that proves the recording path does carry values.
        Assert.Equal(OrdinaryText, app.Find("Input", "user").Value);

        // The per-frame recording and the rebuilt tree agree: not even a mask string.
        SemanticWidget recorded = Assert.Single(
            app.Widgets, w => w.Kind == "Input" && w.Text == "secret");
        Assert.Null(recorded.Value);
        Assert.Null(app.Tree.Find("secret").Value);

        // A TextArea carrying the same flag is covered the same way as an Input.
        SemanticAccessibilityNode recovery = app.Tree.Find("recovery").ToAccessibility();
        Assert.Equal(SemanticRole.TextBox, recovery.Role);
        Assert.Null(recovery.Value);
    }

    [Fact]
    public void TheDetailedTreePrintSaysNothingAboutASecretNotEvenItsLength()
    {
        using TestApp app = TypedInto(out _);

        string details = app.Print(details: true).ReplaceLineEndings("\n");

        // The secret text is nowhere in the report a test or `dotnet cui tree --details` prints.
        Assert.DoesNotContain(SecretText, details, StringComparison.Ordinal);

        // And the line is a bare node, not a masked value: a run of dots or stars would
        // say how many characters the user typed.
        string secretLine = Assert.Single(
            details.Split('\n'),
            line => line.Contains("Input \"secret\"", StringComparison.Ordinal));
        Assert.DoesNotContain("value=", secretLine, StringComparison.Ordinal);
        Assert.DoesNotContain('*', secretLine);
        Assert.DoesNotContain('•', secretLine);
        Assert.DoesNotContain("\u2022", secretLine);
        Assert.DoesNotContain("\u25CF", secretLine);

        // The ordinary field still prints its value.
        Assert.Contains("value=\"plain-letter-42\"", details, StringComparison.Ordinal);
    }

    [Fact]
    public void AValueQueryFindsTheOrdinaryFieldAndCannotConfirmAGuessAboutTheSecret()
    {
        using TestApp app = TypedInto(out _);

        // A value search is answered for an ordinary field: this is the vocabulary a test
        // or an agent uses, and the password page is not merely "everything silent".
        Assert.True(app.TryFind($"value:{OrdinaryText}", out WidgetTarget hit));
        Assert.Equal("user", hit.Text);

        // The secret cannot be confirmed - whole or one character at a time, so no prefix
        // probe can binary-search its length or content either.
        Assert.False(app.TryFind($"value:{SecretText}", out _));
        for (int length = 1; length <= SecretText.Length; length++)
        {
            Assert.False(app.TryFind($"value:{SecretText[..length]}", out _));
        }
    }

    [Fact]
    public void TheAccessibilityProjectionCarriesNoSecretAtAnyDepth()
    {
        using TestApp app = TypedInto(out _);

        Assert.Null(app.Tree.Find("secret").ToAccessibility().Value);
        Assert.Equal(OrdinaryText, app.Tree.Find("user").ToAccessibility().Value);

        // No projected node - at any depth - mentions the secret text.
        Assert.DoesNotContain(SecretText, Describe(app.Tree.ToAccessibility()), StringComparison.Ordinal);
    }

    [Fact]
    public void RecordingAPasswordPageCostsNothingPerFrameAfterWarmup()
    {
        using TestApp app = TypedInto(out _);

        // Dropping the value must not have introduced a per-frame cost or a per-frame string:
        // the page with two protected fields draws in 0 B in steady state.
        app.AssertSteadyStateAllocatesNothing();
    }

    [Fact]
    public void AnAuthenticationCodeIsAppStateButNotASemanticValue()
    {
        string code = "123456";
        using TestApp app = TestApp.Start(ui => ui.OtpInput("code", ref code, 6));
        Assert.Equal("123456", code);
        WidgetTarget field = app.Find("OtpInput", "code");
        Assert.Null(field.Value);
        Assert.True((field.State & SemanticState.Protected) != 0);
        Assert.False(app.TryFind("value:123456", out _));
        Assert.DoesNotContain("123456", app.Print(details: true), StringComparison.Ordinal);
    }

    /// <summary>Every field the projection would hand a platform adapter, as one searchable string.</summary>
    private static string Describe(SemanticAccessibilityNode node)
    {
        StringBuilder sb = new();
        Walk(node);
        return sb.ToString();

        void Walk(SemanticAccessibilityNode n)
        {
            sb.Append(n.Role).Append(' ').Append(n.Name);
            if (n.Value is not null)
            {
                sb.Append(" value=").Append(n.Value);
            }

            if (n.Description is not null)
            {
                sb.Append(" description=").Append(n.Description);
            }

            sb.Append('\n');
            foreach (SemanticAccessibilityNode child in n.Children)
            {
                Walk(child);
            }
        }
    }
}
