namespace CuiSharp;

/// <summary>An always-open container. Use <c>using</c> to close it, including on exceptions.</summary>
public unsafe ref struct LayoutScope : IDisposable
{
    private nint _ui;

    // The end function comes from the wrapper that opened the container, not from a table of
    // every container this library knows. A table would be one method that names all of them, so
    // every app that opens a box would link every container's end function and the translation
    // unit it lives in. Taken at the call site, an end function is reachable exactly when the
    // wrapper that calls it is — which is the rule the rest of the binding already follows.
    private readonly delegate*<nint, void> _end;

    /// <param name="ui">The frame the container belongs to.</param>
    /// <param name="end">The native call that closes this container, e.g. <c>&amp;Native.BoxEnd</c>.</param>
    /// <param name="name">The wrapper that opened it, for a recorded tree.</param>
    /// <param name="id">The name the app gave it, if any: only a named container is a node.</param>
    /// <param name="nativeId">The id CUI returned for this container, when its begin reports one.</param>
    /// <param name="deriveNamedId">True when CUI derives the id purely from the name (cui_make_id) but returns void.</param>
    /// <param name="state">State the container itself reports, such as a disclosure being open.</param>
    internal LayoutScope(nint ui, delegate*<nint, void> end, string name, string? id = null, uint? nativeId = null, bool deriveNamedId = false, SemanticState state = SemanticState.None)
    {
        _ui = ui;
        _end = end;
        // Recorded widgets are a tree, and the tree is the nesting the app wrote: a widget
        // drawn inside this container is one level deeper than the container itself.
        WidgetRecorder.Push(ui, name, id, nativeId, deriveNamedId, state);
    }

    /// <param name="ui">The frame the container belongs to.</param>
    /// <param name="end">The native call that closes this container.</param>
    /// <param name="name">The wrapper that opened it, for a recorded tree.</param>
    /// <param name="id">The markup id the app gave it: the name a test finds it by.</param>
    /// <param name="nativeId">Explicit id for a container that sets last_id only when it closes.</param>
    /// <param name="deriveNamedId">Use the same name-derived id as native rather than last_id.</param>
    /// <param name="state">State the container itself reports, such as a disclosure being open.</param>
    internal LayoutScope(nint ui, delegate*<nint, void> end, string name, scoped UiText id, uint? nativeId = null, bool deriveNamedId = false, SemanticState state = SemanticState.None)
    {
        _ui = ui;
        _end = end;
        WidgetRecorder.Push(ui, name, id, nativeId, deriveNamedId, state);
    }

    /// <summary>Closes this container. Disposing the same instance again does nothing.</summary>
    public void Dispose()
    {
        nint ui = _ui;
        if (ui == 0)
        {
            return;
        }

        _ui = 0;
        WidgetRecorder.Pop();
        _end(ui);
    }
}

/// <summary>A conditional container. Use <c>using var scope = …; if (scope) { … }</c>.</summary>
public unsafe ref struct OpenScope : IDisposable
{
    private LayoutScope _scope;

    internal OpenScope(nint ui, delegate*<nint, void> end, string name, string? id, bool open, uint? nativeId = null, bool deriveNamedId = false)
    {
        Open = open;
        bool disclosure = IsDisclosure(name);
        // A disclosure reports whether it is open on the node it opened, never on an ancestor:
        // the state belongs to the widget whose begin returned this, not to the nearest
        // container recorded before it.
        SemanticState state = disclosure ? DisclosureState(ui, open) : SemanticState.None;
        _scope = open ? new LayoutScope(ui, end, name, id, nativeId, deriveNamedId, state) : default;
        if (!open && disclosure && !string.IsNullOrEmpty(id))
        {
            // A closed disclosure is still on screen, but CUI built no container for it: record
            // the header itself, with no Expanded bit, and no body below it.
            WidgetRecorder.Note(ui, name, id, SemanticState.None);
        }
    }

    internal OpenScope(nint ui, delegate*<nint, void> end, string name, scoped UiText id, bool open, uint? nativeId = null, bool deriveNamedId = false)
    {
        Open = open;
        bool disclosure = IsDisclosure(name);
        _scope = open
            ? new LayoutScope(ui, end, name, id, nativeId, deriveNamedId,
                disclosure ? DisclosureState(ui, open) : SemanticState.None)
            : default;
        if (!open && disclosure)
        {
            WidgetRecorder.Note(ui, name, id, SemanticState.None);
        }
    }

    /// <summary>
    /// The state a disclosure reports about the header it opened. Native leaves the frame context
    /// disabled only while the body folds shut (<c>cui_data.c</c> and <c>cui_disclosure.c</c>:
    /// <c>if (closing) cui_push_disabled(ui, true)</c> before returning), so a begin that returns a
    /// body while the context is disabled belongs to an app that has already closed it: the header
    /// is neither expanded nor disabled — it is the control that opens the body again.
    /// </summary>
    private static SemanticState DisclosureState(nint ui, bool bodyBuilt) =>
        bodyBuilt && WidgetRecorder.IsEnabled(ui) ? SemanticState.Expanded : SemanticState.None;

    private static bool IsDisclosure(string name) =>
        SemanticRoles.Of(name) == SemanticRole.Disclosure;

    /// <summary>Whether the native container opened and its body should be drawn.</summary>
    public bool Open { get; }

    /// <summary>Tests whether the body should be drawn.</summary>
    public static implicit operator bool(OpenScope scope) => scope.Open;

    /// <summary>Closes the container only if it opened.</summary>
    public void Dispose() => _scope.Dispose();
}
