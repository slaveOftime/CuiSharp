using CuiSharp.Hosting;
using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// The recorded tree: a test (or an agent) reads which controls a frame drew and how they nest,
/// so these tests assert on the shape rather than on the numbers inside it.
/// </summary>
public class SemanticTreeTests
{
    private sealed class Editor : Component
    {
        public int Saves;

        protected override void Draw(Ui ui)
        {
            using (ui.Card(new() { Id = "editor", Width = Size.Fill, Pad = 12, Gap = 8 }))
            {
                ui.Heading("Note", 3);
                ui.Input("draft", ref Draft, new InputOpts { AutoFocus = true });
                using (ui.Row(new() { Gap = 8 }))
                {
                    if (ui.Button("Save"))
                    {
                        Saves++;
                    }

                    ui.Button("Discard");
                }
            }
        }

        public string Draft = "";
    }

    private sealed class SelfDisabling : Component
    {
        protected override void Draw(Ui ui)
        {
            using (ui.Row(new() { Gap = 8 }))
            {
                ui.Button("Save");
                ui.Button("Publish", new ButtonOpts { Disabled = true });
            }
        }
    }

    private sealed class AnonymousColumns : Component
    {
        protected override void Draw(Ui ui)
        {
            // No id anywhere: nothing to name a container by, so the button is the only node.
            using (ui.Column(new() { Width = Size.Fill, Pad = 8 }))
            {
                using (ui.Column(new() { Gap = 4 }))
                {
                    ui.Button("Save");
                }
            }
        }
    }

