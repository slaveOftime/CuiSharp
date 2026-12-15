// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@0.6.0-preview.8
#:package JAJ.Packages.MiniAudioEx@4.0.1
#:package TagLibSharp@2.3.0
#:package StbImageSharp@2.30.16
// miniaudio's Windows build links the VC++ runtime; Windows Sandbox does not
// carry it, so the redistributable is published beside the app.
#:package NtvLibs.MSVCP.vcruntime140.runtime.win-x64@14.42.34430

// The properties below are what make `dotnet publish music.cs -c Release -o .`
// leave one native executable beside this file, with no .NET runtime on the
// target. The player is miniaudio, so the same source runs on Windows, macOS and
// Linux and reads MP3, FLAC, WAV and AIFF. Its native libraries travel with it as
// sidecars: `miniaudioex.dll` (or the platform's .so/.dylib) and, on Windows,
// `vcruntime140.dll`. NativeAOT cannot bundle a native library into the image.
// The size profile, including the diagnostics below, comes from CuiSharp.Size.targets.
#:property TargetFramework=net11.0
#:property PublishAot=true
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property OutputType=WinExe
#:property ApplicationIcon=music.ico
#:property NoWarn=CA2266

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CuiSharp;
using CuiSharp.Hosting;
using MiniAudioEx.Core.AdvancedAPI;
using MiniAudioEx.Native;
using StbImageSharp;

// ---------------------------------------------------------------------------
// Music — a native CuiSharp player over the folders you point it at.
//
//   run     dotnet run music.cs
//   ship    dotnet publish music.cs -c Release -o .   (add -p:CuiSharpHeadless=true to drive it)
//   drive   dotnet cui tree|png|session -p music.cs
//
// STRUCTURE (top to bottom)
//   Entry            Store.Load -> CuiApp.Run -> SyncPreferences / Flush
//   MusicApp         frame shell: layout shapes, chrome, shortcuts, persistence
//   AppTheme         the design tokens this app draws with
//   NowPlayingPanel  cover, transport, seek bar, spectrum
//   LyricsView       synced and plain lyrics for the playing track
//   LibraryPanel     search, folder list, track rows
//   Player           queue, transport, position, volume
//   AudioOutput      miniaudio engine, backend fallback, device lifetime
//   Library          folders, scan, filtered queue
//   Scanner          background folder walk
//   Tags / Artwork   metadata and cover extraction
//   ArtCache         decoded covers and their textures
//   Track            one file and its tags
//   Store            preferences and library cache
//   LyricsSearch     LRCLIB lookup, LRC parsing and the lyrics cache
//   Spectrum         the FFT table measured off the decoded file
//   Visualizer       the eight effects
//   SeekBar          the track's own loudness as bars
//   Format / Palette / MusicWin32
//
// CRITICAL
//   - A frame is synchronous; decoding and scanning run through Progressive.
//   - Ui and every scope are ref structs: `using`, never capture, never await.
//   - The audio device opens on the first Play; a machine without one still
//     gets a window, and Player.Error says why it cannot play.
//   - A frame allocates 0 B in steady state: hoist labels and ids.
//   - miniaudio and the VC++ runtime travel beside the executable; NativeAOT
//     cannot bundle a native library into the image.
// ---------------------------------------------------------------------------

Preferences preferences = Store.LoadPreferences();
Library library = new(preferences.Folders);
using Player player = new(preferences);
using MusicApp app = new(library, player, preferences);

int exitCode = CuiApp.Run(app.Options, app.Draw);
app.SyncPreferences();
Store.Flush(preferences, player, library);
return exitCode;

// ---------------------------------------------------------------------------
// The window. Three shapes: the library and the player side by side, the player
// above the library, or a single compact strip/stack once the window gets small.
// ---------------------------------------------------------------------------

internal sealed class MusicApp : IDisposable
{
    private const int MinWindowWidth = 300;
    private const int MinWindowHeight = 150;
    private const float SideBySideWidth = 860f;

    // Below this the side-by-side card drops its tag line so the visualizer
    // keeps its room instead of being squeezed out of the layout.
    private const float TightHeight = 440f;

    private const float VolumeStep = 0.05f;
    private const double SeekStep = 5;

    // The chrome floats over the content as a second stack layer, so it has no
    // height of its own and the panels keep the whole viewport.
    private const float ChromeHeight = 40f;

    private readonly Library _library;
    private readonly Player _player;
    private readonly Preferences _preferences;

    private readonly NowPlayingPanel _nowPlaying;
    private readonly LibraryPanel _libraryPanel;

    private CuiWindow? _window;

    // The window reopens where it was, on the monitor it was on. Its own file, so a preferences
    // write from the frame thread and this one never share a buffer.
    private readonly WindowPlacementStore _placement = new(Path.Combine(Store.Home, "window.txt"));

    private bool _draggingWindow = false;

    private Track? _savedTrack;
    private int _libraryCount = -1;
    private int _summaryTracks = -1;
    private int _summaryFolders = -1;
    private int _summarySeconds = -1;
    private string _summaryText = "";

    public void Dispose() => _nowPlaying.Dispose();

    public MusicApp(Library library, Player player, Preferences preferences)
    {
        _library = library;
        _player = player;
        _preferences = preferences;

        _nowPlaying = new NowPlayingPanel(player, preferences.Visualizer, Save, new ArtCache());
        _libraryPanel = new LibraryPanel(library, player, AddFolder, RemoveFolder);

        Options = new CuiAppOptions
        {
            Title = "Music",
            Width = 350,
            Height = 600,

            // Below this the strip has nothing left to give; the stack takes over
            // above it, so the window can still shrink to a small player.
            MinWidth = MinWindowWidth,
            MinHeight = MinWindowHeight,

            Theme = Theme.Dark,
            Accent = Accent.Violet,
            Renderer = Renderer.Software,

            // Only Windows replaces the system caption; the overlay in Draw is the
            // only way to move the window there. Other platforms keep their caption.
            CustomTitleBar = OperatingSystem.IsWindows(),
            Backdrop = Backdrop.BlurAlways,
            WindowCreated = x => _window = x,
            Placement = _placement.Placement,
            Closed = _placement.Closed,
        };

        _player.Restore(library.Find(preferences.TrackPath), preferences.Position);
    }

    public CuiAppOptions Options { get; }

    public void SyncPreferences() => _preferences.Visualizer = _nowPlaying.VisualizerMode;

    public void Draw(Ui ui)
    {
        _placement.Observe(ui);

        // Half a music library is tagged in a script the bundled faces do not carry, and a folder
        // name can be in another one or carry an emoji. Cached after the first call.
        ui.UseSystemFontFallbacks();

        ui.ApplyAppTheme();

        _player.Pump();
        _player.SetQueue(_library.Queue);
        Resolve();

        Shortcuts(ui);

        Track? trackBefore = _player.Current;
        _nowPlaying.Advance(ui.DeltaTime, _player.IsPlaying);

        (float width, float height) = ui.ViewportSize();

        // A stack lays its children on top of each other and takes the size of
        // the largest one. The panels fill the viewport; the chrome below is a
        // second layer pinned to its top edge, so it costs no layout space.
        using (ui.Box(new Box { Dir = Dir.Stack, Width = Size.Fill, Height = Size.Fill }))
        {
            // A narrow window still has room for the library when it is tall enough
            // to give the player a card and keep a list under it.
            if (width < SideBySideWidth)
            {
                using (ui.Column(new Box { Pad = 0, Width = Size.Fill, Height = Size.Fill }))
                {
                    _nowPlaying.DrawWide(ui);

                    // In the stacked layout the space under the player is either the
                    // library or the lyrics, so the words get the whole card.
                    if (_nowPlaying.LyricsVisible)
                    {
                        using (ui.Box(new Box { PadTop = 8, PadX = 8, Height = Size.Fill, Width = Size.Fill }))
                        {
                            _nowPlaying.DrawLyrics(ui, Size.Fill, Size.Fill);
                        }
                    }
                    else
                    {
                        _libraryPanel.Draw(ui, Size.Fill, Size.Fill, width - 24f, compact: true);
                    }
                }
            }
            else
            {
                DrawSideBySide(ui, width, height);
            }

            if (OperatingSystem.IsWindows())
            {
                using (ui.Row(new Box
                {
                    Id = "window-chrome",
                    Width = Size.Fill,
                    Height = Size.Px(ChromeHeight),
                    Align = Align.Start,
                }))
                {
                    using (ui.TitleBarDragRegion(new Box { Id = "window-drag", Width = Size.Fill, Height = Size.Fill }))
                    { }
                    if (ui.IsWindowHovered)
                    {
                        ui.TitleBarButton(WindowButton.Close);
                    }
                }
            }
        }

        Persist();

        // If a click inside the library changed the active track after the top
        // of the frame, wake immediately so every panel reflects the new track.
        bool trackChanged = !ReferenceEquals(trackBefore, _player.Current);

        // Forty frames a second while the visualizer moves or a track is still
        // being decoded, ten while a scan ticks the badge, one while it rests.
        ui.RequestWakeup(
            _draggingWindow ? 1f / 60f :
            trackChanged ? 0f :
            _player.IsPlaying || _nowPlaying.IsReading || _nowPlaying.IsAnimating ? 1f / 40f :
            _library.IsScanning ? 1f / 10f : 1f);
    }

    private void DrawSideBySide(Ui ui, float width, float height)
    {
        float playerWidth = Math.Clamp(width * 0.38f, 340f, 520f);

        using (ui.Column(new Box { Gap = 10, Width = Size.Fill, Height = Size.Fill }))
        {
            using (ui.Row(new Box { Gap = 12, Width = Size.Fill, Height = Size.Fill, Align = Align.Stretch }))
            {
                using (ui.Column(new() { Gap = 8 }))
                {
                    _nowPlaying.DrawTall(ui, playerWidth, Size.Fill, tight: height < TightHeight);
                    Footer(ui);
                }
                _libraryPanel.Draw(ui, Size.Fill, Size.Fill, width - playerWidth - 44f, compact: true);
            }

        }
    }

    private void Footer(Ui ui)
    {
        int tracks = _library.Count;
        int folders = _library.Folders.Count;
        int seconds = (int)_library.TotalDuration;

        if (tracks != _summaryTracks || folders != _summaryFolders || seconds != _summarySeconds)
        {
            _summaryTracks = tracks;
            _summaryFolders = folders;
            _summarySeconds = seconds;
            _summaryText = Summary(tracks, folders, seconds);
        }

        using (ui.Row(new Box { Align = Align.Center, Gap = 8, PadLeft = 8, PadRight = 4, PadBottom = 4 }))
        {
            ui.Muted(_summaryText);
            ui.Spacer();
            ui.Muted(_library.Status);
        }
    }

    private static string Summary(int tracks, int folders, double duration)
    {
        string trackCount = $"{Format.Count(tracks)} {(tracks == 1 ? "track" : "tracks")}";
        string folderCount = $"{folders} {(folders == 1 ? "folder" : "folders")}";

        return $"{trackCount} · {folderCount} · {Format.Time(duration)}";
    }

    /// <summary>
    /// Transport keys, so the player works without the pointer: Space toggles,
    /// Left and Right seek, and Ctrl with the arrows skips a track or sets the
    /// volume. M mutes, Home starts over, R cycles the playback mode, V the
    /// effect and L the lyrics. A focused text field owns the keyboard and turns
    /// all of this off.
    /// </summary>
    private void Shortcuts(Ui ui)
    {
        if (ui.WantsKeyboard)
        {
            return;
        }

        if (ui.Shortcut((Mods)0, Key.Left))
        {
            _player.Seek(_player.Position - SeekStep);
        }

        if (ui.Shortcut((Mods)0, Key.Right))
        {
            _player.Seek(_player.Position + SeekStep);
        }

        if (ui.Shortcut(Mods.Ctrl, Key.Left))
        {
            _player.Previous();
        }

        if (ui.Shortcut(Mods.Ctrl, Key.Right))
        {
            _player.Next();
        }

        if (ui.Shortcut((Mods)0, Key.Home))
        {
            _player.Seek(0);
        }

        bool volume = false;

        if (ui.Shortcut(Mods.Ctrl, Key.Up))
        {
            _player.Volume += VolumeStep;
            volume = true;
        }

        if (ui.Shortcut(Mods.Ctrl, Key.Down))
        {
            _player.Volume -= VolumeStep;
            volume = true;
        }

        if (ui.Shortcut((Mods)0, Key.M))
        {
            _player.Volume = _player.Volume <= 0.001f ? 0.7f : 0f;
            volume = true;
        }

        if (volume)
        {
            Save();
        }

        if (ui.Shortcut((Mods)0, Key.R))
        {
            _player.CycleMode();
            Save();
        }

        if (ui.Shortcut((Mods)0, Key.V))
        {
            _nowPlaying.VisualizerMode = (_nowPlaying.VisualizerMode + 1) % Visualizer.Count;
            Save();
        }

        if (ui.Shortcut((Mods)0, Key.L))
        {
            _nowPlaying.ToggleLyrics();
            ui.RequestRedraw();
        }
    }

    /// <summary>
    /// On a cold start the cached library may not hold the saved track yet, so
    /// the saved position is tried again whenever the scan brings more in.
    /// </summary>
    private void Resolve()
    {
        if (_player.Current is not null || _preferences.TrackPath.Length == 0)
        {
            return;
        }

        if (_library.Count == _libraryCount)
        {
            return;
        }

        _libraryCount = _library.Count;

        if (_library.Find(_preferences.TrackPath) is { } track)
        {
            _player.Restore(track, _preferences.Position);
        }
    }

    private void Persist()
    {
        if (!ReferenceEquals(_player.Current, _savedTrack))
        {
            _savedTrack = _player.Current;
            Save();
        }

        if (_player.IsPlaying)
        {
            SyncPreferences();
            Store.MaybeSave(_preferences, _player, _library);
        }
    }

    /// <summary>
    /// The OS folder chooser. Modal and blocking, so it runs on the button's click and nowhere
    /// else; a headless surface has no window and nothing to show.
    /// </summary>
    private void AddFolder(Ui ui)
    {
        if (ui.Window is not { } window)
        {
            return;
        }

        FilePickResult pick = window.PickFile(new FileDialogOpts
        {
            Kind = FileDialogKind.Folder,
            Title = "Add a music folder",
        });

        if (pick.Picked && pick.Path.Length > 0)
        {
            _library.AddFolder(pick.Path);
            Save();
        }
        else if (pick.Error is { } error)
        {
            ui.Toast("Could not open the folder chooser", new ToastOpts
            {
                Description = error,
                Tone = Tone.Warning,
            });
        }
    }

    private void RemoveFolder(string folder)
    {
        _library.RemoveFolder(folder);
        Save();
    }

    private void Save()
    {
        SyncPreferences();
        Store.Save(_preferences, _player, _library);
    }
}

internal static class UiExtentions
{
    extension(Ui ui)
    {
        internal bool IsWindowHovered
        {
            get
            {
                if (!OperatingSystem.IsWindows())
                {
                    return false;
                }

                if (ui.Window is not { } window)
                {
                    return false;
                }

                nint hwnd = window.NativeWindow;
                return hwnd != 0
                    && MusicWin32.GetCursorPos(out MusicWin32.Point point) != 0
                    && MusicWin32.WindowFromPoint(point) == hwnd;
            }
        }
    }
}

internal static class AppTheme
{
    private static bool _initialized;

    public static void ApplyAppTheme(this Ui ui)
    {
        ThemeStyle style = ui.Style;

        if (!_initialized)
        {
            ApplyShape(style);
            ApplyTypography(style);
#if !DEBUG
            _initialized = true;
#endif
        }

        if (ui.Theme == Theme.Dark)
        {
            ApplyDarkPalette(style);
        }
        else
        {
            ApplyLightPalette(style);
        }

        ApplyElevation(style);
    }

    private static void ApplyShape(ThemeStyle style)
    {
        style.RadiusControl = 8;
        style.RadiusPanel = 8;
        style.RadiusSurface = 8;
        style.ControlSm = 24;
        style.ControlMd = 28;
        style.ControlLg = 34;
        style.Motion = 1;
    }

    private static void ApplyTypography(ThemeStyle style)
    {
        style.TextXs = 10;
        style.TextSm = 11;
        style.TextBody = 13;
        style.TextLg = 16;
        style.SetHeading(1, 30);
        style.SetHeading(2, 24);
        style.SetHeading(3, 30);
        style.SetHeading(4, 16);
        style.FontScale = 1;
    }

    private static void ApplyLightPalette(ThemeStyle style)
    {
        style[Token.Background] = Color.Rgb(0xF7F6F3);
        style[Token.Surface] = Color.Rgb(0xFFFFFF);
        style[Token.SurfaceRaised] = Color.Rgb(0xFFFFFF);
        style[Token.SurfaceMuted] = Color.Rgb(0xF1F0EE);
        style[Token.Foreground] = Color.Rgb(0x37352F);
        style[Token.TextSecondary] = Color.Rgb(0x615D59);
        style[Token.TextMuted] = Color.Rgb(0x78736F);
        style[Token.Border] = Color.Rgb(0xDFDCD9);
        style[Token.BorderSubtle] = Color.Rgb(0xEDEBE8);
        style[Token.BorderStrong] = Color.Rgb(0xCFCBC6);
        style[Token.Accent] = Color.Rgb(0x2383E2);
        style[Token.AccentStrong] = Color.Rgb(0x1A7AC0);
        style[Token.AccentSubtle] = Color.Rgb(0xEAF3FC);
        style[Token.AccentForeground] = Color.Rgb(0xFFFFFF);
        style[Token.Hover] = Color.Rgba(0x37352F0D);
        style[Token.Active] = Color.Rgba(0x37352F1F);
        style[Token.Scrim] = Color.Rgba(0x37352F1E);
    }

