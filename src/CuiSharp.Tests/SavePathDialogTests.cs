using FactAttribute = CuiSharp.Tests.WindowsFactAttribute;
using TheoryAttribute = CuiSharp.Tests.WindowsTheoryAttribute;

namespace CuiSharp.Tests;

/// <summary>
/// The Save-style picker behind <c>FileDialogKind.OpenOrCreate</c>. The dialog needs a person in
/// front of it, but the flags it is built with and the filter list it reads do not: a picker that
/// asked to replace an existing file, or refused one that is missing, would be the Save dialog this
/// kind exists to avoid, and the flag set is what says which it is.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class SavePathDialogTests
{
    // comdlg32's own OPENFILENAMEW values, written out rather than shared with the code under test:
    // a wrong constant on one side of the assertion is exactly what this test is for.
    private const uint OverwritePrompt = 0x00000002;
    private const uint NoChangeDir = 0x00000008;
    private const uint FileMustExist = 0x00001000;
    private const uint Explorer = 0x00080000;
    private const uint NoTestFileCreate = 0x04000000;

    [Fact]
    public void ThePickerAsksForNeitherAnExistingFileNorAConfirmationToReplaceIt()
    {
        uint flags = CuiSharp.Interop.SavePathDialog.Flags;

        Assert.True((flags & OverwritePrompt) == 0, $"OFN_OVERWRITEPROMPT is set (options 0x{flags:X8})");
        Assert.True((flags & FileMustExist) == 0, $"OFN_FILEMUSTEXIST is set (options 0x{flags:X8})");

        // OFN_NOTESTFILECREATE is what makes a name that does not exist usable: without it the dialog
        // creates the file to see whether it could, and the app only wanted to read it afterwards.
        Assert.True((flags & NoTestFileCreate) != 0, $"OFN_NOTESTFILECREATE is not set (options 0x{flags:X8})");
        Assert.True((flags & Explorer) != 0, $"OFN_EXPLORER is not set (options 0x{flags:X8})");
        Assert.True((flags & NoChangeDir) != 0, $"OFN_NOCHANGEDIR is not set (options 0x{flags:X8})");
    }

    [Fact]
    public void TheStructIsTheSizeComdlg32IsToldItIs()
    {
        // 152 bytes on x64. comdlg32 trusts lStructSize rather than checking the fields behind it, and
        // no C header pins OPENFILENAMEW: a field added or lost here is a corrupted dialog, so the
        // size is the pin.
        Assert.True(Environment.Is64BitProcess, "CuiSharp's supported desktop RIDs are all 64-bit.");
        Assert.Equal(152, CuiSharp.Interop.SavePathDialog.StructSize);
    }

    [Theory]
    [InlineData("Kanban board", "json", "Kanban board\0*.json\0All files\0*.*\0\0")]
    [InlineData(null, "json", "Files\0*.json\0All files\0*.*\0\0")]
    [InlineData("Images", "png;jpg", "Images\0*.png;*.jpg\0All files\0*.*\0\0")]
    [InlineData("Images", null, "All files\0*.*\0\0")]
    [InlineData("Images", "", "All files\0*.*\0\0")]
    public void TheFilterListIsTheLabelAndWildcardPairsComdlg32Reads(string? name, string? filter, string expected)
    {
        Assert.Equal(expected, CuiSharp.Interop.SavePathDialog.FilterList(name, filter));
    }
}