    [Fact]
    public void ControlsNestTheWayTheAppDrewThem()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new Editor(), 600, 400);

        string tree = app.Print();
        Assert.Equal(
            """
            Frame
              Card "editor"
                Heading "Note"
                Input "draft"
                Button "Save"
                Button "Discard"
            """.ReplaceLineEndings("\n"),
            tree.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ACardIsFoundByItsIdAndItsControlsByPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new Editor(), 600, 400);

        SemanticNode editor = app.Tree.Find("editor");
        Assert.Equal("Card", editor.Kind);
        Assert.Equal("Card \"editor\" > Button \"Save\"", editor.Find("Save").Path);

        // The card's own rectangle encloses the button inside it: the nesting is real, not
        // just bookkeeping.
        SemanticNode save = editor.Find("Save");
        Assert.InRange(save.Rect.X, editor.Rect.X, editor.Rect.X + editor.Rect.W);
        Assert.InRange(save.Rect.Y, editor.Rect.Y, editor.Rect.Y + editor.Rect.H);
        // Two containers are open around it - the card and the row the buttons share - even
        // though only the card is named and so only the card is a node.
        Assert.Equal(2, save.Depth);
    }

    private sealed class Confirm : Component
    {
        public bool Open = true;

        protected override void Draw(Ui ui)
        {
            // Kept open for the whole draw: a dropped scope closes the dialog immediately.
            using OpenScope dialog = ui.Dialog("confirm", ref Open);
            if (!dialog)
            {
                return;
            }

            ui.Label("Are you sure?");
            if (ui.Button("Delete"))
            {
                Open = false;
            }
        }
    }

    [Fact]
    public void ADialogsControlsAreInsideTheDialog()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new Confirm(), 600, 400);

        // A dialog is opened by its title, not by an option: the title is the node's name.
        SemanticNode dialog = app.Tree.Find("confirm");
        Assert.Equal("Dialog", dialog.Kind);
        SemanticNode delete = dialog.Find("Delete");
        Assert.Equal("Button", delete.Kind);
        Assert.Equal("Dialog \"confirm\" > Button \"Delete\"", delete.Path);
    }

    [Fact]
    public void AContainerWithNoNameDoesNotInventANode()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new AnonymousColumns(), 400, 200);

        // Two unnamed columns and one button: the tree says exactly that much.
        Assert.Equal("Frame\n  Button \"Save\"", app.Print().ReplaceLineEndings("\n"));
        // The depth still records the nesting the app wrote.
        Assert.Equal(2, app.Tree.Find("Save").Depth);
    }

    [Fact]
    public void FindingSomethingThatIsNotTherePrintsTheTree()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new Editor(), 600, 400);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => app.Tree.Find("Export"));
        Assert.Contains("Card \"editor\"", error.Message, StringComparison.Ordinal);
        Assert.Contains("Input \"draft\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTreeOfAFrameDescribesThatFrameOnly()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        bool draws = true;
        using TestApp app = TestApp.Start(ui =>
        {
            if (draws)
            {
                ui.Button("Save");
            }
        }, 400, 200);
        Assert.Contains(app.Tree.Descendants(), n => n.Text == "Save");

        // A frame that draws nothing leaves nothing to find.
        draws = false;
        app.Frame();
        Assert.Empty(app.Tree.Children);
        Assert.Equal("Frame", app.Print());
    }

    /// <summary>
    /// A container ends where its scope ends, not where the next container begins: a heading
    /// drawn after a table has closed belongs to whatever holds the table.
    /// </summary>
    private sealed class CardThenTable : Component
    {
        private static readonly TableColumn[] Columns = [new("Name", 120)];

        protected override void Draw(Ui ui)
        {
            using (ui.Column(new() { Gap = 8 }))
            {
                using (ui.Table("rows", Columns, new TableOpts { Height = 80 }))
                {
                    ui.TableRow(false);
                    ui.TableCellText("NVDA");
                }

                ui.Heading("After the table", 4);
            }
        }
    }

    [Fact]
    public void AControlDrawnAfterAClosedTableIsNotInsideIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new CardThenTable(), 400, 260);

        SemanticNode heading = app.Tree.Find("After the table");
        Assert.Equal("Frame", heading.Parent!.Kind);
        Assert.Equal("Table", app.Tree.Find("Table \"rows\"").Kind);
    }

    /// <summary>Group header rows fold the rows drawn while they are open.</summary>
    private sealed class GroupedTable : Component
    {
        private static readonly TableColumn[] Columns = [new("Name", Size.Px(120)), new("Count", Size.Px(120))];

        public bool Open = true;

        protected override void Draw(Ui ui)
        {
            using (ui.Table("grouped", Columns, new TableOpts { Height = 120 }))
            {
                ui.TableGroupRow(ref Open);
                ui.TableCellText("Fruit");
                ui.TableCellText("2");
                if (Open)
                {
                    ui.TableRow(false);
                    ui.TableCellText("Apple");
                    ui.TableCellText("1");
                    ui.TableRow(false);
                    ui.TableCellText("Pear");
                    ui.TableCellText("1");
                }
            }
        }
    }

    [Fact]
    public void AGroupRowFoldsItsRowsFromTheKeyboard()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        GroupedTable page = new();
        using TestApp app = TestApp.Start(page, 400, 260);

        Assert.True(page.Open);
        Assert.Contains(app.Tree.Descendants(), n => n.Text == "Apple");

        // Tab reaches the group row (the data rows are not selectable), and the disclosure
        // keys fold it: Left closes, Right opens. The rows drawn while it is open leave and
        // return with it.
        app.Key(Key.Tab);
        app.Key(Key.Left);
        Assert.False(page.Open);
        Assert.DoesNotContain(app.Tree.Descendants(), n => n.Text == "Apple");
        Assert.Contains(app.Tree.Descendants(), n => n.Text == "Fruit");

        app.Key(Key.Right);
        Assert.True(page.Open);
        Assert.Contains(app.Tree.Descendants(), n => n.Text == "Apple");
    }

    /// <summary>A tab strip and a segmented control are containers of clickable items.</summary>
    private sealed class TabsAndSegments : Component
    {
        public int Page;
        public int Mode;

        protected override void Draw(Ui ui)
        {
            string[] pages = ["Todos", "Markets"];
            string[] modes = ["Light", "Dark"];
            ui.Tabs("pages", pages, ref Page);

            // The pattern a theme switch is: the control decides, the frame assigns.
            if (ui.Segmented("theme", modes, ref Mode))
            {
                ui.Theme = Mode == 1 ? Theme.Dark : Theme.Light;
            }

            ui.Secondary(ui.Theme == Theme.Dark ? "dark" : "light");
        }
    }

    [Fact]
    public void TheItemsOfATabStripAreControlsOfTheirOwn()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        TabsAndSegments page = new();
        using TestApp app = TestApp.Start(page, 500, 220);

        // The strip is a container holding one control per item, so an item can be named.
        Assert.Equal(
            """
            Frame
              Tabs "pages"
                Tab "Todos"
                Tab "Markets"
              Segmented "theme"
                Segment "Light"
                Segment "Dark"
              Secondary "light"
            """,
            app.Print().ReplaceLineEndings("\n"));

        Assert.True((app.Find("Tab", "Todos").Node.State & SemanticState.Selected) != 0);
        Assert.True((app.Find("Tab", "Markets").Node.State & SemanticState.Selected) == 0);

        app.Find("Tab", "Markets").ClickAndFrame();
        Assert.Equal(1, page.Page);
    }

    [Fact]
    public void ClickingASegmentSwitchesWhatTheAppDraws()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        TabsAndSegments page = new();
        using TestApp app = TestApp.Start(page, 500, 220);

        // The item's id is derived the way CUI derives it, so the click lands on the segment and
        // the widget reports it. A port of that hash that drifts fails here, not in production.
        app.Find("Segment", "Dark").ClickAndFrame();
        Assert.Equal(1, page.Mode);
        Assert.Equal(Theme.Dark, app.Surface.Ui.Theme);

        // ...and the frame that drew it says so.
        app.Frame();
        Assert.Contains(app.Tree.Descendants(), n => n.Text == "dark");
    }

    /// <summary>
    /// A menu draws the button that opens it, so the trigger is the one control a closed menu
    /// shows. It used to record nothing: the trigger had no node, so a scripted session could not
    /// name it and every action behind the menu was unreachable.
    /// </summary>
    private sealed class EffectPicker : Component
    {
        public string Effect = "Bars";

        protected override void Draw(Ui ui)
        {
            // The music sample's effect picker: an icon-only trigger named by its tooltip.
            using OpenScope menu = ui.Menu(Effect, new MenuOpts
            {
                Icon = Icons.Sparkles,
                IconOnly = true,
                Variant = ButtonVariant.Ghost,
            });

            if (!menu)
            {
                return;
            }

            foreach (string name in (string[])["Bars", "Scope"])
            {
                if (ui.MenuItem(name, new MenuItemOpts { Checked = name == Effect }))
                {
                    Effect = name;
                }
            }
        }
    }

    [Fact]
    public void AMenusTriggerIsAControlWhileTheMenuIsClosed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new EffectPicker(), 420, 220);

        // Closed, the frame still names the button that opens the menu - and shows nothing else,
        // because the items are not drawn yet.
        Assert.Equal(
            """
            Frame
              MenuButton "Bars"
            """.ReplaceLineEndings("\n"),
            app.Print().ReplaceLineEndings("\n"));

        SemanticNode trigger = app.Find("MenuButton", "Bars").Node;
        Assert.Equal(SemanticRole.Button, trigger.Role);
        Assert.True(trigger.IsEnabled);
        Assert.Equal(SemanticState.None, trigger.State & SemanticState.Expanded);
        Assert.True(trigger.HasOwnRect);
        Assert.False(trigger.Detached);
        Assert.True(trigger.Rect.W > 0 && trigger.Rect.H > 0);
    }

    [Fact]
    public void ClickingAMenusTriggerOpensItsItemsAndAnItemPicks()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        EffectPicker page = new();
        using TestApp app = TestApp.Start(page, 420, 220);

        // The trigger's id is the id the button builder left as last_id, so the click lands on
        // the button itself and native opens the menu it was refusing to open for a script.
        app.FindUnique("Bars").ClickAndFrame();
        Assert.Equal(
            """
            Frame
              MenuButton "Bars"
              Menu "Bars"
                MenuItem "Bars"
                MenuItem "Scope"
            """.ReplaceLineEndings("\n"),
            app.Print().ReplaceLineEndings("\n"));
        Assert.Equal(SemanticState.Expanded, app.Find("MenuButton", "Bars").Node.State & SemanticState.Expanded);

        // The path "Bars > Bars" walks the Menu container and lands on its MenuItem, not back
        // on the container that shares the item's label.
        Assert.Equal("MenuItem", app.FindUnique("Bars > Bars").Node.Kind);

        // ...and the item behind it is a control like any other.
        app.FindUnique("Scope").ClickAndFrame();
        Assert.Equal("Scope", page.Effect);
    }

    [Fact]
    public void TwoMenusWithTheSameItemLabelKeepTheirOwnItemIdentitiesAndTriggerStates()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        int fileDuplicates = 0, editDuplicates = 0;
        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Row(new() { Gap = 8 }))
            {
                using (OpenScope file = ui.Menu("File"))
                {
                    if (file && ui.MenuItem("Duplicate"))
                    {
                        fileDuplicates++;
                    }
                }

                using (OpenScope edit = ui.Menu("Edit"))
                {
                    if (edit && ui.MenuItem("Duplicate"))
                    {
                        editDuplicates++;
                    }
                }
            }
        }, 420, 220);

        app.FindUnique("Edit").ClickAndFrame();

        // While "Edit" is open, both MenuButton "Edit" and Menu "Edit" are in the tree with
        // the same label; an unprefixed query still resolves uniquely to the actionable trigger.
        SemanticNode openTrigger = app.FindUnique("Edit").Node;
        Assert.Equal("MenuButton", openTrigger.Kind);
        Assert.True(openTrigger.IsEnabled);
        Assert.Equal(SemanticState.Expanded, openTrigger.State & SemanticState.Expanded);

        // The item's id is derived while the popup's id is on the native id stack, so its rect
        // is the item's own (not the trigger's) and clicking it fires Edit's item, not File's.
        SemanticNode item = app.FindUnique("Duplicate").Node;
        Assert.NotEqual(openTrigger.Id, item.Id);
        Assert.NotEqual(openTrigger.Rect, item.Rect);

        app.FindUnique("Duplicate").ClickAndFrame();
        Assert.Equal(0, fileDuplicates);
        Assert.Equal(1, editDuplicates);

        // On the frame right after choosing an item the popup is animating out with disabled
        // pushed for its fading body; the trigger itself sits in the flow and stays enabled
        // while dropping Expanded immediately.
        SemanticNode closingTrigger = app.FindUnique("Edit").Node;
        Assert.True(closingTrigger.IsEnabled);
        Assert.Equal(SemanticState.None, closingTrigger.State & SemanticState.Expanded);
    }

    /// <summary>
    /// A named box, row, column or scroll area must be recorded under the id CUI laid it out
    /// under. A begin that reports no last_id used to leave the container borrowing the previous
    /// widget's id, which made it claim someone else's rectangle.
    /// </summary>
    private sealed class NamedBoxes : Component
    {
        protected override void Draw(Ui ui)
        {
            ui.Button("Before");
            using (ui.Column(new() { Id = "panel", Width = Size.Fill, Pad = 10, Gap = 6 }))
            {
                ui.Button("Inside");
            }

            using (ui.Scroll(new() { Id = "area", Height = Size.Px(60) }))
            {
                ui.Button("Scrolled");
            }
        }
    }

    [Fact]
    public void ANamedBoxReportsItsOwnRectNotTheLastWidgets()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(new NamedBoxes(), 400, 300);

        SemanticNode before = app.Tree.Find("Before");
        SemanticNode panel = app.Tree.Find("panel");
        SemanticNode inside = panel.Find("Inside");
        SemanticNode area = app.Tree.Find("area");

        // Before the identity fix these two pairs were the same rectangle.
        Assert.NotEqual(before.Rect, panel.Rect);
        Assert.NotEqual(before.Rect, area.Rect);
        Assert.True(panel.Rect.W > 0 && panel.Rect.H > 0);
        Assert.True(area.Rect.W > 0 && area.Rect.H > 0);

        // And the rect is the box the app drew: the child sits inside it, the scroll area follows.
        Assert.InRange(inside.Rect.Y, panel.Rect.Y, panel.Rect.Y + panel.Rect.H);
        Assert.True(area.Rect.Y >= panel.Rect.Y + panel.Rect.H);
    }

    [Fact]
    public void ANamedBoxFirstInTheFrameHasARealRectToo()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Box(new() { Id = "first", Width = Size.Fill, Height = Size.Px(50), Pad = 8 }))
            {
                ui.Button("Only");
            }
        }, 300, 160);

        // Nothing has reported an id before this box, so a borrowed last_id was 0 and the box
        // had no rect at all; the id CUI returned for the box itself has one.
        SemanticNode first = app.Tree.Find("first");
        Assert.NotEqual(0u, first.Id);
        Assert.True(first.Rect.W > 0 && first.Rect.H > 0);
    }

    [Fact]
    public void ANamedRowAndANamedCardReportTheirOwnRectToo()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using TestApp app = TestApp.Start(ui =>
        {
            ui.Button("Before");
            using (ui.Row(new() { Id = "line", Width = Size.Fill, Gap = 8 }))
            {
                ui.Button("Inside row");
            }

            using (ui.Card(new() { Id = "tile", Width = Size.Fill, Gap = 4 }))
            {
                ui.Button("Inside card");
            }
        }, 400, 300);

        SemanticNode before = app.Tree.Find("Before");
        foreach (string id in new[] { "line", "tile" })
        {
            SemanticNode container = app.Tree.Find(id);
            SemanticNode inside = container.Find($"Inside {(id == "line" ? "row" : "card")}");

            // The container's rect is the box CUI laid it out under its own id: it has one,
            // and it is not the rect of whatever action widget was drawn before it.
            Assert.True(container.Rect.W > 0 && container.Rect.H > 0);
            Assert.NotEqual(before.Rect, container.Rect);
            Assert.InRange(inside.Rect.Y, container.Rect.Y, container.Rect.Y + container.Rect.H);
        }

        // The row sits between the button and the card, so the rects really are three boxes.
        SemanticNode line = app.Tree.Find("line");
        SemanticNode tile = app.Tree.Find("tile");
        Assert.True(line.Rect.Y >= before.Rect.Y + before.Rect.H);
        Assert.True(tile.Rect.Y >= line.Rect.Y + line.Rect.H);
    }

    [Fact]
    public void BothCardOverloadsRecordTheSameIdentityAndTheClickedOneReportsIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        SemanticNode plain = null!;
        using (TestApp app = TestApp.Start(ui =>
        {
            ui.Button("Before");
            using (ui.Card(new() { Id = "tile", Width = Size.Fill, Gap = 4 }))
            {
                ui.Button("Inside card");
            }
        }, 400, 300))
        {
            plain = app.Tree.Find("tile");
        }

        CardPage page = new();
        using TestApp clicked = TestApp.Start(page, 400, 300);

        // First frame: nothing was clicked, so the scope reports the interaction truthfully.
        Assert.False(page.FirstFrameClicked);
        SemanticNode scoped = clicked.Tree.Find("tile");

        // Same id in the same place through the other overload: the identity CUI gave the card
        // is the same, and so is the box it was laid out in.
        Assert.Equal(plain.Id, scoped.Id);
        Assert.Equal(plain.Rect, scoped.Rect);
        Assert.NotEqual(clicked.Tree.Find("Before").Rect, scoped.Rect);

        // The identity is the card's own, so a click inside its own padding lands on the card:
        // the frame that draws the click reports it. A borrowed id would click the button.
        // (Only a hoverable card tracks interaction; the plain one still records identity.)
        clicked.MoveTo(scoped.Rect.X + scoped.Rect.W / 2f, scoped.Rect.Y + scoped.Rect.H - 6f);
        clicked.Press();
        clicked.Release();
        clicked.Frame();
        Assert.True(page.ClickFrameClicked);
    }

    private sealed class CardPage : Component
    {
        public bool FirstFrameClicked;
        public bool ClickFrameClicked;

        protected override void Draw(Ui ui)
        {
            ui.Button("Before");
            using (ui.Card(new() { Id = "tile", Width = Size.Fill, Gap = 4, Hoverable = true }, out bool clicked))
            {
                if (ui.FrameCount == 1)
                {
                    FirstFrameClicked = clicked;
                }
                else
                {
                    ClickFrameClicked |= clicked;
                }

                ui.Button("Inside card");
            }
        }
    }

    [Fact]
    public void TheSameContainerNameInTwoIdScopesRecordsTwoNativeIds()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        uint scoped = 0;
        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Card(new() { Id = "dup", Width = Size.Fill }))
            {
                ui.Button("outside");
            }

            using (ui.Id(7))
            {
                scoped = ui.MakeId("dup");
                using (ui.Card(new() { Id = "dup", Width = Size.Fill }))
                {
                    ui.Button("inside");
                }
            }
        }, 400, 300);

        SemanticNode first = app.Tree.Find("Card \"dup\"");
        SemanticNode second = app.Tree.Descendants().Last(n => n.Kind == "Card");

        // A name is only an id inside its id scope: CUI seeds the hash with the enclosing ui.Id,
        // and the recorder reads back the id each container was actually laid out under, so the
        // two same-named cards are two identities, each equal to ui.MakeId of its own scope.
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(0u, first.Id);
        Assert.Equal(scoped, second.Id);
    }

    [Fact]
    public void DerivedScopeIdsSurviveUnicodeInterpolatedAndHiddenNames()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        uint unicode = 0, hidden = 0;
        string name = $"布局 {1}";
        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Id(3))
            {
                unicode = ui.MakeId(name);
                using (ui.Scroll(new() { Id = name, Height = Size.Px(60) }))
                {
                    ui.Button("内容");
                }

                hidden = ui.MakeId("可见###stable");
                using (ui.Row(new() { Id = "可见###stable", Width = Size.Fill }))
                {
                    ui.Button("内容2");
                }
            }
        }, 400, 300);

        // The recorder recomputes CUI's derivation for these scopes, so whatever bytes the app
        // named them with - Unicode, interpolated, or the hidden "visible###id" form - the
        // recorded id is exactly the one native used for layout, and the name round-trips.
        SemanticNode scroll = app.Tree.Find(name);
        SemanticNode row = app.Tree.Find("可见###stable");
        Assert.Equal(unicode, scroll.Id);
        Assert.Equal(hidden, row.Id);
        Assert.True(scroll.Rect.W > 0 && row.Rect.W > 0);
    }

    [Fact]
    public void ANodeCarriesWhatAnAccessibilityTreeNeeds()
    {
        Editor page = new()
        { Draft = "Milk" };
        using TestApp app = TestApp.Start(page, 600, 400);

        SemanticNode input = app.Tree.Find("Input \"draft\"");
        Assert.Equal(SemanticRole.TextBox, input.Role);
        Assert.Equal("draft", input.Name);
        Assert.Equal("Milk", input.Value);
        Assert.True(input.IsEnabled);

        SemanticNode save = app.Tree.Find("Button \"Save\"");
        Assert.Equal(SemanticRole.Button, save.Role);
        Assert.Equal("Save", save.Name);
        Assert.Contains("role=button", save.Describe(), StringComparison.Ordinal);

        SemanticAccessibilityNode accessible = app.Tree.ToAccessibility();
        Assert.Equal(SemanticRole.Frame, accessible.Role);
        Assert.Contains(Flatten(accessible), child => child.Role == SemanticRole.TextBox);

        static IEnumerable<SemanticAccessibilityNode> Flatten(SemanticAccessibilityNode node)
        {
            foreach (SemanticAccessibilityNode child in node.Children)
            {
                yield return child;
                foreach (SemanticAccessibilityNode deeper in Flatten(child))
                {
                    yield return deeper;
                }
            }
        }
    }

    [Fact]
    public void AnAutomationScopeNamesTheWidgetAndSurvivesATranslation()
    {
        int clicks = 0;
        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Automation("save:1"))
            {
                if (ui.Button("Save"))
                {
                    clicks++;
                }
            }

            using (ui.Id("row:7"))
            {
                ui.Button("Row");
            }
        }, 300, 160);

        SemanticNode save = app.Find("id:save:1").Node;
        Assert.Equal("Save", save.Text);
        Assert.Equal("save:1", save.AutomationId);
        Assert.Equal("Save", app.Find("role:button Save").Node.Text);

        // `ui.Id` seeds native state and automation with the same stable key.
        Assert.Equal("row:7", app.Find("id:row:7").Node.AutomationId);

        // The explicit id is not a label, so a translated button can still be clicked.
        app.Find("id:save:1").ClickAndFrame();
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void AnIdScopePrefersTheActionableControlAndRefusesTwoEqualOnes()
    {
        using TestApp row = TestApp.Start(ui =>
        {
            ui.Label("save:1");
            using (ui.Id("save:1"))
            using (ui.Card(new() { Id = "card:1" }))
            {
                ui.Label("Row label");
                ui.Button("Delete");
            }
        }, 300, 180);

        Assert.Equal("Button", row.FindById("save:1").Kind);
        Assert.Equal("Delete", row.FindUnique("id:save:1").Text);
        Assert.Equal("Delete", row.FindUnique("role:button card:1 > Delete").Text);
        Assert.Equal("Delete", row.FindUnique("save:1 > Button \"Delete\"").Text);

        using TestApp duplicate = TestApp.Start(ui =>
        {
            using (ui.Id("row:2"))
            {
                ui.Button("Edit");
                ui.Button("Delete");
            }
        }, 300, 180);

        Assert.Throws<InvalidOperationException>(() => duplicate.FindUnique("id:row:2"));
    }

    [Fact]
    public void ReadOnlyInputsAndHandWrittenTextControlsRecordTheirValuesAndStates()
    {
        string ro = "line 1\nline 2";
        string tags = "ui,aot";
        string otp = "42";
        using TestApp app = TestApp.Start(ui =>
        {
            ui.Input("ro", ref ro, new InputOpts { ReadOnly = true });
            ui.TagInput("tags", ref tags);
            ui.OtpInput("otp", ref otp, 6);
        }, 400, 260);

        SemanticNode readOnly = app.Tree.Find("Input \"ro\"");
        Assert.True((readOnly.State & SemanticState.ReadOnly) != 0);
        Assert.Contains("state=enabled, read-only", readOnly.Describe(), StringComparison.Ordinal);
        Assert.Contains("value=\"line 1\\nline 2\"", readOnly.Describe(), StringComparison.Ordinal);

        SemanticNode tagNode = app.Tree.Find("TagInput \"tags\"");
        Assert.Equal(SemanticRole.TextBox, tagNode.Role);
        Assert.Equal("ui,aot", tagNode.Value);

        SemanticNode otpNode = app.Tree.Find("OtpInput \"otp\"");
        Assert.Equal(SemanticRole.TextBox, otpNode.Role);
        Assert.Null(otpNode.Value);
        Assert.True((otpNode.State & SemanticState.Protected) != 0);
        Assert.Equal("42", otp);
    }

    [Fact]
    public void AValueQueryFindsTheFieldEvenWhenItsLabelIsNotTheValue()
    {
        Editor page = new()
        { Draft = "Milk" };
        using TestApp app = TestApp.Start(page, 600, 400);

        Assert.Equal("Input", app.Find("value:Milk").Node.Kind);
        Assert.Equal("Input", app.Find("role:textbox value:Milk").Node.Kind);
        Assert.Equal("Save", app.Find("role:button Save").Node.Text);
    }

    [Fact]
    public void TreeDetailsAddsRoleValueAndStateWithoutChangingThePlainTree()
    {
        Editor page = new()
        { Draft = "Milk" };
        using TestApp app = TestApp.Start(page, 600, 400);

        string plain = app.Print();
        Assert.DoesNotContain("role=", plain, StringComparison.Ordinal);

        string details = app.Print(details: true);
        Assert.Contains("Input \"draft\" role=textbox", details, StringComparison.Ordinal);
        Assert.Contains("value=\"Milk\"", details, StringComparison.Ordinal);
        Assert.Contains("state=enabled", details, StringComparison.Ordinal);
    }

    [Fact]
    public void ADisabledScopeClearsTheEnabledState()
    {
        using TestApp app = TestApp.Start(ui =>
        {
            using (ui.Disabled(true))
            {
                ui.Button("Off");
            }
        }, 300, 160);

        SemanticNode off = app.Tree.Find("Off");
        Assert.False(off.IsEnabled);
        Assert.DoesNotContain("enabled", SemanticStates.Format(off.State), StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckboxRecordsItsValueAndCheckedState()
    {
        bool on = true;
        using TestApp app = TestApp.Start(ui => ui.Checkbox("Enable notifications", ref on), 400, 200);

        SemanticNode checkbox = app.Tree.Find("Enable notifications");
        Assert.Equal(SemanticRole.CheckBox, checkbox.Role);
        Assert.Equal("true", checkbox.Value);
        Assert.True((checkbox.State & SemanticState.Checked) != 0);
        Assert.True(checkbox.IsEnabled);
    }

    [Fact]
    public void RecordingAFrameCostsTheDrawNothing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using CuiSurface surface = CuiSurface.Create(420, 260);
        surface.RecordWidgets = true;
        byte[] pixels = new byte[surface.PixelWidth * surface.PixelHeight * 4];
        Editor page = new();
        DrawFn draw = page.Render;

        // Recording reads a widget's text when the frame ends, not while it is drawn, so what a
        // footer reports (the app's own draw) stays at zero even while a frame is being recorded.
        for (int i = 0; i < 3; i++)
        {
            surface.Draw(draw, pixels);
        }

        // Five batches, median: the first batch of any surface can still carry a warm-up.
        long[] batches = new long[5];
        for (int b = 0; b < batches.Length; b++)
        {
            long reported = 0;
            for (int i = 0; i < 10; i++)
            {
                surface.Draw(draw, pixels);
                reported += surface.LastFrame.AllocatedBytes;
            }
            batches[b] = reported;
        }

        // The snapshot itself is data that outlives the frame, so it allocates — the frame does not.
        Assert.Equal(0, batches.Median());
        Assert.NotEmpty(surface.Widgets);
        Assert.Empty(surface.Faults);
    }

    [Fact]
    public void AButtonItsOwnOptionsDisableRecordsAsDisabled()
    {
        using TestApp app = TestApp.Start(new SelfDisabling(), 320, 200);

        // CUI pushes the option's disabled state for the call and pops it before it returns, so a
        // recording that only asked the context would call this button clickable.
        Assert.Equal(SemanticState.None, app.Find("Button", "Publish").Node.State & SemanticState.Enabled);
        Assert.NotEqual(SemanticState.None, app.Find("Button", "Save").Node.State & SemanticState.Enabled);
    }
}