    private static void ApplyDarkPalette(ThemeStyle style)
    {
        style[Token.Background] = Color.Rgba(0x19191855);
        style[Token.Surface] = Color.Rgba(0x20202037);
        style[Token.SurfaceRaised] = Color.Rgba(0x2A2A2847);
        style[Token.SurfaceMuted] = Color.Rgba(0x23232253);
        style[Token.Foreground] = Color.Rgb(0xEDEDEC);
        style[Token.TextSecondary] = Color.Rgb(0xA39E98);
        style[Token.TextMuted] = Color.Rgb(0xAEA9A2);
        style[Token.Border] = Color.Rgba(0x333331A1);
        style[Token.BorderSubtle] = Color.Rgba(0xFFFFFF1C);
        style[Token.BorderStrong] = Color.Rgba(0x4A4A476A);
        style[Token.Accent] = Color.Rgb(0x3EA5E8);
        style[Token.AccentStrong] = Color.Rgb(0x6BBBF0);
        style[Token.AccentSubtle] = Color.Rgb(0x12283A);
        style[Token.AccentForeground] = Color.Rgb(0xFFFFFF);
        style[Token.ControlOn] = Color.Rgba(0x8A66FFF2);
        style[Token.ControlGlyph] = Color.Rgba(0xFFFFFFEE);
        style[Token.ControlTrack] = Color.Rgba(0x353535B7);
        style[Token.ControlTrackHover] = Color.Rgba(0x404040C5);
        style[Token.ControlThumb] = Color.Rgba(0xF5F5F5F9);
        style[Token.ControlThumbOn] = Color.Rgba(0xFFFFFFD3);
        style[Token.Hover] = Color.Rgba(0xFFFFFF0F);
        style[Token.Active] = Color.Rgba(0xFFFFFF1A);
        style[Token.Scrim] = Color.Rgba(0x0000000F);
    }

    private static void ApplyElevation(ThemeStyle style)
    {
        style.SetShadow(Elevation.Resting, 0, new Shadow(y: 0f, blur: 1f, spread: 0f, alpha: 0.06f));
        style.SetShadow(Elevation.Resting, 1, new Shadow(y: 1f, blur: 2f, spread: -1f, alpha: 0.05f));
        style.SetShadow(Elevation.Raised, 0, new Shadow(y: 0f, blur: 2f, spread: 0f, alpha: 0.08f));
        style.SetShadow(Elevation.Raised, 1, new Shadow(y: 4f, blur: 12f, spread: -3f, alpha: 0.1f));
        style.SetShadow(Elevation.Floating, 0, new Shadow(y: 2f, blur: 6f, spread: -1f, alpha: 0.1f));
        style.SetShadow(Elevation.Floating, 1, new Shadow(y: 14f, blur: 40f, spread: -12f, alpha: 0.18f));
    }
}

// ---------------------------------------------------------------------------
// The player card: the visualizer, what is playing, and the transport.
// ---------------------------------------------------------------------------

internal sealed class NowPlayingPanel(Player player, int visualizer, Action save, ArtCache art) : IDisposable
{
    private const float TimeWidth = 44f;

    private readonly Visualizer _visualizer = new(visualizer);
    private readonly SeekBar _seek = new(player);
    private readonly LyricsView _lyrics = new(player);

    // The decode publishes a preview as rows become available, so the spectrum appears while
    // the rest of the track is still being read; Progressive keeps it off the frame thread,
    // cancels it when the track changes and keeps the window awake until it settles.
    private readonly Progressive<Spectrum> _spectrum = new() { FrameRate = 40, Name = "spectrum" };
    private string _spectrumPath = "";

    private string _positionText = "0:00";
    private string _durationText = "0:01";
    private int _lastSecond = -1;
    private int _lastDuration = -1;

    public bool IsReading => _spectrum.IsRunning || art.IsLoading;

    public bool IsAnimating => _lyrics.IsAnimating;

    public bool LyricsVisible { get; private set; }

    public void Dispose()
    {
        _spectrum.Dispose();
        _lyrics.Dispose();
    }

    public int VisualizerMode
    {
        get => _visualizer.Mode;
        set => _visualizer.Mode = value;
    }

    public void ToggleLyrics() => LyricsVisible = !LyricsVisible;

    public void Advance(float delta, bool playing)
    {
        Spectrum? spectrum = Listening();

        _visualizer.Advance(spectrum, player.Position, player.Duration, delta, playing);
        _seek.Spectrum = spectrum;
        _lyrics.Advance(LyricsVisible, delta, playing);
    }

    /// <summary>
    /// The spectrum for the current track: the cached table when there is one,
    /// otherwise a preview that fills in while the track is being measured.
    /// </summary>
    private Spectrum? Listening()
    {
        if (player.Current is not { } track)
        {
            if (_spectrumPath.Length > 0)
            {
                _spectrumPath = "";
                _spectrum.Cancel();
            }

            return null;
        }

        if (track.Path != _spectrumPath)
        {
            _spectrumPath = track.Path;
            double startAt = player.Position;
            Spectrum.TryGetCached(track.Path, out Spectrum? cached);

            _spectrum.Restart(
                (token, publish) =>
                {
                    Spectrum? spectrum = Spectrum.Load(track.Path, track.Duration, startAt, publish, token);
                    if (spectrum is not null)
                    {
                        publish(spectrum);
                    }

                    return Task.CompletedTask;
                },
                initial: cached);
        }

        return _spectrum.Latest;
    }

    public void DrawTall(Ui ui, float width, Size height, bool tight)
    {
        Show(ui);

        using (ui.Column(new()
        {
            Width = Size.Px(width),
            Height = height,
            Gap = 8,
            Dir = Dir.Column,
        }))
        {
            // The visualizer takes every point left over, so a tall window never
            // leaves a dead band below the transport. Lyrics take the same area.
            if (LyricsVisible)
            {
                _lyrics.Draw(ui, Size.Fill, Size.Fill);
            }
            else
            {
                DrawVisualizer(ui, Size.Fill, Size.Fill);
            }

            using (ui.Column(new() { PadX = 8, Gap = 4 }))
            {
                Title(ui, size: 18);

                // A short window gives up the tag line before it gives up the visualizer.
                if (!tight)
                {
                    Meta(ui);
                }

                Progress(ui, Size.Fill, 26f);
            }

            Transport(ui, mini: false);

        }
    }

    /// <summary>A card wider than it is tall: the cover sits beside the text, not above it.</summary>
    public void DrawWide(Ui ui)
    {
        Show(ui);

        using (ui.Column(new Box
        {
            Width = Size.Fill,
            Height = Size.Fit,
            Gap = 2,
        }))
        {
            using (ui.Row(new Box { Width = Size.Fill, Height = Size.Fit, Gap = 14, Align = Align.Stretch }))
            {
                DrawVisualizer(ui, Size.Px(120), Size.Px(120));

                // The tags sit at the top and the seek bar at the bottom of the
                // cover, so the column reads as one block instead of floating.
                using (ui.Column(new Box
                {
                    Width = Size.Fill,
                    Height = Size.Fill,
                    MinWidth = 0,
                    Gap = 4,
                    PadRight = 8,
                    Justify = Justify.Center,
                }))
                {
                    using (ui.Column(new Box { Gap = 2 }))
                    {
                        Title(ui, size: 16);
                        Meta(ui);
                    }

                    Progress(ui, Size.Fill, 22f);
                }
            }

            Transport(ui, mini: false);
        }
    }

    public void DrawLyrics(Ui ui, Size width, Size height) => _lyrics.Draw(ui, width, height);

    /// <summary>Points the visualizer and the seek bar at the track being played.</summary>
    private void Show(Ui ui)
    {
        Track? track = player.Current;

        _visualizer.Hue = track?.Hue ?? 268f;
        _seek.Hue = _visualizer.Hue;
        _seek.Spectrum = Listening();

        Cover cover = art.Get(ui, track);
        _visualizer.Art = cover.Texture;
        _visualizer.ArtWidth = cover.Width;
        _visualizer.ArtHeight = cover.Height;
        _visualizer.Frost = cover.Frost;
    }

    private void DrawVisualizer(Ui ui, Size width, Size height) =>
        _visualizer.Draw(ui, "viz", width, height);

    private void Title(Ui ui, float size)
    {
        ui.Text(player.Current?.Title ?? "Nothing playing", new TextOpts
        {
            Font = Font.Medium,
            Size = size,
            NoWrap = true,
        });

        ui.Text(Subtitle(), new TextOpts
        {
            Size = 12,
            Color = player.Error is null ? Color.TextSecondary : Color.Danger,
            NoWrap = true,
        });
    }

    private void Meta(Ui ui, bool center = false)
    {
        if (player.Current?.Meta is not { Length: > 0 } meta)
        {
            return;
        }

        ui.Text(meta, new TextOpts
        {
            Size = 11,
            Color = Color.TextMuted,
            NoWrap = true,
            Width = center ? Size.Fill : default,
            Align = center ? TextAlign.Center : TextAlign.Start,
        });
    }

    private string Subtitle()
    {
        Track? track = player.Current;

        if (track is null)
        {
            return player.Error ?? "Pick a folder, then a track.";
        }

        // A failed open replaces the credit line rather than trailing it:
        // "A-Lin · 失恋无罪 · Can't play this file" reads like a tag.
        return player.Error ?? track.Credit;
    }

    private void Progress(Ui ui, Size width, float height)
    {
        _seek.Draw(ui, "seek", width, height);

        int duration = Math.Max(1, (int)player.Duration);
        int second = (int)player.Position;

        if (second != _lastSecond)
        {
            _lastSecond = second;
            _positionText = Format.Time(second);
        }

        if (duration != _lastDuration)
        {
            _lastDuration = duration;
            _durationText = Format.Time(duration);
        }

        using (ui.Row(new Box { Gap = 8, Align = Align.Center, Width = width }))
        {
            ui.Text(_positionText, new TextOpts
            {
                Size = 10,
                Tabular = true,
                Color = Color.TextMuted,
                Width = Size.Px(TimeWidth),
            });
            ui.Spacer();
            ui.Text(_durationText, new TextOpts
            {
                Size = 10,
                Tabular = true,
                Color = Color.TextMuted,
                Width = Size.Px(TimeWidth),
                Align = TextAlign.Right,
            });
        }
    }

    private void Transport(Ui ui, bool mini)
    {
        if (mini)
        {
            using (ui.Row(new Box
            {
                Align = Align.Center,
                Justify = Justify.Center,
                Gap = 4,
                Width = Size.Fill,
            }))
            {
                Buttons(ui);
                LyricsButton(ui);
                EffectMenu(ui);
                Mute(ui);
            }

            return;
        }

        using (ui.Row(new Box { Align = Align.Center, PadRight = 4, Gap = 4, Width = Size.Fill }))
        {
            Buttons(ui);
            ui.Spacer();
            LyricsButton(ui);
            EffectMenu(ui);
            Volume(ui);
        }
    }

    /// <summary>Shows the lyrics for the playing track in place of the visualizer.</summary>
    private void LyricsButton(Ui ui)
    {
        if (ui.IconButton(Icons.AlignLeft, new ButtonOpts
        {
            Tooltip = LyricsVisible ? "Hide lyrics" : "Show lyrics",
            Shortcut = "L",
            Variant = ButtonVariant.Ghost,
            Selected = LyricsVisible,
            Color = LyricsVisible ? Color.Accent : default,
            Size = ControlSize.Sm,
        }))
        {
            ToggleLyrics();
            ui.RequestRedraw();
        }
    }

    /// <summary>Playback mode, previous, play/pause, next — all icon buttons.</summary>
    private void Buttons(Ui ui)
    {
        PlaybackMode mode = player.Mode;
        string icon = mode is PlaybackMode.Shuffle or PlaybackMode.Off ? Icons.Shuffle : Icons.Repeat;

        string tooltip = mode switch
        {
            PlaybackMode.Shuffle => "Shuffle on · click for repeat all",
            PlaybackMode.RepeatAll => "Repeat all · click for repeat one",
            PlaybackMode.RepeatOne => "Repeat one · click for off",
            _ => "Shuffle and repeat off · click for shuffle",
        };

        if (ui.IconButton(icon, new ButtonOpts
        {
            Tooltip = tooltip,
            Shortcut = "R",
            Size = ControlSize.Sm,
        }))
        {
            player.CycleMode();
            save();
        }

        if (ui.IconButton(Icons.SkipBack, new ButtonOpts
        {
            Tooltip = "Previous",
            Shortcut = "Ctrl Left",
            Size = ControlSize.Sm,
        }))
        {
            player.Previous();
        }

        // A focused transport button reports its own Space activation; otherwise
        // the global shortcut is handled here, so either path toggles only once.
        bool space = ui.Shortcut((Mods)0, Key.Space);
        bool clicked = ui.IconButton(player.IsPlaying ? Icons.Pause : Icons.Play, new ButtonOpts
        {
            Tooltip = player.IsPlaying ? "Pause" : "Play",
            Shortcut = "Space",
            Size = ControlSize.Sm,
            Variant = ButtonVariant.Secondary,
        });

        if (clicked || (space && !ui.WantsKeyboard))
        {
            player.Toggle();
        }

        if (ui.IconButton(Icons.SkipForward, new ButtonOpts
        {
            Tooltip = "Next",
            Shortcut = "Ctrl Right",
            Size = ControlSize.Sm,
        }))
        {
            player.Next();
        }
    }

    /// <summary>The effect picker as an icon button: the active effect is its tooltip.</summary>
    private void EffectMenu(Ui ui)
    {
        using OpenScope menu = ui.Menu(Visualizer.Names[_visualizer.Mode], new MenuOpts
        {
            Icon = Icons.Sparkles,
            IconOnly = true,
            Variant = ButtonVariant.Ghost,
        });

        if (!menu)
        {
            return;
        }

        for (int i = 0; i < Visualizer.Names.Length; i++)
        {
            if (ui.MenuItem(Visualizer.Names[i], new MenuItemOpts { Checked = i == _visualizer.Mode }))
            {
                _visualizer.Mode = i;
                save();
            }
        }
    }

    private void Volume(Ui ui)
    {
        Mute(ui);

        float slider = player.Volume;
        if (ui.Slider("##volume", ref slider, 0f, 1f, new SliderOpts { Width = Size.Px(76) }))
        {
            player.Volume = slider;
            save();
        }
    }

    private void Mute(Ui ui)
    {
        float volume = player.Volume;

        if (ui.IconButton(volume <= 0.001f ? Icons.VolumeX : Icons.Volume2, new ButtonOpts
        {
            Tooltip = volume <= 0.001f ? "Unmute" : "Mute",
            Shortcut = "M",
            Size = ControlSize.Sm,
        }))
        {
            player.Volume = volume <= 0.001f ? 0.7f : 0f;
            save();
        }
    }
}

// ---------------------------------------------------------------------------
// Lyrics for the playing track. The lookup runs off the frame thread and the
// result is cached; synced lines follow the playback position and scroll the
// active line towards the middle of the panel.
// ---------------------------------------------------------------------------

internal sealed class LyricsView(Player player) : IDisposable
{
    private const float LineSize = 14f;
    private const float LineHeight = 1.4f;
    private const float RestLightness = 0.67f;
    private const float RestChroma = 0.035f;
    private const float ActiveLightness = 0.74f;
    private const float ActiveChroma = 0.16f;
    private const float PlainLightness = 0.70f;
    private const float PlainChroma = 0.04f;
    private const float BarWidth = 3f;
    private const float BarMin = 5f;
    private const float BarMax = 18f;
    private const float AttackRate = 14f;
    private const float ReleaseRate = 8f;
    private const float PulseRate = 2.6f;
    private const float Tau = MathF.PI * 2f;

    private readonly Progressive<Lyrics> _load = new() { FrameRate = 20, Name = "lyrics" };

    private bool _visible;
    private bool _playing;
    private float _pulse;
    private Track? _source;
    private int _scrolledActive = -2;
    private Lyrics? _motionSource;
    private float[] _emphasis = [];
    private bool _animating;

    public bool IsAnimating => _animating;

    public void Dispose() => _load.Dispose();

    /// <summary>Starts, cancels or restarts the lookup as the view and track change.</summary>
    public void Advance(bool visible, float delta, bool playing)
    {
        _playing = playing;

        if (!visible)
        {
            if (_visible)
            {
                _visible = false;
                _source = null;
                _scrolledActive = -2;
                _load.Cancel();
            }

            _motionSource = null;
            _emphasis = [];
            _animating = false;
            return;
        }

        if (playing)
        {
            _pulse += Math.Clamp(delta, 0f, 0.1f) * PulseRate;
            if (_pulse >= Tau)
            {
                _pulse -= Tau;
            }
        }

        Track? track = player.Current;

        if (!_visible)
        {
            _visible = true;
            _source = track;
            _scrolledActive = -2;

            if (track is not null)
            {
                Start(track, force: false);
            }
        }
        else if (!ReferenceEquals(track, _source))
        {
            _source = track;
            _scrolledActive = -2;

            if (track is null)
            {
                _load.Cancel();
            }
            else
            {
                Start(track, force: false);
            }
        }

        UpdateMotion(delta);
    }

    private void UpdateMotion(float delta)
    {
        Lyrics? lyrics = _load.Latest;

        if (lyrics is not { Status: LyricsStatus.Found, Synced: true } || lyrics.Lines.Length == 0)
        {
            _motionSource = null;
            _emphasis = [];
            _animating = false;
            return;
        }

        if (!ReferenceEquals(_motionSource, lyrics) || _emphasis.Length != lyrics.Lines.Length)
        {
            _motionSource = lyrics;
            _emphasis = new float[lyrics.Lines.Length];
        }

        int active = ActiveLine(lyrics.Lines);
        float dt = Math.Clamp(delta, 0f, 0.1f);
        float attack = 1f - MathF.Exp(-dt * AttackRate);
        float release = 1f - MathF.Exp(-dt * ReleaseRate);
        bool animating = false;

        for (int i = 0; i < _emphasis.Length; i++)
        {
            float target = i == active ? 1f : 0f;
            float value = _emphasis[i];

            if (value != target)
            {
                value += (target - value) * (target > value ? attack : release);

                if (MathF.Abs(target - value) < 0.008f)
                {
                    value = target;
                }

                _emphasis[i] = value;
            }

            if (value != target)
            {
                animating = true;
            }
        }

        _animating = animating;
    }

    public void Draw(Ui ui, Size width, Size height)
    {
        using (ui.Id("lyrics-panel"))
        using (ui.Box(new Box
        {
            Dir = Dir.Stack,
            Width = width,
            Height = height,
            Bg = Color.Surface,
            Border = 1,
            RadiusTl = 8,
            RadiusTr = 8,
            Gap = 10,
            Clip = true,
        }))
        {
            if (ui.IsWindowHovered)
            {
                Header(ui);
            }
            Body(ui);
        }
    }

