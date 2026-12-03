// The gallery's pages: number, key, sidebar label, and the heading the shell draws above the page.
//
// One table for every tool that walks the gallery by name — snapshots.cs clicks it, page-costs.cs
// dwells on it. The numbers are fixed so a README link, or a row in docs/PERFORMANCE.md, survives a
// page being added. Scrolled marks the pages whose nav item sits below the sidebar's fold and needs
// a wheel before it can be clicked. Heading is how a walk proves the click landed: the overview has
// no shell heading, so it names its own hero instead.
//
// Included, not run: the two tools above use `#:include gallery-pages.cs`. This file has no entry
// point, so tools/format.cs leaves it out of its own workspace list; the including apps format it.

internal sealed record GalleryPage(
    string Number,
    string Key,
    string Label,
    string Heading,
    bool Scrolled);

internal static class GalleryPages
{
    internal static readonly GalleryPage[] All =
    [
        new("01", "overview", "Overview", "Components for dotnet", false),
        new("02", "buttons", "Buttons", "Buttons", false),
        new("03", "inputs", "Inputs", "Inputs", false),
        new("04", "selection", "Selection", "Selection", false),
        new("05", "navigation", "Navigation", "Navigation", false),
        new("06", "overlays", "Overlays", "Overlays", false),
        new("07", "feedback", "Feedback", "Feedback", false),
        new("08", "data", "Data display", "Data display", false),
        new("09", "charts", "Charts", "Charts", false),
        new("10", "studio", "Studio", "Studio", false),
        new("11", "tools", "Tools", "Tools", false),
        new("12", "devtools", "Developer tools", "Developer tools", false),
        new("13", "devtools2", "More developer tools", "More developer tools", false),
        new("14", "actions", "Actions", "Actions", false),
        new("15", "smartinputs", "Smart inputs", "Smart inputs", false),
        new("16", "pickers", "Pickers", "Pickers", true),
        new("17", "capture", "Capture", "Capture", true),
        new("18", "disclosure", "Disclosure", "Disclosure", true),
        new("19", "reader", "Reader", "Reader", true),
        new("20", "datagrid", "Data grid", "Filter bar", true),
        new("21", "code", "Code", "Code", true),
        new("22", "social", "Social and media", "Social and media", true),
        new("23", "planning", "Planning", "Planning", true),
        new("24", "morecharts", "More charts", "More charts", true),
        new("25", "motion", "Motion", "Motion", true),
        new("26", "ai", "AI", "AI", true),
        new("27", "audio", "Audio", "Audio", true),
        new("28", "files", "Files", "Files", true),
        new("29", "instruments", "Instruments", "Instruments", true),
        new("30", "creative", "Creative controls", "Creative controls", true),
        new("31", "collab", "Collaboration", "Collaboration", true),
        new("32", "voice", "Voice", "Voice", true),
        new("33", "boards", "Boards", "Boards", true),
    ];
}
