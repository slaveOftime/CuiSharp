using CuiSharp;

namespace CuiSharp.App;

internal static partial class Program
{
    public static int Main(string[] args) => Run(args);

    private static partial int Run(string[] args);

    private static CuiAppOptions CreateWindowOptions() => new()
    {
        Title = "CuiSharp.App",
        Width = 980,
        Height = 780,
        MinWidth = 560,
        MinHeight = 480,
        Accent = Accent.Violet,
        Theme = Theme.Light,
    };
}