    private void Start(Track track, bool force)
    {
        _scrolledActive = -2;
        _load.Restart(async (token, publish) =>
        {
            Lyrics result = await LyricsSearch.FindAsync(track, force, token).ConfigureAwait(false);
            publish(result);
        }, initial: null);
    }

    private void Header(Ui ui)
    {
        using (ui.Row(new Box { Width = Size.Fill, Gap = 8, Align = Align.Center }))
        {
            ui.Spacer();

            if (ui.IconButton(Icons.RefreshCw, new ButtonOpts
            {
                Tooltip = "Search again",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Sm,
                Loading = _load.IsRunning,
                Disabled = player.Current is null,
            }))
            {
                if (player.Current is { } track)
                {
                    Start(track, force: true);
                    ui.RequestRedraw();
                }
            }
        }
    }

    private void Body(Ui ui)
    {
        Track? track = player.Current;

        if (track is null)
        {
            Message(ui, "Nothing playing", "Play a track to search for lyrics.", null);
            return;
        }

        if (_load.IsRunning)
        {
            Loading(ui);
            return;
        }

        if (_load.Error is not null)
        {
            Message(ui, "Couldn't load lyrics", "Check the connection and try again.", "Try again");
            return;
        }

        Lyrics? lyrics = _load.Latest;

        if (lyrics is null)
        {
            Loading(ui);
            return;
        }

        switch (lyrics.Status)
        {
            case LyricsStatus.Found when lyrics.Lines.Length > 0:
                Lines(ui, lyrics);
                break;
            case LyricsStatus.Instrumental:
                Message(ui, "Instrumental", "This track has no lyrics.", "Search again");
                break;
            case LyricsStatus.Failed:
                Message(ui, "Couldn't load lyrics", "Check the connection and try again.", "Try again");
                break;
            default:
                Message(ui, "No lyrics found", "LRCLIB has no match for this track.", "Search again");
                break;
        }
    }

    private void Loading(Ui ui)
    {
        using (ui.Column(new Box
        {
            Width = Size.Fill,
            Height = Size.Fill,
            Align = Align.Center,
            Justify = Justify.Center,
            Gap = 8,
        }))
        {
            ui.Spinner(20);
            ui.Secondary("Searching lyrics…");
        }
    }

    private void Message(Ui ui, string title, string description, string? action)
    {
        using (ui.Column(new Box
        {
            Width = Size.Fill,
            Height = Size.Fill,
            Align = Align.Center,
            Justify = Justify.Center,
            Gap = 8,
            Pad = 16,
        }))
        {
            ui.Icon(Icons.AlignLeft, 22, Color.TextMuted);
            ui.Text(title, new TextOpts
            {
                Font = Font.Medium,
                Size = 14,
                Align = TextAlign.Center,
                Width = Size.Fill,
            });
            ui.Text(description, new TextOpts
            {
                Size = 12,
                Color = Color.TextSecondary,
                Align = TextAlign.Center,
                Width = Size.Fill,
            });

            if (action is not null && ui.Button(action, new ButtonOpts
            {
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Sm,
            }))
            {
                if (player.Current is { } track)
                {
                    Start(track, force: true);
                    ui.RequestRedraw();
                }
            }
        }
    }

    private void Lines(Ui ui, Lyrics lyrics)
    {
        LyricLine[] lines = lyrics.Lines;
        int active = lyrics.Synced ? ActiveLine(lines) : -1;
        int scrollActive = -2;
        RectF scrollRow = default;
        uint topId = ui.MakeId("lyrics-top");
        uint scrollId = ui.MakeId("lyrics-scroll");
        float hue = player.Current?.Hue ?? 268f;
        float breathe = _playing ? MathF.Sin(_pulse) : 0f;
        Color accent = Color.Oklch(ActiveLightness, ActiveChroma, hue);
        Color plain = Color.Oklch(PlainLightness, PlainChroma, hue);

        using (ui.Scroll(new ScrollOpts
        {
            Id = "lyrics-scroll",
            Width = Size.Fill,
            Height = Size.Fill,
            FadeEdges = true,
        }))
        using (ui.Column(new Box { Width = Size.Fill, Gap = 2 }))
        {
            using (ui.Box(new Box { Id = "lyrics-top", Width = Size.Fill, Height = Size.Px(1) }))
            {
            }

            for (int i = 0; i < lines.Length; i++)
            {
                LyricLine line = lines[i];

                if (!lyrics.Synced && line.Text.Length == 0)
                {
                    ui.Gap(8);
                    continue;
                }

                using (ui.Id(i))
                {
                    uint lineId = ui.MakeId("lyric-row");
                    RectF lineRect = lyrics.Synced ? ui.RectOf(lineId) : default;
                    bool current = lyrics.Synced && i == active;

                    if (lyrics.Synced && lineRect.W > 0f && lineRect.H > 0f)
                    {
                        HitRegionResult hit = ui.HitRegion($"lyric-{i}", lineRect, new HitRegionOpts
                        {
                            Label = line.Text,
                            Tooltip = "Play from here",
                            Role = SemanticRole.Button,
                            State = current ? SemanticState.Selected : SemanticState.None,
                        });

                        if (hit.Clicked)
                        {
                            player.Seek(line.At);
                            ui.RequestRedraw();
                        }
                    }

                    if (lyrics.Synced)
                    {
                        float emphasis = i < _emphasis.Length ? _emphasis[i] : 0f;
                        Color color = Color.Oklch(
                            RestLightness + (ActiveLightness - RestLightness) * emphasis,
                            RestChroma + (ActiveChroma - RestChroma) * emphasis,
                            hue);
                        Color bar = emphasis > 0.01f
                            ? accent.WithAlpha(MathF.Min(1f, (0.86f + 0.10f * breathe) * emphasis))
                            : default;
                        float barHeight = BarMin + (BarMax - BarMin) * emphasis + emphasis * breathe;

                        using (ui.Row(new Box
                        {
                            Id = "lyric-row",
                            Width = Size.Fill,
                            Gap = 6,
                            PadX = 6,
                            PadY = 5,
                            Align = Align.Center,
                        }))
                        {
                            using (ui.Box(new Box
                            {
                                Width = Size.Px(BarWidth),
                                Height = Size.Px(barHeight),
                                Radius = BarWidth * 0.5f,
                                Bg = bar,
                            }))
                            {
                            }

                            ui.Text(line.Text, new TextOpts
                            {
                                Size = LineSize,
                                Color = color,
                                LineHeight = LineHeight,
                                Width = Size.Fill,
                            });
                        }
                    }
                    else
                    {
                        using (ui.Box(new Box
                        {
                            Id = "lyric-row",
                            Width = Size.Fill,
                            PadLeft = 15,
                            PadRight = 6,
                            PadY = 5,
                        }))
                        {
                            ui.Text(line.Text, new TextOpts
                            {
                                Size = LineSize,
                                Color = plain,
                                LineHeight = LineHeight,
                            });
                        }
                    }

                    if (current && i != _scrolledActive)
                    {
                        scrollActive = i;
                        scrollRow = lineRect;
                    }
                }
            }
        }

        if (!lyrics.Synced || active == _scrolledActive)
        {
            return;
        }

        if (active < 0)
        {
            ui.ScrollTo("lyrics-scroll", 0f);
            _scrolledActive = active;
            ui.RequestRedraw();
            return;
        }

        if (scrollActive != active)
        {
            return;
        }

        RectF top = ui.RectOf(topId);
        RectF view = ui.RectOf(scrollId);

        if (top.W > 0f && view.H > 0f && scrollRow.H > 0f)
        {
            float contentY = scrollRow.Y - top.Y;
            float target = contentY + scrollRow.H * 0.5f - view.H * 0.5f;
            ui.ScrollTo("lyrics-scroll", MathF.Max(0f, target));
            _scrolledActive = active;
            ui.RequestRedraw();
        }
        else
        {
            // The first layout of a track has no row rectangles yet; ask for
            // the next frame so the active line can be centred.
            ui.RequestRedraw();
        }
    }

    private int ActiveLine(LyricLine[] lines)
    {
        double position = player.Position;
        int active = -1;

        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].At <= position + 0.05)
            {
                active = i;
            }
            else
            {
                break;
            }
        }

        return active;
    }
}

// ---------------------------------------------------------------------------
// The library: search, the folders it reads, and the tracks themselves.
// ---------------------------------------------------------------------------

internal sealed class LibraryPanel(Library library, Player player, Action<Ui> add, Action<string> remove)
{
    private const float RowHeight = 56f;
    private const float SearchMin = 136f;
    private const float SearchMax = 240f;
    private const float SearchCompactMax = 196f;

    private string _query = "";
    private string _badgeText = "";
    private int _badgeCount = -1;
    private int _badgeDone = -1;
    private int _badgeTotal = -1;
    private bool _badgeScanning;
    private bool _badgeWide;

    public void Draw(Ui ui, Size width, Size height, float panelWidth, bool compact)
    {
        bool inlineFolder = library.Folders.Count == 1;

        using (ui.Box(new() { PadTop = 8, PadX = 8, Height = Size.Fill, Width = Size.Fill }))
        using (ui.Column(new() { Elevation = Elevation.Floating, RadiusTl = 8, RadiusTr = 8, Border = 1, Width = width, Height = height, Pad = 8, Gap = 8, Dir = Dir.Column }))
        {
            Header(ui, compact, panelWidth, inlineFolder);
            if (!inlineFolder)
            {
                Chips(ui);
            }

            ui.Separator();
            Tracks(ui);
        }
    }

    private void Header(Ui ui, bool compact, float panelWidth, bool inlineFolder)
    {
        // A single folder pill sits on the header row itself; reserve room for it
        // so the search box never forces a second line.
        float reserved = inlineFolder ? 220f : 140f;
        float searchWidth = Math.Clamp(panelWidth - reserved, SearchMin, compact ? SearchCompactMax : SearchMax);

        using (ui.Row(new Box { Align = Align.Center, Gap = 8 }))
        {
            ui.Icon(Icons.Music, 14, Color.Accent);

            ui.Secondary(Badge(panelWidth >= 480f));

            if (inlineFolder)
            {
                FolderPill(ui, library.Folders[0]);
            }

            if (ui.IconButton(Icons.Plus, new ButtonOpts
            {
                Tooltip = "Add folder",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Sm,
            }))
            {
                add(ui);
            }

            ui.Spacer();

            ui.Search("search", ref _query, new InputOpts
            {
                Placeholder = "Title, artist, album",
                Icon = Icons.Search,
                Clearable = true,
                Size = ControlSize.Sm,
                Width = Size.Px(searchWidth),
            });
        }

        if (_query != library.Query)
        {
            library.Filter(_query);
        }
    }

    private string Badge(bool wide)
    {
        bool scanning = library.IsScanning;
        int done = scanning ? library.Done : 0;
        int total = scanning ? library.Total : 0;
        int count = library.Count;

        if (_badgeText.Length > 0
            && scanning == _badgeScanning
            && done == _badgeDone
            && total == _badgeTotal
            && count == _badgeCount
            && wide == _badgeWide)
        {
            return _badgeText;
        }

        _badgeScanning = scanning;
        _badgeDone = done;
        _badgeTotal = total;
        _badgeCount = count;
        _badgeWide = wide;

        return _badgeText = scanning
            ? $"{done}/{total}"
            : wide
                ? $"{Format.Count(count)} tracks"
                : Format.Count(count);
    }

    private void Chips(Ui ui)
    {
        if (library.Folders.Count == 0)
        {
            return;
        }

        using (ui.Row(new Box { Gap = 6, Wrap = true, Align = Align.Center }))
        {
            foreach (string folder in library.Folders)
            {
                if (FolderPill(ui, folder))
                {
                    return;
                }
            }
        }
    }

    private bool FolderPill(Ui ui, string folder)
    {
        using (ui.Box(new Box
        {
            Dir = Dir.Row,
            Align = Align.Center,
            PadLeft = 8,
            PadRight = 2,
            Gap = 2,
            Bg = Color.SurfaceMuted,
            Radius = 6,
            MinWidth = 0,
            MaxWidth = 220,
        }))
        {
            ui.Text(FolderLabel(folder), new TextOpts
            {
                Size = 11,
                Color = Color.TextSecondary,
                NoWrap = true,
            });

            if (ui.IconButton(Icons.X, new ButtonOpts
            {
                Tooltip = $"Remove {folder}",
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
            }))
            {
                remove(folder);
                return true;
            }
        }

        return false;
    }

    private string FolderLabel(string folder)
    {
        string leaf = Path.GetFileName(folder);
        if (leaf.Length == 0)
        {
            return folder;
        }

        foreach (string other in library.Folders)
        {
            if (!string.Equals(other, folder, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetFileName(other), leaf, StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetFileName(Path.GetDirectoryName(folder) ?? "");
                return parent.Length > 0 ? $"{parent}{Path.DirectorySeparatorChar}{leaf}" : folder;
            }
        }

        return leaf;
    }

    private void Tracks(Ui ui)
    {
        Track[] queue = library.Queue;

        if (queue.Length == 0)
        {
            Empty(ui);
            return;
        }

        using (ui.VirtualList("tracks", queue.Length, RowHeight, Size.Fill, out int first, out int last))
        {
            for (int i = first; i < last && i < queue.Length; i++)
            {
                Row(ui, queue[i]);
            }
        }
    }

    private void Row(Ui ui, Track track)
    {
        bool current = player.Current is { } playing
            && (ReferenceEquals(playing, track)
                || string.Equals(playing.Path, track.Path, StringComparison.OrdinalIgnoreCase));

        bool clicked = ui.ListItem(track.Title, new ListItemOpts
        {
            Subtitle = track.Credit,
            Trailing = track.Length,
            Selected = current,
            Icon = current ? Icons.AudioLines : null,
        });

        if (clicked)
        {
            player.Play(track);
        }
    }

    private void Empty(Ui ui)
    {
        bool hasFolders = library.Folders.Count > 0;

        using (ui.Box(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
        {
            bool requested = ui.EmptyState(hasFolders ? "Nothing matches" : "No music yet", new EmptyOpts
            {
                Description = hasFolders
                    ? "No track here has that title, artist or album."
                    : "Point it at a folder: every MP3, FLAC, WAV or AIFF file under it lands here, tags and all.",
                Icon = Icons.Music,
                Action = hasFolders ? null : "Add folder",
            });

            if (requested)
            {
                add(ui);
            }
        }
    }
}

// ---------------------------------------------------------------------------
// Playback. miniaudio does the decoding; this owns the queue, the transport and
// the state the UI reads, and never blocks a frame.
// ---------------------------------------------------------------------------

/// <summary>The one playback mode the transport exposes at a time.</summary>
internal enum PlaybackMode
{
    Off,
    Shuffle,
    RepeatAll,
    RepeatOne,
}

// ---------------------------------------------------------------------------
// The output device. miniaudio's default backend is tried first, then the older
// platform backends, because Windows Sandbox exposes its host audio through
// waveOut while the default WASAPI endpoint often has no usable device there.
// The device opens lazily on the first Play and stays open until the app exits.
// ---------------------------------------------------------------------------

internal sealed class AudioOutput : IDisposable
{
    private MaEngine? _engine;
    private MaContext? _context;
    private ma_device_id_ptr? _deviceId;

    public MaEngine? Engine => _engine;

    /// <summary>Why there is no engine; null while one is open.</summary>
    public string? Error { get; private set; }

    public bool Ready => _engine is not null;

    public void Open(float volume)
    {
        // The decoder is a sidecar next to the executable; failing that, the OS
        // search path (a system-wide install) is the fallback.
        if (!NativeLibrary.TryLoad("miniaudioex", typeof(MiniAudioNative).Assembly, null, out nint library))
        {
            Error = "Audio library missing";
            return;
        }

        // This is only a probe; the native imports hold their own reference.
        NativeLibrary.Free(library);

        if (TryDefaultEngine(volume))
        {
            return;
        }

        foreach (ma_backend backend in FallbackBackends())
        {
            if (TryBackend(backend, volume))
            {
                return;
            }
        }

        // A machine with no sound card still gets a window; it just cannot play.
        Error = "No audio output";
    }

    public void SetVolume(float volume) => _engine?.SetVolume(volume);

    /// <summary>Called once, after the frame loop has returned.</summary>
    public void Dispose()
    {
        _engine?.Dispose();

        // The engine has stopped using the context and the device id by now.
        if (_deviceId is { } deviceId)
        {
            deviceId.Free();
        }

        _context?.Dispose();
    }

    private bool TryDefaultEngine(float volume)
    {
        MaEngine? engine = null;
        bool ready = false;

        try
        {
            engine = new MaEngine();
            if (engine.Initialize() != ma_result.success)
            {
                return false;
            }

            ready = true;
            engine.SetVolume(volume);
            _engine = engine;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!Ready && engine is not null)
            {
                if (ready)
                {
                    engine.Dispose();
                }
                else
                {
                    engine.Handle.Free();
                }
            }
        }
    }

    private bool TryBackend(ma_backend backend, float volume)
    {
        MaContext? context = null;
        MaEngine? engine = null;
        ma_device_id_ptr? deviceId = null;
        bool contextReady = false;
        bool engineReady = false;

        try
        {
            context = new MaContext();
            if (context.Initialize([backend], context.GetConfig()) != ma_result.success)
            {
                return false;
            }

            contextReady = true;

            deviceId = TryDeviceId(context);

            // Prefer an explicit device: in a sandbox the one visible endpoint is
            // not always marked as the default.
            if (deviceId is not { } id || !TryEngine(context, id, out engine))
            {
                if (deviceId is { } unused)
                {
                    unused.Free();
                }

                deviceId = null;

                if (!TryEngine(context, null, out engine))
                {
                    return false;
                }
            }

            engineReady = true;
            engine!.SetVolume(volume);

            _context = context;
            _deviceId = deviceId;
            _engine = engine;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!Ready)
            {
                if (engine is not null)
                {
                    if (engineReady)
                    {
                        engine.Dispose();
                    }
                    else
                    {
                        engine.Handle.Free();
                    }
                }

                if (context is not null)
                {
                    if (contextReady)
                    {
                        context.Dispose();
                    }
                    else
                    {
                        context.Handle.Free();
                    }
                }

                if (deviceId is { } leftover)
                {
                    leftover.Free();
                }
            }
        }
    }

    private static bool TryEngine(MaContext context, ma_device_id_ptr? deviceId, out MaEngine? engine)
    {
        engine = null;
        MaEngine? candidate = null;
        bool ready = false;

        try
        {
            candidate = new MaEngine();
            ma_engine_config config = candidate.GetConfig();
            config.pContext = context.Handle;
            if (deviceId is { } id)
            {
                config.pPlaybackDeviceID = id;
            }

            if (candidate.Initialize(config) != ma_result.success)
            {
                return false;
            }

            ready = true;
            engine = candidate;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!ready && candidate is not null)
            {
                candidate.Handle.Free();
            }
        }
    }

