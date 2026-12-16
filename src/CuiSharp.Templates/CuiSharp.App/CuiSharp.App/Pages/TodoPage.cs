using CuiSharp;
using CuiSharp.App.Services;
using CuiSharp.Hosting;

namespace CuiSharp.App.Pages;

/// <summary>Draws the applied todo list and handles requests from the draft composer.</summary>
public sealed class TodoPage(TodoService todos) : Component
{
    public const string PageTitle = "Todos";

    private const int FilterAll = 0;
    private const int FilterOpen = 1;
    private const int FilterDone = 2;

    private static readonly string[] Filters = ["All", "Open", "Done"];

    private readonly TodoComposer _composer = new();

    private int _filter;

    public override string Title => PageTitle;

    protected override void Draw(Ui ui)
    {
        using (ui.Row(new() { Width = Size.Fill, Height = Size.Fill, Justify = Justify.Center }))
        using (ui.Column(new() { Width = Size.Fill, MaxWidth = 640, Height = Size.Fill, Gap = 14 }))
        {
            DrawHeader(ui);
            if (_composer.Draw(ui) is { } request)
            {
                bool accepted = todos.Add(request.Title) is not null;
                _composer.ResolveSubmission(accepted);
                if (accepted)
                {
                    _filter = FilterAll;
                }

                // The header and input were already drawn; ask the host to show the result next frame.
                ui.RequestRedraw();
            }

            ui.Separator();
            DrawItems(ui);
            ui.Separator();
            DrawClearCompleted(ui);
        }
    }

    private void DrawHeader(Ui ui)
    {
        using (ui.Row(new() { Gap = 10, Align = Align.Center }))
        {
            ui.Heading(PageTitle, 2);

            if (todos.OpenCount is 0)
            {
                ui.Badge("All clear", new() { Tone = Tone.Success });
            }
            else
            {
                ui.Badge($"{todos.OpenCount} open", new() { Tone = Tone.Accent });
            }

            ui.Spacer();
            ui.Segmented("filter", Filters, ref _filter, new() { Size = ControlSize.Sm });
        }
    }

    private void DrawItems(Ui ui)
    {
        int shown = 0;

        using (ui.Scroll(new() { Id = "items", Height = Size.Fill, Gap = 4, Pad = 2 }))
        {
            // ui.Keyed indexes IReadOnlyList<T> without boxing an enumerator and scopes each
            // row's widget state to item.Id so duplicate titles never collide.
            foreach (TodoItem? item in ui.Keyed(todos.Items, static item => item.Id))
            {
                if (IsHidden(item))
                {
                    continue;
                }

                shown++;

                using (ui.Row(new() { Gap = 10, Align = Align.Center, PadY = 5 }))
                {
                    bool done = item.Done;
                    if (ui.Checkbox(item.Title, ref done))
                    {
                        todos.Toggle(item.Id);
                    }

                    ui.Spacer();

                    if (item.Done)
                    {
                        ui.Badge("Done", new() { Tone = Tone.Success, Size = ControlSize.Sm });
                    }
                }
            }

            if (shown is 0)
            {
                ui.EmptyState(
                    _filter switch
                    {
                        FilterOpen => "Nothing open",
                        FilterDone => "Nothing done yet",
                        _ => "Nothing to do",
                    },
                    new()
                    {
                        Description = _filter switch
                        {
                            FilterOpen => "Every item is done. Add another, or switch the filter to Done.",
                            FilterDone => "Tick an item and it will appear here.",
                            _ => "Add your first item above.",
                        },
                        Icon = Icons.CircleCheck,
                    });
            }
        }
    }

    private void DrawClearCompleted(Ui ui)
    {
        using (ui.Row(new() { Justify = Justify.End }))
        {
            if (ui.Button("Clear completed", new() { Variant = ButtonVariant.Ghost, Disabled = todos.DoneCount is 0 }))
            {
                todos.ClearCompleted();
            }
        }
    }

    /// <summary>Whether the current filter hides <paramref name="item"/>.</summary>
    private bool IsHidden(TodoItem item) => _filter switch
    {
        FilterOpen => item.Done,
        FilterDone => !item.Done,
        _ => false,
    };
}
