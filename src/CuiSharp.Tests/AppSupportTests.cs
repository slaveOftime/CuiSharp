using CuiSharp.Hosting;
using CuiSharp.Testing;

namespace CuiSharp.Tests;

/// <summary>
/// The pieces an app asks for on day one and used to write itself: what machine am I on, a golden
/// image, and a picker whose flow can be tested without a dialog.
/// </summary>
public class AppSupportTests
{
    [Fact]
    public void DiagnosticsNameTheRendererAndTheAbiFloor()
    {
        string report = CuiDiagnostics.Report().Report();

        Assert.Contains("CuiSharp", report, StringComparison.Ordinal);
        Assert.Contains("backend:", report, StringComparison.Ordinal);
        Assert.Contains("renderer:", report, StringComparison.Ordinal);

        // The floor is a Linux promise; printing it on another OS would be a lie.
        if (OperatingSystem.IsLinux())
        {
            Assert.Contains(CuiNative.LinuxFloor, report, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("glibc floor", report, StringComparison.Ordinal);
        }
    }

    [Fact]
    public unsafe void DestroyingASurfaceReleasesItsRetainedTextBuffers()
    {
        CuiSurface surface = CuiSurface.Create(160, 120);
        surface.BeginFrame();
        string text = "retained text";
        surface.Ui.Input("field", ref text);
        TextFieldPool.Slot slot = surface.Ui.FrameState.Text.Rent(surface.Ui.MakeId("field"), text, 256);
        Assert.True(slot.Buffer is not null);
        surface.EndFrame();

        surface.Dispose();
        Assert.True(slot.Buffer is null);
        surface.Dispose();
    }

    [Fact]
    public void DiagnosticsPreserveThePackagePrereleaseLabel()
    {
        string version = System.Xml.Linq.XDocument.Load(Path.Combine(TestPaths.RepositoryRoot, "Directory.Build.props"))
            .Descendants("Version").Single().Value;
        Assert.Equal(version, CuiDiagnostics.Report().Version);
    }

    [Theory]
    [InlineData(-1, 5)]
    [InlineData(-6, 0)]
    [InlineData(-7, 5)]
    [InlineData(int.MinValue, 4)]
    [InlineData(int.MaxValue, 1)]
    public void SeriesColorsWrapNegativeAndPositiveIndices(int index, int expected)
    {
        Assert.Equal(Color.FromToken(Token.Series1 + expected), Color.Series(index));
    }

    [Fact]
    public void PrimaryShortcutsMatchTheRunningPlatformsModifier()
    {
        using CuiSurface surface = CuiSurface.Create(160, 120);
        Mods primary = OperatingSystem.IsMacOS() ? Mods.Super : Mods.Ctrl;
        surface.KeyDown(Key.K, primary | Mods.Shift);
        surface.BeginFrame();
        Assert.True(surface.Ui.Shortcut(KeyMods.Primary | Mods.Shift, Key.K));
        Assert.False(surface.Ui.Shortcut(KeyMods.Primary, Key.K));
        surface.EndFrame();
        surface.KeyUp(Key.K);
        surface.KeyDown(Key.K, primary == Mods.Super ? Mods.Ctrl : Mods.Super);
        surface.BeginFrame();
        Assert.False(surface.Ui.Shortcut(KeyMods.Primary, Key.K));
        surface.EndFrame();
    }

    [Fact]
    public void AGoldenImageAcceptsItsOwnFrameAndRejectsADifferentOne()
    {
        Counter page = new();
        using TestApp app = TestApp.Start(page);

        string path = Path.Combine(Path.GetTempPath(), $"cui-golden-{Guid.NewGuid():N}.png");
        string? written = null;
        try
        {
            // Nothing to compare against yet: the failure says how to make the file.
            Assert.Contains("CUI_UPDATE_GOLDENS", GoldenPng.Compare(app, path), StringComparison.Ordinal);

            written = app.SavePng();
            File.Copy(written, path);
            Assert.Null(GoldenPng.Compare(app, path));

            // The same frame is accepted, so the comparison has to reject a changed one…
            app.FindButton("Add").Click();
            Assert.NotNull(GoldenPng.Compare(app, path, tolerance: 0, channelTolerance: 0));

            // …and a 100 % tolerance accepts anything, which proves pixels are what is being compared.
            Assert.Null(GoldenPng.Compare(app, path, tolerance: 1.0, channelTolerance: 0));
        }
        finally
        {
            File.Delete(path);
            if (written is not null)
            {
                File.Delete(written);
            }
        }
    }

    [Fact]
    public void APickerUsesTheProviderItWasGiven()
    {
        StubPicker provider = new("/tmp/chosen.csv");

        // A window with no native handle is enough: the provider is what answers.
        CuiWindow window = new(0) { FileDialog = provider };
        FilePickResult result = window.PickFile(new FileDialogOpts { Kind = FileDialogKind.Open });

        Assert.True(result.Picked);
        Assert.Equal("/tmp/chosen.csv", result.Path);
        Assert.Equal(FileDialogKind.Open, provider.LastOptions?.Kind);
        Assert.Same(window, provider.LastWindow);
    }

    [Fact]
    public void AnOpenOrCreatePickAsksCuiForAKindItKnows()
    {
        // OpenOrCreate is the binding's value, not CUI's, and native reads any kind that is not
        // CUI_FILE_SAVE as Open — which would refuse a name that does not exist yet. Where the
        // platform dialog cannot drop the replace prompt, Save is the closest kind CUI has.
        Assert.Equal(FileDialogKind.Save, NativeFileDialogProvider.NativeKind(FileDialogKind.OpenOrCreate));
        Assert.Equal(FileDialogKind.Open, NativeFileDialogProvider.NativeKind(FileDialogKind.Open));
        Assert.Equal(FileDialogKind.Save, NativeFileDialogProvider.NativeKind(FileDialogKind.Save));
        Assert.Equal(FileDialogKind.Folder, NativeFileDialogProvider.NativeKind(FileDialogKind.Folder));
    }

    [Fact]
    public void WithNoProviderAndNoWindowThePickerSaysWhyItFailed()
    {
        // The real provider, asked before there is a window to hang a modal dialog on: a failure an
        // app can print, not an empty string that looks like a cancel.
        FilePickResult result = new CuiWindow(0).PickFile(new FileDialogOpts { Kind = FileDialogKind.Folder });

        Assert.False(result.Picked);
        Assert.True(result.Cancelled);
        Assert.NotNull(result.Error);
        Assert.Contains("no window", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ADesktopPickerCalledOffTheWindowThreadReportsWhyItCannotOpen()
    {
        CuiWindow window = new(0);
        // A pool task could reuse the caller's physical thread after the await yields.
        FilePickResult result = await Task.Factory.StartNew(
            () => window.PickFile(new FileDialogOpts { Kind = FileDialogKind.Folder }),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.False(result.Picked);
        Assert.Contains("window thread", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LinuxPickerOnlyFindsUsableHelpersAndPrefersZenity()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        DirectoryInfo temp = Directory.CreateTempSubdirectory("cui-picker-");
        try
        {
            string zenity = Path.Combine(temp.FullName, "zenity");
            string kdialog = Path.Combine(temp.FullName, "kdialog");
            const string Script = "#!/bin/sh\nexit 1\n";
            File.WriteAllText(zenity, Script);
            File.WriteAllText(kdialog, Script);
            File.SetUnixFileMode(zenity, UnixFileMode.UserRead);

            // Present but not executable: not a helper the dialog can run.
            Assert.Null(Interop.LinuxFileDialog.FindHelper(temp.FullName));

            File.SetUnixFileMode(kdialog, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.Equal("kdialog", Interop.LinuxFileDialog.FindHelper(temp.FullName));

            File.SetUnixFileMode(zenity, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.Equal("zenity", Interop.LinuxFileDialog.FindHelper(temp.FullName));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void APickerResultSaysWhichOfTheThreeThingsHappened()
    {
        Assert.True(FilePickResult.Chosen("a.csv").Picked);
        Assert.Equal("a.csv", FilePickResult.Chosen("a.csv").ToString());

        Assert.True(FilePickResult.CancelledResult.Cancelled);
        Assert.Null(FilePickResult.CancelledResult.Error);
        Assert.Equal("cancelled", FilePickResult.CancelledResult.ToString());

        FilePickResult failed = FilePickResult.Failed("no window yet");
        Assert.Equal("no window yet", failed.Error);
        Assert.Contains("failed:", failed.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A page with one button, so a frame can change between comparisons.</summary>
    private sealed class Counter : Component
    {
        private int _count;

        protected override void Draw(Ui ui)
        {
            using (ui.Column(new Box { Pad = 12, Gap = 8 }))
            {
                ui.Heading("counter", 2);
                if (ui.Button("Add"))
                {
                    _count++;
                }

                ui.Label($"count {_count}");
            }
        }
    }

    /// <summary>A picker that answers without a dialog.</summary>
    private sealed class StubPicker(string path) : IFileDialogProvider
    {
        internal CuiWindow? LastWindow { get; private set; }

        internal FileDialogOpts? LastOptions { get; private set; }

        public FilePickResult Pick(CuiWindow window, FileDialogOpts options)
        {
            LastWindow = window;
            LastOptions = options;
            return FilePickResult.Chosen(path);
        }
    }
}
