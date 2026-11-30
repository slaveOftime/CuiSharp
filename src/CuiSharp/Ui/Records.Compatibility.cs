namespace CuiSharp;

public partial struct ChartAnnotation
{
    /// <summary>Creates an annotation using the chart's default color.</summary>
    public ChartAnnotation(AnnotationKind Kind, double X, double Y, string? Label, string? Series, bool Accent)
        : this(Kind, X, Y, Label, Series, Accent, Color: default) { }
}

public partial struct TraceResult
{
    /// <summary>Creates a trace result with no hovered link.</summary>
    public TraceResult(bool SelectionChanged, bool ViewChanged, int Hovered)
        : this(SelectionChanged, ViewChanged, Hovered, HoveredLink: -1) { }
}

public partial struct TableColumn
{
    /// <summary>Creates a column that sorts low to high on its first click.</summary>
    public TableColumn(string? Title, Size Width, TextAlign Align, bool Sortable)
        : this(Title, Width, Align, Sortable, DescendingFirst: false) { }
}

public partial struct GridColumn
{
    /// <summary>Creates a column that sorts low to high on its first click.</summary>
    public GridColumn(string? Title, float Width, TextAlign Align, bool Sortable, bool Fixed, int Priority)
        : this(Title, Width, Align, Sortable, Fixed, Priority, DescendingFirst: false) { }
}
