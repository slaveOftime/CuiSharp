namespace CuiSharp.App.Services;

/// <summary>One item on the list.</summary>
public sealed record TodoItem(int Id, string Title, bool Done);

/// <summary>
/// Domain rules for the todo list, independent of CuiSharp so tests run without a window.
/// </summary>
public sealed class TodoService
{
    private readonly List<TodoItem> _items =
    [
        new(1, "Sketch the onboarding flow", Done: false),
        new(2, "Review the theme tokens", Done: false),
        new(3, "Ship release 0.1", Done: false),
    ];

    private int _nextId = 4;

    /// <summary>Every item, oldest first.</summary>
    public IReadOnlyList<TodoItem> Items => _items;

    /// <summary>How many items are done.</summary>
    public int DoneCount => _items.Count - OpenCount;

    /// <summary>How many items are still open.</summary>
    public int OpenCount
    {
        get
        {
            int open = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                if (!_items[i].Done)
                {
                    open++;
                }
            }

            return open;
        }
    }

    /// <summary>Adds an item. Blank titles are ignored and return null.</summary>
    public TodoItem? Add(string title)
    {
        string? trimmed = title?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        TodoItem item = new(_nextId++, trimmed, Done: false);
        _items.Add(item);
        return item;
    }

    /// <summary>Flips an item and returns its new state, or null when the id is unknown.</summary>
    public bool? Toggle(int id)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Id != id)
            {
                continue;
            }

            TodoItem updated = _items[i] with { Done = !_items[i].Done };
            _items[i] = updated;
            return updated.Done;
        }

        return null;
    }

    /// <summary>Removes every completed item and returns how many were removed.</summary>
    public int ClearCompleted() => _items.RemoveAll(item => item.Done);
}