    private static ma_device_id_ptr? TryDeviceId(MaContext context)
    {
        try
        {
            if (!context.GetDevices(out MaDeviceInfo[]? playback, out _) || playback is not { Length: > 0 })
            {
                return null;
            }

            MaDeviceInfo pick = playback[0];

            foreach (MaDeviceInfo device in playback)
            {
                if (!device.IsDefault)
                {
                    continue;
                }

                pick = device;
                break;
            }

            ma_device_id_ptr id = new(allocate: true);
            if (id.pointer == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                Marshal.StructureToPtr(pick.deviceInfo.id, id.pointer, false);
                return id;
            }
            catch
            {
                id.Free();
                return null;
            }
        }
        catch
        {
            return null;
        }
    }

    private static ma_backend[] FallbackBackends() => OperatingSystem.IsWindows()
        ? [ma_backend.winmm, ma_backend.dsound]
        : OperatingSystem.IsMacOS()
            ? [ma_backend.coreaudio]
            : [ma_backend.pulseaudio, ma_backend.alsa];
}

internal sealed class Player : IDisposable
{
    private readonly Random _random = new();
    private readonly AudioOutput _output = new();

    private MaSound? _sound;
    private bool _soundLoaded;
    private float _volume;

    private Track[] _queue = [];
    private int _index = -1;
    private double _position;
    private double _duration;
    private double _pendingSeek;
    private bool _loaded;
    private bool _playing;
    private bool _wasPlaying;
    private string? _error;

    public Player(Preferences preferences)
    {
        // A state file from the two-button transport can have both enabled;
        // the combined control can only show one, so shuffle wins.
        Shuffle = preferences.Shuffle;
        Repeat = Shuffle ? 0 : Math.Clamp(preferences.Repeat, 0, 2);
        _volume = Math.Clamp(preferences.Volume, 0f, 1f);
    }

    /// <summary>Called once, after the frame loop has returned.</summary>
    public void Dispose()
    {
        Unload();
        _output.Dispose();
    }

