using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// A disclosure's open state belongs to the header that was drawn, not to the nearest container
/// before it. These tests pin both the open/closed bit and the nesting that used to let a closed
/// child clear an open parent.
/// </summary>
public class DisclosureSemanticsTests
{
    private sealed class Disclosures : CuiSharp.Hosting.Component
    {
        public bool ParentOpen;
        public bool ChildOpen;
        public bool CardOpen;

        protected override void Draw(Ui ui)
        {
            using (ui.Accordion("Parent", ref ParentOpen))
            {
                ui.Label("parent body");
                using (ui.Accordion("Child", ref ChildOpen))
                {
                    ui.Label("child body");
                }
            }

            using (ui.ExpandableCard("Card", ref CardOpen))
            {
                ui.Label("card body");
            }
        }
    }

    [Fact]
    public void AClosedDisclosureExistsWithoutAnExpandedBit()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new Disclosures(), 480, 320);

        SemanticNode parent = app.Find("Accordion", "Parent").Node;
        Assert.Equal(SemanticRole.Disclosure, parent.Role);
        Assert.Equal(SemanticState.None, parent.State & SemanticState.Expanded);

        SemanticNode card = app.Find("ExpandableCard", "Card").Node;
        Assert.Equal(SemanticRole.Disclosure, card.Role);
        Assert.Equal(SemanticState.None, card.State & SemanticState.Expanded);
    }

    [Fact]
    public void AnOpenDisclosureReportsItselfExpanded()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Disclosures page = new() { ParentOpen = true, CardOpen = true };
        using TestApp app = TestApp.Start(page, 480, 320);

        Assert.Equal(SemanticState.Expanded, app.Find("Accordion", "Parent").Node.State & SemanticState.Expanded);
        Assert.Equal(SemanticState.Expanded, app.Find("ExpandableCard", "Card").Node.State & SemanticState.Expanded);
    }

    [Fact]
    public void AClosedChildDoesNotClearItsOpenParent()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Disclosures page = new() { ParentOpen = true, ChildOpen = false };
        using TestApp app = TestApp.Start(page, 480, 320);

        Assert.Equal(SemanticState.Expanded, app.Find("Accordion", "Parent").Node.State & SemanticState.Expanded);
        Assert.Equal(SemanticState.None, app.Find("Accordion", "Child").Node.State & SemanticState.Expanded);
    }

    [Fact]
    public void AnOpenChildKeepsItsOwnExpandedBit()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Disclosures page = new() { ParentOpen = true, ChildOpen = true };
        using TestApp app = TestApp.Start(page, 480, 320);

        Assert.Equal(SemanticState.Expanded, app.Find("Accordion", "Parent").Node.State & SemanticState.Expanded);
        Assert.Equal(SemanticState.Expanded, app.Find("Accordion", "Child").Node.State & SemanticState.Expanded);
    }

    [Fact]
    public void AClosedDisclosureIsRecordedWhereItSitsAndOpensWhenClicked()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Disclosures page = new();
        using TestApp app = TestApp.Start(page, 480, 320);
        // A rectangle is read from the layout of the frame before, so one more frame is what
        // makes a header something a click can aim at.
        app.Frame();

        SemanticNode header = app.Find("Accordion", "Parent").Node;
        Assert.True(header.Rect.W > 0 && header.Rect.H > 0, $"a closed header is laid out where it sits: {header.Rect}");

        app.Find("Accordion", "Parent").Click();
        Assert.True(page.ParentOpen, "clicking the header of a closed disclosure opens it");

        app.Frame();
        app.Find("ExpandableCard", "Card").Click();
        Assert.True(page.CardOpen, "an expandable card is a click target too");
    }
}
