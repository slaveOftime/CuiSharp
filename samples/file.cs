// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@1.6.*

// ---------------------------------------------------------------------------
// File Preview — a native CuiSharp app that previews one or more files, and
// edits text files that git tracks. With no path it opens an untitled
// Markdown draft that autosaves until Save picks a real file. Each path keeps
// its own window placement and translucent footer tint.
//
//   run     dotnet run file.cs                       untitled Markdown draft
//           dotnet run file.cs -- <path> [more files...]
//           dotnet run file.cs -- --size 900,800 --pos 120,80
//           cat notes.md | dotnet run file.cs -- --type md --stdin
//   ship    dotnet publish file.cs -c Release -o .
//   drive   dotnet cui tree|png|session -p file.cs -- <path>
//
// STRUCTURE (top to bottom)
//   Entry            FileCli -> FileApp -> CuiApp.Run
//   DocumentLoader   background reads: file, stdin, pair, git status, HEAD
//   PageHistory      bounded Back stack of visited pages
//   FileApp          window shell: document lifecycle, body views, actions
//   FileViews        per-path window placement and footer tint records
//   ColorSwatches    pastel footer paper dots and their window tints
//   WindowChrome     focused/unfocused chrome, placement and tint writes
//   DraftWorkspace   autosave, save picker, commit/discard and close dialog
//   InfoPage         metadata card for files without a preview
//   HeaderBar        title, status badges and view actions
//   FooterBar        status line, caret/diff readings and tint dots
//   DraftStore       untitled drafts: folder, startup scan, atomic write
//   FileKinds        extension to kind, tokenizer and buffer hints
//   FileLabels       names, sizes, durations and exception messages
//   AppTheme         the design tokens this app draws with
//   MarkdownPreview  .md pages: layout, inline images, links
//   MermaidDiagram   ```mermaid fences as node graphs and donuts
//   ImageTexture     the zoom/pan viewer's decoded picture
//   CsvTable         a parsed .csv/.tsv, sortable and virtualized
//   HistoryBrowser   git history, commit details/diffs and blame
//   InfoRows         shared info-row and metric drawing
//   InspectionView   bounded overview, hex pages and lazy strings
//   CsvTableView     lazy CSV parse, sorting and grid state
//   FileContent      one file's text or bytes, loaded off the frame thread
//   FilePair         two text files compared side by side
//   FileFacts        what a path is, before anything is opened
//   FileInspection   bounded analysis: signature, entropy, strings, hex
//   FileFormats      format detection from the first bytes
//   MediaFacts       duration and resolution from a container header
//   Git              status, diff, blame and log for one path
//   IconFiles        .ico decoding
//   ImageFiles       .png/.jpg decoding
//   Native           the Win32 calls CUI does not wrap
//
// CRITICAL
//   - A frame is synchronous; reads, Git and analysis run through Mutation.
//   - Ui and every scope are ref structs: `using`, never capture, never await.
//   - Only a bounded sample is inspected; hex pages are read on demand.
//   - A frame allocates 0 B in steady state: hoist labels and ids.
//   - Devices, FIFOs, sockets and pipes are described, never opened.
// ---------------------------------------------------------------------------

#:property PublishAot=true
#:property OutputType=WinExe
#:property ApplicationIcon=file.ico
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true
#:property AllowUnsafeBlocks=true

using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using CuiSharp;
using CuiSharp.Hosting;

FileCli cli = FileCli.Parse(args);
using FileApp app = new(cli);
return CuiApp.Run(app.Options, app.Draw);

/// Command-line options. Paths are made absolute and de-duplicated; a path that
/// is missing or a folder is kept, so the page can say what it is.
internal sealed class FileCli
{
    public string[] Paths { get; init; } = [];
    public int? Width { get; init; }
    public int? Height { get; init; }
    public int? X { get; init; }
    public int? Y { get; init; }
    public string? Type { get; init; }
    public bool Stdin { get; init; }

    public static FileCli Parse(string[] args)
    {
        List<string> paths = new();
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        int? width = null;
        int? height = null;
        int? x = null;
        int? y = null;
        string? type = null;
        bool stdin = false;

        for (int i = 0; i < args.Length; i++)
        {
            string argument = args[i];
            if (argument == "--")
            {
                for (i++; i < args.Length; i++)
                {
                    AddPath(args[i], paths, seen);
                }
                continue;
            }

            if (argument == "--stdin")
            {
                stdin = true;
                continue;
            }

            if (argument.StartsWith("--", StringComparison.Ordinal))
            {
                string key = argument;
                string? value = null;
                int equals = argument.IndexOf('=');
                if (equals > 0)
                {
                    key = argument[..equals];
                    value = argument[(equals + 1)..];
                }

                if (key is "--size" or "--pos" or "--type")
                {
                    if (value is null && i + 1 < args.Length)
                    {
                        value = args[++i];
                    }

                    value ??= string.Empty;
                    if (key == "--type")
                    {
                        type = value;
                    }
                    else if (key == "--size" && TryParsePair(value, out int widthValue, out int heightValue))
                    {
                        if (widthValue > 0)
                        {
                            width = widthValue;
                        }
                        if (heightValue > 0)
                        {
                            height = heightValue;
                        }
                    }
                    else if (key == "--pos" && TryParsePair(value, out int xValue, out int yValue))
                    {
                        x = xValue;
                        y = yValue;
                    }
                }
                continue;
            }

            AddPath(argument, paths, seen);
        }

        return new FileCli
        {
            Paths = [.. paths],
            Width = width,
            Height = height,
            X = x,
            Y = y,
            Type = string.IsNullOrWhiteSpace(type) ? null : type,
            Stdin = stdin,
        };
    }

    private static void AddPath(string argument, List<string> paths, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(argument);
        }
        catch
        {
            return;
        }

        if (seen.Add(full))
        {
            paths.Add(full);
        }
    }

    private static bool TryParsePair(string text, out int first, out int second)
    {
        first = 0;
        second = 0;
        string[] parts = text.Split([',', 'x', 'X', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out first)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out second);
    }
}

internal sealed record StdinContent(string Text);

/// What the file is. <see cref="ViewMode"/> is what is on screen; a text file
/// can also be shown as a diff.
internal enum FileKind
{
    Text,
    Markdown,
    Image,
    Csv,
    Video,
    Binary,     // anything whose first bytes are not text; inspectable, not editable
}

internal enum ViewMode
{
    Text,
    Markdown,
    Image,
    Diff,
    Csv,
    Info,       // size, dates, format, and whatever the container tells us
    Inspect,    // bounded analysis, strings and paged hex for any readable file
    Compare,    // two selected text files, side by side
    Blame,      // lazy git blame for the current tracked text file
    History,    // lazy, bounded git log for a file or a repository folder
    CommitDiff, // one file changed by the selected commit, parent -> commit
}

/// <summary>The background reads for the current document: text, stdin, pair, git status and HEAD.</summary>
internal sealed class DocumentLoader : IDisposable
{
    private Mutation<FileContent>? _load;
    private Mutation<StdinContent>? _stdinLoad;
    private Mutation<GitInfo>? _gitLoad;
    private Mutation<string>? _headLoad;
    private Mutation<FilePair>? _pairLoad;

    public bool FileLoadRunning => _load is { IsRunning: true };

    public bool PairRunning => _pairLoad is { IsRunning: true };

    public bool AnyLoadRunning => _load is { IsRunning: true } || _stdinLoad is { IsRunning: true };

    public void CancelHead()
    {
        _headLoad?.Dispose();
        _headLoad = null;
    }

    public void Reset()
    {
        _load?.Dispose();
        _load = null;
        _stdinLoad?.Dispose();
        _stdinLoad = null;
        _gitLoad?.Dispose();
        _gitLoad = null;
        _headLoad?.Dispose();
        _headLoad = null;
        _pairLoad?.Dispose();
        _pairLoad = null;
    }

    public void LoadFile(string path, FileKind kind)
    {
        _load = new Mutation<FileContent>(token => FileContent.LoadAsync(path, kind, token)) { Name = "file" };
        _load.Run();
    }

    public FileContent? PollLoad(out string? error)
    {
        error = null;
        if (_load is not { } load)
        {
            return null;
        }

        if (load.Latest is { } content)
        {
            _load = null;
            load.Dispose();
            return content;
        }

        if (load.Error is { } failure)
        {
            error = FileLabels.Describe(failure);
            _load = null;
            load.Dispose();
        }
        return null;
    }

    public void LoadStdin()
    {
        _stdinLoad = new Mutation<StdinContent>(token => ReadStdinAsync(token)) { Name = "stdin" };
        _stdinLoad.Run();
    }

    public StdinContent? PollStdin(out string? error)
    {
        error = null;
        if (_stdinLoad is not { } load)
        {
            return null;
        }

        if (load.Latest is { } content)
        {
            _stdinLoad = null;
            load.Dispose();
            return content;
        }

        if (load.Error is { } failure)
        {
            error = FileLabels.Describe(failure);
            _stdinLoad = null;
            load.Dispose();
        }
        return null;
    }

    public void LoadPair(string left, string right)
    {
        _pairLoad = new Mutation<FilePair>(token => FilePair.LoadAsync(left, right, token)) { Name = "pair" };
        _pairLoad.Run();
    }

    public FilePair? PollPair(out string? error)
    {
        error = null;
        if (_pairLoad is not { } load)
        {
            return null;
        }

        if (load.Latest is { } pair)
        {
            _pairLoad = null;
            load.Dispose();
            return pair;
        }

        if (load.Error is { } failure)
        {
            error = FileLabels.Describe(failure);
            _pairLoad = null;
            load.Dispose();
        }
        return null;
    }

    public void LoadGit(string path)
    {
        _gitLoad?.Dispose();
        _gitLoad = new Mutation<GitInfo>(token => Git.ReadAsync(path, token)) { Name = "git" };
        _gitLoad.Run();
    }

    public GitInfo? PollGit()
    {
        if (_gitLoad is not { } load)
        {
            return null;
        }

        if (load.Latest is { } git)
        {
            _gitLoad = null;
            load.Dispose();
            return git;
        }

        if (load.Error is not null)
        {
            _gitLoad = null;
            load.Dispose();
        }
        return null;
    }

    public void LoadHead(string path)
    {
        if (_headLoad is not null)
        {
            return;
        }

        _headLoad = new Mutation<string>(async token => await Git.ReadHeadAsync(path, token) ?? string.Empty) { Name = "head" };
        _headLoad.Run();
    }

    public string? PollHead(out bool footerDirty)
    {
        footerDirty = false;
        if (_headLoad is not { } load)
        {
            return null;
        }

        if (load.Latest is { } head)
        {
            _headLoad = null;
            load.Dispose();
            footerDirty = true;
            return head;
        }

        if (load.Error is not null)
        {
            _headLoad = null;
            load.Dispose();
            return string.Empty;
        }
        return null;
    }

    public void Dispose() => Reset();

    private static async Task<StdinContent> ReadStdinAsync(CancellationToken token)
    {
        const int maxChars = 32 * 1024 * 1024;
        await using Stream stream = Console.OpenStandardInput();
        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 64 * 1024, leaveOpen: true);
        StringBuilder text = new();
        char[] buffer = new char[16 * 1024];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            if (text.Length + read > maxChars)
            {
                throw new IOException("Standard input is larger than 32 MB.");
            }

            text.Append(buffer, 0, read);
        }

        return new StdinContent(text.ToString());
    }
}

/// <summary>A page Back can return to: the file, and the view it was shown in.</summary>
internal readonly record struct Page(string Path, ViewMode Mode);

/// <summary>The bounded Back stack of visited pages.</summary>
internal sealed class PageHistory
{
    private const int Max = 64;

    private readonly List<Page> _pages = [];

    public bool CanGoBack => _pages.Count > 0;

    public void Remember(Page page)
    {
        if (_pages.Count >= Max)
        {
            _pages.RemoveAt(0);
        }

        _pages.Add(page);
    }

    public bool TryPop(out Page page)
    {
        if (_pages.Count == 0)
        {
            page = default;
            return false;
        }

        page = _pages[^1];
        _pages.RemoveAt(_pages.Count - 1);
        return true;
    }

    public bool LastIs(string? path, ViewMode? mode = null)
    {
        if (_pages.Count == 0 || !string.Equals(_pages[^1].Path, path, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return mode is null || _pages[^1].Mode == mode;
    }

    public void RenamePath(string oldPath, string target)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            Page page = _pages[i];
            if (string.Equals(page.Path, oldPath, StringComparison.OrdinalIgnoreCase))
            {
                _pages[i] = page with { Path = target };
            }
        }
    }
}

internal sealed class FileApp : IDisposable
{
    private readonly string[] _paths;            // the files passed on the command line
    private readonly bool _stdin;
    private string? _typeOverride;
    private readonly WindowChrome _chrome;
    private readonly DraftWorkspace _drafts;
    private readonly HistoryBrowser _historyBrowser;
    private readonly HeaderBar _header;
    private readonly FooterBar _footerBar;
    private readonly InfoPage _info;
    private readonly List<string> _documents = [];   // navigable pages: arguments or restored drafts
    private readonly PageHistory _history = new();
    private readonly MarkdownPreview _markdown = new();
    private readonly ImageTexture _viewer = new();
    private readonly DocumentLoader _loader = new();

    private string? _path;           // the page on screen: an argument, a link or a draft
    private int _index;              // the document that page came from, if any
    private bool _started;
    private bool _isStdin;
    private bool _isDraft;
    private FileKind _kind;
    private ViewMode _mode;
    private string _dir = Directory.GetCurrentDirectory();
    private string _lang = "text";
    private string _scrollId = "md-scroll";   // one scroll position per page
    private string? _text;              // the loaded text; the editor buffer in text mode
    private int _cap;                   // the editor's buffer capacity, in UTF-8 bytes
    private bool _dirty;
    private bool _openForEdit;
    private string? _notice;            // "Saved"/"Reloaded"; drawn once, then cleared
    private string? _error;
    private FileFacts? _facts;          // size, dates and format, for the info page
    private GitInfo _gitInfo = GitInfo.None;
    private string? _head;              // the file's text at HEAD, read only when a diff is shown
    private string? _comparePath;       // the right-hand file in a two-file comparison
    private string? _compareText;
    private int _compareCursor;
    private CodeEditorResult _editor;
    private DiffResult _diff;
    private int _diffCursor;
    private ImageView _view;            // the viewer's zoom and pan, kept between frames
    private string? _imgPath;

    private readonly CsvTableView _csv = new();
    private readonly InspectionView _inspect = new();

    // A texture is referenced by the frame that drew it until that frame is
    // flushed, so it can only be destroyed before the next frame draws.
    // The preview queues its own handles; the viewer holds one, released here.
    private bool _releaseViewer;

    public FileApp(FileCli cli)
    {
        _paths = cli.Paths;
        _stdin = cli.Stdin;
        _typeOverride = cli.Type;
        _drafts = new DraftWorkspace();
        _historyBrowser = new HistoryBrowser(this);
        _header = new HeaderBar(this);
        _footerBar = new FooterBar(this);
        _info = new InfoPage(this);
        if (!_stdin && _paths.Length == 0)
        {
            _drafts.Restore(_documents);
        }
        else
        {
            _documents.AddRange(_paths);
        }

        string? initialView = !_stdin && _documents.Count > 0 ? _documents[0] : null;
        bool explicitGeometry = cli.Width is not null || cli.Height is not null
            || cli.X is not null || cli.Y is not null;
        _chrome = new WindowChrome(initialView, explicitGeometry, cli.X, cli.Y);

        Options = new CuiAppOptions
        {
            Title = cli.Stdin ? "stdin" : _paths.Length > 0 ? Path.GetFileName(_paths[0]) : "Untitled",
            Width = cli.Width ?? 760,
            Height = cli.Height ?? 960,
            MinWidth = 20,
            MinHeight = 20,
            Theme = Theme.Dark,
            Accent = Accent.Violet,
            CustomTitleBar = true,
            LiveAttach = true,
            Renderer = Renderer.Software,
            Backdrop = Backdrop.BlurAlways,
            Placement = _chrome.InitialPlacement,
        };
        Options.Closing = OnClosing;
        Options.Closed = _chrome.OnClosed;
        Options.WindowCreated += _chrome.OnWindowCreated;
    }

    public CuiAppOptions Options { get; }

    // ---- context for the focused panels ----------------------------------

    internal string? DocumentPath => _path;

    internal ViewMode Mode { get => _mode; set => _mode = value; }

    internal FileKind DocumentKind => _kind;

    internal bool IsStdin => _isStdin;

    internal bool IsDraft => _isDraft;

    internal bool IsDirty => _dirty;

    internal string DraftName => _path is { } path ? _drafts.NameOf(path) ?? "Untitled" : "Untitled";

    internal bool IsSaving => _drafts.IsSaving;

    internal string? TextContent => _text;

    internal FileFacts? Facts => _facts;

    internal string? ComparePath => _comparePath;

    internal string? CompareText => _compareText;

    internal string? HeadText => _head;

    internal string? ImagePath => _imgPath;

    internal CodeEditorResult Editor => _editor;

    internal DiffResult Diff => _diff;

    internal ImageTexture Viewer => _viewer;

    internal MarkdownPreview Markdown => _markdown;

    internal CsvTableView Csv => _csv;

    internal InspectionView Inspect => _inspect;

    internal int DocumentCount => _documents.Count;

    internal int DocumentIndex => _index;

    internal bool CanGoBackNow => _history.CanGoBack;

    internal GitInfo GitStatus { get => _gitInfo; set => _gitInfo = value; }

    internal HistoryBrowser History => _historyBrowser;

    internal WindowChrome Chrome => _chrome;

    internal string? ErrorText { get => _error; set => _error = value; }

    internal string? NoticeText { get => _notice; set => _notice = value; }

    internal string Language { get => _lang; set => _lang = value; }

    internal void ClearFooter() => _footerBar.Invalidate();

    internal void ClearTransient()
    {
        _notice = null;
        _error = null;
        _footerBar.Invalidate();
    }

    internal void SetDiff(DiffResult diff) => _diff = diff;

    internal void RememberPage(string path, ViewMode mode) => _history.Remember(new Page(path, mode));

    internal void NavigateTo(string path, ViewMode? mode, bool edit = false) => Navigate(path, mode, edit);

    internal void LoadDocument(int index) => LoadFor(index);

    internal void GoBackPage() => GoBack();

    internal void SaveCurrent(Ui ui) => Save(ui);

    internal void ReloadCurrent() => Reload();

    internal void ShowCurrentDetails() => ShowDetails();

    internal void ShowCurrentInspect() => ShowInspect();

    internal void ShowCurrentText() => ShowText();

    internal void ShowCurrentPreview() => ShowPreview();

    internal void EnsureHeadText() => EnsureHead();

    internal void EditFromDiff()
    {
        _mode = _kind is FileKind.Csv ? ViewMode.Csv : ViewMode.Text;
        _head = null;
        _loader.CancelHead();
        _footerBar.Invalidate();
        _csv.Ensure(_kind, _text);
    }

    internal void EditWorkingTreeFile(string repoPath) => OpenWorkingTreeFileForEdit(repoPath);

    internal string? FirstMarkdownImage()
    {
        if (_mode is ViewMode.Markdown && _text is not null)
        {
            _markdown.EnsureParsed(_text, _dir);
            return _markdown.FirstImagePath;
        }
        return null;
    }

    internal void OpenImagePath(string path) => OpenImage(path);

    internal void DrawEmptyState(Ui ui) => DrawEmpty(ui);

    public void Dispose()
    {
        _loader.Dispose();
        _csv.Dispose();
        _inspect.Dispose();
        _historyBrowser.Dispose();
        _drafts.Dispose();
        _chrome.Dispose();
        _viewer.Dispose();
    }

    public void Draw(Ui ui)
    {
        if (!_started)
        {
            _started = true;
            if (_stdin)
            {
                StartStdin();
            }
            else if (_paths.Length == 2 && FileFacts.ForPath(_paths[0]).CanReadBytes
                && FileFacts.ForPath(_paths[1]).CanReadBytes)
            {
                OpenPair();
            }
            else if (_paths.Length == 0)
            {
                StartDraft();
            }
            else
            {
                LoadFor(0);
                _historyBrowser.FocusHistoryFilter = _mode is ViewMode.History && _historyBrowser.IsGitFolder;
            }
        }

        // Focus is app chrome too: an inactive window keeps the readable content
        // but drops the tint, focus ring, header controls and footer colour dots.
        _chrome.Observe(ui);

        // Names outside the bundled faces draw nothing; install the OS faces
        // for CJK and friends once per context.
        ui.UseSystemFontFallbacks();

        if (!_chrome.Focused)
        {
            ui.Focus(0);
        }

        // The mouse's Back button, and Esc, both mean the same thing: leave
        // this page. With nothing to go back to, Esc closes the window.
        if (!_drafts.CloseConfirmOpen)
        {
            if (OperatingSystem.IsWindows() && Native.TakeBack() && _history.CanGoBack)
            {
                GoBack();
            }

            if (ui.KeyPressed(Key.Escape))
            {
                if (_history.CanGoBack)
                {
                    GoBack();
                }
                else if (ui.Window is { NativeWindow: not 0 } window)
                {
                    window.RequestClose();
                }
            }

            // Read the key directly rather than ui.Shortcut: the code editor owns
            // keyboard focus while typing, but Ctrl+S belongs to the document.
            if (_path is not null && !_isStdin && !_drafts.IsSaving
                && (_mode is ViewMode.Text || (_isDraft && _mode is ViewMode.Markdown))
                && (_dirty || _isDraft)
                && ui.KeyPressed(Key.S) && ui.Modifiers == Mods.Ctrl)
            {
                Save(ui);
            }
        }

        // Last frame is flushed, so the pictures it drew can go now.
        _markdown.Collect(ui);
        if (_releaseViewer)
        {
            _releaseViewer = false;
            _viewer.Release(ui);
        }

        _editor = default;
        _diff = default;
        PollLoad();
        PollStdin();
        PollGit();
        PollHead();
        PollTable();
        PollInspection();
        PollPair();
        _historyBrowser.Poll();
        PollFileSave();
        _chrome.PollColorSave();
        PollDraftSave();
        PollDraftCommit(ui);
        PollDraftDiscard(ui);

        ui.ApplyAppTheme();

        using (ui.Column(new Box
        {
            Gap = 6,
            Height = Size.Fill,
            Bg = _chrome.Background,
        }))
        {
            bool hideHeaderAndFooter = !_chrome.Focused && (_mode switch
            {
                ViewMode.Text | ViewMode.Markdown => true,
                _ => false,
            });
            if (!hideHeaderAndFooter)
            {
                _header.Draw(ui);
            }
            DrawBody(ui);
            if (!hideHeaderAndFooter)
            {
                _footerBar.Draw(ui);
            }
        }

        DrawCloseDialog(ui);
    }

    // ---- loading ----------------------------------------------------------

    /// Opens the argument at <paramref name="index"/>, and leaves Back a way
    /// out of whatever was on screen.
    private void LoadFor(int index)
    {
        if ((uint)index >= (uint)_documents.Count)
        {
            return;
        }

        _index = index;
        Navigate(_documents[index], null);
    }

    private void StartDraft()
    {
        _drafts.CreateNew(_documents);
        LoadFor(0);
    }

    /// <summary>
    /// A close request with a draft still around is held back so the dialog can
    /// offer Save, Discard or Cancel; the window stays open until one is chosen.
    /// </summary>
    private bool OnClosing(CuiWindow window) => _drafts.AllowClosing(_isDraft && _dirty);

    /// Opens a file as a new page, remembering the one on screen so Back can
    /// return to it. A link, and the arrows in the header, both come here.
    private void Navigate(string path, ViewMode? mode, bool edit = false)
    {
        if (_path is { } current)
        {
            _history.Remember(new Page(current, _mode));
        }

        Open(path, mode, edit: edit);
    }

    /// Back: the previous page, in the view it was left in. Going back to the
    /// same file costs nothing — its text and its parsed pictures are still here.
    private void GoBack()
    {
        if (!_history.TryPop(out Page page))
        {
            return;
        }

        if (string.Equals(page.Path, _path, StringComparison.OrdinalIgnoreCase))
        {
            Show(page.Mode);
        }
        else
        {
            Open(page.Path, page.Mode);
        }
    }

    /// Starts one background read for the file: its text, its git state, and
    /// HEAD when a text file actually needs a diff. Nothing here blocks a frame.
    /// <paramref name="mode"/> keeps a page's view across Back; null picks the
    /// one its kind wants.
    private void Open(string path, ViewMode? mode, bool startLoad = true, bool edit = false)
    {
        if (startLoad && mode is ViewMode.Compare && _paths.Length == 2)
        {
            OpenPair();
            return;
        }

        _path = path;
        _chrome.SwitchTo(path);
        _openForEdit = edit;
        _isStdin = false;

        _markdown.Reset();
        _csv.Drop();
        _loader.Reset();
        _historyBrowser.ResetForOpen();

        _text = null;
        _cap = 0;
        _dirty = false;
        _notice = null;
        _error = null;
        _drafts.ClearAutosaveError();
        _footerBar.Invalidate();
        _editor = default;
        _diff = default;
        _diffCursor = 0;
        _comparePath = null;
        _compareText = null;
        _compareCursor = 0;
        _head = null;
        _gitInfo = GitInfo.None;
        _imgPath = null;
        _view = default;
        _kind = FileKind.Text;
        _mode = ViewMode.Text;
        _facts = null;
        _inspect.Reset(path);

        if (_drafts.TryGet(path, out DraftDoc? draft) && draft is not null)
        {
            _isDraft = true;
            _isStdin = false;
            _openForEdit = false;
            _typeOverride = null;
            _releaseViewer = true;
            _dir = Directory.GetCurrentDirectory();
            Options.Title = draft.Name;
            _scrollId = "md:" + path;
            _csv.Id = "csv:" + path;
            _kind = FileKind.Markdown;
            _mode = mode ?? ViewMode.Text;
            _lang = "text";
            _text = draft.Text;
            _cap = FileKinds.ComputeCap(draft.Text);
            _dirty = draft.Dirty;
            long draftBytes = Encoding.UTF8.GetByteCount(draft.Text);
            DateTime draftNow = DateTime.Now;
            _facts = new FileFacts(FileFormats.Describe(path), draftBytes, draftNow, draftNow)
            {
                NodeKind = FileNodeKind.File,
                Attributes = FileAttributes.Normal,
                CanReadBytes = true,
            };
            return;
        }

        _isDraft = false;
        _dir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path))
            ?? Directory.GetCurrentDirectory();
        Options.Title = FileLabels.NameOf(path);

        // The scroll keeps its position per id, so a page has its own: coming
        // back to a long document returns to the line it was left on, and a
        // new one starts at the top.
        _scrollId = "md:" + path;

        // Stat the node before choosing a reader. A device, FIFO, socket or
        // named pipe is metadata, not a FileStream waiting to happen.
        _facts = FileFacts.ForPath(path);
        if (_facts.IsDirectory)
        {
            _mode = mode ?? ViewMode.Info;
            if (_mode is ViewMode.History)
            {
                _historyBrowser.IsGitFolder = true;
                _gitInfo = new GitInfo(true, false);
                _historyBrowser.EnsureHistory();
            }
            else if (Git.LooksLikeRepository(path))
            {
                // The .git directory in this folder or an ancestor is enough
                // to show the history page at once; the Git processes start
                // behind its spinner.
                _historyBrowser.IsGitFolder = true;
                _gitInfo = new GitInfo(true, false);
                _mode = ViewMode.History;
                _historyBrowser.EnsureHistory();
            }
            else
            {
                _historyBrowser.LoadFolder(path);
            }
            return;
        }

        if (!_facts.CanReadBytes)
        {
            _mode = mode ?? ViewMode.Info;
            return;
        }

        string? typeOverride = _typeOverride;
        _typeOverride = null;
        _kind = FileKinds.Classify(path, typeOverride);
        _mode = mode ?? _kind switch
        {
            FileKind.Markdown => ViewMode.Markdown,
            FileKind.Image => ViewMode.Image,
            FileKind.Csv => ViewMode.Csv,
            FileKind.Video => ViewMode.Info,
            FileKind.Binary => ViewMode.Inspect,
            _ => ViewMode.Text,
        };
        _lang = FileKinds.LangOf(path, typeOverride);

        // A grid keeps its column widths per id, so a second file with other
        // columns does not inherit the first one's widths.
        _csv.Id = "csv:" + path;

        // A picture the viewer holds belongs to the file being left. When the
        // new file is a picture too, Load frees it as it decodes the new one.
        if (_kind is FileKind.Image)
        {
            _imgPath = path;
        }
        else
        {
            _releaseViewer = true;
        }

        if (!startLoad)
        {
            return;
        }

        _loader.LoadFile(path, _kind);
    }

    private void PollLoad()
    {
        FileContent? content = _loader.PollLoad(out string? error);
        if (content is not null)
        {
            Apply(content);
        }
        else if (error is not null)
        {
            _error = error;
        }
    }

    private void StartStdin()
    {
        _path = "stdin";
        _isStdin = true;
        _loader.LoadStdin();
    }

    private void PollStdin()
    {
        StdinContent? content = _loader.PollStdin(out string? error);
        if (content is not null)
        {
            ApplyStdin(content);
        }
        else if (error is not null)
        {
            _error = error;
        }
    }

    private void ApplyStdin(StdinContent content)
    {
        string type = _typeOverride ?? "txt";
        _typeOverride = null;
        string extension = FileKinds.TypeExtension(type);
        _path = "stdin" + extension;
        _isStdin = true;
        _kind = FileKinds.KindFromType(type);
        _mode = _kind switch
        {
            FileKind.Markdown => ViewMode.Markdown,
            FileKind.Csv => ViewMode.Csv,
            _ => ViewMode.Text,
        };
        _lang = FileKinds.LangOf(_path);
        _dir = Directory.GetCurrentDirectory();
        _text = content.Text;
        _cap = FileKinds.ComputeCap(content.Text);
        long bytes = Encoding.UTF8.GetByteCount(content.Text);
        DateTime now = DateTime.Now;
        _facts = new FileFacts(FileFormats.Describe(_path), bytes, now, now)
        {
            NodeKind = FileNodeKind.File,
            Attributes = FileAttributes.Normal,
            CanReadBytes = false,
        };
        Options.Title = _path;
        _scrollId = "md:stdin";
        _footerBar.Invalidate();
        _error = null;
        if (_kind is FileKind.Csv)
        {
            _csv.Drop();
            _csv.Ensure(_kind, _text);
        }
    }

    private void OpenPair()
    {
        if (_paths.Length != 2)
        {
            return;
        }

        Open(_paths[0], ViewMode.Compare, startLoad: false);
        _comparePath = _paths[1];
        Options.Title = $"Compare - {FileLabels.NameOf(_paths[0])} vs {FileLabels.NameOf(_paths[1])}";
        _loader.LoadPair(_paths[0], _paths[1]);
    }

    private void PollPair()
    {
        FilePair? pair = _loader.PollPair(out string? error);
        if (pair is not null)
        {
            if (pair.IsTextPair)
            {
                _text = pair.Left.Text;
                _compareText = pair.Right.Text;
                _cap = FileKinds.ComputeCap(_text!);
                _kind = pair.Left.Kind;
                _facts = pair.Left.Facts;
                _lang = FileKinds.LangOf(_path!);
                _mode = ViewMode.Compare;
                _footerBar.Invalidate();
            }
            else
            {
                Open(_paths[0], null);
            }
        }
        else if (error is not null)
        {
            _error = error;
            Open(_paths[0], null);
        }
    }

    private void PollGit()
    {
        if (_loader.PollGit() is { } git)
        {
            _gitInfo = git;
            _footerBar.Invalidate();
        }
    }

    private void PollHead()
    {
        string? head = _loader.PollHead(out bool footerDirty);
        if (head is not null)
        {
            _head = head;
            if (footerDirty)
            {
                _footerBar.Invalidate();
            }
        }
    }

    private void PollTable()
    {
        CsvPollResult poll = _csv.Poll();
        if (poll.Error is { } error)
        {
            _error = error;
        }
        else if (poll.Applied)
        {
            _error = null;
            _footerBar.Invalidate();
        }
    }

    private void PollInspection()
    {
        if (_inspect.Poll(out string? error))
        {
            _footerBar.Invalidate();
        }
        if (error is not null)
        {
            _error = error;
        }
    }

    private void Apply(FileContent content)
    {
        bool keepTextMode = _openForEdit;
        _openForEdit = false;
        _gitInfo = content.Status;
        _head = content.Head;
        _facts = content.Facts;
        _error = null;
        _footerBar.Invalidate();

        // The extension was only a guess. The first bytes can turn a text file
        // into a binary one. A binary opens in the inspector; a text file too
        // large for the editor keeps its metadata page, with Inspect available.
        if (content.Kind != _kind)
        {
            _kind = content.Kind;
            if (_kind is FileKind.Binary && _mode is ViewMode.Text)
            {
                _mode = ViewMode.Inspect;
            }
        }

        if (content.Inspection is { } inspection)
        {
            _inspect.Apply(inspection);
        }

        if (content.Text is not { } text)
        {
            if (_kind is FileKind.Binary)
            {
                if (_mode is not (ViewMode.Info or ViewMode.Inspect))
                {
                    _mode = ViewMode.Inspect;
                }
            }
            else if (_kind is not FileKind.Image && _mode is not (ViewMode.Info or ViewMode.Inspect))
            {
                _mode = ViewMode.Info;
            }
            return;
        }

        _text = text;
        _cap = FileKinds.ComputeCap(text);

        if (_mode is ViewMode.Blame)
        {
            _historyBrowser.EnsureBlame();
        }
        else if (_mode is ViewMode.History)
        {
            _historyBrowser.EnsureHistory();
        }

        // A tracked file with local changes opens as a diff, but only while the
        // frame is still showing the mode LoadFor chose: a click on Code/Edit
        // while the read was in flight must not be undone.
        if (_kind is FileKind.Text && _mode is ViewMode.Text && !keepTextMode
            && _gitInfo is { Tracked: true, Changed: true } && _head is not null)
        {
            _mode = ViewMode.Diff;
        }
    }

    /// Reads HEAD only for a diff that is about to be drawn. The result is
    /// dropped when Code closes the diff, so a huge file is not kept twice.
    private void EnsureHead()
    {
        if (_head is not null || _path is not { } path)
        {
            return;
        }

        _loader.LoadHead(path);
    }

    private void RefreshGit()
    {
        if (_isStdin || _isDraft || _historyBrowser.IsGitFolder || _path is not { } path
            || _kind is FileKind.Image or FileKind.Video or FileKind.Binary)
        {
            return;
        }

        _loader.LoadGit(path);
    }

    // ---- body -------------------------------------------------------------

    private void DrawBody(Ui ui)
    {
        switch (_mode)
        {
            case ViewMode.Text:
                DrawText(ui);
                break;
            case ViewMode.Markdown:
                DrawMarkdown(ui);
                break;
            case ViewMode.Image:
                DrawImage(ui);
                break;
            case ViewMode.Diff:
                DrawDiff(ui);
                break;
            case ViewMode.Csv:
                _csv.Draw(ui, _kind, _text, _error);
                break;
            case ViewMode.Info:
                _info.Draw(ui);
                break;
            case ViewMode.Inspect:
                DrawInspect(ui);
                break;
            case ViewMode.Compare:
                DrawCompare(ui);
                break;
            case ViewMode.Blame:
                _historyBrowser.DrawBlame(ui);
                break;
            case ViewMode.History:
                _historyBrowser.DrawHistory(ui);
                break;
            case ViewMode.CommitDiff:
                _historyBrowser.DrawCommitDiff(ui);
                break;
        }
    }

    private void DrawInspect(Ui ui)
    {
        if (_facts is not { } facts)
        {
            DrawEmpty(ui);
            return;
        }

        InspectDrawResult result = default;
        _inspect.Draw(ui, _path, facts, _error, _loader.FileLoadRunning, ref result);
        if (result.ErrorChanged)
        {
            _error = result.Error;
        }
        if (result.Notice is { } notice)
        {
            _notice = notice;
        }
        if (result.FooterDirty)
        {
            _footerBar.Invalidate();
        }
        if (result.NavigateTo is { } target)
        {
            Navigate(target, null);
        }
    }
    private void DrawText(Ui ui)
    {
        if (_text is null)
        {
            DrawEmpty(ui);
            return;
        }

        // The editor keeps the text in its own buffer and draws only the lines
        // in view, so a large file scrolls like a small one. The tighter size
        // keeps the text view compact; the native editor's own chrome cannot
        // be disabled from the app layer today.
        _editor = ui.CodeEditor("text", ref _text, _cap, new CodeEditorOpts
        {
            Width = Size.Fill,
            Height = -1,
            Size = 12,
            Lang = _lang,
            ReadOnly = _isStdin || _drafts.IsSaving,
        });

        if (_editor.Changed)
        {
            _dirty = true;
            _footerBar.Invalidate();
            if (_text is { } edited && edited.Length * 3 >= _cap - 1024)
            {
                _cap = Math.Max(_cap * 2, FileKinds.ComputeCap(edited));
            }

            if (_isDraft && _path is { } draftPath)
            {
                _drafts.Autosave(draftPath, _text ?? string.Empty);
            }
        }
    }

    private void DrawMarkdown(Ui ui)
    {
        if (_text is null)
        {
            DrawEmpty(ui);
            return;
        }

        _markdown.EnsureParsed(_text, _dir);

        // The rect is last frame's, which is what a size decision needs: the
        // scroll is laid out at the end of the frame that opened it.
        RectF viewport = ui.RectOf(_scrollId);
        _markdown.SetViewport(viewport);

        string? open;
        using (ui.Scroll(new ScrollOpts
        {
            Id = _scrollId,
            Height = Size.Fill,
            Width = Size.Fill,
            FadeEdges = true,
        }))
        using (ui.Box(new Box { PadX = 8, Height = Size.Fill }))
        {
            open = _markdown.Draw(ui);
        }

        if (_markdown.LoadVisible(ui, viewport))
        {
            ui.RequestRedraw();
        }

        if (open is not null)
        {
            OpenLink(open);
        }
    }

    private void DrawImage(Ui ui)
    {
        if (_imgPath is null)
        {
            DrawEmpty(ui);
            return;
        }

        _viewer.Poll(ui);
        bool decoded = _viewer.Loaded;
        _viewer.Load(ui, _imgPath);
        _viewer.Poll(ui);
        if (_viewer.Loaded && !decoded)
        {
            _footerBar.Invalidate();   // the size is part of it now
        }

        if (_viewer.Loaded)
        {
            ui.ImageViewer("image", _viewer.Handle, _viewer.Width, _viewer.Height, ref _view,
                new ImageViewerOpts { Height = Size.Fill, Checkerboard = true });
        }
        else if (_viewer.Failed)
        {
            // An image with no decoder (SVG, HEIC, ICO…) gets the same page a
            // video does: what it is, how big, where it lives.
            _info.Draw(ui, "This image format has no decoder (PNG, JPEG and ICO are supported).");
        }
    }

    private void DrawDiff(Ui ui)
    {
        if (_text is null)
        {
            DrawEmpty(ui);
            return;
        }

        if (_head is null)
        {
            // Reloading a diff, or opening one whose HEAD read failed, still
            // needs the old text: the same path that Code released is loaded again.
            EnsureHead();

            using (ui.Column(new Box { Gap = 8, Align = Align.Center }))
            {
                ui.Spinner(24);
                ui.Secondary("Loading diff...");
            }
            return;
        }

        // A plain-text language makes CUI tokenize the whole line as one token, and the
        // painter skips tokens that start with a space — so every indented line would
        // render empty. No language means no highlighting, which is what "text" is.
        _diff = ui.DiffView("diff", _head, _text, ref _diffCursor,
            new DiffOpts
            {
                Height = -1,
                Language = _lang == "text" ? null : _lang,
                OldTitle = "HEAD",
                NewTitle = "working tree",
            });
    }

    private void DrawCompare(Ui ui)
    {
        if (_text is null || _compareText is null)
        {
            using (ui.Column(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
            {
                ui.Spinner(28);
                ui.Secondary(_loader.PairRunning ? "Comparing files..." : _error ?? "Nothing to compare");
            }
            return;
        }

        _diff = ui.DiffView("compare", _text, _compareText, ref _compareCursor,
            new DiffOpts
            {
                Height = -1,
                Language = _lang == "text" ? null : _lang,
                OldTitle = FileLabels.NameOf(_path ?? "Left"),
                NewTitle = FileLabels.NameOf(_comparePath ?? "Right"),
            });
    }

    private void OpenWorkingTreeFileForEdit(string repoPath)
    {
        if (_historyBrowser.RepoRoot is not { } root)
        {
            return;
        }

        string full = Path.Combine(root, repoPath.Replace('/', Path.DirectorySeparatorChar));
        if (_path is { } current
            && string.Equals(current, full, StringComparison.OrdinalIgnoreCase)
            && _text is not null
            && _kind is FileKind.Text or FileKind.Markdown or FileKind.Csv)
        {
            ShowText();
            return;
        }

        bool backToHistory = _mode is ViewMode.CommitDiff
            && _history.LastIs(_path, ViewMode.History);
        if (backToHistory)
        {
            Open(full, ViewMode.Text, edit: true);
        }
        else
        {
            Navigate(full, ViewMode.Text, edit: true);
        }
    }

    private void DrawEmpty(Ui ui)
    {
        using (ui.Column(new Box
        {
            Gap = 8,
            Align = Align.Center,
            Height = Size.Fill,
            Justify = Justify.Center,
        }))
        {
            if (_error is null && _loader.AnyLoadRunning)
            {
                ui.Spinner(32);
                ui.Secondary("Loading...");
                return;
            }

            ui.Icon(_path is null ? Icons.File : Icons.CircleAlert, 32, Color.TextMuted);
            ui.Secondary(_path is null
                ? "Pass a file: dotnet run file.cs -- <path>"
                : _error ?? "Nothing to show");
        }
    }

    // ---- actions ----------------------------------------------------------

    private void PollFileSave()
    {
        FileSave? result = _drafts.PollFileSave(out string? error);
        if (result is not null)
        {
            if (_path is not null
                && string.Equals(_path, result.Path, StringComparison.OrdinalIgnoreCase))
            {
                _dirty = false;
                _error = null;
                _notice = "Saved";
                _footerBar.Invalidate();
                _historyBrowser.OnFileSaved();
                RefreshGit();
            }
        }
        else if (error is not null)
        {
            _error = error;
            _notice = null;
        }
    }

    private void Save(Ui ui)
    {
        if (_isStdin || _drafts.IsSaving || _path is not { } path || _text is not { } text)
        {
            return;
        }

        if (_isDraft)
        {
            SaveDraft(ui, closeAfter: false);
            return;
        }

        _error = null;
        _notice = null;
        _footerBar.Invalidate();
        _drafts.BeginFileSave(path, text);
    }

    /// <summary>
    /// A draft has no file the user picked yet, so Save asks where it should go,
    /// writes there and removes the autosave copy only after that write succeeds.
    /// </summary>
    private void SaveDraft(Ui ui, bool closeAfter)
    {
        if (!_isDraft || _path is not { } draftPath || _text is not { } text)
        {
            return;
        }

        DraftSaveStart start = _drafts.StartDraftSave(ui.Window, draftPath, text, closeAfter);
        if (start.Error is { } error)
        {
            _error = error;
            _notice = null;
            return;
        }
        if (start.Started)
        {
            _error = null;
            _notice = null;
            _footerBar.Invalidate();
        }
    }

    private void PollDraftCommit(Ui ui)
    {
        DraftCommitPoll poll = _drafts.PollCommit();
        if (poll.Result is { } result)
        {
            ApplyDraftCommit(result);
            if (poll.RequestClose)
            {
                ui.Window?.RequestClose();
            }
        }
        else if (poll.Error is { } error)
        {
            _error = error;
            _notice = null;
        }
    }

    private void ApplyDraftCommit(DraftCommit result)
    {
        string draftPath = result.DraftPath;
        string target = result.TargetPath;
        for (int i = 0; i < _documents.Count; i++)
        {
            if (string.Equals(_documents[i], draftPath, StringComparison.OrdinalIgnoreCase))
            {
                _documents[i] = target;
            }
        }

        _history.RenamePath(draftPath, target);

        bool isCurrent = _path is { } current
            && string.Equals(current, draftPath, StringComparison.OrdinalIgnoreCase);
        _chrome.Transfer(draftPath, target, isCurrent);

        if (!isCurrent)
        {
            return;
        }

        _path = target;
        _isDraft = false;
        _dirty = false;
        _kind = FileKinds.Classify(target, null);
        _lang = FileKinds.LangOf(target, null);
        if (_mode is ViewMode.Markdown && _kind is not (FileKind.Markdown or FileKind.Csv))
        {
            _mode = ViewMode.Text;
        }
        _dir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(target))
            ?? Directory.GetCurrentDirectory();
        _scrollId = "md:" + target;
        _csv.Id = "csv:" + target;
        _inspect.Rename(target);
        Options.Title = FileLabels.NameOf(target);
        long bytes = Encoding.UTF8.GetByteCount(result.Text);
        DateTime now = DateTime.Now;
        _facts = new FileFacts(FileFormats.Describe(target), bytes, now, now)
        {
            NodeKind = FileNodeKind.File,
            Attributes = FileAttributes.Normal,
            CanReadBytes = true,
        };
        _error = null;
        _notice = "Saved";
        _footerBar.Invalidate();
        _historyBrowser.OnFileSaved();
        _markdown.Reset();
        RefreshGit();
    }

    private void PollDraftSave()
    {
        _drafts.PollAutosave(out bool clearError, out string? error);
        if (clearError)
        {
            _error = null;
        }
        if (error is not null)
        {
            _error = error;
        }
    }

    private void DiscardDraftsAndClose(Ui ui)
    {
        if (_drafts.StartDiscard())
        {
            ui.Window?.RequestClose();
        }
    }

    private void PollDraftDiscard(Ui ui)
    {
        DraftDiscardPoll poll = _drafts.PollDiscard();
        if (poll.RemovedPaths is { } removed)
        {
            _chrome.ForgetAll(removed);
            _documents.Clear();
            if (poll.RequestClose)
            {
                ui.Window?.RequestClose();
            }
        }
    }

    private void DrawCloseDialog(Ui ui)
    {
        using (OpenScope dlg = ui.Dialog("Close with unsaved drafts?", ref _drafts.CloseConfirmOpen, new DialogOpts
        {
            Description = _drafts.CloseDescription,
            Width = 460,
        }))
        {
            if (!dlg.Open || !_drafts.CloseConfirmOpen)
            {
                return;
            }

            using (ui.DialogFooter())
            {
                if (ui.Button("Cancel"))
                {
                    _drafts.CancelClose();
                }

                if (ui.Button(_drafts.Count > 1 ? "Discard all" : "Discard", new ButtonOpts { Variant = ButtonVariant.Danger }))
                {
                    DiscardDraftsAndClose(ui);
                }

                if (_isDraft && _text is not null
                    && ui.Button("Save...", new ButtonOpts { Variant = ButtonVariant.Primary }))
                {
                    SaveDraft(ui, closeAfter: true);
                }
            }
        }
    }

    private void Reload()
    {
        if (_isStdin || _isDraft || _drafts.IsSaving || _path is not { } path)
        {
            return;
        }

        // From the viewer, Reload re-decodes the picture. Reloading the file the
        // viewer was opened from would drop the picture and go back to the page.
        if (_mode is ViewMode.Image && _imgPath is not null)
        {
            _releaseViewer = true;
            _view = default;
            _notice = "Reloaded";
            _footerBar.Invalidate();
            return;
        }

        if (_mode is ViewMode.Compare && _paths.Length == 2)
        {
            OpenPair();
            _notice = "Reloaded";
            return;
        }

        // The same page, so the same view, and no history entry: a reload is
        // not somewhere Back should go.
        ViewMode? mode = _mode switch
        {
            ViewMode.Text when _kind is not FileKind.Image => ViewMode.Text,
            ViewMode.Diff when _kind is FileKind.Text or FileKind.Csv => ViewMode.Diff,
            ViewMode.Info => ViewMode.Info,
            ViewMode.Inspect => ViewMode.Inspect,
            ViewMode.Blame => ViewMode.Blame,
            ViewMode.History => ViewMode.History,
            ViewMode.CommitDiff => ViewMode.History,
            _ => (ViewMode?)null,
        };

        Open(path, mode);
        _notice = "Reloaded";
    }

    private void ShowInspect()
    {
        if (_mode is ViewMode.Inspect)
        {
            return;
        }

        if (_path is { } path)
        {
            _history.Remember(new Page(path, _mode));
        }

        _mode = ViewMode.Inspect;
        _footerBar.Invalidate();
    }

    private void ShowDetails()
    {
        if (_history.LastIs(_path))
        {
            GoBack();
        }
        else
        {
            Show(ViewMode.Info);
        }
    }

    private void ShowText()
    {
        _mode = ViewMode.Text;
        _markdown.Reset();
        _csv.Drop();
        _footerBar.Invalidate();
    }

    private void ShowPreview()
    {
        _mode = _kind is FileKind.Csv ? ViewMode.Csv : ViewMode.Markdown;
        _csv.Ensure(_kind, _text);
        _footerBar.Invalidate();
    }

    /// Another view of the file already loaded, which is what Back restores:
    /// its text and its parsed pictures are still here.
    private void Show(ViewMode mode)
    {
        _mode = mode;
        _releaseViewer = mode is not ViewMode.Image;   // leaving the viewer frees its picture
        _footerBar.Invalidate();
    }

    /// A click on a link in the page. A picture opens in the viewer, a file on
    /// disk — markdown, source, a folder — opens as a page of its own, and a
    /// web address goes to the browser.
    private void OpenLink(string link)
    {
        if (_mode is ViewMode.Image)
        {
            return;
        }

        string url = link.Trim();
        if (url.Length == 0 || url[0] == '#')
        {
            return;   // a heading in this page
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && !uri.IsFile)
        {
            if (uri.Scheme is "http" or "https" or "mailto")
            {
                _info.OpenExternally(url);
            }

            return;
        }

        if (!ImageFiles.TryResolvePath(url, _dir, out string? full))
        {
            return;
        }

        if (ImageFiles.IsPreviewable(full))
        {
            OpenImage(full);
        }
        else
        {
            Navigate(full, null);
        }
    }

    private void OpenImage(string path)
    {
        if (!string.Equals(_imgPath, path, StringComparison.OrdinalIgnoreCase))
        {
            _view = default;
        }

        // The page is not on screen while the picture is, so it goes on the
        // history: Back parses and draws it again, at the line it was left on.
        if (_mode is not ViewMode.Image && _path is { } current)
        {
            _history.Remember(new Page(current, _mode));
        }

        _mode = ViewMode.Image;
        _imgPath = path;

        // Drop the page's chunks and its decoded images; the viewer frees the
        // handle it held, if any, when Load decodes this one.
        _markdown.Reset();
        _notice = null;
        _footerBar.Invalidate();
    }

}

// ---------------------------------------------------------------------------
// Untitled drafts. One .md file per draft under the app's state folder; every
// write goes to a temporary beside it and replaces it in one step, so a crash
// leaves the previous draft rather than a half-written one.
// ---------------------------------------------------------------------------

internal sealed class DraftDoc
{
    public DraftDoc(string path, string name, string text, bool dirty)
    {
        Path = path;
        Name = name;
        Text = text;
        Dirty = dirty;
    }

    public string Path { get; }
    public string Name { get; }
    public string Text { get; set; }
    public bool Dirty { get; set; }
}

/// <summary>
/// Holds an exclusive lock beside an open draft so another app instance does
/// not restore the same draft. The lock file is removed when released, but a
/// stale one left by a crash is harmless: the OS has already released its lock.
/// </summary>
internal sealed class DraftClaim : IDisposable
{
    private readonly string _lockPath;
    private FileStream? _stream;

    public DraftClaim(string lockPath, FileStream stream, string? existingName)
    {
        _lockPath = lockPath;
        _stream = stream;
        ExistingName = existingName;
    }

    public string? ExistingName { get; }

    public void WriteName(string name)
    {
        if (_stream is null)
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(name);
        _stream.Position = 0;
        _stream.SetLength(bytes.Length);
        _stream.Write(bytes, 0, bytes.Length);
        _stream.Flush();
    }

    public void Dispose()
    {
        Dispose(deleteFile: true);
    }

    public void Dispose(bool deleteFile)
    {
        _stream?.Dispose();
        _stream = null;
        if (!deleteFile)
        {
            return;
        }

        try
        {
            File.Delete(_lockPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A leftover lock file is harmless; the next claim reuses it.
        }
    }
}

internal sealed record FileSave(string Path, string Text);

internal sealed record DraftWrite(string Path, string Text);

internal sealed record DraftCommit(string DraftPath, string TargetPath, string Text);

internal sealed record DraftDiscard(string[] Paths);

internal sealed record ColorWrite(string Hash, int Index);

internal static class AppStorage
{
    public static string Root()
    {
        string? state = Environment.GetEnvironmentVariable("CUISHARP_STATE_HOME");
        if (state is { Length: > 0 })
        {
            return Path.GetFullPath(Path.Combine(state, "CuiFile"));
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.GetFullPath(Path.Combine(local is { Length: > 0 } ? local : Path.GetTempPath(), "CuiFile"));
    }
}

/// <summary>
/// What each file remembers: its window placement and its footer tint. Both
/// live under the app's state folder, named by a hash of the full path so one
/// file never reads another's record and a path never has to be escaped.
/// </summary>
internal sealed class FileViews
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly object ColorGate = new();

    private readonly string _folder;
    private readonly Dictionary<string, WindowPlacementStore> _placements = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _colors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _pendingColors = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _obsolete = new(StringComparer.OrdinalIgnoreCase);

    public FileViews(string folder)
    {
        _folder = folder;
        LoadColors();
    }

    public static string Folder() => Path.Combine(AppStorage.Root(), "views");

    public int ColorOf(string path)
    {
        return _colors.TryGetValue(HashOf(path), out int index) ? index : 0;
    }

    public void SetColor(string path, int index)
    {
        string hash = HashOf(path);
        _colors[hash] = index;
        _pendingColors[hash] = index;
    }

    public bool TryTakePendingColor(out ColorWrite write)
    {
        string? hash = null;
        int index = 0;
        foreach (KeyValuePair<string, int> entry in _pendingColors)
        {
            hash = entry.Key;
            index = entry.Value;
            break;
        }

        if (hash is null)
        {
            write = null!;
            return false;
        }

        _pendingColors.Remove(hash);
        write = new ColorWrite(hash, index);
        return true;
    }

    public async Task<ColorWrite> SaveColorAsync(ColorWrite write, CancellationToken token)
    {
        lock (ColorGate)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                WriteColor(write.Hash, write.Index);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A failed tint write is retried by the next click or flush.
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return write;
    }

    public WindowPlacementStore Placement(string path)
    {
        string hash = HashOf(path);
        if (!_placements.TryGetValue(hash, out WindowPlacementStore? store))
        {
            store = new WindowPlacementStore(Path.Combine(_folder, hash + ".window.txt"));
            _placements[hash] = store;
        }
        return store;
    }

    public void SavePlacement(string path, WindowPlacement placement)
    {
        Placement(path).Save(placement);
    }

    public void Forget(string path)
    {
        string hash = HashOf(path);
        _placements.Remove(hash);
        _colors.Remove(hash);
        _pendingColors.Remove(hash);
        _obsolete.Add(hash + ".color");
        _obsolete.Add(hash + ".window.txt");
    }

    /// <summary>Writes every remembered tint and drops the files of paths that moved.</summary>
    public void Flush()
    {
        lock (ColorGate)
        {
            try
            {
                if (_colors.Count > 0)
                {
                    Directory.CreateDirectory(_folder);
                    foreach (KeyValuePair<string, int> entry in _colors)
                    {
                        WriteColor(entry.Key, entry.Value);
                    }
                }

                foreach (string name in _obsolete)
                {
                    try
                    {
                        File.Delete(Path.Combine(_folder, name));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // A stale record left behind costs nothing.
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The state folder may be read-only; the app still works for this run.
            }

            _pendingColors.Clear();
            _obsolete.Clear();
        }
    }

    private void LoadColors()
    {
        try
        {
            if (!Directory.Exists(_folder))
            {
                return;
            }

            foreach (string file in Directory.GetFiles(_folder, "*.color", SearchOption.TopDirectoryOnly))
            {
                string hash = Path.GetFileNameWithoutExtension(file);
                if (hash.Length == 0)
                {
                    continue;
                }

                string text = File.ReadAllText(file, Encoding.UTF8).Trim();
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                {
                    _colors[hash] = index;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Unreadable records fall back to the transparent tint.
        }
    }

    private void WriteColor(string hash, int index)
    {
        string path = Path.Combine(_folder, hash + ".color");
        string temp = path + ".tmp";
        File.WriteAllText(temp, index.ToString(CultureInfo.InvariantCulture), Utf8);
        File.Move(temp, path, overwrite: true);
    }

    private static string HashOf(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path).ToLowerInvariant();
        }
        catch
        {
            full = path.ToLowerInvariant();
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(full));
        return Convert.ToHexString(hash.AsSpan(0, 12));
    }
}

/// <summary>The footer's pastel paper dots and the translucent window tints they stand for.</summary>
internal sealed class ColorSwatches
{
    private const float Radius = 4.5f;
    private const float Gap = 15f;
    private const float Pad = 4f;
    private const float Height = 20f;

    // Pastel sticky-note paper for the dots; the tint over the window keeps
    // the same hue at a transparent alpha so the desktop still shows through.
    private static readonly Color[] Dots =
    [
        Color.Transparent,
        Color.Rgb(0xF7B5CC),
        Color.Rgb(0xFFF2A8),
        Color.Rgb(0xBFE6C8),
        Color.Rgb(0xB7DDF7),
        Color.Rgb(0xDCC9F2),
    ];
    private static readonly Color[] Tints =
    [
        Color.Transparent,
        Color.Rgba(0xF7B5CC66),
        Color.Rgba(0xFFF2A866),
        Color.Rgba(0xBFE6C866),
        Color.Rgba(0xB7DDF766),
        Color.Rgba(0xDCC9F266),
    ];
    private static readonly string[] Names = ["Transparent", "Pink", "Yellow", "Mint", "Sky", "Lavender"];
    private readonly PaintFn _paint;

    public ColorSwatches()
    {
        _paint = Paint;
    }

    public static float Width { get; } = Pad * 2f + Radius * 2f + Gap * (Dots.Length - 1);

    public static int Count => Dots.Length;

    public int Selected { get; set; }

    public static int Clamp(int index) => (uint)index < (uint)Dots.Length ? index : 0;

    public static Color TintAt(int index) => (uint)index < (uint)Tints.Length ? Tints[index] : Color.Transparent;

    /// <summary>Draws the row and returns the clicked dot, or -1. <paramref name="hovered"/> is the mutated hot dot.</summary>
    public int Draw(Ui ui, out int hovered)
    {
        CanvasResult result = ui.Canvas("footer-colors", Size.Px(Width), Size.Px(Height), _paint);
        hovered = -1;
        int clicked = -1;
        for (int i = 0; i < Dots.Length; i++)
        {
            float dx = result.MouseX - (Pad + Radius + i * Gap);
            float dy = result.MouseY - Height * 0.5f;
            float reach = Radius + 3f;
            if (dx * dx + dy * dy <= reach * reach)
            {
                if (result.Hovered)
                {
                    hovered = i;
                }
                if (result.Clicked)
                {
                    clicked = i;
                }
                break;
            }
        }
        return clicked;
    }

    public static string NameOf(int index) => (uint)index < (uint)Names.Length ? Names[index] : Names[0];

    private void Paint(Ui ui, RectF rect)
    {
        int selectedIndex = Selected;
        float cy = rect.Y + rect.H * 0.5f;
        for (int i = 0; i < Dots.Length; i++)
        {
            float cx = rect.X + Pad + Radius + i * Gap;
            bool selected = i == selectedIndex;
            if (selected)
            {
                ui.DrawCircle(cx, cy, Radius + 2f, Color.Foreground);
            }

            if (i == 0)
            {
                if (!selected)
                {
                    ui.DrawCircle(cx, cy, Radius, Color.BorderStrong);
                }
                ui.DrawCircle(cx, cy, selected ? Radius + 0.5f : Radius - 1.2f, Color.Background);
                ui.DrawLine(cx - 3f, cy + 3f, cx + 3f, cy - 3f, 1.2f, Color.TextMuted);
            }
            else
            {
                ui.DrawCircle(cx, cy, Radius, Dots[i]);
            }
        }
    }
}

/// <summary>
/// Per-window state that belongs to the path on screen: placement, footer tint,
/// focus chrome and the queued color writes that keep them on disk.
/// </summary>
internal sealed class WindowChrome : IDisposable
{
    private readonly FileViews _views;
    private readonly ColorSwatches _swatches = new();
    private readonly int? _initialX;
    private readonly int? _initialY;
    private readonly bool _restoreInitialPlacement;
    private CuiWindow? _window;
    private string? _viewKey;
    private int _colorIndex;
    private bool _windowFocused = true;
    private Mutation<ColorWrite>? _colorSave;

    public WindowChrome(string? initialView, bool explicitGeometry, int? initialX, int? initialY)
    {
        _initialX = initialX;
        _initialY = initialY;
        _views = new FileViews(FileViews.Folder());
        if (initialView is not null)
        {
            _viewKey = initialView;
            _colorIndex = ColorSwatches.Clamp(_views.ColorOf(initialView));
            _swatches.Selected = _colorIndex;
        }

        WindowPlacement? initialPlacement = initialView is not null && !explicitGeometry
            ? _views.Placement(initialView).Placement
            : null;
        _restoreInitialPlacement = initialPlacement is not null;
        InitialPlacement = initialPlacement;
    }

    public WindowPlacement? InitialPlacement { get; }

    public bool Focused => _windowFocused;

    public Color Background => ColorSwatches.TintAt(_colorIndex);

    public void Observe(Ui ui)
    {
        _window ??= ui.Window;
        _windowFocused = ui.IsWindowFocused;
        if (_viewKey is { } viewKey && _window is not null)
        {
            _views.Placement(viewKey).Observe(ui);
        }
    }

    /// <summary>Hooks the mouse's Back button and centers the window in the work area.</summary>
    public void OnWindowCreated(CuiWindow window)
    {
        _window = window;

        // Centering is three Win32 calls: CUI hands out the handle but has no
        // position API, and the other backends have no window this could move.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        nint hwnd = window.NativeWindow;
        if (hwnd == 0)
        {
            return;
        }

        Native.HookBackButton(hwnd);
        if (_restoreInitialPlacement)
        {
            return;
        }

        int x;
        int y;
        if (_initialX is { } requestedX && _initialY is { } requestedY)
        {
            x = requestedX;
            y = requestedY;
        }
        else
        {
            if (Native.GetWindowRect(hwnd, out Native.Rect rect) == 0)
            {
                return;
            }

            int workW = Native.GetSystemMetrics(Native.SmCxWorkarea);
            int workH = Native.GetSystemMetrics(Native.SmCyWorkarea);
            if (workW == 0 || workH == 0)
            {
                workW = Native.GetSystemMetrics(Native.SmCxScreen);
                workH = Native.GetSystemMetrics(Native.SmCyScreen);
            }

            x = Math.Max(0, (workW - (rect.Right - rect.Left)) / 2);
            y = Math.Max(0, (workH - (rect.Bottom - rect.Top)) / 2);
        }

        Native.SetWindowPos(hwnd, 0 /* HWND_TOP */, x, y, 0, 0,
            Native.SwpNosize | Native.SwpNoactivate);
    }

    /// <summary>
    /// Each file keeps its own window placement and footer tint. Leaving a page
    /// records where the window is for that path; arriving at another pulls its
    /// record back, if it has one.
    /// </summary>
    public void SwitchTo(string path)
    {
        if (string.Equals(_viewKey, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SaveCurrentPlacement();
        _viewKey = path;
        WindowPlacementStore placement = _views.Placement(path);
        _colorIndex = ColorSwatches.Clamp(_views.ColorOf(path));
        _swatches.Selected = _colorIndex;
        if (_window is not null && placement.Placement is { } saved)
        {
            ApplyPlacement(_window, saved);
        }
    }

    /// <summary>Carries a draft's view record to the file it was saved as.</summary>
    public void Transfer(string draftPath, string target, bool isCurrent)
    {
        string oldView = isCurrent && _viewKey is { } currentView ? currentView : draftPath;
        int carriedColor = isCurrent ? _colorIndex : ColorSwatches.Clamp(_views.ColorOf(draftPath));
        WindowPlacement? carriedPlacement = isCurrent
            ? (_window is not null && _window.TryGetPlacement(out WindowPlacement captured) ? captured : null)
            : _views.Placement(draftPath).Placement;
        _views.Forget(oldView);
        _views.SetColor(target, carriedColor);
        if (carriedPlacement is { } carried)
        {
            _views.SavePlacement(target, carried);
        }
        StartColorSave();
        if (isCurrent)
        {
            _viewKey = target;
        }
        else if (string.Equals(_viewKey, oldView, StringComparison.OrdinalIgnoreCase))
        {
            _viewKey = target;
        }
    }

    public void Forget(string path) => _views.Forget(path);

    public void ForgetAll(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            _views.Forget(path);
        }
        _viewKey = null;
    }

    public void OnClosed(WindowPlacement? placement)
    {
        _colorSave?.Cancel();
        _colorSave?.Dispose();
        _colorSave = null;

        if (_viewKey is { } key)
        {
            if (placement is { } final)
            {
                _views.SavePlacement(key, final);
            }
            else if (_window is not null && _window.TryGetPlacement(out WindowPlacement current))
            {
                _views.SavePlacement(key, current);
            }
        }

        _views.Flush();
    }

    public void PollColorSave()
    {
        if (_colorSave is not { } save)
        {
            return;
        }

        if (save.Latest is not null || save.Error is not null)
        {
            _colorSave = null;
            save.Dispose();
            StartColorSave();
        }
    }

    public void DrawColorDots(Ui ui)
    {
        int clicked = _swatches.Draw(ui, out int hovered);
        if (clicked >= 0)
        {
            SelectColor(clicked);
            ui.RequestRedraw();
        }

        if (hovered >= 0)
        {
            ui.Tooltip(ColorSwatches.NameOf(hovered));
        }
    }

    public void Dispose()
    {
        _colorSave?.Dispose();
    }

    private void SaveCurrentPlacement()
    {
        if (_viewKey is not { } key || _window is null)
        {
            return;
        }

        if (_window.TryGetPlacement(out WindowPlacement placement))
        {
            _views.SavePlacement(key, placement);
        }
    }

    private static void ApplyPlacement(CuiWindow window, WindowPlacement placement)
    {
        if (window.IsFullscreen || window.IsMaximized)
        {
            window.Restore();
        }

        if (placement.Width > 0 && placement.Height > 0)
        {
            window.SetSize(placement.Width, placement.Height);
        }

        if (placement.HasPosition)
        {
            window.SetPosition(placement.X, placement.Y);
        }

        if (placement.State == WindowState.Maximized)
        {
            window.ToggleMaximize();
        }
    }

    private void StartColorSave()
    {
        if (_colorSave is not null || !_views.TryTakePendingColor(out ColorWrite write))
        {
            return;
        }

        _colorSave = new Mutation<ColorWrite>(token => _views.SaveColorAsync(write, token))
        {
            Name = "color",
        };
        _colorSave.Run();
    }

    private void SelectColor(int index)
    {
        if ((uint)index >= (uint)ColorSwatches.Count)
        {
            return;
        }

        _colorIndex = index;
        _swatches.Selected = index;
        if (_viewKey is { } key)
        {
            _views.SetColor(key, index);
            StartColorSave();
        }
    }
}

internal readonly record struct DraftSaveStart(bool Started, string? Error);

internal readonly record struct DraftCommitPoll(DraftCommit? Result, string? Error, bool RequestClose);

internal readonly record struct DraftDiscardPoll(string[]? RemovedPaths, bool RequestClose);

/// <summary>
/// The untitled drafts: where they restore from, their autosaves, and the
/// commit/discard bookkeeping behind the close dialog and the Save picker.
/// </summary>
internal sealed class DraftWorkspace : IDisposable
{
    private const string CloseOneDescription =
        "This untitled document has not been saved to a file yet. Save it to a location you choose, or discard it and close.";

    private readonly string _folder;
    private readonly Dictionary<string, DraftDoc> _drafts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DraftClaim> _claims = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private Mutation<FileSave>? _fileSave;
    private Mutation<DraftWrite>? _draftSave;
    private string? _draftSavingPath;
    private Mutation<DraftCommit>? _draftCommit;
    private string? _draftCommitPath;
    private Mutation<DraftDiscard>? _draftDiscard;
    private bool _savingFile;
    private bool _allowClose;
    private bool _closeAfterSave;
    private bool _closeAfterDiscard;
    private string _closeDescription = CloseOneDescription;
    private bool _draftError;        // the error came from a failed autosave

    public DraftWorkspace()
    {
        _folder = DraftStore.Folder();
    }

    public bool CloseConfirmOpen;

    public string CloseDescription => _closeDescription;

    public bool IsSaving => _savingFile;

    public int Count => _drafts.Count;

    public int UnsavedCount
    {
        get
        {
            int count = 0;
            foreach (DraftDoc draft in _drafts.Values)
            {
                if (draft.Dirty)
                {
                    count++;
                }
            }
            return count;
        }
    }

    public void Restore(List<string> documents)
    {
        DraftStore.Restore(_folder, documents, _drafts, _claims);
    }

    public void CreateNew(List<string> documents)
    {
        if (documents.Count > 0)
        {
            return;
        }

        string path = DraftStore.NewPath(_folder);
        if (DraftStore.TryClaim(path, out DraftClaim? claim) && claim is not null)
        {
            string name = DraftStore.NextUntitledName(_folder, path + ".lock");
            claim.WriteName(name);
            _claims[path] = claim;
            _drafts[path] = new DraftDoc(path, name, string.Empty, dirty: false);
        }
        else
        {
            string name = DraftStore.NextUntitledName(_folder, null);
            _drafts[path] = new DraftDoc(path, name, string.Empty, dirty: false);
        }
        documents.Add(path);
    }

    public string? NameOf(string path) =>
        _drafts.TryGetValue(path, out DraftDoc? draft) ? draft.Name : null;

    public bool TryGet(string path, out DraftDoc? draft) => _drafts.TryGetValue(path, out draft);

    public void ClearAutosaveError() => _draftError = false;

    public void Autosave(string path, string text)
    {
        if (!_drafts.TryGetValue(path, out DraftDoc? draft))
        {
            return;
        }

        draft.Text = text;
        draft.Dirty = true;
        _pending[path] = text;
        StartDraftSave();
    }

    public void BeginFileSave(string path, string text)
    {
        _savingFile = true;
        _draftError = false;
        _fileSave = new Mutation<FileSave>(token => DraftStore.SaveFileAsync(path, text, token))
        {
            Name = "save",
        };
        _fileSave.Run();
    }

    public FileSave? PollFileSave(out string? error)
    {
        error = null;
        if (_fileSave is not { } save)
        {
            return null;
        }

        if (save.Latest is { } result)
        {
            _fileSave = null;
            save.Dispose();
            _savingFile = false;
            return result;
        }

        if (save.Error is { } failure)
        {
            _fileSave = null;
            save.Dispose();
            _savingFile = false;
            _draftError = false;
            error = FileLabels.Describe(failure);
        }
        return null;
    }

    /// <summary>
    /// A draft has no file the user picked yet, so Save asks where it should go,
    /// writes there and removes the autosave copy only after that write succeeds.
    /// </summary>
    public DraftSaveStart StartDraftSave(CuiWindow? window, string draftPath, string text, bool closeAfter)
    {
        if (_savingFile || _draftCommit is not null)
        {
            return default;
        }

        if (window is null)
        {
            _draftError = false;
            if (closeAfter)
            {
                CloseConfirmOpen = false;
            }
            return new DraftSaveStart(false, "Save needs a desktop window.");
        }

        string defaultName = _drafts.TryGetValue(draftPath, out DraftDoc? draftDoc)
            ? DraftStore.DefaultFileName(draftDoc.Name)
            : "untitled.md";
        FilePickResult pick = window.PickFile(new FileDialogOpts
        {
            Kind = FileDialogKind.Save,
            Title = "Save Markdown",
            FilterName = "Markdown",
            Filter = "md;markdown",
            DefaultName = defaultName,
        });
        if (pick.Error is { } pickError)
        {
            _draftError = false;
            if (closeAfter)
            {
                CloseConfirmOpen = false;
            }
            return new DraftSaveStart(false, pickError);
        }
        if (!pick.Picked || string.IsNullOrWhiteSpace(pick.Path))
        {
            return default;
        }

        string target = Path.GetFullPath(pick.Path);
        if (string.IsNullOrEmpty(Path.GetExtension(target)))
        {
            target += ".md";
        }
        if (string.Equals(target, Path.GetFullPath(draftPath), StringComparison.OrdinalIgnoreCase))
        {
            _draftError = false;
            return new DraftSaveStart(false, "Choose a save location outside the drafts folder.");
        }

        if (_drafts.TryGetValue(draftPath, out DraftDoc? draft))
        {
            draft.Text = text;
            draft.Dirty = true;
        }
        _pending.Remove(draftPath);

        // The in-flight autosave for this same draft must not write it back
        // after the commit deletes it; an autosave for another draft is fine.
        if (_draftSave is not null
            && string.Equals(_draftSavingPath, draftPath, StringComparison.OrdinalIgnoreCase))
        {
            Mutation<DraftWrite> stale = _draftSave;
            _draftSave = null;
            _draftSavingPath = null;
            stale.Cancel();
            stale.Dispose();
        }

        _savingFile = true;
        _closeAfterSave = closeAfter;
        if (closeAfter)
        {
            CloseConfirmOpen = false;
        }
        _draftError = false;
        _draftCommitPath = draftPath;
        _draftCommit = new Mutation<DraftCommit>(token => DraftStore.CommitAsync(draftPath, target, text, token))
        {
            Name = "commit",
        };
        _draftCommit.Run();
        return new DraftSaveStart(true, null);
    }

    public DraftCommitPoll PollCommit()
    {
        if (_draftCommit is not { } commit)
        {
            return default;
        }

        if (commit.Latest is { } result)
        {
            _draftCommit = null;
            _draftCommitPath = null;
            commit.Dispose();
            _savingFile = false;
            _draftError = false;
            _drafts.Remove(result.DraftPath);
            _pending.Remove(result.DraftPath);
            ReleaseClaim(result.DraftPath);
            bool requestClose = false;
            if (_closeAfterSave)
            {
                _closeAfterSave = false;
                if (UnsavedCount == 0)
                {
                    _allowClose = true;
                }
                requestClose = true;
            }
            return new DraftCommitPoll(result, null, requestClose);
        }

        if (commit.Error is { } error)
        {
            string? failedDraft = _draftCommitPath;
            _draftCommit = null;
            _draftCommitPath = null;
            commit.Dispose();
            _savingFile = false;
            _closeAfterSave = false;
            _draftError = false;
            if (failedDraft is not null && _drafts.ContainsKey(failedDraft))
            {
                _pending[failedDraft] = _drafts[failedDraft].Text;
                StartDraftSave();
            }
            return new DraftCommitPoll(null, FileLabels.Describe(error), false);
        }
        return default;
    }

    public void PollAutosave(out bool clearError, out string? error)
    {
        clearError = false;
        error = null;
        if (_draftSave is not { } save)
        {
            return;
        }

        if (save.Latest is { })
        {
            _draftSave = null;
            _draftSavingPath = null;
            save.Dispose();
            if (_draftError)
            {
                _draftError = false;
                clearError = true;
            }
            StartDraftSave();
        }
        else if (save.Error is { } failure)
        {
            _draftSave = null;
            _draftSavingPath = null;
            save.Dispose();
            _draftError = true;
            error = "Autosave failed: " + FileLabels.Describe(failure);
            StartDraftSave();
        }
    }

    /// <summary>Returns true when there is nothing left to discard and the caller may close now.</summary>
    public bool StartDiscard()
    {
        CloseConfirmOpen = false;
        if (_draftCommit is not null)
        {
            _closeAfterSave = true;
            return false;
        }

        _pending.Clear();
        if (_draftSave is { } save)
        {
            _draftSave = null;
            _draftSavingPath = null;
            save.Cancel();
            save.Dispose();
        }

        if (_drafts.Count == 0)
        {
            _allowClose = true;
            return true;
        }

        string[] paths = new string[_drafts.Count];
        _drafts.Keys.CopyTo(paths, 0);
        _closeAfterDiscard = true;
        _draftDiscard = new Mutation<DraftDiscard>(token => DraftStore.DiscardAsync(paths, token))
        {
            Name = "discard",
        };
        _draftDiscard.Run();
        return false;
    }

    public DraftDiscardPoll PollDiscard()
    {
        if (_draftDiscard is not { } discard)
        {
            return default;
        }

        if (discard.Latest is null && discard.Error is null)
        {
            return default;
        }

        _draftDiscard = null;
        discard.Dispose();
        string[] removed = new string[_drafts.Count];
        _drafts.Keys.CopyTo(removed, 0);
        for (int i = 0; i < removed.Length; i++)
        {
            ReleaseClaim(removed[i]);
        }
        _drafts.Clear();
        bool requestClose = false;
        if (_closeAfterDiscard)
        {
            _closeAfterDiscard = false;
            _allowClose = true;
            requestClose = true;
        }
        return new DraftDiscardPoll(removed, requestClose);
    }

    /// <summary>
    /// A close request with a draft still around is held back so the dialog can
    /// offer Save, Discard or Cancel; the window stays open until one is chosen.
    /// </summary>
    public bool AllowClosing(bool isCurrentDraft)
    {
        if (_allowClose)
        {
            return true;
        }

        if (_draftDiscard is not null || _closeAfterDiscard)
        {
            return false;
        }

        if (_draftCommit is not null)
        {
            _closeAfterSave = true;
            return false;
        }

        int unsaved = UnsavedCount;
        if (unsaved == 0)
        {
            return true;
        }

        CloseConfirmOpen = true;
        _closeDescription = unsaved == 1
            ? isCurrentDraft
                ? CloseOneDescription
                : "An untitled draft has not been saved to a file yet. Discard it and close, or cancel and save it first."
            : $"{unsaved} untitled drafts have not been saved to a file. Save the current draft, or discard them all and close.";
        return false;
    }

    public void CancelClose()
    {
        CloseConfirmOpen = false;
        _closeAfterSave = false;
    }

    public void Dispose()
    {
        foreach (KeyValuePair<string, DraftClaim> entry in _claims)
        {
            // Keep the named claim beside a draft that outlives this run so a
            // restored draft keeps the name it had, and remains claimable.
            bool keepClaim = _drafts.ContainsKey(entry.Key) && File.Exists(entry.Key);
            entry.Value.Dispose(deleteFile: !keepClaim);
        }
        _claims.Clear();
        _fileSave?.Dispose();
        _draftSave?.Dispose();
        _draftCommit?.Dispose();
        _draftDiscard?.Dispose();
    }

    private void ReleaseClaim(string path)
    {
        if (_claims.Remove(path, out DraftClaim? claim))
        {
            claim.Dispose();
        }
    }

    private void StartDraftSave()
    {
        if (_draftSave is not null)
        {
            return;
        }

        while (_pending.Count > 0)
        {
            string? path = null;
            foreach (string key in _pending.Keys)
            {
                path = key;
                break;
            }
            if (path is null)
            {
                return;
            }

            string text = _pending[path];
            _pending.Remove(path);
            if (!_drafts.ContainsKey(path))
            {
                continue;
            }

            _draftSavingPath = path;
            _draftSave = new Mutation<DraftWrite>(token => DraftStore.WriteAsync(path, text, token))
            {
                Name = "draft",
            };
            _draftSave.Run();
            return;
        }
    }
}

/// <summary>
/// What a file looks like when it cannot be shown: one card with its name,
/// its format, and every fact the app can get without decoding it.
/// </summary>
internal sealed class InfoPage
{
    private readonly FileApp _app;

    public InfoPage(FileApp app)
    {
        _app = app;
    }

    public void Draw(Ui ui, string? note = null)
    {
        if (_app.Facts is not { } facts)
        {
            _app.DrawEmptyState(ui);
            return;
        }

        bool narrow = ui.ViewportSize().X < 620;
        using (ui.Column(new Box
        {
            Height = Size.Fill,
            Align = Align.Center,
            Justify = Justify.Center,
            Gap = 10,
        }))
        {
            using (ui.Card(new Card
            {
                Width = Size.Fill,
                MinWidth = 320,
                MaxWidth = 560,
                Pad = narrow ? 16 : 20,
                Gap = narrow ? 8 : 10,
            }))
            {
                using (ui.Row(new Box { Gap = 12, Align = Align.Center, Height = Size.Fit }))
                {
                    using (ui.Box(new Box
                    {
                        Width = Size.Px(42),
                        Height = Size.Px(42),
                        Align = Align.Center,
                        Justify = Justify.Center,
                        Bg = Color.SurfaceMuted,
                        Radius = 8,
                    }))
                    {
                        ui.Icon(InfoRows.IconFor(facts), 22, Color.TextSecondary);
                    }

                    using (ui.Column(new Box { Gap = 1, Width = Size.Fill }))
                    {
                        ui.Text(FileLabels.NameOf(_app.DocumentPath ?? "File"), new TextOpts
                        {
                            Size = 16,
                            Width = Size.Fill,
                            NoWrap = true,
                        });
                        ui.Secondary(facts.Format);
                    }
                }

                ui.Separator();

                InfoRows.InfoRow(ui, "Type", facts.NodeKind.ToString());
                if (facts.Length is { } length)
                {
                    InfoRows.InfoRow(ui, "Size", FileLabels.HumanSize(length));
                }

                if (facts.Width > 0 && facts.Height > 0)
                {
                    InfoRows.InfoRow(ui, "Resolution", $"{facts.Width} x {facts.Height}");
                }

                if (facts.Duration is { } duration)
                {
                    InfoRows.InfoRow(ui, "Duration", FileLabels.FormatDuration(duration));
                    if (facts.Length is { } bytes && duration.TotalSeconds > 0)
                    {
                        InfoRows.InfoRow(ui, "Bit rate", $"{bytes * 8 / duration.TotalSeconds / 1_000_000:0.#} Mbps");
                    }
                }
                if (facts.Created is { } created)
                {
                    InfoRows.InfoRow(ui, "Created", created.ToString("g"));
                }

                if (facts.Modified is { } modified)
                {
                    InfoRows.InfoRow(ui, "Modified", modified.ToString("g"));
                }

                if (_app.DocumentPath is { } path)
                {
                    InfoRows.InfoRow(ui, "Location", FileLabels.FolderOf(path));
                }

                InfoRows.DrawNodeRows(ui, facts);

                if ((note ?? facts.Note) is { } reason)
                {
                    ui.Separator();
                    using (ui.Row(new Box { Gap = 8, Align = Align.Start, Height = Size.Fit }))
                    {
                        ui.Icon(Icons.Info, 14, Color.TextMuted);
                        ui.Text(reason, new TextOpts { Size = 12, Width = Size.Fill, Color = Color.TextMuted });
                    }
                }
                if (_app.ErrorText is { } error)
                {
                    ui.Secondary(error);
                }
            }

            // The sample has no player, but the file is one click from the app
            // the user already has for it.
            if (_app.DocumentPath is { } open && facts.Length is not null
                && ui.Button("Open with default app", new() { Size = ControlSize.Sm }))
            {
                OpenExternally(open);
            }
            if (facts.LinkTarget is { } target
                && ui.Button("Open link target", new() { Size = ControlSize.Sm, Variant = ButtonVariant.Ghost }))
            {
                _app.NavigateTo(target, null);
            }
        }
    }

    public void OpenExternally(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            _app.NoticeText = "Opened";
        }
        catch (Exception error)
        {
            _app.ErrorText = FileLabels.Describe(error);
        }
    }
}

/// <summary>The title-bar row: navigation, document title, status badges and the view actions.</summary>
internal sealed class HeaderBar
{
    private readonly FileApp _app;

    public HeaderBar(FileApp app)
    {
        _app = app;
    }

    public void Draw(Ui ui)
    {
        using (ui.Row(new Box { PadLeft = 8, Gap = 4, Align = Align.Center, Wrap = false, Height = Size.Px(22) }))
        {
            if (_app.Chrome.Focused && _app.DocumentCount > 1)
            {
                using (ui.Row(new Box { Align = Align.Center }))
                {
                    if (ui.IconButton(Icons.ChevronLeft, new()
                    {
                        Size = ControlSize.Sm,
                        Disabled = _app.DocumentCount < 2 || _app.DocumentIndex <= 0,
                        Tooltip = "Previous file",
                    }))
                    {
                        _app.LoadDocument(_app.DocumentIndex - 1);
                    }
                    if (ui.IconButton(Icons.ChevronRight, new()
                    {
                        Size = ControlSize.Sm,
                        Disabled = _app.DocumentCount < 2 || _app.DocumentIndex >= _app.DocumentCount - 1,
                        Tooltip = "Next file",
                    }))
                    {
                        _app.LoadDocument(_app.DocumentIndex + 1);
                    }
                }
            }

            using (ui.TitleBarDragRegion(new() { Width = Size.Fill }))
            {
                // A movie's name is often a paragraph. Leave room for the arrows,
                // badges and buttons, and let the path ellipsize in what is left.
                string title = _app.IsDraft
                    ? _app.DraftName
                    : _app.Mode is ViewMode.Blame && _app.History.BlameTitle.Length > 0
                        ? _app.History.BlameTitle
                        : _app.Mode is ViewMode.Compare && _app.ComparePath is { } right
                            ? $"{FileLabels.NameOf(_app.DocumentPath ?? "File")} vs {FileLabels.NameOf(right)}"
                            : _app.DocumentPath ?? "File Preview";
                ui.Text(title, new TextOpts
                {
                    Size = 12,
                    NoWrap = true,
                    Width = Size.Fill,
                    Color = _app.Chrome.Focused ? Color.Foreground : Color.TextMuted,
                });
            }

            if (_app.Mode is ViewMode.Compare)
            {
                ui.Badge("compare", new() { Tone = Tone.Info });
            }

            if (_app.History.IsGitFolder)
            {
                ui.Badge("", new BadgeOpts { Tone = Tone.Info, Icon = Icons.GitBranch });
            }
            else if (_app.GitStatus.Tracked)
            {
                ui.Badge("tracked", new() { Tone = Tone.Success });
            }

            if (_app.IsDraft)
            {
                ui.Badge("draft", new() { Tone = Tone.Info });
            }

            if (_app.IsDirty)
            {
                ui.Badge("unsaved changes", new() { Tone = Tone.Warning });
            }

            if (_app.NoticeText is { } notice)
            {
                ui.Badge(notice, new() { Tone = notice == "Saved" ? Tone.Success : Tone.Neutral });
                _app.NoticeText = null;
            }
            if (_app.ErrorText is { } error)
            {
                ui.Badge(FileLabels.Trim(error, 100), new() { Tone = Tone.Danger });
            }

            if (_app.Chrome.Focused)
            {
                using (ui.Row(new Box { Gap = 0, Align = Align.Center, Wrap = false, Height = Size.Fit }))
                {
                    if (_app.CanGoBackNow
                    && ui.IconButton(Icons.ArrowLeft, new()
                    {
                        Size = ControlSize.Sm,
                        Variant = ButtonVariant.Ghost,
                        Tooltip = "Back",
                        Shortcut = "Esc",
                    }))
                    {
                        _app.GoBackPage();
                    }

                    if (_app.Mode is ViewMode.Inspect
                        && ui.IconButton(Icons.Info, new()
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Details",
                        }))
                    {
                        _app.ShowCurrentDetails();
                    }
                    else if (_app.Mode is not ViewMode.Inspect && _app.DocumentPath is not null
                        && !_app.IsStdin && !_app.IsDraft
                        && _app.Facts?.IsDirectory != true
                        && ui.IconButton(Icons.Search, new()
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Inspect",
                        }))
                    {
                        _app.ShowCurrentInspect();
                    }

                    if (_app.Mode is ViewMode.Markdown or ViewMode.Csv
                        && ui.IconButton(Icons.Pencil, new() { Size = ControlSize.Sm, Variant = ButtonVariant.Ghost }))
                    {
                        _app.ShowCurrentText();
                    }

                    if (_app.Mode is ViewMode.Text && (_app.DocumentKind is FileKind.Markdown or FileKind.Csv)
                        && ui.IconButton(Icons.Eye, new() { Size = ControlSize.Sm, Variant = ButtonVariant.Ghost }))
                    {
                        _app.ShowCurrentPreview();
                    }

                    if (_app.Mode is ViewMode.Text or ViewMode.Csv
                        && (_app.DocumentKind is FileKind.Text or FileKind.Csv) && _app.GitStatus.Tracked
                        && ui.IconButton(Icons.GitBranch, new()
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Diff against HEAD",
                        }))
                    {
                        _app.EnsureHeadText();
                        _app.Mode = ViewMode.Diff;
                        _app.ClearFooter();
                    }

                    if (_app.GitStatus.Tracked && _app.TextContent is not null
                        && _app.Mode is ViewMode.Text or ViewMode.Diff or ViewMode.Blame or ViewMode.History or ViewMode.CommitDiff
                        && ui.IconButton(Icons.Clock, new()
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Blame",
                        }))
                    {
                        _app.History.ShowBlame();
                    }

                    if (_app.GitStatus.Tracked && _app.TextContent is not null
                        && _app.Mode is ViewMode.Text or ViewMode.Diff or ViewMode.Blame or ViewMode.History or ViewMode.CommitDiff
                        && ui.IconButton(Icons.History, new()
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Commit history",
                        }))
                    {
                        _app.History.ShowHistory();
                    }

                    if (_app.Mode is ViewMode.Diff
                        && ui.IconButton(_app.DocumentKind is FileKind.Csv ? Icons.Grid3x3 : Icons.Code, new()
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Edit file",
                        }))
                    {
                        _app.EditFromDiff();
                    }

                    if (_app.Mode is ViewMode.CommitDiff
                        && _app.History.RepoRoot is not null
                        && _app.History.CommitDiff is { } workingDiff
                        && workingDiff.Hash == Git.WorkingTreeHash
                        && !workingDiff.Deleted
                        && ui.IconButton(Icons.Pencil, new()
                        {
                            Size = ControlSize.Sm,
                            Variant = ButtonVariant.Ghost,
                            Tooltip = "Edit file",
                        }))
                    {
                        _app.EditWorkingTreeFile(workingDiff.Path);
                    }

                    if (_app.FirstMarkdownImage() is { } first
                        && ui.IconButton(Icons.Image, new() { Size = ControlSize.Sm, Variant = ButtonVariant.Ghost }))
                    {
                        _app.OpenImagePath(first);
                    }

                    if (_app.DocumentPath is not null && !_app.IsStdin && !_app.IsSaving
                        && (_app.Mode is ViewMode.Text || (_app.IsDraft && _app.Mode is ViewMode.Markdown))
                        && ui.IconButton(Icons.Save, new()
                        {
                            Variant = ButtonVariant.Ghost,
                            Size = ControlSize.Sm,
                            Tooltip = "Save (Ctrl+S)",
                            Shortcut = "Ctrl+S",
                        }))
                    {
                        _app.SaveCurrent(ui);
                    }

                    if (!_app.IsDraft && !_app.IsSaving
                        && ui.IconButton(Icons.RefreshCw, new() { Size = ControlSize.Sm, Variant = ButtonVariant.Ghost }))
                    {
                        _app.ReloadCurrent();
                    }

                    ui.TitleBarButton(WindowButton.Close);
                }
            }
        }
    }
}

/// <summary>The bottom row: cached status text, editor/diff position and the footer tint dots.</summary>
internal sealed class FooterBar
{
    private readonly FileApp _app;
    private string? _status;            // the status line; rebuilt only when it changes

    public FooterBar(FileApp app)
    {
        _app = app;
    }

    public void Invalidate() => _status = null;

    public void Draw(Ui ui)
    {
        _status ??= BuildFooter();
        TextOpts footerTextOpts = new() { Size = 11, Color = Color.TextMuted, NoWrap = true };

        using (ui.Row(new Box { PadX = 8, Gap = 12, Align = Align.Center, Height = Size.Px(20), Wrap = false }))
        {
            ui.Text(_status, footerTextOpts);
            CodeEditorResult editor = _app.Editor;
            if (_app.Mode is ViewMode.Text && editor.Line > 0)
            {
                ui.Text($"Ln {editor.Line}, Col {editor.Column}", footerTextOpts);
            }
            else if ((_app.Mode is ViewMode.Diff && _app.HeadText is not null)
                || (_app.Mode is ViewMode.Compare && _app.CompareText is not null)
                || (_app.Mode is ViewMode.CommitDiff && _app.History.CommitDiff is not null))
            {
                DiffResult diff = _app.Diff;
                ui.Text($"+{diff.Added} -{diff.Removed}", footerTextOpts);
            }
            else if (_app.Mode is ViewMode.Inspect && _app.Inspect.InspectTab == 1 && _app.Inspect.HexSelection.Length > 0)
            {
                HexSelection hex = _app.Inspect.HexSelection;
                ui.Text($"Hex 0x{_app.Inspect.HexOffset + (long)hex.Start:X8} +{hex.Length}", footerTextOpts);
            }

            ui.Spacer();
            if (_app.Chrome.Focused)
            {
                _app.Chrome.DrawColorDots(ui);
            }
        }
    }

    private string BuildFooter()
    {
        if (_app.IsStdin)
        {
            string format = _app.Facts?.Format ?? "stdin";
            long bytes = Encoding.UTF8.GetByteCount(_app.TextContent ?? string.Empty);
            string detail = _app.Mode switch
            {
                ViewMode.Text or ViewMode.Markdown => $" - {LineCount()} lines",
                ViewMode.Csv => $" - csv - {_app.Csv.Summary}",
                _ => string.Empty,
            };
            return $"{FileLabels.HumanSize(bytes)} - stdin - {format}{detail}";
        }

        if (_app.IsDraft)
        {
            long bytes = Encoding.UTF8.GetByteCount(_app.TextContent ?? string.Empty);
            string detail = _app.Mode is ViewMode.Text or ViewMode.Markdown
                ? $" - {LineCount()} lines"
                : string.Empty;
            return $"{FileLabels.HumanSize(bytes)} - autosaved draft{detail}";
        }

        // An image with no decoder shows the info page too, so its footer
        // should read like one.
        if (_app.Mode is ViewMode.Info || (_app.Mode is ViewMode.Image && _app.Viewer.Failed))
        {
            if (_app.Facts is not { } facts)
            {
                return "No file";
            }

            if (facts.NodeKind is FileNodeKind.Missing)
            {
                return $"Not found - {facts.Format}";
            }

            if (facts.Length is null)
            {
                return $"{facts.NodeKind} - {facts.Format}";
            }

            List<string> parts = new(3);
            if (facts.Length is { } length)
            {
                parts.Add(FileLabels.HumanSize(length));
            }

            if (facts.Modified is { } modifiedAt)
            {
                parts.Add(modifiedAt.ToString());
            }

            parts.Add(facts.Format);
            return string.Join(" - ", parts);
        }

        if (_app.Mode is ViewMode.Compare)
        {
            long left = _app.DocumentPath is { } leftPath && File.Exists(leftPath) ? new FileInfo(leftPath).Length : 0;
            long right = _app.ComparePath is { } rightPath && File.Exists(rightPath) ? new FileInfo(rightPath).Length : 0;
            return $"{FileLabels.HumanSize(left)} vs {FileLabels.HumanSize(right)} - comparison";
        }
        if (_app.Mode is ViewMode.Blame or ViewMode.History or ViewMode.CommitDiff)
        {
            return _app.History.BuildFooter();
        }

        if (_app.Mode is ViewMode.Inspect)
        {
            if (_app.Facts is not { } facts)
            {
                return "No file";
            }

            if (_app.Inspect.Inspection is { } inspection && facts.Length is { } size)
            {
                return $"{FileLabels.HumanSize(size)} - {inspection.Content} - {inspection.DetectedFormat}";
            }

            return $"{facts.NodeKind} - {facts.Format}";
        }

        string? shown = _app.Mode is ViewMode.Image ? _app.ImagePath ?? _app.DocumentPath : _app.DocumentPath;
        if (shown is null)
        {
            return "No file";
        }

        FileInfo info = new(shown);
        if (!info.Exists)
        {
            return $"{shown} - not found";
        }

        string modified = info.LastWriteTimeUtc.ToLocalTime().ToString();

        return _app.Mode switch
        {
            ViewMode.Text => $"{info.Length} B - {modified} - {LineCount()} lines",
            ViewMode.Markdown => $"{info.Length} B - {modified} - markdown - {LineCount()} lines{ImageSuffix()}",
            ViewMode.Csv => $"{info.Length} B - {modified} - csv - {_app.Csv.Summary}",
            // A viewer that has not decoded its picture yet has no size to report.
            ViewMode.Image when _app.Viewer.Loaded =>
                $"{info.Length} B - {modified} - {_app.Viewer.Width}x{_app.Viewer.Height} px",
            _ => $"{info.Length} B - {modified}",
        };
    }

    private string ImageSuffix()
    {
        int count = _app.Markdown.ImageCount;
        return count switch
        {
            0 => string.Empty,
            1 => " - 1 image",
            _ => $" - {count} images",
        };
    }

    private int LineCount() =>
        _app.Editor.LineCount > 0 ? _app.Editor.LineCount : FileKinds.CountLines(_app.TextContent ?? "");
}

internal static class DraftStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static string Folder() => Path.Combine(AppStorage.Root(), "drafts");

    public static string NewPath(string folder)
    {
        string name = $"draft-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.md";
        return Path.Combine(folder, name);
    }

    /// <summary>Reserves the next number in the shared untitled-draft sequence.</summary>
    public static string NextUntitledName(string folder, string? ownLockPath)
    {
        int number = 0;
        try
        {
            Directory.CreateDirectory(folder);
            string counterPath = Path.Combine(folder, ".untitled");
            for (int attempt = 0; attempt < 100; attempt++)
            {
                try
                {
                    using FileStream stream = new(counterPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    byte[] buffer = new byte[32];
                    int read = stream.Read(buffer, 0, buffer.Length);
                    int current = 0;
                    if (read > 0)
                    {
                        string text = Encoding.UTF8.GetString(buffer, 0, read).Trim();
                        _ = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out current);
                    }

                    bool hasOtherDrafts = false;
                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(folder))
                        {
                            if (ownLockPath is not null
                                && string.Equals(file, ownLockPath, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                                || file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
                            {
                                hasOtherDrafts = true;
                                break;
                            }
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // If the folder cannot be listed, keep the previous counter.
                    }
                    if (!hasOtherDrafts)
                    {
                        current = 0;
                    }

                    number = current + 1;
                    byte[] output = Utf8.GetBytes(number.ToString(CultureInfo.InvariantCulture));
                    stream.Position = 0;
                    stream.SetLength(output.Length);
                    stream.Write(output, 0, output.Length);
                    stream.Flush(true);
                    break;
                }
                catch (IOException)
                {
                    Thread.Sleep(5);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            number = 0;
        }

        if (number <= 0)
        {
            number = (int)(DateTime.UtcNow.Ticks % int.MaxValue);
        }
        return number == 1 ? "Untitled" : $"Untitled {number}";
    }

    public static string DefaultFileName(string draftName)
    {
        string slug = draftName.Trim().ToLowerInvariant().Replace(' ', '-');
        return slug.Length == 0 ? "untitled.md" : slug + ".md";
    }

    public static bool TryClaim(string draftPath, out DraftClaim? claim)
    {
        claim = null;
        string lockPath = draftPath + ".lock";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(draftPath) ?? ".");
            FileStream stream = new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            string? existingName = null;
            try
            {
                byte[] buffer = new byte[128];
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read > 0)
                {
                    string text = Encoding.UTF8.GetString(buffer, 0, read).Trim();
                    existingName = text.Length > 0 ? text : null;
                }
            }
            catch (IOException)
            {
                // A corrupt claim still locks the draft; the name is re-issued.
            }
            claim = new DraftClaim(lockPath, stream, existingName);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void Restore(
        string folder, List<string> documents,
        Dictionary<string, DraftDoc> drafts, Dictionary<string, DraftClaim> claims)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        // Remove claim files for drafts that are no longer on disk; an active
        // app still holds its lock, so this only succeeds for a stale claim.
        try
        {
            foreach (string lockFile in Directory.GetFiles(folder, "*.md.lock", SearchOption.TopDirectoryOnly))
            {
                string draftPath = lockFile[..^".lock".Length];
                if (File.Exists(draftPath))
                {
                    continue;
                }
                if (TryClaim(draftPath, out DraftClaim? stale) && stale is not null)
                {
                    stale.Dispose(deleteFile: true);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Orphan claims are harmless; they only advance the untitled names.
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(folder, "*.md", SearchOption.TopDirectoryOnly);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return;
        }

        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Length; i++)
        {
            string path = Path.GetFullPath(files[i]);
            if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryClaim(path, out DraftClaim? claim) || claim is null)
            {
                continue;   // another app instance owns this draft
            }

            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                string name = claim.ExistingName ?? NextUntitledName(folder, path + ".lock");
                if (claim.ExistingName is null)
                {
                    claim.WriteName(name);
                }
                drafts[path] = new DraftDoc(path, name, text, dirty: true);
                claims[path] = claim;
                documents.Add(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A draft that cannot be read is left where it is for the next launch.
                claim.Dispose();
            }
        }
    }

    public static async Task<DraftWrite> WriteAsync(string path, string text, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            await WriteFileAsync(path, text, token).ConfigureAwait(false);
            return new DraftWrite(path, text);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<FileSave> SaveFileAsync(string path, string text, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            await File.WriteAllTextAsync(Path.GetFullPath(path), text, Utf8, token).ConfigureAwait(false);
            return new FileSave(path, text);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<DraftCommit> CommitAsync(
        string draftPath, string targetPath, string text, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            await WriteFileAsync(targetPath, text, token).ConfigureAwait(false);
            if (!string.Equals(
                Path.GetFullPath(draftPath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                DeleteFile(draftPath);
                DeleteFile(draftPath + ".tmp");
            }
            return new DraftCommit(draftPath, targetPath, text);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<DraftDiscard> DiscardAsync(string[] paths, CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            for (int i = 0; i < paths.Length; i++)
            {
                DeleteFile(paths[i]);
                DeleteFile(paths[i] + ".tmp");
            }
            return new DraftDiscard(paths);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task WriteFileAsync(string path, string text, CancellationToken token)
    {
        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temp = full + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, text, Utf8, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite: true);
        }
        catch
        {
            DeleteFile(temp);
            throw;
        }
    }

    private static void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Best effort: the draft folder is cleaned on the next successful save or discard.
        }
    }
}

// ---------------------------------------------------------------------------
// What a path is, and the tokenizer its text wants. The extension table lives
// here rather than in the window so the pair loader can ask it too.
// ---------------------------------------------------------------------------

internal static class FileKinds
{
    // The editor buffer holds UTF-8 bytes, so the hint has to count bytes, not
    // chars: a CJK page is three times its char count and used to grow the
    // buffer on its first frame.
    private const int CapMargin = 4096;

    public static FileKind Classify(string path, string? type = null)
    {
        if (type is not null)
        {
            return KindFromType(type);
        }

        return ImageFiles.IsImage(path) ? FileKind.Image
            : ImageFiles.IsMarkdown(path) ? FileKind.Markdown
            : IsCsv(path) ? FileKind.Csv
            : MediaFiles.IsVideo(path) ? FileKind.Video
            : FileKind.Text;
    }

    public static FileKind KindFromType(string type)
    {
        string ext = TypeExtension(type);
        if (ext is ".md" or ".markdown")
        {
            return FileKind.Markdown;
        }
        if (ext is ".csv" or ".tsv")
        {
            return FileKind.Csv;
        }
        if (ImageFiles.IsImage("input" + ext))
        {
            return FileKind.Image;
        }
        if (MediaFiles.IsVideo("input" + ext))
        {
            return FileKind.Video;
        }
        return FileKind.Text;
    }

    /// <summary>
    /// Turns an alias like <c>md</c>, <c>markdown</c> or <c>csharp</c> into the
    /// extension the existing classifier and tokenizer already understand.
    /// </summary>
    public static string TypeExtension(string type)
    {
        string normalized = type.Trim().TrimStart('.').ToLowerInvariant();
        return normalized switch
        {
            "md" or "markdown" => ".md",
            "text" or "txt" or "plain" or "plaintext" => ".txt",
            "csv" => ".csv",
            "tsv" => ".tsv",
            "cs" or "csharp" or "c#" => ".cs",
            "c++" or "cpp" or "cxx" => ".cpp",
            "js" or "javascript" or "mjs" => ".js",
            "ts" or "typescript" or "tsx" => ".ts",
            "py" or "python" => ".py",
            "rs" or "rust" => ".rs",
            "go" or "golang" => ".go",
            "sh" or "bash" or "shell" => ".sh",
            "jsonc" => ".jsonc",
            "yml" or "yaml" => ".yml",
            "html" or "htm" => ".htm",
            "fs" or "fsharp" or "f#" => ".fs",
            _ => normalized.Length == 0 ? ".txt" : "." + normalized,
        };
    }

    public static string LangOf(string path, string? type = null) =>
        LangOf(type is null ? path : "input" + TypeExtension(type));

    public static bool IsCsv(string path)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(path.AsSpan());
        return ext.Equals(".csv", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tsv", StringComparison.OrdinalIgnoreCase);
    }

    /// The language CUI's tokenizer knows for this file, or "text" for none.
    /// <para>
    /// CUI has no C# grammar. Its C list is the C/C++ one — <c>class</c>,
    /// <c>public</c>, <c>namespace</c>, <c>using</c>, <c>virtual</c>,
    /// <c>override</c>, <c>new</c>, <c>this</c> are all in it — and C# shares
    /// the comment, string, character and number rules, so a .cs file colors
    /// correctly everywhere except the handful of keywords C does not have
    /// (<c>var</c>, <c>async</c>, <c>await</c>, <c>record</c>, <c>foreach</c>…).
    /// </para>
    /// <para>
    /// F# has no grammar either, and the JS one is its nearest neighbour: it
    /// has <c>let</c>, <c>function</c>, <c>type</c>, <c>interface</c>,
    /// <c>async</c>, <c>yield</c>, <c>in</c>, <c>try</c>, <c>this</c>,
    /// <c>class</c> and <c>new</c>, and the same <c>//</c> comment, quoted
    /// string and number rules. Its upper-case rule also lands on the right
    /// things, since F# spells modules, types and union cases in PascalCase.
    /// What it misses is F#'s own vocabulary (<c>match</c>, <c>with</c>,
    /// <c>module</c>, <c>open</c>, <c>member</c>, <c>rec</c>, <c>mutable</c>…),
    /// <c>(* *)</c> block comments, and it colors a backtick as a string.
    /// </para>
    public static string LangOf(string path)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(path.AsSpan());

        if (ext.Equals(".c", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".h", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".csx", StringComparison.OrdinalIgnoreCase))
        {
            return "c";
        }

        if (ext.Equals(".cpp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".hpp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cc", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cxx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".hh", StringComparison.OrdinalIgnoreCase))
        {
            return "cpp";
        }

        if (ext.Equals(".js", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mjs", StringComparison.OrdinalIgnoreCase))
        {
            return "js";
        }

        if (ext.Equals(".ts", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tsx", StringComparison.OrdinalIgnoreCase))
        {
            return "ts";
        }

        if (ext.Equals(".fs", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".fsi", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".fsx", StringComparison.OrdinalIgnoreCase))
        {
            return "js";
        }

        if (ext.Equals(".py", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".pyw", StringComparison.OrdinalIgnoreCase))
        {
            return "python";
        }

        if (ext.Equals(".rs", StringComparison.OrdinalIgnoreCase))
        {
            return "rust";
        }

        if (ext.Equals(".go", StringComparison.OrdinalIgnoreCase))
        {
            return "go";
        }

        if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jsonc", StringComparison.OrdinalIgnoreCase))
        {
            return "json";
        }

        if (ext.Equals(".sh", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bash", StringComparison.OrdinalIgnoreCase))
        {
            return "shell";
        }

        if (ext.Equals(".sql", StringComparison.OrdinalIgnoreCase))
        {
            return "sql";
        }

        return "text";
    }

    public static int ComputeCap(string text) => Encoding.UTF8.GetByteCount(text) + CapMargin;

    public static int CountLines(string text) =>
        text.Length == 0 ? 0 : text.AsSpan().Count('\n') + (text[^1] == '\n' ? 0 : 1);
}

// ---------------------------------------------------------------------------
// The labels the header and the info page print: a name, a folder, a byte
// count, a duration, and the message behind an exception.
// ---------------------------------------------------------------------------

internal static class FileLabels
{
    /// The name a path shows, for a file or a folder given with a trailing slash.
    public static string NameOf(string path) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path));

    public static string FolderOf(string path) =>
        Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;

    /// A byte count a person can read, in the largest unit that keeps it above 1.
    public static string HumanSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024):0.#} MB",
        _ => $"{bytes / (1024d * 1024 * 1024):0.#} GB",
    };

    public static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes}:{duration.Seconds:00}";

    public static string Trim(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        return text[..(max - 3)] + "...";
    }

    public static string Describe(Exception error)
    {
        Exception cause = error.GetBaseException();
        return string.IsNullOrWhiteSpace(cause.Message) ? cause.GetType().Name : cause.Message;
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
        style.RadiusControl = 4;
        style.RadiusPanel = 6;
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
        style.SetHeading(3, 20);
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
        style[Token.Surface] = Color.Rgba(0x2020204B);
        style[Token.SurfaceRaised] = Color.Rgba(0x2A2A283B);
        style[Token.SurfaceMuted] = Color.Rgba(0x23232275);
        style[Token.Foreground] = Color.Rgb(0xEDEDEC);
        style[Token.TextSecondary] = Color.Rgb(0xA39E98);
        style[Token.TextMuted] = Color.Rgb(0xAEA9A2);
        style[Token.Border] = Color.Rgba(0x3333313D);
        style[Token.BorderSubtle] = Color.Rgba(0xFFFFFF0D);
        style[Token.BorderStrong] = Color.Rgba(0x4A4A4773);
        style[Token.Accent] = Color.Rgb(0x3EA5E8);
        style[Token.AccentStrong] = Color.Rgb(0x6BBBF0);
        style[Token.AccentSubtle] = Color.Rgb(0x12283A);
        style[Token.AccentForeground] = Color.Rgb(0xFFFFFF);
        style[Token.Hover] = Color.Rgba(0xFFFFFF0F);
        style[Token.Active] = Color.Rgba(0xFFFFFF1A);
        style[Token.Scrim] = Color.Rgba(0x0000001E);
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

/// <summary>
/// The markdown preview: CUI draws <c>![alt](url)</c> as a link to the image,
/// so a README's screenshots show their alt text and nothing else. An image
/// that is alone on its line is lifted out here and drawn as a real image, and
/// a table whose every cell is a picture becomes a grid of them; images inside
/// a sentence or a list stay links, which is what the renderer does with them
/// anyway.
/// <para>
/// Textures are decoded only when the block is on screen, one per frame, and
/// are released when the preview is left. A long page therefore costs the
/// pictures the reader actually looked at, not every file it mentions.
/// </para>
/// </summary>
internal sealed class MarkdownPreview
{
    private const float MaxImageHeight = 520f;
    private const float PlaceholderHeight = 160f;
    private const float CardPad = 8f;
    private const float CardGap = 8f;
    private const float PieHeight = 320f;

    private readonly MarkdownOpts _options = new() { Width = Size.Fill };
    private readonly List<Block> _blocks = [];
    private readonly Dictionary<string, ImageTexture> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ImageTexture> _stale = [];   // released on the next frame

    private string? _source;
    private string? _firstImagePath;
    private int _imageCount;
    private float _contentWidth = 720f;

    public string? FirstImagePath => _firstImagePath;

    public int ImageCount => _imageCount;

    /// Parses only when the text is a different instance than the one already
    /// parsed: a frame that draws the same page costs a reference compare.
    public void EnsureParsed(string text, string dir)
    {
        if (!ReferenceEquals(_source, text))
        {
            SetText(text, dir);
        }
    }

    public void SetText(string text, string dir)
    {
        Reset();
        _source = text;

        int textStart = 0;
        int position = 0;
        bool fenced = false;
        char fence = '\0';
        int fenceWidth = 3;     // a longer fence may hold a shorter one
        bool lifted = false;

        while (position < text.Length)
        {
            int lineEnd = text.IndexOf('\n', position);
            if (lineEnd < 0)
            {
                lineEnd = text.Length;
            }

            ReadOnlySpan<char> line = text.AsSpan(position, lineEnd - position).TrimEnd('\r');
            ReadOnlySpan<char> trimmed = line.TrimStart();
            int next = lineEnd + 1;

            if (fenced)
            {
                if (IsFenceClose(line, fence, fenceWidth))
                {
                    fenced = false;
                }
            }
            else if (StartsFence(trimmed, '`') || StartsFence(trimmed, '~'))
            {
                char mark = trimmed[0];
                int width = FenceRun(trimmed, mark);
                ReadOnlySpan<char> info = FenceInfo(trimmed);
                int fenceEnd = lineEnd;
                bool liftedFence = false;

                if (IsMermaidFence(trimmed))
                {
                    MermaidDiagram? diagram = ReadDiagram(text, lineEnd, mark, width, out fenceEnd);
                    if (diagram is not null)
                    {
                        AddText(text[textStart..position]);
                        _blocks.Add(new MermaidBlock($"md-mermaid-{_blocks.Count}", diagram));
                        liftedFence = true;
                    }
                }
                else if (IsPlainCodeFence(info)
                    && ReadFencedCode(text, lineEnd, mark, width, out string code, out fenceEnd))
                {
                    // CUI's plain "text" highlighter drops a line that starts with a
                    // space, so draw unlabelled fences here instead.
                    AddText(text[textStart..position]);
                    string language = info.Length == 0 ? "text" : info.ToString().ToLowerInvariant();
                    _blocks.Add(new FencedCodeBlock($"md-code-{_blocks.Count}", language, code));
                    liftedFence = true;
                }

                if (liftedFence)
                {
                    textStart = fenceEnd;
                    next = fenceEnd;
                    lifted = true;
                }
                else
                {
                    fenced = true;
                    fence = mark;
                    fenceWidth = width;
                }
            }
            else if (!IsIndented(line) && IsTableRow(trimmed)
                && ReadImageTable(text, dir, position, out int tableEnd) is { } table)
            {
                AddText(text[textStart..position]);
                _blocks.Add(table);
                textStart = tableEnd;
                next = tableEnd;
                lifted = true;
            }
            else if (!IsIndented(line)
                && TryParseImageLine(line, out string? alt, out string? url)
                && ImageFiles.TryResolve(url, dir, out string? full)
                && ImageFiles.IsPreviewable(full))
            {
                AddText(text[textStart..position]);
                AddImage(alt, full);
                textStart = lineEnd + 1;
                lifted = true;
            }

            position = next;
        }

        // With nothing lifted out the renderer takes the text as it is; a copy
        // would be the whole document again, which for a big README is the
        // largest allocation the preview makes.
        if (!lifted)
        {
            AddText(text);
        }
        else if (textStart < text.Length)
        {
            AddText(text[textStart..]);
        }
    }

    /// Drops the parsed blocks and unlinks the decoded pictures, queueing their
    /// handles for <see cref="Collect"/>. Safe to call while the frame that
    /// drew them is still being built.
    public void Reset()
    {
        foreach (ImageTexture texture in _images.Values)
        {
            _stale.Add(texture);
        }

        _images.Clear();
        _blocks.Clear();
        _source = null;
        _firstImagePath = null;
        _imageCount = 0;
    }

    /// Destroys the handles a <see cref="Reset"/> queued. Call it once per
    /// frame before anything draws: the frame that recorded those pictures has
    /// been flushed by then, so no draw list refers to them any more.
    public void Collect(Ui ui)
    {
        if (_stale.Count == 0)
        {
            return;
        }

        foreach (ImageTexture texture in _stale)
        {
            texture.Release(ui);
        }

        _stale.Clear();
    }

    public string? Draw(Ui ui)
    {
        string? open = null;
        bool previousImage = false;

        foreach (Block block in _blocks)
        {
            if (block is TextBlock text)
            {
                MarkdownResult result = ui.Markdown(text.Id, text.Text, _options);
                if (result.Link is { } link)
                {
                    open ??= link;
                }
            }
            else if (block is ImageBlock image)
            {
                // A blank line between two pictures becomes an empty text
                // chunk, so the cards would otherwise touch.
                if (previousImage)
                {
                    using (ui.Box(new Box { Width = Size.Fill, Height = Size.Px(8) }))
                    { }
                }

                if (DrawCard(ui, image.Id, image.Path, ref image.Texture, image.Alt, _contentWidth))
                {
                    open ??= image.Path;
                }
            }
            else if (block is TableBlock table)
            {
                open ??= DrawTable(ui, table);
            }
            else if (block is MermaidBlock mermaid)
            {
                using (ui.Box(new Box { PadY = 8 }))
                {
                    DrawDiagram(ui, mermaid);
                }
            }
            else if (block is FencedCodeBlock code)
            {
                using (ui.Box(new Box { PadY = 6 }))
                {
                    DrawCodeBlock(ui, code);
                }
            }

            previousImage = block is ImageBlock;
        }

        return open;
    }

    /// <summary>
    /// A mermaid diagram, drawn with CUI's own widgets instead of its source:
    /// a flowchart or state diagram is a node graph — wheel zooms, drag pans,
    /// hover lights up a node's neighbours, F fits — and a pie is a donut.
    /// </summary>
    private static void DrawCodeBlock(Ui ui, FencedCodeBlock block)
    {
        using (ui.Box(new Box
        {
            Id = block.Id,
            Dir = Dir.Column,
            Width = Size.Fill,
            Gap = 0,
            Bg = Color.SurfaceMuted,
            Border = 1,
            BorderColor = Color.Border,
            Radius = 8,
            Clip = true,
        }))
        {
            using (ui.Row(new Box
            {
                Width = Size.Fill,
                Height = Size.Px(38),
                PadX = 14,
                Gap = 8,
                Align = Align.Center,
                Bg = Color.Surface,
            }))
            {
                ui.Icon(Icons.Code, 14, Color.TextMuted);
                ui.Text(block.Language, new TextOpts
                {
                    Size = 12,
                    Color = Color.TextSecondary,
                    Width = Size.Fill,
                    NoWrap = true,
                });
                ui.CopyButton(block.CopyId, block.Code);
            }

            ui.Separator();

            using (ui.Column(new Box
            {
                Width = Size.Fill,
                PadX = 16,
                PadY = 12,
                Gap = 1,
            }))
            {
                foreach (string line in block.Lines)
                {
                    ui.Text(line.Length == 0 ? " " : line, new TextOpts
                    {
                        Font = Font.Mono,
                        Size = 13,
                        Width = Size.Fill,
                        NoWrap = true,
                    });
                }
            }
        }
    }

    private static void DrawDiagram(Ui ui, MermaidBlock block)
    {
        MermaidDiagram diagram = block.Diagram;

        if (diagram.Kind is MermaidKind.Pie)
        {
            ui.DonutChart(block.Id, diagram.Values, diagram.Labels, new ChartOpts { Height = PieHeight });
            return;
        }

        ui.GraphView(block.Id, diagram.Nodes, diagram.Edges, ref block.Selected, new GraphOpts
        {
            Width = Size.Fill,
            Height = diagram.Height,
            TopDown = diagram.TopDown,
            Plain = true,
        });
    }

    public void SetViewport(RectF viewport)
    {
        if (viewport.W > 0)
        {
            _contentWidth = MathF.Max(120f, viewport.W - 24f);
        }
    }

    /// Decodes the images that are on screen, one per frame. Returns true when
    /// another frame is needed (a picture was just decoded, or one is still
    /// waiting), because a sleeping window is not woken by a texture.
    public bool LoadVisible(Ui ui, RectF viewport)
    {
        bool pending = false;
        int decoded = 0;

        foreach (Block block in _blocks)
        {
            if (block is ImageBlock image)
            {
                if (Decode(ui, viewport, image.Id, image.Path, ref image.Texture, ref decoded))
                {
                    pending = true;
                }
            }
            else if (block is TableBlock table)
            {
                foreach (List<TableCell> row in table.Rows)
                {
                    foreach (TableCell cell in row)
                    {
                        if (Decode(ui, viewport, cell.Id, cell.Path, ref cell.Texture, ref decoded))
                        {
                            pending = true;
                        }
                    }
                }
            }
        }

        return pending;
    }

    /// A table of pictures is a gallery, and a gallery is a grid of cards. The
    /// grid keeps the table's columns and wraps when the window is narrow.
    private string? DrawTable(Ui ui, TableBlock table)
    {
        string? open = null;

        int columns = Math.Max(1, table.Columns);
        float cellWidth = MathF.Max(96f, (_contentWidth - CardGap * (columns - 1)) / columns);

        using (ui.Box(new Box
        {
            Dir = Dir.Grid,
            Columns = columns,
            MinColumnWidth = 160,
            Gap = CardGap,
            Width = Size.Fill,
        }))
        {
            foreach (List<TableCell> row in table.Rows)
            {
                foreach (TableCell cell in row)
                {
                    if (DrawCard(ui, cell.Id, cell.Path, ref cell.Texture, cell.Label, cellWidth - CardPad * 2))
                    {
                        open ??= cell.Path;
                    }
                }
            }
        }

        return open;
    }

    /// One picture card: the image fitted to <paramref name="maxWidth"/>, its
    /// caption, and a click that opens it. Returns true when it was clicked.
    private bool DrawCard(Ui ui, string id, string path, ref ImageTexture? slot, string caption, float maxWidth)
    {
        ImageTexture texture = EnsureTexture(path, ref slot);
        texture.Poll(ui);
        (float Width, float Height) size = texture.Loaded ? Fit(texture.Width, texture.Height, maxWidth) : default;

        bool clicked;
        using (ui.Card(new Card
        {
            Id = id,
            Width = Size.Fill,
            Hoverable = true,
            Muted = true,
            Pad = CardPad,
            Gap = 6,
            Align = Align.Center,
        }, out clicked))
        {
            if (texture.Loaded && size.Width > 0)
            {
                ui.Image(texture.Handle, new ImageOpts
                {
                    Width = Size.Px(size.Width),
                    Height = Size.Px(size.Height),
                    Radius = 8,
                });
            }
            else
            {
                DrawPlaceholder(ui, path, texture);
            }

            if (caption.Length > 0)
            {
                ui.Secondary(caption);
            }
        }

        return clicked && texture.Loaded;
    }

    /// Decodes one picture if it is the next visible one that still needs it.
    /// Returns true while anything on screen is waiting, so the caller can ask
    /// for another frame.
    private bool Decode(Ui ui, RectF viewport, string id, string path, ref ImageTexture? slot, ref int decoded)
    {
        if (slot is not { } texture || texture.Loaded || texture.Failed)
        {
            return false;
        }

        if (!IsVisible(ui.RectOf(id), viewport))
        {
            return false;
        }

        if (decoded < 1)
        {
            texture.Load(ui, path);
            decoded++;
        }

        return true;
    }

    private ImageTexture EnsureTexture(string path, ref ImageTexture? slot)
    {
        if (slot is { } existing)
        {
            return existing;
        }

        if (!_images.TryGetValue(path, out ImageTexture? texture))
        {
            texture = new ImageTexture();
            _images[path] = texture;
        }

        slot = texture;
        return texture;
    }

    private (float Width, float Height) Fit(int width, int height, float maxWidth)
    {
        if (width <= 0 || height <= 0)
        {
            return (0, 0);
        }

        float scale = MathF.Min(1f, MathF.Min(maxWidth / width, MaxImageHeight / height));
        return (MathF.Max(1f, width * scale), MathF.Max(1f, height * scale));
    }

    private static void DrawPlaceholder(Ui ui, string path, ImageTexture texture)
    {
        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Height = Size.Px(PlaceholderHeight),
            Align = Align.Center,
            Justify = Justify.Center,
        }))
        {
            if (texture.Failed)
            {
                ui.Secondary($"Couldn't load {Path.GetFileName(path)}");
            }
            else
            {
                ui.Spinner(24);
            }
        }
    }

    private static bool IsVisible(RectF rect, RectF viewport)
    {
        // A block whose rectangle the layout has not published yet is decoded
        // rather than hidden forever; the per-frame limit still bounds the work.
        if (rect.W <= 0 || rect.H <= 0)
        {
            return true;
        }

        if (viewport.W <= 0 || viewport.H <= 0)
        {
            return true;
        }

        const float margin = 200f;
        return rect.Y < viewport.Y + viewport.H + margin
            && rect.Y + rect.H > viewport.Y - margin
            && rect.X < viewport.X + viewport.W
            && rect.X + rect.W > viewport.X;
    }

    private void AddText(string text)
    {
        if (text.AsSpan().Trim().IsEmpty)
        {
            return;
        }

        _blocks.Add(new TextBlock($"md-text-{_blocks.Count}", text));
    }

    private void AddImage(string alt, string path)
    {
        _blocks.Add(new ImageBlock($"md-image-{_blocks.Count}", alt, path));
        _imageCount++;
        _firstImagePath ??= path;
    }

    /// A line that is one picture: <c>![alt](path)</c>, or the
    /// <c>[![alt](path)](target)</c> a README uses to link a thumbnail to the
    /// full picture. A destination may be wrapped in <c>&lt;...&gt;</c> and may
    /// carry a title after it.
    private static bool TryParseImageLine(ReadOnlySpan<char> line, out string alt, out string url)
    {
        alt = string.Empty;
        url = string.Empty;

        line = line.Trim();
        if (line.Length < 5)
        {
            return false;
        }

        if (line.StartsWith("[![") && line[^1] == ')')
        {
            int outer = LastIndexOfPair(line, ']', '(');
            if (outer > 2)
            {
                line = line[1..outer];
            }
        }

        return TryParseImage(line, out alt, out url, out int used) && used == line.Length;
    }

    /// One picture anywhere in <paramref name="span"/>, starting at <c>![</c>.
    /// <paramref name="used"/> is how much of the span it consumed, so a caller
    /// can see whether anything follows it.
    private static bool TryParseImage(ReadOnlySpan<char> span, out string alt, out string url, out int used)
    {
        alt = string.Empty;
        url = string.Empty;
        used = 0;

        if (!span.StartsWith("!["))
        {
            return false;
        }

        int close = span.IndexOf(']');
        if (close < 0 || close + 1 >= span.Length || span[close + 1] != '(')
        {
            return false;
        }

        ReadOnlySpan<char> rest = span[(close + 1)..];
        int end = FindClosingParen(rest);
        if (end < 0)
        {
            return false;
        }

        ReadOnlySpan<char> destination = rest[1..end].Trim();
        if (destination.Length == 0)
        {
            return false;
        }

        if (destination[0] == '<')
        {
            int closeAngle = destination.IndexOf('>');
            if (closeAngle < 0)
            {
                return false;
            }

            destination = destination[1..closeAngle];
        }
        else
        {
            int title = destination.IndexOfAny(' ', '\t');
            if (title > 0)
            {
                destination = destination[..title];
            }
        }

        if (destination.Length == 0)
        {
            return false;
        }

        alt = span[2..close].ToString();
        url = destination.ToString();
        used = close + 1 + end + 1;
        return true;
    }

    /// A table whose every cell is a picture is the gallery a README writes for
    /// its screenshots. Returns the block it makes, or null when the rows are
    /// not that: a table of text stays with the markdown renderer.
    private TableBlock? ReadImageTable(string text, string dir, int position, out int end)
    {
        end = position;

        string id = $"md-table-{_blocks.Count}";
        List<List<TableCell>> rows = new();
        int lineStart = position;

        while (lineStart < text.Length)
        {
            int lineEnd = text.IndexOf('\n', lineStart);
            if (lineEnd < 0)
            {
                lineEnd = text.Length;
            }

            ReadOnlySpan<char> row = text.AsSpan(lineStart, lineEnd - lineStart).TrimEnd('\r').Trim();
            if (!IsTableRow(row))
            {
                break;
            }

            if (!IsSeparatorRow(row) && !IsEmptyRow(row))
            {
                List<TableCell> cells = new();
                if (!TryParseImageRow(row, dir, id, rows.Count, cells))
                {
                    return null;
                }

                rows.Add(cells);
            }

            lineStart = lineEnd + 1;
            end = lineStart;
        }

        if (rows.Count == 0)
        {
            return null;
        }

        foreach (List<TableCell> row in rows)
        {
            _imageCount += row.Count;
            if (_firstImagePath is null && row.Count > 0)
            {
                _firstImagePath = row[0].Path;
            }
        }

        return new TableBlock(id, rows);
    }

    /// One row of a table: every cell must be a picture, or the row is text.
    private static bool TryParseImageRow(
        ReadOnlySpan<char> row, string dir, string tableId, int index, List<TableCell> cells)
    {
        row = row.Trim();
        if (row.Length > 0 && row[0] == '|')
        {
            row = row[1..];
        }

        if (row.Length > 0 && row[^1] == '|')
        {
            row = row[..^1];
        }

        while (true)
        {
            int bar = row.IndexOf('|');
            ReadOnlySpan<char> cell = bar < 0 ? row : row[..bar];

            if (!TryParseImageCell(cell, out string? alt, out string? url, out string? label))
            {
                return false;
            }

            if (!ImageFiles.TryResolve(url, dir, out string? full) || !ImageFiles.IsPreviewable(full))
            {
                return false;
            }

            cells.Add(new TableCell($"{tableId}-{index}-{cells.Count}", alt, label, full));

            if (bar < 0)
            {
                return true;
            }

            row = row[(bar + 1)..];
        }
    }

    /// A cell: a picture, or a link around one, and the label a gallery puts
    /// beside it — <c>[![Overview](shot.png)](shot.png) **Overview**</c>.
    private static bool TryParseImageCell(ReadOnlySpan<char> cell, out string alt, out string url, out string label)
    {
        alt = string.Empty;
        url = string.Empty;
        label = string.Empty;

        cell = cell.Trim();
        int start = cell.IndexOf("![");
        if (start < 0)
        {
            return false;
        }

        if (!TryParseImage(cell[start..], out alt, out url, out int used))
        {
            return false;
        }

        ReadOnlySpan<char> tail = cell[(start + used)..];

        // The wrapper's target: the same picture, or the full one it links to.
        if (tail.StartsWith("]("))
        {
            int close = FindClosingParen(tail[1..]);
            if (close >= 0)
            {
                tail = tail[(close + 2)..];
            }
        }

        label = TrimEmphasis(tail);
        if (label.Length == 0)
        {
            label = alt;
        }

        return true;
    }

    /// <c>**Overview**</c> and <c>`Overview`</c> are labels, not markdown.
    private static string TrimEmphasis(ReadOnlySpan<char> span)
    {
        span = span.Trim();

        while (span.Length > 1 && span[0] is '*' or '_' or '`')
        {
            span = span[1..];
        }

        while (span.Length > 0 && span[^1] is '*' or '_' or '`')
        {
            span = span[..^1];
        }

        return span.Trim().ToString();
    }

    private static bool IsTableRow(ReadOnlySpan<char> row)
    {
        row = row.Trim();
        if (row.Length < 2 || row[0] != '|')
        {
            return false;
        }

        return row[1..].Contains('|');
    }

    /// <c>| | | |</c>: the header of a gallery table, which has no titles.
    private static bool IsEmptyRow(ReadOnlySpan<char> row)
    {
        foreach (char c in row)
        {
            if (c != '|' && !char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <c>|---|:--:|---|</c>: alignment only, no cell content.
    private static bool IsSeparatorRow(ReadOnlySpan<char> row)
    {
        row = row.Trim();
        if (row.Length > 0 && row[0] == '|')
        {
            row = row[1..];
        }

        if (row.Length > 0 && row[^1] == '|')
        {
            row = row[..^1];
        }

        while (true)
        {
            int bar = row.IndexOf('|');
            ReadOnlySpan<char> cell = (bar < 0 ? row : row[..bar]).Trim();

            if (cell.Length == 0 || !cell.Contains('-'))
            {
                return false;
            }

            foreach (char c in cell)
            {
                if (c is not ('-' or ':' or ' '))
                {
                    return false;
                }
            }

            if (bar < 0)
            {
                return true;
            }

            row = row[(bar + 1)..];
        }
    }

    private static int FindClosingParen(ReadOnlySpan<char> span)
    {
        int depth = 0;
        bool inAngle = false;
        char quote = '\0';

        for (int i = 1; i < span.Length; i++)
        {
            char c = span[i];

            if (c == '\\')
            {
                i++;
                continue;
            }

            if (inAngle)
            {
                if (c == '>')
                {
                    inAngle = false;
                }

                continue;
            }

            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (c == '<')
            {
                inAngle = true;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                if (depth == 0)
                {
                    return i;
                }

                depth--;
            }
        }

        return -1;
    }

    private static int LastIndexOfPair(ReadOnlySpan<char> span, char first, char second)
    {
        for (int i = span.Length - 2; i >= 0; i--)
        {
            if (span[i] == first && span[i + 1] == second)
            {
                return i;
            }
        }

        return -1;
    }

    private static bool StartsFence(ReadOnlySpan<char> line, char fence) =>
        line.Length >= 3 && line[0] == fence && line[1] == fence && line[2] == fence;

    private static bool IsIndented(ReadOnlySpan<char> line) =>
        line.Length > 0 && (line[0] == '\t' || (line.Length >= 4
            && line[0] == ' ' && line[1] == ' ' && line[2] == ' ' && line[3] == ' '));

    // ---- mermaid ----------------------------------------------------------

    /// <summary>The length of the run of <paramref name="fence"/> characters a line starts with.</summary>
    private static int FenceRun(ReadOnlySpan<char> line, char fence)
    {
        int i = 0;
        while (i < line.Length && line[i] == fence)
        {
            i++;
        }

        return i;
    }

    /// <summary>The first word of a fence's info string, or empty when it has none.</summary>
    private static ReadOnlySpan<char> FenceInfo(ReadOnlySpan<char> line)
    {
        if (line.Length == 0)
        {
            return default;
        }

        int i = FenceRun(line, line[0]);
        while (i < line.Length && line[i] is ' ' or '\t')
        {
            i++;
        }

        int end = i;
        while (end < line.Length && !char.IsWhiteSpace(line[end]))
        {
            end++;
        }

        return line[i..end];
    }

    /// <summary>
    /// A fence whose info string says mermaid: <c>```mermaid</c>, and the
    /// <c>```mermaid title="…"</c> some docs use.
    /// </summary>
    private static bool IsMermaidFence(ReadOnlySpan<char> line) =>
        FenceInfo(line).Equals("mermaid", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlainCodeFence(ReadOnlySpan<char> info) =>
        info.Length == 0
        || info.Equals("text", StringComparison.OrdinalIgnoreCase)
        || info.Equals("plain", StringComparison.OrdinalIgnoreCase);

    private static bool IsFenceClose(ReadOnlySpan<char> line, char mark, int width)
    {
        ReadOnlySpan<char> trimmed = line.TrimStart();
        int run = FenceRun(trimmed, mark);
        if (run < width)
        {
            return false;
        }

        for (int i = run; i < trimmed.Length; i++)
        {
            if (trimmed[i] is not (' ' or '\t'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ReadFencedCode(
        string text, int lineEnd, char mark, int width, out string code, out int end)
    {
        code = string.Empty;
        end = lineEnd;

        int bodyStart = lineEnd + 1;
        int scan = bodyStart;
        while (scan <= text.Length)
        {
            int e = scan < text.Length ? text.IndexOf('\n', scan) : -1;
            if (e < 0)
            {
                e = text.Length;
            }

            ReadOnlySpan<char> line = text.AsSpan(scan, e - scan).TrimEnd('\r');
            if (IsFenceClose(line, mark, width))
            {
                string body = text[bodyStart..scan];
                if (body.EndsWith('\n'))
                {
                    body = body[..^1];
                }

                if (body.EndsWith('\r'))
                {
                    body = body[..^1];
                }

                code = body;
                end = e < text.Length ? e + 1 : text.Length;
                return true;
            }

            if (e >= text.Length)
            {
                break;
            }

            scan = e + 1;
        }

        return false;
    }

    /// <summary>
    /// The body of the mermaid fence that starts after <paramref name="lineEnd"/>,
    /// and where the fence ends. Null when it never closes, or when the diagram
    /// is a kind CUI has no widget for: then the fence stays in the text and
    /// renders as the code block it was written as.
    /// </summary>
    private static MermaidDiagram? ReadDiagram(string text, int lineEnd, char mark, int width, out int end)
    {
        end = lineEnd;

        int bodyStart = lineEnd + 1;
        int scan = bodyStart;

        while (scan < text.Length)
        {
            int e = text.IndexOf('\n', scan);
            if (e < 0)
            {
                e = text.Length;
            }

            if (FenceRun(text.AsSpan(scan, e - scan).TrimEnd('\r').TrimStart(), mark) >= width)
            {
                MermaidDiagram? diagram = MermaidDiagram.TryParse(text[bodyStart..scan]);
                if (diagram is null)
                {
                    return null;
                }

                end = e + 1;
                return diagram;
            }

            scan = e + 1;
        }

        return null;
    }

    private abstract class Block(string id)
    {
        public string Id { get; } = id;
    }

    private sealed class TextBlock(string id, string text) : Block(id)
    {
        public string Text { get; } = text;
    }

    private sealed class ImageBlock(string id, string alt, string path) : Block(id)
    {
        public string Alt { get; } = alt;
        public string Path { get; } = path;
        public ImageTexture? Texture;
    }

    /// A mermaid fence that CUI has a widget for: drawn as a graph or a donut
    /// instead of the code block it was written as.
    private sealed class MermaidBlock(string id, MermaidDiagram diagram) : Block(id)
    {
        public MermaidDiagram Diagram { get; } = diagram;

        /// The graph keeps the selected node here, frame to frame.
        public int Selected = -1;
    }

    /// <summary>
    /// A plain fenced code block drawn as text lines. CUI's markdown feeds
    /// unlabelled fences to its "text" highlighter, whose painter skips a whole
    /// line when the line's single token starts with a space.
    /// </summary>
    private sealed class FencedCodeBlock : Block
    {
        public FencedCodeBlock(string id, string language, string code) : base(id)
        {
            Language = language;
            Code = code;
            CopyId = id + ":copy";
            Lines = code.Split('\n');
            for (int i = 0; i < Lines.Length; i++)
            {
                Lines[i] = Lines[i].TrimEnd('\r');
            }
        }

        public string Language { get; }

        public string Code { get; }

        public string CopyId { get; }

        public string[] Lines { get; }
    }

    /// A table whose cells are pictures: drawn as a grid, one card per cell.
    private sealed class TableBlock(string id, List<List<TableCell>> rows) : Block(id)
    {
        public List<List<TableCell>> Rows { get; } = rows;

        /// The widest row, so a short last row does not narrow the grid.
        public int Columns { get; } = rows.Max(row => row.Count);
    }

    private sealed class TableCell(string id, string alt, string label, string path)
    {
        public string Id { get; } = id;
        public string Alt { get; } = alt;
        public string Label { get; } = label;
        public string Path { get; } = path;
        public ImageTexture? Texture;
    }
}

/// <summary>Which widget a mermaid diagram maps onto.</summary>
internal enum MermaidKind
{
    /// <summary>Nodes and edges: <c>ui.GraphView</c>.</summary>
    Flow,

    /// <summary>Slices: <c>ui.DonutChart</c>.</summary>
    Pie,
}

/// <summary>
/// The mermaid diagrams CUI has a widget for. A flowchart — and a state
/// diagram, which is the same picture — becomes a node graph; a pie becomes a
/// donut. The parse is deliberately forgiving: it reads the lines it knows and
/// drops the ones it does not (<c>classDef</c>, <c>style</c>, <c>click</c>,
/// notes, edge labels), so a real-world diagram keeps its shape instead of
/// falling back to source.
/// </summary>
internal sealed class MermaidDiagram
{
    public MermaidKind Kind;
    public bool TopDown = true;
    public float Height = 320f;
    public GraphNode[] Nodes = [];
    public GraphEdge[] Edges = [];
    public float[] Values = [];
    public string[] Labels = [];

    /// <summary>
    /// Reads a fenced mermaid body. Null means the kind is one CUI cannot
    /// draw, and the caller leaves the fence in the text as a code block.
    /// </summary>
    public static MermaidDiagram? TryParse(string body)
    {
        string[] lines = body.Split('\n');

        int header = 0;
        while (header < lines.Length && IsNoise(lines[header]))
        {
            header++;
        }

        if (header == lines.Length)
        {
            return null;
        }

        string[] words = lines[header].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return null;
        }

        return words[0].ToLowerInvariant() switch
        {
            "flowchart" or "graph" => ParseFlow(lines, header, Downward(words)),
            "statediagram" or "statediagram-v2" => ParseFlow(lines, header, topDown: true),
            "pie" => ParsePie(lines, header),
            _ => null,
        };
    }

    /// <summary>Blank lines, <c>%%</c> comments and <c>%%{init}%%</c> directives.</summary>
    private static bool IsNoise(string line)
    {
        string text = line.Trim();
        return text.Length == 0 || text.StartsWith("%%", StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>LR</c> and <c>RL</c> lay the layers out side by side; everything else
    /// — <c>TD</c>, <c>TB</c>, and a state diagram, which names no direction —
    /// stacks them.
    /// </summary>
    private static bool Downward(string[] words) =>
        words.Length < 2
        || (!words[1].Equals("LR", StringComparison.OrdinalIgnoreCase)
            && !words[1].Equals("RL", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A flowchart, and a state diagram, which is the same picture: one
    /// statement a line (<c>;</c> also separates them), and the lines CUI has
    /// no use for — a style, a note, a state's description — dropped whole.
    /// </summary>
    private static MermaidDiagram? ParseFlow(string[] lines, int header, bool topDown)
    {
        List<GraphNode> nodes = new();
        List<GraphEdge> edges = new();
        Dictionary<string, int> index = new(StringComparer.Ordinal);

        string? group = (string?)null;   // the subgraph the nodes below it belong to
        int terminal = 0;            // a state diagram's [*]: the first starts, the rest end

        for (int i = header + 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            if (line is "end" or "}")
            { group = null; continue; }
            if (line.StartsWith("subgraph", StringComparison.Ordinal))
            {
                group = Subgraph(line) is { Length: > 0 } title ? title : null;
                continue;
            }
            if (IsDirective(line))
            {
                continue;
            }

            // `Idle : waiting` describes a state, while `Idle --> Running :
            // start` labels a transition; only the first is dropped.
            int colon = line.IndexOf(':');
            if (colon > 0 && colon + 1 < line.Length && line[colon + 1] != ':'
                && !line.AsSpan(0, colon).Contains('-') && !line.AsSpan(0, colon).Contains('='))
            {
                continue;
            }

            int start = 0;
            while (start <= line.Length)
            {
                int end = line.IndexOf(';', start);
                if (end < 0)
                {
                    end = line.Length;
                }

                Chain(line.AsSpan(start, end - start), nodes, edges, index, group, ref terminal);

                if (end == line.Length)
                {
                    break;
                }

                start = end + 1;
            }
        }

        if (nodes.Count == 0)
        {
            return null;
        }

        return new MermaidDiagram
        {
            Kind = MermaidKind.Flow,
            TopDown = topDown,
            Height = PanelHeight(nodes, edges, topDown),
            Nodes = [.. nodes],
            Edges = [.. edges],
        };
    }

    /// <summary>
    /// How tall the panel has to be for the graph to fit at a readable size.
    /// CUI lays a graph out in layers and shrinks it to fit the panel, so a
    /// twelve-step flowchart in a 320-point box ends up as unreadable dots.
    /// The layer of a node is its longest path from a root, found by relaxing
    /// the edges; a cycle stops climbing once it reaches the node count.
    /// </summary>
    private static float PanelHeight(List<GraphNode> nodes, List<GraphEdge> edges, bool topDown)
    {
        int count = nodes.Count;
        if (count == 0)
        {
            return 220f;
        }

        int[] layer = new int[count];

        for (int pass = 0; pass < count; pass++)
        {
            bool moved = false;

            foreach (GraphEdge edge in edges)
            {
                if (edge.From == edge.To)
                {
                    continue;
                }

                int next = layer[edge.From] + 1;
                if (next > layer[edge.To] && next < count)
                {
                    layer[edge.To] = next;
                    moved = true;
                }
            }

            if (!moved)
            {
                break;
            }
        }

        int depth = layer.Max() + 1;
        int widest = 0;

        for (int at = 0; at < depth; at++)
        {
            widest = Math.Max(widest, layer.Count(l => l == at));
        }

        return topDown
            ? Math.Clamp(depth * 76f + 56f, 220f, 640f)
            : Math.Clamp(widest * 52f + 56f, 180f, 420f);
    }

    /// <summary>
    /// Lines that style the diagram rather than draw it. A node's colour is the
    /// theme's business, so they are all dropped.
    /// </summary>
    private static bool IsDirective(string line)
    {
        int end = 0;
        while (end < line.Length && !char.IsWhiteSpace(line[end]))
        {
            end++;
        }

        return line[..end] is "classDef" or "class" or "style" or "linkStyle" or "click"
            or "direction" or "accTitle" or "accDescr" or "note" or "state";
    }

    /// <summary>
    /// A subgraph's title, which becomes the detail line every node inside it
    /// carries — <c>subgraph api [API layer]</c> and <c>subgraph "API layer"</c>
    /// mean the same thing.
    /// </summary>
    private static string Subgraph(string line)
    {
        string text = line["subgraph".Length..].Trim();

        int open = text.IndexOf('[');
        int close = text.LastIndexOf(']');
        if (open >= 0 && close > open)
        {
            text = text[(open + 1)..close].Trim();
        }

        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    /// <summary>
    /// One statement: node references joined by links, with <c>&amp;</c>
    /// grouping, so <c>A &amp; B --&gt; C --&gt; D</c> is two edges and then one.
    /// </summary>
    private static void Chain(
        ReadOnlySpan<char> text,
        List<GraphNode> nodes,
        List<GraphEdge> edges,
        Dictionary<string, int> index,
        string? group,
        ref int terminal)
    {
        int pos = 0;
        List<int> sources = new(2);

        int first = Node(text, ref pos, nodes, index, group, ref terminal);
        if (first < 0)
        {
            return;
        }

        sources.Add(first);

        while (true)
        {
            int save = pos;
            SkipSpace(text, ref pos);

            if (pos < text.Length && text[pos] == '&')
            {
                pos++;
                int more = Node(text, ref pos, nodes, index, group, ref terminal);
                if (more < 0)
                {
                    return;
                }

                sources.Add(more);
                continue;
            }

            pos = save;
            if (!Link(text, ref pos, out bool both))
            {
                return;
            }

            List<int> targets = new(2);
            while (true)
            {
                int target = Node(text, ref pos, nodes, index, group, ref terminal);
                if (target < 0)
                {
                    return;
                }

                targets.Add(target);

                save = pos;
                SkipSpace(text, ref pos);
                if (pos < text.Length && text[pos] == '&')
                { pos++; continue; }

                pos = save;
                break;
            }

            foreach (int from in sources)
            {
                foreach (int to in targets)
                {
                    if (from == to)
                    {
                        continue;
                    }

                    edges.Add(new GraphEdge(from, to));
                    if (both)
                    {
                        edges.Add(new GraphEdge(to, from));
                    }
                }
            }

            sources.Clear();
            sources.AddRange(targets);
        }
    }

    /// <summary>
    /// A node reference: <c>A</c>, <c>A[Text]</c>, <c>A{Text}</c>, or the
    /// <c>[*]</c> a state diagram uses for its start and end. Returns its
    /// index, defining it the first time it is named.
    /// </summary>
    private static int Node(
        ReadOnlySpan<char> text,
        ref int pos,
        List<GraphNode> nodes,
        Dictionary<string, int> index,
        string? group,
        ref int terminal)
    {
        SkipSpace(text, ref pos);
        if (pos >= text.Length)
        {
            return -1;
        }

        // `[*]` has no name of its own: the first one opens the diagram and
        // the rest close it, which is how mermaid means it.
        if (text[pos] == '[' && text.Length > pos + 2 && text[pos + 1] == '*')
        {
            int close = text[pos..].IndexOf(']');
            if (close < 0)
            {
                return -1;
            }

            pos += close + 1;

            string mark = terminal++ == 0 ? "Start" : "End";
            return Add(mark, null, terminal == 1 ? Tone.Success : Tone.Danger, nodes, index, group);
        }

        int start = pos;
        while (pos < text.Length && IsId(text[pos]))
        {
            pos++;
        }

        if (pos == start)
        {
            return -1;
        }

        string id = text[start..pos].ToString();
        string? label = null;

        if (pos < text.Length && text[pos] is '[' or '(' or '{' or '>')
        {
            label = Shape(text, ref pos);
        }

        // `:::class` styles the node; it is not part of its name.
        if (pos + 2 < text.Length && text[pos] == ':' && text[pos + 1] == ':' && text[pos + 2] == ':')
        {
            pos += 3;
            while (pos < text.Length && IsId(text[pos]))
            {
                pos++;
            }
        }

        return Add(id, label, Tone.Neutral, nodes, index, group);
    }

    /// <summary>
    /// The node's index, adding it the first time. A later mention that names
    /// a label wins: <c>A</c> then <c>A[Fetch orders]</c> labels the node.
    /// </summary>
    private static int Add(
        string id,
        string? label,
        Tone tone,
        List<GraphNode> nodes,
        Dictionary<string, int> index,
        string? group)
    {
        if (index.TryGetValue(id, out int at))
        {
            if (!string.IsNullOrEmpty(label) && nodes[at].Label == id)
            {
                nodes[at] = new GraphNode(label, nodes[at].Detail, nodes[at].Tone);
            }

            return at;
        }

        at = nodes.Count;
        nodes.Add(new GraphNode(string.IsNullOrEmpty(label) ? id : label, group, tone));
        index[id] = at;
        return at;
    }

    /// <summary>
    /// The text inside a node's shape — <c>[..]</c>, <c>(..)</c>, <c>{..}</c>,
    /// <c>((..))</c>, <c>([..])</c>, <c>[[..]]</c>, <c>[(..)]</c>,
    /// <c>{{..}}</c>, <c>&gt;..]</c>, <c>[/../]</c>. Only the label matters;
    /// the shape is a drawing mermaid owns.
    /// </summary>
    private static string Shape(ReadOnlySpan<char> text, ref int pos)
    {
        char open = text[pos];
        char close = open switch { '(' => ')', '{' => '}', _ => ']' };
        int start = pos + 1;
        int depth = 1;

        pos++;
        while (pos < text.Length)
        {
            if (text[pos] == open)
            {
                depth++;
            }
            else if (text[pos] == close && --depth == 0)
            {
                break;
            }

            pos++;
        }

        if (pos >= text.Length)
        {
            return string.Empty;
        }

        ReadOnlySpan<char> content = text[start..pos];
        pos++;
        return Unwrap(content);
    }

    /// <summary>
    /// Strips what a label may carry around its text — <c>(..)</c>, quotes,
    /// <c>/../</c>, <c>**bold**</c> — and turns the line breaks a label uses
    /// into spaces, since a node draws one line.
    /// </summary>
    private static string Unwrap(ReadOnlySpan<char> text)
    {
        text = text.Trim();

        while (text.Length >= 2)
        {
            char pair = text[0] switch
            {
                '(' => ')',
                '[' => ']',
                '{' => '}',
                '/' => '/',
                '\\' => '\\',
                '"' => '"',
                '\'' => '\'',
                _ => '\0',
            };

            if (pair == '\0' || text[^1] != pair)
            {
                break;
            }

            text = text[1..^1].Trim();
        }

        while (text.Length > 1 && text[0] is '*' or '_' or '`')
        {
            text = text[1..];
        }

        while (text.Length > 0 && text[^1] is '*' or '_' or '`')
        {
            text = text[..^1];
        }

        string label = text.ToString();
        if (label.Length == 0)
        {
            return label;
        }

        return label
            .Replace("<br/>", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("<br />", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("<br>", " ", StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    /// <summary>
    /// A link between two nodes: <c>--&gt;</c>, <c>---</c>, <c>-.-&gt;</c>,
    /// <c>==&gt;</c>, <c>--x</c>, and their labelled forms
    /// (<c>-- yes --&gt;</c>, <c>--&gt;|yes|</c>). A graph draws an arrowhead
    /// and nothing else, so the label is read and dropped.
    /// </summary>
    private static bool Link(ReadOnlySpan<char> text, ref int pos, out bool both)
    {
        both = false;

        SkipSpace(text, ref pos);
        int start = pos;

        pos = ArrowEnd(text, pos);
        if (pos == start)
        {
            return false;
        }

        ReadOnlySpan<char> run = text[start..pos];

        // `A -- yes --> B`: the first run is only the head of a labelled link.
        if (run is "--" or "-." or "==")
        {
            while (pos < text.Length && !IsArrowChar(text[pos]))
            {
                pos++;
            }

            if (pos >= text.Length)
            {
                return false;
            }

            start = pos;
            pos = ArrowEnd(text, pos);
            run = text[start..pos];
        }

        // `-->|yes| B`: the label sits between two bars after the arrowhead.
        if (pos < text.Length && text[pos] == '|')
        {
            int close = text[(pos + 1)..].IndexOf('|');
            if (close < 0)
            {
                return false;
            }

            pos += close + 2;
        }

        both = run.Length > 1 && run[0] == '<';
        return true;
    }

    /// <summary>
    /// Where the run of arrow characters that starts at <paramref name="pos"/>
    /// ends. <c>--x</c> and <c>--o</c> take their head only after a dash, so a
    /// node called <c>orders</c> is not read as one.
    /// </summary>
    private static int ArrowEnd(ReadOnlySpan<char> text, int pos)
    {
        int start = pos;

        while (pos < text.Length && IsArrowChar(text[pos]))
        {
            pos++;
        }

        if (pos > start && text[pos - 1] is '-' or '=' && pos < text.Length && text[pos] is 'x' or 'o')
        {
            pos++;
        }

        return pos;
    }

    private static bool IsArrowChar(char c) => c is '-' or '.' or '=' or '<' or '>';

    private static bool IsId(char c) => char.IsLetterOrDigit(c) || c is '_' or '*';

    private static void SkipSpace(ReadOnlySpan<char> text, ref int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
        {
            pos++;
        }
    }

    /// <summary>
    /// <c>pie title Pets</c>, then <c>"Dogs" : 386</c> a line. The donut takes
    /// the values and the legend; the title has nowhere to go.
    /// </summary>
    private static MermaidDiagram? ParsePie(string[] lines, int header)
    {
        List<float> values = new();
        List<string> labels = new();

        for (int i = header + 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            int colon = line.LastIndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string label = Unwrap(line.AsSpan(0, colon));
            if (label.Length == 0)
            {
                continue;
            }

            if (!float.TryParse(line.AsSpan(colon + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
            {
                continue;
            }

            if (value <= 0)
            {
                continue;
            }

            labels.Add(label);
            values.Add(value);
        }

        if (values.Count == 0)
        {
            return null;
        }

        return new MermaidDiagram
        {
            Kind = MermaidKind.Pie,
            Values = [.. values],
            Labels = [.. labels],
        };
    }
}

/// <summary>
/// A decoded picture. It owns the native handle, so every path that stops
/// showing it must call <see cref="Release"/> inside a frame.
/// </summary>
internal sealed class ImageTexture
{
    public ulong Handle;
    public int Width;
    public int Height;
    public string? Source;
    public bool Failed;

    private Mutation<IconImage?>? _iconLoad;

    public bool Loaded => Handle != 0;

    public void Load(Ui ui, string path)
    {
        if (Source == path && (Loaded || Failed || _iconLoad is { IsRunning: true }))
        {
            return;
        }

        Release(ui);
        Source = path;

        if (IconFiles.IsIcon(path))
        {
            _iconLoad = new Mutation<IconImage?>(token => IconFiles.ReadAsync(path, token));
            _iconLoad.Run();
            return;
        }

        if (ui.LoadImage(path, out ulong texture, out int width, out int height))
        {
            Handle = texture;
            Width = width;
            Height = height;
        }
        else
        {
            Failed = true;
        }
    }

    public void Poll(Ui ui)
    {
        if (_iconLoad is not { } load)
        {
            return;
        }

        if (load.Latest is { } icon)
        {
            _iconLoad = null;
            load.Dispose();
            try
            {
                if (icon.Rgba is { } rgba)
                {
                    Width = icon.Width;
                    Height = icon.Height;
                    Handle = ui.CreateImage(Width, Height, rgba);
                }
                else if (icon.TempPath is { } temp)
                {
                    ui.LoadImage(temp, out Handle, out Width, out Height);
                }

                Failed = Handle == 0;
            }
            finally
            {
                icon.Dispose();
            }
        }
        else if (load.Error is not null || !load.IsRunning)
        {
            _iconLoad = null;
            load.Dispose();
            Failed = true;
        }
    }

    public void Dispose()
    {
        Mutation<IconImage?>? load = _iconLoad;
        _iconLoad = null;
        load?.Dispose();
        if (load?.Latest is { } icon)
        {
            icon.Dispose();
        }
    }

    /// Destroys the handle. Only call it from a frame that has not drawn this
    /// picture yet — the frame that did still refers to the handle.
    public void Release(Ui ui)
    {
        Dispose();
        if (Handle != 0)
        {
            ui.DestroyImage(Handle);
        }

        Handle = 0;
        Width = 0;
        Height = 0;
        Source = null;
        Failed = false;
    }
}

/// <summary>
/// A parsed CSV: a header row and a rectangle of cells. Every row is padded to
/// the widest one, so a cell is a single index into one array — a jagged model
/// would cost an object header per row, and a CSV can have a hundred thousand.
/// <para>
/// Rows past <see cref="MaxRows"/> and columns past <see cref="MaxColumns"/> are
/// dropped: the grid keeps a width for 32 columns, and nothing off screen can
/// be reached anyway. The footer reports both limits.
/// </para>
/// </summary>
internal sealed class CsvTable
{
    /// <summary>cui_grid.c stores one width per column, 32 at most.</summary>
    private const int MaxColumns = 32;
    private const int MaxRows = 100_000;

    // A cell further down than this does not decide how wide a column is: one
    // long note in row 300 should not push the other columns off screen.
    private const int WidthSample = 200;
    private const int WidthLimit = 80;

    // A column is numeric when every non-empty value in its first rows is one.
    private const int NumericSample = 500;

    private readonly string[] _headers;
    private readonly string[] _cells;     // RowCount * Columns, row-major
    private readonly bool[] _numeric;

    private CsvTable(string[] headers, string[] cells, bool[] numeric,
        int rows, int extraColumns, bool truncated)
    {
        _headers = headers;
        _cells = cells;
        _numeric = numeric;

        RowCount = rows;
        Columns = headers.Length;
        ExtraColumns = extraColumns;
        Truncated = truncated;
    }

    public int RowCount { get; }
    public int Columns { get; }
    public int ExtraColumns { get; }
    public bool Truncated { get; }

    public string Cell(int row, int column) => _cells[row * Columns + column];

    /// <summary>What the footer says about the table.</summary>
    public string Describe()
    {
        string rows = RowCount == 1 ? "1 row" : $"{RowCount:N0} rows";
        if (Truncated)
        {
            rows = "first " + rows;
        }

        string columns = ExtraColumns > 0
            ? $"{Columns} of {Columns + ExtraColumns} columns"
            : Columns == 1 ? "1 column" : $"{Columns} columns";

        return $"{rows} x {columns}";
    }

    /// <summary>The grid's columns: content-sized, sortable, numbers on the right.</summary>
    public GridColumn[] ToGridColumns()
    {
        GridColumn[] columns = new GridColumn[Columns];
        for (int column = 0; column < columns.Length; column++)
        {
            columns[column] = new GridColumn(_headers[column], Measure(column),
                _numeric[column] ? TextAlign.Right : TextAlign.Left,
                Sortable: true,
                Priority: column);
        }
        return columns;
    }

    /// <summary>
    /// Re-orders <paramref name="order"/> for a header click. Ties keep the file
    /// order, and blank cells sink to the bottom in both directions — a blank
    /// row at the top of a descending sort reads as a bug.
    /// </summary>
    public void Sort(int[] order, TableSort sort)
    {
        if ((uint)sort.Column >= (uint)Columns)
        {
            for (int row = 0; row < order.Length; row++)
            {
                order[row] = row;
            }

            return;
        }

        int column = sort.Column;
        bool descending = sort.Descending;
        double[]? numbers = _numeric[column] ? Numbers(column) : null;

        Array.Sort(order, (left, right) =>
        {
            int result;

            if (numbers is null)
            {
                string a = _cells[left * Columns + column];
                string b = _cells[right * Columns + column];

                // Decided before the direction flips: a blank cell is missing
                // data, not the smallest value, so it stays at the bottom.
                if (a.Length == 0 || b.Length == 0)
                {
                    return a.Length == b.Length ? left.CompareTo(right) : a.Length == 0 ? 1 : -1;
                }

                result = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                double a = numbers[left];
                double b = numbers[right];

                if (double.IsNaN(a) || double.IsNaN(b))
                {
                    return double.IsNaN(a) == double.IsNaN(b) ? left.CompareTo(right) : double.IsNaN(a) ? 1 : -1;
                }

                result = a.CompareTo(b);
            }

            if (result == 0)
            {
                return left.CompareTo(right);
            }

            return descending ? -result : result;
        });
    }

    // ---- parsing ----------------------------------------------------------

    public static CsvTable Parse(string text, CancellationToken token)
    {
        char delimiter = DetectDelimiter(text);
        List<string[]> rows = new(Math.Min(1024, text.Length / 32 + 1));
        List<string> fields = new(16);
        int position = 0;
        int totalColumns = 0;
        bool truncated = false;

        // A byte-order mark is not part of the first header name.
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            position = 1;
        }

        while (position < text.Length)
        {
            // Blank lines are spacing, not records.
            char c = text[position];
            if (c is '\r' or '\n')
            {
                position += c == '\r' && position + 1 < text.Length && text[position + 1] == '\n' ? 2 : 1;
                continue;
            }

            // rows[0] is the header, so this keeps MaxRows data rows.
            if (rows.Count > MaxRows)
            {
                truncated = true;
                break;
            }

            token.ThrowIfCancellationRequested();
            ParseRecord(text, ref position, delimiter, fields);

            if (fields.Count > totalColumns)
            {
                totalColumns = fields.Count;
            }

            // A cell past the grid's limit cannot be shown, so it is not kept.
            int width = Math.Min(fields.Count, MaxColumns);
            string[] row = new string[width];
            for (int i = 0; i < width; i++)
            {
                row[i] = fields[i];
            }

            rows.Add(row);
        }

        int columns = Math.Min(totalColumns, MaxColumns);
        int dataRows = Math.Max(0, rows.Count - 1);

        string[] headers = new string[columns];
        for (int column = 0; column < columns; column++)
        {
            string name = rows.Count > 0 && column < rows[0].Length ? rows[0][column] : string.Empty;
            headers[column] = name.Length > 0 ? name : $"Column {column + 1}";
        }

        // Ragged rows are padded, so a cell is one multiplication away.
        string[] cells = new string[dataRows * columns];
        for (int row = 0; row < dataRows; row++)
        {
            string[] source = rows[row + 1];
            int start = row * columns;
            for (int column = 0; column < columns; column++)
            {
                cells[start + column] = column < source.Length ? source[column] : string.Empty;
            }
        }

        int extra = Math.Max(0, totalColumns - MaxColumns);
        return new CsvTable(headers, cells, DetectNumeric(cells, dataRows, columns),
            dataRows, extra, truncated);
    }

    /// <summary>
    /// One record. A quoted field may hold the delimiter, a newline and a
    /// doubled quote; an unquoted one is trimmed, because <c>a, b, c</c> is how
    /// most hand-written files space their values. A quoted field keeps every
    /// space it was given.
    /// </summary>
    private static void ParseRecord(string text, ref int position, char delimiter, List<string> fields)
    {
        fields.Clear();

        while (true)
        {
            string field;

            if (position < text.Length && text[position] == '"')
            {
                position++;
                int start = position;
                StringBuilder? escaped = null;

                while (position < text.Length)
                {
                    if (text[position] != '"')
                    {
                        position++;
                        continue;
                    }

                    if (position + 1 < text.Length && text[position + 1] == '"')
                    {
                        escaped ??= new StringBuilder();
                        escaped.Append(text, start, position - start).Append('"');
                        position += 2;
                        start = position;
                        continue;
                    }

                    break;   // the closing quote
                }

                field = escaped is null
                    ? text[start..position]
                    : escaped.Append(text, start, position - start).ToString();

                if (position < text.Length)
                {
                    position++;   // the closing quote
                }

                while (position < text.Length && text[position] == ' ')
                {
                    position++;
                }
            }
            else
            {
                int start = position;
                while (position < text.Length
                    && text[position] != delimiter && text[position] is not ('\r' or '\n'))
                {
                    position++;
                }

                field = text[start..position].Trim();
            }

            fields.Add(field);

            if (position >= text.Length)
            {
                return;
            }

            if (text[position] == delimiter)
            {
                position++;
                continue;
            }

            // The record ends at the line break, which belongs to it.
            if (text[position] == '\r')
            {
                position++;
            }

            if (position < text.Length && text[position] == '\n')
            {
                position++;
            }

            return;
        }
    }

    /// <summary>
    /// The first line decides: the candidate that appears most often outside
    /// quotes wins, so a .tsv and the semicolon exports Excel writes in Europe
    /// both open without asking.
    /// </summary>
    private static char DetectDelimiter(string text)
    {
        int commas = 0, semicolons = 0, tabs = 0;
        bool quoted = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (quoted)
            {
                continue;
            }

            if (c is '\r' or '\n')
            {
                break;
            }

            switch (c)
            {
                case ',':
                    commas++;
                    break;
                case ';':
                    semicolons++;
                    break;
                case '\t':
                    tabs++;
                    break;
            }
        }

        if (tabs > commas && tabs >= semicolons)
        {
            return '\t';
        }

        if (semicolons > commas)
        {
            return ';';
        }

        return ',';
    }

    /// <summary>
    /// A column sorts as numbers when every non-empty value in its first rows
    /// parses as one. Sampling keeps a million-cell file from paying a second
    /// full pass for a preview; a stray word further down then sorts as
    /// missing, not as zero.
    /// </summary>
    private static bool[] DetectNumeric(string[] cells, int rows, int columns)
    {
        bool[] numeric = new bool[columns];
        int sample = Math.Min(rows, NumericSample);

        for (int column = 0; column < columns; column++)
        {
            bool any = false;
            bool ok = true;

            for (int row = 0; row < sample && ok; row++)
            {
                string cell = cells[row * columns + column];
                if (cell.Length == 0)
                {
                    continue;
                }

                any = true;
                ok = double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
            }

            numeric[column] = any && ok;
        }

        return numeric;
    }

    private double[] Numbers(int column)
    {
        double[] numbers = new double[RowCount];
        for (int row = 0; row < RowCount; row++)
        {
            string cell = _cells[row * Columns + column];
            numbers[row] = cell.Length > 0
                && double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    ? value
                    : double.NaN;
        }
        return numbers;
    }

    private float Measure(int column)
    {
        float width = TextWidth(_headers[column]);
        int sample = Math.Min(RowCount, WidthSample);

        for (int row = 0; row < sample; row++)
        {
            string cell = _cells[row * Columns + column];
            if (cell.Length > WidthLimit)
            {
                continue;
            }

            float candidate = TextWidth(cell);
            if (candidate > width)
            {
                width = candidate;
            }
        }

        // Points: 7.2 for an ASCII glyph, a double for CJK, plus the cell pads
        // and the sort chevron the header reserves on the right.
        return Math.Clamp(width + 46f, 84f, 280f);
    }

    private static float TextWidth(string text)
    {
        float width = 0f;
        for (int i = 0; i < text.Length && i < WidthLimit; i++)
        {
            width += char.IsAscii(text[i]) ? 7.2f : 13.5f;
        }

        return width;
    }
}

internal struct InspectDrawResult
{
    public bool ErrorChanged;
    public string? Error;
    public string? Notice;
    public bool FooterDirty;
    public string? NavigateTo;
}

/// <summary>
/// Git history, the commit detail and changed-file tree, commit diffs and
/// blame. All reads run through Mutation; the panel keeps the selection and
/// filter state between frames.
/// </summary>
internal sealed class HistoryBrowser : IDisposable
{
    private const float MaxCommitMessageHeight = 180f;

    private static readonly GridColumn[] CommitFileTreeColumns = [new("File", Width: 0, TextAlign.Left)];

    private readonly FileApp _app;
    private HistoryEntry[]? _historyEntries;
    private BranchList? _branches;
    private int _branchIndex;
    private string _historyFilter = "";
    private bool _historyRelevantOnly = true;
    private string? _historyFilterApplied;
    private bool _historyRelevantApplied;
    private HistoryEntry[]? _filteredSource;
    private HistoryEntry[] _filteredEntries = [];
    private Commit[] _graphCommits = [];
    private int _historySelected = -1;
    private bool _historyFailed;
    private CommitDetail? _commitDetail;
    private string? _commitDetailHash;
    private bool _commitDetailFailed;
    private string? _commitMessageMarkdown;
    private string _commitMessageScrollId = "commit-message";
    private string _commitMessageMdId = "commit-message-md";
    private float _commitMessageHeight;
    private int _commitFileSelected = -1;
    private string _commitFileFilter = "";
    private CommitFile[] _filteredFiles = [];
    private CommitDetail? _filteredFilesSource;
    private string? _commitFileFilterApplied;
    private TreeNode[] _commitTreeNodes = [];
    private CommitTreeItem[] _commitTreeItems = [];
    private int[] _commitTreeByFile = [];
    private int _commitTreeRoot = -1;
    private int _commitFileCursor = -1;
    private TableSort _commitTreeSort = new(-1, false);
    private TreeTableRow? _commitTreeRow;
    private string _commitTreeId = "commit-files";
    private CommitFileDiff? _commitDiff;
    private int _commitDiffCursor;
    private string? _repoRoot;
    private bool _isGitFolder;
    private string _blameTitle = "";
    private BlameData? _blame;
    private int _blameSelected = -1;
    private bool _blameFailed;
    private Mutation<BlameData>? _blameLoad;
    private Mutation<HistoryResult>? _historyLoad;
    private Mutation<FolderRepository?>? _folderLoad;
    private Mutation<CommitDetail>? _commitDetailLoad;
    private Mutation<CommitFileDiff>? _commitDiffLoad;

    public HistoryBrowser(FileApp app)
    {
        _app = app;
    }

    public bool IsGitFolder { get => _isGitFolder; set => _isGitFolder = value; }

    public string BlameTitle => _blameTitle;

    public string? RepoRoot => _repoRoot;

    public CommitFileDiff? CommitDiff => _commitDiff;

    public bool FocusHistoryFilter { get; set; }

    public void ResetForOpen()
    {
        _blameLoad?.Dispose();
        _blameLoad = null;
        _historyLoad?.Dispose();
        _historyLoad = null;
        _folderLoad?.Dispose();
        _folderLoad = null;
        _commitDetailLoad?.Dispose();
        _commitDetailLoad = null;
        _commitDiffLoad?.Dispose();
        _commitDiffLoad = null;

        _blame = null;
        _blameSelected = -1;
        _blameFailed = false;
        _historyEntries = null;
        _branches = null;
        _branchIndex = 0;
        _historyFilter = "";
        _historyFilterApplied = null;
        _historyRelevantApplied = false;
        _filteredSource = null;
        _filteredEntries = [];
        _graphCommits = [];
        _historySelected = -1;
        _historyFailed = false;
        _commitDetail = null;
        _commitDetailHash = null;
        _commitDetailFailed = false;
        _commitMessageMarkdown = null;
        _commitMessageHeight = 0;
        _commitFileSelected = -1;
        _commitFileFilter = "";
        _filteredFiles = [];
        _filteredFilesSource = null;
        _commitFileFilterApplied = null;
        ClearCommitFileTree();
        _commitDiff = null;
        _commitDiffCursor = 0;
        _repoRoot = null;
        _isGitFolder = false;
        _blameTitle = "";
    }

    public void OnFileSaved()
    {
        _blame = null;
        _blameSelected = -1;
        _historyEntries = null;
        _historySelected = -1;
    }

    public void Poll()
    {
        PollBlame();
        PollHistory();
        PollFolder();
        PollCommitDetail();
        PollCommitDiff();
    }

    public void Dispose()
    {
        _blameLoad?.Dispose();
        _historyLoad?.Dispose();
        _folderLoad?.Dispose();
        _commitDetailLoad?.Dispose();
        _commitDiffLoad?.Dispose();
    }

    public void EnsureBlame()
    {
        if (_blame is not null || _blameLoad is not null || _blameFailed
            || _app.DocumentPath is not { } path || !_app.GitStatus.Tracked)
        {
            return;
        }

        _blameLoad = new Mutation<BlameData>(token => Git.ReadBlameAsync(path, token)) { Name = "blame" };
        _blameLoad.Run();
    }

    public void EnsureHistory()
    {
        if (_historyEntries is not null || _historyLoad is not null || _historyFailed
            || _app.DocumentPath is not { } path || !(_app.GitStatus.Tracked || _isGitFolder))
        {
            return;
        }

        _historyLoad = new Mutation<HistoryResult>(token => Git.ReadHistoryAsync(path, null, token)) { Name = "history" };
        _historyLoad.Run();
    }

    public void LoadFolder(string path)
    {
        _folderLoad = new Mutation<FolderRepository?>(token => Git.ReadFolderAsync(path, token))
        { Name = "folder" };
        _folderLoad.Run();
    }

    public void ShowBlame()
    {
        if (_app.Mode is ViewMode.Blame)
        {
            return;
        }

        if (_app.DocumentPath is { } path)
        {
            _app.RememberPage(path, _app.Mode);
        }

        if (_blameTitle.Length > 0)
        {
            _blame = null;
            _blameSelected = -1;
        }

        _blameFailed = false;
        _app.Mode = ViewMode.Blame;
        _blameTitle = "";
        _app.ClearFooter();
        EnsureBlame();
    }

    public void ShowHistory()
    {
        if (_app.Mode is ViewMode.History)
        {
            return;
        }

        if (_app.DocumentPath is { } path)
        {
            _app.RememberPage(path, _app.Mode);
        }

        _historyFailed = false;
        _app.Mode = ViewMode.History;
        _blameTitle = "";
        _app.ClearFooter();
        EnsureHistory();
    }

    public void DrawBlame(Ui ui)
    {
        if (_blame is not { } blame)
        {
            if (_blameFailed)
            {
                ui.Secondary(_app.ErrorText ?? "Could not load blame.");
                return;
            }
            if (_blameLoad is null && !_app.GitStatus.Tracked)
            {
                ui.Secondary(_app.ErrorText ?? "This file is not tracked by Git.");
                return;
            }

            EnsureBlame();
            using (ui.Column(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
            {
                ui.Spinner(28);
                ui.Secondary(_app.ErrorText ?? "Loading blame...");
            }
            return;
        }

        using (ui.Column(new Box { Gap = 8, Height = Size.Fill }))
        {
            if (_blameSelected >= 0 && _blameSelected < blame.Commits.Length)
            {
                BlameCommit commit = blame.Commits[_blameSelected];
                using (ui.Card(new Card { Width = Size.Fill, Pad = 10, Gap = 4 }))
                {
                    ui.Text($"{ShortHash(commit.Hash)} · {commit.Author}", new TextOpts { Size = 13, NoWrap = true });
                    ui.Secondary(commit.Summary);
                    ui.Muted(commit.Time > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(commit.Time).LocalDateTime.ToString("g")
                        : "Uncommitted");
                }
            }

            BlameResult result = ui.Blame("blame", blame.Lines, blame.LineCommit, blame.Commits,
                new BlameOpts
                {
                    Width = Size.Fill,
                    Height = MathF.Max(220f, ui.ViewportSize().Y - (_blameSelected >= 0 ? 190f : 120f)),
                    Lang = _app.Language,
                    Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                });
            if (result.Clicked >= 0 && result.Clicked < blame.Commits.Length)
            {
                _blameSelected = result.Clicked;
                _app.ClearFooter();
            }
        }
    }

    public void DrawHistory(Ui ui)
    {
        if (_historyEntries is null && _historyFailed)
        {
            ui.Secondary(_app.ErrorText ?? "Could not load Git history.");
            return;
        }
        if (_historyEntries is null && _historyLoad is null && !(_app.GitStatus.Tracked || _isGitFolder))
        {
            ui.Secondary(_app.ErrorText ?? "This path is not in a Git repository.");
            return;
        }

        if (_historyEntries is null)
        {
            EnsureHistory();
        }

        float viewportHeight = ui.ViewportSize().Y;
        using (ui.Column(new Box { Gap = 8, PadX = 8, Height = Size.Fill }))
        {
            if (_branches is { Items.Length: > 0 } branches)
            {
                using (ui.Row(new Box { Gap = 8, Align = Align.Center, Wrap = false, Height = Size.Fit }))
                {
                    ui.Icon(Icons.GitBranch, 14, Color.TextMuted);

                    using (StyleScope style = ui.OverrideStyle())
                    {
                        style[Token.SurfaceRaised] = Color.Rgba(0x2A2A28E0);
                        if (ui.Select("history-branch", branches.Names, ref _branchIndex, new SelectOpts
                        {
                            Width = Size.Px(230),
                            Searchable = true,
                            Placeholder = "Select branch",
                            Disabled = _historyLoad is { IsRunning: true },
                        }))
                        {
                            ReloadHistoryForBranch();
                            return;
                        }

                    }
                    bool focusFilter = FocusHistoryFilter;
                    InputResult filterResult = ui.Search("history-filter", ref _historyFilter, new InputOpts
                    {
                        Placeholder = "Filter commits (message, author, hash)",
                        Width = Size.Fill,
                        Clearable = true,
                        AutoFocus = focusFilter,
                    });
                    FocusHistoryFilter = false;
                    if (filterResult.Changed)
                    {
                        ApplyHistoryFilterChange();
                    }

                    bool relevantChanged = ui.Switch("##relevant", ref _historyRelevantOnly);
                    ui.Tooltip("Relevant only");
                    if (relevantChanged)
                    {
                        ApplyHistoryFilterChange();
                    }
                }
            }

            if (_historyEntries is not { } entries)
            {
                using (ui.Column(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
                {
                    ui.Spinner(28);
                    ui.Secondary(_app.ErrorText ?? "Loading history...");
                }
                return;
            }

            EnsureFilteredHistory();
            if (_filteredEntries.Length > 0
                && (_historySelected < 0 || _historySelected >= _filteredEntries.Length))
            {
                _historySelected = 0;
                ResetHistoryDetail();
            }
            EnsureCommitDetail();

            if (_filteredEntries.Length == 0)
            {
                ui.Secondary(entries.Length == 0
                    ? "No commits for this path."
                    : "No commits match this filter.");
                return;
            }

            float graphHeight = MathF.Max(140f, MathF.Min(340f, viewportHeight * 0.34f));
            int previousSelection = _historySelected;
            CommitGraphResult graph = ui.CommitGraph("history", _graphCommits, ref _historySelected,
                new CommitGraphOpts
                {
                    Width = Size.Fill,
                    Height = graphHeight,
                });
            int nextSelection = _historySelected;
            if (graph.Clicked >= 0 && graph.Clicked < _graphCommits.Length)
            {
                nextSelection = graph.Clicked;
            }
            if (graph.Activated >= 0 && graph.Activated < _graphCommits.Length)
            {
                nextSelection = graph.Activated;
            }
            if (nextSelection != previousSelection)
            {
                _historySelected = nextSelection;
                ResetHistoryDetail();
                EnsureCommitDetail();
            }

            HistoryEntry selectedEntry = _filteredEntries[_historySelected];
            Commit commit = selectedEntry.Commit;
            using (ui.Card(new() { Width = Size.Fill, Pad = 8, Gap = 2 }))
            {
                using (ui.Row(new Box { Gap = 8, Align = Align.Center, Height = Size.Fit }))
                {
                    ui.Icon(selectedEntry.IsWorkingTree ? Icons.Pencil : Icons.GitBranch, 14, selectedEntry.IsWorkingTree ? Color.Success : Color.TextMuted);
                    ui.Text(selectedEntry.Subtitle, new TextOpts { Size = 12, Color = selectedEntry.IsWorkingTree ? Color.Success : Color.TextSecondary, NoWrap = true });
                    if (!selectedEntry.TouchesTarget)
                    {
                        ui.Badge("outside path", new BadgeOpts { Size = ControlSize.Sm, Tone = Tone.Neutral });
                    }
                    ui.Spacer();
                    if (ui.IconButton(Icons.Hash, new()
                    {
                        Size = ControlSize.Sm,
                        Variant = ButtonVariant.Ghost,
                        Tooltip = selectedEntry.IsWorkingTree ? "Working tree has no commit ID" : "Copy commit ID",
                        Disabled = selectedEntry.IsWorkingTree || string.IsNullOrEmpty(commit.Hash),
                    }))
                    {
                        ui.SetClipboard(commit.Hash ?? string.Empty);
                        _app.NoticeText = "Commit ID copied";
                        _app.ClearFooter();
                    }
                    if (ui.IconButton(Icons.Copy, new()
                    {
                        Size = ControlSize.Sm,
                        Variant = ButtonVariant.Ghost,
                        Tooltip = "Copy commit message",
                        Disabled = selectedEntry.IsWorkingTree
                    }))
                    {
                        string messageToCopy = DetailMatchesEntry(_commitDetail, selectedEntry)
                            && _commitMessageMarkdown is { Length: > 0 } fullMessage
                                ? fullMessage
                                : commit.Message ?? string.Empty;
                        ui.SetClipboard(messageToCopy);
                        _app.NoticeText = "Commit message copied";
                        _app.ClearFooter();
                    }
                }
                if (commit.Refs is { Length: > 0 } refs)
                {
                    ui.Muted(refs);
                }

                if (DetailMatchesEntry(_commitDetail, selectedEntry)
                    && _commitMessageMarkdown is { } markdown
                    && !selectedEntry.IsWorkingTree)
                {
                    ui.Separator();

                    float messageHeight = _commitMessageHeight > 0
                        ? MathF.Min(MaxCommitMessageHeight, MathF.Max(16f, _commitMessageHeight + 2f))
                        : MathF.Min(MaxCommitMessageHeight, 16f);
                    using (ui.Scroll(new ScrollOpts
                    {
                        Id = _commitMessageScrollId,
                        Width = Size.Fill,
                        Height = Size.Px(messageHeight),
                        FadeEdges = true,
                    }))
                    using (ui.Box(new Box { Width = Size.Fill, Height = Size.Fill }))
                    {
                        MarkdownResult markdownResult = ui.Markdown(_commitMessageMdId, markdown, new MarkdownOpts
                        {
                            Width = Size.Fill,
                            Size = 12,
                            Compact = true,
                        });
                        _commitMessageHeight = markdownResult.Height;
                    }
                }
            }

            if (_commitDetail is not { } detail || !DetailMatchesEntry(detail, selectedEntry))
            {
                if (_commitDetailFailed)
                {
                    ui.Secondary(_app.ErrorText ?? "Could not load the changed files.");
                    return;
                }

                using (ui.Row(new Box { Gap = 8, Align = Align.Center, Height = Size.Fit }))
                {
                    ui.Spinner(18);
                    ui.Secondary(_app.ErrorText ?? "Loading changed files...");
                }
                return;
            }

            if (detail.Files.Length == 0)
            {
                ui.Secondary(selectedEntry.IsWorkingTree
                    ? "No working tree changes."
                    : "This commit changed no files in the repository.");
                return;
            }

            EnsureFilteredFiles();
            using (ui.Card(new() { Dir = Dir.Row, Width = Size.Fill, Pad = 8, Gap = 8 }))
            {
                ui.Icon(Icons.FileText, 14, Color.TextMuted);
                ui.Text(_filteredFiles.Length == detail.Files.Length
                    ? $"{detail.Files.Length:N0} files"
                    : $"{_filteredFiles.Length:N0} of {detail.Files.Length:N0} files", new TextOpts { Size = 12, NoWrap = true });

                ui.Muted("Double-click to diff · Ctrl+C copies path");

                ui.Spacer();

                if (ui.Search("commit-file-filter", ref _commitFileFilter, new InputOpts
                {
                    Placeholder = "Filter files by path",
                    Width = Size.Fill,
                    Size = ControlSize.Sm,
                    Clearable = true,
                }).Changed)
                {
                    EnsureFilteredFiles();
                    SelectCommitFile(_filteredFiles.Length > 0 ? 0 : -1);
                }
            }

            if (_filteredFiles.Length == 0)
            {
                ui.Secondary("No files match this filter.");
                return;
            }

            CommitFile? selectedFile = _commitFileSelected >= 0 && _commitFileSelected < _filteredFiles.Length
                ? _filteredFiles[_commitFileSelected]
                : null;
            if (selectedFile is { } copyFile && _repoRoot is { } copyRoot && !ui.WantsKeyboard
                && ui.Shortcut(KeyMods.Primary, Key.C))
            {
                string fullPath = Path.Combine(copyRoot, copyFile.Path.Replace('/', Path.DirectorySeparatorChar));
                ui.SetClipboard(fullPath);
                _app.NoticeText = "Path copied";
                _app.ClearFooter();
            }

            _commitTreeRow ??= DrawCommitTreeRow;
            int openDiff = -1;
            TreeTableEvents treeEvents = ui.TreeTable(
                _commitTreeId, CommitFileTreeColumns, _commitTreeNodes, _commitTreeRow,
                ref _commitTreeSort, ref _commitFileCursor,
                new TreeTableOpts
                {
                    Width = Size.Fill,
                    Height = Size.Fill,
                    RowHeight = 28,
                    Root = _commitTreeRoot,
                    Guides = true,
                });

            if (treeEvents.SelectionChanged)
            {
                _commitFileSelected = SelectedCommitFile();
            }

            if (treeEvents.Activated >= 0 && treeEvents.Activated < _commitTreeItems.Length)
            {
                CommitTreeItem activated = _commitTreeItems[treeEvents.Activated];
                if (activated.FileIndex >= 0)
                {
                    _commitFileSelected = activated.FileIndex;
                    openDiff = activated.FileIndex;
                }
                else
                {
                    TreeNode node = _commitTreeNodes[treeEvents.Activated];
                    node.Flags ^= TreeNodeFlags.Open;
                    _commitTreeNodes[treeEvents.Activated] = node;
                }
            }

            if (openDiff >= 0 && openDiff < _filteredFiles.Length)
            {
                OpenCommitFileDiff(_filteredFiles[openDiff]);
            }
        }
    }

    public void DrawCommitDiff(Ui ui)
    {
        if (_commitDiff is not { } diff)
        {
            using (ui.Column(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
            {
                ui.Spinner(28);
                ui.Secondary(_app.ErrorText ?? "Loading commit diff...");
            }
            return;
        }

        string language = FileKinds.LangOf(diff.Path);
        _app.SetDiff(ui.DiffView("commit-diff", diff.OldText, diff.NewText, ref _commitDiffCursor,
            new DiffOpts
            {
                Height = -1,
                Language = language == "text" ? null : language,
                OldTitle = diff.OldTitle,
                NewTitle = diff.NewTitle,
            }));
    }

    public string BuildFooter()
    {
        if (_app.Mode is ViewMode.Blame)
        {
            return _blame is { } blame ? $"{blame.Lines.Length:N0} lines · {blame.Commits.Length:N0} commits" : "Loading blame...";
        }

        if (_app.Mode is ViewMode.History)
        {
            if (_filteredEntries.Length > 0)
            {
                return $"{_filteredEntries.Length:N0} commits";
            }
            if (_historyEntries is { Length: > 0 } entries)
            {
                return $"{entries.Length:N0} commits - no filter matches";
            }
            return _historyLoad is not null || _historyEntries is null && !_historyFailed
                ? "Loading history..."
                : "No commits";
        }

        if (_app.Mode is ViewMode.CommitDiff)
        {
            return _commitDiff is { } diff ? $"{RevisionLabel(diff.Hash)} - {diff.Path}" : "Loading commit diff...";
        }
        return string.Empty;
    }

    private void PollBlame()
    {
        if (_blameLoad is not { } load)
        {
            return;
        }

        if (load.Latest is { } blame)
        {
            _blame = blame;
            _blameSelected = -1;
            _blameFailed = false;
            _blameLoad = null;
            load.Dispose();
            _app.ClearFooter();
        }
        else if (load.Error is { } error)
        {
            _app.ErrorText = FileLabels.Describe(error);
            _blameFailed = true;
            _blameLoad = null;
            load.Dispose();
        }
    }

    private void PollHistory()
    {
        if (_historyLoad is not { } load)
        {
            return;
        }

        if (load.Latest is { } result)
        {
            _historyLoad = null;
            load.Dispose();
            ApplyHistoryResult(result.Root, result.Entries, result.Branches, result.BranchIndex);
        }
        else if (load.Error is { } error)
        {
            _app.ErrorText = FileLabels.Describe(error);
            _historyFailed = true;
            _historyLoad = null;
            load.Dispose();
        }
    }

    private void PollFolder()
    {
        if (_folderLoad is not { } load)
        {
            return;
        }

        if (load.Latest is { } folder)
        {
            _folderLoad = null;
            load.Dispose();
            _isGitFolder = true;
            _app.GitStatus = new GitInfo(true, false);
            _app.Mode = ViewMode.History;
            ApplyHistoryResult(folder.Root, folder.Entries, folder.Branches, folder.BranchIndex);
        }
        else if (load.Error is not null || !load.IsRunning)
        {
            _folderLoad = null;
            load.Dispose();
            _isGitFolder = false;
            _app.Mode = ViewMode.Info;
            _app.ClearFooter();
        }
    }

    private void PollCommitDetail()
    {
        if (_commitDetailLoad is not { } load)
        {
            return;
        }

        if (load.Latest is { } detail)
        {
            _commitDetail = detail;
            _commitDetailHash = detail.Hash;
            _commitDetailFailed = false;
            _commitMessageMarkdown = detail.Body.Length > 0
                ? detail.Message + "\n\n" + detail.Body
                : detail.Message;
            _commitMessageScrollId = "commit-message:" + detail.Hash;
            _commitMessageMdId = "commit-message-md:" + detail.Hash;
            _commitMessageHeight = 0;
            _filteredFilesSource = null;
            _commitFileFilterApplied = null;
            _commitTreeId = "commit-files:" + detail.Hash;
            EnsureFilteredFiles();
            SelectCommitFile(_filteredFiles.Length > 0 ? 0 : -1);
            _commitDetailLoad = null;
            load.Dispose();
        }
        else if (load.Error is { } error)
        {
            _app.ErrorText = FileLabels.Describe(error);
            _commitDetailFailed = true;
            _commitDetailLoad = null;
            load.Dispose();
        }
    }

    private void PollCommitDiff()
    {
        if (_commitDiffLoad is not { } load)
        {
            return;
        }

        if (load.Latest is { } diff)
        {
            _commitDiff = diff;
            _commitDiffLoad = null;
            load.Dispose();
            _app.ClearFooter();
        }
        else if (load.Error is { } error)
        {
            _app.ErrorText = FileLabels.Describe(error);
            _commitDiffLoad = null;
            load.Dispose();
        }
    }

    private void ApplyHistoryResult(string root, HistoryEntry[] entries, BranchList branches, int branchIndex)
    {
        _repoRoot = root;
        _historyEntries = entries;
        _branches = branches;
        _branchIndex = branchIndex;
        _historyFailed = false;
        _historyFilterApplied = null;
        _filteredSource = null;
        _filteredEntries = [];
        _graphCommits = [];
        _historySelected = -1;
        ResetHistoryDetail();
        EnsureFilteredHistory();
        if (_filteredEntries.Length > 0)
        {
            _historySelected = 0;
            EnsureCommitDetail();
        }
        _app.ClearFooter();
    }

    private void ResetHistoryDetail()
    {
        _commitDetail = null;
        _commitDetailHash = null;
        _commitDetailFailed = false;
        _commitMessageMarkdown = null;
        _commitMessageHeight = 0;
        _commitFileSelected = -1;
        _filteredFiles = [];
        _filteredFilesSource = null;
        _commitFileFilterApplied = null;
        ClearCommitFileTree();
        _commitDetailLoad?.Dispose();
        _commitDetailLoad = null;
    }

    private void EnsureFilteredFiles()
    {
        if (_commitDetail is not { } detail)
        {
            _filteredFiles = [];
            _filteredFilesSource = null;
            _commitFileFilterApplied = null;
            ClearCommitFileTree();
            return;
        }

        if (ReferenceEquals(_filteredFilesSource, detail)
            && string.Equals(_commitFileFilterApplied, _commitFileFilter, StringComparison.Ordinal))
        {
            return;
        }

        string filter = _commitFileFilter.Trim();
        if (filter.Length == 0)
        {
            _filteredFiles = detail.Files;
        }
        else
        {
            List<CommitFile> matches = new();
            foreach (CommitFile file in detail.Files)
            {
                if (file.Path.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(file);
                }
            }
            _filteredFiles = [.. matches];
        }

        _filteredFilesSource = detail;
        _commitFileFilterApplied = _commitFileFilter;
        BuildCommitFileTree();
    }

    private void ClearCommitFileTree()
    {
        _commitTreeNodes = [];
        _commitTreeItems = [];
        _commitTreeByFile = [];
        _commitTreeRoot = -1;
        _commitFileCursor = -1;
        _commitTreeSort = new(-1, false);
    }

    private void BuildCommitFileTree()
    {
        List<TreeNode> nodes = new(_filteredFiles.Length + 8);
        List<CommitTreeItem> items = new(_filteredFiles.Length + 8);
        List<int> lastChild = new(_filteredFiles.Length + 8);
        Dictionary<string, int> folders = new(StringComparer.Ordinal);
        int[] byFile = new int[_filteredFiles.Length];
        int root = -1;
        int lastTop = -1;

        for (int fileIndex = 0; fileIndex < _filteredFiles.Length; fileIndex++)
        {
            CommitFile file = _filteredFiles[fileIndex];
            int parent = -1;
            int start = 0;
            while (true)
            {
                int slash = file.Path.IndexOf('/', start);
                if (slash < 0)
                {
                    break;
                }

                string key = file.Path[..slash];
                if (!folders.TryGetValue(key, out int dirNode))
                {
                    dirNode = AddCommitTreeNode(
                        nodes, items, lastChild, file.Path[start..slash], string.Empty, -1, parent,
                        isFolder: true, ref root, ref lastTop);
                    folders.Add(key, dirNode);
                }

                parent = dirNode;
                start = slash + 1;
            }

            string name = start < file.Path.Length ? file.Path[start..] : file.Path;
            int fileNode = AddCommitTreeNode(
                nodes, items, lastChild, name, file.Status, fileIndex, parent,
                isFolder: false, ref root, ref lastTop);
            byFile[fileIndex] = fileNode;
        }

        _commitTreeNodes = [.. nodes];
        _commitTreeItems = [.. items];
        _commitTreeByFile = byFile;
        _commitTreeRoot = root;
        _commitFileCursor = -1;
    }

    private static int AddCommitTreeNode(
        List<TreeNode> nodes, List<CommitTreeItem> items, List<int> lastChild,
        string name, string status, int fileIndex, int parent, bool isFolder,
        ref int root, ref int lastTop)
    {
        int index = nodes.Count;
        TreeNode node = TreeNode.Detached;
        node.Parent = parent;
        if (isFolder)
        {
            node.Flags = TreeNodeFlags.HasChildren | TreeNodeFlags.Open;
        }

        nodes.Add(node);
        items.Add(new CommitTreeItem(name, status, fileIndex));
        lastChild.Add(-1);

        if (parent < 0)
        {
            if (lastTop >= 0)
            {
                TreeNode previous = nodes[lastTop];
                previous.NextSibling = index;
                nodes[lastTop] = previous;
            }
            else
            {
                root = index;
            }

            lastTop = index;
            return index;
        }

        TreeNode parentNode = nodes[parent];
        int last = lastChild[parent];
        if (last < 0)
        {
            parentNode.FirstChild = index;
        }
        else
        {
            TreeNode previous = nodes[last];
            previous.NextSibling = index;
            nodes[last] = previous;
        }

        nodes[parent] = parentNode;
        lastChild[parent] = index;
        return index;
    }

    private void SelectCommitFile(int fileIndex)
    {
        _commitFileSelected = fileIndex;
        int nodeIndex = fileIndex >= 0 && fileIndex < _commitTreeByFile.Length
            ? _commitTreeByFile[fileIndex]
            : -1;
        for (int i = 0; i < _commitTreeNodes.Length; i++)
        {
            TreeNode node = _commitTreeNodes[i];
            if (i == nodeIndex)
            {
                node.Flags |= TreeNodeFlags.Selected;
            }
            else
            {
                node.Flags &= ~TreeNodeFlags.Selected;
            }

            _commitTreeNodes[i] = node;
        }

        _commitFileCursor = nodeIndex >= 0 ? nodeIndex : _commitTreeRoot;
    }

    private int SelectedCommitFile()
    {
        for (int i = 0; i < _commitTreeNodes.Length; i++)
        {
            if ((_commitTreeNodes[i].Flags & TreeNodeFlags.Selected) == 0)
            {
                continue;
            }

            int fileIndex = _commitTreeItems[i].FileIndex;
            if (fileIndex >= 0)
            {
                return fileIndex;
            }
        }

        return -1;
    }

    private void DrawCommitTreeRow(Ui ui, int node, int depth)
    {
        if ((uint)node >= (uint)_commitTreeItems.Length)
        {
            return;
        }

        CommitTreeItem item = _commitTreeItems[node];
        bool isFile = item.FileIndex >= 0;
        ui.TreeTableName(item.Name, isFile ? Icons.File : Icons.Folder);
        if (isFile)
        {
            ui.Spacer();
            ui.Badge(item.Status, new BadgeOpts { Size = ControlSize.Sm, Tone = CommitFileTone(item.Status) });
        }
    }

    private void EnsureFilteredHistory()
    {
        if (_historyEntries is not { } entries)
        {
            _filteredEntries = [];
            _graphCommits = [];
            _filteredSource = null;
            _historyFilterApplied = null;
            return;
        }

        if (ReferenceEquals(_filteredSource, entries)
            && _historyRelevantApplied == _historyRelevantOnly
            && string.Equals(_historyFilterApplied, _historyFilter, StringComparison.Ordinal))
        {
            return;
        }

        List<HistoryEntry> filtered = new();
        List<int> original = new();
        for (int i = 0; i < entries.Length; i++)
        {
            HistoryEntry entry = entries[i];
            Commit commit = entry.Commit;
            bool relevant = !_historyRelevantOnly || entry.TouchesTarget;
            bool matches = string.IsNullOrWhiteSpace(_historyFilter)
                || Matches(commit.Message) || Matches(commit.Author) || Matches(commit.Hash)
                || Matches(commit.Date) || Matches(commit.Refs);
            if (relevant && matches)
            {
                filtered.Add(entry);
                original.Add(i);
            }
        }

        int[] map = new int[entries.Length];
        Array.Fill(map, -1);
        for (int i = 0; i < original.Count; i++)
        {
            map[original[i]] = i;
        }

        Commit[] graphCommits = new Commit[filtered.Count];
        for (int i = 0; i < filtered.Count; i++)
        {
            Commit source = filtered[i].Commit;
            int[] sourceParents = source.Parent ?? [];
            int[] parents = new int[sourceParents.Length];
            for (int p = 0; p < sourceParents.Length; p++)
            {
                // A filtered-out parent attaches to its nearest visible
                // ancestor so the CommitGraph lanes stay connected.
                int walk = sourceParents[p];
                int guard = 0;
                while (walk >= 0 && walk < entries.Length && map[walk] < 0 && guard++ < entries.Length)
                {
                    int[] next = entries[walk].Commit.Parent ?? [];
                    walk = next.Length > 0 ? next[0] : -1;
                }
                parents[p] = walk >= 0 && walk < entries.Length ? map[walk] : -1;
            }

            graphCommits[i] = new Commit
            {
                Hash = source.Hash,
                Message = source.Message,
                Author = source.Author,
                Date = source.Date,
                Refs = source.Refs,
                Parent = parents,
            };
        }

        _filteredEntries = [.. filtered];
        _graphCommits = graphCommits;
        _filteredSource = entries;
        _historyFilterApplied = _historyFilter;
        _historyRelevantApplied = _historyRelevantOnly;

        bool Matches(string? value) =>
            value is not null && value.Contains(_historyFilter, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyHistoryFilterChange()
    {
        _historyFilterApplied = null;
        EnsureFilteredHistory();
        _historySelected = _filteredEntries.Length > 0 ? 0 : -1;
        ResetHistoryDetail();
        if (_historySelected >= 0)
        {
            EnsureCommitDetail();
        }
        _app.ClearFooter();
    }

    private void ReloadHistoryForBranch()
    {
        if (_branches is not { } branches || _app.DocumentPath is not { } path
            || (uint)_branchIndex >= (uint)branches.Items.Length)
        {
            return;
        }

        string branchRef = branches.Items[_branchIndex].Ref;
        _historyLoad?.Dispose();
        _historyEntries = null;
        _filteredEntries = [];
        _graphCommits = [];
        _filteredSource = null;
        _historyFilterApplied = null;
        _historySelected = -1;
        _historyFailed = false;
        ResetHistoryDetail();
        _historyLoad = new Mutation<HistoryResult>(
            token => Git.ReadHistoryAsync(path, branchRef, token))
        { Name = "history" };
        _historyLoad.Run();
        _app.ClearFooter();
    }

    private void EnsureCommitDetail()
    {
        EnsureFilteredHistory();
        if (_historySelected < 0 || _historySelected >= _filteredEntries.Length || _app.DocumentPath is not { } path)
        {
            return;
        }

        HistoryEntry entry = _filteredEntries[_historySelected];
        string? key = entry.IsWorkingTree ? Git.WorkingTreeHash : entry.Commit.Hash;
        if (key is null || _commitDetailHash == key || _commitDetailLoad is not null)
        {
            return;
        }

        _commitDetailHash = key;
        _commitDetailFailed = false;
        string dir = _repoRoot ?? (Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path);
        _commitDetailLoad = new Mutation<CommitDetail>(
            token => entry.IsWorkingTree
                ? Git.ReadWorkingTreeDetailAsync(dir, token)
                : Git.ReadCommitDetailAsync(dir, key, token))
        { Name = "commit" };
        _commitDetailLoad.Run();
    }

    private void OpenCommitFileDiff(CommitFile file)
    {
        if (_commitDetail is not { } detail || detail.Hash is not { } hash
            || _repoRoot is not { } root || _app.DocumentPath is not { } path)
        {
            return;
        }

        _app.RememberPage(path, _app.Mode);
        _app.Mode = ViewMode.CommitDiff;
        _commitDiff = null;
        _commitDiffCursor = 0;
        _commitDiffLoad?.Dispose();
        _commitDiffLoad = new Mutation<CommitFileDiff>(token => Git.ReadCommitFileDiffAsync(root, hash, file, token))
        { Name = "commit-diff" };
        _commitDiffLoad.Run();
        _app.ClearTransient();
    }

    private void OpenCommitFileBlame(CommitFile file)
    {
        if (_commitDetail is not { } detail || detail.Hash is not { } hash
            || _repoRoot is not { } root || _app.DocumentPath is not { } path)
        {
            return;
        }

        _app.RememberPage(path, _app.Mode);
        _app.Mode = ViewMode.Blame;
        _blameTitle = $"{file.Path} @ {RevisionLabel(hash)}";
        _blame = null;
        _blameSelected = -1;
        _blameFailed = false;
        _blameLoad?.Dispose();
        if (hash == Git.WorkingTreeHash)
        {
            string fullPath = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
            _blameLoad = new Mutation<BlameData>(token => Git.ReadBlameAsync(fullPath, token))
            { Name = "blame" };
        }
        else
        {
            string revision = file.Status.StartsWith("D", StringComparison.Ordinal) ? hash + "^" : hash;
            _blameLoad = new Mutation<BlameData>(token => Git.ReadBlameAtAsync(root, revision, file.Path, token))
            { Name = "blame" };
        }
        _blameLoad.Run();
        _app.Language = FileKinds.LangOf(file.Path);
        _app.ClearTransient();
    }

    private void OpenCommitFileInWorkTree(CommitFile file)
    {
        if (_repoRoot is not { } root)
        {
            return;
        }

        string full = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full))
        {
            _app.ErrorText = "This file is not in the working tree.";
            _app.ClearFooter();
            return;
        }

        _app.NavigateTo(full, null);
    }

    private static bool DetailMatchesEntry(CommitDetail? detail, HistoryEntry entry) =>
        detail is { } value
        && (entry.IsWorkingTree ? value.Hash == Git.WorkingTreeHash : value.Hash == entry.Commit.Hash);

    private static string RevisionLabel(string? hash) =>
        hash == Git.WorkingTreeHash ? "Working tree" : ShortHash(hash);

    private static Tone CommitFileTone(string status) => (status.Length > 0 ? status[0] : ' ') switch
    {
        'A' => Tone.Success,
        'M' => Tone.Warning,
        'D' => Tone.Danger,
        'R' => Tone.Info,
        'C' => Tone.Violet,
        'U' => Tone.Rose,
        'T' => Tone.Info,
        _ => Tone.Neutral,
    };

    private static string ShortHash(string? hash) =>
        string.IsNullOrEmpty(hash) ? "unknown" : hash.Length <= 8 ? hash : hash[..8];
}

internal readonly record struct CsvPollResult(bool Applied, string? Error);

internal static class InfoRows
{
    public static void InfoRow(Ui ui, string label, string value)
    {
        bool narrow = ui.ViewportSize().X < 620;
        using (ui.Row(new Box
        {
            Gap = narrow ? 8 : 16,
            Align = Align.Center,
            Height = Size.Fit,
            Width = Size.Fill,
        }))
        {
            ui.Text(label, new TextOpts
            {
                Size = 12,
                Width = Size.Px(narrow ? 80 : 96),
                NoWrap = true,
                Color = Color.TextMuted,
            });
            // Paths, hashes and link targets have no spaces to wrap at. Let
            // CUI ellipsize them inside the row instead of painting over the
            // label or outside the card.
            ui.Text(value, new TextOpts { Size = 12, Width = Size.Fill, NoWrap = true });
        }
    }

    public static void SummaryMetric(Ui ui, string label, string value)
    {
        using (ui.Column())
        {
            ui.Text(label, new TextOpts { Size = 10, NoWrap = true, Color = Color.TextMuted });
            ui.Text(value, new TextOpts { NoWrap = true });
        }
    }

    public static void DrawNodeRows(Ui ui, FileFacts facts)
    {
        if (facts.Attributes != FileAttributes.None)
        {
            InfoRow(ui, "Attributes", facts.Attributes.ToString());
        }

        if (facts.Permissions is { } permissions)
        {
            InfoRow(ui, "Permissions", permissions);
        }

        if (facts.LinkTarget is { } target)
        {
            InfoRow(ui, "Link target", target);
        }
    }

    public static string IconFor(FileFacts facts) => facts.NodeKind switch
    {
        FileNodeKind.Directory => Icons.Folder,
        FileNodeKind.SymbolicLink => Icons.Link,
        FileNodeKind.BlockDevice or FileNodeKind.CharacterDevice
            or FileNodeKind.Device or FileNodeKind.NamedPipe => Icons.Cpu,
        _ => IconForFormat(facts.Format),
    };

    private static string IconForFormat(string format) => format switch
    {
        "Folder" => Icons.Folder,
        "MP4 video" or "QuickTime video" or "Matroska video" or "WebM video"
            or "AVI video" or "Windows Media video" or "MPEG video"
            or "MPEG transport stream" or "Flash video" or "Ogg video" => Icons.Video,
        "ZIP archive" or "7-Zip archive" or "RAR archive" or "Gzip archive"
            or "Tar archive" or "Disc image" => Icons.Archive,
        "Windows executable" or "Windows library" or "Windows installer" => Icons.Package,
        "Windows icon" or "Windows cursor" => Icons.Image,
        _ when format.EndsWith("image", StringComparison.OrdinalIgnoreCase) => Icons.Image,
        _ => Icons.File,
    };
}

/// <summary>
/// The bounded inspector for a file: overview facts, a paged hex view and the
/// lazily streamed printable strings. Nothing here reads a file in full.
/// </summary>
internal sealed class InspectionView : IDisposable
{
    private static readonly string[] Tabs = ["Overview", "Hex", "Strings"];

    private string _path = "";
    private string _browsePath = "";
    private string _inspectScrollId = "inspect";
    private FileInspection? _inspection;
    private byte[] _hexBytes = [];
    private byte[] _hexOriginal = [];
    private long _hexOffset;
    private HexSelection _hexSelection;
    private HexRange[] _hexRanges = [];
    private string _hexAddress = "00000000";
    private string _hexViewId = "binary-hex";
    private long? _hexGoto;
    private int _inspectTab;
    private List<InspectedString> _strings = [];
    private int _stringsTotal;
    private int _stringsCursor;
    private bool _stringsDone;
    private Mutation<HexPage>? _hexLoad;
    private Mutation<StringsChunk>? _stringsLoad;

    public FileInspection? Inspection => _inspection;

    public int InspectTab => _inspectTab;

    public HexSelection HexSelection => _hexSelection;

    public long HexOffset => _hexOffset;

    public void Reset(string path)
    {
        Dispose();
        _path = path;
        _browsePath = path;
        _inspectScrollId = "inspect:" + path;
        _inspection = null;
        _hexBytes = [];
        _hexOriginal = [];
        _hexOffset = 0;
        _hexSelection = default;
        _hexRanges = [];
        _hexAddress = "00000000";
        _hexGoto = null;
        _inspectTab = 0;
        _strings.Clear();
        _stringsTotal = 0;
        _stringsCursor = 0;
        _stringsDone = false;
    }

    public void Rename(string target)
    {
        _path = target;
        _browsePath = target;
        _inspectScrollId = "inspect:" + target;
    }

    public void Apply(FileInspection inspection)
    {
        _inspection = inspection;
        _hexOffset = 0;
        SetHexPage(inspection.Bytes[..Math.Min(HexPage.Size, inspection.Bytes.Length)]);
        _strings.Clear();
        _strings.AddRange(inspection.Strings);
        _stringsTotal = inspection.StringCount;
        _stringsCursor = inspection.StringScanOffset;
        _stringsDone = _strings.Count >= _stringsTotal || _stringsCursor >= inspection.Bytes.Length;
    }

    /// <summary>Polls the hex-page and string-chunk reads; true means the footer needs rebuilding.</summary>
    public bool Poll(out string? error)
    {
        error = null;
        bool footerDirty = false;

        if (_hexLoad is { } load)
        {
            if (load.Latest is { } page)
            {
                _hexOffset = page.Offset;
                SetHexPage(page.Bytes);
                _hexLoad = null;
                load.Dispose();
                footerDirty = true;
            }
            else if (load.Error is { } failure)
            {
                error = FileLabels.Describe(failure);
                _hexGoto = null;
                _hexLoad = null;
                load.Dispose();
            }
        }

        if (_stringsLoad is { } stringsLoad)
        {
            if (stringsLoad.Latest is { } chunk)
            {
                _strings.AddRange(chunk.Items);
                _stringsCursor = chunk.NextOffset;
                _stringsDone = chunk.Done || _strings.Count >= _stringsTotal;
                _stringsLoad = null;
                stringsLoad.Dispose();
            }
            else if (stringsLoad.Error is { } failure)
            {
                error = FileLabels.Describe(failure);
                _stringsDone = true;
                _stringsLoad = null;
                stringsLoad.Dispose();
            }
        }

        return footerDirty;
    }

    public void Draw(Ui ui, string? path, FileFacts facts, string? error, bool loading, ref InspectDrawResult result)
    {
        using (ui.Column(new Box { Gap = 8, Height = Size.Fill }))
        {
            using (ui.Card(new Card
            {
                Width = Size.Fill,
                Pad = 10,
                Gap = 8,
                Align = Align.Center,
            }))
            using (ui.Row(new Box { Gap = 16, Align = Align.Center, Wrap = true }))
            {
                if (_inspection is { } inspection)
                {
                    ui.Badge(inspection.Content, new BadgeOpts { Tone = Tone.Info, Size = ControlSize.Lg });
                }

                InfoRows.SummaryMetric(ui, $"{facts.NodeKind} · {facts.Format}", FileLabels.NameOf(path ?? "File"));

                if (_inspection is { } inspection1)
                {
                    InfoRows.SummaryMetric(ui, "Analyzed", $"{FileLabels.HumanSize(inspection1.Bytes.Length)} / {FileLabels.HumanSize(facts.Length ?? inspection1.Bytes.Length)}");
                    InfoRows.SummaryMetric(ui, "Entropy", $"{inspection1.Entropy:0.000} / 8");
                }
            }

            if (facts.IsDirectory)
            {
                ui.Secondary("Double-click an entry to inspect it. Hidden entries are included.");
                FileBrowserResult browser = ui.FileBrowser("inspect-files", ref _browsePath, 4096, new FileBrowserOpts
                {
                    Width = Size.Fill,
                    Height = Size.Fill,
                    Hidden = true,
                    NoPlaces = true,
                });
                if (browser.Picked is { } picked)
                {
                    result.NavigateTo = picked;
                }
                else if (browser.Navigated && !string.Equals(_browsePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    result.NavigateTo = _browsePath;
                }

                return;
            }

            if (!facts.CanReadBytes || _inspection is null)
            {
                if (loading)
                {
                    using (ui.Column(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
                    {
                        ui.Spinner(32);
                        ui.Secondary("Analyzing...");
                    }
                }
                else
                {
                    ui.Alert("No readable byte stream", new AlertOpts
                    {
                        Description = facts.Note ?? "This is not a regular readable file. It was not opened.",
                        Tone = Tone.Warning,
                        Icon = Icons.CircleAlert,
                    });
                }
                return;
            }

            ui.Tabs("inspect-tabs", Tabs, ref _inspectTab, new TabsOpts { FullWidth = true });

            using (ui.Box(new Box { PadX = 8, Width = Size.Fill, Height = Size.Fill }))
            {
                switch (_inspectTab)
                {
                    case 0:
                        DrawInspectOverview(ui, facts, ref result);
                        break;
                    case 1:
                        DrawHex(ui, path, facts, error, ref result);
                        break;
                    default:
                        DrawStrings(ui, path, error);
                        break;
                }
            }
        }
    }

    public void Dispose()
    {
        _hexLoad?.Dispose();
        _stringsLoad?.Dispose();
        _hexLoad = null;
        _stringsLoad = null;
    }

    private void DrawInspectOverview(Ui ui, FileFacts facts, ref InspectDrawResult result)
    {
        if (_inspection is not { } inspection)
        {
            return;
        }

        using (ui.Scroll(new ScrollOpts
        {
            Id = _inspectScrollId,
            Width = Size.Fill,
            Height = Size.Fill,
            FadeEdges = true,
        }))
        using (ui.Column(new Box { Gap = 8, Width = Size.Fill }))
        {
            foreach (InspectionFact fact in inspection.Facts)
            {
                InfoRows.InfoRow(ui, fact.Label, fact.Value);
            }

            InfoRows.DrawNodeRows(ui, facts);
            if (facts.LinkTarget is { } target
                && ui.Button("Open link target", new() { Size = ControlSize.Sm, Variant = ButtonVariant.Ghost }))
            {
                result.NavigateTo = target;
            }
        }
    }

    private static PageMove DrawPageControls(Ui ui, long page, long pageCount, bool loading)
    {
        using (ui.ButtonGroup())
        {
            if (ui.IconButton(Icons.SkipBack, new()
            {
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
                Tooltip = "First page",
                Disabled = loading || page <= 1,
            }))
            {
                return PageMove.First;
            }

            if (ui.IconButton(Icons.ArrowLeft, new()
            {
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
                Tooltip = "Previous page",
                Disabled = loading || page <= 1,
            }))
            {
                return PageMove.Previous;
            }

            if (ui.IconButton(Icons.ArrowRight, new()
            {
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
                Tooltip = "Next page",
                Disabled = loading || page >= pageCount,
            }))
            {
                return PageMove.Next;
            }

            if (ui.IconButton(Icons.SkipForward, new()
            {
                Size = ControlSize.Sm,
                Variant = ButtonVariant.Ghost,
                Tooltip = "Last page",
                Disabled = loading || pageCount == 0 || page >= pageCount,
            }))
            {
                return PageMove.Last;
            }
        }
        return PageMove.None;
    }

    private void DrawHex(Ui ui, string? path, FileFacts facts, string? error, ref InspectDrawResult result)
    {
        long length = facts.Length ?? 0;
        bool loading = _hexLoad is { IsRunning: true };

        using (ui.Column(new Box { Gap = 8, Height = Size.Fill }))
        {
            long pageCount = length == 0 ? 0 : (length - 1) / HexPage.Size + 1;
            long pageNumber = _hexOffset / HexPage.Size + 1;
            long pageEnd = length == 0 ? 0 : _hexOffset + Math.Min(_hexBytes.Length, length - _hexOffset);

            using (ui.Row(new Box { Gap = 8, Align = Align.Center, Wrap = true, Height = Size.Fit }))
            {
                switch (DrawPageControls(ui, pageNumber, pageCount, loading))
                {
                    case PageMove.First:
                        GoToHex(0, false, path, facts);
                        break;
                    case PageMove.Previous:
                        GoToHex((ulong)Math.Max(0, _hexOffset - HexPage.Size), false, path, facts);
                        break;
                    case PageMove.Next:
                        GoToHex((ulong)(_hexOffset + HexPage.Size), false, path, facts);
                        break;
                    case PageMove.Last:
                        GoToHex((ulong)(length - 1), false, path, facts);
                        break;
                }
                ui.Spacer();
                using (ui.Row(new Box { Gap = 4, Align = Align.Center, Wrap = false, Height = Size.Fit }))
                {
                    ui.Input("hex-address", ref _hexAddress, new InputOpts
                    {
                        Placeholder = "Hex offset",
                        Prefix = "0x",
                        Width = Size.Px(190),
                        Size = ControlSize.Sm,
                        Clearable = true,
                    });
                    if (ui.Button("Go", new()
                    {
                        Size = ControlSize.Sm,
                        Variant = ButtonVariant.Primary,
                        Disabled = loading || length == 0,
                    }))
                    {
                        if (TryParseHexOffset(_hexAddress, out ulong offset))
                        {
                            result.ErrorChanged = true;
                            result.Error = null;
                            GoToHex(offset, true, path, facts);
                        }
                        else
                        {
                            result.ErrorChanged = true;
                            result.Error = "Enter a hexadecimal byte offset.";
                            result.FooterDirty = true;
                        }
                    }
                }
            }

            using (ui.Row(new Box { Gap = 8, Align = Align.Center, Wrap = true, Height = Size.Fit }))
            {
                ui.Secondary(length == 0
                    ? "Empty file"
                    : $"0x{_hexOffset:X8}..0x{pageEnd:X8} · {FileLabels.HumanSize(pageEnd - _hexOffset)} page");
                ui.Spacer();
                ui.Secondary(length == 0 ? "No pages" : $"Page {pageNumber:N0} of {pageCount:N0}");
            }

            if (loading || (length > 0 && _hexBytes.Length == 0))
            {
                using (ui.Column(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
                {
                    ui.Spinner(28);
                    ui.Secondary(error ?? "Reading hex page...");
                }
                return;
            }

            if (_hexGoto is { } absolute)
            {
                long local = Math.Clamp(absolute - _hexOffset, 0L, Math.Max(0L, _hexBytes.Length - 1L));
                ui.HexViewGoto(_hexViewId, (ulong)local);
                _hexGoto = null;
            }

            HexResult hex = ui.HexView(_hexViewId, _hexBytes.AsSpan(), ref _hexSelection, new HexViewOpts
            {
                Width = Size.Fill,
                Height = -1,
                Base = (ulong)_hexOffset,
                Ranges = _hexRanges,
            });
            if (hex.Edited)
            {
                // CuiSharp currently exposes the editing overload. Keep this
                // inspector read-only rather than letting a typed nibble change
                // the sample or imply that the file was written.
                Array.Copy(_hexOriginal, _hexBytes, _hexBytes.Length);
                result.Notice = "Read-only preview";
                result.FooterDirty = true;
            }
        }
    }

    private void DrawStrings(Ui ui, string? path, string? error)
    {
        bool loading = _stringsLoad is { IsRunning: true };
        bool hasMore = !_stringsDone && _strings.Count < _stringsTotal;

        using (ui.Column(new Box { Gap = 8, Height = Size.Fill }))
        {
            using (ui.Row(new Box { Gap = 8, Align = Align.Center, Wrap = true, Height = Size.Fit }))
            {
                ui.Secondary("Printable ASCII · 4+ bytes · scroll to load more");
                ui.Spacer();
                ui.Secondary(_stringsTotal == 0
                    ? "No strings"
                    : $"{_strings.Count:N0} of {_stringsTotal:N0}");
            }

            if (_strings.Count == 0 && !_stringsDone)
            {
                LoadStringsChunk();
                using (ui.Column(new Box { Height = Size.Fill, Align = Align.Center, Justify = Justify.Center }))
                {
                    ui.Spinner(28);
                    ui.Secondary(error ?? "Reading strings...");
                }
                return;
            }

            if (_strings.Count == 0)
            {
                ui.Secondary("No printable ASCII strings of four or more bytes were found in the sample.");
                return;
            }

            // The final row is a loading sentinel while the next chunk is on
            // its way; the visible range reaching it requests more work.
            int rows = _strings.Count + (hasMore || loading ? 1 : 0);
            int first;
            int last;
            using (ui.VirtualList($"inspect-strings:{path}", rows, 20, Size.Fill, out first, out last))
            {
                for (int i = first; i < last; i++)
                {
                    using (ui.Box(new() { Height = Size.Px(20) }))
                    {
                        if (i >= _strings.Count)
                        {
                            using (ui.Id("string-more"))
                            {
                                ui.Secondary(loading ? "Loading more strings..." : "Scroll for more...");
                            }
                            continue;
                        }

                        using (ui.Id($"string:{i}"))
                        {
                            ui.Text($"0x{_strings[i].Offset:X8}  {_strings[i].Text}", new TextOpts { Size = 12, NoWrap = true });
                        }
                    }
                }
            }

            if (hasMore && !loading && last >= _strings.Count - 24)
            {
                LoadStringsChunk();
            }
        }
    }

    private void LoadStringsChunk()
    {
        if (_inspection is not { } inspection || _stringsLoad is not null || _stringsDone)
        {
            return;
        }

        int cursor = _stringsCursor;
        _stringsLoad = new Mutation<StringsChunk>(_ => Task.FromResult(
            inspection.ReadStrings(cursor, 256)))
        { Name = "strings" };
        _stringsLoad.Run();
    }

    private void SetHexPage(byte[] bytes)
    {
        _hexBytes = bytes;
        _hexOriginal = bytes.ToArray();
        _hexSelection = default;
        // A fresh native id per page resets the viewer's scroll position. A
        // forced goto on the shared id can leave CUI's hex painter with an
        // empty visible range, so only explicit Go actions use HexViewGoto.
        _hexViewId = $"binary-hex:{_path}:{_hexOffset:X8}";
        _hexRanges = _inspection?.RangesFor(_hexOffset, bytes.Length) ?? [];
        _hexAddress = _hexOffset.ToString("X8");
    }

    private void LoadHexPage(long offset, string? path, FileFacts facts)
    {
        if (path is null || !facts.CanReadBytes)
        {
            return;
        }

        _hexLoad?.Dispose();
        _hexLoad = new Mutation<HexPage>(token => HexPage.ReadAsync(path, offset, token)) { Name = "hex" };
        _hexLoad.Run();
    }

    private void GoToHex(ulong offset, bool selectByte, string? path, FileFacts facts)
    {
        long length = facts.Length ?? 0;
        if (length == 0)
        {
            return;
        }

        long absolute = (long)Math.Min(offset, (ulong)(length - 1));
        long page = absolute / HexPage.Size * HexPage.Size;
        if (selectByte)
        {
            _hexGoto = absolute;
        }
        else
        {
            _hexGoto = null;
        }

        if (page != _hexOffset || _hexBytes.Length == 0)
        {
            LoadHexPage(page, path, facts);
        }
    }

    private static bool TryParseHexOffset(string text, out ulong offset)
    {
        offset = 0;
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..];
        }

        return !value.IsEmpty && ulong.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset);
    }

    private enum PageMove { None, First, Previous, Next, Last }
}

/// <summary>The parsed CSV grid: its lazy background parse, row order and selection state.</summary>
internal sealed class CsvTableView : IDisposable
{
    private CsvTable? _table;
    private int[]? _order;
    private GridState? _grid;
    private GridColumn[] _columns = [];
    private TableSort _sort = new(-1, false);
    private bool _failed;              // a parse that threw is not retried every frame
    private Mutation<CsvTable>? _load;

    public string Id { get; set; } = "csv";

    public string Summary => _table is { } table ? table.Describe() : "reading...";

    /// <summary>Parses the CSV on the pool, once per version of the text.</summary>
    public void Ensure(FileKind kind, string? text)
    {
        if (_table is not null || _load is not null || _failed
            || kind is not FileKind.Csv || text is not { } value)
        {
            return;
        }

        _load = new Mutation<CsvTable>(token => Task.FromResult(CsvTable.Parse(value, token))) { Name = "csv" };
        _load.Run();
    }

    public CsvPollResult Poll()
    {
        if (_load is not { } load)
        {
            return default;
        }

        if (load.Latest is { } table)
        {
            Apply(table);
            _load = null;
            load.Dispose();
            return new CsvPollResult(true, null);
        }

        if (load.Error is { } error)
        {
            _failed = true;
            _load = null;
            load.Dispose();
            return new CsvPollResult(false, FileLabels.Describe(error));
        }
        return default;
    }

    public void Drop()
    {
        _load?.Dispose();
        _load = null;
        _failed = false;
        _table = null;
        _order = null;
        _grid = null;
        _columns = [];
        _sort = new TableSort(-1, false);
    }

    public void Draw(Ui ui, FileKind kind, string? text, string? error)
    {
        if (_table is not { } table || _grid is not { } grid || _order is not { } order)
        {
            Ensure(kind, text);

            using (ui.Column(new Box { Gap = 8, Align = Align.Center }))
            {
                ui.Spinner(32);
                ui.Secondary(error ?? (text is null ? "Loading..." : "Reading CSV..."));
            }
            return;
        }

        if (table.Columns == 0)
        {
            ui.Secondary("This CSV has no columns");
            return;
        }

        using (GridScope scope = ui.DataGrid(Id, _columns, table.RowCount, grid, new GridOpts
        {
            RowHeight = 28,
            Striped = true,
            HideCheckboxes = true,
        }))
        {
            if (!scope.Open)
            {
                return;
            }

            // DataGridBegin has already applied this frame's header click, so
            // the rows are re-ordered in the same frame the arrow turns.
            TableSort sort = grid.Sort;
            if (sort.Column != _sort.Column || sort.Descending != _sort.Descending)
            {
                table.Sort(order, sort);
                _sort = sort;
            }

            // Only the rows the grid says are on screen are built; the order
            // array is what the sort moved, so a row shows its source record.
            for (int row = grid.First; row < grid.Last; row++)
            {
                ui.DataGridRow(row);

                int source = order[row];
                for (int column = 0; column < table.Columns; column++)
                {
                    ui.DataGridCellText(table.Cell(source, column));
                }
            }
        }
    }

    public void Dispose()
    {
        _load?.Dispose();
    }

    private void Apply(CsvTable table)
    {
        _table = table;
        _columns = table.ToGridColumns();
        _sort = new TableSort(-1, false);   // no arrow until a header is clicked

        // The grid asks for one selection flag per row; a fresh table is a
        // fresh grid, and the old scroll offset and cursor must not survive.
        _grid = new GridState(table.RowCount) { Sort = _sort };

        _order = new int[table.RowCount];
        for (int row = 0; row < _order.Length; row++)
        {
            _order[row] = row;
        }

        _failed = false;
    }
}

/// <summary>
/// The result of one background read of a file. <see cref="Text"/> is null for
/// everything that is not text: a picture, a video, a binary, or a file too
/// large for the editor. <see cref="Facts"/> is what the info page shows;
/// <see cref="Inspection"/> is the bounded sample behind the inspector.
/// </summary>
internal sealed record FileContent(
    FileKind Kind, string? Text, GitInfo Status, string? Head, FileFacts Facts,
    FileInspection? Inspection = null)
{
    /// <summary>
    /// Above this a file is metadata only. The editor holds the text twice —
    /// the string and its UTF-8 buffer — so an unbounded read of a log or a
    /// disk image is the same bug as reading a movie as text.
    /// </summary>
    private const long MaxTextBytes = 32L * 1024 * 1024;

    /// <summary>Enough for structure, entropy and strings without sizing by the file.</summary>
    private const int InspectBytes = 1024 * 1024;

    public static async Task<FileContent> LoadAsync(string path, FileKind kind, CancellationToken token)
    {
        FileFacts facts = FileFacts.ForPath(path);
        if (!facts.CanReadBytes)
        {
            return new FileContent(kind, null, GitInfo.None, null, facts);
        }

        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

        byte[] head = new byte[InspectBytes];
        int read = 0;
        while (read < head.Length)
        {
            int count = await stream.ReadAsync(head.AsMemory(read), token);
            if (count == 0)
            {
                break;
            }

            read += count;
        }
        if (read != head.Length)
        {
            Array.Resize(ref head, read);
        }

        FileInspection inspection = FileInspection.Analyze(path, head, facts.Length ?? head.Length);
        Span<byte> span = head.AsSpan();
        string? signature = FileFormats.FromSignature(span);
        if (signature is not null && FileFormats.FromExtension(path) is null)
        {
            facts = facts with { Format = signature };
        }

        // Video and image files still get their bounded analysis, but never a
        // text buffer.
        if (kind is FileKind.Video)
        {
            FileFacts video = facts with { Note = "Playback is not built in; open it in your player." };
            return new FileContent(kind, null, GitInfo.None, null,
                await MediaFacts.ReadAsync(path, video, token), inspection);
        }

        if (kind is FileKind.Image)
        {
            return new FileContent(kind, null, await Git.ReadAsync(path, token), null, facts, inspection);
        }

        // The bytes decide before the size does: a 190 MB installer is binary,
        // not a text file that happens to be too large to edit.
        if (inspection.IsBinary)
        {
            return new FileContent(FileKind.Binary, null, GitInfo.None, null,
                facts with { Note = "No rendered preview; Inspect shows its bytes and format." }, inspection);
        }

        if (facts.Length > MaxTextBytes)
        {
            return new FileContent(kind, null, GitInfo.None, null,
                facts with { Note = "This file is too large to preview here." }, inspection);
        }

        stream.Position = 0;
        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string text = await reader.ReadToEndAsync(token);

        GitInfo git = await Git.ReadAsync(path, token);
        string? headText = null;
        if (kind is FileKind.Text && git.Tracked && git.Changed)
        {
            headText = await Git.ReadHeadAsync(path, token);
        }

        return new FileContent(kind, text, git, headText, facts, inspection);
    }

    /// <summary>
    /// The two-file comparison path: sniff and read only the two texts, without
    /// git processes, hashing, entropy or string extraction.
    /// </summary>
    public static async Task<FileContent> LoadTextOnlyAsync(string path, FileKind kind, CancellationToken token)
    {
        FileFacts facts = FileFacts.ForPath(path);
        if (!facts.CanReadBytes)
        {
            return new FileContent(kind, null, GitInfo.None, null, facts);
        }

        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] head = new byte[8 * 1024];
        int read = 0;
        while (read < head.Length)
        {
            int count = await stream.ReadAsync(head.AsMemory(read), token);
            if (count == 0)
            {
                break;
            }

            read += count;
        }

        if (FileFormats.LooksBinary(head.AsSpan(0, read)))
        {
            return new FileContent(FileKind.Binary, null, GitInfo.None, null, facts);
        }

        if (facts.Length > MaxTextBytes)
        {
            return new FileContent(kind, null, GitInfo.None, null,
                facts with { Note = "This file is too large to compare here." });
        }

        stream.Position = 0;
        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        string text = await reader.ReadToEndAsync(token);
        return new FileContent(kind, text, GitInfo.None, null, facts);
    }
}

internal sealed record FilePair(FileContent Left, FileContent Right)
{
    public bool IsTextPair => Left.Text is not null && Right.Text is not null
        && Left.Kind is FileKind.Text or FileKind.Markdown or FileKind.Csv
        && Right.Kind is FileKind.Text or FileKind.Markdown or FileKind.Csv;

    public static async Task<FilePair> LoadAsync(string left, string right, CancellationToken token)
    {
        Task<FileContent> leftTask = FileContent.LoadTextOnlyAsync(left, FileKinds.Classify(left), token);
        Task<FileContent> rightTask = FileContent.LoadTextOnlyAsync(right, FileKinds.Classify(right), token);
        await Task.WhenAll(leftTask, rightTask);
        return new FilePair(await leftTask, await rightTask);
    }
}

/// <summary>The filesystem node, which is not always a regular file.</summary>
internal enum FileNodeKind
{
    Missing,
    Directory,
    File,
    SymbolicLink,
    ReparsePoint,
    BlockDevice,
    CharacterDevice,
    Device,
    Fifo,
    Socket,
    NamedPipe,
    Unknown,
}

/// <summary>Everything the info page can say without a preview.</summary>
internal sealed record FileFacts(string Format, long? Length, DateTime? Created, DateTime? Modified)
{
    /// <summary>From the container header; null when the format has none we read.</summary>
    public TimeSpan? Duration { get; init; }

    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>Why there is no preview, when the reason is worth stating.</summary>
    public string? Note { get; init; }

    public FileNodeKind NodeKind { get; init; } = FileNodeKind.File;
    public FileAttributes Attributes { get; init; }
    public string? Permissions { get; init; }
    public string? LinkTarget { get; init; }
    public bool IsDirectory { get; init; }
    public bool CanReadBytes { get; init; } = true;

    public static FileFacts ForFile(FileInfo info) => new(
        FileFormats.Describe(info.FullName),
        info.Length,
        info.CreationTimeUtc.ToLocalTime(),
        info.LastWriteTimeUtc.ToLocalTime())
    {
        Attributes = info.Attributes,
    };

    public static FileFacts ForFolder(string path)
    {
        DirectoryInfo info = new(path);
        return new FileFacts("Folder", null, info.CreationTimeUtc.ToLocalTime(),
            info.LastWriteTimeUtc.ToLocalTime())
        {
            NodeKind = FileNodeKind.Directory,
            Attributes = info.Attributes,
            IsDirectory = true,
            CanReadBytes = false,
            Note = "Folders outside Git repositories show metadata only.",
        };
    }

    public static FileFacts ForMissing(string path) =>
        new(FileFormats.Describe(path), null, null, null)
        {
            NodeKind = FileNodeKind.Missing,
            CanReadBytes = false,
            Note = "This path does not exist.",
        };

    /// <summary>
    /// Stats a path without opening it. In particular, a FIFO or device can
    /// exist and still make a FileStream constructor or first read block.
    /// </summary>
    public static FileFacts ForPath(string path)
    {
        if (IsNamedPipePath(path))
        {
            return ForNamedPipe(path);
        }

        if (OperatingSystem.IsWindows() && path.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase))
        {
            return ForDevice(path);
        }

        bool hasStat = TryStatMode(path, out uint statMode);
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception error) when (!hasStat && (error is FileNotFoundException or DirectoryNotFoundException))
        {
            return ForMissing(path);
        }
        catch (Exception) when (hasStat)
        {
            // Some managed filesystem wrappers reject sockets and FIFOs even
            // though lstat described the node. Its type is enough to keep the
            // app from opening it.
            attributes = FileAttributes.None;
        }
        catch (Exception error)
        {
            return new FileFacts(FileFormats.Describe(path), null, null, null)
            {
                NodeKind = FileNodeKind.Unknown,
                CanReadBytes = false,
                Note = FileLabels.Describe(error),
            };
        }

        FileSystemInfo? link = null;
        FileSystemInfo? finalTarget = null;
        try
        { link = File.ResolveLinkTarget(path, returnFinalTarget: false); }
        catch { }
        try
        { finalTarget = File.ResolveLinkTarget(path, returnFinalTarget: true); }
        catch { }

        UnixFileMode permissions = UnixFileMode.None;
        if (!OperatingSystem.IsWindows())
        {
            try
            { permissions = File.GetUnixFileMode(path); }
            catch { }
        }

        FileNodeKind node = FileNodeKind.File;
        if (hasStat)
        {
            node = (statMode & 0xf000) switch
            {
                0xc000 => FileNodeKind.Socket,
                0xa000 => FileNodeKind.SymbolicLink,
                0x6000 => FileNodeKind.BlockDevice,
                0x2000 => FileNodeKind.CharacterDevice,
                0x1000 => FileNodeKind.Fifo,
                0x4000 => FileNodeKind.Directory,
                0x8000 => FileNodeKind.File,
                _ => FileNodeKind.Unknown,
            };
        }
        else if (attributes.HasFlag(FileAttributes.Device))
        {
            node = FileNodeKind.Device;
        }
        else if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            node = link is null ? FileNodeKind.ReparsePoint : FileNodeKind.SymbolicLink;
        }

        bool directory = attributes.HasFlag(FileAttributes.Directory) || finalTarget is DirectoryInfo
            || (hasStat && (statMode & 0xf000) == 0x4000);
        if (directory && node is FileNodeKind.File)
        {
            node = FileNodeKind.Directory;
        }

        bool readable = !directory && node is FileNodeKind.File && !attributes.HasFlag(FileAttributes.Device);
        if (node is FileNodeKind.SymbolicLink)
        {
            // Exists only says the link resolves. A link may lead to a FIFO,
            // socket or device, so classify the final target before allowing
            // any byte reader to follow it.
            readable = finalTarget is FileInfo targetFile && targetFile.Exists
                && FileFacts.ForPath(targetFile.FullName).CanReadBytes;
        }

        DateTime? created = null;
        DateTime? modified = null;
        try
        {
            FileSystemInfo metadata = directory ? new DirectoryInfo(path) : new FileInfo(path);
            created = metadata.CreationTimeUtc.ToLocalTime();
            modified = metadata.LastWriteTimeUtc.ToLocalTime();
        }
        catch { }

        long? length = null;
        if (readable)
        {
            try
            {
                // FileInfo reports the reparse record's size on Windows; the
                // preview follows the link, so its facts must describe the target.
                length = finalTarget is FileInfo targetFile ? targetFile.Length : new FileInfo(path).Length;
            }
            catch { readable = false; }
        }

        string? target = link?.FullName;
        string? note = node switch
        {
            FileNodeKind.Directory => "Folders outside Git repositories show metadata only.",
            FileNodeKind.SymbolicLink when !readable => "The link does not lead to a readable regular file.",
            FileNodeKind.ReparsePoint => "This reparse point was not opened as a byte stream.",
            FileNodeKind.BlockDevice or FileNodeKind.CharacterDevice or FileNodeKind.Device
                or FileNodeKind.Fifo or FileNodeKind.Socket => "This is not a regular file and was not opened.",
            _ => null,
        };

        return new FileFacts(directory ? "Folder" : FileFormats.Describe(target ?? path), length, created, modified)
        {
            NodeKind = node,
            Attributes = attributes,
            Permissions = permissions == UnixFileMode.None ? null : permissions.ToString(),
            LinkTarget = target,
            IsDirectory = directory,
            CanReadBytes = readable,
            Note = note,
        };
    }

    private static FileFacts ForNamedPipe(string path) =>
        new("Named pipe", null, null, null)
        {
            NodeKind = FileNodeKind.NamedPipe,
            CanReadBytes = false,
            Note = "A named pipe was not opened: reading it can wait for a writer.",
        };

    private static FileFacts ForDevice(string path) =>
        new("Device", null, null, null)
        {
            NodeKind = FileNodeKind.Device,
            CanReadBytes = false,
            Note = "A device path was not opened: reading it can block or have side effects.",
        };

    private static bool IsNamedPipePath(string path) =>
        OperatingSystem.IsWindows()
        && (path.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(@"\\?\pipe\", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// .NET exposes Unix permission bits but not the file-type bits. The
    /// package supports Linux and macOS, whose 64-bit libc stat layouts put
    /// st_mode at 24 and 4 respectively. lstat never follows the final link
    /// and, unlike opening a FIFO, never waits for a peer.
    /// </summary>
    private static unsafe bool TryStatMode(string path, out uint mode)
    {
        mode = 0;
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        byte* buffer = stackalloc byte[256];
        if (lstat(path, buffer) != 0)
        {
            return false;
        }

        int offset = OperatingSystem.IsMacOS() ? 4 : 24;
        ReadOnlySpan<byte> value = new(buffer + offset, 4);
        mode = BitConverter.IsLittleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(value)
            : BinaryPrimitives.ReadUInt32BigEndian(value);
        return true;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern unsafe int lstat(string path, byte* buffer);

    private static string Describe(Exception error) =>
        string.IsNullOrWhiteSpace(error.Message) ? error.GetType().Name : error.Message;
}

/// <summary>The extension lists that decide whether a file is a video.</summary>
internal static class MediaFiles
{
    public static bool IsVideo(string path)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(path.AsSpan());

        return ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mov", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webm", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".avi", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".wmv", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".flv", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".m2ts", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".3gp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ogv", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Format names, from the extension when it is known and the bytes otherwise.</summary>
internal static class FileFormats
{
    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = "Markdown",
        [".markdown"] = "Markdown",
        [".txt"] = "Text file",
        [".log"] = "Log file",
        [".csv"] = "CSV table",
        [".tsv"] = "TSV table",
        [".json"] = "JSON",
        [".jsonc"] = "JSON",
        [".xml"] = "XML",
        [".yaml"] = "YAML",
        [".yml"] = "YAML",
        [".html"] = "HTML",
        [".htm"] = "HTML",
        [".cs"] = "C# source",
        [".csx"] = "C# script",
        [".js"] = "JavaScript",
        [".ts"] = "TypeScript",
        [".py"] = "Python source",
        [".rs"] = "Rust source",
        [".go"] = "Go source",
        [".sql"] = "SQL script",
        [".png"] = "PNG image",
        [".jpg"] = "JPEG image",
        [".jpeg"] = "JPEG image",
        [".gif"] = "GIF image",
        [".bmp"] = "Bitmap image",
        [".webp"] = "WebP image",
        [".tif"] = "TIFF image",
        [".tiff"] = "TIFF image",
        [".svg"] = "SVG image",
        [".ico"] = "Windows icon",
        [".heic"] = "HEIC image",
        [".mp4"] = "MP4 video",
        [".m4v"] = "MP4 video",
        [".mov"] = "QuickTime video",
        [".mkv"] = "Matroska video",
        [".webm"] = "WebM video",
        [".avi"] = "AVI video",
        [".wmv"] = "Windows Media video",
        [".flv"] = "Flash video",
        [".mpg"] = "MPEG video",
        [".mpeg"] = "MPEG video",
        [".m2ts"] = "MPEG transport stream",
        [".3gp"] = "3GPP video",
        [".ogv"] = "Ogg video",
        [".zip"] = "ZIP archive",
        [".7z"] = "7-Zip archive",
        [".rar"] = "RAR archive",
        [".tar"] = "Tar archive",
        [".gz"] = "Gzip archive",
        [".bz2"] = "Bzip2 archive",
        [".xz"] = "XZ archive",
        [".zst"] = "Zstandard archive",
        [".iso"] = "Disc image",
        [".img"] = "Disc image",
        [".exe"] = "Windows executable",
        [".dll"] = "Windows library",
        [".msi"] = "Windows installer",
        [".sys"] = "Windows driver",
        [".pdf"] = "PDF document",
        [".docx"] = "Word document",
        [".doc"] = "Word document",
        [".xlsx"] = "Excel workbook",
        [".xls"] = "Excel workbook",
        [".pptx"] = "PowerPoint deck",
        [".ppt"] = "PowerPoint deck",
        [".ttf"] = "TrueType font",
        [".otf"] = "OpenType font",
        [".woff"] = "Web font",
        [".woff2"] = "Web font",
        [".sqlite"] = "SQLite database",
        [".sqlite3"] = "SQLite database",
        [".db"] = "Database",
        [".mmdb"] = "MaxMind database",
        [".wasm"] = "WebAssembly module",
        [".class"] = "Java class",
        [".jar"] = "Java archive",
        [".apk"] = "Android package",
        [".pdb"] = "Program database",
        [".stl"] = "3D model (STL)",
        [".dxf"] = "CAD drawing (DXF)",
        [".stp"] = "CAD model (STEP)",
        [".step"] = "CAD model (STEP)",
        [".psd"] = "Photoshop document",
        [".wav"] = "WAV audio",
        [".mp3"] = "MP3 audio",
        [".flac"] = "FLAC audio",
        [".ogg"] = "Ogg media",
        [".oga"] = "Ogg audio",
        [".opus"] = "Opus audio",
        [".m4a"] = "M4A audio",
        [".aac"] = "AAC audio",
        [".aiff"] = "AIFF audio",
        [".aif"] = "AIFF audio",
        [".mid"] = "MIDI sequence",
        [".midi"] = "MIDI sequence",
        [".avif"] = "AVIF image",
        [".jxl"] = "JPEG XL image",
        [".qoi"] = "QOI image",
        [".icns"] = "macOS icon",
        [".deb"] = "Debian package",
        [".rpm"] = "RPM package",
        [".cab"] = "Windows cabinet",
        [".lz4"] = "LZ4 archive",
        [".parquet"] = "Parquet data",
        [".avro"] = "Avro data",
        [".orc"] = "ORC data",
        [".h5"] = "HDF5 data",
        [".hdf5"] = "HDF5 data",
        [".pcap"] = "Packet capture",
        [".pcapng"] = "Packet capture",
        [".dcm"] = "DICOM medical image",
        [".dicom"] = "DICOM medical image",
    };

    /// <summary>
    /// The name a known extension stands for, or null. The extension wins over
    /// the signature, because ".docx" is a better answer than the ZIP it is.
    /// </summary>
    public static string? FromExtension(string path) =>
        ByExtension.TryGetValue(Path.GetExtension(path), out string? name) ? name : null;

    /// <summary>The name to show for a path, falling back to the extension itself.</summary>
    public static string Describe(string path)
    {
        if (FromExtension(path) is { } known)
        {
            return known;
        }

        string ext = Path.GetExtension(path);
        return ext.Length > 1
            ? $"{ext[1..].ToUpperInvariant()} file"
            : "File";
    }

    /// <summary>The format a file's first bytes announce, or null when they say nothing.</summary>
    public static string? FromSignature(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("%PDF"u8))
        {
            return "PDF document";
        }

        if (head.StartsWith("MZ"u8))
        {
            return "Windows executable";
        }

        if (head.StartsWith("\x7fELF"u8))
        {
            return "ELF binary";
        }

        if (head.Length >= 4)
        {
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(head);
            if (magic is 0xfeedface or 0xfeedfacf or 0xcefaedfe or 0xcffaedfe)
            {
                return "Mach-O binary";
            }
        }
        if (head.StartsWith("SQLite format 3\0"u8))
        {
            return "SQLite database";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x1f, 0x8b]))
        {
            return "Gzip archive";
        }

        if (head.StartsWith("BZh"u8))
        {
            return "Bzip2 archive";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xfd, 0x37, 0x7a, 0x58, 0x5a, 0x00]))
        {
            return "XZ archive";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x28, 0xb5, 0x2f, 0xfd]))
        {
            return "Zstandard archive";
        }

        if (head.StartsWith("\x04\x22\x4d\x18"u8))
        {
            return "LZ4 archive";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x1f, 0x9d]))
        {
            return "Compress archive";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c]))
        {
            return "7-Zip archive";
        }

        if (head.StartsWith("Rar!"u8))
        {
            return "RAR archive";
        }

        if (head.StartsWith("MSCF"u8))
        {
            return "Windows cabinet";
        }

        if (head.StartsWith("!<arch>\n"u8))
        {
            return "ar archive";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xed, 0xab, 0xee, 0xdb]))
        {
            return "RPM package";
        }

        if (head.StartsWith("PK"u8) && head.Length > 3 && head[2] is 3 or 5 or 7)
        {
            return "ZIP archive";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xd0, 0xcf, 0x11, 0xe0]))
        {
            return "Office document";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4e, 0x47]))
        {
            return "PNG image";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xff, 0xd8, 0xff]))
        {
            return "JPEG image";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xff, 0x0a]))
        {
            return "JPEG XL image";
        }

        if (head.StartsWith("GIF8"u8))
        {
            return "GIF image";
        }

        if (head.StartsWith("BM"u8))
        {
            return "Bitmap image";
        }

        if (head.StartsWith("II*\0"u8) || head.StartsWith("MM\0*"u8))
        {
            return "TIFF image";
        }

        if (head.StartsWith("II+\0"u8) || head.StartsWith("MM\0+"u8))
        {
            return "BigTIFF image";
        }

        if (head.StartsWith("8BPS"u8))
        {
            return "Photoshop document";
        }

        if (head.StartsWith("gimp xcf"u8))
        {
            return "GIMP image";
        }

        if (head.StartsWith("qoif"u8))
        {
            return "QOI image";
        }

        if (head.StartsWith("\0\0\x01\0"u8))
        {
            return "Windows icon";
        }

        if (head.StartsWith("\0\0\x02\0"u8))
        {
            return "Windows cursor";
        }

        if (head.StartsWith("icns"u8))
        {
            return "macOS icon";
        }

        if (head.Length >= 12 && head[..12].SequenceEqual((ReadOnlySpan<byte>)[0x00, 0x00, 0x00, 0x0c, 0x6a, 0x50, 0x20, 0x20, 0x0d, 0x0a, 0x87, 0x0a]))
        {
            return "JPEG 2000 image";
        }

        if (head.Length >= 132 && head[128..132].SequenceEqual("DICM"u8))
        {
            return "DICOM medical image";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x1a, 0x45, 0xdf, 0xa3]))
        {
            return "Matroska video";
        }

        if (head.StartsWith("OggS"u8))
        {
            return "Ogg media";
        }

        if (head.StartsWith("fLaC"u8))
        {
            return "FLAC audio";
        }

        if (head.StartsWith("ID3"u8))
        {
            return "MP3 audio";
        }

        if (head.Length >= 2 && head[0] == 0xff && head[1] is 0xfb or 0xf3 or 0xf2)
        {
            return "MP3 audio";
        }

        if (head.StartsWith("MThd"u8))
        {
            return "MIDI sequence";
        }

        if (head.StartsWith("FORM"u8) && head.Length >= 12)
        {
            return head[8..12].SequenceEqual("AIFC"u8) ? "AIFF-C audio" : "AIFF audio";
        }

        if (head.StartsWith("#!AMR\n"u8))
        {
            return "AMR audio";
        }

        if (head.StartsWith("FLV"u8))
        {
            return "Flash video";
        }

        if (head.Length >= 4 && head[..4].SequenceEqual((ReadOnlySpan<byte>)[0x00, 0x00, 0x01, 0xba]))
        {
            return "MPEG video";
        }

        if (head.Length >= 12 && head[4..8].SequenceEqual("ftyp"u8))
        {
            ReadOnlySpan<byte> brand = head[8..12];
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8))
            {
                return "AVIF image";
            }

            if (brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8)
                || brand.SequenceEqual("hevc"u8) || brand.SequenceEqual("mif1"u8))
            {
                return "HEIF image";
            }

            if (brand.SequenceEqual("M4A "u8) || brand.SequenceEqual("M4B "u8))
            {
                return "M4A audio";
            }

            if (brand.SequenceEqual("3gp"u8))
            {
                return "3GPP media";
            }

            return "MP4 video";
        }
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8))
        {
            if (head[8..12].SequenceEqual("AVI "u8))
            {
                return "AVI video";
            }

            if (head[8..12].SequenceEqual("WEBP"u8))
            {
                return "WebP image";
            }

            if (head[8..12].SequenceEqual("WAVE"u8))
            {
                return "WAV audio";
            }
        }
        if (head.StartsWith("wOFF"u8))
        {
            return "Web font";
        }

        if (head.StartsWith("wOF2"u8))
        {
            return "Web font";
        }

        if (head.StartsWith("OTTO"u8) || head.StartsWith("\0\x01\0\0"u8))
        {
            return "TrueType/OpenType font";
        }

        if (head.StartsWith("ttcf"u8))
        {
            return "TrueType collection";
        }

        if (head.StartsWith("{\\rtf"u8))
        {
            return "RTF document";
        }

        if (head.StartsWith("%!PS"u8))
        {
            return "PostScript document";
        }

        if (head.StartsWith("FWS"u8) || head.StartsWith("CWS"u8) || head.StartsWith("ZWS"u8))
        {
            return "Flash document";
        }

        if (head.StartsWith("\0asm"u8))
        {
            return "WebAssembly module";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xca, 0xfe, 0xba, 0xbe]))
        {
            return "Java class";
        }

        if (head.StartsWith("dex\n"u8))
        {
            return "Dalvik executable";
        }

        if (head.StartsWith("PAR1"u8))
        {
            return "Parquet data";
        }

        if (head.StartsWith("Obj\x01"u8))
        {
            return "Avro data";
        }

        if (head.StartsWith("ORC"u8))
        {
            return "ORC data";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x48, 0x44, 0x46, 0x0d, 0x0a, 0x1a, 0x0a]))
        {
            return "HDF5 data";
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xd4, 0xc3, 0xb2, 0xa1]) || head.StartsWith((ReadOnlySpan<byte>)[0xa1, 0xb2, 0xc3, 0xd4])
            || head.StartsWith((ReadOnlySpan<byte>)[0x4d, 0x3c, 0xb2, 0xa1]) || head.StartsWith((ReadOnlySpan<byte>)[0xa1, 0xb2, 0x3c, 0x4d]))
        {
            return "Packet capture";
        }

        if (head.StartsWith("\x0a\x0d\x0d\x0a"u8))
        {
            return "Packet capture";
        }

        return null;
    }

    /// <summary>A best-effort MIME type, from magic first and the extension second.</summary>
    public static string MimeFor(string path, ReadOnlySpan<byte> head, bool binary)
    {
        if (FromSignature(head) is { } format)
        {
            return format switch
            {
                "PNG image" => "image/png",
                "JPEG image" or "JPEG 2000 image" => "image/jpeg",
                "JPEG XL image" => "image/jxl",
                "GIF image" => "image/gif",
                "Bitmap image" => "image/bmp",
                "TIFF image" or "BigTIFF image" => "image/tiff",
                "WebP image" => "image/webp",
                "AVIF image" => "image/avif",
                "HEIF image" => "image/heif",
                "QOI image" => "image/qoi",
                "Windows icon" or "macOS icon" => "image/x-icon",
                "PDF document" => "application/pdf",
                "ZIP archive" or "Java archive" => "application/zip",
                "Gzip archive" => "application/gzip",
                "Bzip2 archive" => "application/x-bzip2",
                "XZ archive" => "application/x-xz",
                "Zstandard archive" => "application/zstd",
                "7-Zip archive" => "application/x-7z-compressed",
                "RAR archive" => "application/vnd.rar",
                "SQLite database" => "application/vnd.sqlite3",
                "Windows executable" or "Windows library" => "application/vnd.microsoft.portable-executable",
                "ELF binary" or "Mach-O binary" => "application/x-executable",
                "WebAssembly module" => "application/wasm",
                "Java class" or "Dalvik executable" => "application/java-vm",
                "MP4 video" or "QuickTime video" or "Matroska video" => "video/mp4",
                "AVI video" => "video/x-msvideo",
                "WebM video" => "video/webm",
                "WAV audio" => "audio/wav",
                "AIFF audio" or "AIFF-C audio" => "audio/aiff",
                "FLAC audio" => "audio/flac",
                "MP3 audio" => "audio/mpeg",
                "Ogg media" or "Ogg audio" or "Ogg video" => "application/ogg",
                "MIDI sequence" => "audio/midi",
                "Parquet data" => "application/vnd.apache.parquet",
                "Avro data" => "application/avro",
                "ORC data" => "application/vnd.apache.orc",
                "HDF5 data" => "application/x-hdf5",
                "Packet capture" => "application/vnd.tcpdump.pcap",
                "DICOM medical image" => "application/dicom",
                "RTF document" => "application/rtf",
                "PostScript document" => "application/postscript",
                _ => "application/octet-stream",
            };
        }

        string ext = Path.GetExtension(path);
        if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase))
        {
            return "text/markdown";
        }

        if (ext.Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            return "text/csv";
        }

        if (ext.Equals(".tsv", StringComparison.OrdinalIgnoreCase))
        {
            return "text/tab-separated-values";
        }

        if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jsonc", StringComparison.OrdinalIgnoreCase))
        {
            return "application/json";
        }

        if (ext.Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            return "application/xml";
        }

        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        {
            return "text/html";
        }

        if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".csx", StringComparison.OrdinalIgnoreCase))
        {
            return "text/x-csharp";
        }

        if (ext.Equals(".js", StringComparison.OrdinalIgnoreCase))
        {
            return "text/javascript";
        }

        if (ext.Equals(".ts", StringComparison.OrdinalIgnoreCase))
        {
            return "text/typescript";
        }

        if (ext.Equals(".py", StringComparison.OrdinalIgnoreCase))
        {
            return "text/x-python";
        }

        if (ext.Equals(".sql", StringComparison.OrdinalIgnoreCase))
        {
            return "application/sql";
        }

        if (ext.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            return "image/svg+xml";
        }

        return binary ? "application/octet-stream" : "text/plain";
    }

    /// <summary>
    /// Whether the first bytes are something other than UTF-8 text. A NUL is
    /// decisive; otherwise the bytes are validated as UTF-8, tolerating a
    /// character cut in half by the end of the window. A UTF-16 BOM is text.
    /// </summary>
    public static bool LooksBinary(ReadOnlySpan<byte> head)
    {
        if (head.Length == 0)
        {
            return false;
        }

        if (head.StartsWith((ReadOnlySpan<byte>)[0xff, 0xfe]) || head.StartsWith((ReadOnlySpan<byte>)[0xfe, 0xff]))
        {
            return false;
        }

        if (head.IndexOf((byte)0) >= 0)
        {
            return true;
        }

        char[] chars = ArrayPool<char>.Shared.Rent(head.Length);
        try
        {
            OperationStatus status = Utf8.ToUtf16(head, chars, out _, out _,
                replaceInvalidSequences: false, isFinalBlock: false);
            return status is OperationStatus.InvalidData;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chars);
        }
    }
}

internal sealed record InspectionFact(string Label, string Value);

internal sealed record InspectedString(long Offset, string Text);

internal sealed record StringsChunk(InspectedString[] Items, int NextOffset, bool Done);

/// <summary>
/// A bounded, read-only analysis of a regular file. Structure readers consume
/// only this sample and every offset they mark is relative to the file, so the
/// same ranges can tint whichever hex page is later read from disk.
/// </summary>
internal sealed class FileInspection
{
    public const int StringsPerPage = 200;

    public byte[] Bytes { get; init; } = [];
    public bool IsBinary { get; init; }
    public string Content { get; init; } = "Empty";
    public string DetectedFormat { get; init; } = "Unknown";
    public string Mime { get; init; } = "application/octet-stream";
    public double Entropy { get; init; }
    public InspectionFact[] Facts { get; init; } = [];
    public HexRange[] Ranges { get; init; } = [];
    public InspectedString[] Strings { get; init; } = [];
    public int StringCount { get; init; }
    public int StringScanOffset { get; init; }

    public static FileInspection Analyze(string path, byte[] bytes, long length)
    {
        Span<byte> span = bytes.AsSpan();
        bool binary = FileFormats.LooksBinary(span);
        string detected = FileFormats.FromSignature(span) ?? (binary ? "Binary data" : "Text");
        string mime = FileFormats.MimeFor(path, span, binary);
        List<InspectionFact> facts = new(24);
        List<HexRange> ranges = new(32);

        facts.Add(new InspectionFact("Signature", detected));
        facts.Add(new InspectionFact("MIME type", mime));
        facts.Add(new InspectionFact("File size", $"{length:N0} bytes"));
        facts.Add(new InspectionFact("Sample size", $"{bytes.Length:N0} bytes"));
        facts.Add(new InspectionFact("Signature bytes", bytes.Length == 0 ? "(empty)" : Hex(bytes.AsSpan(0, Math.Min(16, bytes.Length)))));
        facts.Add(new InspectionFact("Sample SHA-256", Convert.ToHexString(SHA256.HashData(bytes))));

        double entropy = EntropyOf(span);
        facts.Add(new InspectionFact("Shannon entropy", $"{entropy:0.000} / 8"));
        facts.Add(new InspectionFact("Byte distribution", entropy >= 7.2 ? "Very high; compressed, encrypted or random data is likely"
            : entropy >= 6 ? "High; mixed binary or compressed data"
            : entropy >= 4 ? "Moderate; structured binary data"
            : "Low; text, padding or sparse data is likely"));

        if (bytes.Length > 0)
        {
            AddRange(ranges, 0, Math.Min(16, bytes.Length), detected == "Text" ? "Text sample" : "File header");
        }

        ReadStructure(span, detected, facts, ranges);
        int stringCount = CountStrings(bytes);
        facts.Add(new InspectionFact("Printable strings", stringCount.ToString("N0")));
        InspectedString[] firstStrings = ExtractStringsFrom(bytes, 0, StringsPerPage, out int nextOffset);

        return new FileInspection
        {
            Bytes = bytes,
            IsBinary = binary,
            Content = ContentOf(span, binary),
            DetectedFormat = detected,
            Mime = mime,
            Entropy = entropy,
            Facts = [.. facts],
            Ranges = [.. ranges],
            Strings = firstStrings,
            StringCount = stringCount,
            StringScanOffset = nextOffset,
        };
    }

    public StringsChunk ReadStrings(int offset, int count)
    {
        InspectedString[] items = ExtractStringsFrom(Bytes, offset, count, out int nextOffset);
        return new StringsChunk(items, nextOffset, nextOffset >= Bytes.Length);
    }

    public HexRange[] RangesFor(long offset, int length)
    {
        if (length <= 0 || Ranges.Length == 0)
        {
            return [];
        }

        List<HexRange> result = new(Ranges.Length);
        foreach (HexRange range in Ranges)
        {
            long from = Math.Max((long)range.Offset, offset);
            long to = Math.Min((long)(range.Offset + range.Length), offset + length);
            if (to <= from)
            {
                continue;
            }

            result.Add(new HexRange((ulong)(from - offset), (ulong)(to - from), range.Tone, range.Label));
        }
        return [.. result];
    }

    private static string ContentOf(ReadOnlySpan<byte> bytes, bool binary)
    {
        if (bytes.Length == 0)
        {
            return "Empty";
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xff, 0xfe, 0x00, 0x00]) || bytes.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xfe, 0xff]))
        {
            return "UTF-32 text";
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xff, 0xfe]))
        {
            return "UTF-16 LE text";
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xfe, 0xff]))
        {
            return "UTF-16 BE text";
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf]))
        {
            return "UTF-8 text (BOM)";
        }

        return binary ? "Binary data" : "UTF-8 text";
    }

    private static double EntropyOf(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return 0;
        }

        Span<int> counts = stackalloc int[256];
        foreach (byte value in bytes)
        {
            counts[value]++;
        }

        double entropy = 0d;
        foreach (int count in counts)
        {
            if (count == 0)
            {
                continue;
            }

            double probability = (double)count / bytes.Length;
            entropy -= probability * Math.Log2(probability);
        }
        return entropy;
    }

    private static int CountStrings(byte[] bytes)
    {
        int count = 0;
        int position = 0;
        while (position < bytes.Length)
        {
            if (!IsPrintable(bytes[position]))
            { position++; continue; }

            int start = position;
            while (position < bytes.Length && position - start < 256 && IsPrintable(bytes[position]))
            {
                position++;
            }

            if (position - start >= 4)
            {
                count++;
            }

            while (position < bytes.Length && IsPrintable(bytes[position]))
            {
                position++;
            }
        }
        return count;
    }

    private static InspectedString[] ExtractStringsFrom(byte[] bytes, int startPosition, int maxCount, out int nextPosition)
    {
        List<InspectedString> strings = new(maxCount);
        int position = Math.Clamp(startPosition, 0, bytes.Length);
        while (position < bytes.Length && strings.Count < maxCount)
        {
            if (!IsPrintable(bytes[position]))
            {
                position++;
                continue;
            }

            int start = position;
            while (position < bytes.Length && position - start < 256 && IsPrintable(bytes[position]))
            {
                position++;
            }

            if (position - start >= 4)
            {
                strings.Add(new InspectedString(start, Encoding.ASCII.GetString(bytes, start, position - start)));
            }

            while (position < bytes.Length && IsPrintable(bytes[position]))
            {
                position++;
            }
        }

        nextPosition = position;
        return [.. strings];
    }

    private static bool IsPrintable(byte value) => value is >= 0x20 and <= 0x7e;

    private static string Hex(ReadOnlySpan<byte> bytes)
    {
        StringBuilder text = new(bytes.Length * 3);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0)
            {
                text.Append(' ');
            }

            text.Append(bytes[i].ToString("X2"));
        }
        return text.ToString();
    }

    private static string Ascii(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end >= 0)
        {
            bytes = bytes[..end];
        }

        return Encoding.ASCII.GetString(bytes).Trim();
    }

    private static void AddRange(List<HexRange> ranges, int offset, int length, string label, Tone tone = Tone.Info)
    {
        if (offset < 0 || length <= 0 || ranges.Count >= 256)
        {
            return;
        }

        ranges.Add(new HexRange((ulong)offset, (ulong)length, tone, label));
    }

    private static void ReadStructure(
        ReadOnlySpan<byte> bytes, string detected, List<InspectionFact> facts, List<HexRange> ranges)
    {
        // Tar has no signature at offset zero; its magic is at 257.
        if (bytes.Length >= 262 && bytes[257..262].SequenceEqual("ustar"u8))
        { ReadTar(bytes, facts, ranges); return; }

        switch (detected)
        {
            case "PNG image":
                ReadPng(bytes, facts, ranges);
                break;
            case "JPEG image":
                ReadJpeg(bytes, facts, ranges);
                break;
            case "GIF image":
                ReadGif(bytes, facts, ranges);
                break;
            case "Bitmap image":
                ReadBmp(bytes, facts, ranges);
                break;
            case "WebP image":
                ReadWebP(bytes, facts, ranges);
                break;
            case "Windows icon" or "Windows cursor":
                ReadIcon(bytes, facts, ranges);
                break;
            case "WAV audio" or "AVI video":
                ReadRiff(bytes, facts, ranges);
                break;
            case "MP4 video" or "QuickTime video" or "M4A audio" or "AVIF image"
                or "HEIF image" or "3GPP media":
                ReadMp4(bytes, facts, ranges);
                break;
            case "ZIP archive":
                ReadZip(bytes, facts, ranges);
                break;
            case "PDF document":
                ReadPdf(bytes, facts, ranges);
                break;
            case "Gzip archive":
                ReadGzip(bytes, facts, ranges);
                break;
            case "Windows executable":
                ReadPe(bytes, facts, ranges);
                break;
            case "ELF binary":
                ReadElf(bytes, facts, ranges);
                break;
            case "Mach-O binary":
                ReadMachO(bytes, facts, ranges);
                break;
            case "SQLite database":
                ReadSqlite(bytes, facts, ranges);
                break;
            case "TrueType/OpenType font" or "Web font" or "TrueType collection":
                ReadFont(bytes, facts, ranges);
                break;
            case "WebAssembly module" or "Java class":
                ReadCodeContainer(bytes, detected, facts, ranges);
                break;
            case "Photoshop document":
                ReadPsd(bytes, facts, ranges);
                break;
            case "QOI image":
                ReadQoi(bytes, facts, ranges);
                break;
        }
    }

    private static void ReadPng(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        int position = 8;
        int chunks = 0;
        while (position + 12 <= bytes.Length && chunks < 64)
        {
            int length = ReadI32Be(bytes, position);
            if (length < 0 || length > bytes.Length - position - 12)
            {
                break;
            }

            string type = Ascii(bytes.Slice(position + 4, 4));
            AddRange(ranges, position, length + 12, $"PNG {type} chunk");
            if (chunks < 12)
            {
                facts.Add(new InspectionFact($"PNG chunk {chunks + 1}", $"{type} · {length:N0} bytes"));
            }

            if (type == "IHDR" && length >= 13 && position + 21 <= bytes.Length)
            {
                facts.Add(new InspectionFact("Dimensions", $"{ReadI32Be(bytes, position + 8):N0} x {ReadI32Be(bytes, position + 12):N0}"));
                facts.Add(new InspectionFact("Bit depth", bytes[position + 16].ToString()));
                facts.Add(new InspectionFact("Color type", bytes[position + 17].ToString()));
            }
            position += length + 12;
            chunks++;
        }
    }

    private static void ReadJpeg(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        int position = 2;
        while (position + 1 < bytes.Length)
        {
            if (bytes[position] != 0xff)
            { position++; continue; }
            while (position < bytes.Length && bytes[position] == 0xff)
            {
                position++;
            }

            if (position >= bytes.Length)
            {
                break;
            }

            byte marker = bytes[position++];
            if (marker == 0xd9)
            {
                break;
            }

            if (marker is 0x01 or 0xd8 or >= 0xd0 and <= 0xd7)
            {
                continue;
            }

            if (position + 2 > bytes.Length)
            {
                break;
            }

            ushort length = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(position, 2));
            if (length < 2 || position + length > bytes.Length)
            {
                break;
            }

            AddRange(ranges, position - 2, length + 2, $"JPEG marker FF{marker:X2}");
            if (marker is 0xc0 or 0xc1 or 0xc2 or 0xc3 or 0xc5 or 0xc6 or 0xc7
                or 0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf)
            {
                if (length >= 8)
                {
                    facts.Add(new InspectionFact("Dimensions", $"{BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(position + 5, 2)):N0} x {BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(position + 3, 2)):N0}"));
                    facts.Add(new InspectionFact("Precision", $"{bytes[position + 2]} bits"));
                    facts.Add(new InspectionFact("Components", bytes[position + 7].ToString()));
                }
                return;
            }
            position += length;
            if (marker == 0xda)
            {
                return;
            }
        }
    }

    private static void ReadGif(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 10)
        {
            return;
        }

        AddRange(ranges, 0, Math.Min(13, bytes.Length), "GIF header");
        facts.Add(new InspectionFact("GIF version", Ascii(bytes[..6])));
        facts.Add(new InspectionFact("Dimensions", $"{BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(6, 2)):N0} x {BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(8, 2)):N0}"));
    }

    private static void ReadBmp(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 34)
        {
            return;
        }

        AddRange(ranges, 0, Math.Min(30, bytes.Length), "BMP header");
        int width = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(18, 4));
        int height = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(22, 4));
        facts.Add(new InspectionFact("Dimensions", $"{Math.Abs((long)width):N0} x {Math.Abs((long)height):N0}"));
        facts.Add(new InspectionFact("Bits per pixel", BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(28, 2)).ToString()));
        facts.Add(new InspectionFact("Compression", BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(30, 4)).ToString()));
    }

    private static void ReadWebP(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 20 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes[8..12].SequenceEqual("WEBP"u8))
        {
            return;
        }

        string chunk = Ascii(bytes.Slice(12, 4));
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(16, 4));
        int data = 20;
        AddRange(ranges, 0, (int)Math.Min((ulong)bytes.Length, (ulong)size + 8), "WebP container");
        facts.Add(new InspectionFact("VP8 chunk", chunk));
        if (chunk == "VP8X" && bytes.Length >= data + 10)
        {
            int width = 1 + (bytes[data] | (bytes[data + 1] << 8) | (bytes[data + 2] << 16));
            int height = 1 + (bytes[data + 3] | (bytes[data + 4] << 8) | (bytes[data + 5] << 16));
            facts.Add(new InspectionFact("Dimensions", $"{width:N0} x {height:N0}"));
        }
        else if (chunk == "VP8L" && bytes.Length >= data + 5 && bytes[data] == 0x2f)
        {
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(data + 1, 4));
            int width = 1 + (int)(bits & 0x3fff);
            int height = 1 + (int)((bits >> 14) & 0x3fff);
            facts.Add(new InspectionFact("Dimensions", $"{width:N0} x {height:N0}"));
        }
        else if (chunk == "VP8 " && bytes.Length >= data + 10
            && bytes[data + 3] == 0x9d && bytes[data + 4] == 0x01 && bytes[data + 5] == 0x2a)
        {
            int width = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(data + 6, 2)) & 0x3fff;
            int height = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(data + 8, 2)) & 0x3fff;
            facts.Add(new InspectionFact("Dimensions", $"{width:N0} x {height:N0}"));
        }
    }

    private static void ReadIcon(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 6)
        {
            return;
        }

        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(4, 2));
        AddRange(ranges, 0, Math.Min(bytes.Length, 6 + count * 16), "Icon directory");
        facts.Add(new InspectionFact("Images", count.ToString("N0")));
        long bestArea = 0L;
        int bestWidth = 0;
        int bestHeight = 0;
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + i * 16;
            if (entry + 16 > bytes.Length)
            {
                break;
            }

            int width = bytes[entry] == 0 ? 256 : bytes[entry];
            int height = bytes[entry + 1] == 0 ? 256 : bytes[entry + 1];
            long area = (long)width * height;
            if (area <= bestArea)
            {
                continue;
            }

            bestArea = area;
            bestWidth = width;
            bestHeight = height;
        }
        if (bestArea > 0)
        {
            facts.Add(new InspectionFact("Largest image", $"{bestWidth} x {bestHeight}"));
        }
    }

    private static void ReadRiff(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 12)
        {
            return;
        }

        string form = Ascii(bytes.Slice(8, 4));
        facts.Add(new InspectionFact("RIFF form", form));
        int position = 12;
        int chunks = 0;
        while (position + 8 <= bytes.Length && chunks++ < 32)
        {
            string type = Ascii(bytes.Slice(position, 4));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(position + 4, 4));
            if (size > bytes.Length - position - 8)
            {
                break;
            }

            AddRange(ranges, position, (int)size + 8, $"RIFF {type} chunk");
            if (type == "fmt " && size >= 16 && position + 24 <= bytes.Length)
            {
                int data = position + 8;
                facts.Add(new InspectionFact("Audio encoding", BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(data, 2)).ToString()));
                facts.Add(new InspectionFact("Channels", BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(data + 2, 2)).ToString()));
                facts.Add(new InspectionFact("Sample rate", $"{BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(data + 4, 4)):N0} Hz"));
                facts.Add(new InspectionFact("Bits per sample", BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(data + 14, 2)).ToString()));
            }
            if (type == "data")
            {
                facts.Add(new InspectionFact("Data size", $"{size:N0} bytes"));
            }

            position += (int)size + 8 + (int)(size & 1);
        }
    }

    private static void ReadMp4(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        long position = 0L;
        int boxes = 0;
        while (position + 8 <= bytes.Length && boxes < 64)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice((int)position, 4));
            long header = 8L;
            if (size == 1)
            {
                if (position + 16 > bytes.Length)
                {
                    break;
                }

                ulong large = BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice((int)position + 8, 8));
                if (large > long.MaxValue)
                {
                    break;
                }

                size = (long)large;
                header = 16;
            }
            else if (size == 0)
            {
                size = bytes.Length - position;
            }

            if (size < header || size > bytes.Length - position)
            {
                break;
            }

            string type = Ascii(bytes.Slice((int)position + 4, 4));
            AddRange(ranges, (int)position, (int)Math.Min(size, int.MaxValue), $"MP4 {type} box");
            if (boxes < 16)
            {
                facts.Add(new InspectionFact($"MP4 box {boxes + 1}", $"{type} · {size:N0} bytes"));
            }

            if (type == "ftyp" && size >= header + 4)
            {
                facts.Add(new InspectionFact("Major brand", Ascii(bytes.Slice((int)position + (int)header, 4))));
            }

            position += size;
            boxes++;
        }
    }

    private static void ReadZip(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        int local = bytes.IndexOf("PK\x03\x04"u8);
        if (local >= 0 && local + 30 <= bytes.Length)
        {
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(local + 6, 2));
            uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(local + 18, 4));
            uint uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(local + 22, 4));
            ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(local + 26, 2));
            ushort extraLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(local + 28, 2));
            if (local + 30 + nameLength <= bytes.Length)
            {
                string name = (flags & 0x800) != 0
                    ? Encoding.UTF8.GetString(bytes.Slice(local + 30, nameLength))
                    : Ascii(bytes.Slice(local + 30, nameLength));
                facts.Add(new InspectionFact("First ZIP entry", name));
                facts.Add(new InspectionFact("First entry sizes", $"{uncompressed:N0} raw / {compressed:N0} stored"));
                AddRange(ranges, local, Math.Min(bytes.Length - local, 30 + nameLength + extraLength), "First ZIP local header");
            }
        }

        int eocd = bytes.LastIndexOf("PK\x05\x06"u8);
        if (eocd >= 0 && eocd + 22 <= bytes.Length)
        {
            ushort entries = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(eocd + 10, 2));
            uint directorySize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(eocd + 12, 4));
            uint directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(eocd + 16, 4));
            facts.Add(new InspectionFact("ZIP entries", entries.ToString("N0")));
            facts.Add(new InspectionFact("Central directory", $"{directorySize:N0} bytes at 0x{directoryOffset:X}"));
            AddRange(ranges, eocd, Math.Min(22, bytes.Length - eocd), "ZIP end record");
        }
    }

    private static void ReadPdf(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        AddRange(ranges, 0, Math.Min(8, bytes.Length), "PDF header");
        facts.Add(new InspectionFact("PDF version", Ascii(bytes[..Math.Min(8, bytes.Length)])));
        facts.Add(new InspectionFact("Encryption", bytes.IndexOf("/Encrypt"u8) >= 0 ? "Present in sample" : "Not seen in sample"));
    }

    private static void ReadGzip(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 10)
        {
            return;
        }

        AddRange(ranges, 0, Math.Min(10, bytes.Length), "gzip header");
        facts.Add(new InspectionFact("Compression method", bytes[2] == 8 ? "DEFLATE" : bytes[2].ToString()));
        facts.Add(new InspectionFact("gzip flags", $"0x{bytes[3]:X2}"));
        uint time = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4));
        facts.Add(new InspectionFact("Modified", time == 0 ? "Not set" : DateTimeOffset.FromUnixTimeSeconds(time).ToString("g")));
        facts.Add(new InspectionFact("Operating system", bytes[9] switch
        {
            0 => "FAT",
            3 => "Unix",
            7 => "macOS",
            10 => "NTFS",
            11 => "Amiga",
            255 => "Unknown",
            _ => bytes[9].ToString(),
        }));
    }

    private static void ReadTar(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        AddRange(ranges, 0, Math.Min(512, bytes.Length), "tar header");
        facts.Add(new InspectionFact("First entry", Ascii(bytes[..100])));
        facts.Add(new InspectionFact("Entry size", $"{ParseOctal(bytes.Slice(124, 12)):N0} bytes"));
        facts.Add(new InspectionFact("tar variant", Ascii(bytes.Slice(257, 32))));
    }

    private static void ReadFont(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.StartsWith("wOF2"u8))
        {
            // WOFF2 has a 48-byte header and variable-length UIntBase128 table
            // records. Report the count without treating those records as the
            // fixed-width sfnt directory used by WOFF1.
            if (bytes.Length < 48)
            {
                return;
            }

            ushort woff2Count = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(12, 2));
            facts.Add(new InspectionFact("Flavor", Ascii(bytes.Slice(4, 4))));
            facts.Add(new InspectionFact("Font tables", woff2Count.ToString("N0")));
            AddRange(ranges, 0, 48, "WOFF2 header");
            return;
        }

        int count;
        int directory;
        if (bytes.StartsWith("wOFF"u8))
        {
            if (bytes.Length < 44)
            {
                return;
            }

            count = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(12, 2));
            directory = 44;
            facts.Add(new InspectionFact("Flavor", Ascii(bytes.Slice(4, 4))));
        }
        else if (bytes.StartsWith("ttcf"u8))
        {
            if (bytes.Length < 12)
            {
                return;
            }

            uint fonts = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(8, 4));
            if (fonts > (uint)((bytes.Length - 12) / 4))
            {
                return;
            }

            count = (int)fonts;
            directory = 12 + count * 4;
            facts.Add(new InspectionFact("Collection fonts", fonts.ToString("N0")));
        }
        else
        {
            if (bytes.Length < 12)
            {
                return;
            }

            count = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(4, 2));
            directory = 12;
        }
        if (directory > bytes.Length)
        {
            count = Math.Min(count, Math.Max(0, (bytes.Length - directory) / 16));
        }

        facts.Add(new InspectionFact("Font tables", count.ToString("N0")));
        AddRange(ranges, 0, Math.Min(bytes.Length, directory), "Font table directory");
        List<string> tags = new(8);
        for (int i = 0; i < count && tags.Count < 8; i++)
        {
            int at = directory + i * 16;
            if (at + 16 > bytes.Length)
            {
                break;
            }

            tags.Add(Ascii(bytes.Slice(at, 4)));
        }
        if (tags.Count > 0)
        {
            facts.Add(new InspectionFact("Table tags", string.Join(", ", tags)));
        }
    }

    private static void ReadCodeContainer(ReadOnlySpan<byte> bytes, string detected, List<InspectionFact> facts, List<HexRange> ranges)
    {
        AddRange(ranges, 0, Math.Min(8, bytes.Length), "Container header");
        if (detected == "WebAssembly module" && bytes.Length >= 8)
        {
            facts.Add(new InspectionFact("Wasm version", BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4)).ToString()));
        }
        else if (bytes.Length >= 8)
        {
            facts.Add(new InspectionFact("Class version", $"{BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(6, 2))}.{BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(4, 2))}"));
        }
    }

    private static void ReadPsd(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 32)
        {
            return;
        }

        AddRange(ranges, 0, 26, "PSD header");
        facts.Add(new InspectionFact("Dimensions", $"{BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(28, 4)):N0} x {BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(24, 4)):N0}"));
        facts.Add(new InspectionFact("Channels", BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(12, 2)).ToString()));
        facts.Add(new InspectionFact("Bit depth", BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(16, 2)).ToString()));
    }

    private static void ReadQoi(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 14)
        {
            return;
        }

        AddRange(ranges, 0, 14, "QOI header");
        facts.Add(new InspectionFact("Dimensions", $"{BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(4, 4)):N0} x {BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(8, 4)):N0}"));
        facts.Add(new InspectionFact("Channels", bytes[12].ToString()));
        facts.Add(new InspectionFact("Color space", bytes[13] == 0 ? "sRGB with linear alpha" : "All channels linear"));
    }

    private static void ReadPe(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 64)
        {
            return;
        }

        int pe = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(0x3c, 4));
        if (pe < 0 || pe > bytes.Length - 24 || !bytes.Slice(pe, 4).SequenceEqual("PE\0\0"u8))
        {
            return;
        }

        AddRange(ranges, pe, 4, "PE signature");
        int coff = pe + 4;
        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(coff, 2));
        ushort sections = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(coff + 2, 2));
        uint timestamp = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(coff + 4, 4));
        ushort optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(coff + 16, 2));
        int optional = coff + 20;
        facts.Add(new InspectionFact("COFF machine", MachineName(machine)));
        facts.Add(new InspectionFact("Sections", sections.ToString("N0")));
        facts.Add(new InspectionFact("PE timestamp", timestamp == 0 ? "Not set" : DateTimeOffset.FromUnixTimeSeconds(timestamp).ToString("g")));
        if (optional + 2 > bytes.Length)
        {
            return;
        }

        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(optional, 2));
        bool is64 = magic == 0x20b;
        facts.Add(new InspectionFact("Optional header", magic == 0x10b ? "PE32" : is64 ? "PE32+" : $"0x{magic:X4}"));
        if (optional + 72 <= bytes.Length)
        {
            facts.Add(new InspectionFact("Entry point", $"0x{BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(optional + 16, 4)):X8}"));
            ulong imageBase = is64
                ? BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(optional + 24, 8))
                : BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(optional + 28, 4));
            facts.Add(new InspectionFact("Image base", is64 ? $"0x{imageBase:X16}" : $"0x{imageBase:X8}"));
            facts.Add(new InspectionFact("Size of image", $"{BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(optional + 56, 4)):N0} bytes"));
        }
        if (optional + 70 <= bytes.Length)
        {
            facts.Add(new InspectionFact("Subsystem", SubsystemName(BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(optional + 68, 2)))));
        }

        int table = optional + optionalSize;
        List<string> names = new(8);
        for (int i = 0; i < sections && names.Count < 8; i++)
        {
            int at = table + i * 40;
            if (at + 40 > bytes.Length)
            {
                break;
            }

            names.Add(Ascii(bytes.Slice(at, 8)));
            AddRange(ranges, at, 40, "PE section header");
        }
        if (names.Count > 0)
        {
            facts.Add(new InspectionFact("Section names", string.Join(", ", names)));
        }
    }

    private static string MachineName(ushort machine) => machine switch
    {
        0x14c => "x86",
        0x8664 => "x64",
        0x1c0 or 0x1c2 => "ARM",
        0xaa64 => "ARM64",
        0x200 => "IA64",
        0x1c4 => "ARMNT",
        0x6264 => "LoongArch64",
        _ => $"0x{machine:X4}",
    };

    private static string SubsystemName(ushort subsystem) => subsystem switch
    {
        1 => "Native",
        2 => "Windows GUI",
        3 => "Windows CUI",
        5 => "OS/2 CUI",
        7 => "POSIX CUI",
        9 => "Windows CE GUI",
        10 => "EFI application",
        11 => "EFI boot service driver",
        12 => "EFI runtime driver",
        14 => "Xbox",
        16 => "Windows boot application",
        _ => $"0x{subsystem:X4}",
    };

    private static void ReadElf(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 52 || !bytes.StartsWith("\x7fELF"u8))
        {
            return;
        }

        bool is64 = bytes[4] == 2;
        bool big = bytes[5] == 2;
        AddRange(ranges, 0, is64 ? 64 : 52, "ELF header");
        facts.Add(new InspectionFact("ELF class", is64 ? "64-bit" : bytes[4] == 1 ? "32-bit" : "Unknown"));
        facts.Add(new InspectionFact("Byte order", big ? "Big endian" : "Little endian"));
        facts.Add(new InspectionFact("File type", Read16(bytes, 16, big) switch { 1 => "Relocatable", 2 => "Executable", 3 => "Shared object", 4 => "Core", _ => "Unknown" }));
        facts.Add(new InspectionFact("Machine", Read16(bytes, 18, big) switch
        {
            3 => "x86",
            40 => "ARM",
            62 => "x64",
            183 => "ARM64",
            243 => "RISC-V",
            8 => "MIPS",
            _ => "Unknown",
        }));
        facts.Add(new InspectionFact("Entry point", is64 ? $"0x{Read64(bytes, 24, big):X16}" : $"0x{Read32(bytes, 24, big):X8}"));
        if (bytes.Length >= (is64 ? 64 : 52))
        {
            ulong sectionOffset = is64 ? Read64(bytes, 40, big) : Read32(bytes, 32, big);
            ushort sectionSize = Read16(bytes, is64 ? 58 : 46, big);
            ushort sectionCount = Read16(bytes, is64 ? 60 : 48, big);
            facts.Add(new InspectionFact("Section table", $"{sectionCount:N0} entries at 0x{sectionOffset:X}"));
            facts.Add(new InspectionFact("Section entry size", $"{sectionSize} bytes"));
        }
    }

    private static void ReadMachO(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 28)
        {
            return;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        bool is64 = magic is 0xfeedfacf or 0xcffaedfe;
        bool big = magic is 0xcefaedfe or 0xcffaedfe;
        if (magic is not (0xfeedface or 0xfeedfacf or 0xcefaedfe or 0xcffaedfe))
        {
            return;
        }

        AddRange(ranges, 0, is64 ? 32 : 28, "Mach-O header");
        facts.Add(new InspectionFact("Mach-O class", is64 ? "64-bit" : "32-bit"));
        facts.Add(new InspectionFact("Byte order", big ? "Big endian" : "Little endian"));
        facts.Add(new InspectionFact("CPU type", $"0x{Read32(bytes, 4, big):X8}"));
        facts.Add(new InspectionFact("File type", Read32(bytes, 12, big) switch
        {
            1 => "Object",
            2 => "Executable",
            3 => "Fixed VM shared library",
            4 => "Core",
            5 => "Preload",
            6 => "Dynamic library",
            7 => "Bundle",
            8 => "Dynamic library stub",
            9 => "Debug symbols",
            10 => "Kernel extension",
            _ => "Unknown",
        }));
        facts.Add(new InspectionFact("Load commands", Read32(bytes, 16, big).ToString("N0")));
    }

    private static void ReadSqlite(ReadOnlySpan<byte> bytes, List<InspectionFact> facts, List<HexRange> ranges)
    {
        if (bytes.Length < 100)
        {
            return;
        }

        AddRange(ranges, 0, 100, "SQLite database header");
        ushort pageSize = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(16, 2));
        facts.Add(new InspectionFact("Page size", pageSize == 1 ? "65,536 bytes" : $"{pageSize:N0} bytes"));
        facts.Add(new InspectionFact("Payload fractions", $"{bytes[21]}% / {bytes[22]}% / {bytes[23]}%"));
        facts.Add(new InspectionFact("Change counter", BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(24, 4)).ToString("N0")));
        facts.Add(new InspectionFact("Database pages", BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(28, 4)).ToString("N0")));
        facts.Add(new InspectionFact("Text encoding", BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(56, 4)) switch
        {
            1 => "UTF-8",
            2 => "UTF-16 LE",
            3 => "UTF-16 BE",
            _ => "Unknown",
        }));
        facts.Add(new InspectionFact("SQLite version", BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(96, 4)).ToString("N0")));
    }

    private static ushort Read16(ReadOnlySpan<byte> bytes, int offset, bool big) =>
        big ? BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset, 2)) : BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2));

    private static uint Read32(ReadOnlySpan<byte> bytes, int offset, bool big) =>
        big ? BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset, 4)) : BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, 4));

    private static ulong Read64(ReadOnlySpan<byte> bytes, int offset, bool big) =>
        big ? BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(offset, 8)) : BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset, 8));

    private static int ReadI32Be(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(offset, 4));

    private static long ParseOctal(ReadOnlySpan<byte> bytes)
    {
        long value = 0;
        foreach (byte digit in bytes)
        {
            if (digit is < (byte)'0' or > (byte)'7')
            {
                continue;
            }

            value = value * 8 + digit - '0';
            if (value > long.MaxValue / 8)
            {
                return 0;
            }
        }
        return value;
    }
}

/// <summary>One on-demand hex page. No file is mapped or read in full.</summary>
internal sealed record HexPage(long Offset, byte[] Bytes)
{
    public const int Size = 64 * 1024;

    public static async Task<HexPage> ReadAsync(string path, long offset, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (!FileFacts.ForPath(path).CanReadBytes)
        {
            throw new IOException("The path is no longer a readable regular file.");
        }

        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
        stream.Seek(offset, SeekOrigin.Begin);

        byte[] bytes = new byte[Size];
        int read = 0;
        while (read < bytes.Length)
        {
            int count = await stream.ReadAsync(bytes.AsMemory(read), token);
            if (count == 0)
            {
                break;
            }

            read += count;
        }
        if (read != bytes.Length)
        {
            Array.Resize(ref bytes, read);
        }

        return new HexPage(offset, bytes);
    }
}

/// <summary>
/// Reads the container header of an MP4/MOV to get its duration and picture
/// size. It seeks over the media data, so the cost is one small read of the
/// <c>moov</c> box, not the size of the film.
/// </summary>
internal static class MediaFacts
{
    /// <summary>A movie header is a few KB; anything bigger is not one.</summary>
    private const int MaxMoovBytes = 16 * 1024 * 1024;

    public static async Task<FileFacts> ReadAsync(string path, FileFacts facts, CancellationToken token)
    {
        try
        {
            await using FileStream stream = new(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);

            if (await FindMovieBoxAsync(stream, token) is not { } moov)
            {
                return facts;
            }

            TimeSpan? duration = null;
            int width = 0;
            int height = 0;
            ReadMovieHeader(moov, ref duration, ref width, ref height);

            return facts with { Duration = duration, Width = width, Height = height };
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // A truncated or non-standard container is still a file with a
            // size and a date; those facts stand.
            return facts;
        }
    }

    private static async Task<byte[]?> FindMovieBoxAsync(FileStream stream, CancellationToken token)
    {
        byte[] header = new byte[16];
        long position = 0L;

        // A sane file has a handful of top-level boxes. The cap stops a corrupt
        // size field from turning this into an endless walk.
        for (int boxes = 0; boxes < 64 && position + 8 <= stream.Length; boxes++)
        {
            stream.Position = position;
            if (await ReadFullAsync(stream, header.AsMemory(0, 8), token) < 8)
            {
                return null;
            }

            long size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
            long headerSize = 8L;

            if (size == 1)
            {
                if (await ReadFullAsync(stream, header.AsMemory(8, 8), token) < 8)
                {
                    return null;
                }

                ulong large = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
                if (large > long.MaxValue)
                {
                    return null;
                }

                size = (long)large;
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = stream.Length - position;
            }

            if (size < headerSize || position + size > stream.Length)
            {
                return null;
            }

            if (header.AsSpan(4, 4).SequenceEqual("moov"u8))
            {
                long payload = size - headerSize;
                if (payload > MaxMoovBytes)
                {
                    return null;
                }

                byte[] box = new byte[(int)payload];
                return await ReadFullAsync(stream, box, token) == payload ? box : null;
            }

            position += size;
        }

        return null;
    }

    private static void ReadMovieHeader(ReadOnlySpan<byte> moov, ref TimeSpan? duration, ref int width, ref int height)
    {
        int position = 0;

        while (position + 8 <= moov.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(moov[position..]);
            if (size < 8 || position + size > moov.Length)
            {
                break;
            }

            ReadOnlySpan<byte> type = moov.Slice(position + 4, 4);
            ReadOnlySpan<byte> payload = moov.Slice(position + 8, size - 8);

            if (type.SequenceEqual("mvhd"u8))
            {
                ReadDuration(payload, ref duration);
            }
            else if (type.SequenceEqual("trak"u8))
            {
                ReadTrackSize(payload, ref width, ref height);
            }

            position += size;
        }
    }

    private static void ReadDuration(ReadOnlySpan<byte> mvhd, ref TimeSpan? duration)
    {
        if (mvhd.Length < 20)
        {
            return;
        }

        uint timescale;
        ulong length;

        if (mvhd[0] == 1)
        {
            if (mvhd.Length < 32)
            {
                return;
            }

            timescale = BinaryPrimitives.ReadUInt32BigEndian(mvhd[20..]);
            length = BinaryPrimitives.ReadUInt64BigEndian(mvhd[24..]);
        }
        else
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(mvhd[12..]);
            length = BinaryPrimitives.ReadUInt32BigEndian(mvhd[16..]);
            if (length == uint.MaxValue)
            {
                return;   // "unknown", per the spec
            }
        }

        if (timescale == 0 || length == 0)
        {
            return;
        }

        duration = TimeSpan.FromSeconds((double)length / timescale);
    }

    /// <summary>
    /// A track's picture size lives in its <c>tkhd</c>, as 16.16 fixed point.
    /// Audio tracks report zero, so the largest non-zero track is the video.
    /// </summary>
    private static void ReadTrackSize(ReadOnlySpan<byte> trak, ref int width, ref int height)
    {
        int position = 0;

        while (position + 8 <= trak.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(trak[position..]);
            if (size < 8 || position + size > trak.Length)
            {
                break;
            }

            if (trak.Slice(position + 4, 4).SequenceEqual("tkhd"u8))
            {
                ReadOnlySpan<byte> tkhd = trak.Slice(position + 8, size - 8);
                int offset = tkhd.Length > 0 && tkhd[0] == 1 ? 88 : 76;
                if (tkhd.Length < offset + 8)
                {
                    return;
                }

                int w = (int)(BinaryPrimitives.ReadUInt32BigEndian(tkhd[offset..]) >> 16);
                int h = (int)(BinaryPrimitives.ReadUInt32BigEndian(tkhd[(offset + 4)..]) >> 16);

                if (w is > 0 and <= 16384 && h is > 0 and <= 16384
                    && (long)w * h > (long)width * height)
                {
                    width = w;
                    height = h;
                }
                return;
            }

            position += size;
        }
    }

    private static async Task<int> ReadFullAsync(FileStream stream, Memory<byte> buffer, CancellationToken token)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[total..], token);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}

internal sealed record GitInfo(bool Tracked, bool Changed)
{
    public static readonly GitInfo None = new(false, false);
}

internal sealed record BlameData(string[] Lines, int[] LineCommit, BlameCommit[] Commits);

internal sealed record BranchInfo(string Name, string Ref);

internal sealed record BranchList(BranchInfo[] Items, string[] Names, int Current);

internal sealed record HistoryEntry(Commit Commit, bool TouchesTarget, string Subtitle, bool IsWorkingTree = false);

internal sealed record HistoryResult(string Root, HistoryEntry[] Entries, BranchList Branches, int BranchIndex);

internal sealed record FolderRepository(string Root, HistoryEntry[] Entries, BranchList Branches, int BranchIndex);

internal sealed record CommitFile(string Status, string Path, string OldPath);

internal sealed record CommitTreeItem(string Name, string Status, int FileIndex);

internal sealed record CommitDetail(string Hash, string Message, string Body, string Author, string Date, string Refs, CommitFile[] Files);

internal sealed record CommitFileDiff(string Hash, string Path, string OldText, string NewText, string OldTitle, string NewTitle, bool Deleted = false);

/// <summary>
/// git, off the frame. Spawning a process in Draw freezes the window for as
/// long as it runs, so the status and the HEAD blob are read on the pool and
/// published as one value.
/// </summary>
internal static class Git
{
    public const string WorkingTreeHash = "working-tree";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// One process for both questions: is the file tracked, and has it changed?
    /// An empty porcelain line is a clean tracked file; ?? and !! are untracked
    /// and ignored; anything else is a tracked file with local changes.
    /// </summary>
    public static async Task<GitInfo> ReadAsync(string path, CancellationToken token)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir is null)
        {
            return GitInfo.None;
        }

        (bool ok, string? output) = await RunAsync(
            ["-C", dir, "status", "--porcelain", "--ignored=matching", "--", path], token);
        if (!ok)
        {
            return GitInfo.None;
        }

        string line = output.TrimEnd();
        if (line.Length == 0)
        {
            return new GitInfo(true, false);
        }

        if (line.StartsWith("??", StringComparison.Ordinal) || line.StartsWith("!!", StringComparison.Ordinal))
        {
            return new GitInfo(false, false);
        }

        return new GitInfo(true, true);
    }

    /// <summary>
    /// The file's text at HEAD. HEAD:./name resolves from the path passed to
    /// git -C, so no second process is needed to find the repository root.
    /// </summary>
    public static async Task<string?> ReadHeadAsync(string path, CancellationToken token)
    {
        string? dir = Path.GetDirectoryName(path);
        string name = Path.GetFileName(path);
        if (dir is null || name.Length == 0)
        {
            return null;
        }

        (bool ok, string? output) = await RunAsync(["-C", dir, "cat-file", "blob", $"HEAD:./{name}"], token);
        return ok ? output : null;
    }

    public static async Task<BlameData> ReadBlameAsync(string path, CancellationToken token)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir is null)
        {
            return new BlameData([], [], []);
        }

        (bool ok, string? output) = await RunAsync(
            ["-C", dir, "blame", "--line-porcelain", "--", path], token,
            maxOutputChars: 64 * 1024 * 1024, timeout: TimeSpan.FromSeconds(30));
        if (!ok)
        {
            throw new IOException("git blame failed or produced too much output.");
        }

        return ParseBlame(output);
    }

    public static async Task<BlameData> ReadBlameAtAsync(
        string root, string revision, string repoPath, CancellationToken token)
    {
        (bool ok, string? output) = await RunAsync(
            ["-C", root, "blame", "--line-porcelain", revision, "--", repoPath], token,
            maxOutputChars: 64 * 1024 * 1024, timeout: TimeSpan.FromSeconds(30));
        if (!ok)
        {
            throw new IOException("git blame failed for this revision.");
        }

        return ParseBlame(output);
    }

    private sealed record GitTarget(string Root, string RelativePath, bool IsFolder);

    public static async Task<HistoryResult> ReadHistoryAsync(string path, string? branchRef, CancellationToken token)
    {
        GitTarget? target = await ReadTargetAsync(path, token);
        if (target is null)
        {
            return new HistoryResult(path, [], new BranchList([], [], 0), 0);
        }

        // Branches, commits and working tree do not depend on each other when
        // the caller asked for HEAD or a named branch; run them at once.
        Task<BranchList> branchesTask = ReadBranchesAsync(target.Root, token);
        Task<HistoryEntry[]> entriesTask = ReadEntriesAsync(target, branchRef ?? "HEAD", token);
        Task<HistoryEntry?> workingTreeTask = branchRef is null
            ? ReadWorkingTreeEntryAsync(target, token)
            : Task.FromResult<HistoryEntry?>(null);
        await Task.WhenAll(branchesTask, entriesTask, workingTreeTask);
        BranchList branches = await branchesTask;
        HistoryEntry[] entries = await entriesTask;

        int branchIndex = branches.Current;
        if (branchRef is not null)
        {
            for (int i = 0; i < branches.Items.Length; i++)
            {
                if (branches.Items[i].Ref == branchRef || branches.Items[i].Name == branchRef)
                {
                    branchIndex = i;
                    break;
                }
            }
        }

        if (branchIndex < 0 || branchIndex >= branches.Items.Length)
        {
            branchIndex = Math.Max(0, branches.Current);
        }

        if (branchIndex == branches.Current)
        {
            HistoryEntry? workingTree = branchRef is null
                ? await workingTreeTask
                : await ReadWorkingTreeEntryAsync(target, token);
            if (workingTree is not null)
            {
                entries = PrependWorkingTree(entries, workingTree);
            }
        }
        return new HistoryResult(target.Root, entries, branches, branchIndex);
    }

    public static async Task<FolderRepository?> ReadFolderAsync(string path, CancellationToken token)
    {
        GitTarget? target = await ReadTargetAsync(path, token);
        if (target is null || !target.IsFolder)
        {
            return null;
        }

        Task<BranchList> branchesTask = ReadBranchesAsync(target.Root, token);
        Task<HistoryEntry[]> entriesTask = ReadEntriesAsync(target, "HEAD", token);
        Task<HistoryEntry?> workingTreeTask = ReadWorkingTreeEntryAsync(target, token);
        await Task.WhenAll(branchesTask, entriesTask, workingTreeTask);
        BranchList branches = await branchesTask;
        HistoryEntry[] entries = await entriesTask;
        if (await workingTreeTask is { } workingTree)
        {
            entries = PrependWorkingTree(entries, workingTree);
        }
        int branchIndex = Math.Max(0, branches.Current);
        return new FolderRepository(target.Root, entries, branches, branchIndex);
    }

    private static async Task<GitTarget?> ReadTargetAsync(string path, CancellationToken token)
    {
        if (Directory.Exists(path))
        {
            string? folderRoot = FindRootByFilesystem(path) ?? await GetRootAsync(path, token);
            return folderRoot is null
                ? null
                : new GitTarget(folderRoot, RelativePath(folderRoot, path), true);
        }

        string? dir = Path.GetDirectoryName(path);
        if (dir is null)
        {
            return null;
        }

        string root = FindRootByFilesystem(dir) ?? await GetRootAsync(dir, token) ?? dir;
        string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return new GitTarget(root, relative, false);
    }

    /// <summary>
    /// The normal case costs no process: a folder with a .git entry, or one of
    /// its ancestors, is a working tree. Git worktrees use a .git file, so both
    /// forms count.
    /// </summary>
    public static bool LooksLikeRepository(string path) => FindRootByFilesystem(path) is not null;

    private static string? FindRootByFilesystem(string path)
    {
        string current;
        try
        {
            current = Directory.Exists(path)
                ? Path.GetFullPath(path)
                : Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        }
        catch
        {
            return null;
        }

        for (int depth = 0; depth < 64 && current.Length > 0; depth++)
        {
            string marker = Path.Combine(current, ".git");
            if (Directory.Exists(marker) || File.Exists(marker))
            {
                return current;
            }

            DirectoryInfo? parent = Directory.GetParent(current);
            if (parent is null)
            {
                break;
            }
            current = parent.FullName;
        }

        return null;
    }

    private static async Task<BranchList> ReadBranchesAsync(string root, CancellationToken token)
    {
        (bool ok, string output) = await RunAsync(
            ["-C", root, "for-each-ref", "--format=%(HEAD)%09%(refname)%09%(refname:short)",
                "refs/heads", "refs/remotes"], token,
            maxOutputChars: 512 * 1024, timeout: TimeSpan.FromSeconds(5));
        List<BranchInfo> items = new();
        int current = -1;
        if (ok)
        {
            foreach (string rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.TrimEnd('\r');
                if (line.Length == 0)
                {
                    continue;
                }

                string[] fields = line.Split('\t');
                if (fields.Length < 3)
                {
                    continue;
                }

                string shortName = fields[2];
                if (fields[1].StartsWith("refs/remotes/", StringComparison.Ordinal)
                    && shortName.EndsWith("/HEAD", StringComparison.Ordinal))
                {
                    continue;
                }

                if (fields[0] == "*")
                {
                    current = items.Count;
                }

                items.Add(new BranchInfo(shortName, fields[1]));
            }
        }

        if (current < 0)
        {
            items.Insert(0, new BranchInfo("HEAD (detached)", "HEAD"));
            current = 0;
        }

        if (items.Count == 0)
        {
            items.Add(new BranchInfo("HEAD", "HEAD"));
            current = 0;
        }

        string[] names = new string[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            names[i] = items[i].Name;
        }

        return new BranchList([.. items], names, current);
    }

    private static async Task<HistoryEntry[]> ReadEntriesAsync(
        GitTarget target, string branchRef, CancellationToken token)
    {
        // A leading record marker lets each chunk hold the header line and the
        // --name-only lines that follow it, so one process covers the branch.
        const string format = "\x1e%H%x1f%an%x1f%ad%x1f%s%x1f%D%x1f%P";
        (bool ok, string output) = await RunAsync(
            ["-C", target.Root, "log", branchRef, "--max-count=200", "--date=short", "--no-color",
                $"--pretty=format:{format}", "--name-only"], token,
            maxOutputChars: 8 * 1024 * 1024, timeout: TimeSpan.FromSeconds(20));
        if (!ok)
        {
            return [];
        }

        List<HistoryEntry> entries = new();
        List<string[]> parentHashes = new();
        List<int> mergeIndices = new();
        List<string> mergeHashes = new();
        foreach (string record in output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] lines = record.Split('\n');
            if (lines.Length == 0)
            {
                continue;
            }

            string[] fields = lines[0].TrimEnd('\r').Split('\x1f');
            if (fields.Length < 6 || fields[0].Length == 0)
            {
                continue;
            }

            List<string> changed = new();
            for (int i = 1; i < lines.Length; i++)
            {
                string changedPath = lines[i].TrimEnd('\r').Trim();
                if (changedPath.Length > 0)
                {
                    changed.Add(changedPath);
                }
            }

            string[] parents = fields[5].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool merge = parents.Length > 1;
            if (merge)
            {
                // Merge diffs are fetched in one batch below; doing one Git
                // process per merge was the slow part of opening a folder.
                changed = new List<string>();
                mergeIndices.Add(entries.Count);
                mergeHashes.Add(fields[0]);
            }
            else if (parents.Length == 0 && changed.Count == 0)
            {
                changed = await ReadChangedFilesAsync(target.Root, fields[0], false, token);
            }

            bool touches = TouchesTarget(changed, target.RelativePath, target.IsFolder);
            Commit commit = new()
            {
                Hash = fields[0],
                Author = fields[1],
                Date = fields[2],
                Message = fields[3],
                Refs = fields[4],
                Parent = [],
            };
            string shortHash = fields[0].Length <= 8 ? fields[0] : fields[0][..8];
            string subtitle = $"{fields[1]} · {fields[2]} · {shortHash}";
            entries.Add(new HistoryEntry(commit, touches, subtitle));
            parentHashes.Add(parents);
        }

        if (mergeHashes.Count > 0)
        {
            Dictionary<string, List<string>> mergeFiles = await ReadMergeFilesAsync(
                target.Root, mergeHashes, token);
            for (int i = 0; i < mergeIndices.Count; i++)
            {
                int index = mergeIndices[i];
                string hash = mergeHashes[i];
                List<string> changed = mergeFiles.TryGetValue(hash, out List<string>? files)
                    ? files
                    : await ReadChangedFilesAsync(target.Root, hash, true, token);
                bool touches = TouchesTarget(changed, target.RelativePath, target.IsFolder);
                entries[index] = entries[index] with { TouchesTarget = touches };
            }
        }

        // Parent indices are positions in the branch history; the filtered
        // world remaps them when building the CommitGraph input.
        Dictionary<string, int> byHash = new(StringComparer.Ordinal);
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Commit.Hash is { } hash)
            {
                byHash[hash] = i;
            }
        }
        for (int i = 0; i < entries.Count; i++)
        {
            string[] hashes = parentHashes[i];
            int[] mapped = new int[hashes.Length];
            for (int p = 0; p < hashes.Length; p++)
            {
                mapped[p] = byHash.TryGetValue(hashes[p], out int parent) ? parent : -1;
            }
            Commit raw = entries[i].Commit;
            entries[i] = entries[i] with
            {
                Commit = new Commit
                {
                    Hash = raw.Hash,
                    Message = raw.Message,
                    Author = raw.Author,
                    Date = raw.Date,
                    Refs = raw.Refs,
                    Parent = mapped,
                },
            };
        }
        return [.. entries];
    }

    private static async Task<HistoryEntry?> ReadWorkingTreeEntryAsync(GitTarget target, CancellationToken token)
    {
        CommitFile[] files = await ReadWorkingTreeFilesAsync(target.Root, token);
        if (files.Length == 0)
        {
            return null;
        }

        List<string> paths = new(files.Length);
        foreach (CommitFile file in files)
        {
            paths.Add(file.Path);
            if (file.OldPath.Length > 0 && !string.Equals(file.OldPath, file.Path, StringComparison.Ordinal))
            {
                paths.Add(file.OldPath);
            }
        }

        bool touches = TouchesTarget(paths, target.RelativePath, target.IsFolder);
        string count = files.Length == 1 ? "1 changed file" : $"{files.Length:N0} changed files";
        Commit commit = new()
        {
            Hash = null,
            Message = "Working tree",
            Author = "local",
            Date = "now",
            Refs = null,
            Parent = [],
        };
        return new HistoryEntry(commit, touches, $"Working tree · {count}", IsWorkingTree: true);
    }

    private static HistoryEntry[] PrependWorkingTree(HistoryEntry[] entries, HistoryEntry workingTree)
    {
        HistoryEntry[] result = new HistoryEntry[entries.Length + 1];
        Commit worktreeCommit = workingTree.Commit;
        result[0] = workingTree with
        {
            Commit = new Commit
            {
                Hash = worktreeCommit.Hash,
                Message = worktreeCommit.Message,
                Author = worktreeCommit.Author,
                Date = worktreeCommit.Date,
                Refs = worktreeCommit.Refs,
                Parent = entries.Length > 0 ? [1] : [],
            },
        };
        for (int i = 0; i < entries.Length; i++)
        {
            Commit commit = entries[i].Commit;
            int[] sourceParents = commit.Parent ?? [];
            int[] parents = new int[sourceParents.Length];
            for (int p = 0; p < sourceParents.Length; p++)
            {
                parents[p] = sourceParents[p] >= 0 ? sourceParents[p] + 1 : -1;
            }
            result[i + 1] = entries[i] with
            {
                Commit = new Commit
                {
                    Hash = commit.Hash,
                    Message = commit.Message,
                    Author = commit.Author,
                    Date = commit.Date,
                    Refs = commit.Refs,
                    Parent = parents,
                },
            };
        }
        return result;
    }

    private static async Task<CommitFile[]> ReadWorkingTreeFilesAsync(string root, CancellationToken token)
    {
        (bool ok, string output) = await RunAsync(
            ["-C", root, "status", "--porcelain=v1", "-z", "--untracked-files=all"], token,
            maxOutputChars: 4 * 1024 * 1024, timeout: TimeSpan.FromSeconds(10));
        if (!ok || output.Length == 0)
        {
            return [];
        }

        string[] tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        List<CommitFile> files = new();
        for (int i = 0; i < tokens.Length; i++)
        {
            string line = tokens[i];
            if (line.Length < 4)
            {
                continue;
            }

            char x = line[0];
            char y = line[1];
            if (x == '!' && y == '!')
            {
                continue;
            }

            string path = line[3..];
            string status;
            if (x == '?' && y == '?')
            {
                status = "A";
            }
            else if (x == 'U' || y == 'U' || (x == 'A' && y == 'A') || (x == 'D' && y == 'D'))
            {
                status = "U";
            }
            else
            {
                char code = x != ' ' ? x : y;
                status = code == '?' ? "A" : code.ToString();
            }

            string oldPath = status == "A" ? string.Empty : path;
            if (status is "R" or "C" && i + 1 < tokens.Length)
            {
                oldPath = tokens[++i];
            }
            files.Add(new CommitFile(status, path, oldPath));
        }
        return [.. files];
    }

    public static async Task<CommitDetail> ReadWorkingTreeDetailAsync(string root, CancellationToken token)
    {
        CommitFile[] files = await ReadWorkingTreeFilesAsync(root, token);
        string body = files.Length == 0
            ? "No uncommitted changes."
            : files.Length == 1
                ? "1 uncommitted file compared with HEAD."
                : $"{files.Length:N0} uncommitted files compared with HEAD.";
        return new CommitDetail(WorkingTreeHash, "Working tree", body, "local", "now", string.Empty, files);
    }

    private static async Task<CommitFileDiff> ReadWorkingTreeFileDiffAsync(
        string root, CommitFile file, CancellationToken token)
    {
        const int maxFileChars = 32 * 1024 * 1024;
        string newText = string.Empty;
        string oldText = string.Empty;
        bool deleted = file.Status.StartsWith("D", StringComparison.Ordinal);
        bool added = file.Status.StartsWith("A", StringComparison.Ordinal);
        string oldPath = file.OldPath.Length > 0 ? file.OldPath : file.Path;

        if (!deleted)
        {
            string fullPath = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
            FileInfo info = new(fullPath);
            if (!info.Exists || info.Length > maxFileChars)
            {
                throw new IOException("Could not read the working tree file.");
            }
            try
            {
                newText = await File.ReadAllTextAsync(fullPath, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                throw new IOException("Could not read the working tree file.", error);
            }
        }

        if (!added)
        {
            (bool ok, string output) = await RunAsync(
                ["-C", root, "show", $"HEAD:{oldPath}"], token, maxFileChars, TimeSpan.FromSeconds(15));
            if (ok)
            {
                oldText = output;
            }
        }

        string oldTitle = added ? "(new file)" : $"HEAD/{oldPath}";
        string newTitle = deleted ? "(deleted)" : $"working/{file.Path}";
        return new CommitFileDiff(WorkingTreeHash, file.Path, oldText, newText, oldTitle, newTitle, deleted);
    }

    private static async Task<Dictionary<string, List<string>>> ReadMergeFilesAsync(
        string root, List<string> hashes, CancellationToken token)
    {
        Dictionary<string, List<string>> result = new(StringComparer.Ordinal);
        if (hashes.Count == 0)
        {
            return result;
        }

        List<string> arguments = ["-C", root, "log", "--no-walk=unsorted", "--format=%x1e%H",
            "--name-only", "-m", "--first-parent"];
        arguments.AddRange(hashes);
        (bool ok, string output) = await RunAsync(
            [.. arguments], token, maxOutputChars: 8 * 1024 * 1024, timeout: TimeSpan.FromSeconds(20));
        if (!ok)
        {
            return result;
        }

        foreach (string record in output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] lines = record.Split('\n');
            if (lines.Length == 0)
            {
                continue;
            }

            string hash = lines[0].TrimEnd('\r');
            if (hash.Length == 0)
            {
                continue;
            }

            List<string> files = new();
            for (int i = 1; i < lines.Length; i++)
            {
                string path = lines[i].TrimEnd('\r').Trim();
                if (path.Length > 0)
                {
                    files.Add(path);
                }
            }
            result[hash] = files;
        }

        return result;
    }

    private static async Task<List<string>> ReadChangedFilesAsync(
        string root, string hash, bool merge, CancellationToken token)
    {
        List<string> arguments = ["-C", root, "diff-tree", "--no-commit-id", "--name-only", "-r", "-z"];
        if (merge)
        {
            arguments.Add("-m");
            arguments.Add("--first-parent");
        }
        arguments.Add("--root");
        arguments.Add(hash);
        (bool ok, string output) = await RunAsync(
            [.. arguments], token, maxOutputChars: 4 * 1024 * 1024, timeout: TimeSpan.FromSeconds(10));
        if (!ok || output.Length == 0)
        {
            return new List<string>();
        }

        string[] tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return new List<string>(tokens);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool TouchesTarget(List<string> files, string target, bool isFolder)
    {
        if (target == ".")
        {
            return files.Count > 0;
        }

        foreach (string file in files)
        {
            if (file.Equals(target, PathComparison))
            {
                return true;
            }

            if (isFolder && file.StartsWith(target + "/", PathComparison))
            {
                return true;
            }
        }

        return false;
    }


    public static async Task<CommitDetail> ReadCommitDetailAsync(string workDir, string hash, CancellationToken token)
    {
        const string format = "%H%x1f%an%x1f%ad%x1f%s%x1f%b%x1f%D%x1e";
        (bool metaOk, string meta) = await RunAsync(
            ["-C", workDir, "show", "-s", "--no-color", "--date=short", $"--format={format}", hash], token,
            maxOutputChars: 512 * 1024, timeout: TimeSpan.FromSeconds(10));
        if (!metaOk)
        {
            throw new IOException("Could not read commit details.");
        }

        string[] fields = meta.Split('\x1e', StringSplitOptions.RemoveEmptyEntries);
        string[] head = fields.Length > 0 ? fields[0].Split('\x1f') : [];
        string commitHash = head.Length > 0 && head[0].Length > 0 ? head[0] : hash;
        string author = head.Length > 1 ? head[1] : string.Empty;
        string date = head.Length > 2 ? head[2] : string.Empty;
        string subject = head.Length > 3 ? head[3] : string.Empty;
        string rawBody = head.Length > 4 ? head[4] : string.Empty;
        int bodyStart = 0;
        while (bodyStart < rawBody.Length && rawBody[bodyStart] is '\r' or '\n')
        {
            bodyStart++;
        }
        string body = rawBody[bodyStart..].Trim();
        string refs = head.Length > 5 ? head[5] : string.Empty;

        (bool filesOk, string filesOutput) = await RunAsync(
            ["-C", workDir, "diff-tree", "--no-commit-id", "--name-status", "-r", "-M", "-m", "--first-parent", "--root", "-z", hash], token,
            maxOutputChars: 2 * 1024 * 1024, timeout: TimeSpan.FromSeconds(10));
        CommitFile[] files = filesOk ? ParseCommitFiles(filesOutput) : [];
        return new CommitDetail(commitHash, subject, body, author, date, refs, files);
    }

    public static async Task<CommitFileDiff> ReadCommitFileDiffAsync(
        string root, string hash, CommitFile file, CancellationToken token)
    {
        if (hash == WorkingTreeHash)
        {
            return await ReadWorkingTreeFileDiffAsync(root, file, token);
        }

        const int maxFileChars = 32 * 1024 * 1024;
        string newText = string.Empty;
        string oldText = string.Empty;
        bool deleted = file.Status.StartsWith("D", StringComparison.Ordinal);
        bool added = file.Status.StartsWith("A", StringComparison.Ordinal);
        string oldPath = file.OldPath.Length > 0 ? file.OldPath : file.Path;

        if (!deleted)
        {
            (bool ok, string output) = await RunAsync(
                ["-C", root, "show", $"{hash}:{file.Path}"], token, maxFileChars, TimeSpan.FromSeconds(15));
            if (!ok)
            {
                throw new IOException("Could not read the file at this commit.");
            }
            newText = output;
        }

        if (!added)
        {
            (bool ok, string output) = await RunAsync(
                ["-C", root, "show", $"{hash}^:{oldPath}"], token, maxFileChars, TimeSpan.FromSeconds(15));
            if (ok)
            {
                oldText = output;
            }
        }

        string oldTitle = added ? "(new file)" : $"parent/{oldPath}";
        string shortHash = hash.Length <= 8 ? hash : hash[..8];
        string newTitle = deleted ? "(deleted)" : $"{shortHash}/{file.Path}";
        return new CommitFileDiff(hash, file.Path, oldText, newText, oldTitle, newTitle, deleted);
    }

    private static async Task<string?> GetRootAsync(string dir, CancellationToken token)
    {
        (bool ok, string output) = await RunAsync(
            ["-C", dir, "rev-parse", "--show-toplevel"], token,
            maxOutputChars: 64 * 1024, timeout: TimeSpan.FromSeconds(5));
        string root = output.Trim();
        return ok && root.Length > 0 ? Path.GetFullPath(root) : null;
    }

    private static string RelativePath(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path).Replace('\\', '/').TrimEnd('/');
        if (relative.Length == 0 || relative == ".")
        {
            return ".";
        }

        return relative.StartsWith("./", StringComparison.Ordinal) ? relative[2..] : relative;
    }

    private static CommitFile[] ParseCommitFiles(string output)
    {
        List<CommitFile> files = new();
        string[] tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        while (i < tokens.Length)
        {
            string status = tokens[i++];
            if (status.Length == 0)
            {
                continue;
            }

            char code = status[0];
            if (code is 'R' or 'C')
            {
                if (i + 1 >= tokens.Length)
                {
                    break;
                }

                string oldPath = tokens[i++];
                string newPath = tokens[i++];
                files.Add(new CommitFile(status, newPath, oldPath));
            }
            else
            {
                if (i >= tokens.Length)
                {
                    break;
                }

                string path = tokens[i++];
                files.Add(new CommitFile(status, path, code == 'A' ? string.Empty : path));
            }
        }

        return [.. files];
    }

    private static BlameData ParseBlame(string output)
    {
        List<string> lines = new();
        List<int> lineCommit = new();
        List<BlameCommit> commits = new();
        Dictionary<string, int> index = new(StringComparer.Ordinal);
        int headerCommit = -1;
        int position = 0;

        while (position < output.Length)
        {
            int end = output.IndexOf('\n', position);
            if (end < 0)
            {
                end = output.Length;
            }

            ReadOnlySpan<char> line = output.AsSpan(position, end - position);
            position = end + 1;
            if (line.IsEmpty)
            {
                continue;
            }

            if (line[0] == '\t')
            {
                if (headerCommit >= 0)
                {
                    ReadOnlySpan<char> content = line[1..];
                    if (content.Length > 0 && content[^1] == '\r')
                    {
                        content = content[..^1];
                    }

                    lines.Add(content.ToString());
                    lineCommit.Add(headerCommit);
                }
                headerCommit = -1;
                continue;
            }

            if (TryBlameHeader(line, out ReadOnlySpan<char> hashSpan))
            {
                string hash = hashSpan.ToString();
                if (!index.TryGetValue(hash, out headerCommit))
                {
                    headerCommit = commits.Count;
                    index[hash] = headerCommit;
                    commits.Add(new BlameCommit(hash, string.Empty, string.Empty, 0));
                }
                continue;
            }

            if (headerCommit < 0)
            {
                continue;
            }

            BlameCommit commit = commits[headerCommit];
            if (line.StartsWith("author ", StringComparison.Ordinal))
            {
                commit.Author = line[7..].ToString();
            }
            else if (line.StartsWith("summary ", StringComparison.Ordinal))
            {
                commit.Summary = line[8..].ToString();
            }
            else if (line.StartsWith("author-time ", StringComparison.Ordinal)
                && long.TryParse(line[12..], NumberStyles.Integer, CultureInfo.InvariantCulture, out long time))
            {
                commit.Time = time;
            }

            commits[headerCommit] = commit;
        }

        return new BlameData([.. lines], [.. lineCommit], [.. commits]);
    }

    private static bool TryBlameHeader(ReadOnlySpan<char> line, out ReadOnlySpan<char> hash)
    {
        hash = default;
        int length = 0;
        while (length < line.Length && Uri.IsHexDigit(line[length]))
        {
            length++;
        }

        if (length < 40 || length >= line.Length || line[length] != ' ')
        {
            return false;
        }

        hash = line[..length];
        return true;
    }

    private static async Task<(bool Ok, string Output)> RunAsync(
        string[] args, CancellationToken token,
        int maxOutputChars = 64 * 1024 * 1024, TimeSpan? timeout = null)
    {
        ProcessStartInfo startInfo = new("git")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        foreach (string argument in args)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = new()
        { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return (false, string.Empty);
            }

            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            linked.CancelAfter(timeout ?? Timeout);

            // Drain both pipes while waiting, with a hard output cap so blame
            // or a pathological repository cannot allocate without bound.
            Task<string> stdout = ReadBoundedAsync(process.StandardOutput, maxOutputChars, linked.Token);
            Task<string> stderr = ReadBoundedAsync(process.StandardError, Math.Min(maxOutputChars, 1024 * 1024), linked.Token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(linked.Token));

            return (process.ExitCode == 0, await stdout);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            try
            { process.Kill(entireProcessTree: true); }
            catch { }
            return (false, string.Empty);
        }
        catch
        {
            return (false, string.Empty);
        }
    }

    private static async Task<string> ReadBoundedAsync(TextReader reader, int maxChars, CancellationToken token)
    {
        StringBuilder text = new(Math.Min(maxChars, 16 * 1024));
        char[] buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            if (text.Length + read > maxChars)
            {
                throw new OperationCanceledException("git output exceeded its limit.");
            }

            text.Append(buffer, 0, read);
        }
        return text.ToString();
    }
}

internal sealed class IconImage : IDisposable
{
    public int Width;
    public int Height;
    public byte[]? Rgba;
    public string? TempPath;

    public void Dispose()
    {
        if (TempPath is not { } path)
        {
            return;
        }

        TempPath = null;
        _ = Task.Run(() =>
        {
            try
            { File.Delete(path); }
            catch { }
        });
    }
}

/// <summary>
/// Windows icon preview without adding a platform imaging dependency. Modern
/// ICO files embed PNGs; older ones embed a DIB plus a 1-bit AND mask.
/// </summary>
internal static class IconFiles
{
    private const int MaxFileBytes = 64 * 1024 * 1024;
    private const int MaxDimension = 1024;
    private const int MaxPixels = 4 * 1024 * 1024;

    public static bool IsIcon(string path) =>
        Path.GetExtension(path.AsSpan()).Equals(".ico", StringComparison.OrdinalIgnoreCase);

    public static async Task<IconImage?> ReadAsync(string path, CancellationToken token)
    {
        try
        {
            FileInfo info = new(path);
            if (!info.Exists || info.Length > MaxFileBytes)
            {
                return null;
            }

            await using FileStream stream = new(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] bytes = new byte[(int)info.Length];
            int read = 0;
            while (read < bytes.Length)
            {
                int count = await stream.ReadAsync(bytes.AsMemory(read), token);
                if (count == 0)
                {
                    return null;
                }

                read += count;
            }
            if (!TrySelect(bytes, out int offset, out int length, out int width, out int height, out bool png))
            {
                return null;
            }

            if (png)
            {
                string tempPath = Path.Combine(Path.GetTempPath(), $"cuisharp-icon-{Guid.NewGuid():N}.png");
                FileStream temp = new(tempPath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.Read, 4096, FileOptions.Asynchronous);
                try
                {
                    await temp.WriteAsync(bytes.AsMemory(offset, length), token);
                    await temp.FlushAsync(token);
                    temp.Dispose();
                    return new IconImage { Width = width, Height = height, TempPath = tempPath };
                }
                catch
                {
                    temp.Dispose();
                    throw;
                }
            }

            byte[]? rgba = DecodeDib(bytes.AsSpan(offset, length), out width, out height);
            return rgba is null ? null : new IconImage { Width = width, Height = height, Rgba = rgba };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool TrySelect(
        byte[] bytes, out int offset, out int length, out int width, out int height, out bool png)
    {
        offset = 0;
        length = 0;
        width = 0;
        height = 0;
        png = false;
        if (bytes.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(bytes) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2, 2)) != 1)
        {
            return false;
        }

        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
        if (count == 0 || count > 256 || 6 + count * 16 > bytes.Length)
        {
            return false;
        }

        long bestPng = -1L;
        long bestDib = -1L;
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + i * 16;
            int w = bytes[entry] == 0 ? 256 : bytes[entry];
            int h = bytes[entry + 1] == 0 ? 256 : bytes[entry + 1];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(entry + 8, 4));
            uint start = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(entry + 12, 4));
            if (size == 0 || start > bytes.Length || size > bytes.Length - start)
            {
                continue;
            }

            bool isPng = size >= 24 && bytes.AsSpan((int)start, 8).SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
            if (isPng)
            {
                w = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan((int)start + 16, 4));
                h = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan((int)start + 20, 4));
                if (!ValidSize(w, h))
                {
                    continue;
                }
            }
            else if (size < 40)
            {
                continue;
            }

            long area = (long)w * h;
            if (isPng ? area > bestPng : area > bestDib)
            {
                if (isPng)
                {
                    bestPng = area;
                }
                else
                {
                    bestDib = area;
                }

                offset = (int)start;
                length = (int)size;
                width = w;
                height = h;
                png = isPng;
            }
        }
        return offset > 0 && length > 0;
    }

    private static bool ValidSize(int width, int height) =>
        width is > 0 and <= MaxDimension && height is > 0 and <= MaxDimension
        && (long)width * height <= MaxPixels;

    private static byte[]? DecodeDib(ReadOnlySpan<byte> bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 40)
        {
            return null;
        }

        int header = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (header < 40 || header > bytes.Length)
        {
            return null;
        }

        width = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(4, 4));
        int storedHeight = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(8, 4));
        ushort bits = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(14, 2));
        uint compression = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(16, 4));
        if (!ValidSize(width, Math.Abs(storedHeight / 2)) || compression != 0
            || bits is not (1 or 4 or 8 or 16 or 24 or 32))
        {
            return null;
        }

        height = Math.Abs(storedHeight / 2);
        bool topDown = storedHeight < 0;
        int colors = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(32, 4));
        int paletteCount = bits <= 8 ? (colors > 0 ? colors : 1 << bits) : 0;
        if (paletteCount > 256)
        {
            return null;
        }

        int palette = header;
        if (palette + paletteCount * 4 > bytes.Length)
        {
            return null;
        }

        int stride = ((width * bits + 31) / 32) * 4;
        int maskStride = ((width + 31) / 32) * 4;
        int maskOffset = palette + stride * height;
        bool hasMask = maskOffset + maskStride * height <= bytes.Length;
        byte[] rgba = new byte[width * height * 4];

        for (int y = 0; y < height; y++)
        {
            int sourceY = topDown ? y : height - 1 - y;
            int row = palette + sourceY * stride;
            for (int x = 0; x < width; x++)
            {
                byte b, g, r, a = 255;
                switch (bits)
                {
                    case 32:
                        int p = row + x * 4;
                        b = bytes[p];
                        g = bytes[p + 1];
                        r = bytes[p + 2];
                        a = bytes[p + 3];
                        break;
                    case 24:
                        p = row + x * 3;
                        b = bytes[p];
                        g = bytes[p + 1];
                        r = bytes[p + 2];
                        break;
                    case 16:
                        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(row + x * 2, 2));
                        r = (byte)(((value >> 10) & 31) * 255 / 31);
                        g = (byte)(((value >> 5) & 31) * 255 / 31);
                        b = (byte)((value & 31) * 255 / 31);
                        break;
                    default:
                        int index = IndexAt(bytes, row, x, bits);
                        if (index >= paletteCount)
                        {
                            return null;
                        }

                        p = palette + index * 4;
                        b = bytes[p];
                        g = bytes[p + 1];
                        r = bytes[p + 2];
                        break;
                }

                if (hasMask && (bytes[maskOffset + sourceY * maskStride + x / 8] & (0x80 >> (x & 7))) != 0)
                {
                    a = 0;
                }

                int target = (y * width + x) * 4;
                rgba[target] = r;
                rgba[target + 1] = g;
                rgba[target + 2] = b;
                rgba[target + 3] = a;
            }
        }
        return rgba;
    }

    private static int IndexAt(ReadOnlySpan<byte> bytes, int row, int x, int bits) => bits switch
    {
        8 => bytes[row + x],
        4 => (bytes[row + x / 2] >> (x % 2 == 0 ? 4 : 0)) & 0x0f,
        1 => (bytes[row + x / 8] >> (7 - (x & 7))) & 1,
        _ => 0,
    };
}

internal static class ImageFiles
{
    public static bool IsPreviewable(string path)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(path.AsSpan());
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ico", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsImage(string path)
    {
        if (IsPreviewable(path))
        {
            return true;
        }

        ReadOnlySpan<char> ext = Path.GetExtension(path.AsSpan());
        return ext.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tiff", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".svg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ico", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".heic", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsMarkdown(string path)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(path.AsSpan());
        return ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A link's destination as a file on disk, relative to the document that
    /// named it. Web and data URLs have no local file and answer false.
    /// </summary>
    public static bool TryResolve(string url, string dir, out string full) =>
        TryResolvePath(url, dir, out full) && File.Exists(full);

    /// <summary>
    /// The same, for a link that is followed rather than drawn: a folder counts,
    /// and so does a path that is not there — the page that opens says so.
    /// </summary>
    public static bool TryResolvePath(string url, string dir, out string full)
    {
        full = string.Empty;

        string value = url.Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (value.Length >= 2 && value[0] == '<' && value[^1] == '>')
        {
            value = value[1..^1].Trim();
        }

        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri))
        {
            if (!uri.IsFile)
            {
                return false;
            }

            value = uri.LocalPath;
        }

        int fragment = value.IndexOf('#');
        if (fragment >= 0)
        {
            value = value[..fragment];
        }

        if (value.Length == 0)
        {
            return false;
        }

        try
        { value = Uri.UnescapeDataString(value); }
        catch (UriFormatException) { }
        try
        { full = Path.GetFullPath(value, dir); }
        catch { return false; }

        return true;
    }
}

/// The handful of window calls the sample needs on top of CUI's own window APIs.
[SupportedOSPlatform("windows")]
internal static unsafe class Native
{
    internal const int SmCxScreen = 0;
    internal const int SmCyScreen = 1;
    internal const int SmCxWorkarea = 78;
    internal const int SmCyWorkarea = 79;

    internal const uint SwpNosize = 0x0001;
    internal const uint SwpNoactivate = 0x0010;

    private const int GwlWndproc = -4;
    private const uint WmXButtonUp = 0x020C;
    private const int XButton1 = 1;

    private static nint _previous;   // the window procedure this one wraps
    private static int _back;        // a Back click, waiting for the next frame

    /// <summary>
    /// Catches the mouse's Back button. CUI's window has no message for it —
    /// its backends map the left, right and middle buttons and nothing else —
    /// so the window procedure is wrapped and XBUTTON1 read here, the same way
    /// CuiSharp wraps it for live resizing. Every other message, and every
    /// other button, goes on to the procedure that was there.
    /// </summary>
    internal static void HookBackButton(nint hwnd)
    {
        if (hwnd == 0 || _previous != 0)
        {
            return;
        }

        nint proc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&OnMessage;
        _previous = SetWindowLongPtr(hwnd, GwlWndproc, proc);
    }

    /// True once per press of the mouse's Back button.
    internal static bool TakeBack() => Interlocked.Exchange(ref _back, 0) != 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam)
    {
        if (message == WmXButtonUp && (int)((long)wParam >> 16) == XButton1)
        {
            Volatile.Write(ref _back, 1);
            return 0;   // swallowed: nothing behind us wants a Back click
        }

        return _previous == 0 ? 0 : CallWindowProc(_previous, hwnd, message, wParam, lParam);
    }

    [DllImport("user32.dll")]
    internal static extern int SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    internal static extern int GetWindowRect(nint hWnd, out Rect rect);

    [DllImport("user32.dll")]
    internal static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern nint CallWindowProc(nint previous, nint hWnd, uint message, nint wParam, nint lParam);

    internal struct Rect
    {
        internal int Left, Top, Right, Bottom;
    }
}