    public Track? Current { get; private set; }
    public bool IsPlaying => _playing;
    public double Position => _position;
    public double Duration => _duration > 0 ? _duration : Current?.Duration ?? 0;
    public string? Error => _error ?? _output.Error;
    public bool Shuffle { get; set; }
    public int Repeat { get; set; }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            _output.SetVolume(_volume);
        }
    }

    public PlaybackMode Mode => Shuffle
        ? PlaybackMode.Shuffle
        : Repeat switch
        {
            1 => PlaybackMode.RepeatAll,
            2 => PlaybackMode.RepeatOne,
            _ => PlaybackMode.Off,
        };

    /// <summary>Off → shuffle → repeat all → repeat one → off.</summary>
    public void CycleMode()
    {
        switch (Mode)
        {
            case PlaybackMode.Off:
                Shuffle = true;
                Repeat = 0;
                break;
            case PlaybackMode.Shuffle:
                Shuffle = false;
                Repeat = 1;
                break;
            case PlaybackMode.RepeatAll:
                Shuffle = false;
                Repeat = 2;
                break;
            default:
                Shuffle = false;
                Repeat = 0;
                break;
        }
    }

    /// <summary>Reads the decoder once per frame, so drawing never waits for audio.</summary>
    public void Pump()
    {
        // Nothing is open yet: the restored position is what the UI shows.
        if (!_loaded || _sound is not { } sound)
        {
            return;
        }

        if (_duration <= 0
            && MiniAudioNative.ma_sound_get_length_in_seconds(sound.Handle, out float length) == ma_result.success
            && length > 0f)
        {
            _duration = length;
        }

        if (_pendingSeek > 0 && _duration > 0)
        {
            double target = Math.Clamp(_pendingSeek, 0, Math.Max(0, _duration - 0.25));
            MiniAudioNative.ma_sound_seek_to_second(sound.Handle, (float)target);
            _position = target;
            _pendingSeek = 0;
        }

        bool playing = MiniAudioNative.ma_sound_is_playing(sound.Handle) != 0;

        if (playing
            && MiniAudioNative.ma_sound_get_cursor_in_seconds(sound.Handle, out float cursor) == ma_result.success
            && cursor >= 0f)
        {
            _position = cursor;
        }

        bool atEnd = MiniAudioNative.ma_sound_at_end(sound.Handle) != 0;

        if (atEnd || Finished(playing))
        {
            Advance();
            return;
        }

        _playing = playing;
        _wasPlaying = playing;
    }

    public void SetQueue(Track[] queue)
    {
        if (ReferenceEquals(queue, _queue))
        {
            return;
        }

        _queue = queue;
        _index = Current is null ? -1 : IndexOf(Current);
    }

    public void Play(Track track, double startAt = 0)
    {
        Current = track;
        _index = IndexOf(track);
        _position = Math.Max(0, startAt);
        _duration = track.Duration;
        _pendingSeek = 0;

        Load(track, _position);
    }

    public void Toggle()
    {
        if (Current is null)
        {
            if (_queue.Length > 0)
            {
                Play(_queue[0]);
            }

            return;
        }

        if (!_loaded || _sound is not { } sound)
        {
            // Picking up where the last session stopped, or retrying a failed open.
            Play(Current, _position);
            return;
        }

        if (_playing)
        {
            MiniAudioNative.ma_sound_stop(sound.Handle);
            _playing = false;
            _wasPlaying = false;
            return;
        }

        if (MiniAudioNative.ma_sound_at_end(sound.Handle) != 0)
        {
            Seek(0);
        }

        MiniAudioNative.ma_sound_start(sound.Handle);
        _playing = true;
    }

    private void Stop()
    {
        if (_soundLoaded && _sound is { } sound)
        {
            MiniAudioNative.ma_sound_stop(sound.Handle);
            MiniAudioNative.ma_sound_seek_to_second(sound.Handle, 0f);
        }

        _position = 0;
        _playing = false;
        _wasPlaying = false;
    }

    public void Next(bool manual = true)
    {
        int next = NextIndex(manual);
        if (next >= 0 && next < _queue.Length)
        {
            Play(_queue[next]);
        }
    }

    public void Previous()
    {
        if (_position > 3)
        {
            Seek(0);
            return;
        }

        if (_queue.Length == 0)
        {
            return;
        }

        int previous = _index - 1;
        Play(_queue[previous < 0 ? _queue.Length - 1 : previous]);
    }

    public void Seek(double seconds)
    {
        double limit = Duration;

        if (limit <= 0)
        {
            _position = Math.Max(0, seconds);
            _pendingSeek = _position;
            return;
        }

        _position = Math.Clamp(seconds, 0, Math.Max(0, limit - 0.25));

        if (!_loaded || _sound is not { } sound)
        {
            _pendingSeek = _position;
            return;
        }

        MiniAudioNative.ma_sound_seek_to_second(sound.Handle, (float)_position);
    }

    /// <summary>Restores the selection and position without opening a decoder or audio device.</summary>
    public void Restore(Track? track, double position)
    {
        Unload();
        Current = track;
        _position = Math.Max(0, position);
        _duration = track?.Duration ?? 0;
        _pendingSeek = 0;
        _index = track is null ? -1 : IndexOf(track);
        _error = null;
    }

    private bool Finished(bool playing) => _wasPlaying && !playing && _duration > 0 && _position >= _duration - 0.6;

    private void Load(Track track, double startAt)
    {
        Unload();
        _error = null;
        // A player showing a library or a restored position does not need an output device yet.
        if (!_output.Ready)
        {
            _output.Open(_volume);
        }

        if (_output.Engine is not { } engine)
        {
            return;
        }

        MaSound sound = new();
        ma_sound_flags flags = ma_sound_flags.stream | ma_sound_flags.no_pitch | ma_sound_flags.no_spatialization;
        if (track.Duration > 0)
        {
            flags |= ma_sound_flags.unknown_length;
        }

        // The wide call is what keeps a Chinese album title in its folder name.
        ma_result opened = OperatingSystem.IsWindows()
            ? MiniAudioNative.ma_sound_init_from_file_w(
                engine.Handle, track.Path, flags, default, default, sound.Handle)
            : MiniAudioNative.ma_sound_init_from_file(
                engine.Handle, track.Path, flags, default, default, sound.Handle);

        if (opened != ma_result.success)
        {
            sound.Dispose();
            _error = Explain(opened);
            return;
        }

        _sound = sound;
        _soundLoaded = true;
        _loaded = true;

        if (startAt > 0)
        {
            MiniAudioNative.ma_sound_seek_to_second(sound.Handle, (float)startAt);
        }

        MiniAudioNative.ma_sound_start(sound.Handle);
        _playing = true;
    }

    private void Unload()
    {
        _playing = false;
        _wasPlaying = false;

        if (_sound is not { } sound)
        {
            return;
        }

        if (_soundLoaded)
        {
            MiniAudioNative.ma_sound_stop(sound.Handle);
            MiniAudioNative.ma_sound_uninit(sound.Handle);
            _soundLoaded = false;
        }

        sound.Dispose();
        _sound = null;
        _loaded = false;
    }

    /// <summary>The enum names mean nothing in the UI; say what went wrong instead.</summary>
    private static string Explain(ma_result result) => result switch
    {
        ma_result.does_not_exist or ma_result.access_denied or ma_result.invalid_file => "Can't read this file",
        ma_result.format_not_supported or ma_result.invalid_data => "Can't decode this file",
        ma_result.no_backend or ma_result.no_device => "No audio output",
        _ => "Can't play this file",
    };

    private void Advance()
    {
        if (Current is null)
        {
            return;
        }

        if (Repeat == 2)
        {
            if (!_loaded || _sound is not { } sound)
            {
                Play(Current);
                return;
            }

            Seek(0);
            MiniAudioNative.ma_sound_start(sound.Handle);
            _playing = true;
            _wasPlaying = true;
            return;
        }

        int next = NextIndex(manual: false);
        if (next >= 0 && next < _queue.Length)
        {
            Play(_queue[next]);
        }
        else
        {
            Stop();
        }
    }

    private int NextIndex(bool manual)
    {
        if (_queue.Length == 0)
        {
            return -1;
        }

        if (Shuffle)
        {
            if (_queue.Length == 1)
            {
                return 0;
            }

            int pick;
            do
            {
                pick = _random.Next(_queue.Length);
            }
            while (pick == _index);

            return pick;
        }

        int next = _index + 1;
        if (next < _queue.Length)
        {
            return next;
        }

        return manual || Repeat != 0 ? 0 : -1;
    }

    private int IndexOf(Track track)
    {
        for (int i = 0; i < _queue.Length; i++)
        {
            if (string.Equals(_queue[i].Path, track.Path, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}

// ---------------------------------------------------------------------------
// The library: a folder list, a scan that keeps the last one's answers, and
// the filtered view the UI draws.
// ---------------------------------------------------------------------------

internal sealed class Library
{
    private readonly List<string> _folders = [];

    private Track[] _all = [];
    private Track[] _queue = [];
    private double _totalDuration;
    private volatile string _query = "";
    private volatile string _status = "";
    private volatile bool _scanning;
    private int _done;
    private int _total;
    private int _generation;
    private CancellationTokenSource? _cancel;

    public Library(IEnumerable<string> folders)
    {
        foreach (string folder in folders)
        {
            if (Normalize(folder) is { } path && !_folders.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                _folders.Add(path);
            }
        }

        _all = Store.LoadLibrary();
        _totalDuration = SumDuration(_all);
        Rebuild();

        if (_folders.Count > 0)
        {
            Scan();
        }
    }

    public IReadOnlyList<string> Folders => _folders;
    public Track[] Queue => Volatile.Read(ref _queue);
    public int Count => Volatile.Read(ref _all).Length;
    public bool IsScanning => _scanning;
    public int Done => Volatile.Read(ref _done);
    public int Total => Volatile.Read(ref _total);
    public string Status => _status;
    public string Query => _query;
    public double TotalDuration => Volatile.Read(ref _totalDuration);

    private static double SumDuration(Track[] tracks)
    {
        double total = 0d;
        foreach (Track track in tracks)
        {
            total += track.Duration;
        }

        return total;
    }

    public Track? Find(string path)
    {
        if (path.Length == 0)
        {
            return null;
        }

        foreach (Track? track in Volatile.Read(ref _all))
        {
            if (string.Equals(track.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return track;
            }
        }

        return null;
    }

    public void AddFolder(string folder)
    {
        if (Normalize(folder) is not { } path)
        {
            return;
        }

        if (_folders.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        _folders.Add(path);
        Scan();
    }

    /// <summary>One spelling per folder, so a picked path and a saved one match.</summary>
    private static string? Normalize(string folder)
    {
        try
        {
            string full = Path.GetFullPath(folder);
            string root = Path.GetPathRoot(full) ?? "";

            return full.Length > root.Length ? full.TrimEnd(Path.DirectorySeparatorChar) : full;
        }
        catch
        {
            return null;
        }
    }

    public void RemoveFolder(string folder)
    {
        if (!_folders.Remove(folder))
        {
            return;
        }

        Scan();
    }

    public void Filter(string query)
    {
        query = query.Trim();
        if (query == _query)
        {
            return;
        }

        _query = query;
        Rebuild();
    }

    private void Rebuild()
    {
        Track[] all = Volatile.Read(ref _all);
        string query = _query;

        Track[] next = query.Length == 0
            ? all
            : Array.FindAll(all, track => track.Search.Contains(query, StringComparison.OrdinalIgnoreCase));

        Volatile.Write(ref _queue, next);
    }

    private void Scan()
    {
        string[] folders = _folders.ToArray();
        Track[] cached = Volatile.Read(ref _all);

        if (_cancel is { } previous)
        {
            previous.Cancel();
            previous.Dispose();
        }

        CancellationTokenSource cancel = new();
        _cancel = cancel;

        int generation = ++_generation;
        _scanning = true;
        _status = "reading tags…";
        Volatile.Write(ref _done, 0);
        Volatile.Write(ref _total, 0);

        _ = Task.Run(async () =>
        {
            try
            {
                (Track[]? tracks, bool changed) = await Scanner.ScanAsync(folders, cached, (done, total) =>
                {
                    Volatile.Write(ref _done, done);
                    Volatile.Write(ref _total, total);
                }, cancel.Token);

                if (generation != _generation)
                {
                    return;
                }

                Array.Sort(tracks, TrackOrder.Compare);
                Volatile.Write(ref _totalDuration, SumDuration(tracks));
                Volatile.Write(ref _all, tracks);
                if (changed)
                {
                    Store.SaveLibrary(tracks);
                }

                Rebuild();

                _status = $"{Format.Count(tracks.Length)} tracks · scanned {DateTime.Now:HH:mm}";
            }
            catch (OperationCanceledException)
            {
                // Folders changed under the scan; the new one owns the list.
            }
            catch (Exception error)
            {
                if (generation == _generation)
                {
                    _status = error.Message;
                }
            }
            finally
            {
                if (generation == _generation)
                {
                    _scanning = false;
                }
            }
        });
    }
}

// ---------------------------------------------------------------------------
// The scan: every audio file under the folders, tags read six at a time, and
// files the last scan already measured answered from the cache.
// ---------------------------------------------------------------------------

internal static class Scanner
{
    // miniaudio decodes these; TagLib reads their tags.
    private static readonly string[] Extensions = [".mp3", ".flac", ".wav", ".aiff", ".aif"];

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = System.IO.FileAttributes.ReparsePoint,
        RecurseSubdirectories = true,
    };

    public static async Task<(Track[] Tracks, bool Changed)> ScanAsync(
        string[] folders, Track[] cached, Action<int, int> progress, CancellationToken token)
    {
        Dictionary<string, Track> known = new(cached.Length, StringComparer.OrdinalIgnoreCase);
        foreach (Track track in cached)
        {
            known[track.Path] = track;
        }

        List<FileInfo> files = new(known.Count);

        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", Options))
            {
                if (IsAudio(file.Extension))
                {
                    files.Add(file);
                }
            }
        }

        Track[] tracks = new Track[files.Count];
        int done = 0;
        int changed = files.Count != cached.Length ? 1 : 0;
        progress(0, files.Count);

        await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), new ParallelOptions
        {
            MaxDegreeOfParallelism = 6,
            CancellationToken = token,
        }, (index, cancellation) =>
        {
            (Track? track, bool fresh) = Read(files[index], known, cancellation);
            tracks[index] = track;
            if (fresh)
            {
                Volatile.Write(ref changed, 1);
            }

            progress(Interlocked.Increment(ref done), files.Count);
            return ValueTask.CompletedTask;
        });

        return (tracks, Volatile.Read(ref changed) != 0);
    }

    private static bool IsAudio(string extension)
    {
        foreach (string known in Extensions)
        {
            if (string.Equals(known, extension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static (Track Track, bool Fresh) Read(
        FileInfo file, Dictionary<string, Track> known, CancellationToken token)
    {
        long modified = file.LastWriteTimeUtc.Ticks;

        if (known.TryGetValue(file.FullName, out Track? cached)
            && cached.Size == file.Length
            && cached.Modified == modified)
        {
            return (cached, false);
        }

        (string? fileArtist, string? fileTitle) = Split(file.Name);

        string title = fileTitle;
        string artist = fileArtist;
        string album = file.Directory?.Name ?? "";
        double duration = 0d;
        Details details = default(Details);

        try
        {
            using TagLib.File tags = Tags.Open(file.FullName);

            if (tags.Tag.Title is { Length: > 0 } taggedTitle)
            {
                title = taggedTitle.Trim();
            }

            if (tags.Tag.FirstPerformer is { Length: > 0 } taggedArtist)
            {
                artist = taggedArtist.Trim();
            }

            if (tags.Tag.Album is { Length: > 0 } taggedAlbum)
            {
                album = taggedAlbum.Trim();
            }

            // The decoder is the authority on length; TagLib estimates an MP3
            // without a Xing header from the bitrate, and reads AIFF off by the
            // sample-rate ratio on files ffmpeg writes. The open is cheap and
            // only happens for files the cache has not measured.
            duration = Tags.Seconds(file.FullName);
            if (duration <= 0)
            {
                duration = tags.Properties.Duration.TotalSeconds;
            }

            details = new Details(
                tags.Tag.FirstAlbumArtist?.Trim() ?? "",
                tags.Tag.FirstGenre?.Trim() ?? "",
                tags.Tag.Year,
                tags.Tag.Track,
                (uint)Math.Max(0, tags.Properties.AudioBitrate) * 1000u);
        }
        catch
        {
            // A file whose tags will not read still plays; its name says enough.
            if (duration <= 0)
            {
                duration = Tags.Seconds(file.FullName);
            }
        }

        token.ThrowIfCancellationRequested();
        return (Track.Create(file.FullName, title, artist, album, duration, file.Length, modified, details), true);
    }

    /// <summary>"Artist - Title.mp3" splits on the first dash; anything else is a title.</summary>
    private static (string Artist, string Title) Split(string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        int dash = name.IndexOf(" - ", StringComparison.Ordinal);

        return dash > 0
            ? (name[..dash].Trim(), name[(dash + 3)..].Trim())
            : ("", name.Trim());
    }
}

/// <summary>
/// The one place that knows which concrete TagLib reader to construct. Calling
/// TagLib.File.Create would look the reader up by extension through reflection,
/// and NativeAOT trims those constructors away.
/// </summary>
internal static class Tags
{
    public static TagLib.File Open(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => new TagLib.Mpeg.AudioFile(path),
        ".flac" => new TagLib.Flac.File(path),
        ".wav" => new TagLib.Riff.File(path),
        ".aiff" or ".aif" => new TagLib.Aiff.File(path),
        _ => throw new InvalidOperationException("Unsupported audio file"),
    };

    /// <summary>The decoded length, or 0 when miniaudio will not open the file.</summary>
    public static double Seconds(string path)
    {
        try
        {
            using MaDecoder decoder = new();
            ma_decoder_config config = decoder.GetConfig();

            ma_result opened = OperatingSystem.IsWindows()
                ? decoder.InitializeFromFileW(path, config)
                : decoder.InitializeFromFile(path, config);

            if (opened != ma_result.success)
            {
                return 0;
            }

            if (decoder.GetDataFormat(out _, out _, out uint rate, default, 0) != ma_result.success || rate == 0)
            {
                return 0;
            }

            if (decoder.GetLengthInPCMFrames(out ulong frames) != ma_result.success)
            {
                return 0;
            }

            return frames / (double)rate;
        }
        catch
        {
            return 0;
        }
    }
}

// ---------------------------------------------------------------------------
// Cover art. The picture comes out of the file's own tags through TagLib and is
// decoded by StbImageSharp, so no platform thumbnail or imaging service is
// involved. One cover is on the GPU at a time, because the app only shows the
// track that is playing.
// ---------------------------------------------------------------------------

internal static class Artwork
{
    // A cover this small has no detail left; blown back up it is a soft wash of
    // the album's colours, which is the closest the renderer gets to a blur.
    public const int Frost = 48;

    // Covers are shown at a few hundred points at most. Decoding a 3000-pixel
    // scan to a 3000-pixel texture costs tens of megabytes and a slow upload for
    // detail no window can show.
    private const int MaxSize = 512;

    private const int Limit = 8 << 20;

    /// <summary>The picture decoded to RGBA, plus the 48-pixel copy behind the mini player.</summary>
    public static CoverArt? Load(string trackPath)
    {
        byte[]? picture = Picture(trackPath);
        if (picture is null)
        {
            return null;
        }

        try
        {
            ImageResult image = ImageResult.FromMemory(picture, ColorComponents.RedGreenBlueAlpha);
            if (image.Width <= 0 || image.Height <= 0)
            {
                return null;
            }

            if (image.Data.Length < image.Width * image.Height * 4)
            {
                return null;
            }

            (int width, int height, byte[]? pixels) = Fit(image.Width, image.Height, image.Data);

            return new CoverArt(
                width,
                height,
                pixels,
                Shrink(pixels, width, height, Frost));
        }
        catch
        {
            // A picture TagLib found but StbImageSharp cannot decode still plays.
            return null;
        }
    }

    /// <summary>Box-filter a cover down to the texture size; a small cover keeps its pixels.</summary>
    private static (int Width, int Height, byte[] Pixels) Fit(int width, int height, byte[] pixels)
    {
        if (width <= MaxSize && height <= MaxSize)
        {
            return (width, height, pixels);
        }

        float scale = Math.Min(MaxSize / (float)width, MaxSize / (float)height);
        int toWidth = Math.Max(1, (int)(width * scale));
        int toHeight = Math.Max(1, (int)(height * scale));

        return (toWidth, toHeight, Shrink(pixels, width, height, toWidth, toHeight));
    }

    private static byte[]? Picture(string path)
    {
        try
        {
            using TagLib.File file = Tags.Open(path);

            TagLib.IPicture? first = null;

            foreach (TagLib.IPicture? picture in file.Tag.Pictures)
            {
                if (picture.Type == TagLib.PictureType.FrontCover)
                {
                    byte[]? front = Data(picture);
                    if (front is not null)
                    {
                        return front;
                    }
                }

                first ??= picture;
            }

            return first is null ? null : Data(first);
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? Data(TagLib.IPicture picture)
    {
        byte[]? data = picture.Data?.Data;
        return data is { Length: > 0 } && data.Length <= Limit ? data : null;
    }

    /// <summary>Box-filter the cover down to the glass texture; tiny covers copy their pixels.</summary>
    private static byte[] Shrink(byte[] pixels, int width, int height, int size) =>
        size == width && size == height ? pixels : Shrink(pixels, width, height, size, size);

    private static byte[] Shrink(byte[] pixels, int width, int height, int toWidth, int toHeight)
    {
        byte[] result = new byte[toWidth * toHeight * 4];

        for (int y = 0; y < toHeight; y++)
        {
            int fromY = y * height / toHeight;
            int toY = Math.Max(fromY + 1, (y + 1) * height / toHeight);

            for (int x = 0; x < toWidth; x++)
            {
                int fromX = x * width / toWidth;
                int toX = Math.Max(fromX + 1, (x + 1) * width / toWidth);

                long red = 0, green = 0, blue = 0, alpha = 0, count = 0;

                for (int py = fromY; py < toY; py++)
                {
                    for (int px = fromX; px < toX; px++)
                    {
                        int at = (py * width + px) * 4;
                        red += pixels[at];
                        green += pixels[at + 1];
                        blue += pixels[at + 2];
                        alpha += pixels[at + 3];
                        count++;
                    }
                }

                int to = (y * toWidth + x) * 4;
                result[to] = (byte)(red / count);
                result[to + 1] = (byte)(green / count);
                result[to + 2] = (byte)(blue / count);
                result[to + 3] = (byte)(alpha / count);
            }
        }

        return result;
    }
}

internal readonly record struct CoverArt(int Width, int Height, byte[] Pixels, byte[] Frost);

// ---------------------------------------------------------------------------
// The cover as a texture, kept for the handful of tracks played recently. A
// track with no picture is remembered as such, or every frame would re-read its
// tags looking for one.
//
// Reading the picture and decoding it is tens to hundreds of milliseconds of
// disk and CPU, so it happens on a worker: the first frame after a track change
// draws without art, and the texture appears as soon as the decode is done.
// ---------------------------------------------------------------------------

internal sealed class ArtCache
{
    private const int Keep = 2;

    private readonly Dictionary<string, Cover> _covers = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Queue<string> _order = new();

    // Only the current path can have a pending or finished result. A slow decode can finish
    // after a skip, but its pixels must not accumulate waiting for that track to be revisited.
    private readonly object _gate = new();
    private string? _wanted;
    private bool _ready;
    private CoverArt? _art;

    public ArtCache()
    {
        Thread worker = new(Work) { IsBackground = true, Name = "cover art" };
        worker.Start();
    }

    private void Work()
    {
        while (true)
        {
            string path;

            lock (_gate)
            {
                while (_wanted is null || _ready)
                {
                    Monitor.Wait(_gate);
                }

                path = _wanted;
            }

            CoverArt? art;

            try
            {
                art = Artwork.Load(path);
            }
            catch
            {
                // A picture that defeats the decoder must not stop the worker.
                art = null;
            }

            lock (_gate)
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(path, _wanted))
                {
                    continue;
                }

                _art = art;
                _ready = true;
            }
        }
    }

    public bool IsLoading
    {
        get
        {
            lock (_gate)
            {
                return _wanted is not null;
            }
        }
    }

    public Cover Get(Ui ui, Track? track)
    {
        string? path = track?.Path;
        CoverArt? art;

        lock (_gate)
        {
            Cover cached = default;
            if (path is null || _covers.TryGetValue(path, out cached))
            {
                _wanted = null;
                _ready = false;
                _art = null;
                return cached;
            }

            if (!StringComparer.OrdinalIgnoreCase.Equals(path, _wanted))
            {
                _wanted = path;
                _ready = false;
                _art = null;
                Monitor.Pulse(_gate);
                return default;
            }

            if (!_ready)
            {
                return default;
            }

            art = _art;
            _wanted = null;
            _ready = false;
            _art = null;
        }

        // Cache missing art too: a track with no cover shouldn't be decoded on every frame.
        Cover result = default;
        if (art is { } cover)
        {
            ulong texture = ui.CreateImage(cover.Width, cover.Height, cover.Pixels);
            if (texture != 0)
            {
                ulong frost = ui.CreateImage(Artwork.Frost, Artwork.Frost, cover.Frost);
                result = new Cover(texture, cover.Width, cover.Height, frost);
            }
        }

        _covers[path] = result;
        _order.Enqueue(path);

        while (_order.Count > Keep)
        {
            if (_covers.Remove(_order.Dequeue(), out Cover old))
            {
                if (old.Texture != 0)
                {
                    ui.DestroyImage(old.Texture);
                }

                if (old.Frost != 0)
                {
                    ui.DestroyImage(old.Frost);
                }
            }
        }

        return result;
    }
}

internal readonly record struct Cover(ulong Texture, int Width, int Height, ulong Frost);

// ---------------------------------------------------------------------------
// Model.
// ---------------------------------------------------------------------------

/// <summary>What a file's tags add beyond the artist and album already shown.</summary>
internal readonly record struct Details(string AlbumArtist, string Genre, uint Year, uint TrackNumber, uint Bitrate);

/// <summary>
/// One playable file. The search text, the credit line and the hue all fall out
/// of the tags, so a track looks the same on every run.
/// </summary>
internal sealed record Track(
    string Path, string Title, string Artist, string Album,
    double Duration, long Size, long Modified, Details Details)
{
    public string Search { get; } =
        $"{Artist} {Title} {Album} {System.IO.Path.GetFileNameWithoutExtension(Path)}".ToLowerInvariant();

    public string Meta { get; } = Format.Meta(Details);

    // Both are drawn for every visible row on every frame; computing them once
    // per track keeps the list scrolling without allocating.
    public string Credit { get; } = Format.Credit(Artist, Album);

    public string Length { get; } = Format.Length(Duration);

    public float Hue { get; } = Palette.HueOf(Path);

    public static Track Create(
        string path, string title, string artist, string album,
        double duration, long size, long modified, Details details = default) =>
        new(
            path,
            title.Length > 0 ? title : System.IO.Path.GetFileNameWithoutExtension(path),
            artist,
            album,
            duration,
            size,
            modified,
            details);
}

internal static class TrackOrder
{
    public static readonly Comparison<Track> Compare = static (a, b) =>
    {
        int byArtist = string.Compare(a.Artist, b.Artist, StringComparison.OrdinalIgnoreCase);
        return byArtist != 0 ? byArtist : string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
    };
}

// ---------------------------------------------------------------------------
// What the last session left behind, on disk, so a restart continues.
// ---------------------------------------------------------------------------

internal sealed class Preferences
{
    public string[] Folders { get; set; } = [];
    public float Volume { get; set; } = 0.75f;
    public bool Shuffle { get; set; }
    public int Repeat { get; set; }
    public int Visualizer { get; set; }
    public string TrackPath { get; set; } = "";
    public double Position { get; set; }
}

internal static class Store
{
    private static readonly long SaveEvery = Stopwatch.Frequency * 5;

    private static readonly string Folder = StateFolder();

    private static readonly string StatePath = Path.Combine(Folder, "state.json");
    private static readonly string LibraryPath = Path.Combine(Folder, "library.json");

    // A volume drag, a mode click and a track change can all land in the same
    // second; the file is written from a worker and only the last snapshot
    // matters, so a burst collapses into one write.
    private static readonly Lock Gate = new();
    private static byte[]? _pending;
    private static Task _writer = Task.CompletedTask;

    /// <summary>The app-specific folder under the shared state root.</summary>
    public static string Home => Folder;

    private static string StateFolder()
    {
        string? state = Environment.GetEnvironmentVariable("CUISHARP_STATE_HOME");
        return state is { Length: > 0 }
            ? Path.Combine(state, "CuiMusic")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuiMusic");
    }

    private static long _savedAt;

    public static Preferences LoadPreferences()
    {
        Preferences preferences = new();

        try
        {
            if (!File.Exists(StatePath))
            {
                return preferences;
            }

            using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(StatePath));
            JsonElement root = json.RootElement;

            if (root.TryGetProperty("folders", out JsonElement folders) && folders.ValueKind == JsonValueKind.Array)
            {
                preferences.Folders = [.. folders.EnumerateArray()
                    .Select(folder => folder.GetString())
                    .Where(folder => folder is { Length: > 0 })
                    .Select(folder => folder!)];
            }

            preferences.Volume = ReadNumber(root, "volume", 0.75f);
            preferences.Shuffle = root.TryGetProperty("shuffle", out JsonElement shuffle) && shuffle.GetBoolean();
            preferences.Repeat = (int)ReadNumber(root, "repeat", 0);
            preferences.Visualizer = (int)ReadNumber(root, "visualizer", 0);
            preferences.TrackPath = root.TryGetProperty("track", out JsonElement track) ? track.GetString() ?? "" : "";
            preferences.Position = ReadNumber(root, "position", 0);

        }
        catch
        {
            // A state file from an older build is worth less than a clean start.
        }

        return preferences;
    }

    public static void MaybeSave(Preferences preferences, Player player, Library library)
    {
        long now = Stopwatch.GetTimestamp();
        if (now - _savedAt < SaveEvery)
        {
            return;
        }

        Save(preferences, player, library);
    }

    /// <summary>Snapshots the state and hands the bytes to the writer; never blocks.</summary>
    public static void Save(Preferences preferences, Player player, Library library)
    {
        _savedAt = Stopwatch.GetTimestamp();

        preferences.Folders = [.. library.Folders];
        preferences.Volume = player.Volume;
        preferences.Shuffle = player.Shuffle;
        preferences.Repeat = player.Repeat;
        preferences.TrackPath = player.Current?.Path ?? "";
        preferences.Position = player.Position;

        byte[] bytes;

        try
        {
            using MemoryStream buffer = new();
            using (Utf8JsonWriter json = new(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("v", 1);
                json.WriteNumber("volume", preferences.Volume);
                json.WriteBoolean("shuffle", preferences.Shuffle);
                json.WriteNumber("repeat", preferences.Repeat);
                json.WriteNumber("visualizer", preferences.Visualizer);
                json.WriteString("track", preferences.TrackPath);
                json.WriteNumber("position", preferences.Position);

                json.WriteStartArray("folders");
                foreach (string folder in preferences.Folders)
                {
                    json.WriteStringValue(folder);
                }

                json.WriteEndArray();

                json.WriteEndObject();
            }

            bytes = buffer.ToArray();
        }
        catch
        {
            return;
        }

        lock (Gate)
        {
            _pending = bytes;
            if (!_writer.IsCompleted)
            {
                return;
            }

            _writer = Task.Run(Drain);
        }
    }

    /// <summary>Writes the last snapshot and waits for it, for the end of the session.</summary>
    public static void Flush(Preferences preferences, Player player, Library library)
    {
        Save(preferences, player, library);

        Task writer;
        lock (Gate)
        {
            writer = _writer;
        }

        try
        {
            writer.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // The state is a convenience; a slow disk must not block exit.
        }
    }

    private static void Drain()
    {
        while (true)
        {
            byte[]? bytes;

            lock (Gate)
            {
                bytes = _pending;
                _pending = null;
            }

            if (bytes is null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Folder);
                Write(StatePath, bytes);
            }
            catch
            {
                // Losing the state file must never take the player down with it.
            }
        }
    }

    public static Track[] LoadLibrary()
    {
        try
        {
            if (!File.Exists(LibraryPath))
            {
                return [];
            }

            using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(LibraryPath));

            // Version 2 added the tag details; a cache from before that has to be
            // scanned again rather than shown with half its metadata missing.
            if (!json.RootElement.TryGetProperty("v", out JsonElement version) || version.GetInt32() < 2)
            {
                return [];
            }

            if (!json.RootElement.TryGetProperty("tracks", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            List<Track> tracks = new(list.GetArrayLength());

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 7)
                {
                    continue;
                }

                Details details = item.GetArrayLength() >= 12
                    ? new Details(
                        Text(item[7]),
                        Text(item[8]),
                        (uint)item[9].GetInt64(),
                        (uint)item[10].GetInt64(),
                        (uint)item[11].GetInt64())
                    : default;

                tracks.Add(Track.Create(
                    Text(item[0]),
                    Text(item[1]),
                    Text(item[2]),
                    Text(item[3]),
                    item[4].GetDouble(),
                    item[5].GetInt64(),
                    item[6].GetInt64(),
                    details));
            }

            tracks.Sort(TrackOrder.Compare);
            return [.. tracks];
        }
        catch
        {
            return [];
        }
    }

    public static void SaveLibrary(Track[] tracks)
    {
        try
        {
            Directory.CreateDirectory(Folder);

            using MemoryStream buffer = new();
            using (Utf8JsonWriter json = new(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("v", 2);

                json.WriteStartArray("tracks");
                foreach (Track track in tracks)
                {
                    json.WriteStartArray();
                    json.WriteStringValue(track.Path);
                    json.WriteStringValue(track.Title);
                    json.WriteStringValue(track.Artist);
                    json.WriteStringValue(track.Album);
                    json.WriteNumberValue(track.Duration);
                    json.WriteNumberValue(track.Size);
                    json.WriteNumberValue(track.Modified);
                    json.WriteStringValue(track.Details.AlbumArtist);
                    json.WriteStringValue(track.Details.Genre);
                    json.WriteNumberValue(track.Details.Year);
                    json.WriteNumberValue(track.Details.TrackNumber);
                    json.WriteNumberValue(track.Details.Bitrate);
                    json.WriteEndArray();
                }
                json.WriteEndArray();

                json.WriteEndObject();
            }

            Write(LibraryPath, buffer.ToArray());
        }
        catch
        {
            // The library rebuilds from the folders next time.
        }
    }

    private static float ReadNumber(JsonElement root, string name, float fallback) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? (float)value.GetDouble()
            : fallback;

    private static string Text(JsonElement item) =>
        item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";

    private static void Write(string path, byte[] bytes)
    {
        string temporary = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllBytes(temporary, bytes);

        try
        {
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch
            {
            }
        }
    }
}

// ---------------------------------------------------------------------------
// Lyrics lookup. LRCLIB is a free database of time-stamped and plain lyrics
// with no API key; requests identify the app, results are cached on disk per
// track so a replay works offline, and all of it runs off the frame thread.
// ---------------------------------------------------------------------------

internal enum LyricsStatus
{
    Found,
    Instrumental,
    NotFound,
    Failed,
}

internal readonly record struct LyricLine(double At, string Text);

internal sealed record Lyrics(LyricsStatus Status, bool Synced, LyricLine[] Lines)
{
    public static readonly Lyrics Failed = new(LyricsStatus.Failed, false, []);
    public static readonly Lyrics NotFound = new(LyricsStatus.NotFound, false, []);
    public static readonly Lyrics Instrumental = new(LyricsStatus.Instrumental, false, []);
}

internal static class LyricsSearch
{
    private const string ApiBase = "https://lrclib.net/api";
    private const string UserAgent = "CuiMusic/0.1 (CuiSharp sample)";
    private const int Keep = 8;
    private const double NearSeconds = 3.0;

    private static readonly HttpClient Http = CreateHttp();
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, Lyrics> Memory = [with(StringComparer.Ordinal)];
    private static readonly Queue<string> Order = new();

    public static async Task<Lyrics> FindAsync(Track track, bool force, CancellationToken token)
    {
        string key = KeyOf(track);

        if (!force)
        {
            if (TryGetMemory(key, out Lyrics? remembered) && remembered is not null)
            {
                return remembered;
            }

            if (TryReadDisk(key, out Lyrics? cached) && cached is not null)
            {
                Remember(key, cached);
                return cached;
            }
        }

        Lyrics result;

        try
        {
            result = await FetchAsync(track, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return Lyrics.Failed;
        }

        if (result.Status != LyricsStatus.Failed)
        {
            Remember(key, result);
            SaveDisk(key, result);
        }

        return result;
    }

    private static HttpClient CreateHttp()
    {
        SocketsHttpHandler handler = new()
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        HttpClient http = new(handler) { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return http;
    }

    private static string KeyOf(Track track)
    {
        int seconds = track.Duration > 0 ? (int)Math.Round(track.Duration) : 0;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{track.Title.Trim()}|{track.Artist.Trim()}|{track.Album.Trim()}|{seconds}")
            .ToLowerInvariant();
    }

    private static bool TryGetMemory(string key, out Lyrics? lyrics)
    {
        lock (Gate)
        {
            return Memory.TryGetValue(key, out lyrics);
        }
    }

    private static void Remember(string key, Lyrics lyrics)
    {
        lock (Gate)
        {
            if (Memory.ContainsKey(key))
            {
                Memory[key] = lyrics;
                return;
            }

            Memory[key] = lyrics;
            Order.Enqueue(key);

            while (Order.Count > Keep)
            {
                Memory.Remove(Order.Dequeue());
            }
        }
    }

    private static string CachePath(string key)
    {
        ulong hash = 14695981039346656037UL;

        foreach (char c in key)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }

        return Path.Combine(
            Store.Home,
            "lyrics",
            hash.ToString("x16", CultureInfo.InvariantCulture) + ".json");
    }

    private static bool TryReadDisk(string key, out Lyrics? lyrics)
    {
        lyrics = null;

        try
        {
            string path = CachePath(key);
            if (!File.Exists(path))
            {
                return false;
            }

            using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(path));
            JsonElement root = json.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out JsonElement version)
                || version.ValueKind != JsonValueKind.Number
                || version.GetInt32() != 1
                || !TryParseStatus(GetText(root, "status"), out LyricsStatus status)
                || !root.TryGetProperty("lines", out JsonElement list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            bool synced = root.TryGetProperty("synced", out JsonElement syncedElement)
                && syncedElement.ValueKind == JsonValueKind.True;
            List<LyricLine> lines = new(list.GetArrayLength());

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (synced)
                {
                    if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 2)
                    {
                        continue;
                    }

                    double at = item[0].ValueKind == JsonValueKind.Number ? item[0].GetDouble() : 0d;
                    lines.Add(new LyricLine(at, Text(item[1])));
                }
                else
                {
                    lines.Add(new LyricLine(-1d, Text(item)));
                }
            }

            lyrics = new Lyrics(status, synced, lines.ToArray());
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SaveDisk(string key, Lyrics lyrics)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(Store.Home, "lyrics"));

            using MemoryStream buffer = new();
            using (Utf8JsonWriter json = new(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("v", 1);
                json.WriteString("status", StatusName(lyrics.Status));
                json.WriteBoolean("synced", lyrics.Synced);
                json.WriteStartArray("lines");

                foreach (LyricLine line in lyrics.Lines)
                {
                    if (lyrics.Synced)
                    {
                        json.WriteStartArray();
                        json.WriteNumberValue(Math.Round(line.At, 3));
                        json.WriteStringValue(line.Text);
                        json.WriteEndArray();
                    }
                    else
                    {
                        json.WriteStringValue(line.Text);
                    }
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            File.WriteAllBytes(CachePath(key), buffer.ToArray());
        }
        catch
        {
            // Lyrics still work without a cache.
        }
    }

    private static async Task<Lyrics> FetchAsync(Track track, CancellationToken token)
    {
        string title = track.Title.Trim();
        string artist = track.Artist.Trim();
        string album = track.Album.Trim();

        if (title.Length > 0 && artist.Length > 0 && album.Length > 0 && track.Duration > 0)
        {
            string duration = ((int)Math.Round(track.Duration)).ToString(CultureInfo.InvariantCulture);
            string url = string.Create(
                CultureInfo.InvariantCulture,
                $"{ApiBase}/get?artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(title)}&album_name={Uri.EscapeDataString(album)}&duration={duration}");

            Lyrics? exact;

            try
            {
                byte[] body = await Http.GetByteArrayAsync(url, token).ConfigureAwait(false);
                exact = ParseSingle(body);
            }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                exact = null;
            }

            if (exact is not null)
            {
                return exact;
            }
        }

        Lyrics? found = null;

        if (title.Length > 0)
        {
            string url = artist.Length > 0
                ? $"{ApiBase}/search?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}"
                : $"{ApiBase}/search?track_name={Uri.EscapeDataString(title)}";
            byte[] body = await Http.GetByteArrayAsync(url, token).ConfigureAwait(false);
            found = ParseSearch(body, track);
        }

        if (found is null && title.Length > 0 && artist.Length > 0)
        {
            string url = $"{ApiBase}/search?q={Uri.EscapeDataString(title + " " + artist)}";
            byte[] body = await Http.GetByteArrayAsync(url, token).ConfigureAwait(false);
            found = ParseSearch(body, track);
        }

        return found ?? Lyrics.NotFound;
    }

    private static Lyrics? ParseSingle(byte[] body)
    {
        using JsonDocument json = JsonDocument.Parse(body);

        if (json.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        Lyrics result = Build(json.RootElement);
        return result.Status == LyricsStatus.NotFound ? null : result;
    }

    private static Lyrics? ParseSearch(byte[] body, Track track)
    {
        using JsonDocument json = JsonDocument.Parse(body);

        if (json.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        Lyrics? best = null;
        bool bestSynced = false;
        double bestDistance = double.MaxValue;
        bool bestNear = false;
        Lyrics? instrumental = null;

        foreach (JsonElement item in json.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            Lyrics candidate = Build(item);

            if (candidate.Status == LyricsStatus.NotFound)
            {
                continue;
            }

            if (candidate.Status == LyricsStatus.Instrumental)
            {
                instrumental ??= candidate;
                continue;
            }

            bool synced = candidate.Synced;
            double distance = Distance(item, track.Duration);
            bool near = distance <= NearSeconds;

            bool better;

            if (best is null)
            {
                better = true;
            }
            else if (near != bestNear)
            {
                better = near;
            }
            else if (synced != bestSynced)
            {
                better = synced;
            }
            else
            {
                better = distance < bestDistance;
            }

            if (better)
            {
                best = candidate;
                bestSynced = synced;
                bestDistance = distance;
                bestNear = near;
            }
        }

        return best ?? instrumental;
    }

    private static double Distance(JsonElement item, double duration)
    {
        if (duration <= 0
            || !item.TryGetProperty("duration", out JsonElement value)
            || value.ValueKind != JsonValueKind.Number)
        {
            return 0d;
        }

        double other = value.GetDouble();
        return other > 0 ? Math.Abs(other - duration) : 0d;
    }

    private static Lyrics Build(JsonElement item)
    {
        bool instrumental = item.TryGetProperty("instrumental", out JsonElement flag)
            && flag.ValueKind == JsonValueKind.True;
        string syncedText = GetText(item, "syncedLyrics");
        string plainText = GetText(item, "plainLyrics");

        if (syncedText.Length > 0)
        {
            LyricLine[] syncedLines = ParseSynced(syncedText);
            if (syncedLines.Length > 0)
            {
                return new Lyrics(LyricsStatus.Found, true, syncedLines);
            }
        }

        if (plainText.Length > 0)
        {
            LyricLine[] plainLines = ParsePlain(plainText);
            if (plainLines.Length > 0)
            {
                return new Lyrics(LyricsStatus.Found, false, plainLines);
            }
        }

        return instrumental ? Lyrics.Instrumental : Lyrics.NotFound;
    }

    private static LyricLine[] ParseSynced(string text)
    {
        string[] rows = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
        List<LyricLine> lines = new(rows.Length);
        double offset = 0d;

        foreach (string raw in rows)
        {
            string row = raw.Trim();

            if (row.Length == 0)
            {
                continue;
            }

            if (row[0] == '[' && TryMeta(row, ref offset))
            {
                continue;
            }

            int cursor = 0;
            List<double> times = new(2);

            while (cursor < row.Length && row[cursor] == '[')
            {
                int close = row.IndexOf(']', cursor + 1);
                if (close < 0)
                {
                    break;
                }

                if (!TryTime(row.AsSpan(cursor + 1, close - cursor - 1), out double at))
                {
                    break;
                }

                times.Add(at);
                cursor = close + 1;
            }

            if (times.Count == 0)
            {
                continue;
            }

            string body = row[cursor..];

            if (body.IndexOf('<') >= 0)
            {
                body = StripWordTags(body);
            }

            body = body.Trim();

            if (body.Length == 0)
            {
                continue;
            }

            foreach (double at in times)
            {
                lines.Add(new LyricLine(at + offset, body));
            }
        }

        lines.Sort(static (a, b) => a.At.CompareTo(b.At));

        List<LyricLine> unique = new(lines.Count);

        foreach (LyricLine line in lines)
        {
            if (unique.Count > 0
                && unique[^1].At == line.At
                && string.Equals(unique[^1].Text, line.Text, StringComparison.Ordinal))
            {
                continue;
            }

            unique.Add(line);
        }

        return unique.ToArray();
    }

    private static bool TryMeta(string row, ref double offset)
    {
        int close = row.IndexOf(']');

        if (close <= 1)
        {
            return false;
        }

        string tag = row[1..close];

        if (tag.StartsWith("offset:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(tag.AsSpan(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out int milliseconds))
        {
            offset = milliseconds / 1000d;
            return true;
        }

        // A leading bracketed tag that is not a timestamp is LRC metadata.
        return tag.IndexOf(':') >= 0 && !char.IsDigit(tag[0]);
    }

    private static bool TryTime(ReadOnlySpan<char> tag, out double at)
    {
        at = 0d;
        int colon = tag.IndexOf(':');

        if (colon <= 0
            || !int.TryParse(tag[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes))
        {
            return false;
        }

        ReadOnlySpan<char> rest = tag[(colon + 1)..];
        int separator = -1;

        for (int i = 0; i < rest.Length; i++)
        {
            if (rest[i] == '.' || rest[i] == ':')
            {
                separator = i;
                break;
            }
        }

        ReadOnlySpan<char> secondsText = separator >= 0 ? rest[..separator] : rest;

        if (!int.TryParse(secondsText, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds))
        {
            return false;
        }

        double fraction = 0d;

        if (separator >= 0)
        {
            ReadOnlySpan<char> digits = rest[(separator + 1)..];

            if (digits.Length == 0)
            {
                return false;
            }

            double scale = 1d;

            for (int i = 0; i < digits.Length; i++)
            {
                char c = digits[i];

                if (c < '0' || c > '9')
                {
                    return false;
                }

                scale *= 10d;
                fraction = fraction * 10d + (c - '0');
            }

            fraction /= scale;
        }

        at = minutes * 60d + seconds + fraction;
        return true;
    }

    private static string StripWordTags(string body)
    {
        StringBuilder text = new(body.Length);
        bool inTag = false;

        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];

            if (c == '<')
            {
                inTag = true;
                continue;
            }

            if (c == '>')
            {
                inTag = false;
                continue;
            }

            if (!inTag)
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    private static LyricLine[] ParsePlain(string text)
    {
        string[] rows = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
        int start = 0;
        int end = rows.Length;

        while (start < end && rows[start].Trim().Length == 0)
        {
            start++;
        }

        while (end > start && rows[end - 1].Trim().Length == 0)
        {
            end--;
        }

        if (start == end)
        {
            return [];
        }

        LyricLine[] lines = new LyricLine[end - start];

        for (int i = start; i < end; i++)
        {
            lines[i - start] = new LyricLine(-1d, rows[i].Trim());
        }

        return lines;
    }

    private static string Text(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String)
        {
            return item.GetString() ?? "";
        }

        if (item.ValueKind == JsonValueKind.Null)
        {
            return "";
        }

        return item.GetRawText();
    }

    private static string GetText(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) ? Text(value) : "";

    private static string StatusName(LyricsStatus status) => status switch
    {
        LyricsStatus.Found => "found",
        LyricsStatus.Instrumental => "instrumental",
        LyricsStatus.NotFound => "notfound",
        _ => "failed",
    };

    private static bool TryParseStatus(string text, out LyricsStatus status)
    {
        switch (text)
        {
            case "found":
                status = LyricsStatus.Found;
                return true;
            case "instrumental":
                status = LyricsStatus.Instrumental;
                return true;
            case "notfound":
                status = LyricsStatus.NotFound;
                return true;
            default:
                status = LyricsStatus.Failed;
                return false;
        }
    }
}

// ---------------------------------------------------------------------------
// What a track sounds like. CUI hands the app no samples, so the file is read
// off the frame thread into a table of spectra: one row per ~20 ms of playback.
// The table is filled in chunks and handed to the UI as it grows, so the bars
// move within a few milliseconds of a click instead of after the whole file.
// The effects read the row at the position being heard, so the bars follow the
// song rather than a clock, and a seek moves them with it.
// ---------------------------------------------------------------------------

internal sealed class Spectrum
{
    public const int Bands = 64;

    private const int TargetRate = 8000;      // a bar chart needs nothing above 4 kHz
    private const int Window = 1024;          // 128 ms at that rate: long enough for a bass note
    private const int RowsPerSecond = 50;     // one row per 20 ms of playback
    private const int FrameCap = 12000;       // bounds a long file's table at a few MB
    private const int LowBands = 14;          // a kick drum and a bass line live here
    private const int OnsetGap = 4;           // rows compared to spot a transient
    private const float OnsetDecay = 0.92f;   // how fast a hit lets go
    private const float MinHz = 40f;
    private const float MaxHz = 7000f;
    private const double MaxSeconds = 15 * 60;
    private const int Keep = 2;
    private const float Tau = MathF.PI * 2f;

    // A whole-track decode allocates tens of megabytes and returns nothing until
    // it is done. Reading in chunks keeps the working set at a few hundred KB and
    // lets the spectrum appear while the rest of the track is still being read.
    private const int ChunkFrames = 8192;
    private const double PreviewSeconds = 3;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, Spectrum?> Cache = [with(StringComparer.OrdinalIgnoreCase)];
    private static readonly Queue<string> Order = new();

    // The window, the bit order and the twiddle factors are the same for every
    // row of every track, so they are built once instead of per transform.
    private static readonly float[] Hann = BuildHann();
    private static readonly int[] Reversed = BuildReversal();
    private static readonly float[] TwiddleRe = new float[Window];
    private static readonly float[] TwiddleIm = new float[Window];

    static Spectrum()
    {
        for (int length = 2; length <= Window; length <<= 1)
        {
            int half = length / 2;
            float angle = -Tau / length;

            for (int k = 0; k < half; k++)
            {
                TwiddleRe[half + k] = MathF.Cos(angle * k);
                TwiddleIm[half + k] = MathF.Sin(angle * k);
            }
        }
    }

    private readonly float[] _cells;    // Bands per row, raw magnitudes
    private readonly float[] _level;    // one loudness value per row
    private readonly float[] _attack;   // one onset value per row
    private readonly float[] _low;      // bass average per row, kept for the onset gap
    private readonly float[] _peak = new float[Bands];
    private readonly int[] _edges;
    private readonly int _rows;
    private readonly int _hop;
    private float _loudest;

    private Spectrum(int rows, int hop, int rate)
    {
        _rows = rows;
        _hop = hop;
        _cells = new float[rows * Bands];
        _level = new float[rows];
        _attack = new float[rows];
        _low = new float[rows];
        _edges = BandEdges(rate);
    }

    public static bool TryGetCached(string path, out Spectrum? spectrum)
    {
        lock (Gate)
        {
            return Cache.TryGetValue(path, out spectrum);
        }
    }

    /// <summary>
    /// Measures a track in the background. <paramref name="publish"/> is called
    /// as rows become available, so the caller can show the first seconds of the
    /// spectrum long before the whole file has been read. Never throws: a file
    /// the system will not decode still plays, it just has no spectrum to draw.
    /// </summary>
    public static Spectrum? Load(
        string path, double duration, double startAt, Action<Spectrum> publish, CancellationToken token)
    {
        if (path.Length == 0 || duration > MaxSeconds)
        {
            return null;
        }

        if (TryGetCached(path, out Spectrum? cached))
        {
            return cached;
        }

        Spectrum? spectrum;

        try
        {
            spectrum = MeasureFile(path, duration, startAt, publish, token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            // A file that defeats the reader must not take the frame loop down.
            spectrum = null;
        }

        lock (Gate)
        {
            Cache[path] = spectrum;
            Order.Enqueue(path);

            // Two tracks is enough to make skipping back and forth instant.
            while (Order.Count > Keep)
            {
                Cache.Remove(Order.Dequeue());
            }
        }

        return spectrum;
    }

    /// <summary>
    /// The row at <paramref name="position"/>, blended between neighbours so a
    /// slow frame rate does not turn the spectrum into steps. Rows that have not
    /// been measured yet read as silence, which is what the preview relies on.
    /// </summary>
    public void Read(double position, double duration, Span<float> bands, out float level, out float attack)
    {
        float at = duration > 0 ? (float)(position / duration) : 0f;
        float row = Math.Clamp(at * (_rows - 1), 0f, _rows - 1f);
        int index = (int)row;
        int next = Math.Min(index + 1, _rows - 1);
        float blend = row - index;

        int now = index * Bands;
        int later = next * Bands;

        for (int band = 0; band < Bands; band++)
        {
            float value = _cells[now + band] + (_cells[later + band] - _cells[now + band]) * blend;
            float peak = _peak[band];

            // Each band scales to its own peak: on one shared scale the bass
            // would flatten the treble into the floor and half the bars would
            // never move. The peak grows while the track is measured, so the
            // scale is applied here instead of baking it into the table.
            bands[band] = peak > 0f ? MathF.Sqrt(MathF.Max(0f, value) / peak) : 0f;
        }

        float loudness = _level[index] + (_level[next] - _level[index]) * blend;
        level = _loudest > 0f ? MathF.Sqrt(MathF.Max(0f, loudness) / _loudest) : 0f;

        attack = _attack[index] + (_attack[next] - _attack[index]) * blend;
    }

    /// <summary>The loudest row behind one bar of the seek bar, 0..1.</summary>
    public float Shape(int index, int count)
    {
        int from = (int)((long)index * _rows / count);
        int to = Math.Max(from + 1, (int)((long)(index + 1) * _rows / count));
        float peak = 0f;

        for (int row = from; row < to && row < _rows; row++)
        {
            peak = MathF.Max(peak, _level[row]);
        }

        return _loudest > 0f ? MathF.Sqrt(peak / _loudest) : 0f;
    }

    private static Spectrum? MeasureFile(
        string path, double duration, double startAt, Action<Spectrum> publish, CancellationToken token)
    {
        using MaDecoder decoder = new();
        ma_decoder_config config = decoder.GetConfig(ma_format.f32, 1, 0);

        // The wide call matters here: the MiniAudioEx decoder helper opens paths
        // in the ANSI code page on Windows, so a tagged album folder in Chinese
        // would fail to open even though the player itself opens it fine.
        ma_result opened = OperatingSystem.IsWindows()
            ? decoder.InitializeFromFileW(path, config)
            : decoder.InitializeFromFile(path, config);

        if (opened != ma_result.success)
        {
            return null;
        }

        if (decoder.GetDataFormat(out _, out _, out uint rateValue, default, 0) != ma_result.success || rateValue == 0)
        {
            return null;
        }

        if (decoder.GetLengthInPCMFrames(out ulong frames) != ma_result.success || frames == 0)
        {
            return null;
        }

        int rate = (int)rateValue;

        double seconds = frames / (double)rate;
        if (seconds > MaxSeconds)
        {
            return null;
        }

        if (duration <= 0)
        {
            duration = seconds;
        }

        // Taking every Nth sample is far cheaper than making the decoder resample
        // the track, and 8 kHz is already more than a bar chart can show.
        int factor = Math.Max(1, rate / TargetRate);
        int decRate = rate / factor;
        long decTotal = (long)frames / factor;
        if (decTotal < Window)
        {
            return null;
        }

        int rows = (int)Math.Min(FrameCap, Math.Max(1, seconds * RowsPerSecond));
        int hop = (int)Math.Max(1, (decTotal - Window) / rows);
        rows = (int)((decTotal - Window) / hop + 1);

        Spectrum spectrum = new(rows, hop, decRate);
        float[] raw = new float[ChunkFrames * factor];
        float[] buffer = new float[Window + ChunkFrames];
        GCHandle pinned = GCHandle.Alloc(raw, GCHandleType.Pinned);

        try
        {
            // A restored session starts mid-track: measure that window first so
            // the bars move on the first frame instead of waiting for the scan.
            if (startAt >= PreviewSeconds)
            {
                long from = (long)(startAt * rate);
                long until = Math.Min((long)frames, from + (long)(PreviewSeconds * rate));
                spectrum.Decode(decoder, pinned, raw, buffer, factor, from, until, publish, token);
            }

            spectrum.Decode(decoder, pinned, raw, buffer, factor, 0, (long)frames, publish, token);
        }
        finally
        {
            pinned.Free();
        }

        return spectrum;
    }

    /// <summary>
    /// Reads frames in <c>factor</c>-strided chunks and measures every row whose
    /// window is fully buffered. Rows are absolute (<c>row * hop</c>), so the
    /// mid-track preview and the full pass can write the same table.
    /// </summary>
    private void Decode(
        MaDecoder decoder, GCHandle pinned, float[] raw, float[] buffer, int factor,
        long fromFrame, long untilFrame, Action<Spectrum> publish, CancellationToken token)
    {
        if (decoder.SeekToPCMFrame((ulong)fromFrame) != ma_result.success)
        {
            return;
        }

        long frame = fromFrame;
        long produced = fromFrame / factor;
        long bufferStart = produced;
        int nextRow = (int)Math.Min(_rows, (bufferStart + _hop - 1) / _hop);
        int fill = 0;

        while (true)
        {
            token.ThrowIfCancellationRequested();

            long remaining = untilFrame - frame;
            if (remaining <= 0)
            {
                break;
            }

            int want = (int)Math.Min(raw.Length, remaining) / factor * factor;
            if (want <= 0)
            {
                break;
            }

            ma_result result = MiniAudioNative.ma_decoder_read_pcm_frames(
                decoder.Handle, pinned.AddrOfPinnedObject(), (ulong)want, IntPtr.Zero);

            decoder.GetCursorInPCMFrames(out ulong cursor);
            long frames = (long)cursor - frame;
            frame = (long)cursor;

            if (frames <= 0)
            {
                break;
            }

            // A partial final group of samples is dropped; the phase shift is a
            // handful of samples and this table only feeds a spectrum drawing.
            int count = (int)(frames / factor);
            for (int sample = 0; sample < count; sample++)
            {
                int from = sample * factor;
                float sum = 0f;

                for (int k = 0; k < factor; k++)
                {
                    sum += raw[from + k];
                }

                buffer[fill + sample] = sum / factor;
            }

            fill += count;
            produced += count;

            int last = (int)Math.Min(_rows - 1, (produced - Window) / _hop);
            int first = Math.Max(nextRow, (int)((bufferStart + _hop - 1) / _hop));

            if (last >= first)
            {
                Measure(buffer, bufferStart, first, last);
                nextRow = last + 1;
                publish(this);
            }

            if (result != ma_result.success || frames < want)
            {
                break;
            }

            int keep = Math.Min(fill, Window - 1);
            if (keep > 0)
            {
                Array.Copy(buffer, fill - keep, buffer, 0, keep);
            }

            fill = keep;
            bufferStart = produced - keep;
        }
    }

    /// <summary>Measures rows <paramref name="first"/>..<paramref name="last"/>, inclusive.</summary>
    private void Measure(float[] buffer, long bufferStart, int first, int last)
    {
        ParallelOptions options = new()
        {
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1),
        };

        Parallel.For(first, last + 1, options, () => new Scratch(), (row, _, scratch) =>
        {
            MeasureRow(row, buffer, (int)(row * _hop - bufferStart), scratch);
            return scratch;
        }, _ => { });

        for (int row = first; row <= last; row++)
        {
            int cell = row * Bands;
            float low = 0f;

            for (int band = 0; band < Bands; band++)
            {
                _peak[band] = MathF.Max(_peak[band], _cells[cell + band]);
            }

            for (int band = 0; band < LowBands; band++)
            {
                low += _cells[cell + band];
            }

            _low[row] = low / LowBands;
            _loudest = MathF.Max(_loudest, _level[row]);
        }

        for (int row = first; row <= last; row++)
        {
            float before = row >= OnsetGap && row - OnsetGap >= 0 ? _low[row - OnsetGap] : _low[row];
            float onset = MathF.Min(1f, MathF.Max(0f, _low[row] - before) * 5f);
            float previous = row > 0 ? _attack[row - 1] : 0f;

            _attack[row] = MathF.Max(onset, previous * OnsetDecay);
        }
    }

    private void MeasureRow(int row, float[] buffer, int at, Scratch scratch)
    {
        float[] re = scratch.Re;
        float[] im = scratch.Im;
        float energy = 0f;

        for (int i = 0; i < Window; i++)
        {
            float sample = buffer[at + i];

            re[i] = sample * Hann[i];
            im[i] = 0f;
            energy += sample * sample;
        }

        _level[row] = MathF.Sqrt(energy / Window);
        Transform(re, im);

        int cell = row * Bands;
        for (int band = 0; band < Bands; band++)
        {
            int start = _edges[band];
            int end = Math.Max(start + 1, _edges[band + 1]);
            float sum = 0f;

            for (int bin = start; bin < end; bin++)
            {
                sum += MathF.Sqrt(re[bin] * re[bin] + im[bin] * im[bin]);
            }

            _cells[cell + band] = sum / (end - start);
        }
    }

    /// <summary>Log-spaced band edges in FFT bins, so a bass octave gets as many bars as a treble one.</summary>
    private static int[] BandEdges(int rate)
    {
        int[] edges = new int[Bands + 1];

        // Decimating puts the ceiling near 4 kHz; never ask for a bin past
        // Nyquist just because the visualizer's name says 7 kHz.
        float top = MathF.Max(MinHz * 1.1f, MathF.Min(MaxHz, rate * 0.45f));

        for (int band = 0; band <= Bands; band++)
        {
            float hz = MinHz * MathF.Pow(top / MinHz, band / (float)Bands);
            int bin = Math.Clamp((int)MathF.Round(hz * Window / rate), 1, Window / 2 - 1);

            // Below the window's first few bins several bands share one; the
            // average then reads that bin once, instead of inventing detail.
            edges[band] = band == 0 ? bin : Math.Max(bin, edges[band - 1]);
        }

        return edges;
    }

    private static float[] BuildHann()
    {
        float[] window = new float[Window];

        for (int i = 0; i < Window; i++)
        {
            window[i] = 0.5f - 0.5f * MathF.Cos(Tau * i / (Window - 1));
        }

        return window;
    }

    private static int[] BuildReversal()
    {
        int[] reversed = new int[Window];

        for (int i = 1, j = 0; i < Window; i++)
        {
            int bit = Window >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            reversed[i] = j;
        }

        return reversed;
    }

    /// <summary>An in-place radix-2 FFT over precomputed tables: no allocation per row.</summary>
    private static void Transform(float[] re, float[] im)
    {
        for (int i = 1; i < Window; i++)
        {
            int j = Reversed[i];
            if (i >= j)
            {
                continue;
            }

            (re[i], re[j]) = (re[j], re[i]);
            (im[i], im[j]) = (im[j], im[i]);
        }

        for (int length = 2; length <= Window; length <<= 1)
        {
            int half = length / 2;

            for (int start = 0; start < Window; start += length)
            {
                for (int k = 0; k < half; k++)
                {
                    int at = start + k;
                    int mirror = at + half;

                    float turnRe = TwiddleRe[half + k];
                    float turnIm = TwiddleIm[half + k];

                    float vRe = re[mirror] * turnRe - im[mirror] * turnIm;
                    float vIm = re[mirror] * turnIm + im[mirror] * turnRe;

                    float uRe = re[at];
                    float uIm = im[at];

                    re[at] = uRe + vRe;
                    im[at] = uIm + vIm;
                    re[mirror] = uRe - vRe;
                    im[mirror] = uIm - vIm;
                }
            }
        }
    }

    /// <summary>Two windows a worker reuses, so a whole track does not churn the heap.</summary>
    private sealed class Scratch
    {
        public readonly float[] Re = new float[Window];
        public readonly float[] Im = new float[Window];
    }
}

// ---------------------------------------------------------------------------
// The seek bar. The bars are the track's own loudness, one sample of the
// measured envelope per bar: the part already played is lit, the rest waits.
// ---------------------------------------------------------------------------

internal sealed class SeekBar
{
    private const int Bins = 96;

    private readonly Player _player;
    private readonly PaintFn _paint;

    public SeekBar(Player player)
    {
        _player = player;
        _paint = Paint;
    }

    public float Hue { get; set; } = 268f;

    /// <summary>The decoded track; null until the background read has one.</summary>
    public Spectrum? Spectrum { get; set; }

    public void Draw(Ui ui, UiText id, Size width, float height)
    {
        CanvasResult canvas = ui.Canvas(id, width, Size.Px(height), _paint);

        if (canvas.Pressed && _player.Duration > 0)
        {
            float fraction = Math.Clamp(canvas.MouseX / MathF.Max(1f, canvas.Rect.W), 0f, 1f);
            _player.Seek(fraction * _player.Duration);
        }
    }

    private void Paint(Ui ui, RectF rect)
    {
        if (rect.W < 24 || rect.H < 6)
        {
            return;
        }

        int count = Math.Clamp((int)(rect.W / 5f), 24, Bins);
        float step = rect.W / count;
        float width = MathF.Max(1.5f, step - 1.2f);
        float bottom = rect.Y + rect.H;
        float span = rect.H - 2f;

        double duration = _player.Duration;
        float progress = duration > 0 ? (float)Math.Clamp(_player.Position / duration, 0d, 1d) : 0f;
        float played = rect.X + rect.W * progress;

        for (int i = 0; i < count; i++)
        {
            float value = Spectrum?.Shape(i, count) ?? 0f;
            float height = MathF.Max(2f, value * span);
            float x = rect.X + i * step;

            Color color = x + width <= played + 0.5f
                ? Color.Oklch(0.74f, 0.16f, Hue + i * 0.5f)
                : Color.Oklch(0.44f, 0.02f, Hue).WithAlpha(0.8f);

            ui.DrawRect(new RectF(x, bottom - height, width, height), color, MathF.Min(2f, width / 2f));
        }

        float head = Math.Clamp(played, rect.X + 1f, rect.X + rect.W - 1f);
        ui.DrawRect(new RectF(head - 1f, rect.Y, 2f, rect.H), Color.Foreground, 1f);
    }
}

// ---------------------------------------------------------------------------
// The eight effects. What they move is measured from the file — the row of the
// spectrum being heard — so only the motion between rows is animation. Nothing
// here invents a wave: when the track is silent, the field is empty.
// ---------------------------------------------------------------------------

internal sealed class Visualizer
{
    public static readonly string[] Names =
        ["Bars", "Wave", "Ring", "Orbs", "Aurora", "Pulse", "Grid", "Nebula"];

    public static int Count => Names.Length;

    /// <summary>The Grid effect is drawn with CUI's own Heatmap in the mini window.</summary>
    public const int GridIndex = 6;

    private const int Bands = Spectrum.Bands;
    private const float Tau = MathF.PI * 2f;
    private const float RingLife = 1.5f;

    private readonly float[] _bands = new float[Bands];
    private readonly float[] _rings = [-1f, -1f, -1f, -1f];
    private readonly (float X, float Y)[] _points = new (float, float)[Bands * 2 + 4];
    private readonly PaintFn _paint;
    private readonly PaintFn _paintBackground;

    private float[] _heat = [];
    private float _time;
    private float _beat;
    private float _sinceRing;
    private int _nextRing;
    private int _mode;

    public Visualizer(int mode)
    {
        _mode = Math.Clamp(mode, 0, Count - 1);
        _paint = (ui, rect) => Paint(ui, rect, background: false);
        _paintBackground = (ui, rect) => Paint(ui, rect, background: true);
    }

    public int Mode
    {
        get => _mode;
        set => _mode = Math.Clamp(value, 0, Count - 1);
    }

    public float Hue { get; set; } = 268f;

    /// <summary>How loud the moment being played is, 0..1.</summary>
    public float Level { get; private set; }

    /// <summary>The current track's cover, drawn whole behind the bars.</summary>
    public ulong Art { get; set; }
    public int ArtWidth { get; set; }
    public int ArtHeight { get; set; }

    /// <summary>The same cover at 48 pixels, stretched behind the mini player as glass.</summary>
    public ulong Frost { get; set; }

    public void Advance(Spectrum? spectrum, double position, double duration, float delta, bool playing)
    {
        delta = Math.Clamp(delta, 0f, 0.1f);
        _time += playing ? delta : 0f;

        Span<float> target = stackalloc float[Bands];
        float level = 0f;
        float attack = 0f;

        spectrum?.Read(position, duration, target, out level, out attack);

        for (int band = 0; band < Bands; band++)
        {
            // A meter jumps to a hit and falls back; the spectrum is measured,
            // the fall is the only part that is taste.
            float rate = target[band] > _bands[band] ? 28f : 6f;
            _bands[band] += (target[band] - _bands[band]) * MathF.Min(1f, delta * rate);
        }

        Level = level;
        _beat = MathF.Max(attack, _beat * MathF.Exp(-delta * 6f));

        for (int ring = 0; ring < _rings.Length; ring++)
        {
            if (_rings[ring] < 0f)
            {
                continue;
            }

            _rings[ring] += delta;
            if (_rings[ring] > RingLife)
            {
                _rings[ring] = -1f;
            }
        }

        _sinceRing += delta;
        if (attack > 0.28f && _sinceRing > 0.15f)
        {
            _rings[_nextRing] = 0f;
            _nextRing = (_nextRing + 1) % _rings.Length;
            _sinceRing = 0f;
        }
    }

    public CanvasResult Draw(Ui ui, UiText id, Size width, Size height, bool background = false) =>
        ui.Canvas(id, width, height, background ? _paintBackground : _paint);

    /// <summary>
    /// The Grid effect as CUI's Heatmap. The wrapper is exactly the grid's
    /// height so the scale the control draws below it is clipped away.
    /// </summary>
    public void DrawHeat(Ui ui, UiText id, float width, float height)
    {
        if (width < 8 || height < 8)
        {
            return;
        }

        int cols = Math.Clamp((int)MathF.Ceiling(width / 24f), 6, 30);
        int rows = Math.Clamp((int)MathF.Ceiling(height / 24f), 4, 18);
        float cell = MathF.Min(width / cols, height / rows);

        int count = cols * rows;
        if (_heat.Length < count)
        {
            _heat = new float[count];
        }

        for (int c = 0; c < cols; c++)
        {
            float level = (0.18f + _bands[c * Bands / cols] * 0.82f) * rows;

            for (int r = 0; r < rows; r++)
            {
                _heat[r * cols + c] = Math.Clamp(level - (rows - r) + 1f, 0f, 1f);
            }
        }

        float gridWidth = cols * cell;
        float gridHeight = rows * cell;

        using (ui.Box(new Box
        {
            Width = Size.Px(width),
            Height = Size.Px(height),
            Align = Align.Center,
            Justify = Justify.Center,
            Clip = true,
        }))
        using (ui.Box(new Box { Width = Size.Px(gridWidth), Height = Size.Px(gridHeight), Clip = true }))
        {
            ui.Heatmap(id, _heat.AsSpan(0, count), rows, cols, new HeatmapOpts
            {
                Cell = cell,
                Min = 0f,
                Max = 1f,
                Color = Color.Oklch(0.66f, 0.20f, Hue),
                Width = Size.Px(gridWidth),
            });
        }
    }

    /// <summary>Where a dust mote sits in the field: a fixed scatter, not a signal.</summary>
    private static float Scatter(int index)
    {
        uint hash = (uint)index * 2654435761u;
        hash ^= hash >> 13;
        return (hash & 0xFFFF) / 65535f;
    }

    private void Paint(Ui ui, RectF rect, bool background)
    {
        if (rect.W < 8 || rect.H < 8)
        {
            return;
        }

        ui.DrawRectGradient(rect, Color.Oklch(0.26f, 0.05f, Hue), Color.Oklch(0.15f, 0.02f, Hue), 10f);

        if (Art != 0 && ArtWidth > 0 && ArtHeight > 0)
        {
            Cover(ui, rect, background);
        }

        switch (_mode)
        {
            case 0:
                Bars(ui, rect);
                break;
            case 1:
                Wave(ui, rect);
                break;
            case 2:
                Ring(ui, rect);
                break;
            case 3:
                Orbs(ui, rect);
                break;
            case 4:
                Aurora(ui, rect);
                break;
            case 5:
                Pulse(ui, rect);
                break;
            case 6:
                Grid(ui, rect);
                break;
            default:
                Nebula(ui, rect);
                break;
        }

        // The mini player puts text on top; keep the moving parts behind it quiet.
        if (background)
        {
            ui.DrawRect(rect, new Color(0, 0, 0, 16), 0f);
        }
    }

    /// <summary>
    /// The cover whole and undistorted, under a scrim that deepens towards the
    /// floor: the art stays readable at the top, the bars and the wave at the bottom.
    /// </summary>
    private void Cover(Ui ui, RectF rect, bool fill)
    {
        // Behind the mini player the 48-pixel copy IS the blur: stretched over the
        // window it is a wash of the album's colours with nothing left to read.
        if (fill)
        {
            ui.DrawImage(Frost != 0 ? Frost : Art, rect, default, 0f);
            ui.DrawRect(rect, Color.Oklch(0.08f, 0.02f, Hue).WithAlpha(0.10f), 0f);
            return;
        }

        float scale = MathF.Min(rect.W / ArtWidth, rect.H / ArtHeight);
        float width = ArtWidth * scale;
        float height = ArtHeight * scale;

        if (Frost != 0 && (rect.W - width > 2f || rect.H - height > 2f))
        {
            ui.DrawImage(Frost, rect, default, 0f);
            ui.DrawRect(rect, Color.Oklch(0.08f, 0.02f, Hue).WithAlpha(0.58f), 0f);
        }

        RectF box = new(
            rect.X + (rect.W - width) / 2f,
            rect.Y + (rect.H - height) / 2f,
            width,
            height);

        ui.DrawImage(Art, box, default);
        ui.DrawRectGradient(
            box,
            Color.Oklch(0.08f, 0.02f, Hue).WithAlpha(0.18f),
            Color.Oklch(0.08f, 0.02f, Hue).WithAlpha(0.62f),
            0f);
    }

    private void Bars(Ui ui, RectF rect)
    {
        int count = Math.Clamp((int)(rect.W / 9f), 12, Bands);
        float gap = MathF.Max(2f, rect.W / count * 0.22f);
        float width = (rect.W - gap * (count - 1) - 24f) / count;
        float left = rect.X + 12f;
        float floor = rect.Y + rect.H - 12f;
        float span = rect.H - 28f;

        for (int i = 0; i < count; i++)
        {
            float value = _bands[i * Bands / count];
            float height = MathF.Max(3f, value * span);
            float x = left + i * (width + gap);

            // The hue walks across the field, so the wall of bars reads as a rainbow.
            Color color = Color.Oklch(0.56f + value * 0.30f, 0.21f, Hue + i * 3.2f);

            ui.DrawRect(new RectF(x, floor - height, width, height), color, MathF.Min(3f, width / 2f));

            if (value > 0.55f)
            {
                ui.DrawRect(new RectF(x, floor - height - 2f, width, 2f), color.WithAlpha(0.85f), 1f);
            }
        }
    }

    private void Wave(Ui ui, RectF rect)
    {
        int count = Math.Clamp((int)(rect.W / 4f), 24, Bands);
        float step = rect.W / (count - 1);
        float middle = rect.Y + rect.H * 0.5f;
        float amplitude = rect.H * 0.28f;

        for (int i = 0; i < count; i++)
        {
            float f = i / (float)(count - 1);
            float band = _bands[i * Bands / count];

            float y = middle
                + MathF.Sin(f * 18f + _time * 3.2f) * amplitude * (0.25f + band)
                + MathF.Sin(f * 41f - _time * 5.1f) * amplitude * 0.16f;

            _points[i] = (rect.X + i * step, y);
        }

        float bottom = rect.Y + rect.H - 8f;
        _points[count] = (rect.X + rect.W, bottom);
        _points[count + 1] = (rect.X, bottom);

        ui.DrawPolygon(_points.AsSpan(0, count + 2), Color.Oklch(0.60f, 0.20f, Hue + 40f).WithAlpha(0.20f));
        ui.DrawPolyline(_points.AsSpan(0, count), 2.4f, Color.Oklch(0.86f, 0.16f, Hue + 18f));

        // A second line, half a beat behind and a hue away, gives the wave depth.
        for (int i = 0; i < count; i++)
        {
            float f = i / (float)(count - 1);
            float band = _bands[i * Bands / count];

            float y = middle
                + MathF.Sin(f * 13f - _time * 2.1f + 1.7f) * amplitude * (0.18f + band * 0.8f)
                + MathF.Sin(f * 29f + _time * 3.7f) * amplitude * 0.12f;

            _points[i] = (rect.X + i * step, y);
        }

        ui.DrawPolyline(_points.AsSpan(0, count), 1.6f, Color.Oklch(0.78f, 0.17f, Hue - 42f).WithAlpha(0.55f));
    }

    private void Ring(Ui ui, RectF rect)
    {
        float cx = rect.X + rect.W * 0.5f;
        float cy = rect.Y + rect.H * 0.5f;
        float radius = MathF.Min(rect.W, rect.H) * 0.26f;
        int count = 56;

        ui.DrawCircle(cx, cy, radius * (0.96f + _beat * 0.10f), Color.Oklch(0.40f, 0.14f, Hue + 30f).WithAlpha(0.55f));

        for (int i = 0; i < count; i++)
        {
            float value = _bands[i * Bands / count];
            float angle = Tau * i / count - MathF.PI / 2f + _time * 0.15f;
            float length = radius * (0.10f + value * 1.15f);
            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);

            ui.DrawLine(
                cx + cos * radius, cy + sin * radius,
                cx + cos * (radius + length), cy + sin * (radius + length),
                2.4f,
                Color.Oklch(0.62f + value * 0.24f, 0.20f, Hue + i * 2.2f));
        }

        // A counter-rotating inner ring, dimmer, so the middle is not dead.
        for (int i = 0; i < 24; i++)
        {
            float angle = Tau * i / 24f + _time * 0.4f;
            float inner = radius * 0.62f;
            float reach = 4f + _beat * 6f;
            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);

            ui.DrawLine(
                cx + cos * inner, cy + sin * inner,
                cx + cos * (inner + reach), cy + sin * (inner + reach),
                1.6f,
                Color.Oklch(0.80f, 0.14f, Hue + 180f + i * 4f).WithAlpha(0.45f));
        }
    }

    private void Orbs(Ui ui, RectF rect)
    {
        float cx = rect.X + rect.W * 0.5f;
        float cy = rect.Y + rect.H * 0.5f;
        float orbit = MathF.Min(rect.W, rect.H) * 0.30f;

        for (int i = 0; i < 9; i++)
        {
            float value = _bands[i * Bands / 9];
            float angle = Tau * i / 9f + _time * (0.35f + i * 0.03f);
            float distance = orbit * (0.55f + value * 0.9f);
            float x = cx + MathF.Cos(angle) * distance;
            float y = cy + MathF.Sin(angle) * distance * 0.82f;
            float radius = 6f + value * 22f;
            float hue = Hue + i * 36f;

            ui.DrawCircle(x, y, radius * 1.9f, Color.Oklch(0.70f, 0.22f, hue).WithAlpha(0.10f + value * 0.16f));
            ui.DrawCircle(x, y, radius, Color.Oklch(0.72f, 0.20f, hue).WithAlpha(0.35f + value * 0.5f));
        }

        ui.DrawCircle(cx, cy, 16f + _beat * 10f, Color.Oklch(0.88f, 0.14f, Hue + 60f).WithAlpha(0.30f));
    }

    /// <summary>Three ribbons of light drifting across the panel, each a hue apart.</summary>
    private void Aurora(Ui ui, RectF rect)
    {
        int count = Math.Clamp((int)(rect.W / 6f), 24, Bands);
        float step = rect.W / (count - 1);
        float thickness = rect.H * 0.16f;

        for (int ribbon = 0; ribbon < 3; ribbon++)
        {
            float offset = ribbon * 1.9f;
            float baseY = rect.Y + rect.H * (0.30f + ribbon * 0.14f);
            float amplitude = rect.H * (0.14f - ribbon * 0.025f);
            float hue = Hue + ribbon * 34f;

            for (int i = 0; i < count; i++)
            {
                float f = i / (float)(count - 1);
                float band = _bands[i * Bands / count];

                float top = baseY
                    + MathF.Sin(f * 5.6f + _time * (0.55f + ribbon * 0.18f) + offset) * amplitude
                    + MathF.Sin(f * 13.3f - _time * 1.1f + offset) * amplitude * 0.4f
                    - band * amplitude * 1.1f;

                _points[i] = (rect.X + i * step, top);
            }

            // The underside trails the crest, and swells where the band is loud.
            for (int i = 0; i < count; i++)
            {
                int j = count - 1 - i;
                float band = _bands[j * Bands / count];

                _points[count + i] = (_points[j].X, _points[j].Y + thickness + band * amplitude * 0.8f);
            }

            ui.DrawPolygon(_points.AsSpan(0, count * 2), Color.Oklch(0.62f, 0.21f, hue).WithAlpha(0.18f));
            ui.DrawPolyline(_points.AsSpan(0, count), 2f, Color.Oklch(0.86f, 0.15f, hue + 12f).WithAlpha(0.85f));
        }
    }

    /// <summary>Rings of light opening outwards from each real onset.</summary>
    private void Pulse(Ui ui, RectF rect)
    {
        float cx = rect.X + rect.W * 0.5f;
        float cy = rect.Y + rect.H * 0.5f;
        float reach = MathF.Min(rect.W, rect.H) * 0.48f;
        int segments = 44;

        for (int ring = 0; ring < _rings.Length; ring++)
        {
            float age = _rings[ring];
            if (age < 0f)
            {
                continue;
            }

            float life = Math.Clamp(age / RingLife, 0f, 1f);
            float radius = reach * (0.12f + life * 0.88f);

            Color color = Color.Oklch(0.72f, 0.19f, Hue + ring * 34f + life * 60f)
                .WithAlpha((1f - life) * (0.35f + _beat * 0.30f));

            for (int i = 0; i < segments; i++)
            {
                float a = Tau * i / segments;
                float b = Tau * (i + 1) / segments;

                ui.DrawLine(
                    cx + MathF.Cos(a) * radius, cy + MathF.Sin(a) * radius,
                    cx + MathF.Cos(b) * radius, cy + MathF.Sin(b) * radius,
                    2f,
                    color);
            }
        }

        ui.DrawCircle(cx, cy, 10f + _beat * 16f, Color.Oklch(0.88f, 0.15f, Hue + 24f).WithAlpha(0.32f));
    }

    /// <summary>An LED matrix: each column rises like a level meter, hue walking left to right.</summary>
    private void Grid(Ui ui, RectF rect)
    {
        int cols = Math.Clamp((int)(rect.W / 20f), 8, 26);
        int rows = Math.Clamp((int)(rect.H / 20f), 4, 14);
        float cell = MathF.Min(rect.W / cols, rect.H / rows);
        float size = cell * 0.78f;
        float left = rect.X + (rect.W - cell * cols) / 2f;
        float top = rect.Y + (rect.H - cell * rows) / 2f;

        for (int c = 0; c < cols; c++)
        {
            float level = (0.18f + _bands[c * Bands / cols] * 0.82f) * rows;

            for (int r = 0; r < rows; r++)
            {
                float lit = Math.Clamp(level - (rows - r) + 1f, 0f, 1f);

                Color color = lit > 0.01f
                    ? Color.Oklch(0.50f + lit * 0.34f, 0.22f, Hue + c * 5f + lit * 24f)
                        .WithAlpha(0.30f + lit * 0.65f)
                    : Color.Oklch(0.34f, 0.02f, Hue).WithAlpha(0.45f);

                ui.DrawRect(
                    new RectF(
                        left + c * cell + (cell - size) / 2f,
                        top + r * cell + (cell - size) / 2f,
                        size,
                        size),
                    color,
                    MathF.Min(3f, size / 3f));
            }
        }
    }

    /// <summary>Dust drifting in slow orbits, brightening where the music pushes.</summary>
    private void Nebula(Ui ui, RectF rect)
    {
        float cx = rect.X + rect.W * 0.5f;
        float cy = rect.Y + rect.H * 0.5f;
        float span = MathF.Min(rect.W, rect.H) * 0.42f;
        int count = 44;

        for (int i = 0; i < count; i++)
        {
            float seed = Scatter(i * 7 + 3);
            float band = _bands[i * Bands / count];
            float angle = seed * Tau + _time * (0.10f + seed * 0.22f);
            float distance = span * (0.15f + seed * 0.95f);

            float x = cx + MathF.Cos(angle) * distance;
            float y = cy + MathF.Sin(angle * 1.3f) * distance * 0.8f;
            float radius = 1.6f + band * 7f + seed * 2f;
            float hue = Hue + seed * 180f;

            ui.DrawCircle(x, y, radius * 2.6f, Color.Oklch(0.62f, 0.20f, hue).WithAlpha(0.10f + band * 0.12f));
            ui.DrawCircle(x, y, radius, Color.Oklch(0.80f, 0.16f, hue).WithAlpha(0.35f + band * 0.5f));
        }
    }
}

// ---------------------------------------------------------------------------
// Numbers and colours.
// ---------------------------------------------------------------------------

internal static class Format
{
    public static string Time(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        int total = (int)seconds;
        int hours = total / 3600;
        int minutes = total / 60 % 60;
        int rest = total % 60;

        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{rest:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}:{rest:00}");
    }

    public static string Count(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>A track whose tags never gave a length reads as unknown, not as zero.</summary>
    public static string Length(double seconds) => seconds > 0 ? Time(seconds) : "--:--";

    /// <summary>"Artist · Album", or whichever half the tags actually gave us.</summary>
    public static string Credit(string artist, string album) => (artist.Length, album.Length) switch
    {
        (0, 0) => "Unknown artist",
        (0, _) => album,
        (_, 0) => artist,
        _ => $"{artist} · {album}",
    };

    /// <summary>"1992 · Rock · 320 kbps · Track 4", skipping whatever the tags left out.</summary>
    public static string Meta(Details details)
    {
        List<string> parts = new(4);

        if (details.Year > 0)
        {
            parts.Add(details.Year.ToString(CultureInfo.InvariantCulture));
        }

        if (details.Genre.Length > 0)
        {
            parts.Add(details.Genre);
        }

        if (details.Bitrate > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{details.Bitrate / 1000} kbps"));
        }

        if (details.TrackNumber > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"Track {details.TrackNumber}"));
        }

        return string.Join(" · ", parts);
    }
}

internal static class Palette
{
    /// <summary>A stable hue per file, so a track keeps its colour between runs.</summary>
    public static float HueOf(string path)
    {
        uint hash = 2166136261u;

        foreach (char c in path)
        {
            hash ^= c;
            hash *= 16777619;
        }

        return hash % 360;
    }
}

// The managed pointer is zero before the first input event, so it cannot distinguish
// a parked pointer from one at the client origin. The OS hit test can, and also covers
// the custom caption's resize border.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class MusicWin32
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    internal static extern int GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    internal static extern nint WindowFromPoint(Point point);
}
