using CuiSharp.Gallery;
using CuiSharp.Hosting;
using CuiSharp.Testing;

namespace CuiSharp.Tests;

// Allocation assertions read the thread's allocation counter, and a parallel test's GC
// noise can straddle the measured frames — the Voice page on macOS and the Boards page on
// Ubuntu each failed once that way, and CachedAxisLabelsAllocateNothingAfterWarmup on
// windows-11-arm made it three.
[Collection("ProcessWindowState")]
public class GalleryPageTests
{
    [Fact]
    public void AHeadlessCaptionKeepsAppControlsButOmitsWindowControls()
    {
        int next = 0;
        using TestApp app = TestApp.Start(ui =>
        {
            Assert.False(ui.HasCustomTitleBar);
            using (ui.TitleBar("preview-heading", "File preview"))
            {
                ui.Button("Previous file", new ButtonOpts { Size = ControlSize.Sm });
                ui.Spacer();
                if (ui.Button("Next file", new ButtonOpts { Size = ControlSize.Sm }))
                {
                    next++;
                }
            }
            ui.Button("Body control");
        }, 420, 320);

        RectF heading = app.Find("TitleBar", "preview-heading").Rect;
        WidgetTarget action = app.Find("Button", "Next file");
        // The last app control reaches the right padding only when CUI omits its window buttons.
        Assert.InRange(heading.X + heading.W - action.Rect.X - action.Rect.W, 0, 12);
        Assert.True(app.Find("Button", "Body control").Rect.Y >= heading.Y + heading.H);
        action.Click();
        Assert.Equal(1, next);
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void AHeadlessComposedCaptionKeepsItsLayoutWithoutWindowButtons()
    {
        using TestApp app = TestApp.Start(ui =>
        {
            using LayoutScope row = ui.Row(new Box { Width = Size.Fill, Height = 40 });
            using (ui.TitleBarDragRegion(new Box { Id = "heading", Width = Size.Fill, Height = Size.Fill }))
            { }
            ui.Button("File actions");
            ui.TitleBarButton(WindowButton.Close);
        }, 420, 320);

        RectF heading = app.Find("Box", "heading").Rect;
        RectF actions = app.Find("Button", "File actions").Rect;
        Assert.True(heading.W > 0 && actions.X >= heading.X + heading.W);
        Assert.False(app.TryFind("IconButton \"Close window\"", out _));
    }

    [Theory]
    [InlineData(420)]
    [InlineData(1240)]
    public void TheTitleBarOpensTheCommandPaletteAboveThePage(int width)
    {
        using GalleryApp gallery = new()
        { Page = 1 };
        using TestApp app = TestApp.Start(gallery.Frame, width, 820);
        WidgetTarget palette = app.Find("IconButton", "Command palette");
        Assert.False(app.TryFind("IconButton \"Close window\"", out _));
        Assert.True(palette.Rect.Y + palette.Rect.H <= app.Find("Scroll", "main").Rect.Y);

        palette.Click();
        app.Key(Key.Enter);

        Assert.Equal(0, gallery.Page); // The palette's first command is Go to Overview.
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void TheNarrowTitleBarOpensTheComponentDrawer()
    {
        using GalleryApp gallery = new();
        using TestApp app = TestApp.Start(gallery.Frame, 420, 820);
        Assert.False(app.TryFind("NavItem \"Inputs\"", out _));

        WidgetTarget menu = app.Find("IconButton", "Components");
        Assert.True(menu.Rect.Y + menu.Rect.H <= app.Find("Scroll", "main").Rect.Y);
        menu.Click();
        app.Settle();
        app.Find("NavItem", "Inputs").Click();

        Assert.Equal(2, gallery.Page);
        Assert.Empty(app.Faults);
    }

    [Theory]
    [InlineData(4, "Navigation")]
    [InlineData(7, "Data display")]
    [InlineData(29, "Creative controls")]
    [InlineData(30, "Collaboration")]
    [InlineData(31, "Voice")]
    [InlineData(32, "Boards")]
    public void TheGalleryPagesDrawWithoutAllocating(int page, string heading)
    {
        using GalleryApp gallery = new()
        { Page = page };
        using TestApp app = TestApp.Start(gallery.Frame, 1240, 820);
        Assert.True(app.Find("Heading", heading).Rect.W > 0);
        Assert.True(app.PaintedAnything());
        app.Frame(30);
        app.AssertSteadyStateAllocatesNothing();
        Assert.Empty(app.Faults);
    }

    [Fact]
    public void TheDataPageKeepsEveryPersonInNameOrderAcrossFrames()
    {
        using GalleryApp gallery = new() { Page = 7 };
        using TestApp app = TestApp.Start(gallery.Frame, 1240, 820);
        string[] expected = ["Aiko Tanaka", "Jonas Berg", "Lena Fischer", "Priya Nair", "Tomas Rivera"];
        for (int frame = 0; frame < 3; frame++)
        {
            string[] names = app.Tree.Find("Table \"people\"").Descendants()
                .Where(node => node.Kind == "Text" && !node.Text.Contains('@'))
                .Select(node => node.Text).ToArray();
            Assert.Equal(expected, names);
            Assert.Empty(app.Faults);
            app.Frame();
        }
    }

    [Fact]
    public void TheDarkPickersPageKeepsItsControlsAfterSettling()
    {
        using GalleryApp gallery = new()
        { Page = 15 };
        using TestApp app = TestApp.Start(gallery.Frame, 1240, 820, theme: Theme.Dark);
        app.Frame(35);

        WidgetTarget heading = app.Find("Heading", "Multi-select");
        Assert.Empty(app.Faults);
        Assert.True(heading.Rect.W > 0, "the pickers page vanished in the dark theme");
    }
}
