namespace CuiSharp;

/// <summary>Platform-dependent keyboard modifiers, resolved on the machine running the app.</summary>
public static class KeyMods
{
    /// <summary>Command on macOS, Ctrl elsewhere. Combine with <see cref="Mods.Shift"/> for a primary shortcut.</summary>
    /// <remarks>
    /// This cannot be an enum alias: enum values are compiled into the caller, but the same
    /// assembly may run on Windows, Linux and macOS. Use <c>ui.Shortcut(KeyMods.Primary, Key.K)</c>.
    /// </remarks>
    public static Mods Primary => OperatingSystem.IsMacOS() ? Mods.Super : Mods.Ctrl;
}
