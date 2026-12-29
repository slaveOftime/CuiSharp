// #:project ../src/CuiSharp/CuiSharp.csproj
#:package CuiSharp@1.6.0-rc.2

// Kanban — a native board and calendar over one JSON file, with optional Git sync and Microsoft 365.
//
//   run     dotnet run kanban.cs [-- --data board.json] [--no-git]
//   ship    dotnet publish kanban.cs -c Release -o .
//   drive   dotnet cui tree|png|session -p kanban.cs
//
// STRUCTURE (top to bottom)
//   Entry            KanbanApp -> CuiApp.Run -> Shutdown
//   Models           TaskItem, BoardColumn, settings, sync records
//   AppTheme         the design tokens this app draws with
//   KanbanApp        frame shell: header, body, footer, overlays, persistence
//   BoardStore       read and write the board JSON atomically
//   LocalStore       machine-local window, view and calendar choices
//   GraphClient      Microsoft sign-in and calendar sync
//   IcsClient        read-only subscribed .ics calendars
//   IcsCalendar      RFC 5545 reader and recurrence expansion
//   TokenStore       DPAPI-protected Microsoft token cache
//   Screens          monitor geometry for saved placements
//   DesktopPin       keep the window behind normal windows / on Show Desktop
//   Git              commit and push the board file only
//   KanbanJsonContext source-generated JSON
//
// CRITICAL
//   - A frame is synchronous; network, disk and Git run through Mutation/Progressive.
//   - Ui and every scope are ref structs: `using`, never capture, never await.
//   - Board JSON holds task text and reference paths; tokens never enter it.
//   - Only the board JSON is ever staged or committed.
//   - Passwords and tokens stay in local app data, never in the board.
#:property PublishAot=true
#:property AllowUnsafeBlocks=true
#:property OutputType=WinExe
#:property ApplicationIcon=kanban.ico
#:property OptimizationPreference=Size
#:property InvariantGlobalization=true
#:property StripSymbols=true

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using CuiSharp;
using CuiSharp.Hosting;
using Microsoft.Win32;

KanbanApp app = new(args);
try
{
    return CuiApp.Run(app.Options, app.Draw);
}
finally
{
    app.Shutdown();
}

internal enum ViewMode { Board, Month, Week }
internal enum Priority { Low, Normal, High }
internal enum ConfirmAction { None, DeleteTask, ReloadData }

internal sealed class BoardColumn
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name = "Backlog";
    public int Limit;
    public Tone Tone = Tone.Neutral;
    public bool IsDone;
}

internal sealed class TaskReference
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsFolder { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
}

internal sealed class TaskItem
{
    public int Id { get; set; }
    public string Title = "";
    public string Notes = "";
    public string ColumnId { get; set; } = "";
    public Priority Priority { get; set; } = Priority.Normal;
    public DateOnly? Due { get; set; }

    // A task picked from the calendar can own a real duration. AllDay tasks
    // (and every task created from the due-date field) leave both null.
    public bool AllDay { get; set; } = true;
    public DateTime? StartsAt { get; set; }
    public DateTime? EndsAt { get; set; }

    public List<TaskReference> References { get; set; } = [];
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string OutlookEventId { get; set; } = "";
    public string OutlookCalendarId { get; set; } = "";
    public string CalendarFingerprint { get; set; } = "";
    [JsonIgnore]
    public string DueLabel = "";

    public TaskItem Clone()
    {
        TaskItem copy = (TaskItem)MemberwiseClone();
        copy.References = [];
        for (int i = 0; i < References.Count; i++)
        {
            TaskReference reference = References[i];
            copy.References.Add(new TaskReference
            {
                Name = reference.Name,
                Path = reference.Path,
                IsFolder = reference.IsFolder,
                AddedUtc = reference.AddedUtc,
            });
        }
        return copy;
    }
}

/// <summary>The one hash the board and the calendar compare: task text plus its schedule.</summary>
internal static class TaskFingerprint
{
    public static string Of(TaskItem task)
    {
        string value = $"{task.Title}\n{task.Notes}\n{task.Due:yyyy-MM-dd}\n{task.AllDay}\n{task.StartsAt:O}\n{task.EndsAt:O}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
}

internal sealed class ShortcutBinding
{
    public int Mods { get; set; }
    public Key Key { get; set; } = Key.None;

    public KeyCombo ToCombo() => new(Mods, Key);
}

internal sealed class ShortcutSettings
{
    public ShortcutBinding NewTask { get; set; } = Shortcut(KeyMods.Primary, Key.N);
    public ShortcutBinding Search { get; set; } = Shortcut(KeyMods.Primary, Key.F);
    public ShortcutBinding Board { get; set; } = Shortcut(KeyMods.Primary, Key.D1);
    public ShortcutBinding Month { get; set; } = Shortcut(KeyMods.Primary, Key.D2);
    public ShortcutBinding Week { get; set; } = Shortcut(KeyMods.Primary, Key.D3);
    public ShortcutBinding Settings { get; set; } = Shortcut(KeyMods.Primary, Key.Comma);
    public ShortcutBinding Save { get; set; } = Shortcut(KeyMods.Primary, Key.S);
    public ShortcutBinding SyncCalendar { get; set; } = Shortcut(KeyMods.Primary | Mods.Shift, Key.C);

    private static ShortcutBinding Shortcut(Mods mods, Key key) => new() { Mods = (int)mods, Key = key };
}

internal sealed class CalendarSettings
{
    // Microsoft Graph Command Line Tools is a public client. This is an application ID, not a secret.
    // A real product ships its own public client ID here; users still only click Sign in.
    public const string DefaultClientId = "14d82eec-204b-4c2f-b7e8-296a70dab67e";
    public const string DefaultTenant = "common";

    public string ClientId = DefaultClientId;
    public string Tenant = DefaultTenant;
    public bool CustomApp;
    public bool AutoSync = true;
    public bool IncludeDueTasks;
    public int DaysBefore = 14;
    public int DaysAfter = 60;

    /// <summary>The client the app actually uses; the fields are only for the advanced Entra case.</summary>
    [JsonIgnore]
    public string EffectiveClientId => CustomApp && ClientId.Trim().Length > 0 ? ClientId.Trim() : DefaultClientId;

    [JsonIgnore]
    public string EffectiveTenant => CustomApp && Tenant.Trim().Length > 0 ? Tenant.Trim() : DefaultTenant;

    public CalendarSettings Clone() => new()
    {
        ClientId = ClientId,
        Tenant = Tenant,
        CustomApp = CustomApp,
        AutoSync = AutoSync,
        IncludeDueTasks = IncludeDueTasks,
        DaysBefore = DaysBefore,
        DaysAfter = DaysAfter,
    };
}

internal sealed class AppSettings
{
    public string ThemeMode { get; set; } = "Dark";
    public Accent Accent { get; set; } = Accent.Violet;
    public float Radius = 8;
    public bool Compact = true;
    public bool FollowSystemTheme;
    public bool ReducedMotion;
    public bool AutoSave = true;
    public bool GitAutoSync = true;
    public ShortcutSettings Shortcuts { get; set; } = new();
    public CalendarSettings Calendar { get; set; } = new();
}

internal sealed class KanbanData
{
    public int SchemaVersion { get; set; } = 1;
    public string Title = "Kanban";
    public List<BoardColumn> Columns { get; set; } = [];
    public List<TaskItem> Tasks { get; set; } = [];
    public List<PendingEventDelete> PendingEventDeletes { get; set; } = [];
    public AppSettings Settings { get; set; } = new();

    public static KanbanData CreateDefault()
    {
        BoardColumn backlog = new()
        { Name = "Backlog", Tone = Tone.Neutral };
        BoardColumn progress = new()
        { Name = "In progress", Tone = Tone.Info, Limit = 3 };
        BoardColumn waiting = new()
        { Name = "Pending", Tone = Tone.Warning, Limit = 3 };
        BoardColumn done = new()
        { Name = "Done", Tone = Tone.Success, IsDone = true };
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        return new KanbanData
        {
            Columns = [backlog, progress, waiting, done],
            Tasks =
            [
                new TaskItem { Id = 1, Title = "Plan the next sprint", Notes = "Choose a small, useful goal.", ColumnId = backlog.Id, Priority = Priority.High, Due = today.AddDays(2) },
                new TaskItem { Id = 2, Title = "Build the first feature", Notes = "Keep the first pass focused.", ColumnId = progress.Id, Due = today.AddDays(5) },
                new TaskItem { Id = 3, Title = "Review references", Notes = "Drop files or folders onto a card to attach them.", ColumnId = waiting.Id, Priority = Priority.Low },
                new TaskItem { Id = 4, Title = "Set up the board", ColumnId = done.Id },
            ],
        };
    }
}

internal sealed class LocalSettings
{
    public ViewMode View { get; set; }
    public int MonthYear { get; set; }
    public int Month { get; set; }
    public int Day { get; set; }
    public DateOnly? SavedToday { get; set; }
    public int SettingsTab;
    public string DataPath { get; set; } = "";
    public string CalendarId { get; set; } = "";
    public string CalendarName { get; set; } = "";
    public bool AutoStart;
    public bool Lunar;

    // A local preference, not board data: staying on the desktop is about this machine's shell.
    public bool StayOnDesktop = true;

    // ICS URLs are publish secrets, so they stay beside the tokens, never in kanban.json.
    public List<IcsSubscription> IcsFeeds { get; set; } = [];
}

internal sealed class IcsSubscription
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
}

internal sealed class CalendarSource
{
    public int TaskId { get; set; }
    public GraphEvent? Event { get; set; }
}

internal readonly record struct MonthItem(
    string Title, string Detail, DateOnly Start, DateOnly End, float Time, bool AllDay, Tone Tone, CalendarSource Source, bool Done = false);

internal sealed class WeekItem
{
    public CalendarEvent Event;
    public CalendarSource Source = null!;
    public bool AllDay;
}

internal sealed record AuthProgress(string Phase, string Code = "", string Uri = "", string Message = "", string Account = "");

internal sealed record PersistResult(long Version, string Message, string? Error = null)
{
    public Tone Tone => Error is null ? Tone.Success : Tone.Danger;
}

internal sealed record DataSwitchResult(string Path, KanbanData Data, string? Error);

internal sealed class CalendarSyncRequest
{
    public required CalendarSettings Settings { get; set; }
    public required DateOnly From { get; set; }
    public required DateOnly To { get; set; }
    public required string CalendarId { get; set; }
    public required TaskItem[] Tasks { get; set; }
    public required PendingEventDelete[] PendingDeletes { get; set; }
}

internal readonly record struct PendingEventDelete(string EventId, string CalendarId);
internal sealed record TaskCalendarUpdate(int TaskId, string EventId, string CalendarId, string Fingerprint, string SourceFingerprint);
internal sealed record DeletedCalendarEvent(string EventId, string CalendarId);

internal sealed class CalendarSyncResult
{
    public required List<GraphEvent> Events { get; set; }
    public required List<GraphCalendar> Calendars { get; set; }
    public required string Account { get; set; }
    public required string CalendarId { get; set; }
    public required string CalendarName { get; set; }
    public required string RequestedCalendarId { get; set; }
    public required List<TaskCalendarUpdate> TaskUpdates { get; set; }
    public required List<DeletedCalendarEvent> DeletedEvents { get; set; }
    public required List<string> Warnings { get; set; }
    public DateTime SyncedUtc { get; set; } = DateTime.UtcNow;
}

internal static class AppTheme
{
    public static void ApplyAppTheme(this Ui ui, AppSettings settings)
    {
        ThemeStyle style = ui.Style;
        ApplyShape(style, settings);
        ApplyTypography(style, settings);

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

    private static void ApplyShape(ThemeStyle style, AppSettings settings)
    {
        float radius = Math.Clamp(settings.Radius, 0f, 16f);
        style.RadiusControl = radius;
        style.RadiusPanel = radius;
        style.RadiusSurface = radius;

        if (settings.Compact)
        {
            style.ControlSm = 26;
            style.ControlMd = 24;
            style.ControlLg = 32;
        }
        else
        {
            style.ControlSm = 24;
            style.ControlMd = 32;
            style.ControlLg = 36;
        }

        style.Motion = 1;
    }

    private static void ApplyTypography(ThemeStyle style, AppSettings settings)
    {
        style.TextXs = 9;
        style.TextSm = 10;
        style.TextBody = settings.Compact ? 11 : 12;
        style.TextLg = 14;
        style.SetHeading(1, settings.Compact ? 20 : 22);
        style.SetHeading(2, settings.Compact ? 16 : 18);
        style.SetHeading(3, settings.Compact ? 14 : 16);
        style.SetHeading(4, 13);
        style.FontScale = 1;
    }

    private static void ApplyLightPalette(ThemeStyle style)
    {
        style[Token.Background] = Color.Rgba(0xF5F5F755);
        style[Token.Surface] = Color.Rgba(0xFFFFFF37);
        style[Token.SurfaceRaised] = Color.Rgba(0xFFFFFF47);
        style[Token.SurfaceMuted] = Color.Rgba(0xEFF0F353);
        style[Token.Foreground] = Color.Rgb(0x1D1D20);
        style[Token.TextSecondary] = Color.Rgb(0x5D5D66);
        style[Token.TextMuted] = Color.Rgb(0x7D7D87);
        style[Token.Border] = Color.Rgba(0xE2E3E8B0);
        style[Token.BorderSubtle] = Color.Rgb(0xEDEEF2);
        style[Token.BorderStrong] = Color.Rgb(0xC6C7CE);
        style[Token.Hover] = Color.Rgba(0x1D1D200D);
        style[Token.Active] = Color.Rgba(0x1D1D201F);
        style[Token.Scrim] = Color.Rgba(0x1D1D2020);
    }

    private static void ApplyDarkPalette(ThemeStyle style)
    {
        style[Token.Background] = Color.Rgba(0x19191835);
        style[Token.Surface] = Color.Rgba(0x20202037);
        style[Token.SurfaceRaised] = Color.Rgba(0x2A2A2847);
        style[Token.SurfaceMuted] = Color.Rgba(0x23232253);
        style[Token.Foreground] = Color.Rgb(0xEDEDF0);
        style[Token.TextSecondary] = Color.Rgb(0xA6A6AE);
        style[Token.TextMuted] = Color.Rgb(0xB1B1B1);
        style[Token.Border] = Color.Rgba(0x34343C50);
        style[Token.BorderSubtle] = Color.Rgba(0xFFFFFF12);
        style[Token.BorderStrong] = Color.Rgba(0x4A4A55F2);
        style[Token.Hover] = Color.Rgba(0xFFFFFF12);
        style[Token.Active] = Color.Rgba(0xFFFFFF20);
        style[Token.Scrim] = Color.Rgba(0x00000050);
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

/// <summary>The Chinese lunisolar date shown under a day when Settings enables it.</summary>
internal static class LunarDates
{
    private static readonly ChineseLunisolarCalendar Calendar = new();

    private static readonly string[] MonthNames =
        ["", "正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "冬月", "腊月"];

    private static readonly string[] DayNames =
    [
        "", "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
        "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
        "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十",
    ];

    /// <summary>The month name on the first day, the day name otherwise.</summary>
    public static string Cell(DateOnly date)
    {
        (int month, int day, bool leap) = Parts(date);
        return day == 1
            ? (leap ? "闰" : "") + MonthNames[month]
            : DayNames[day];
    }

    public static bool IsMonthStart(DateOnly date) => Parts(date).Day == 1;

    /// <summary>"农历 腊月" on the first day, "农历 腊月初八" otherwise.</summary>
    public static string Header(DateOnly date)
    {
        (int month, int day, bool leap) = Parts(date);
        string name = (leap ? "闰" : "") + MonthNames[month];

        return day == 1 ? $"农历 {name}" : $"农历 {name}{DayNames[day]}";
    }

    /// <summary>
    /// The lunar month number without the leap offset (1..12), the day (1..30), and whether the
    /// month is the leap one. The calendar's month index includes leap months, so it has to be
    /// folded back before the name table is read.
    /// </summary>
    private static (int Month, int Day, bool Leap) Parts(DateOnly date)
    {
        DateTime value = date.ToDateTime(TimeOnly.MinValue);
        int year = Calendar.GetYear(value);
        int month = Calendar.GetMonth(value);
        int day = Calendar.GetDayOfMonth(value);
        int leap = Calendar.GetLeapMonth(year);
        bool isLeap = leap > 0 && month == leap;

        if (leap > 0 && month >= leap)
        {
            month--;
        }

        return (Math.Clamp(month, 1, 12), day, isLeap);
    }
}

internal sealed class KanbanApp
{
    private static readonly string[] ViewLabels = ["Board", "Month", "Week"];
    private static readonly string[] ViewIcons = [Icons.LayoutDashboard, Icons.Calendar, Icons.Calendar];
    private static readonly string[] ThemeIcons = [Icons.Sun, Icons.Moon, Icons.Monitor];
    private static readonly string[] PriorityLabels = ["Low", "Normal", "High"];
    private static readonly string[] ToneLabels = ["Neutral", "Info", "Success", "Warning", "Danger", "Violet", "Teal", "Rose", "Accent"];
    private static readonly Tone[] ToneValues = [Tone.Neutral, Tone.Info, Tone.Success, Tone.Warning, Tone.Danger, Tone.Violet, Tone.Teal, Tone.Rose, Tone.Accent];
    // The week calendar treats Tone.Neutral (0) as "unset" and falls back to the accent.
    // 9 is outside the named tones, so CUI's tone resolver returns TextSecondary (gray).
    private const Tone DoneEventTone = (Tone)9;
    private static readonly string[] AccentLabels = ["Neutral", "Violet", "Blue", "Green", "Amber", "Orange", "Coral", "Rose"];
    private static readonly string[] ThemeLabels = ["Light", "Dark", "System"];
    private static readonly string[] SettingsTabLabels = ["General", "Board", "Calendar", "Shortcuts", "Data"];
    private static readonly string[] MonthDayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    private KanbanData _data = KanbanData.CreateDefault();
    private LocalSettings _local = new();
    private readonly string _localFolder;
    private string _dataPath;
    private string? _gitRoot;
    private bool _gitDisabled;

    // The window reopens where it was: size, place, maximized state and the monitor it was on.
    private readonly WindowPlacementStore _placement;
    private string _autoStartNote = "";
    private int _nextTaskId = 5;
    private bool _dirty;
    private bool _gitRetryPending;
    private string? _loadError;
    private long _dataVersion;
    private string _saveStatus = "Ready";
    private Tone _saveTone = Tone.Neutral;
    private Exception? _lastSaveError;
    private Exception? _lastSyncError;
    private Exception? _lastAuthError;
    private string _syncStatus = "";
    private DateOnly _lastSyncFrom;
    private DateOnly _lastSyncTo;
    private string _lastSyncCalendarId = "";
    private bool _hasSyncRequest;
    private bool _calendarContentDirty = true;
    private bool _initialSyncChecked;
    private bool _authHandled;
    private string? _openedAuthUri;
    private string _search = "";
    private string[] _columnNames = [];
    private string[] _calendarNames = [];
    private MonthItem[] _monthItems = [];
    private readonly float[] _monthCellScroll = new float[42];
    private int _monthScrollMonth = -1;
    private uint _monthWheelId;
    private WeekItem[] _weekItems = [];
    private CalendarEvent[] _weekEvents = [];
    private CalendarEvent[] _weekOriginal = [];
    private Date _month;
    private Date _selectedDay;
    private Date _weekStart;
    private DateOnly _today = DateOnly.FromDateTime(DateTime.Today);
    private bool _calendarCacheDirty = true;
    private TaskItem? _draft;
    private bool _taskOpen;
    private string _taskError = "";
    private bool _settingsOpen;
    private bool _confirmOpen;
    private ConfirmAction _confirmAction;
    private string _confirmTitle = "";
    private string _confirmMessage = "";
    private int _pendingDeleteTaskId;
    private int _dateRangeClicks;
    private GraphEvent? _selectedEvent;
    private bool _eventOpen;
    private string _eventStartLabel = "";
    private string _eventEndLabel = "";
    private int _pendingEditTaskId;
    private string? _pendingNewColumnId;
    private string? _pendingDropColumnId;
    private List<string>? _pendingDrops;
    private readonly DrawFn _drawBoard;
    private readonly PaintFn _paintMonth;
    private readonly PaintFn _paintWeekDrag;
    private readonly PaintFn _paintScrim;
    private readonly PaintFn _paintSheetBackdrop;
    private readonly Mutation<PersistResult> _save;
    private readonly Mutation<DataSwitchResult> _dataSwitch;
    private readonly Mutation _localSave;
    private readonly Mutation<CalendarSyncResult> _sync;
    private readonly Mutation<IcsResult> _ics;
    private readonly IcsClient _icsClient = new();
    private readonly Progressive<AuthProgress> _auth;
    private readonly GraphClient _graph;
    private readonly SemaphoreSlim _persistGate = new(1, 1);
    private string _icsUrl = "";
    private string _icsStatus = "";
    private DateTimeOffset _icsFetchedUtc;
    private DateOnly _icsFrom;
    private DateOnly _icsTo;
    private bool _microsoftOpen;
    private int _appliedThemeMode = -1;
    private Accent _appliedAccent;
    private bool _appliedFollowSystem;
    private bool _appliedReducedMotion;
    private int _summaryOpen = -1;
    private int _summaryDone = -1;
    private string _summaryText = "";
    private Date _weekLabelStart = default;
    private string _weekLabel = "";
    private int _monthLabelYear = -1;
    private int _monthLabelMonth = -1;
    private string _monthLabel = "";
    private bool _monthDragActive;
    private bool _monthDragMoved;
    private bool _weekDragActive;
    private bool _weekDragMoved;
    private int _weekDragDay;
    private float _weekDragStart;
    private float _weekDragEnd;
    private RectF _weekDragRect;
    private int[] _weekColk = [];
    private int[] _weekNcol = [];
    private bool[] _weekLanes = [];
    private DateOnly _monthDragStart;
    private DateOnly _monthDragEnd;
    private DateOnly _monthLastClickDay;
    private double _monthLastClickAt;
    private bool _monthItemDrag;
    private bool _monthItemMoved;
    private MonthItem _monthDragItem;
    private DateOnly _monthDragDay;
    private DateOnly _monthPreviewDay;

    // ---- 1. Window lifecycle ---------------------------------------------

    public KanbanApp(string[] args)
    {
        string? stateHome = Environment.GetEnvironmentVariable("CUISHARP_STATE_HOME");
        _localFolder = string.IsNullOrEmpty(stateHome)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CuiKanban")
            : Path.Combine(stateHome, "CuiKanban");

        _local = LocalStore.Load(Path.Combine(_localFolder, "local.json"));

        string? explicitData = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data" && i + 1 < args.Length)
            {
                explicitData = args[++i];
            }
            else if (args[i] == "--no-git")
            {
                _gitDisabled = true;
            }
        }
        explicitData ??= Environment.GetEnvironmentVariable("KANBAN_DATA");
        bool choseData = !string.IsNullOrWhiteSpace(explicitData);
        if (!string.IsNullOrEmpty(stateHome) && !choseData)
        {
            _gitDisabled = true;
        }

        // Without --data or KANBAN_DATA, reopen the board the user last chose in Settings > Data.
        _local.DataPath ??= "";
        if (!choseData && _local.DataPath.Length > 0)
        {
            explicitData = _local.DataPath;
        }

        _dataPath = Path.GetFullPath(!string.IsNullOrWhiteSpace(explicitData)
            ? explicitData
            : string.IsNullOrEmpty(stateHome)
                ? Path.Combine(FindGitRoot(Environment.CurrentDirectory) ?? FindGitRoot(AppContext.BaseDirectory) ?? _localFolder, "kanban.json")
                : Path.Combine(_localFolder, "kanban.json"));
        _gitRoot = FindGitRoot(Path.GetDirectoryName(_dataPath)!);

        // Remember the effective path, including one supplied with --data, so the next start matches.
        _local.DataPath = _dataPath;
        _local.View = (int)_local.View is >= 0 and <= 2 ? _local.View : ViewMode.Board;
        _local.SettingsTab = Math.Clamp(_local.SettingsTab, 0, 4);
        _local.CalendarId ??= "";
        _local.CalendarName ??= "";
        _local.IcsFeeds ??= [];
        LoadData(_dataPath, false);

        DateTime today = DateTime.Today;
        int year = _local.MonthYear is >= 1 and <= 9999 ? _local.MonthYear : today.Year;
        int month = _local.Month is >= 1 and <= 12 ? _local.Month : today.Month;
        int daysInMonth = DateTime.DaysInMonth(year, month);
        int day = _local.Day >= 1 && _local.Day <= daysInMonth ? _local.Day : Math.Min(today.Day, daysInMonth);
        _month = new Date(year, month, 1);
        _selectedDay = new Date(year, month, day);
        _weekStart = WeekStart(_selectedDay);

        DateOnly todayDate = DateOnly.FromDateTime(DateTime.Today);
        if (_local.SavedToday is { } savedToday && savedToday != todayDate)
        {
            bool wasCurrentMonth = _month.Year == savedToday.Year && _month.Month == savedToday.Month;
            bool wasCurrentWeek = _weekStart.DayNumber == WeekStart(ToDate(savedToday)).DayNumber;
            if (wasCurrentMonth || wasCurrentWeek)
            {
                _selectedDay = ToDate(todayDate);
                _month = new Date(todayDate.Year, todayDate.Month, 1);
                _weekStart = WeekStart(ToDate(todayDate));
            }
        }

        _today = todayDate;

        _drawBoard = DrawBoard;
        _paintMonth = PaintMonth;
        _paintWeekDrag = PaintWeekDrag;
        _paintScrim = PaintSheetScrim;
        _paintSheetBackdrop = PaintSheetBackdrop;
        _save = new Mutation<PersistResult>(ApplyPersist);
        _dataSwitch = new Mutation<DataSwitchResult>(ApplyDataSwitch);
        _localSave = new Mutation();
        _sync = new Mutation<CalendarSyncResult>(ApplyCalendarSync);
        _ics = new Mutation<IcsResult>(ApplyIcs);
        _auth = new Progressive<AuthProgress> { FrameRate = 4 };
        _graph = new GraphClient(new TokenStore(Path.Combine(_localFolder, "microsoft-token.bin")));

        _placement = new WindowPlacementStore(Path.Combine(_localFolder, "window.txt"));

        Options = new CuiAppOptions
        {
            Title = _data.Title,
            Width = 1180,
            Height = 760,
            MinWidth = 680,
            MinHeight = 480,
            CustomTitleBar = true,
            Backdrop = Backdrop.BlurAlways,
            LiveAttach = true,
            Theme = ThemeModeIndex(_data.Settings) == 1 ? Theme.Dark : Theme.Light,
            Accent = _data.Settings.Accent,
            FollowSystemTheme = _data.Settings.FollowSystemTheme,
            Placement = _placement.Placement,
            Closed = _placement.Closed,
            WindowCreated = window =>
            {
                ApplyDesktopPin(window.NativeWindow);
                if (_local.AutoStart)
                {
                    ApplyAutoStart();
                }
            },
        };
    }

    public CuiAppOptions Options { get; }

    public void Draw(Ui ui)
    {
        _placement.Observe(ui);
        RefreshToday(ui);
        ui.UseSystemFontFallbacks();
        ApplyAppearance(ui);
        HandleAuthProgress(ui);
        HandleShortcuts(ui);
        HandleOperationErrors();

        bool overlayOpen = InputBlocked;

        using (ui.Box(new Box { Dir = Dir.Stack, Width = Size.Fill, Height = Size.Fill }))
        {
            using (ui.Disabled(overlayOpen))
            using (ui.Column(new Box { Width = Size.Fill, Height = Size.Fill }))
            {
                DrawHeader(ui, overlayOpen);

                using (ui.Column(new Box
                {
                    Width = Size.Fill,
                    Height = Size.Fill,
                    MinHeight = 0,
                    Gap = 8,
                    Pad = 4,
                }))
                {
                    if (_local.View == 0)
                    {
                        DrawBoardView(ui);
                    }
                    else
                    {
                        DrawCalendarView(ui);
                    }
                }

                DrawFooter(ui, overlayOpen);
            }

            using (StyleScope style = ui.OverrideStyle())
            {
                style[Token.SurfaceRaised] = Color.Rgba(0x2A2A28DE);
                DrawTaskDialog(ui);
                DrawSettingsDialog(ui);
                DrawEventDialog(ui);
                DrawConfirmDialog(ui);
            }
        }

        if (!overlayOpen)
        {
            CollectDroppedFiles(ui);
        }

        ProcessPendingDrops();
        ProcessPendingCardActions();
        MaybeAutoSync();
        MaybeRefreshIcs();

        if (_local.IcsFeeds.Count > 0)
        {
            // A subscription changes without any input; wake twice an hour to look again.
            ui.RequestWakeup(1800f);
        }

        MaybeSave();
        ui.MarkReady();
    }

    private bool InputBlocked => _taskOpen || _settingsOpen || _confirmOpen || _eventOpen;

    private void ApplyAppearance(Ui ui)
    {
        AppSettings settings = _data.Settings;
        int themeMode = ThemeModeIndex(settings);

        if (themeMode != _appliedThemeMode || settings.FollowSystemTheme != _appliedFollowSystem)
        {
            if (settings.FollowSystemTheme)
            {
                ui.Window?.SetFollowSystemTheme(true);
            }
            else
            {
                ui.Window?.SetFollowSystemTheme(false);
                ui.Theme = themeMode == 1 ? Theme.Dark : Theme.Light;
            }

            _appliedThemeMode = themeMode;
            _appliedFollowSystem = settings.FollowSystemTheme;
        }

        if (settings.Accent != _appliedAccent)
        {
            ui.Accent = settings.Accent;
            _appliedAccent = settings.Accent;
        }

        if (settings.ReducedMotion != _appliedReducedMotion)
        {
            ui.SetReducedMotion(settings.ReducedMotion);
            _appliedReducedMotion = settings.ReducedMotion;
        }

        // The palette is rebuilt when the theme or the accent changes, so it is
        // applied after those switches, never before them.
        ui.ApplyAppTheme(settings);
    }

    /// <summary>
    /// One compact surface carries the identity and every global control. The
    /// search and the week controls sit on the same row when the window has the
    /// room for them, and fall to a slim second row when it does not.
    /// </summary>
    // ---- 2. Header and footer --------------------------------------------

    private void DrawHeader(Ui ui, bool overlayOpen)
    {
        bool showControls = ui.IsWindowFocused;
        using (ui.Row(new Box
        {
            Width = Size.Fill,
            Height = Size.Px(30),
            Bg = Color.Surface,
            Gap = 8,
            PadX = 8,
            PadY = 2,
            Align = Align.Center,
        }))
        {
            DrawHeaderIdentity(ui);

            using (ui.Disabled(overlayOpen))
            {
                if (showControls)
                {
                    int view = (int)_local.View;
                    if (ui.Segmented("view", ViewLabels, ref view, new SegmentedOpts
                    {
                        Size = ControlSize.Sm,
                        Icons = ViewIcons,
                    }))
                    {
                        SetView((ViewMode)view);
                    }
                }

                DrawHeaderContext(ui);

                if (showControls)
                {
                    HeaderDivider(ui);
                    DrawHeaderActions(ui);
                }
            }

            if (showControls)
            {
                ui.TitleBarButton(WindowButton.Close, new ButtonOpts { Size = ControlSize.Sm, Variant = ButtonVariant.Ghost });
            }
        }
    }

    private void DrawHeaderIdentity(Ui ui)
    {
        using (ui.TitleBarDragRegion(new Box
        {
            Dir = Dir.Row,
            Width = Size.Fill,
            Height = Size.Fill,
            Gap = 10,
            Align = Align.Center,
        }))
        {
            using (ui.Row(new Box { Gap = 8, MinWidth = 0, Align = Align.Center }))
            {
                ui.Heading(_data.Title, 4);
                ui.Text(HeaderSummary(), new TextOpts
                {
                    Size = 11,
                    Color = Color.TextMuted,
                    NoWrap = true,
                });
            }
        }
    }

    private void DrawHeaderActions(Ui ui)
    {
        bool busy = _sync.IsRunning;
        string syncTip = _graph.HasTokens
            ? busy ? "Syncing the Microsoft calendar" : "Sync the Microsoft calendar"
            : "Connect a Microsoft calendar";

        if (ui.IconButton(Icons.Settings, new ButtonOpts
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Sm,
            Tooltip = "Settings",
            Shortcut = "Ctrl ,",
        }))
        {
            OpenSettings();
        }

        if (ui.IconButton(Icons.RefreshCw, new ButtonOpts
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Sm,
            Loading = busy,
            Tooltip = syncTip,
        }))
        {
            if (_graph.HasTokens)
            {
                RequestCalendarSync(true);
            }
            else
            {
                _microsoftOpen = true;
                OpenSettings(2);
            }
        }

        if (ui.IconButton(Icons.Plus, new ButtonOpts
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Sm,
            Shortcut = "Ctrl N",
            Tooltip = "New task",
        }))
        {
            BeginNewTask(FirstColumnId(), _local.View == ViewMode.Board ? null : ToDateOnly(_selectedDay));
        }
    }

    private static void HeaderDivider(Ui ui)
    {
        using (ui.Box(new Box
        {
            Width = Size.Px(1),
            Height = Size.Px(18),
            Bg = ui.Style[Token.Border],
        }))
        {
        }
    }

    private void DrawHeaderContext(Ui ui)
    {
        // Same rule as the header: a pinned window is unfocused most of the time.
        bool showControls = ui.IsWindowFocused;
        if (_local.View == ViewMode.Board)
        {
            if (showControls)
            {
                int searchWidth = ui.ViewportSize().Item1 >= 1040 ? 200 : 140;
                ui.Search("search", ref _search, new InputOpts
                {
                    Placeholder = "Search tasks",
                    Icon = Icons.Search,
                    Width = Size.Px(searchWidth),
                    Size = ControlSize.Sm,
                    Clearable = true,
                });
            }
        }

        if (_local.View == ViewMode.Month)
        {
            if (showControls)
            {

                if (ui.IconButton(Icons.ChevronLeft, new ButtonOpts
                {
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Sm,
                    Tooltip = "Previous month",
                }))
                {
                    MoveMonth(-1);
                }

                if (ui.Button("Today", new ButtonOpts { Variant = ButtonVariant.Ghost, Size = ControlSize.Sm }))
                {
                    GoToday();
                }

                if (ui.IconButton(Icons.ChevronRight, new ButtonOpts
                {
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Sm,
                    Tooltip = "Next month",
                }))
                {
                    MoveMonth(1);
                }
            }
            ui.Text(MonthLabel(), new TextOpts
            {
                Size = 10,
                Font = Font.Medium,
                Color = Color.Foreground,
                NoWrap = true,
            });

            if (_local.Lunar)
            {
                ui.Text(LunarDates.Header(ToDateOnly(_selectedDay)), new TextOpts
                {
                    Size = 10,
                    Color = Color.TextMuted,
                    NoWrap = true,
                });
            }
        }

        if (_local.View == ViewMode.Week)
        {
            if (showControls)
            {

                if (ui.IconButton(Icons.ChevronLeft, new ButtonOpts
                {
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Sm,
                    Tooltip = "Previous week",
                }))
                {
                    MoveWeek(-7);
                }

                if (ui.Button("Today", new ButtonOpts { Variant = ButtonVariant.Ghost, Size = ControlSize.Sm }))
                {
                    GoToday();
                }

                if (ui.IconButton(Icons.ChevronRight, new ButtonOpts
                {
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Sm,
                    Tooltip = "Next week",
                }))
                {
                    MoveWeek(7);
                }
            }
            ui.Text(WeekLabel(), new TextOpts
            {
                Size = 10,
                Font = Font.Medium,
                Color = Color.Foreground,
                NoWrap = true,
            });

            if (_local.Lunar)
            {
                ui.Text(LunarDates.Header(ToDateOnly(_weekStart)), new TextOpts
                {
                    Size = 10,
                    Color = Color.TextMuted,
                    NoWrap = true,
                });
            }
        }
    }

    /// <summary>
    /// The window footer: the board file, the save state, the calendar sync and
    /// the account. It is a real status bar, so it collapses gracefully when the
    /// window is too narrow for every item.
    /// </summary>
    private void DrawFooter(Ui ui, bool overlayOpen)
    {
        using (ui.Column(new Box { Width = Size.Fill, Bg = Color.Surface }))
        {
            using (ui.Disabled(overlayOpen))
            using (ui.StatusBar("footer"))
            {
                string file = Path.GetFileName(_dataPath);
                if (ui.StatusBarItem(file, new StatusItemOpts
                {
                    Icon = Icons.FileText,
                    Tooltip = _dataPath,
                }))
                {
                    OpenPath(Path.GetDirectoryName(_dataPath)!);
                }

                if (ui.StatusBarItem(SaveLabel(), new StatusItemOpts
                {
                    Icon = SaveIcon(),
                    Tone = _saveTone,
                    Tooltip = "Save now",
                }))
                {
                    SaveNow();
                }

                ui.StatusBarSpacer();

                if (_local.View != ViewMode.Board && _syncStatus.Length == 0 && !_sync.IsRunning && ui.ViewportSize().Item1 >= 1100)
                {
                    ui.StatusBarText(_local.View == ViewMode.Month ? "Drag a card to move · drag days to add" : "Drag a card to move or resize", new StatusItemOpts
                    {
                        Icon = Icons.Plus,
                        Tone = Tone.Neutral,
                    });
                }

                if (_sync.IsRunning)
                {
                    ui.StatusBarText("Syncing calendar…", new StatusItemOpts
                    {
                        Icon = Icons.RefreshCw,
                        Tone = Tone.Info,
                    });
                }
                else if (_syncStatus.Length > 0)
                {
                    ui.StatusBarText(_syncStatus, new StatusItemOpts
                    {
                        Tone = _lastSyncError is null ? Tone.Neutral : Tone.Danger,
                        Tooltip = _syncStatus,
                    });
                }

                if (ui.StatusBarItem(_graph.HasTokens ? "Outlook" : "Local", new StatusItemOpts
                {
                    Icon = _graph.HasTokens ? Icons.Cloud : Icons.Calendar,
                    Tone = _graph.HasTokens ? Tone.Success : Tone.Neutral,
                    Tooltip = _graph.HasTokens ? _graph.Account : "Connect a Microsoft calendar",
                }))
                {
                    if (_graph.HasTokens)
                    {
                        RequestCalendarSync(true);
                    }
                    else
                    {
                        OpenSettings(2);
                    }
                }
            }
        }
    }

    private string SaveLabel() => _save.IsRunning
        ? "Saving…"
        : _saveTone switch
        {
            Tone.Danger => "Save failed",
            Tone.Warning => "Unsaved changes",
            Tone.Success => "Saved",
            _ => _saveStatus,
        };

    private string SaveIcon() => _save.IsRunning
        ? Icons.LoaderCircle
        : _saveTone switch
        {
            Tone.Danger => Icons.CircleAlert,
            Tone.Warning => Icons.Clock,
            _ => Icons.CircleCheck,
        };

    private string HeaderSummary()
    {
        int open = 0;
        int done = 0;

        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            BoardColumn? column = FindColumn(_data.Tasks[i].ColumnId);
            if (column?.IsDone == true)
            {
                done++;
            }
            else
            {
                open++;
            }
        }

        if (open != _summaryOpen || done != _summaryDone)
        {
            _summaryOpen = open;
            _summaryDone = done;
            _summaryText = $"{open} open · {done} done";
        }

        return _summaryText;
    }

    private string WeekLabel()
    {
        DateOnly start = ToDateOnly(_weekStart);

        if (_weekLabelStart.Year != start.Year || _weekLabelStart.Month != start.Month || _weekLabelStart.Day != start.Day)
        {
            _weekLabelStart = _weekStart;
            DateOnly end = start.AddDays(6);
            _weekLabel = string.Create(CultureInfo.InvariantCulture, $"{start:MMM d} – {end:MMM d}");
        }

        return _weekLabel;
    }

    private string MonthLabel()
    {
        if (_monthLabelYear != _month.Year || _monthLabelMonth != _month.Month)
        {
            _monthLabelYear = _month.Year;
            _monthLabelMonth = _month.Month;
            DateOnly first = new(_month.Year, _month.Month, 1);
            _monthLabel = string.Create(CultureInfo.InvariantCulture, $"{first:MMMM yyyy}");
        }

        return _monthLabel;
    }

    // ---- 3. Board --------------------------------------------------------

    private void DrawBoardView(Ui ui)
    {
        using (ui.Box(new Box
        {
            Width = Size.Fill,
            Height = Size.Fill,
            MinHeight = 0,
        }))
        {
            if (ui.Kanban("board", out KanbanMove move, _drawBoard))
            {
                MoveTask(move);
            }
        }
    }

    private void DrawBoard(Ui ui)
    {
        List<BoardColumn> columns = _data.Columns;
        int count = Math.Max(1, columns.Count);
        float viewport = ui.ViewportSize().Item1;
        float width = (viewport - 8f - (count - 1) * 14f) / count;
        width = Math.Clamp(width, _data.Settings.Compact ? 120f : 180f, 300f);

        for (int c = 0; c < columns.Count; c++)
        {
            BoardColumn column = columns[c];
            int cards = CountVisibleTasks(column.Id);
            using (ui.Id(column.Id))
            using (LayoutScope scope = ui.KanbanColumn(column.Name, cards, new KanbanColumnOpts
            {
                Dot = Color.For(column.Tone),
                Limit = column.Limit,
                Width = width,
            }, out bool addClicked))
            {
                if (addClicked)
                {
                    _pendingNewColumnId = column.Id;
                }

                if (cards == 0)
                {
                    int dropped = ui.Dropzone($"drop:{column.Id}", new DropzoneOpts
                    {
                        Title = "Drop files or folders",
                        Description = "or click to browse",
                        Icon = Icons.Paperclip,
                        Compact = true,
                        Height = 56,
                    });
                    if (dropped > 0)
                    {
                        CollectDropzoneFiles(ui, dropped, column.Id);
                    }
                    else if (dropped < 0)
                    {
                        PickReference(ui, false, column.Id);
                    }
                }
                else
                {
                    for (int i = 0; i < _data.Tasks.Count; i++)
                    {
                        TaskItem task = _data.Tasks[i];
                        if (task.ColumnId != column.Id || !MatchesSearch(task))
                        {
                            continue;
                        }

                        using (ui.Id(task.Id))
                        using (LayoutScope card = ui.KanbanCard(task.Id, out bool clicked))
                        {
                            if (clicked)
                            {
                                _pendingEditTaskId = task.Id;
                            }

                            DrawCardContents(ui, task, column);
                        }
                    }
                }
            }
        }
    }

    private void DrawCardContents(Ui ui, TaskItem task, BoardColumn column)
    {
        bool done = column.IsDone;
        ui.Text(task.Title, new TextOpts
        {
            Font = Font.Medium,
            Size = 13,
            Color = done ? Color.TextMuted : Color.Foreground,
        });

        bool hasMeta = task.Priority != Priority.Normal || task.Due is not null || task.References.Count > 0;
        if (hasMeta)
        {
            using (ui.Row(new Box { Gap = 5, Wrap = true, Align = Align.Center }))
            {
                if (task.Priority == Priority.High)
                {
                    ui.Badge("High", new BadgeOpts { Tone = Tone.Danger, Size = ControlSize.Sm });
                }
                else if (task.Priority == Priority.Low)
                {
                    ui.Badge("Low", new BadgeOpts { Tone = Tone.Neutral, Size = ControlSize.Sm });
                }

                if (task.Due is { } due)
                {
                    (DateOnly _, DateOnly scheduleEnd) = TaskDates(task, due);
                    ui.Badge(task.DueLabel, new BadgeOpts
                    {
                        Tone = scheduleEnd < DateOnly.FromDateTime(DateTime.Today) && !column.IsDone ? Tone.Danger : Tone.Info,
                        Icon = task.AllDay ? Icons.Calendar : Icons.Clock,
                        Size = ControlSize.Sm,
                    });
                }

                if (task.References.Count > 0)
                {
                    ui.Badge($"{task.References.Count}", new BadgeOpts
                    {
                        Tone = Tone.Neutral,
                        Icon = Icons.Paperclip,
                        Size = ControlSize.Sm,
                    });
                }
            }
        }

        if (task.Notes.Length > 0)
        {
            ui.Text(task.Notes, new TextOpts { Size = 11, Color = Color.TextMuted, LineHeight = 1.35f });
        }
    }

    // ---- 4. Month and week calendars -------------------------------------

    private void DrawCalendarView(Ui ui)
    {
        RebuildCalendarCache();

        if (_local.View == ViewMode.Month)
        {
            int monthKey = _month.Year * 12 + _month.Month - 1;
            if (monthKey != _monthScrollMonth)
            {
                _monthScrollMonth = monthKey;
                Array.Clear(_monthCellScroll);
            }

            _monthWheelId = ui.MakeId("month-wheel");
            CanvasResult grid = ui.Canvas("month-grid", Size.Fill, Size.Fill, _paintMonth);
            HandleMonthPointer(ui, grid);
            return;
        }

        DrawWeekCalendar(ui);
    }

    private void DrawWeekCalendar(Ui ui)
    {
        // Fit the whole day when the window allows it, like the old app grid; a short window
        // still gets a readable hour and scrolls instead of squeezing 24 rows into nothing.
        float viewportY = ui.ViewportSize().Y;
        float hourHeight = Math.Clamp(viewportY / 24f, 40f, 52f);
        int activated = -1;

        using (ui.Box(new Box { Dir = Dir.Stack, Width = Size.Fill, Height = Size.Fill }))
        {
            activated = ui.WeekCalendar("week-grid", _weekStart, _weekEvents, new WeekOpts
            {
                StartHour = 0f,
                EndHour = 24f,
                HourHeight = hourHeight,
                Height = Size.Px(viewportY - 124),
                ReadOnly = false,
                Plain = false,
            });

            HandleWeekPointer(ui, hourHeight);

            if (_weekDragActive && _weekDragMoved)
            {
                using (ui.Box(new Box { Width = Size.Fill, Height = Size.Fill, PadTop = 57f }))
                {
                    ui.Canvas("week-drag-preview", Size.Fill, Size.Fill, _paintWeekDrag);
                }
            }
        }

        if (activated >= 0 && activated < _weekItems.Length)
        {
            OpenCalendarSource(_weekItems[activated].Source);
            return;
        }

        ApplyWeekEdits();
    }

    private void HandleWeekPointer(Ui ui, float hourHeight)
    {
        if (InputBlocked)
        {
            _weekDragActive = false;
            _weekDragMoved = false;
            return;
        }

        if (_weekDragActive)
        {
            if (ui.MouseDown(MouseButton.Left))
            {
                if (TryWeekPointerHour(ui, hourHeight, out float hour))
                {
                    _weekDragEnd = hour;
                    _weekDragMoved = _weekDragMoved || MathF.Abs(hour - _weekDragStart) >= 0.01f;
                }

                UpdateWeekDragPreview(ui, hourHeight);
                return;
            }

            FinishWeekDrag();
            return;
        }

        if (!ui.MouseClicked(MouseButton.Left))
        {
            return;
        }

        if (!TryWeekCell(ui, hourHeight, out int day, out float startHour, out RectF grid, out float dw))
        {
            return;
        }

        (float mouseX, float mouseY) = ui.MousePosition;
        if (WeekPointerOnEvent(grid, hourHeight, dw, mouseX, mouseY))
        {
            return;
        }

        _weekDragActive = true;
        _weekDragMoved = false;
        _weekDragDay = day;
        _weekDragStart = startHour;
        _weekDragEnd = startHour;
        _weekDragRect = default;
    }

    // The native week grid's node id is the calendar id XOR 0x6E1D; reading its rect mirrors
    // the native hit testing, including the week calendar's own vertical scroll offset.
    private bool TryWeekGeometry(Ui ui, out RectF grid, out float dw)
    {
        uint weekId = ui.MakeId("week-grid");
        grid = ui.RectOf(weekId ^ 0x6E1Du);
        if (grid.W <= 1f || grid.H <= 1f)
        {
            dw = 0f;
            return false;
        }

        dw = grid.W > 60f ? (grid.W - 60f) / 7f : 110f;
        return true;
    }

    private bool TryWeekCell(Ui ui, float hourHeight, out int day, out float hour, out RectF grid, out float dw)
    {
        day = 0;
        hour = 0f;
        if (!TryWeekGeometry(ui, out grid, out dw))
        {
            return false;
        }

        uint weekId = ui.MakeId("week-grid");
        RectF outer = ui.RectOf(weekId);
        if (outer.W <= 1f || outer.H <= 57f)
        {
            return false;
        }

        (float mouseX, float mouseY) = ui.MousePosition;
        if (mouseX < outer.X || mouseX >= outer.X + outer.W - 10f
            || mouseY < outer.Y + 57f || mouseY >= outer.Y + outer.H)
        {
            return false;
        }

        if (grid.W > outer.W + 1f && mouseY > outer.Y + outer.H - 10f)
        {
            return false;
        }

        float x = mouseX - grid.X - 60f;
        int column = (int)MathF.Floor(x / dw);
        if (column < 0 || column > 6)
        {
            return false;
        }

        day = column;
        float raw = (mouseY - grid.Y) / hourHeight;
        hour = Math.Clamp(MathF.Round(raw * 4f) / 4f, 0f, 24f);
        return true;
    }

    private bool TryWeekPointerHour(Ui ui, float hourHeight, out float hour)
    {
        hour = 0f;
        if (!TryWeekGeometry(ui, out RectF grid, out _))
        {
            return false;
        }

        (float mouseX, float mouseY) = ui.MousePosition;
        if (mouseX < -10000f || mouseY < -10000f)
        {
            return false;
        }

        float raw = (mouseY - grid.Y) / hourHeight;
        hour = Math.Clamp(MathF.Round(raw * 4f) / 4f, 0f, 24f);
        return true;
    }

    private bool WeekPointerOnEvent(RectF grid, float hourHeight, float dw, float mouseX, float mouseY)
    {
        int count = _weekEvents.Length;
        if (count == 0)
        {
            return false;
        }

        if (_weekColk.Length != count)
        {
            _weekColk = new int[count];
            _weekNcol = new int[count];
            _weekLanes = new bool[count];
        }

        for (int k = 0; k < count; k++)
        {
            _weekColk[k] = 0;
            _weekNcol[k] = 1;
            _weekLanes[k] = false;
        }

        for (int k = 0; k < count; k++)
        {
            int column = 0;
            while (true)
            {
                bool clash = false;
                for (int j = 0; j < k; j++)
                {
                    if (_weekEvents[j].Day == _weekEvents[k].Day
                        && _weekColk[j] == column
                        && _weekEvents[j].Start < _weekEvents[k].End
                        && _weekEvents[k].Start < _weekEvents[j].End)
                    {
                        clash = true;
                        break;
                    }
                }

                if (!clash)
                {
                    break;
                }

                column++;
            }

            _weekColk[k] = column;
        }

        for (int k = 0; k < count; k++)
        {
            for (int j = 0; j < count; j++)
            {
                if (j == k)
                {
                    continue;
                }

                if (_weekEvents[j].Day == _weekEvents[k].Day
                    && _weekEvents[j].Start < _weekEvents[k].End
                    && _weekEvents[k].Start < _weekEvents[j].End)
                {
                    _weekNcol[k] = Math.Max(_weekNcol[k], _weekColk[j] + 1);
                    if (MathF.Abs(_weekEvents[j].Start - _weekEvents[k].Start) < 0.5f)
                    {
                        _weekLanes[k] = true;
                    }
                }
            }
        }

        for (int k = 0; k < count; k++)
        {
            CalendarEvent e = _weekEvents[k];
            if (e.Day < 0 || e.Day > 6 || e.End <= 0f || e.Start >= 24f)
            {
                continue;
            }

            float laneWidth = (dw - 6f) / _weekNcol[k];
            float x;
            if (!_weekLanes[k] && _weekNcol[k] > 1)
            {
                float indent = Math.Min(dw * 0.3f, 32f) * _weekColk[k];
                x = 60f + e.Day * dw + 3f + indent;
                laneWidth = dw - 6f - indent;
            }
            else
            {
                x = 60f + e.Day * dw + 3f + _weekColk[k] * laneWidth;
            }

            float y = Math.Max(e.Start, 0f) * hourHeight + 1f;
            float h = (Math.Min(e.End, 24f) - Math.Max(e.Start, 0f)) * hourHeight - 2f;
            RectF rect = new(grid.X + x, grid.Y + y, laneWidth - 2f, Math.Max(18f, h));
            if (mouseX >= rect.X && mouseX < rect.X + rect.W && mouseY >= rect.Y && mouseY < rect.Y + rect.H)
            {
                return true;
            }
        }

        return false;
    }

    private void UpdateWeekDragPreview(Ui ui, float hourHeight)
    {
        if (!TryWeekGeometry(ui, out RectF grid, out float dw))
        {
            _weekDragRect = default;
            return;
        }

        float start = MathF.Min(_weekDragStart, _weekDragEnd);
        float end = MathF.Max(_weekDragStart, _weekDragEnd);
        float x = grid.X + 60f + _weekDragDay * dw + 3f;
        float y = grid.Y + start * hourHeight + 1f;
        float w = Math.Max(4f, dw - 6f);
        float h = Math.Max(18f, (end - start) * hourHeight - 2f);
        _weekDragRect = new RectF(x, y, w, h);
    }

    private void FinishWeekDrag()
    {
        bool moved = _weekDragMoved;
        int dayIndex = _weekDragDay;
        float start = MathF.Min(_weekDragStart, _weekDragEnd);
        float end = MathF.Max(_weekDragStart, _weekDragEnd);
        _weekDragActive = false;
        _weekDragMoved = false;
        _weekDragRect = default;

        if (!moved)
        {
            return;
        }

        start = Math.Clamp(start, 0f, 23.5f);
        end = Math.Clamp(end, start + 0.25f, 23.75f);
        DateOnly day = ToDateOnly(_weekStart).AddDays(Math.Clamp(dayIndex, 0, 6));
        BeginNewTaskTimeRange(day, start, end);
    }

    private void PaintWeekDrag(Ui ui, RectF rect)
    {
        if (!_weekDragActive || !_weekDragMoved)
        {
            return;
        }

        Color accent = ui.TokenColor(Token.Accent);
        ui.DrawRect(_weekDragRect, accent.WithAlpha(0.22f), accent, 1.5f, 6f);
    }

    /// <summary>
    /// The built-in week calendar edits its event array in place. Anything that differs from the
    /// copy taken when the array was built is a move or a resize, so it is written back into the
    /// task that produced the event.
    /// </summary>
    private void ApplyWeekEdits()
    {
        bool changed = false;

        for (int i = 0; i < _weekEvents.Length && i < _weekOriginal.Length && i < _weekItems.Length; i++)
        {
            CalendarEvent edited = _weekEvents[i];
            CalendarEvent original = _weekOriginal[i];

            if (edited.Day == original.Day
                && MathF.Abs(edited.Start - original.Start) < 0.001f
                && MathF.Abs(edited.End - original.End) < 0.001f)
            {
                continue;
            }

            WeekItem item = _weekItems[i];

            if (item.Source.TaskId <= 0)
            {
                _weekEvents[i] = original;
                _syncStatus = ReadOnlyMessage(item.Source);
                continue;
            }

            TaskItem? task = FindTask(item.Source.TaskId);
            if (task is null)
            {
                _weekEvents[i] = original;
                continue;
            }

            DateOnly newDate = ToDateOnly(_weekStart).AddDays(edited.Day);
            bool movedInTime = MathF.Abs(edited.Start - original.Start) >= 0.001f;

            if (item.AllDay && !movedInTime)
            {
                int shift = edited.Day - original.Day;

                if (shift == 0)
                {
                    // Resizing the bottom edge of an all-day placeholder is meaningless.
                    _weekEvents[i] = original;
                    continue;
                }

                task.Due = task.Due?.AddDays(shift) ?? newDate;

                if (task.StartsAt is { } starts)
                {
                    task.StartsAt = starts.AddDays(shift);
                }

                if (task.EndsAt is { } ends)
                {
                    task.EndsAt = ends.AddDays(shift);
                }
            }
            else
            {
                DateTime start = AtHour(newDate, edited.Start);
                DateTime end = AtHour(newDate, edited.End);

                if (end <= start)
                {
                    end = start.AddMinutes(30);
                }

                task.Due = newDate;
                task.StartsAt = start;
                task.EndsAt = end;
                task.AllDay = false;
            }

            changed = true;
        }

        if (changed)
        {
            MarkDirty();
        }
    }

    // -----------------------------------------------------------------------
    // Month view. The month grid is drawn by the app so its title and arrows
    // live in the window header instead of in a second header inside the body.
    // -----------------------------------------------------------------------

    private void PaintMonth(Ui ui, RectF rect)
    {
        int rows = MonthRows();
        float head = 22f;
        float cellW = rect.W / 7f;

        if (cellW < 8f || rect.H - head < 8f)
        {
            return;
        }

        ui.WheelRegion(_monthWheelId, rect);

        DateOnly start = MonthGridStart(rows);
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        DateOnly selected = ToDateOnly(_selectedDay);
        DateOnly dragStart = _monthDragStart < _monthDragEnd ? _monthDragStart : _monthDragEnd;
        DateOnly dragEnd = _monthDragStart < _monthDragEnd ? _monthDragEnd : _monthDragStart;

        ui.DrawRect(rect, Color.Surface, Color.Border, 1f, Math.Max(4f, _data.Settings.Radius));

        for (int column = 0; column < 7; column++)
        {
            ui.DrawText(MonthDayNames[column], rect.X + column * cellW + 8f, rect.Y + 5f, Color.TextMuted, 10f, Font.Medium);
        }

        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < 7; column++)
            {
                DateOnly day = start.AddDays(row * 7 + column);
                RectF cell = MonthCellRect(rect, rows, day);

                if (day.Month != _month.Month || day.Year != _month.Year)
                {
                    ui.DrawRect(cell, Color.SurfaceMuted, 0f);
                }

                if (selected == day)
                {
                    ui.DrawRect(cell, ui.TokenColor(Token.Accent).WithAlpha(0.07f), 0f);
                }

                if (_monthDragActive && day >= dragStart && day <= dragEnd)
                {
                    ui.DrawRect(cell, ui.TokenColor(Token.Accent).WithAlpha(0.14f), 0f);
                }
            }
        }

        for (int column = 0; column <= 7; column++)
        {
            float x = rect.X + column * cellW;
            ui.DrawLine(x, rect.Y + head, x, rect.Y + rect.H, 1f, Color.Border);
        }

        for (int row = 0; row < rows; row++)
        {
            RectF rowCell = MonthCellRect(rect, rows, start.AddDays(row * 7));
            ui.DrawLine(rect.X, rowCell.Y, rect.X + rect.W, rowCell.Y, 1f, Color.Border);
        }

        RectF bottomCell = MonthCellRect(rect, rows, start.AddDays(rows * 7 - 1));
        ui.DrawLine(rect.X, bottomCell.Y + bottomCell.H, rect.X + rect.W, bottomCell.Y + bottomCell.H, 1f, Color.Border);

        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < 7; column++)
            {
                DateOnly day = start.AddDays(row * 7 + column);
                RectF cell = MonthCellRect(rect, rows, day);
                bool inMonth = day.Month == _month.Month && day.Year == _month.Year;
                bool isToday = day == today;

                if (isToday)
                {
                    ui.DrawCircle(cell.X + 19f, cell.Y + 14f, 10f, Color.Accent);
                }

                ui.DrawText(
                    $"{day.Day}",
                    cell.X + (isToday ? 14f : 8f),
                    cell.Y + 6f,
                    isToday ? Color.AccentForeground : inMonth ? Color.Foreground : Color.TextMuted,
                    11f,
                    Font.Medium);

                if (_local.Lunar && inMonth && cell.W >= 68f)
                {
                    bool monthStart = LunarDates.IsMonthStart(day);
                    ui.DrawText(
                        LunarDates.Cell(day),
                        cell.X + 34f,
                        cell.Y + 7f,
                        monthStart ? Color.Accent : Color.TextMuted,
                        9f);
                }

                DrawMonthEvents(ui, cell, day);
            }
        }

        if (_monthItemDrag && _monthItemMoved)
        {
            DateOnly first = MonthGridStart(rows);
            DateOnly last = first.AddDays(rows * 7 - 1);

            if (_monthPreviewDay >= first && _monthPreviewDay <= last)
            {
                RectF cell = MonthCellRect(rect, rows, _monthPreviewDay);
                DrawMonthGhost(ui, cell, _monthDragItem);
            }
        }
    }

    /// <summary>
    /// The lunar month number without the leap offset (1..12), the day (1..30), and whether the
    /// month is the leap one. The calendar's month index includes leap months, so it has to be
    /// folded back before the name table is read.
    /// </summary>
    private static Token ToneToken(Tone tone) => tone switch
    {
        Tone.Success => Token.Success,
        Tone.Warning => Token.Warning,
        Tone.Danger => Token.Danger,
        Tone.Info => Token.Info,
        Tone.Neutral => Token.TextSecondary,
        _ => Token.Accent,
    };

    private void DrawMonthEvents(Ui ui, RectF cell, DateOnly day)
    {
        bool cards = MonthCards(cell);
        float slotHeight = MonthSlotHeight(cell);
        float viewTop = cell.Y + 24f;
        float viewHeight = Math.Max(0f, cell.H - 26f);
        if (viewHeight <= 0f)
        {
            return;
        }

        int rows = MonthRows();
        int cellIndex = Math.Clamp(day.DayNumber - MonthGridStart(rows).DayNumber, 0, _monthCellScroll.Length - 1);
        int count = 0;
        for (int i = 0; i < _monthItems.Length; i++)
        {
            MonthItem item = _monthItems[i];
            if (day < item.Start || day > item.End)
            {
                continue;
            }

            if (_monthItemDrag && _monthItemMoved && ReferenceEquals(item.Source, _monthDragItem.Source))
            {
                continue;
            }

            count++;
        }

        float totalHeight = count * slotHeight;
        float maxScroll = Math.Max(0f, totalHeight - viewHeight);
        float scroll = Math.Clamp(_monthCellScroll[cellIndex], 0f, maxScroll);
        _monthCellScroll[cellIndex] = scroll;

        bool scrollable = maxScroll > 0f;
        float rightInset = scrollable ? 9f : 4f;
        float itemWidth = Math.Max(4f, cell.W - 4f - rightInset);
        int shown = 0;

        using (ui.Clip(new RectF(cell.X, viewTop, cell.W, viewHeight)))
        {
            for (int i = 0; i < _monthItems.Length; i++)
            {
                MonthItem item = _monthItems[i];
                if (day < item.Start || day > item.End)
                {
                    continue;
                }

                if (_monthItemDrag && _monthItemMoved && ReferenceEquals(item.Source, _monthDragItem.Source))
                {
                    continue;
                }

                float top = viewTop + shown * slotHeight - scroll;
                shown++;

                if (top + slotHeight <= viewTop || top >= viewTop + viewHeight)
                {
                    continue;
                }

                Color tone = ui.TokenColor(item.Done ? Token.TextSecondary : ToneToken(item.Tone));
                Color titleColor = item.Done ? Color.TextMuted : Color.Foreground;
                Color detailColor = item.Done ? Color.TextMuted : Color.TextSecondary;

                if (cards)
                {
                    RectF card = new(cell.X + 4f, top, itemWidth, 30f);
                    ui.DrawRect(card, tone.WithAlpha(0.18f), tone.WithAlpha(0.46f), 1f, 4f);
                    ui.DrawRect(new RectF(card.X, card.Y + 2f, 3f, card.H - 4f), tone, 0f);

                    using (ui.Clip(new RectF(card.X + 5f, card.Y, card.W - 7f, card.H)))
                    {
                        ui.DrawText(item.Title, card.X + 7f, card.Y + 2f, titleColor, 9.5f, Font.Medium);

                        if (item.Detail.Length > 0)
                        {
                            ui.DrawText(item.Detail, card.X + 7f, card.Y + 15f, detailColor, 8.5f);
                        }
                    }
                }
                else
                {
                    RectF bar = new(cell.X + 4f, top, itemWidth, 14f);
                    ui.DrawRect(bar, tone.WithAlpha(0.20f), tone.WithAlpha(0.50f), 1f, 3f);
                    ui.DrawRect(new RectF(bar.X, bar.Y + 2f, 2.5f, bar.H - 4f), tone, 0f);
                    using (ui.Clip(new RectF(bar.X + 5f, bar.Y, bar.W - 7f, bar.H)))
                    {
                        ui.DrawText(item.Title, bar.X + 7f, bar.Y + 2f, titleColor, 8f, Font.Body);
                    }
                }
            }
        }

        if (scrollable)
        {
            float trackX = cell.X + cell.W - 7f;
            float trackTop = viewTop + 2f;
            float trackHeight = Math.Max(4f, viewHeight - 4f);
            float thumbHeight = Math.Min(trackHeight, Math.Max(12f, trackHeight * viewHeight / totalHeight));
            float thumbY = trackTop + (trackHeight - thumbHeight) * (scroll / maxScroll);
            ui.DrawRect(new RectF(trackX, trackTop, 2f, trackHeight), ui.TokenColor(Token.Border), 1f);
            ui.DrawRect(new RectF(trackX, thumbY, 2f, thumbHeight), ui.TokenColor(Token.TextMuted), 1f);
        }
    }

    private static bool MonthCards(RectF cell) => cell.W >= 120f && cell.H >= 64f;

    private static float MonthSlotHeight(RectF cell) => MonthCards(cell) ? 34f : 16f;

    private void HandleMonthPointer(Ui ui, CanvasResult canvas)
    {
        if (InputBlocked)
        {
            return;
        }

        RectF rect = canvas.Rect;
        if (rect.W <= 2f || rect.H <= 2f)
        {
            return;
        }

        int rows = MonthRows();
        float head = 22f;
        float cellW = rect.W / 7f;
        float cellH = (rect.H - head) / rows;
        (float mouseX, float mouseY) = ui.MousePosition;
        bool inside = mouseX >= rect.X && mouseX < rect.X + rect.W && mouseY >= rect.Y + head && mouseY < rect.Y + rect.H;
        DateOnly gridStart = MonthGridStart(rows);
        DateOnly hover = default;

        if (inside)
        {
            int column = Math.Clamp((int)((mouseX - rect.X) / cellW), 0, 6);
            int row = Math.Clamp((int)((mouseY - rect.Y - head) / cellH), 0, rows - 1);
            hover = gridStart.AddDays(row * 7 + column);
            ui.Cursor = Cursor.Hand;
        }

        if (ui.TryTakeWheel(_monthWheelId, out (float X, float Y) delta) && inside)
        {
            RectF wheelCell = MonthCellRect(rect, rows, hover);
            ScrollMonthCell(hover, wheelCell, delta.Y);
        }

        if (ui.MouseClicked(MouseButton.Left) && inside)
        {
            RectF cell = MonthCellRect(rect, rows, hover);

            if (MonthItemAt(hover, cell, mouseY) is { } item)
            {
                _monthItemDrag = true;
                _monthItemMoved = false;
                _monthDragItem = item;
                _monthDragDay = hover;
                _monthPreviewDay = hover;
                return;
            }

            _monthDragActive = true;
            _monthDragMoved = false;
            _monthDragStart = hover;
            _monthDragEnd = hover;
            _selectedDay = ToDate(hover);
            return;
        }

        if (_monthItemDrag)
        {
            if (ui.MouseDown(MouseButton.Left))
            {
                if (inside)
                {
                    if (hover != _monthDragDay)
                    {
                        _monthItemMoved = true;
                    }

                    _monthPreviewDay = hover;
                }

                ui.Cursor = Cursor.Move;
                return;
            }

            _monthItemDrag = false;

            if (!_monthItemMoved)
            {
                OpenCalendarSource(_monthDragItem.Source);
                return;
            }

            ApplyMonthItemDrop();
            return;
        }

        if (!_monthDragActive)
        {
            return;
        }

        if (ui.MouseDown(MouseButton.Left))
        {
            if (inside && hover != _monthDragStart)
            {
                _monthDragMoved = true;
                _monthDragEnd = hover;
            }

            return;
        }

        _monthDragActive = false;

        if (_monthDragMoved)
        {
            DateOnly start = _monthDragStart < _monthDragEnd ? _monthDragStart : _monthDragEnd;
            DateOnly end = _monthDragStart < _monthDragEnd ? _monthDragEnd : _monthDragStart;
            _monthDragMoved = false;
            BeginNewTaskRange(start, end);
            return;
        }

        DateOnly day = _monthDragStart;
        _selectedDay = ToDate(day);

        double now = ui.Time;
        if (_monthLastClickDay == day && now - _monthLastClickAt < 0.35)
        {
            _monthLastClickAt = 0;
            BeginNewTask(FirstColumnId(), day);
        }
        else
        {
            _monthLastClickDay = day;
            _monthLastClickAt = now;
        }
    }

    private void ApplyMonthItemDrop()
    {
        MonthItem item = _monthDragItem;
        int shift = _monthPreviewDay.DayNumber - _monthDragDay.DayNumber;

        if (shift == 0)
        {
            return;
        }

        if (item.Source.TaskId <= 0)
        {
            _syncStatus = ReadOnlyMessage(item.Source);
            return;
        }

        TaskItem? task = FindTask(item.Source.TaskId);
        if (task is null)
        {
            return;
        }

        task.Due = task.Due?.AddDays(shift) ?? _monthPreviewDay;

        if (task.StartsAt is { } starts)
        {
            task.StartsAt = starts.AddDays(shift);
        }

        if (task.EndsAt is { } ends)
        {
            task.EndsAt = ends.AddDays(shift);
        }

        for (int i = 0; i < _monthItems.Length; i++)
        {
            if (ReferenceEquals(_monthItems[i].Source, item.Source))
            {
                MonthItem moved = _monthItems[i] with
                {
                    Start = _monthItems[i].Start.AddDays(shift),
                    End = _monthItems[i].End.AddDays(shift),
                };
                _monthItems[i] = moved;
                break;
            }
        }

        MarkDirty();
    }

    private MonthItem? MonthItemAt(DateOnly day, RectF cell, float pointerY)
    {
        bool cards = MonthCards(cell);
        float slotHeight = MonthSlotHeight(cell);
        float barHeight = cards ? 30f : 14f;
        float viewTop = cell.Y + 24f;
        float viewBottom = cell.Y + cell.H - 2f;

        if (pointerY < viewTop || pointerY >= viewBottom)
        {
            return null;
        }

        int rows = MonthRows();
        int cellIndex = Math.Clamp(day.DayNumber - MonthGridStart(rows).DayNumber, 0, _monthCellScroll.Length - 1);
        float contentY = pointerY - viewTop + _monthCellScroll[cellIndex];
        int targetSlot = (int)(contentY / slotHeight);
        float within = contentY - targetSlot * slotHeight;
        if (within < 0f || within >= barHeight)
        {
            return null;
        }

        int slot = 0;
        for (int i = 0; i < _monthItems.Length; i++)
        {
            MonthItem item = _monthItems[i];
            if (day < item.Start || day > item.End)
            {
                continue;
            }

            if (slot == targetSlot)
            {
                return item;
            }

            slot++;
        }

        return null;
    }

    private void ScrollMonthCell(DateOnly day, RectF cell, float wheelY)
    {
        int rows = MonthRows();
        int cellIndex = Math.Clamp(day.DayNumber - MonthGridStart(rows).DayNumber, 0, _monthCellScroll.Length - 1);
        int count = 0;
        for (int i = 0; i < _monthItems.Length; i++)
        {
            if (day >= _monthItems[i].Start && day <= _monthItems[i].End)
            {
                count++;
            }
        }

        float slotHeight = MonthSlotHeight(cell);
        float viewHeight = Math.Max(0f, cell.H - 26f);
        float maxScroll = Math.Max(0f, count * slotHeight - viewHeight);
        _monthCellScroll[cellIndex] = Math.Clamp(_monthCellScroll[cellIndex] - wheelY * slotHeight, 0f, maxScroll);
    }

    private void DrawMonthGhost(Ui ui, RectF cell, MonthItem item)
    {
        Color tone = ui.TokenColor(item.Done ? Token.TextSecondary : ToneToken(item.Tone));
        RectF card = new(cell.X + 4f, cell.Y + 24f, cell.W - 8f, 30f);
        ui.DrawRect(card, tone.WithAlpha(0.22f), ui.TokenColor(Token.Accent), 1.5f, 4f);
        ui.DrawRect(new RectF(card.X, card.Y + 2f, 3f, card.H - 4f), tone, 0f);

        using (ui.Clip(new RectF(card.X + 5f, card.Y, card.W - 7f, card.H)))
        {
            ui.DrawText(item.Title, card.X + 7f, card.Y + 2f, item.Done ? Color.TextMuted : Color.Foreground, 9.5f, Font.Medium);

            if (item.Detail.Length > 0)
            {
                ui.DrawText(item.Detail, card.X + 7f, card.Y + 15f, item.Done ? Color.TextMuted : Color.TextSecondary, 8.5f);
            }
        }
    }

    private int MonthRows()
    {
        DateOnly first = new(_month.Year, _month.Month, 1);
        int lead = ((int)first.DayOfWeek + 6) % 7;
        int days = DateTime.DaysInMonth(_month.Year, _month.Month);

        return Math.Max(1, (lead + days + 6) / 7);
    }

    private DateOnly MonthGridStart(int rows)
    {
        DateOnly first = new(_month.Year, _month.Month, 1);
        int lead = ((int)first.DayOfWeek + 6) % 7;

        return first.AddDays(-lead);
    }

    private RectF MonthCellRect(RectF rect, int rows, DateOnly day)
    {
        float head = 22f;
        float cellW = rect.W / 7f;
        float cellH = (rect.H - head) / rows;
        DateOnly first = MonthGridStart(rows);
        int index = day.DayNumber - first.DayNumber;
        int column = index % 7;
        int row = index / 7;

        return new RectF(rect.X + column * cellW, rect.Y + head + row * cellH, cellW, cellH);
    }

    // -----------------------------------------------------------------------
    private void BeginNewTaskRange(DateOnly start, DateOnly end)
    {
        DateTime startsAt = start.ToDateTime(TimeOnly.MinValue);
        DateTime endsAt = end.ToDateTime(TimeOnly.MaxValue);
        _draft = new TaskItem
        {
            Id = _nextTaskId,
            ColumnId = FirstColumnId(),
            Due = start,
            AllDay = true,
            StartsAt = startsAt,
            EndsAt = endsAt,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
        };
        RefreshDueLabel(_draft);
        _taskError = "";
        _taskOpen = true;
    }

    private void BeginNewTaskTimeRange(DateOnly day, float startHour, float endHour)
    {
        DateTime startsAt = AtHour(day, startHour);
        DateTime endsAt = AtHour(day, endHour);
        _draft = new TaskItem
        {
            Id = _nextTaskId,
            ColumnId = FirstColumnId(),
            Due = day,
            AllDay = false,
            StartsAt = startsAt,
            EndsAt = endsAt,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
        };
        RefreshDueLabel(_draft);
        _taskError = "";
        _taskOpen = true;
    }

    private static DateTime AtHour(DateOnly date, float hour)
    {
        int minutes = (int)MathF.Round(hour * 60f);
        int hours = Math.Clamp(minutes / 60, 0, 23);
        int rest = minutes % 60;

        return date.ToDateTime(new TimeOnly(hours, rest));
    }

    private void PaintSheetScrim(Ui ui, RectF rect)
    {
        ui.DrawRect(rect, ui.Theme == Theme.Dark ? Color.Rgba(0x00000050) : Color.Rgba(0x1D1D2050), 0f);
    }

    private void PaintSheetBackdrop(Ui ui, RectF rect)
    {
        ThemeStyle style = ui.Style;
        if (ui.Theme == Theme.Dark)
        {
            ui.DrawRectGradient(rect, Color.Rgba(0x2E2E38E1), Color.Rgba(0x191920B1), style.RadiusPanel);
            ui.DrawRect(rect, Color.Transparent, Color.Rgba(0xFFFFFF1A), 1f, style.RadiusPanel);
            ui.DrawRectGradient(new RectF(rect.X, rect.Y, rect.W, 72f), Color.Rgba(0xFFFFFF0A), Color.Transparent, style.RadiusPanel);
        }
        else
        {
            ui.DrawRectGradient(rect, Color.Rgba(0xFFFFFFE1), Color.Rgba(0xF0F1F5B1), style.RadiusPanel);
            ui.DrawRect(rect, Color.Transparent, Color.Rgba(0x1D1D2022), 1f, style.RadiusPanel);
        }
    }

    private CanvasResult DrawSheetScrim(Ui ui) =>
        ui.Canvas("sheet-scrim", Size.Fill, Size.Fill, _paintScrim);

    private static float SheetWidth(Ui ui, float preferred) =>
        MathF.Max(280f, MathF.Min(preferred, ui.ViewportSize().X - 16f));

    private void DrawSheetBackdrop(Ui ui) =>
        ui.Canvas("sheet-backdrop", Size.Fill, Size.Fill, _paintSheetBackdrop);

    private void DrawSheetHeader(Ui ui, UiText title, ref bool open)
    {
        using (ui.Row(new Box { Width = Size.Fill, Align = Align.Center, Gap = 12 }))
        {
            ui.Heading(title, 3);
            ui.Spacer();

            if (ui.IconButton(Icons.X, new ButtonOpts
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Sm,
                Tooltip = "Close",
            }))
            {
                open = false;
            }
        }
    }

    private void FinishSheet(Ui ui, ref bool open, CanvasResult scrim)
    {
        if (ui.KeyPressed(Key.Escape) && !ui.WantsKeyboard)
        {
            open = false;
            return;
        }

        if (!scrim.Clicked)
        {
            return;
        }

        RectF panel = ui.RectOf("sheet-panel");
        if (panel.W <= 0f)
        {
            return;
        }

        (float mouseX, float mouseY) = ui.MousePosition;
        if (mouseX < panel.X || mouseX >= panel.X + panel.W || mouseY < panel.Y || mouseY >= panel.Y + panel.H)
        {
            open = false;
        }
    }

    // ---- 5. Sheets and dialogs -------------------------------------------

    private void DrawTaskDialog(Ui ui)
    {
        if (!_taskOpen || _draft is null)
        {
            return;
        }

        TaskItem draft = _draft;
        UiText title = draft.Id == _nextTaskId && !ContainsTask(draft.Id) ? "New task" : "Edit task";
        CanvasResult scrim = DrawSheetScrim(ui);
        float sheetWidth = SheetWidth(ui, 460);
        using (ui.Box(new Box { Width = Size.Fill, Height = Size.Fill, Pad = 8, Align = Align.Start, Justify = Justify.Start }))
        using (ui.Box(new Box { Id = "sheet-panel", Dir = Dir.Stack, Width = Size.Px(sheetWidth), Height = Size.Fill }))
        {
            DrawSheetBackdrop(ui);
            using (ui.Column(new Box { Width = Size.Fill, Height = Size.Fill, Pad = 20, Gap = 12 }))
            {
                DrawSheetHeader(ui, title, ref _taskOpen);
                using (ui.Scroll(new ScrollOpts { Height = Size.Fill, Width = Size.Fill, FadeEdges = true }))
                using (ui.Column(new Box { Width = Size.Fill, Gap = 12 }))
                {
                    ui.Input("task-title", ref draft.Title, new InputOpts
                    {
                        Label = "Title",
                        Placeholder = "What needs to be done?",
                        AutoFocus = true,
                        Error = _taskError,
                    });
                    ui.TextArea("task-notes", ref draft.Notes, new InputOpts
                    {
                        Label = "Notes",
                        Placeholder = "Add context, links, or a short checklist",
                        Height = 92,
                    });

                    using (ui.Row(new Box { Width = Size.Fill, Gap = 12, Wrap = true, Align = Align.Stretch }))
                    {
                        int columnIndex = ColumnIndex(draft.ColumnId);
                        using (ui.Column(new Box { Width = Size.Grow(2), MinWidth = 180, Gap = 0 }))
                        {
                            if (ui.Select("task-column", _columnNames, ref columnIndex, new SelectOpts { Label = "Status" }) && columnIndex >= 0)
                            {
                                draft.ColumnId = _data.Columns[columnIndex].Id;
                            }
                        }
                        int priority = (int)draft.Priority;
                        using (ui.Column(new Box { Width = Size.Grow(1), MinWidth = 140, Gap = 0 }))
                        {
                            if (ui.Select("task-priority", PriorityLabels, ref priority, new SelectOpts { Label = "Priority" }))
                            {
                                draft.Priority = (Priority)Math.Clamp(priority, 0, 2);
                            }
                        }
                    }

                    DateOnly today = DateOnly.FromDateTime(DateTime.Today);
                    using (ui.Id("task-dates"))
                    {
                        string dateLabel = draft.DueLabel.Length > 0 ? draft.DueLabel : "No dates";
                        if (ui.Button(dateLabel, new ButtonOpts
                        {
                            Icon = Icons.Calendar,
                            IconRight = Icons.ChevronDown,
                            FullWidth = true,
                            Tooltip = "Choose a date range",
                        }))
                        {
                            _dateRangeClicks = 0;
                            ui.PopoverToggle("task-dates-pop");
                        }

                        using (OpenScope popover = ui.Popover("task-dates-pop", new PopoverOpts
                        {
                            Width = 304,
                            Pad = 10,
                        }))
                        {
                            if (popover)
                            {
                                using (ui.Row(new Box { Width = Size.Fill, Gap = 4, Wrap = true }))
                                {
                                    if (ui.Button("Today", new ButtonOpts { Variant = ButtonVariant.Ghost, Size = ControlSize.Sm }))
                                    {
                                        ApplyScheduleRange(draft, today, today);
                                        ui.PopoverClose("task-dates-pop");
                                    }

                                    if (ui.Button("This week", new ButtonOpts { Variant = ButtonVariant.Ghost, Size = ControlSize.Sm }))
                                    {
                                        DateOnly monday = ToDateOnly(WeekStart(ToDate(today)));
                                        ApplyScheduleRange(draft, monday, monday.AddDays(6));
                                        ui.PopoverClose("task-dates-pop");
                                    }

                                    if (ui.Button("Next 7 days", new ButtonOpts { Variant = ButtonVariant.Ghost, Size = ControlSize.Sm }))
                                    {
                                        ApplyScheduleRange(draft, today, today.AddDays(6));
                                        ui.PopoverClose("task-dates-pop");
                                    }
                                }

                                ui.Separator();

                                DateOnly baseDate = draft.Due ?? today;
                                (DateOnly startDate, DateOnly endDate) = TaskDates(draft, baseDate);
                                DateRange dates = new(ToDate(startDate), ToDate(endDate));
                                if (ui.RangeCalendar("task-dates-cal", ref dates, 1))
                                {
                                    DateOnly? nextStart = dates.Start.Year == 0 ? null : ToDateOnly(dates.Start);
                                    DateOnly? nextEnd = dates.End.Year == 0 ? nextStart : ToDateOnly(dates.End);
                                    ApplyScheduleRange(draft, nextStart, nextEnd);
                                    _dateRangeClicks++;
                                    if (_dateRangeClicks >= 2 && dates.Start.Year != 0 && dates.End.Year != 0)
                                    {
                                        ui.PopoverClose("task-dates-pop");
                                    }
                                }
                            }
                        }
                    }

                    if (draft.Due is not null)
                    {
                        bool allDay = draft.AllDay;
                        if (ui.Switch("All day", ref allDay))
                        {
                            ApplyAllDay(draft, allDay);
                        }

                        if (draft.AllDay)
                        {
                            ui.Muted("The task covers the whole date range.");
                        }
                        else
                        {
                            DateTime startAt = draft.StartsAt ?? draft.Due.Value.ToDateTime(new TimeOnly(9, 0));
                            DateTime endAt = draft.EndsAt ?? startAt.AddHours(1);
                            int startHour = startAt.Hour;
                            int startMinute = startAt.Minute;
                            int endHour = endAt.Hour;
                            int endMinute = endAt.Minute;

                            using (ui.Row(new Box { Width = Size.Fill, Gap = 10, Wrap = true, Align = Align.Stretch }))
                            {
                                using (ui.Column(new Box { Width = Size.Grow(1), MinWidth = 140, Gap = 0 }))
                                {
                                    if (ui.TimePicker("task-start-time", ref startHour, ref startMinute, new TimeOpts
                                    {
                                        Label = "Starts",
                                        MinuteStep = 5,
                                    }))
                                    {
                                        draft.StartsAt = DateOnly.FromDateTime(startAt).ToDateTime(new TimeOnly(startHour, startMinute));
                                        EnsureEndAfterStart(draft);
                                        RefreshDueLabel(draft);
                                    }
                                }

                                using (ui.Column(new Box { Width = Size.Grow(1), MinWidth = 140, Gap = 0 }))
                                {
                                    if (ui.TimePicker("task-end-time", ref endHour, ref endMinute, new TimeOpts
                                    {
                                        Label = "Ends",
                                        MinuteStep = 5,
                                    }))
                                    {
                                        draft.EndsAt = DateOnly.FromDateTime(endAt).ToDateTime(new TimeOnly(endHour, endMinute));
                                        EnsureEndAfterStart(draft);
                                        RefreshDueLabel(draft);
                                    }
                                }
                            }
                        }

                        if (ui.Button("Clear dates", new ButtonOpts { Variant = ButtonVariant.Ghost, Size = ControlSize.Sm }))
                        {
                            ApplyScheduleRange(draft, null, null);
                        }
                    }

                    ui.Separator();
                    using (ui.Row(new Box { Width = Size.Fill, Gap = 8, Wrap = true, Align = Align.Center }))
                    {
                        ui.Heading("References", 3);
                        ui.Spacer();
                        if (ui.Button("Add file", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.File, Size = ControlSize.Sm }))
                        {
                            PickReference(ui, false);
                        }

                        if (ui.Button("Add folder", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.Folder, Size = ControlSize.Sm }))
                        {
                            PickReference(ui, true);
                        }
                    }

                    using (ui.Column(new() { Width = Size.Fill }))
                    {
                        for (int i = 0; i < draft.References.Count; i++)
                        {
                            TaskReference reference = draft.References[i];
                            using (ui.Id(reference.Path))
                            using (ui.Row(new Box { Width = Size.Fill, Justify = Justify.Between, Gap = 8, Align = Align.Center }))
                            {
                                ui.Icon(reference.IsFolder ? Icons.Folder : Icons.File, 16, Color.TextSecondary);
                                using (ui.Column(new() { MaxWidth = 320 }))
                                {
                                    ui.Label(reference.Name);
                                    ui.Muted(reference.Path);
                                }
                                using (ui.Row(new() { Align = Align.Center }))
                                {
                                    if (ui.IconButton(Icons.ExternalLink, new ButtonOpts { Tooltip = "Open", Variant = ButtonVariant.Ghost, Size = ControlSize.Sm }))
                                    {
                                        OpenPath(ResolveReferencePath(reference.Path));
                                    }
                                    if (ui.IconButton(Icons.X, new ButtonOpts { Tooltip = "Remove reference", Variant = ButtonVariant.Ghost, Size = ControlSize.Sm }))
                                    {
                                        draft.References.RemoveAt(i);
                                        break;
                                    }
                                }
                            }
                        }
                    }

                    int dropped = ui.Dropzone("task-references", new DropzoneOpts
                    {
                        Title = "Drop files or folders here",
                        Description = "They are attached to this task",
                        Icon = Icons.Paperclip,
                        Compact = true,
                        Height = 58,
                    });
                    if (dropped > 0)
                    {
                        for (int i = 0; i < dropped; i++)
                        {
                            if (ui.DroppedFile(i) is { } path)
                            {
                                AddReference(draft, path);
                            }
                        }
                    }
                    else if (dropped < 0)
                    {
                        PickReference(ui, false);
                    }

                    if (draft.OutlookEventId.Length > 0)
                    {
                        ui.Muted("This task has a linked Outlook event. Changing its due date updates or removes that event on the next calendar sync.");
                    }
                }

                using (ui.Row(new Box { Width = Size.Fill, Gap = 8, Align = Align.Center, PadTop = 8 }))
                {
                    if (ContainsTask(draft.Id) && ui.Button("Delete", new ButtonOpts { Variant = ButtonVariant.Danger, Icon = Icons.Trash2 }))
                    {
                        BeginDeleteTask(draft.Id);
                    }

                    BoardColumn? currentColumn = FindColumn(draft.ColumnId);
                    if (currentColumn?.IsDone == true)
                    {
                        if (ui.Button("Reopen", new ButtonOpts { Variant = ButtonVariant.Outline, Icon = Icons.RotateCcw }))
                        {
                            draft.ColumnId = FirstColumnId();
                            SaveDraftTask();
                        }
                    }
                    else if (ui.Button("Mark as done", new ButtonOpts { Variant = ButtonVariant.Outline, Icon = Icons.CircleCheck }))
                    {
                        draft.ColumnId = FirstDoneColumnId();
                        SaveDraftTask();
                    }

                    ui.Spacer();
                    if (ui.Button("Cancel", new ButtonOpts { Variant = ButtonVariant.Ghost }))
                    {
                        _taskOpen = false;
                    }

                    if (ui.Button("Save task", new ButtonOpts { Variant = ButtonVariant.Primary, Icon = Icons.Check }))
                    {
                        SaveDraftTask();
                    }
                }
            }
        }

        FinishSheet(ui, ref _taskOpen, scrim);
    }

    private void DrawSettingsDialog(Ui ui)
    {
        if (!_settingsOpen)
        {
            return;
        }

        CanvasResult scrim = DrawSheetScrim(ui);
        float sheetWidth = SheetWidth(ui, 680);
        using (ui.Box(new Box { Width = Size.Fill, Height = Size.Fill, Pad = 8, Align = Align.Start, Justify = Justify.Start }))
        using (ui.Box(new Box { Id = "sheet-panel", Dir = Dir.Stack, Width = Size.Px(sheetWidth), Height = Size.Fill }))
        {
            DrawSheetBackdrop(ui);
            using (ui.Column(new Box { Width = Size.Fill, Height = Size.Fill, Pad = 20, Gap = 12 }))
            {
                DrawSheetHeader(ui, "Settings", ref _settingsOpen);
                using (ui.Scroll(new ScrollOpts { Height = Size.Fill, Width = Size.Fill, FadeEdges = true }))
                using (ui.Column(new Box { Width = Size.Fill, Gap = 14, PadY = 4 }))
                {
                    ui.Tabs("settings-tabs", SettingsTabLabels, ref _local.SettingsTab);
                    switch (_local.SettingsTab)
                    {
                        case 0:
                            DrawGeneralSettings(ui);
                            break;
                        case 1:
                            DrawBoardSettings(ui);
                            break;
                        case 2:
                            DrawCalendarSettings(ui);
                            break;
                        case 3:
                            DrawShortcutSettings(ui);
                            break;
                        case 4:
                            DrawDataSettings(ui);
                            break;
                    }
                }

                using (ui.Row(new Box { Width = Size.Fill, Gap = 8, Align = Align.Center, PadTop = 8 }))
                {
                    ui.Spacer();
                    if (ui.Button("Done", new ButtonOpts { Variant = ButtonVariant.Primary, Icon = Icons.Check }))
                    {
                        _settingsOpen = false;
                    }
                }
            }
        }

        FinishSheet(ui, ref _settingsOpen, scrim);
    }

    private void DrawGeneralSettings(Ui ui)
    {
        AppSettings settings = _data.Settings;
        if (ui.Input("board-title", ref _data.Title, new InputOpts { Label = "Board name" }).Changed)
        {
            ui.Window?.SetTitle(_data.Title);
            MarkDirty();
        }
        int theme = ThemeModeIndex(settings);
        if (ui.Segmented("theme", ThemeLabels, ref theme, new SegmentedOpts { Icons = ThemeIcons }))
        {
            theme = Math.Clamp(theme, 0, 2);
            settings.ThemeMode = ThemeLabels[theme];
            settings.FollowSystemTheme = theme == 2;
            MarkDirty();
        }
        int accent = (int)settings.Accent;
        if (ui.Select("accent", AccentLabels, ref accent, new SelectOpts { Label = "Accent" }))
        {
            settings.Accent = (Accent)Math.Clamp(accent, 0, AccentLabels.Length - 1);
            MarkDirty();
        }
        if (ui.Slider("Corner radius", ref settings.Radius, 0, 16, new SliderOpts { Step = 1, ShowValue = true }))
        {
            MarkDirty();
        }

        if (ui.Switch("Compact layout", ref settings.Compact))
        {
            MarkDirty();
        }

        if (ui.Switch("Chinese lunar dates", ref _local.Lunar))
        {
            QueueLocalSave();
        }

        ui.Muted("Shows the lunar day under each date in the month grid.");

        if (ui.Switch("Follow system theme", ref settings.FollowSystemTheme))
        {
            if (settings.FollowSystemTheme)
            {
                settings.ThemeMode = "System";
            }
            else if (settings.ThemeMode == "System")
            {
                settings.ThemeMode = "Dark";
            }

            MarkDirty();
        }
        if (ui.Switch("Reduce motion", ref settings.ReducedMotion))
        {
            MarkDirty();
        }

        if (OperatingSystem.IsWindows())
        {
            if (ui.Switch("Start with Windows", ref _local.AutoStart))
            {
                ApplyAutoStart();
                QueueLocalSave();
            }

            ui.Muted(_autoStartNote.Length > 0
                ? _autoStartNote
                : "Opens the board at sign-in with the current file.");

            if (ui.Switch("Stay on the desktop", ref _local.StayOnDesktop))
            {
                ApplyDesktopPin(ui.Window?.NativeWindow ?? 0);
                QueueLocalSave();
            }

            ui.Muted("Win+D shows the board instead of minimizing it; it stays behind every other window.");
        }
    }

    private void DrawBoardSettings(Ui ui)
    {
        ui.Heading("Columns", 3);
        ui.Muted("Rename stages, set work-in-progress limits, and choose a status color.");
        int moveFrom = -1;
        int moveTo = -1;
        string? removeId = null;
        for (int i = 0; i < _data.Columns.Count; i++)
        {
            BoardColumn column = _data.Columns[i];
            using (ui.Id(column.Id))
            using (ui.Row(new Box { Width = Size.Fill, Gap = 8, Wrap = true, Align = Align.Center }))
            {
                ui.Icon(Icons.GripVertical, 16, Color.TextMuted);
                if (ui.Input($"column-name:{column.Id}", ref column.Name, new InputOpts { Width = Size.Grow(1) }).Changed)
                {
                    RebuildColumnNames();
                    MarkDirty();
                }
                double limit = column.Limit;
                ui.Text("WIP", new TextOpts { Size = 10, Color = Color.TextMuted, NoWrap = true });
                if (ui.Number("wip", ref limit, 0, 99, new NumberOpts { Width = Size.Px(96) }))
                {
                    column.Limit = (int)Math.Clamp(limit, 0, 99);
                    MarkDirty();
                }
                int tone = ToneIndex(column.Tone);
                if (ui.Select("tone", ToneLabels, ref tone, new SelectOpts { Width = Size.Px(112) }))
                {
                    column.Tone = ToneValues[Math.Clamp(tone, 0, ToneValues.Length - 1)];
                    MarkDirty();
                }
                if (ui.Checkbox("Done stage", ref column.IsDone))
                {
                    MarkDirty();
                }

                if (ui.IconButton(Icons.ArrowUp, new ButtonOpts { Tooltip = "Move up", Variant = ButtonVariant.Ghost, Disabled = i == 0 }) && i > 0)
                { moveFrom = i; moveTo = i - 1; }
                if (ui.IconButton(Icons.ArrowDown, new ButtonOpts { Tooltip = "Move down", Variant = ButtonVariant.Ghost, Disabled = i == _data.Columns.Count - 1 }) && i < _data.Columns.Count - 1)
                { moveFrom = i; moveTo = i + 1; }
                bool hasTasks = CountTasksInColumn(column.Id) > 0;
                if (ui.IconButton(Icons.Trash2, new ButtonOpts { Tooltip = hasTasks ? "Move or delete its tasks first" : "Remove column", Variant = ButtonVariant.Ghost, Disabled = _data.Columns.Count <= 2 || hasTasks }))
                {
                    removeId = column.Id;
                }
            }
        }
        if (moveFrom >= 0 && moveTo >= 0 && moveTo < _data.Columns.Count)
        {
            (_data.Columns[moveFrom], _data.Columns[moveTo]) = (_data.Columns[moveTo], _data.Columns[moveFrom]);
            RebuildColumnNames();
            MarkDirty();
        }
        if (removeId is not null)
        {
            _data.Columns.RemoveAll(c => c.Id == removeId);
            RebuildColumnNames();
            MarkDirty();
        }
        if (ui.Button("Add column", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.Plus }))
        {
            _data.Columns.Add(new BoardColumn { Name = "New stage", Tone = Tone.Accent });
            RebuildColumnNames();
            MarkDirty();
        }
    }

    private void DrawCalendarSettings(Ui ui)
    {
        DrawIcsSettings(ui);

        ui.Separator();
        using (OpenScope microsoft = ui.Accordion("Microsoft 365 / Outlook", ref _microsoftOpen))
        {
            if (microsoft.Open)
            {
                DrawMicrosoftCalendar(ui, _data.Settings.Calendar);
            }
        }
    }

    private void DrawIcsSettings(Ui ui)
    {
        ui.Heading("Subscribed calendars", 3);
        ui.Muted("Paste a published .ics link from Outlook, Google Calendar, or another calendar app. Read-only, no account, no consent.");

        for (int i = 0; i < _local.IcsFeeds.Count; i++)
        {
            IcsSubscription feed = _local.IcsFeeds[i];
            using (ui.Row(new Box { Width = Size.Fill, Align = Align.Center, Gap = 8 }))
            {
                using (ui.Column(new Box { Width = Size.Fill, MinWidth = 0, Gap = 1 }))
                {
                    ui.Text(feed.Name, new TextOpts { Size = 12, Font = Font.Medium, NoWrap = true });
                    ui.Text(feed.Url, new TextOpts { Size = 10, Color = Color.TextMuted, NoWrap = true });
                }

                if (ui.IconButton(Icons.X, new ButtonOpts
                {
                    Tooltip = $"Remove {feed.Name}",
                    Size = ControlSize.Sm,
                    Variant = ButtonVariant.Ghost,
                }))
                {
                    _local.IcsFeeds.RemoveAt(i);
                    QueueLocalSave();
                    _icsFetchedUtc = default;
                    RequestIcsRefresh(force: true);
                    break;
                }
            }
        }

        ui.Input("ics-url", ref _icsUrl, new InputOpts
        {
            Label = "ICS link",
            Placeholder = "https://example.com/calendar.ics",
        });

        using (ui.Row(new Box { Gap = 8, Wrap = true }))
        {
            if (ui.Button("Add", new ButtonOpts
            {
                Variant = ButtonVariant.Secondary,
                Icon = Icons.Plus,
                Disabled = _icsUrl.Trim().Length == 0,
            }))
            {
                AddIcsFeed(ui);
            }

            if (_local.IcsFeeds.Count > 0 && ui.Button("Refresh now", new ButtonOpts
            {
                Variant = ButtonVariant.Ghost,
                Icon = Icons.RefreshCw,
                Loading = _ics.IsRunning,
            }))
            {
                RequestIcsRefresh(force: true);
            }
        }

        if (_icsStatus.Length > 0)
        {
            ui.Muted(_icsStatus);
        }

        ui.Muted("The link is a secret: it stays in local app data and is never written to kanban.json or Git.");
    }

    private void DrawMicrosoftCalendar(Ui ui, CalendarSettings settings)
    {
        if (_graph.HasTokens)
        {
            ui.Badge($"Signed in as {_graph.Account}", new BadgeOpts { Tone = Tone.Success, Icon = Icons.Cloud });
        }
        else
        {
            ui.Muted("Sign in with a Microsoft work, school, or personal account.");
        }

        if (_calendarNames.Length > 0)
        {
            int selected = CalendarIndex(_local.CalendarId);
            if (ui.Select("calendar-choice", _calendarNames, ref selected, new SelectOpts { Label = "Calendar" }) && selected >= 0 && selected < _calendars.Count)
            {
                _local.CalendarId = _calendars[selected].Id;
                _local.CalendarName = _calendars[selected].Name;
                QueueLocalSave();
            }
        }
        else
        {
            ui.Muted("Sign in and sync to choose one of your calendars.");
        }

        if (ui.Switch("Sync automatically", ref settings.AutoSync))
        {
            _calendarContentDirty = true;
            MarkDirty();
        }
        if (ui.Switch("Add due tasks to Outlook", ref settings.IncludeDueTasks))
        {
            _calendarContentDirty = true;
            MarkDirty();
        }
        if (settings.IncludeDueTasks)
        {
            ui.Muted("Due tasks become all-day Outlook events. Edits and date changes update their linked events; deleted tasks remove them on the next sync.");
        }

        double before = settings.DaysBefore;
        if (ui.Number("days-before", ref before, 0, 365, new NumberOpts { Label = "Sync days before", Width = Size.Px(150) }))
        { settings.DaysBefore = (int)before; MarkDirty(); }
        double after = settings.DaysAfter;
        if (ui.Number("days-after", ref after, 1, 730, new NumberOpts { Label = "Sync days after", Width = Size.Px(150) }))
        { settings.DaysAfter = (int)after; MarkDirty(); }

        AuthProgress? progress = _auth.Latest;
        if (_auth.IsRunning && progress is not null)
        {
            ui.Separator();
            ui.Heading(progress.Code, 2);
            ui.Muted(progress.Message);
            using (ui.Row(new Box { Gap = 8, Wrap = true }))
            {
                if (ui.Button("Copy code", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.Copy }))
                {
                    ui.SetClipboard(progress.Code);
                }

                if (ui.Button("Open browser", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.ExternalLink }))
                {
                    CuiWindow.OpenUrl(progress.Uri);
                }

                if (ui.Button("Cancel sign-in", new ButtonOpts { Variant = ButtonVariant.Ghost }))
                {
                    _auth.Cancel();
                }
            }
        }

        using (ui.Row(new Box { Gap = 8, Wrap = true }))
        {
            if (!_graph.HasTokens)
            {
                if (ui.Button("Sign in with Microsoft", new ButtonOpts
                {
                    Variant = ButtonVariant.Primary,
                    Icon = Icons.LogIn,
                    Loading = _auth.IsRunning,
                    Disabled = _auth.IsRunning,
                }))
                {
                    StartSignIn();
                }
            }
            else
            {
                if (ui.Button("Sync now", new ButtonOpts { Variant = ButtonVariant.Primary, Icon = Icons.RefreshCw, Loading = _sync.IsRunning }))
                {
                    RequestCalendarSync(true);
                }

                if (ui.Button("Sign out", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.LogOut }))
                {
                    SignOut();
                }
            }
        }
        if (_syncStatus.Length > 0)
        {
            ui.Muted(_syncStatus);
        }

        ui.Muted("Tokens stay in local app data: encrypted on Windows, user-only on Unix. They never enter kanban.json or Git.");

        ui.Separator();
        if (ui.Switch("Use a custom Entra app", ref settings.CustomApp))
        {
            _calendarContentDirty = true;
            MarkDirty();
        }

        ui.Muted("Only for organizations that require their own app registration. Everyone else can just sign in.");

        if (settings.CustomApp)
        {
            if (ui.Input("microsoft-client", ref settings.ClientId, new InputOpts
            {
                Label = "Application (client) ID",
                Hint = "Public client only. No client secret is used.",
            }).Changed)
            { _calendarContentDirty = true; MarkDirty(); }

            if (ui.Input("microsoft-tenant", ref settings.Tenant, new InputOpts
            {
                Label = "Tenant",
                Hint = "Use common for work/school and personal accounts, organizations for work/school only, or a tenant ID.",
            }).Changed)
            { _calendarContentDirty = true; MarkDirty(); }

            ui.Muted("Enable public client flows and delegated User.Read + Calendars.ReadWrite on the registration.");
        }
    }

    private void AddIcsFeed(Ui ui)
    {
        string url = _icsUrl.Trim();
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url[9..];
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ui.Toast("Not an ICS link", new ToastOpts
            {
                Description = "Paste an http(s) link to a published .ics calendar.",
                Tone = Tone.Warning,
            });
            return;
        }

        for (int i = 0; i < _local.IcsFeeds.Count; i++)
        {
            if (string.Equals(_local.IcsFeeds[i].Url, url, StringComparison.OrdinalIgnoreCase))
            {
                ui.Toast("Already subscribed", new ToastOpts
                {
                    Description = "This .ics link is already in the list.",
                    Tone = Tone.Info,
                });
                return;
            }
        }

        string name = uri.Host.Length > 0 ? uri.Host : "Subscribed calendar";
        _local.IcsFeeds.Add(new IcsSubscription { Name = name, Url = url });
        _icsUrl = "";
        _icsFetchedUtc = default;
        QueueLocalSave();
        RequestIcsRefresh(force: true);
    }
    private void DrawShortcutSettings(Ui ui)
    {
        ShortcutSettings shortcuts = _data.Settings.Shortcuts;
        ui.Heading("Keyboard shortcuts", 3);
        ui.Muted("Click a shortcut, then press the new key combination. Backspace clears it.");
        DrawShortcut(ui, "New task", shortcuts.NewTask);
        DrawShortcut(ui, "Search tasks", shortcuts.Search);
        DrawShortcut(ui, "Board view", shortcuts.Board);
        DrawShortcut(ui, "Month view", shortcuts.Month);
        DrawShortcut(ui, "Week view", shortcuts.Week);
        DrawShortcut(ui, "Open settings", shortcuts.Settings);
        DrawShortcut(ui, "Save board", shortcuts.Save);
        DrawShortcut(ui, "Sync calendar", shortcuts.SyncCalendar);
    }

    private void DrawShortcut(Ui ui, string label, ShortcutBinding binding)
    {
        using (ui.Row(new Box { Width = Size.Fill, Gap = 12, Align = Align.Center }))
        {
            ui.Label(label);
            ui.Spacer();
            KeyCombo combo = binding.ToCombo();
            if (ui.ShortcutRecorder($"shortcut:{label}", ref combo, new ShortcutRecorderOpts { Width = Size.Px(190) }))
            {
                binding.Mods = combo.Mods;
                binding.Key = combo.Key;
                MarkDirty();
            }
        }
    }

    private void DrawDataSettings(Ui ui)
    {
        ui.Heading("Board file", 3);
        ui.Text(_dataPath, new TextOpts { NoWrap = true });
        ui.Muted(_gitRoot is null ? "This file is outside a Git repository." : $"Git repository: {_gitRoot}");
        if (ui.Switch("Save automatically", ref _data.Settings.AutoSave))
        {
            MarkDirty();
        }

        if (ui.Switch("Commit and push after saving", ref _data.Settings.GitAutoSync))
        {
            MarkDirty();
        }

        ui.Muted("Git sync stages only the board JSON. Other staged or modified files are never committed. Auto-push stops if the branch has other unpushed commits.");
        ui.Muted("Tokens and local account/window state stay outside Git. The JSON contains task text and reference paths; review it before sharing.");
        ui.Muted("References inside the repository are saved as relative paths. External references remain absolute and should be reviewed before sharing the JSON.");
        using (ui.Row(new Box { Gap = 8, Wrap = true }))
        {
            if (ui.Button("Save now", new ButtonOpts { Variant = ButtonVariant.Primary, Icon = Icons.Save }))
            {
                SaveNow();
            }

            if (ui.Button("Choose or create JSON…", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.Folder }))
            {
                PickDataFile(ui);
            }

            if (ui.Button("Open folder", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.FolderOpen }))
            {
                OpenPath(Path.GetDirectoryName(_dataPath)!);
            }

            if (ui.Button("Reload", new ButtonOpts { Variant = ButtonVariant.Ghost, Icon = Icons.RotateCcw }))
            {
                BeginReload();
            }
        }
        ui.Muted("Choose or create JSON switches to an existing board, or starts an empty one in a file the first save creates.");
        ui.Muted(_saveStatus);
    }

    private void DrawEventDialog(Ui ui)
    {
        if (!_eventOpen || _selectedEvent is null)
        {
            return;
        }

        GraphEvent item = _selectedEvent;
        CanvasResult scrim = DrawSheetScrim(ui);
        float sheetWidth = SheetWidth(ui, 480);
        using (ui.Box(new Box { Width = Size.Fill, Height = Size.Fill, Pad = 8, Align = Align.Start, Justify = Justify.Start }))
        using (ui.Box(new Box { Id = "sheet-panel", Dir = Dir.Stack, Width = Size.Px(sheetWidth), Height = Size.Fill }))
        {
            DrawSheetBackdrop(ui);
            using (ui.Column(new Box { Width = Size.Fill, Height = Size.Fill, Pad = 20, Gap = 12 }))
            {
                DrawSheetHeader(ui, item.Subject, ref _eventOpen);
                using (ui.Scroll(new ScrollOpts { Height = Size.Fill, Width = Size.Fill, FadeEdges = true }))
                using (ui.Column(new Box { Width = Size.Fill, Gap = 10 }))
                {
                    ui.Badge(item.Source, new BadgeOpts { Tone = Tone.Info, Icon = Icons.Calendar });
                    ui.Label(_eventStartLabel);
                    ui.Label(_eventEndLabel);
                    if (!string.IsNullOrWhiteSpace(item.Location?.DisplayName))
                    {
                        ui.Label(item.Location.DisplayName);
                    }

                    if (!string.IsNullOrWhiteSpace(item.BodyPreview))
                    {
                        ui.Text(item.BodyPreview);
                    }
                }

                using (ui.Row(new Box { Width = Size.Fill, Gap = 8, Align = Align.Center, PadTop = 8 }))
                {
                    ui.Spacer();
                    if (!string.IsNullOrWhiteSpace(item.WebLink) && ui.Button("Open in Outlook", new ButtonOpts { Icon = Icons.ExternalLink }))
                    {
                        CuiWindow.OpenUrl(item.WebLink);
                    }

                    if (ui.Button("Close", new ButtonOpts { Variant = ButtonVariant.Primary }))
                    {
                        _eventOpen = false;
                    }
                }
            }
        }

        FinishSheet(ui, ref _eventOpen, scrim);
    }

    private void DrawConfirmDialog(Ui ui)
    {
        if (!_confirmOpen)
        {
            return;
        }

        CanvasResult scrim = DrawSheetScrim(ui);
        float sheetWidth = SheetWidth(ui, 440);
        using (ui.Box(new Box { Width = Size.Fill, Height = Size.Fill, Pad = 8, Align = Align.Start, Justify = Justify.Start }))
        using (ui.Box(new Box { Id = "sheet-panel", Dir = Dir.Stack, Width = Size.Px(sheetWidth), Height = Size.Fill }))
        {
            DrawSheetBackdrop(ui);
            using (ui.Column(new Box { Width = Size.Fill, Height = Size.Fill, Pad = 20, Gap = 12 }))
            {
                DrawSheetHeader(ui, _confirmTitle, ref _confirmOpen);
                using (ui.Scroll(new ScrollOpts { Height = Size.Fill, Width = Size.Fill, FadeEdges = true }))
                {
                    ui.Text(_confirmMessage);
                }

                using (ui.Row(new Box { Width = Size.Fill, Gap = 8, Align = Align.Center, PadTop = 8 }))
                {
                    ui.Spacer();
                    if (ui.Button("Cancel", new ButtonOpts { Variant = ButtonVariant.Ghost }))
                    {
                        _confirmOpen = false;
                    }

                    if (ui.Button("Confirm", new ButtonOpts { Variant = ButtonVariant.Danger }))
                    {
                        _confirmOpen = false;
                        if (_confirmAction == ConfirmAction.DeleteTask)
                        {
                            DeleteTask(_pendingDeleteTaskId);
                        }
                        else if (_confirmAction == ConfirmAction.ReloadData)
                        {
                            ReloadData();
                        }
                    }
                }
            }
        }

        FinishSheet(ui, ref _confirmOpen, scrim);
    }

    private void HandleShortcuts(Ui ui)
    {
        if (ui.WantsKeyboard || _taskOpen || _settingsOpen || _confirmOpen || _eventOpen)
        {
            return;
        }

        ShortcutSettings s = _data.Settings.Shortcuts;
        if (Matches(ui, s.NewTask))
        {
            BeginNewTask(FirstColumnId());
        }
        else if (Matches(ui, s.Search))
        {
            ui.Focus("search");
        }
        else if (Matches(ui, s.Board))
        {
            SetView(ViewMode.Board);
        }
        else if (Matches(ui, s.Month))
        {
            SetView(ViewMode.Month);
        }
        else if (Matches(ui, s.Week))
        {
            SetView(ViewMode.Week);
        }
        else if (Matches(ui, s.Settings))
        {
            OpenSettings();
        }
        else if (Matches(ui, s.Save))
        {
            SaveNow();
        }
        else if (Matches(ui, s.SyncCalendar) && _graph.HasTokens)
        {
            RequestCalendarSync(true);
        }
    }

    private static bool Matches(Ui ui, ShortcutBinding binding) =>
        binding.Key != Key.None && ui.Shortcut((Mods)binding.Mods, binding.Key);

    private void HandleAuthProgress(Ui ui)
    {
        AuthProgress? progress = _auth.Latest;
        if (progress is null)
        {
            return;
        }

        if (progress.Phase == "waiting" && progress.Uri.Length > 0 && progress.Uri != _openedAuthUri)
        {
            _openedAuthUri = progress.Uri;
            CuiWindow.OpenUrl(progress.Uri);
        }
        if (progress.Phase == "signed-in" && !_authHandled)
        {
            _authHandled = true;
            _syncStatus = $"Signed in as {progress.Account}";
            RequestCalendarSync(true);
        }
    }

    private void HandleOperationErrors()
    {
        Exception? saveError = _save.Error;
        if (saveError is not null && saveError != _lastSaveError)
        {
            _lastSaveError = saveError;
            _saveStatus = "Save failed";
            _saveTone = Tone.Danger;
        }
        Exception? syncError = _sync.Error;
        if (syncError is not null && syncError != _lastSyncError)
        {
            _lastSyncError = syncError;
            _syncStatus = syncError.Message;
        }
        Exception? authError = _auth.Error;
        if (authError is not null && authError != _lastAuthError)
        {
            _lastAuthError = authError;
            _syncStatus = authError.Message;
        }
        if (_dataSwitch.Error is { } switchError)
        {
            _saveStatus = "Could not switch board file";
            _saveTone = Tone.Danger;
            _syncStatus = switchError.Message;
        }
    }

    private void StartSignIn()
    {
        CalendarSettings settings = _data.Settings.Calendar;
        string clientId = settings.EffectiveClientId;
        string tenant = settings.EffectiveTenant;
        if (clientId.Length == 0)
        {
            return;
        }

        _authHandled = false;
        _openedAuthUri = null;
        _lastAuthError = null;
        _auth.Run((ct, publish) => _graph.SignInAsync(clientId, tenant, publish, ct));
    }

    private void SignOut()
    {
        _auth.Cancel();
        _sync.Cancel();
        _graph.SignOut();
        _calendars.Clear();
        _graphEvents.Clear();
        _calendarNames = [];
        _local.CalendarId = "";
        _local.CalendarName = "";
        _syncStatus = "Signed out";
        _calendarCacheDirty = true;
        QueueLocalSave();
    }

    // ---- 6. Calendar sync ------------------------------------------------

    private void RequestCalendarSync(bool force)
    {
        if (!_graph.HasTokens || _sync.IsRunning)
        {
            return;
        }

        (DateOnly from, DateOnly to) = SyncRange();
        if (!force && _hasSyncRequest && from == _lastSyncFrom && to == _lastSyncTo && _local.CalendarId == _lastSyncCalendarId && !_calendarContentDirty)
        {
            return;
        }

        _lastSyncFrom = from;
        _lastSyncTo = to;
        _lastSyncCalendarId = _local.CalendarId;
        _hasSyncRequest = true;
        _calendarContentDirty = false;
        _lastSyncError = null;
        _syncStatus = "Syncing calendar…";
        CalendarSyncRequest request = BuildSyncRequest(from, to);
        _sync.Run(ct => _graph.SyncAsync(request, ct));
    }

    private void MaybeAutoSync()
    {
        if (!_data.Settings.Calendar.AutoSync || !_graph.HasTokens)
        {
            return;
        }

        if (!_initialSyncChecked)
        {
            _initialSyncChecked = true;
            RequestCalendarSync(false);
            return;
        }
        (DateOnly from, DateOnly to) = SyncRange();
        if (!_hasSyncRequest || from != _lastSyncFrom || to != _lastSyncTo || _local.CalendarId != _lastSyncCalendarId || _calendarContentDirty)
        {
            RequestCalendarSync(false);
        }
    }

    private void MaybeRefreshIcs()
    {
        if (_local.IcsFeeds.Count == 0 || _ics.IsRunning)
        {
            return;
        }

        (DateOnly from, DateOnly to) = SyncRange();
        bool stale = _icsFetchedUtc == default
            || DateTimeOffset.UtcNow - _icsFetchedUtc > TimeSpan.FromMinutes(15);

        if (from != _icsFrom || to != _icsTo || stale)
        {
            RequestIcsRefresh(from, to, force: false);
        }
    }

    private void RequestIcsRefresh(bool force)
    {
        (DateOnly from, DateOnly to) = SyncRange();
        RequestIcsRefresh(from, to, force);
    }

    private void RequestIcsRefresh(DateOnly from, DateOnly to, bool force)
    {
        if (_local.IcsFeeds.Count == 0)
        {
            _ics.Cancel();
            _icsEvents.Clear();
            _icsStatus = "";
            _icsFetchedUtc = default;
            _calendarCacheDirty = true;
            return;
        }

        if (!force && (_ics.IsRunning || (from == _icsFrom && to == _icsTo && _icsFetchedUtc != default)))
        {
            return;
        }

        _icsFrom = from;
        _icsTo = to;
        _icsStatus = "Refreshing subscribed calendars…";
        IcsSubscription[] feeds = [.. _local.IcsFeeds];
        _ics.Restart(ct => _icsClient.FetchAsync(feeds, from, to, ct));
    }

    private void ApplyIcs(IcsResult result)
    {
        _icsEvents.Clear();
        _icsEvents.AddRange(result.Events);
        _icsFetchedUtc = result.FetchedUtc;
        _icsStatus = result.Error.Length > 0
            ? $"Subscribed calendars: {result.Events.Count} events · {result.Error}"
            : $"Subscribed calendars: {result.Events.Count} events · {result.FetchedUtc.ToLocalTime():HH:mm}";
        _calendarCacheDirty = true;
    }

    private (DateOnly From, DateOnly To) SyncRange()
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        DateOnly from = today.AddDays(-Math.Max(0, _data.Settings.Calendar.DaysBefore));
        DateOnly to = today.AddDays(Math.Max(1, _data.Settings.Calendar.DaysAfter));
        if (_local.View == ViewMode.Month)
        {
            DateOnly first = new(_month.Year, _month.Month, 1);
            DateOnly last = first.AddMonths(1).AddDays(-1);
            if (first < from)
            {
                from = first;
            }

            if (last > to)
            {
                to = last;
            }
        }
        else if (_local.View == ViewMode.Week)
        {
            DateOnly start = ToDateOnly(_weekStart);
            DateOnly end = start.AddDays(6);
            if (start < from)
            {
                from = start;
            }

            if (end > to)
            {
                to = end;
            }
        }
        return (from, to);
    }

    private CalendarSyncRequest BuildSyncRequest(DateOnly from, DateOnly to)
    {
        TaskItem[] tasks = new TaskItem[_data.Tasks.Count];
        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            tasks[i] = _data.Tasks[i].Clone();
        }

        PendingEventDelete[] deletes = new PendingEventDelete[_data.PendingEventDeletes.Count];
        for (int i = 0; i < deletes.Length; i++)
        {
            deletes[i] = _data.PendingEventDeletes[i];
        }

        return new CalendarSyncRequest
        {
            Settings = _data.Settings.Calendar.Clone(),
            From = from,
            To = to,
            CalendarId = _local.CalendarId,
            Tasks = tasks,
            PendingDeletes = deletes,
        };
    }

    private void ApplyCalendarSync(CalendarSyncResult result)
    {
        _calendars.Clear();
        _calendars.AddRange(result.Calendars);
        _calendarNames = new string[_calendars.Count];
        for (int i = 0; i < _calendars.Count; i++)
        {
            _calendarNames[i] = _calendars[i].Name;
        }

        _graphEvents.Clear();
        for (int i = 0; i < result.Events.Count; i++)
        {
            GraphEvent item = result.Events[i];
            bool deleted = false;
            for (int d = 0; d < result.DeletedEvents.Count; d++)
            {
                if (result.DeletedEvents[d].EventId == item.Id)
                { deleted = true; break; }
            }

            if (!deleted)
            {
                _graphEvents.Add(item);
            }
        }
        _graph.SetAccount(result.Account);
        if (_local.CalendarId == result.RequestedCalendarId || _local.CalendarId.Length == 0)
        {
            _local.CalendarId = result.CalendarId;
            _local.CalendarName = result.CalendarName;
        }
        else
        {
            _calendarContentDirty = true;
        }
        _syncStatus = result.Warnings.Count == 0
            ? $"Synced {result.Events.Count} events · {result.SyncedUtc.ToLocalTime():HH:mm}"
            : $"Synced with {result.Warnings.Count} warning(s)";
        _calendarCacheDirty = true;
        bool changed = false;
        for (int i = 0; i < result.TaskUpdates.Count; i++)
        {
            TaskCalendarUpdate update = result.TaskUpdates[i];
            TaskItem? task = FindTask(update.TaskId);
            if (task is null)
            {
                if (update.EventId.Length > 0 && !_data.PendingEventDeletes.Exists(p => p.EventId == update.EventId && p.CalendarId == update.CalendarId))
                {
                    _data.PendingEventDeletes.Add(new PendingEventDelete(update.EventId, update.CalendarId));
                    changed = true;
                }
                continue;
            }
            task.OutlookEventId = update.EventId;
            task.OutlookCalendarId = update.CalendarId;
            if (TaskFingerprint.Of(task) == update.SourceFingerprint)
            {
                task.CalendarFingerprint = update.Fingerprint;
            }
            else
            {
                _calendarContentDirty = true;
            }

            task.UpdatedUtc = DateTime.UtcNow;
            changed = true;
        }
        for (int i = 0; i < result.DeletedEvents.Count; i++)
        {
            DeletedCalendarEvent deleted = result.DeletedEvents[i];
            int index = _data.PendingEventDeletes.FindIndex(p => p.EventId == deleted.EventId && p.CalendarId == deleted.CalendarId);
            if (index >= 0)
            { _data.PendingEventDeletes.RemoveAt(index); changed = true; }
        }
        if (changed)
        {
            MarkDirty();
        }

        QueueLocalSave();
    }

    private void RebuildCalendarCache()
    {
        if (!_calendarCacheDirty)
        {
            return;
        }

        _calendarCacheDirty = false;
        List<MonthItem> month = new();
        List<WeekItem> week = new();
        DateOnly weekStart = ToDateOnly(_weekStart);
        DateOnly weekEnd = weekStart.AddDays(6);

        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            TaskItem task = _data.Tasks[i];
            if (task.Due is not { } due)
            {
                continue;
            }

            BoardColumn? column = FindColumn(task.ColumnId);
            bool done = column?.IsDone == true;
            Tone tone = done ? DoneEventTone : column?.Tone ?? Tone.Neutral;
            string title = done ? "✓ " + task.Title : task.Title;
            (DateOnly startDate, DateOnly endDate) = TaskDates(task, due);
            bool allDay = task.AllDay || startDate != endDate || task.StartsAt is null || task.EndsAt is null;
            float time = allDay ? 0f : HourOf(task.StartsAt!.Value);
            string detail;

            if (allDay)
            {
                detail = startDate == endDate
                    ? "All day"
                    : string.Create(CultureInfo.InvariantCulture, $"{startDate:MMM d} – {endDate:MMM d}");
            }
            else if (startDate == endDate)
            {
                detail = string.Create(CultureInfo.InvariantCulture, $"{task.StartsAt!.Value:HH:mm} – {task.EndsAt!.Value:HH:mm}");
            }
            else
            {
                detail = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{task.StartsAt!.Value:MMM d HH:mm} – {task.EndsAt!.Value:MMM d HH:mm}");
            }

            if (done)
            {
                detail = detail.Length == 0 ? "Done" : detail + " · Done";
            }

            string weekDetail = done ? "Done" : column?.Name ?? "";
            CalendarSource source = new() { TaskId = task.Id };
            month.Add(new MonthItem(title, detail, startDate, endDate, time, allDay, tone, source, done));

            if (allDay)
            {
                DateOnly from = startDate > weekStart ? startDate : weekStart;
                DateOnly to = endDate < weekEnd ? endDate : weekEnd;

                for (DateOnly date = from; date <= to; date = date.AddDays(1))
                {
                    int day = date.DayNumber - weekStart.DayNumber;
                    week.Add(new WeekItem
                    {
                        Event = new CalendarEvent(title, weekDetail, day, 9, 10, tone),
                        Source = source,
                        AllDay = true,
                    });
                }

                continue;
            }

            DateOnly first = startDate > weekStart ? startDate : weekStart;
            DateOnly last = endDate < weekEnd ? endDate : weekEnd;

            for (DateOnly date = first; date <= last; date = date.AddDays(1))
            {
                float startHour = date == startDate
                    ? Math.Clamp(HourOf(task.StartsAt!.Value), 0f, 23.75f)
                    : 0f;
                float endHour = date == endDate
                    ? Math.Clamp(HourOf(task.EndsAt!.Value), startHour + 0.25f, 24f)
                    : 24f;
                int day = date.DayNumber - weekStart.DayNumber;
                week.Add(new WeekItem
                {
                    Event = new CalendarEvent(title, weekDetail, day, startHour, endHour, tone),
                    Source = source,
                    AllDay = false,
                });
            }
        }

        AddExternalEvents(month, week, _graphEvents, weekStart, weekEnd);
        AddExternalEvents(month, week, _icsEvents, weekStart, weekEnd);

        _monthItems = month.ToArray();
        _weekItems = week.ToArray();
        _weekEvents = new CalendarEvent[week.Count];
        _weekOriginal = new CalendarEvent[week.Count];

        for (int i = 0; i < week.Count; i++)
        {
            _weekEvents[i] = week[i].Event;
            _weekOriginal[i] = week[i].Event;
        }
    }

    private void AddExternalEvents(
        List<MonthItem> month,
        List<WeekItem> week,
        List<GraphEvent> events,
        DateOnly weekStart,
        DateOnly weekEnd)
    {
        for (int i = 0; i < events.Count; i++)
        {
            GraphEvent item = events[i];
            bool linkedTask = false;

            for (int t = 0; t < _data.Tasks.Count; t++)
            {
                if (_data.Tasks[t].OutlookEventId == item.Id)
                { linkedTask = true; break; }
            }

            if (linkedTask)
            {
                continue;
            }

            DateTimeOffset start = item.IsAllDay ? item.StartUtc : item.StartUtc.ToLocalTime();
            DateTimeOffset end = item.IsAllDay ? item.EndUtc : item.EndUtc.ToLocalTime();
            Tone tone = item.ShowAs switch
            {
                "tentative" => Tone.Warning,
                "away" or "oof" => Tone.Neutral,
                "free" => Tone.Neutral,
                _ => Tone.Info,
            };
            DateOnly startDate = DateOnly.FromDateTime(start.DateTime);
            DateOnly endDate = DateOnly.FromDateTime(end.DateTime);

            if (item.IsAllDay && endDate > startDate)
            {
                endDate = endDate.AddDays(-1);
            }

            bool allDay = item.IsAllDay || startDate != endDate;
            float time = allDay ? 0f : start.Hour + start.Minute / 60f;
            string detail = allDay
                ? startDate == endDate
                    ? "All day"
                    : string.Create(CultureInfo.InvariantCulture, $"{startDate:MMM d} – {endDate:MMM d}")
                : string.Create(CultureInfo.InvariantCulture, $"{start:HH:mm} – {end:HH:mm}");
            CalendarSource source = new() { Event = item };
            month.Add(new MonthItem(item.Subject, detail, startDate, endDate, time, allDay, tone, source));

            if (end > weekStart.ToDateTime(TimeOnly.MinValue) && start < weekEnd.ToDateTime(TimeOnly.MaxValue))
            {
                DateOnly first = startDate > weekStart ? startDate : weekStart;
                DateOnly last = endDate < weekEnd ? endDate : weekEnd;

                for (DateOnly date = first; date <= last; date = date.AddDays(1))
                {
                    int day = date.DayNumber - weekStart.DayNumber;
                    float startHour = item.IsAllDay
                        ? 9f
                        : date > startDate ? 0f : Math.Clamp(start.Hour + start.Minute / 60f, 0f, 23.75f);
                    float endHour = item.IsAllDay
                        ? 10f
                        : date < endDate ? 24f : Math.Clamp(end.Hour + end.Minute / 60f, startHour + 0.25f, 24f);
                    week.Add(new WeekItem
                    {
                        Event = new CalendarEvent(item.Subject, item.IsAllDay ? "All day" : item.Location?.DisplayName, day, startHour, endHour, tone),
                        Source = source,
                        AllDay = item.IsAllDay,
                    });
                }
            }
        }
    }

    private static string ReadOnlyMessage(CalendarSource source) =>
        source.Event is { Source: "Subscribed" }
            ? "Subscribed calendars are read-only"
            : "Outlook events are read-only";

    private static (DateOnly Start, DateOnly End) TaskDates(TaskItem task, DateOnly due)
    {
        DateOnly start = task.StartsAt is { } starts ? DateOnly.FromDateTime(starts) : due;
        DateOnly end = task.EndsAt is { } ends ? DateOnly.FromDateTime(ends) : start;

        return end < start ? (start, start) : (start, end);
    }

    private static void ApplyScheduleRange(TaskItem task, DateOnly? start, DateOnly? end)
    {
        if (start is null)
        {
            task.Due = null;
            task.StartsAt = null;
            task.EndsAt = null;
            task.AllDay = true;
            RefreshDueLabel(task);
            return;
        }

        DateOnly last = end is { } candidate && candidate >= start.Value ? candidate : start.Value;
        task.Due = start;

        if (task.AllDay)
        {
            task.StartsAt = start.Value.ToDateTime(TimeOnly.MinValue);
            task.EndsAt = last.ToDateTime(TimeOnly.MaxValue);
        }
        else
        {
            TimeOnly startTime = task.StartsAt is { } oldStart ? TimeOnly.FromDateTime(oldStart) : new TimeOnly(9, 0);
            TimeOnly endTime = task.EndsAt is { } oldEnd ? TimeOnly.FromDateTime(oldEnd) : new TimeOnly(10, 0);
            task.StartsAt = start.Value.ToDateTime(startTime);
            task.EndsAt = last.ToDateTime(endTime);
            EnsureEndAfterStart(task);
        }

        RefreshDueLabel(task);
    }

    private static void ApplyAllDay(TaskItem task, bool allDay)
    {
        task.AllDay = allDay;
        if (task.Due is not { } due)
        {
            return;
        }

        (DateOnly startDate, DateOnly endDate) = TaskDates(task, due);
        if (allDay)
        {
            task.StartsAt = startDate.ToDateTime(TimeOnly.MinValue);
            task.EndsAt = endDate.ToDateTime(TimeOnly.MaxValue);
        }
        else
        {
            task.StartsAt = startDate.ToDateTime(new TimeOnly(9, 0));
            task.EndsAt = endDate.ToDateTime(new TimeOnly(10, 0));
            EnsureEndAfterStart(task);
        }

        RefreshDueLabel(task);
    }

    private static void EnsureEndAfterStart(TaskItem task)
    {
        if (task.StartsAt is { } start && task.EndsAt is { } end && end <= start)
        {
            task.EndsAt = start.AddHours(1);
        }
    }

    private static float HourOf(DateTime value) => value.Hour + value.Minute / 60f;

    private void OpenCalendarSource(CalendarSource source)
    {
        if (source.TaskId > 0)
        {
            BeginEditTask(source.TaskId);
            return;
        }
        if (source.Event is not { } item)
        {
            return;
        }

        _selectedEvent = item;
        _eventStartLabel = item.IsAllDay
            ? $"All day · {item.StartUtc:ddd, MMM d}"
            : $"{item.StartUtc.ToLocalTime():ddd, MMM d, HH:mm} – {item.EndUtc.ToLocalTime():HH:mm}";
        _eventEndLabel = item.IsAllDay ? "" : item.EndUtc.ToLocalTime().ToString("ddd, MMM d", CultureInfo.InvariantCulture);
        _eventOpen = true;
    }

    private void BeginNewTask(string columnId, DateOnly? due = null)
    {
        _draft = new TaskItem
        {
            Id = _nextTaskId,
            ColumnId = columnId,
            Due = due,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
        };
        RefreshDueLabel(_draft);
        _taskError = "";
        _taskOpen = true;
    }

    private void BeginEditTask(int id)
    {
        TaskItem? task = FindTask(id);
        if (task is null)
        {
            return;
        }

        _draft = task.Clone();
        _taskError = "";
        _taskOpen = true;
    }

    private void SaveDraftTask()
    {
        if (_draft is null)
        {
            return;
        }

        _draft.Title = _draft.Title.Trim();
        if (_draft.Title.Length == 0)
        {
            _taskError = "A title is required.";
            return;
        }
        if (FindColumn(_draft.ColumnId) is null)
        {
            _draft.ColumnId = FirstColumnId();
        }

        _draft.UpdatedUtc = DateTime.UtcNow;

        if (_draft.StartsAt is { } starts && _draft.EndsAt is { } ends)
        {
            if (ends < starts)
            {
                _draft.EndsAt = starts;
            }

            _draft.Due ??= DateOnly.FromDateTime(starts);
        }
        else
        {
            _draft.StartsAt = null;
            _draft.EndsAt = null;
            _draft.AllDay = true;
        }

        RefreshDueLabel(_draft);
        int index = TaskIndex(_draft.Id);
        if (index >= 0)
        {
            _data.Tasks[index] = _draft;
        }
        else
        {
            _data.Tasks.Add(_draft);
            _nextTaskId = Math.Max(_nextTaskId, _draft.Id + 1);
        }
        _taskOpen = false;
        _draft = null;
        _saveStatus = "Unsaved changes";
        _saveTone = Tone.Warning;
        _calendarContentDirty = true;
        MarkDirty();
    }

    private void BeginDeleteTask(int id)
    {
        TaskItem? task = FindTask(id);
        if (task is null)
        {
            return;
        }

        _pendingDeleteTaskId = id;
        _taskOpen = false;
        _draft = null;
        _confirmAction = ConfirmAction.DeleteTask;
        _confirmTitle = "Delete task?";
        _confirmMessage = $"“{task.Title}” will be removed from the board.";
        _confirmOpen = true;
    }

    private void DeleteTask(int id)
    {
        TaskItem? task = FindTask(id);
        if (task is null)
        {
            return;
        }

        if (task.OutlookEventId.Length > 0 && !_data.PendingEventDeletes.Exists(p => p.EventId == task.OutlookEventId))
        {
            _data.PendingEventDeletes.Add(new PendingEventDelete(task.OutlookEventId, task.OutlookCalendarId));
        }

        _data.Tasks.RemoveAll(t => t.Id == id);
        _calendarContentDirty = true;
        MarkDirty();
    }

    private void MoveTask(KanbanMove move)
    {
        TaskItem? task = FindTask(move.Card);
        if (task is null || move.FromColumn < 0 || move.FromColumn >= _data.Columns.Count || move.ToColumn < 0 || move.ToColumn >= _data.Columns.Count)
        {
            return;
        }

        string targetColumn = _data.Columns[move.ToColumn].Id;
        List<TaskItem> visible = VisibleTasks(targetColumn);
        visible.RemoveAll(t => t.Id == task.Id);
        _data.Tasks.RemoveAll(t => t.Id == task.Id);
        int insertAt = _data.Tasks.Count;
        if (move.ToIndex >= 0 && move.ToIndex < visible.Count)
        {
            int anchor = TaskIndex(visible[move.ToIndex].Id);
            if (anchor >= 0)
            {
                insertAt = anchor;
            }
        }
        else if (visible.Count > 0)
        {
            int last = TaskIndex(visible[^1].Id);
            if (last >= 0)
            {
                insertAt = last + 1;
            }
        }
        else
        {
            int targetOrder = _data.Columns.FindIndex(c => c.Id == targetColumn);
            for (int i = 0; i < _data.Tasks.Count; i++)
            {
                int order = _data.Columns.FindIndex(c => c.Id == _data.Tasks[i].ColumnId);
                if (order > targetOrder)
                { insertAt = i; break; }
            }
        }
        task.ColumnId = targetColumn;
        task.UpdatedUtc = DateTime.UtcNow;
        _data.Tasks.Insert(Math.Clamp(insertAt, 0, _data.Tasks.Count), task);
        MarkDirty();
    }

    private void PickReference(Ui ui, bool folder, string? columnId = null)
    {
        if (ui.Window is not { } window)
        {
            _syncStatus = "Run the desktop window to browse, or drop a file here.";
            return;
        }
        FilePickResult pick = window.PickFile(new FileDialogOpts
        {
            Kind = folder ? FileDialogKind.Folder : FileDialogKind.Open,
            Title = folder ? "Choose a folder" : "Choose a file",
            FilterName = folder ? null : "All files",
            Filter = null,
        });
        if (pick.Error is not null)
        { _syncStatus = pick.Error; return; }
        if (!pick.Picked)
        {
            return;
        }

        if (_draft is not null && _taskOpen)
        {
            AddReference(_draft, pick.Path);
        }
        else if (columnId is not null)
        {
            AddDroppedTask(pick.Path, columnId);
            MarkDirty();
        }
    }

    private void AddReference(TaskItem task, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        string full = Path.GetFullPath(path.Trim().Trim('"'));
        bool isFolder = Directory.Exists(full);
        if (!isFolder && !File.Exists(full))
        {
            return;
        }

        string name = isFolder ? Path.GetFileName(Path.TrimEndingDirectorySeparator(full)) : Path.GetFileName(full);
        if (name.Length == 0)
        {
            name = full;
        }

        for (int i = 0; i < task.References.Count; i++)
        {
            if (string.Equals(ResolveReferencePath(task.References[i].Path), full, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                return;
            }
        }

        task.References.Add(new TaskReference
        {
            Name = name,
            Path = StoreReferencePath(full),
            IsFolder = isFolder,
        });
    }

    private void CollectDropzoneFiles(Ui ui, int count, string columnId)
    {
        _pendingDrops ??= [];
        _pendingDropColumnId = columnId;
        for (int i = 0; i < count; i++)
        {
            if (ui.DroppedFile(i) is { } path)
            {
                _pendingDrops.Add(path);
            }
        }
    }

    private void CollectDroppedFiles(Ui ui)
    {
        int count = ui.DroppedFileCount;
        if (count <= 0)
        {
            return;
        }

        _pendingDrops ??= [];
        _pendingDropColumnId = FirstColumnId();
        for (int i = 0; i < count; i++)
        {
            if (ui.DroppedFile(i) is { } path)
            {
                _pendingDrops.Add(path);
            }
        }
    }

    private void ProcessPendingDrops()
    {
        if (_pendingDrops is not { Count: > 0 } drops)
        {
            return;
        }

        string columnId = _pendingDropColumnId ?? FirstColumnId();
        for (int i = 0; i < drops.Count; i++)
        {
            AddDroppedTask(drops[i], columnId);
        }

        int count = drops.Count;
        _pendingDrops.Clear();
        _pendingDropColumnId = null;
        MarkDirty();
        _saveStatus = $"Added {count} task(s)";
    }

    private void AddDroppedTask(string path, string columnId)
    {
        string full = Path.GetFullPath(path.Trim().Trim('"'));
        bool folder = Directory.Exists(full);
        if (!folder && !File.Exists(full))
        {
            return;
        }

        TaskItem task = new()
        {
            Id = _nextTaskId++,
            Title = folder ? Path.GetFileName(Path.TrimEndingDirectorySeparator(full)) : Path.GetFileName(full),
            ColumnId = FindColumn(columnId)?.Id ?? FirstColumnId(),
            References = [],
        };
        if (task.Title.Length == 0)
        {
            task.Title = full;
        }

        AddReference(task, full);
        _data.Tasks.Add(task);
    }

    private void ProcessPendingCardActions()
    {
        if (_pendingNewColumnId is { } columnId)
        {
            _pendingNewColumnId = null;
            BeginNewTask(columnId);
        }
        if (_pendingEditTaskId > 0)
        {
            int id = _pendingEditTaskId;
            _pendingEditTaskId = 0;
            BeginEditTask(id);
        }
    }

    private void OpenSettings(int tab = -1)
    {
        if (tab >= 0)
        {
            _local.SettingsTab = tab;
        }

        _settingsOpen = true;
    }

    private void BeginReload()
    {
        _settingsOpen = false;
        _confirmAction = ConfirmAction.ReloadData;
        _confirmTitle = "Reload board file?";
        _confirmMessage = _dirty ? "Unsaved changes will be discarded." : "The board will be read from disk again.";
        _confirmOpen = true;
    }

    private void ReloadData()
    {
        _save.Cancel();
        string path = _dataPath;
        _dataSwitch.Run(ct => Task.FromResult(ReadData(path)));
    }

    /// <summary>
    /// Picks the board file: an existing one to switch to, or a name the board is created in on its
    /// first save. One picker because both questions are the same one — an <c>Open</c> dialog cannot
    /// name a new file, and a <c>Save</c> dialog asks to replace a board it would then read.
    /// </summary>
    private void PickDataFile(Ui ui)
    {
        if (ui.Window is not { } window)
        {
            ui.Toast("No desktop window", new ToastOpts
            {
                Description = "Run the desktop app to choose a board file.",
                Tone = Tone.Info,
            });
            return;
        }

        FilePickResult pick = window.PickFile(new FileDialogOpts
        {
            Kind = FileDialogKind.OpenOrCreate,
            Title = "Board JSON",
            FilterName = "Kanban board",
            Filter = "json",
            DefaultName = "kanban.json",
        });

        if (!pick.Picked || string.IsNullOrWhiteSpace(pick.Path))
        {
            return;
        }

        string path = Path.GetFullPath(pick.Path);

        // A name typed without an extension is a board all the same. OpenOrCreate never asks to
        // replace an existing file, so appending the extension cannot clobber something else.
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            path += ".json";
        }

        if (string.Equals(path, _dataPath, StringComparison.OrdinalIgnoreCase))
        {
            ui.Toast("Already open", new ToastOpts
            {
                Description = "This is the board you are editing.",
                Tone = Tone.Info,
            });
            return;
        }

        _save.Cancel();
        string oldPath = _dataPath;
        string? oldJson = _loadError is null ? JsonSerializer.Serialize(_data, KanbanJsonContext.Default.KanbanData) : null;
        _dataSwitch.Run(ct => SwitchDataAsync(oldPath, oldJson, path, ct));
    }

    private async Task<DataSwitchResult> SwitchDataAsync(string oldPath, string? oldJson, string newPath, CancellationToken ct)
    {
        await _persistGate.WaitAsync(ct);
        try
        {
            if (oldJson is not null)
            {
                BoardStore.Write(oldPath, oldJson);
            }

            ct.ThrowIfCancellationRequested();
            return ReadData(newPath);
        }
        finally
        {
            _persistGate.Release();
        }
    }

    private static DataSwitchResult ReadData(string path)
    {
        (KanbanData data, string? error) = BoardStore.TryLoad(path);
        return new DataSwitchResult(path, data, error);
    }

    private void ApplyDataSwitch(DataSwitchResult result)
    {
        _dataPath = result.Path;
        _local.DataPath = result.Path;
        _gitRoot = FindGitRoot(Path.GetDirectoryName(_dataPath)!);
        ApplyLoadedData(result.Data, result.Error, true);

        if (_local.AutoStart)
        {
            // The startup entry names the board file, so it follows a switch.
            ApplyAutoStart();
        }
    }

    private void LoadData(string path, bool report)
    {
        DataSwitchResult result = ReadData(path);
        ApplyLoadedData(result.Data, result.Error, report);
    }

    private void ApplyLoadedData(KanbanData data, string? error, bool report)
    {
        _data = data;
        _loadError = error;
        _data.Tasks ??= [];
        _nextTaskId = 1;
        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            if (_data.Tasks[i] is { } task)
            {
                _nextTaskId = Math.Max(_nextTaskId, task.Id + 1);
            }
        }

        NormalizeData();
        RebuildColumnNames();
        _dirty = false;
        _gitRetryPending = false;
        _dataVersion++;
        _calendarCacheDirty = true;
        _saveStatus = error is null ? (File.Exists(_dataPath) ? "Loaded" : "Ready") : "Load failed";
        _saveTone = error is null ? Tone.Success : Tone.Danger;
        _syncStatus = error ?? "";
        if (report)
        {
            QueueLocalSave();
        }
    }

    private void NormalizeData()
    {
        _data.Title ??= "Kanban";
        _data.Columns ??= [];
        _data.Tasks ??= [];
        _data.Columns.RemoveAll(c => c is null);
        _data.Tasks.RemoveAll(t => t is null);
        if (_data.Columns.Count == 0)
        {
            _data.Columns = KanbanData.CreateDefault().Columns;
        }

        HashSet<string> ids = new(StringComparer.Ordinal);
        for (int i = 0; i < _data.Columns.Count; i++)
        {
            BoardColumn column = _data.Columns[i];
            if (string.IsNullOrWhiteSpace(column.Id) || !ids.Add(column.Id))
            {
                column.Id = Guid.NewGuid().ToString("N");
            }

            if (string.IsNullOrWhiteSpace(column.Name))
            {
                column.Name = $"Stage {i + 1}";
            }

            column.Limit = Math.Clamp(column.Limit, 0, 99);
            column.Tone = (int)column.Tone is >= 0 and <= 8 ? column.Tone : Tone.Neutral;
        }
        HashSet<int> taskIds = new();
        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            TaskItem task = _data.Tasks[i];
            if (task.Id <= 0 || !taskIds.Add(task.Id))
            {
                task.Id = _nextTaskId++;
            }

            if (FindColumn(task.ColumnId) is null)
            {
                task.ColumnId = _data.Columns[0].Id;
            }

            task.Title ??= "";
            task.Notes ??= "";
            task.Priority = (int)task.Priority is >= 0 and <= 2 ? task.Priority : Priority.Normal;
            task.References ??= [];
            task.References.RemoveAll(r => r is null);
            for (int r = 0; r < task.References.Count; r++)
            {
                task.References[r].Name ??= "";
                task.References[r].Path ??= "";
            }
            task.OutlookEventId ??= "";
            task.OutlookCalendarId ??= "";
            task.CalendarFingerprint ??= "";

            if (task.StartsAt is { } starts && task.EndsAt is { } ends)
            {
                if (ends < starts)
                {
                    task.EndsAt = starts;
                }

                task.Due ??= DateOnly.FromDateTime(starts);
            }
            else
            {
                task.StartsAt = null;
                task.EndsAt = null;
                task.AllDay = true;
            }

            RefreshDueLabel(task);
        }
        _data.PendingEventDeletes ??= [];
        for (int i = _data.PendingEventDeletes.Count - 1; i >= 0; i--)
        {
            PendingEventDelete pending = _data.PendingEventDeletes[i];
            if (string.IsNullOrEmpty(pending.EventId))
            {
                _data.PendingEventDeletes.RemoveAt(i);
            }
            else
            {
                _data.PendingEventDeletes[i] = new PendingEventDelete(pending.EventId, pending.CalendarId ?? "");
            }
        }
        _data.Settings ??= new AppSettings();
        _data.Settings.Shortcuts ??= new ShortcutSettings();
        _data.Settings.Calendar ??= new CalendarSettings();
        _data.Settings.Calendar.ClientId ??= CalendarSettings.DefaultClientId;
        _data.Settings.Calendar.Tenant ??= CalendarSettings.DefaultTenant;
        _data.Settings.Calendar.DaysBefore = Math.Clamp(_data.Settings.Calendar.DaysBefore, 0, 365);
        _data.Settings.Calendar.DaysAfter = Math.Clamp(_data.Settings.Calendar.DaysAfter, 1, 730);
        _data.Settings.Accent = (int)_data.Settings.Accent is >= 0 and < 8 ? _data.Settings.Accent : Accent.Violet;
        _data.Settings.Radius = Math.Clamp(_data.Settings.Radius, 0, 16);
        _data.Settings.Shortcuts.NewTask ??= new ShortcutBinding { Mods = (int)KeyMods.Primary, Key = Key.N };
        _data.Settings.Shortcuts.Search ??= new ShortcutBinding { Mods = (int)KeyMods.Primary, Key = Key.F };
        _data.Settings.Shortcuts.Board ??= new ShortcutBinding { Mods = (int)KeyMods.Primary, Key = Key.D1 };
        _data.Settings.Shortcuts.Month ??= new ShortcutBinding { Mods = (int)KeyMods.Primary, Key = Key.D2 };
        _data.Settings.Shortcuts.Week ??= new ShortcutBinding { Mods = (int)KeyMods.Primary, Key = Key.D3 };
        _data.Settings.Shortcuts.Settings ??= new ShortcutBinding { Mods = (int)KeyMods.Primary, Key = Key.Comma };
        _data.Settings.Shortcuts.Save ??= new ShortcutBinding { Mods = (int)KeyMods.Primary, Key = Key.S };
        _data.Settings.Shortcuts.SyncCalendar ??= new ShortcutBinding { Mods = (int)(KeyMods.Primary | Mods.Shift), Key = Key.C };
        NormalizeShortcut(_data.Settings.Shortcuts.NewTask);
        NormalizeShortcut(_data.Settings.Shortcuts.Search);
        NormalizeShortcut(_data.Settings.Shortcuts.Board);
        NormalizeShortcut(_data.Settings.Shortcuts.Month);
        NormalizeShortcut(_data.Settings.Shortcuts.Week);
        NormalizeShortcut(_data.Settings.Shortcuts.Settings);
        NormalizeShortcut(_data.Settings.Shortcuts.Save);
        NormalizeShortcut(_data.Settings.Shortcuts.SyncCalendar);
        _calendarContentDirty = true;
    }

    private static void NormalizeShortcut(ShortcutBinding binding)
    {
        binding.Mods &= 15;
        if ((int)binding.Key is < 0 or >= 68)
        {
            binding.Key = Key.None;
        }
    }

    private static void RefreshDueLabel(TaskItem task)
    {
        if (task.Due is not { } due)
        {
            task.DueLabel = "";
            return;
        }

        if (!task.AllDay && task.StartsAt is { } start)
        {
            task.DueLabel = string.Create(CultureInfo.InvariantCulture, $"{due:MMM d} · {start:HH:mm}");
            return;
        }

        if (task.StartsAt is { } starts && task.EndsAt is { } ends)
        {
            DateOnly first = DateOnly.FromDateTime(starts);
            DateOnly last = DateOnly.FromDateTime(ends);

            if (last > first)
            {
                task.DueLabel = string.Create(CultureInfo.InvariantCulture, $"{first:MMM d} – {last:MMM d}");
                return;
            }
        }

        task.DueLabel = due.ToString("MMM d", CultureInfo.InvariantCulture);
    }


    // ---- 7. Persistence --------------------------------------------------

    private void MarkDirty()
    {
        _dirty = true;
        _dataVersion++;
        _calendarCacheDirty = true;
        _saveStatus = "Unsaved changes";
        _saveTone = Tone.Warning;
        if (_data.Settings.AutoSave)
        {
            QueueSave();
        }
    }

    /// <summary>The board's own place in the calendar is a local preference, saved with the rest.</summary>
    private void RememberCalendar()
    {
        _local.MonthYear = _month.Year;
        _local.Month = _month.Month;
        _local.Day = _selectedDay.Day;
        _local.SavedToday = DateOnly.FromDateTime(DateTime.Today);
    }

    private void QueueLocalSave()
    {
        RememberCalendar();
        string json = JsonSerializer.Serialize(_local, KanbanJsonContext.Default.LocalSettings);
        string path = Path.Combine(_localFolder, "local.json");
        _localSave.Restart(ct => PersistLocalAsync(path, json, ct));
    }

    private async Task PersistLocalAsync(string path, string json, CancellationToken ct)
    {
        await _persistGate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            BoardStore.Write(path, json);
        }
        finally
        {
            _persistGate.Release();
        }
    }

    private void MaybeSave()
    {
        if (_dirty && _data.Settings.AutoSave && !_save.IsRunning)
        {
            QueueSave();
        }
    }

    private void SaveNow() => QueueSave();

    private void QueueSave()
    {
        if (_loadError is not null)
        {
            _saveStatus = "Load failed · choose Reload or another JSON file";
            _saveTone = Tone.Danger;
            return;
        }
        string json = JsonSerializer.Serialize(_data, KanbanJsonContext.Default.KanbanData);
        long version = _dataVersion;
        string path = _dataPath;
        bool git = _data.Settings.GitAutoSync && !_gitDisabled;
        _lastSaveError = null;
        _save.Restart(ct => PersistAsync(json, path, version, git, ct));
    }

    private async Task<PersistResult> PersistAsync(string json, string path, long version, bool git, CancellationToken ct)
    {
        await _persistGate.WaitAsync(ct);
        try
        {
            await Task.Delay(650, ct);
            ct.ThrowIfCancellationRequested();
            BoardStore.Write(path, json);
            if (!git || _gitRoot is null || !Path.GetFullPath(path).StartsWith(_gitRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                return new PersistResult(version, "Saved locally");
            }

            ct.ThrowIfCancellationRequested();
            GitResult result = await Git.SyncAsync(_gitRoot, path, ct);
            return result.Error is null
                ? new PersistResult(version, result.Message)
                : new PersistResult(version, "Saved locally · Git needs attention", result.Error);
        }
        finally
        {
            _persistGate.Release();
        }
    }

    private void ApplyPersist(PersistResult result)
    {
        _saveStatus = result.Message;
        _saveTone = result.Tone;
        _gitRetryPending = result.Error is not null;
        if (result.Error is not null)
        {
            _syncStatus = result.Error;
        }

        if (result.Version == _dataVersion)
        {
            _dirty = false;
        }
    }

    private void RebuildColumnNames()
    {
        _columnNames = new string[_data.Columns.Count];
        for (int i = 0; i < _data.Columns.Count; i++)
        {
            _columnNames[i] = _data.Columns[i].Name;
        }
    }

    private List<TaskItem> VisibleTasks(string columnId)
    {
        List<TaskItem> list = new();
        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            TaskItem task = _data.Tasks[i];
            if (task.ColumnId != columnId || !MatchesSearch(task))
            {
                continue;
            }

            list.Add(task);
        }
        return list;
    }

    private bool MatchesSearch(TaskItem task)
    {
        if (_search.Length == 0)
        {
            return true;
        }

        if (task.Title.Contains(_search, StringComparison.OrdinalIgnoreCase) || task.Notes.Contains(_search, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        for (int i = 0; i < task.References.Count; i++)
        {
            if (task.References[i].Name.Contains(_search, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private int CountVisibleTasks(string columnId)
    {
        int count = 0;
        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            if (_data.Tasks[i].ColumnId == columnId && MatchesSearch(_data.Tasks[i]))
            {
                count++;
            }
        }

        return count;
    }

    private int CountTasksInColumn(string columnId)
    {
        int count = 0;
        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            if (_data.Tasks[i].ColumnId == columnId)
            {
                count++;
            }
        }

        return count;
    }

    private BoardColumn? FindColumn(string id)
    {
        for (int i = 0; i < _data.Columns.Count; i++)
        {
            if (_data.Columns[i].Id == id)
            {
                return _data.Columns[i];
            }
        }

        return null;
    }

    private TaskItem? FindTask(int id)
    {
        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            if (_data.Tasks[i].Id == id)
            {
                return _data.Tasks[i];
            }
        }

        return null;
    }

    private int TaskIndex(int id)
    {
        for (int i = 0; i < _data.Tasks.Count; i++)
        {
            if (_data.Tasks[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private bool ContainsTask(int id) => TaskIndex(id) >= 0;
    private string FirstColumnId() => _data.Columns.Count > 0 ? _data.Columns[0].Id : "";

    private string FirstDoneColumnId()
    {
        for (int i = 0; i < _data.Columns.Count; i++)
        {
            if (_data.Columns[i].IsDone)
            {
                return _data.Columns[i].Id;
            }
        }

        return _data.Columns.Count > 0 ? _data.Columns[^1].Id : FirstColumnId();
    }

    private int ColumnIndex(string id)
    {
        for (int i = 0; i < _data.Columns.Count; i++)
        {
            if (_data.Columns[i].Id == id)
            {
                return i;
            }
        }

        return 0;
    }

    private int CalendarIndex(string id)
    {
        for (int i = 0; i < _calendars.Count; i++)
        {
            if (_calendars[i].Id == id)
            {
                return i;
            }
        }

        return 0;
    }

    private static int ToneIndex(Tone tone)
    {
        for (int i = 0; i < ToneValues.Length; i++)
        {
            if (ToneValues[i] == tone)
            {
                return i;
            }
        }

        return 0;
    }

    private void SetView(ViewMode view)
    {
        if (_local.View == view)
        {
            return;
        }

        _local.View = view;
        if (view == ViewMode.Week)
        {
            _weekStart = WeekStart(_selectedDay);
        }

        _calendarCacheDirty = true;
    }

    private void MoveWeek(int days)
    {
        _weekStart = _weekStart.AddDays(days);
        _selectedDay = _weekStart;
        _month = new Date(_selectedDay.Year, _selectedDay.Month, 1);
        _calendarCacheDirty = true;
    }

    private void MoveMonth(int delta)
    {
        int index = _month.Year * 12 + (_month.Month - 1) + delta;
        int year = Math.Clamp(index / 12, 1, 9999);
        int month = index % 12 + 1;
        _month = new Date(year, month, 1);

        int day = Math.Min(_selectedDay.Day, DateTime.DaysInMonth(year, month));
        _selectedDay = new Date(year, month, day);
        _weekStart = WeekStart(_selectedDay);
        _calendarCacheDirty = true;
    }

    private void GoToday()
    {
        Date today = ToDate(DateOnly.FromDateTime(DateTime.Today));
        _today = ToDateOnly(today);
        _selectedDay = today;
        _month = new Date(today.Year, today.Month, 1);
        _weekStart = WeekStart(today);
        _calendarCacheDirty = true;
    }

    /// <summary>
    /// Keeps the visible month and week on today across midnight. A view the user
    /// navigated away from is left alone; the board always follows the real date so
    /// opening a calendar after a rollover starts on today.
    /// </summary>
    private void RefreshToday(Ui ui)
    {
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        if (today != _today)
        {
            bool wasCurrentMonth = _month.Year == _today.Year && _month.Month == _today.Month;
            bool wasCurrentWeek = _weekStart.DayNumber == WeekStart(ToDate(_today)).DayNumber;
            _today = today;

            if (_local.View == ViewMode.Board
                || (_local.View == ViewMode.Month && wasCurrentMonth)
                || (_local.View == ViewMode.Week && wasCurrentWeek))
            {
                GoToday();
            }
        }

        double untilMidnight = (DateTime.Today.AddDays(1) - DateTime.Now).TotalSeconds;
        ui.RequestWakeup((float)Math.Clamp(untilMidnight, 1d, 86400d));
    }

    private string StoreReferencePath(string fullPath)
    {
        string root = _gitRoot ?? Path.GetDirectoryName(_dataPath)!;
        string relative = Path.GetRelativePath(root, fullPath);
        if (relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative))
        {
            return relative.Replace('\\', '/');
        }

        return fullPath;
    }

    private string ResolveReferencePath(string stored)
    {
        if (Path.IsPathRooted(stored))
        {
            return stored;
        }

        try
        {
            return Path.GetFullPath(Path.Combine(_gitRoot ?? Path.GetDirectoryName(_dataPath)!, stored.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return stored;
        }
    }

    private static void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
        }
    }

    private static Date WeekStart(Date value)
    {
        DateOnly date = ToDateOnly(value);
        int offset = ((int)date.DayOfWeek + 6) % 7;
        return ToDate(date.AddDays(-offset));
    }

    private static Date ToDate(DateOnly value) => new(value.Year, value.Month, value.Day);
    private static DateOnly ToDateOnly(Date value) => new(value.Year, value.Month, value.Day);
    private static int ThemeModeIndex(AppSettings settings) => settings.ThemeMode switch { "Light" => 0, "System" => 2, _ => 1 };

    private readonly List<GraphEvent> _graphEvents = [];
    private readonly List<GraphEvent> _icsEvents = [];
    private readonly List<GraphCalendar> _calendars = [];

    // ---- 8. Window placement and startup ---------------------------------

    private void ApplyDesktopPin(nint handle)
    {
        if (_local.StayOnDesktop && handle != 0)
        {
            DesktopPin.Start(handle);
        }
        else
        {
            DesktopPin.Stop();
        }
    }

    private void ApplyAutoStart()
    {
        _autoStartNote = "";

        if (!OperatingSystem.IsWindows())
        {
            _local.AutoStart = false;
            return;
        }

        try
        {
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                writable: true);

            if (run is null)
            {
                _local.AutoStart = false;
                _autoStartNote = "Could not open the Windows startup key.";
                return;
            }

            if (!_local.AutoStart)
            {
                run.DeleteValue("CuiKanban", throwOnMissingValue: false);
                return;
            }

            string? command = AutoStartCommand();
            if (command is null)
            {
                run.DeleteValue("CuiKanban", throwOnMissingValue: false);
                _local.AutoStart = false;
                _autoStartNote = "Publish the app first: a dotnet run path will not survive a restart.";
                return;
            }

            run.SetValue("CuiKanban", command, RegistryValueKind.String);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            _local.AutoStart = false;
            _autoStartNote = "Could not change Windows startup: " + error.Message;
        }
    }

    private string? AutoStartCommand()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)
            || string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return $"\"{exe}\" --data \"{_dataPath}\"";
    }

    public void Shutdown()
    {
        DesktopPin.Stop();
        _save.Cancel();
        _dataSwitch.Cancel();
        _localSave.Cancel();
        _sync.Cancel();
        _ics.Cancel();
        _auth.Cancel();
        try
        {
            RememberCalendar();
            PersistLocalAsync(Path.Combine(_localFolder, "local.json"), JsonSerializer.Serialize(_local, KanbanJsonContext.Default.LocalSettings), CancellationToken.None).GetAwaiter().GetResult();
            if (_loadError is null && (_dirty || _gitRetryPending || !File.Exists(_dataPath)))
            {
                string json = JsonSerializer.Serialize(_data, KanbanJsonContext.Default.KanbanData);
                PersistAsync(json, _dataPath, _dataVersion, (_dirty || _gitRetryPending) && _data.Settings.GitAutoSync && !_gitDisabled, CancellationToken.None).GetAwaiter().GetResult();
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Could not save board: {error.Message}");
        }
        _save.Dispose();
        _dataSwitch.Dispose();
        _localSave.Dispose();
        _sync.Dispose();
        _ics.Dispose();
        _icsClient.Dispose();
        _auth.Dispose();
        _graph.Dispose();
        _persistGate.Dispose();
    }

    private static string? FindGitRoot(string? start)
    {
        if (string.IsNullOrEmpty(start))
        {
            return null;
        }

        DirectoryInfo? dir = new(Path.GetFullPath(start));
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }
        return null;
    }
}

internal static class BoardStore
{
    public static (KanbanData Data, string? Error) TryLoad(string path)
    {
        if (!File.Exists(path))
        {
            return (KanbanData.CreateDefault(), null);
        }

        try
        {
            string json = File.ReadAllText(path);
            return (JsonSerializer.Deserialize(json, KanbanJsonContext.Default.KanbanData) ?? KanbanData.CreateDefault(), null);
        }
        catch (Exception error)
        {
            return (KanbanData.CreateDefault(), $"Could not read {path}: {error.Message}");
        }
    }

    public static void Write(string path, string json)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, true);
    }
}

internal static class LocalStore
{
    public static LocalSettings Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize(File.ReadAllText(path), KanbanJsonContext.Default.LocalSettings) ?? new LocalSettings()
                : new LocalSettings();
        }
        catch
        {
            return new LocalSettings();
        }
    }

}

internal sealed class DeviceCodeResponse
{
    public string DeviceCode { get; set; } = "";
    public string UserCode { get; set; } = "";
    public string VerificationUri { get; set; } = "";
    public int ExpiresIn { get; set; }
    public int Interval { get; set; } = 5;
    public string Message { get; set; } = "";
}

internal sealed class TokenResponse
{
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public int ExpiresIn { get; set; }
    public string TokenType { get; set; } = "";
    public string Scope { get; set; } = "";
    public string Error { get; set; } = "";
    public string ErrorDescription { get; set; } = "";
}

internal sealed class TokenCache
{
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTime ExpiresUtc { get; set; }
    public string ClientId { get; set; } = "";
    public string Tenant { get; set; } = "";
    public string Account { get; set; } = "";
}

internal sealed class GraphUser
{
    public string DisplayName { get; set; } = "";
    public string Mail { get; set; } = "";
    public string UserPrincipalName { get; set; } = "";
}

internal sealed class GraphCalendar
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsDefaultCalendar { get; set; }
    public bool CanEdit { get; set; }
}

internal sealed class GraphCalendarList
{
    public List<GraphCalendar> Value { get; set; } = [];
}

internal sealed class GraphDateTime
{
    public string DateTime { get; set; } = "";
    public string TimeZone { get; set; } = "UTC";
}

internal sealed class GraphLocation
{
    public string DisplayName { get; set; } = "";
}

internal sealed class GraphBody
{
    public string ContentType { get; set; } = "text";
    public string Content { get; set; } = "";
}

internal sealed class GraphEvent
{
    public string Id { get; set; } = "";
    public string Subject { get; set; } = "";
    public GraphDateTime? Start { get; set; }
    public GraphDateTime? End { get; set; }
    public bool IsAllDay { get; set; }
    public GraphLocation? Location { get; set; }
    public string BodyPreview { get; set; } = "";
    public string WebLink { get; set; } = "";
    public string ShowAs { get; set; } = "busy";
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }

    [JsonIgnore]
    public string Source { get; set; } = "Outlook";
}

internal sealed class GraphEventList
{
    public List<GraphEvent> Value { get; set; } = [];
    [JsonPropertyName("@odata.nextLink")]
    public string? NextLink { get; set; }
}

internal sealed class GraphError
{
    public GraphErrorDetail? Error { get; set; }
}

internal sealed class GraphErrorDetail
{
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
}

internal sealed class GraphEventWrite
{
    public string Subject { get; set; } = "";
    public GraphBody? Body { get; set; }
    public GraphDateTime? Start { get; set; }
    public GraphDateTime? End { get; set; }
    public bool IsAllDay { get; set; }
    public List<string>? Categories { get; set; }
}

internal sealed class GraphClient : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private const string GraphRoot = "https://graph.microsoft.com/v1.0";
    private const string Scopes = "https://graph.microsoft.com/User.Read https://graph.microsoft.com/Calendars.ReadWrite offline_access";
    private readonly TokenStore _store;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private TokenCache? _tokens;
    private int _sessionGeneration;

    public GraphClient(TokenStore store)
    {
        _store = store;
        _tokens = _store.Load();
        if (_tokens is not null)
        {
            _tokens.AccessToken ??= "";
            _tokens.RefreshToken ??= "";
            _tokens.ClientId ??= "";
            _tokens.Tenant ??= "";
            _tokens.Account ??= "";
        }
    }

    public bool HasTokens => _tokens is not null && (_tokens.RefreshToken.Length > 0 || _tokens.AccessToken.Length > 0);
    public string Account => _tokens?.Account is { Length: > 0 } ? _tokens.Account : "Microsoft account";

    public void SetAccount(string account)
    {
        _tokens?.Account = account;
    }

    public async Task<AuthProgress> SignInAsync(string clientId, string tenant, Action<AuthProgress> publish, CancellationToken ct)
    {
        int generation = Interlocked.Increment(ref _sessionGeneration);
        string authority = $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenant)}/oauth2/v2.0";
        DeviceCodeResponse code = await PostJsonAsync(authority + "/devicecode", Form(clientId, Scopes), KanbanJsonContext.Default.DeviceCodeResponse, ct);
        code.UserCode ??= "";
        code.VerificationUri ??= "";
        code.Message ??= "";
        publish(new AuthProgress("waiting", code.UserCode, code.VerificationUri, code.Message));
        int interval = Math.Max(5, code.Interval);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, code.ExpiresIn));
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), ct);
            (HttpStatusCode status, string body) = await PostRawAsync(authority + "/token", new[]
            {
                new KeyValuePair<string, string>("grant_type", "urn:ietf:params:oauth:grant-type:device_code"),
                new KeyValuePair<string, string>("client_id", clientId),
                new KeyValuePair<string, string>("device_code", code.DeviceCode),
            }, ct);
            TokenResponse token = JsonSerializer.Deserialize(body, KanbanJsonContext.Default.TokenResponse) ?? new TokenResponse();
            token.AccessToken ??= "";
            token.RefreshToken ??= "";
            token.Error ??= "";
            token.ErrorDescription ??= "";
            if (status == HttpStatusCode.OK)
            {
                string account = "Microsoft account";
                try
                {
                    GraphUser user = await GetJsonAsync($"{GraphRoot}/me?$select=displayName,mail,userPrincipalName", token.AccessToken, KanbanJsonContext.Default.GraphUser, ct);
                    account = user.DisplayName ?? "";
                    if (account.Length == 0)
                    {
                        account = user.Mail ?? "";
                    }

                    if (account.Length == 0)
                    {
                        account = user.UserPrincipalName ?? "";
                    }

                    if (account.Length == 0)
                    {
                        account = "Microsoft account";
                    }
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"Profile lookup failed: {error.Message}");
                }
                ct.ThrowIfCancellationRequested();
                if (generation != Volatile.Read(ref _sessionGeneration))
                {
                    throw new OperationCanceledException(ct);
                }

                _tokens = new TokenCache
                {
                    AccessToken = token.AccessToken ?? "",
                    RefreshToken = token.RefreshToken ?? "",
                    ExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn - 60)),
                    ClientId = clientId,
                    Tenant = tenant,
                    Account = account,
                };
                _store.Save(_tokens);
                publish(new AuthProgress("signed-in", Message: "Signed in", Account: account));
                return new AuthProgress("signed-in", Account: account);
            }
            if (token.Error == "authorization_pending")
            {
                continue;
            }

            if (token.Error == "slow_down")
            { interval += 5; continue; }
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(token.ErrorDescription) ? token.Error : token.ErrorDescription);
        }
        throw new TimeoutException("The Microsoft sign-in code expired. Please try again.");
    }

    public async Task<CalendarSyncResult> SyncAsync(CalendarSyncRequest request, CancellationToken ct)
    {
        string token = await GetAccessTokenAsync(request.Settings, ct);
        List<GraphCalendar> calendars = (await GetJsonAsync($"{GraphRoot}/me/calendars?$select=id,name,isDefaultCalendar,canEdit", token, KanbanJsonContext.Default.GraphCalendarList, ct)).Value ?? [];
        for (int i = 0; i < calendars.Count; i++)
        {
            calendars[i].Id ??= "";
            calendars[i].Name ??= "Calendar";
        }
        if (calendars.Count == 0)
        {
            throw new InvalidOperationException("No Microsoft calendars were found for this account.");
        }

        GraphCalendar? selected = null;
        for (int i = 0; i < calendars.Count; i++)
        {
            if (calendars[i].Id == request.CalendarId)
            { selected = calendars[i]; break; }
        }
        selected ??= calendars.Find(c => c.IsDefaultCalendar) ?? calendars[0];

        DateTimeOffset from = request.From.ToDateTime(TimeOnly.MinValue).ToUniversalTime();
        DateTimeOffset to = request.To.AddDays(1).ToDateTime(TimeOnly.MinValue).ToUniversalTime();
        string calendarPath = $"{GraphRoot}/me/calendars/{Uri.EscapeDataString(selected.Id)}/calendarView";
        string url = $"{calendarPath}?startDateTime={Uri.EscapeDataString(from.ToString("O"))}&endDateTime={Uri.EscapeDataString(to.ToString("O"))}&$select=id,subject,start,end,isAllDay,location,bodyPreview,webLink,showAs&$orderby=start/dateTime&$top=1000";
        List<GraphEvent> events = new();
        List<string> warnings = new();
        int pages = 0;
        while (!string.IsNullOrEmpty(url) && pages++ < 20)
        {
            GraphEventList page = await GetJsonAsync(url, token, KanbanJsonContext.Default.GraphEventList, ct);
            page.Value ??= [];
            for (int i = 0; i < page.Value.Count; i++)
            {
                GraphEvent item = page.Value[i];
                item.Id ??= "";
                item.Subject ??= "Untitled event";
                item.ShowAs ??= "busy";
                item.StartUtc = ParseGraphTime(item.Start);
                item.EndUtc = ParseGraphTime(item.End);
                if (item.EndUtc <= item.StartUtc)
                {
                    item.EndUtc = item.StartUtc.AddMinutes(30);
                }

                events.Add(item);
            }
            url = page.NextLink ?? "";
        }

        List<TaskCalendarUpdate> updates = new();
        List<DeletedCalendarEvent> deletes = new();
        HashSet<PendingEventDelete> deleteIds = new(request.PendingDeletes);
        bool write = request.Settings.IncludeDueTasks && selected.CanEdit;
        if (request.Settings.IncludeDueTasks && !selected.CanEdit)
        {
            warnings.Add("The selected calendar is read-only; due tasks were not written.");
        }

        for (int i = 0; i < request.Tasks.Length; i++)
        {
            TaskItem task = request.Tasks[i];
            if (!write)
            {
                continue;
            }

            if (task.Due is null)
            {
                if (task.OutlookEventId.Length > 0)
                {
                    deleteIds.Add(new PendingEventDelete(task.OutlookEventId, task.OutlookCalendarId));
                }

                continue;
            }
            string fingerprint = TaskFingerprint.Of(task);
            if (task.OutlookEventId.Length > 0 && task.CalendarFingerprint == fingerprint)
            {
                continue;
            }

            string calendarId = task.OutlookCalendarId.Length > 0 ? task.OutlookCalendarId : selected.Id;
            GraphEventWrite payload = EventPayload(task);
            string path = $"{GraphRoot}/me/calendars/{Uri.EscapeDataString(calendarId)}/events";
            if (task.OutlookEventId.Length > 0)
            {
                path += "/" + Uri.EscapeDataString(task.OutlookEventId);
            }

            try
            {
                GraphEvent saved;
                if (task.OutlookEventId.Length > 0)
                {
                    try
                    {
                        saved = await PatchJsonAsync(path, payload, token, KanbanJsonContext.Default.GraphEvent, ct);
                    }
                    catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
                    {
                        calendarId = selected.Id;
                        saved = await PostJsonAsync($"{GraphRoot}/me/calendars/{Uri.EscapeDataString(calendarId)}/events", payload, token, KanbanJsonContext.Default.GraphEvent, ct);
                    }
                }
                else
                {
                    saved = await PostJsonAsync(path, payload, token, KanbanJsonContext.Default.GraphEvent, ct);
                }
                if (string.IsNullOrEmpty(saved.Id))
                {
                    throw new InvalidOperationException("Microsoft did not return an event ID.");
                }

                updates.Add(new TaskCalendarUpdate(task.Id, saved.Id, calendarId, fingerprint, fingerprint));
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                warnings.Add($"Could not sync “{task.Title}”: {error.Message}");
            }
        }

        foreach (PendingEventDelete pending in deleteIds)
        {
            if (pending.EventId.Length == 0)
            {
                continue;
            }

            string path = pending.CalendarId.Length > 0
                ? $"{GraphRoot}/me/calendars/{Uri.EscapeDataString(pending.CalendarId)}/events/{Uri.EscapeDataString(pending.EventId)}"
                : $"{GraphRoot}/me/events/{Uri.EscapeDataString(pending.EventId)}";
            using HttpRequestMessage deleteRequest = new(HttpMethod.Delete, path);
            deleteRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage response = await Http.SendAsync(deleteRequest, ct);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            {
                deletes.Add(new DeletedCalendarEvent(pending.EventId, pending.CalendarId));
            }
            else
            {
                warnings.Add($"An Outlook event could not be removed ({response.StatusCode}).");
            }
        }

        if (write)
        {
            for (int i = 0; i < request.Tasks.Length; i++)
            {
                TaskItem task = request.Tasks[i];
                if (task.Due is not null || task.OutlookEventId.Length == 0)
                {
                    continue;
                }

                PendingEventDelete linked = new(task.OutlookEventId, task.OutlookCalendarId);
                if (deletes.Exists(d => d.EventId == linked.EventId && d.CalendarId == linked.CalendarId))
                {
                    updates.Add(new TaskCalendarUpdate(task.Id, "", "", "", TaskFingerprint.Of(task)));
                }
            }
        }

        string account = Account;
        return new CalendarSyncResult
        {
            Events = events,
            Calendars = calendars,
            Account = account,
            CalendarId = selected.Id,
            CalendarName = selected.Name,
            RequestedCalendarId = request.CalendarId,
            TaskUpdates = updates,
            DeletedEvents = deletes,
            Warnings = warnings,
        };
    }

    public void SignOut()
    {
        Interlocked.Increment(ref _sessionGeneration);
        _tokens = null;
        _store.Clear();
    }

    private async Task<string> GetAccessTokenAsync(CalendarSettings settings, CancellationToken ct)
    {
        await _tokenGate.WaitAsync(ct);
        int generation = Volatile.Read(ref _sessionGeneration);
        try
        {
            TokenCache? tokens = _tokens ?? throw new InvalidOperationException("Sign in with Microsoft first.");
            string clientId = settings.EffectiveClientId;
            string tenant = settings.EffectiveTenant;

            if (tokens.ClientId != clientId || tokens.Tenant != tenant)
            {
                throw new InvalidOperationException("The Microsoft client or tenant changed. Sign in again.");
            }

            if (tokens.ExpiresUtc > DateTime.UtcNow.AddMinutes(2) && tokens.AccessToken.Length > 0)
            {
                return tokens.AccessToken;
            }

            if (tokens.RefreshToken.Length == 0)
            {
                throw new InvalidOperationException("The Microsoft session expired. Sign in again.");
            }

            string authority = $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenant)}/oauth2/v2.0/token";
            TokenResponse refreshed = await PostJsonAsync(authority, new[]
            {
                new KeyValuePair<string, string>("grant_type", "refresh_token"),
                new KeyValuePair<string, string>("client_id", clientId),
                new KeyValuePair<string, string>("refresh_token", tokens.RefreshToken),
                new KeyValuePair<string, string>("scope", Scopes),
            }, KanbanJsonContext.Default.TokenResponse, ct);
            refreshed.Error ??= "";
            refreshed.ErrorDescription ??= "";
            if (refreshed.Error == "invalid_grant")
            {
                _tokens = null;
                _store.Clear();
                throw new InvalidOperationException("The Microsoft session expired. Sign in again.");
            }
            if (string.IsNullOrEmpty(refreshed.AccessToken))
            {
                throw new InvalidOperationException(refreshed.ErrorDescription is { Length: > 0 } ? refreshed.ErrorDescription : "Microsoft did not return an access token.");
            }

            tokens.AccessToken = refreshed.AccessToken;
            if (!string.IsNullOrEmpty(refreshed.RefreshToken))
            {
                tokens.RefreshToken = refreshed.RefreshToken;
            }

            ct.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _sessionGeneration))
            {
                throw new OperationCanceledException(ct);
            }

            tokens.ExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, refreshed.ExpiresIn - 60));
            _store.Save(tokens);
            return tokens.AccessToken;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private static GraphEventWrite EventPayload(TaskItem task)
    {
        string notes = task.Notes.Trim();
        GraphBody body = new() { Content = notes.Length == 0 ? $"CuiSharp Kanban task #{task.Id}" : notes };

        if (!task.AllDay && task.StartsAt is { } starts && task.EndsAt is { } ends)
        {
            return new GraphEventWrite
            {
                Subject = task.Title,
                Body = body,
                Start = new GraphDateTime
                {
                    DateTime = starts.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                    TimeZone = "UTC",
                },
                End = new GraphDateTime
                {
                    DateTime = ends.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                    TimeZone = "UTC",
                },
                IsAllDay = false,
                Categories = ["CuiSharp.Kanban"],
            };
        }

        DateOnly due = task.Due!.Value;
        DateOnly last = task.AllDay && task.EndsAt is { } rangeEnd
            ? DateOnly.FromDateTime(rangeEnd)
            : due;
        return new GraphEventWrite
        {
            Subject = task.Title,
            Body = body,
            Start = new GraphDateTime { DateTime = due.ToString("yyyy-MM-dd") + "T00:00:00", TimeZone = "UTC" },
            End = new GraphDateTime { DateTime = last.AddDays(1).ToString("yyyy-MM-dd") + "T00:00:00", TimeZone = "UTC" },
            IsAllDay = true,
            Categories = ["CuiSharp.Kanban"],
        };
    }


    private static DateTimeOffset ParseGraphTime(GraphDateTime? value)
    {
        string text = value?.DateTime ?? "";
        if (text.Length >= 10 && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime date))
        {
            return new DateTimeOffset(date, TimeSpan.Zero);
        }

        return DateTimeOffset.UnixEpoch;
    }

    private static List<KeyValuePair<string, string>> Form(string clientId, string scope) =>
    [
        new("client_id", clientId),
        new("scope", scope),
    ];

    private static async Task<(HttpStatusCode, string)> PostRawAsync(string url, IEnumerable<KeyValuePair<string, string>> form, CancellationToken ct)
    {
        using FormUrlEncodedContent content = new(form);
        using HttpResponseMessage response = await Http.PostAsync(url, content, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private static async Task<T> PostJsonAsync<T>(string url, IEnumerable<KeyValuePair<string, string>> form, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        (HttpStatusCode status, string body) = await PostRawAsync(url, form, ct);
        if (status != HttpStatusCode.OK)
        {
            throw ApiError(body, status);
        }

        return JsonSerializer.Deserialize(body, typeInfo) ?? throw new InvalidOperationException("Microsoft returned an empty response.");
    }

    private static async Task<T> GetJsonAsync<T>(string url, string token, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("Prefer", "outlook.timezone=\"UTC\", outlook.body-content-type=\"text\"");
        using HttpResponseMessage response = await Http.SendAsync(request, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw ApiError(body, response.StatusCode);
        }

        return JsonSerializer.Deserialize(body, typeInfo) ?? throw new InvalidOperationException("Microsoft returned an empty response.");
    }

    private static async Task<T> PostJsonAsync<T>(string url, GraphEventWrite payload, string token, JsonTypeInfo<T> typeInfo, CancellationToken ct) =>
        await SendJsonAsync(HttpMethod.Post, url, payload, token, typeInfo, ct);

    private static async Task<T> PatchJsonAsync<T>(string url, GraphEventWrite payload, string token, JsonTypeInfo<T> typeInfo, CancellationToken ct) =>
        await SendJsonAsync(HttpMethod.Patch, url, payload, token, typeInfo, ct);

    private static async Task<T> SendJsonAsync<T>(HttpMethod method, string url, GraphEventWrite payload, string token, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        using HttpRequestMessage request = new(method, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(JsonSerializer.Serialize(payload, KanbanJsonContext.Default.GraphEventWrite), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await Http.SendAsync(request, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw ApiError(body, response.StatusCode);
        }

        return JsonSerializer.Deserialize(body, typeInfo) ?? throw new InvalidOperationException("Microsoft returned an empty response.");
    }

    private static Exception ApiError(string body, HttpStatusCode status)
    {
        try
        {
            TokenResponse? oauth = JsonSerializer.Deserialize(body, KanbanJsonContext.Default.TokenResponse);
            if (oauth?.ErrorDescription is { Length: > 0 } description)
            {
                return new InvalidOperationException(description);
            }
        }
        catch (JsonException) { }
        try
        {
            GraphError? error = JsonSerializer.Deserialize(body, KanbanJsonContext.Default.GraphError);
            if (error?.Error is { } detail)
            {
                return new HttpRequestException($"{detail.Code}: {detail.Message}", null, status);
            }
        }
        catch (JsonException) { }
        return new HttpRequestException($"Microsoft returned HTTP {(int)status}.", null, status);
    }

    public void Dispose()
    {
        _tokenGate.Dispose();
    }
}

internal sealed record IcsResult(List<GraphEvent> Events, DateTimeOffset FetchedUtc, string Error);

/// <summary>Fetches published .ics links; no account and no consent, and the events are read-only.</summary>
internal sealed class IcsClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public IcsClient()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("CuiSharp-Kanban/1.0");
    }

    public async Task<IcsResult> FetchAsync(
        IReadOnlyList<IcsSubscription> feeds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        List<GraphEvent> events = new();
        List<string> errors = new();

        for (int i = 0; i < feeds.Count; i++)
        {
            IcsSubscription feed = feeds[i];

            try
            {
                string url = feed.Url.Trim();
                if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
                {
                    url = "https://" + url[9..];
                }

                string text = await _http.GetStringAsync(url, ct).ConfigureAwait(false);
                IcsCalendar.Parse(text, feed.Name, from, to, events);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                errors.Add(error.Message);
            }
        }

        return new IcsResult(events, DateTimeOffset.UtcNow, string.Join(" · ", errors));
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// A small RFC 5545 reader for published calendars: VEVENTs, all-day dates, TZID, EXDATE,
/// RECURRENCE-ID overrides and the day/week/month/year rules Outlook and Google emit.
/// Recurrence is expanded only for the visible sync window.
/// </summary>
internal static class IcsCalendar
{
    public static void Parse(string text, string feedName, DateOnly from, DateOnly to, List<GraphEvent> output)
    {
        List<string> lines = Unfold(text);
        List<IcsEvent> masters = new();
        List<IcsEvent> overrides = new();
        IcsEvent? current = null;

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];

            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                current = new IcsEvent();
                continue;
            }

            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (current is { Start: not null })
                {
                    if (current.RecurrenceId is not null)
                    {
                        overrides.Add(current);
                    }
                    else
                    {
                        masters.Add(current);
                    }
                }

                current = null;
                continue;
            }

            if (current is null)
            {
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string rawName = line[..colon];
            string value = Unescape(line[(colon + 1)..]);
            string name = rawName;
            Dictionary<string, string>? parameters = null;
            int semicolon = rawName.IndexOf(';');

            if (semicolon >= 0)
            {
                name = rawName[..semicolon];
                parameters = ParseParameters(rawName[(semicolon + 1)..]);
            }

            switch (name.ToUpperInvariant())
            {
                case "UID":
                    current.Uid = value;
                    break;
                case "SUMMARY":
                    current.Summary = value;
                    break;
                case "DESCRIPTION":
                    current.Description = value;
                    break;
                case "LOCATION":
                    current.Location = value;
                    break;
                case "STATUS":
                    current.Status = value;
                    break;
                case "TRANSP":
                    current.Transparency = value;
                    break;
                case "X-MICROSOFT-CDO-BUSYSTATUS":
                    current.BusyStatus = value;
                    break;
                case "DTSTART":
                    current.Start = ParseDate(value, parameters);
                    break;
                case "DTEND":
                    current.End = ParseDate(value, parameters);
                    break;
                case "DURATION":
                    current.Duration = ParseDuration(value);
                    break;
                case "RRULE":
                    current.Rule = ParseRule(value);
                    break;
                case "EXDATE":
                    string[] excludedValues = value.Split(',');
                    for (int part = 0; part < excludedValues.Length; part++)
                    {
                        if (ParseDate(excludedValues[part], parameters) is { } excluded)
                        {
                            current.ExDates.Add(excluded);
                        }
                    }

                    break;
                case "RECURRENCE-ID":
                    current.RecurrenceId = ParseDate(value, parameters);
                    break;
            }
        }

        HashSet<string> movedOccurrences = new(StringComparer.Ordinal);
        for (int i = 0; i < overrides.Count; i++)
        {
            if (overrides[i].RecurrenceId is { } moved)
            {
                movedOccurrences.Add(OccurrenceKey(overrides[i].Uid, moved.Wall));
            }
        }

        DateTime windowStart = from.ToDateTime(TimeOnly.MinValue);
        DateTime windowEnd = to.ToDateTime(TimeOnly.MaxValue);

        for (int i = 0; i < masters.Count; i++)
        {
            Expand(masters[i], feedName, windowStart, windowEnd, movedOccurrences, output);
        }

        for (int i = 0; i < overrides.Count; i++)
        {
            IcsEvent item = overrides[i];
            if (item.Start is { } start
                && !item.Status.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase))
            {
                Emit(item, start, start.Wall, DurationOf(item, start), feedName, windowStart, windowEnd, output);
            }
        }
    }

    private sealed class IcsEvent
    {
        public string Uid = "";
        public string Summary = "";
        public string Description = "";
        public string Location = "";
        public string Status = "";
        public string Transparency = "";
        public string BusyStatus = "";
        public IcsDate? Start;
        public IcsDate? End;
        public TimeSpan? Duration;
        public IcsDate? RecurrenceId;
        public IcsRule? Rule;
        public List<IcsDate> ExDates = [];
    }

    private readonly record struct IcsDate(DateOnly Date, TimeOnly Time, bool HasTime, bool Utc, string? TzId)
    {
        public DateTime Wall => Date.ToDateTime(HasTime ? Time : TimeOnly.MinValue);
    }

    private sealed class IcsRule
    {
        public string Frequency = "";
        public int Interval = 1;
        public int Count;
        public DateTime? Until;
        public DayOfWeek[] Days = [];
        public int[] MonthDays = [];
        public (int Ordinal, DayOfWeek Day)[] MonthlyDays = [];
    }

    private static void Expand(
        IcsEvent master,
        string feedName,
        DateTime windowStart,
        DateTime windowEnd,
        HashSet<string> movedOccurrences,
        List<GraphEvent> output)
    {
        if (master.Start is not { } start || master.Status.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        TimeSpan duration = DurationOf(master, start);

        if (master.Rule is null)
        {
            Emit(master, start, start.Wall, duration, feedName, windowStart, windowEnd, output);
            return;
        }

        HashSet<DateTime> excluded = new();
        for (int i = 0; i < master.ExDates.Count; i++)
        {
            excluded.Add(master.ExDates[i].Wall);
        }

        List<DateTime> occurrences = new();
        Generate(master.Rule, start, windowStart, windowEnd, occurrences);

        for (int i = 0; i < occurrences.Count; i++)
        {
            DateTime occurrence = occurrences[i];
            if (excluded.Contains(occurrence)
                || movedOccurrences.Contains(OccurrenceKey(master.Uid, occurrence)))
            {
                continue;
            }

            Emit(master, start, occurrence, duration, feedName, windowStart, windowEnd, output);
        }
    }

    private static TimeSpan DurationOf(IcsEvent item, IcsDate start)
    {
        if (item.End is { } end)
        {
            TimeSpan span = end.Wall - start.Wall;
            if (span > TimeSpan.Zero)
            {
                return span;
            }
        }

        if (item.Duration is { } duration && duration > TimeSpan.Zero)
        {
            return duration;
        }

        return start.HasTime ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1);
    }

    private static void Emit(
        IcsEvent item,
        IcsDate start,
        DateTime occurrence,
        TimeSpan duration,
        string feedName,
        DateTime windowStart,
        DateTime windowEnd,
        List<GraphEvent> output)
    {
        bool allDay = !start.HasTime;
        DateTimeOffset startOffset;
        DateTimeOffset endOffset;

        if (allDay)
        {
            DateOnly date = DateOnly.FromDateTime(occurrence);
            startOffset = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            endOffset = startOffset + duration;
        }
        else
        {
            IcsDate moved = new(
                DateOnly.FromDateTime(occurrence),
                TimeOnly.FromDateTime(occurrence),
                true,
                start.Utc,
                start.TzId);
            startOffset = ToOffset(moved);
            endOffset = startOffset + duration;
        }

        DateOnly startDate = DateOnly.FromDateTime(startOffset.ToLocalTime().DateTime);
        DateOnly endDate = DateOnly.FromDateTime(endOffset.ToLocalTime().DateTime);
        if (allDay && endDate > startDate)
        {
            endDate = endDate.AddDays(-1);
        }

        if (endDate < DateOnly.FromDateTime(windowStart) || startDate > DateOnly.FromDateTime(windowEnd))
        {
            return;
        }

        string id = $"{feedName}|{item.Uid}|{startOffset.UtcDateTime:O}";
        output.Add(new GraphEvent
        {
            Id = id,
            Subject = item.Summary.Length > 0 ? item.Summary : "(No title)",
            StartUtc = startOffset.UtcDateTime,
            EndUtc = endOffset.UtcDateTime,
            IsAllDay = allDay,
            Location = item.Location.Length > 0 ? new GraphLocation { DisplayName = item.Location } : null,
            BodyPreview = item.Description.Length > 280 ? item.Description[..280] : item.Description,
            ShowAs = BusyStatus(item),
            Source = "Subscribed",
        });
    }

    private static string BusyStatus(IcsEvent item)
    {
        string value = item.BusyStatus.Length > 0 ? item.BusyStatus : item.Transparency;

        if (value.Equals("FREE", StringComparison.OrdinalIgnoreCase)
            || value.Equals("TRANSPARENT", StringComparison.OrdinalIgnoreCase))
        {
            return "free";
        }

        if (value.Equals("TENTATIVE", StringComparison.OrdinalIgnoreCase))
        {
            return "tentative";
        }

        if (value.Equals("OOF", StringComparison.OrdinalIgnoreCase)
            || value.Equals("OUTOFOFFICE", StringComparison.OrdinalIgnoreCase))
        {
            return "away";
        }

        return "busy";
    }

    private static void Generate(
        IcsRule rule, IcsDate startValue, DateTime windowStart, DateTime windowEnd, List<DateTime> output)
    {
        DateTime start = startValue.Wall;
        DateTime limit = windowEnd.Date.AddDays(1);
        DateTime until = rule.Until ?? DateTime.MaxValue;
        int step = Math.Max(1, rule.Interval);
        int seen = 0;
        const int Guard = 20000;

        switch (rule.Frequency)
        {
            case "DAILY":
                for (DateTime day = start.Date; day < limit && seen < Guard; day = day.AddDays(step))
                {
                    if (day > until)
                    {
                        break;
                    }

                    seen++;
                    if (rule.Count > 0 && seen > rule.Count)
                    {
                        break;
                    }

                    if (day >= windowStart.Date)
                    {
                        output.Add(day + start.TimeOfDay);
                    }
                }

                break;

            case "WEEKLY":
                {
                    bool[] wanted = new bool[7];
                    if (rule.Days.Length == 0)
                    {
                        wanted[((int)start.DayOfWeek + 6) % 7] = true;
                    }
                    else
                    {
                        for (int i = 0; i < rule.Days.Length; i++)
                        {
                            wanted[((int)rule.Days[i] + 6) % 7] = true;
                        }
                    }

                    DateTime week = start.Date.AddDays(-(((int)start.DayOfWeek + 6) % 7));
                    bool done = false;

                    for (; week < limit && seen < Guard && !done; week = week.AddDays(7 * step))
                    {
                        for (int day = 0; day < 7; day++)
                        {
                            if (!wanted[day])
                            {
                                continue;
                            }

                            DateTime occurrence = week.AddDays(day) + start.TimeOfDay;
                            if (occurrence < start)
                            {
                                continue;
                            }

                            if (occurrence > until)
                            {
                                done = true;
                                break;
                            }

                            seen++;
                            if (rule.Count > 0 && seen > rule.Count)
                            {
                                done = true;
                                break;
                            }

                            if (occurrence >= windowStart.Date)
                            {
                                output.Add(occurrence);
                            }
                        }
                    }

                    break;
                }

            case "MONTHLY":
                {
                    DateTime month = new(start.Year, start.Month, 1);
                    bool done = false;

                    for (; month < limit && seen < Guard && !done; month = month.AddMonths(step))
                    {
                        List<DateTime> days = MonthDays(month, start, rule);

                        for (int i = 0; i < days.Count; i++)
                        {
                            DateTime occurrence = days[i] + start.TimeOfDay;
                            if (occurrence < start)
                            {
                                continue;
                            }

                            if (occurrence > until)
                            {
                                done = true;
                                break;
                            }

                            seen++;
                            if (rule.Count > 0 && seen > rule.Count)
                            {
                                done = true;
                                break;
                            }

                            if (occurrence >= windowStart.Date)
                            {
                                output.Add(occurrence);
                            }
                        }
                    }

                    break;
                }

            case "YEARLY":
                {
                    DateTime year = start.Date;
                    bool done = false;

                    for (; year < limit && seen < Guard && !done; year = year.AddYears(step))
                    {
                        int daysInMonth = DateTime.DaysInMonth(year.Year, start.Month);
                        DateTime occurrence = new DateTime(year.Year, start.Month, Math.Min(start.Day, daysInMonth)) + start.TimeOfDay;

                        if (occurrence > until)
                        {
                            break;
                        }

                        seen++;
                        if (rule.Count > 0 && seen > rule.Count)
                        {
                            break;
                        }

                        if (occurrence >= windowStart.Date)
                        {
                            output.Add(occurrence);
                        }
                    }

                    break;
                }

            default:
                if (start >= windowStart && start <= windowEnd)
                {
                    output.Add(start);
                }

                break;
        }
    }

    private static List<DateTime> MonthDays(DateTime month, DateTime start, IcsRule rule)
    {
        List<DateTime> days = new();
        int length = DateTime.DaysInMonth(month.Year, month.Month);

        if (rule.MonthDays.Length > 0)
        {
            for (int i = 0; i < rule.MonthDays.Length; i++)
            {
                int day = rule.MonthDays[i];
                int actual = day > 0 ? day : length + day + 1;
                if (actual >= 1 && actual <= length)
                {
                    days.Add(new DateTime(month.Year, month.Month, actual));
                }
            }

            return days;
        }

        if (rule.MonthlyDays.Length > 0)
        {
            for (int i = 0; i < rule.MonthlyDays.Length; i++)
            {
                (int ordinal, DayOfWeek day) = rule.MonthlyDays[i];
                DateTime? found = NthWeekday(month.Year, month.Month, day, ordinal);
                if (found is { } date)
                {
                    days.Add(date);
                }
            }

            return days;
        }

        if (rule.Days.Length > 0)
        {
            // BYDAY without an ordinal (BYDAY=MO,WE) means every such weekday in the month.
            for (int day = 1; day <= length; day++)
            {
                DateTime date = new(month.Year, month.Month, day);
                for (int i = 0; i < rule.Days.Length; i++)
                {
                    if (date.DayOfWeek == rule.Days[i])
                    {
                        days.Add(date);
                        break;
                    }
                }
            }

            return days;
        }

        int fallback = Math.Min(start.Day, length);
        days.Add(new DateTime(month.Year, month.Month, fallback));
        return days;
    }

    private static DateTime? NthWeekday(int year, int month, DayOfWeek day, int ordinal)
    {
        if (ordinal == 0)
        {
            return null;
        }

        int length = DateTime.DaysInMonth(year, month);
        int firstOffset = ((int)day - (int)new DateTime(year, month, 1).DayOfWeek + 7) % 7;

        if (ordinal > 0)
        {
            int date = 1 + firstOffset + (ordinal - 1) * 7;
            return date <= length ? new DateTime(year, month, date) : null;
        }

        int lastOffset = ((int)new DateTime(year, month, length).DayOfWeek - (int)day + 7) % 7;
        int last = length - lastOffset + (ordinal + 1) * 7;
        return last >= 1 ? new DateTime(year, month, last) : null;
    }

    private static IcsRule? ParseRule(string value)
    {
        IcsRule rule = new();
        string[] parts = value.Split(';');

        for (int i = 0; i < parts.Length; i++)
        {
            int equals = parts[i].IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            string key = parts[i][..equals].ToUpperInvariant();
            string text = parts[i][(equals + 1)..];

            switch (key)
            {
                case "FREQ":
                    rule.Frequency = text.ToUpperInvariant();
                    break;
                case "INTERVAL":
                    int.TryParse(text, CultureInfo.InvariantCulture, out rule.Interval);
                    break;
                case "COUNT":
                    int.TryParse(text, CultureInfo.InvariantCulture, out rule.Count);
                    break;
                case "UNTIL":
                    if (ParseDate(text, null) is { } until)
                    {
                        rule.Until = until.Wall;
                    }

                    break;
                case "BYDAY":
                    ParseDays(text, rule);
                    break;
                case "BYMONTHDAY":
                    rule.MonthDays = ParseInts(text);
                    break;
            }
        }

        return rule.Frequency.Length > 0 ? rule : null;
    }

    private static void ParseDays(string text, IcsRule rule)
    {
        List<DayOfWeek> days = new();
        List<(int, DayOfWeek)> monthly = new();
        string[] tokens = text.Split(',');

        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i].Trim().ToUpperInvariant();
            if (token.Length < 2)
            {
                continue;
            }

            int ordinal = 0;
            string name = token;
            int at = 0;

            if (token[0] == '+' || token[0] == '-' || char.IsDigit(token[0]))
            {
                at = token[0] == '+' || token[0] == '-' ? 1 : 0;

                while (at < token.Length && char.IsDigit(token[at]))
                {
                    at++;
                }

                int.TryParse(token[..at], NumberStyles.Integer, CultureInfo.InvariantCulture, out ordinal);
                name = token[at..];
            }

            DayOfWeek? day = name switch
            {
                "MO" => DayOfWeek.Monday,
                "TU" => DayOfWeek.Tuesday,
                "WE" => DayOfWeek.Wednesday,
                "TH" => DayOfWeek.Thursday,
                "FR" => DayOfWeek.Friday,
                "SA" => DayOfWeek.Saturday,
                "SU" => DayOfWeek.Sunday,
                _ => null,
            };

            if (day is { } value)
            {
                days.Add(value);

                if (ordinal != 0)
                {
                    monthly.Add((ordinal, value));
                }
            }
        }

        rule.Days = [.. days];
        rule.MonthlyDays = [.. monthly];
    }

    private static int[] ParseInts(string text)
    {
        string[] tokens = text.Split(',');
        List<int> values = new(tokens.Length);

        for (int i = 0; i < tokens.Length; i++)
        {
            if (int.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                values.Add(value);
            }
        }

        return [.. values];
    }

    private static IcsDate? ParseDate(string value, Dictionary<string, string>? parameters)
    {
        string text = value.Trim();
        bool utc = text.EndsWith('Z');

        if (utc)
        {
            text = text[..^1];
        }

        string? timeZone = parameters is not null && parameters.TryGetValue("TZID", out string? zone)
            ? zone.Trim('"')
            : null;

        if (DateOnly.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            return new IcsDate(date, default, false, utc, timeZone);
        }

        string[] formats = ["yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm"];
        if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time))
        {
            return new IcsDate(DateOnly.FromDateTime(time), TimeOnly.FromDateTime(time), true, utc, timeZone);
        }

        return null;
    }

    private static DateTimeOffset ToOffset(IcsDate value)
    {
        DateTime wall = value.Wall;

        if (!value.HasTime)
        {
            return new DateTimeOffset(wall, TimeSpan.Zero);
        }

        if (value.Utc)
        {
            return new DateTimeOffset(wall, TimeSpan.Zero);
        }

        if (value.TzId is { Length: > 0 } id)
        {
            try
            {
                TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(id);
                return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return new DateTimeOffset(wall, TimeZoneInfo.Local.GetUtcOffset(wall));
    }

    private static TimeSpan? ParseDuration(string value)
    {
        try
        {
            return System.Xml.XmlConvert.ToTimeSpan(value);
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, string> ParseParameters(string text)
    {
        Dictionary<string, string> parameters = new(StringComparer.OrdinalIgnoreCase);
        string[] parts = text.Split(';');

        for (int i = 0; i < parts.Length; i++)
        {
            int equals = parts[i].IndexOf('=');
            if (equals > 0)
            {
                parameters[parts[i][..equals]] = parts[i][(equals + 1)..].Trim('"');
            }
        }

        return parameters;
    }

    private static List<string> Unfold(string text)
    {
        List<string> lines = new();
        string[] raw = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        for (int i = 0; i < raw.Length; i++)
        {
            string line = raw[i];
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && lines.Count > 0)
            {
                lines[^1] += line[1..];
            }
            else
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    private static string Unescape(string value)
    {
        if (!value.Contains('\\'))
        {
            return value;
        }

        return value
            .Replace("\\N", "\n")
            .Replace("\\n", "\n")
            .Replace("\\,", ",")
            .Replace("\\;", ";")
            .Replace("\\\\", "\\");
    }

    private static string OccurrenceKey(string uid, DateTime occurrence) => $"{uid}|{occurrence:O}";
}

internal sealed partial class TokenStore
{
    private readonly string _path;
    public TokenStore(string path) => _path = path;

    public TokenCache? Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            byte[] bytes = File.ReadAllBytes(_path);
            if (OperatingSystem.IsWindows())
            {
                bytes = Unprotect(bytes);
            }

            return JsonSerializer.Deserialize(bytes, KanbanJsonContext.Default.TokenCache);
        }
        catch
        {
            return null;
        }
    }

    public void Save(TokenCache tokens)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(tokens, KanbanJsonContext.Default.TokenCache);
        if (OperatingSystem.IsWindows())
        {
            bytes = Protect(bytes);
        }

        BoardStoreBytes.Write(_path, bytes);
    }

    public void Clear()
    {
        try
        { File.Delete(_path); }
        catch (IOException) { }
    }

    private static byte[] Protect(byte[] data)
    {
        nint input = Marshal.AllocHGlobal(data.Length);
        nint output = nint.Zero;
        try
        {
            Marshal.Copy(data, 0, input, data.Length);
            if (CryptProtectData(new DataBlob { Size = data.Length, Data = input }, nint.Zero, nint.Zero, nint.Zero, nint.Zero, 0, out DataBlob encrypted) == 0)
            {
                throw new InvalidOperationException("Windows could not encrypt the Microsoft token cache.");
            }

            output = encrypted.Data;
            byte[] result = new byte[encrypted.Size];
            Marshal.Copy(output, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output != nint.Zero)
            {
                LocalFree(output);
            }

            Marshal.FreeHGlobal(input);
        }
    }

    private static byte[] Unprotect(byte[] data)
    {
        nint input = Marshal.AllocHGlobal(data.Length);
        nint output = nint.Zero;
        try
        {
            Marshal.Copy(data, 0, input, data.Length);
            if (CryptUnprotectData(new DataBlob { Size = data.Length, Data = input }, nint.Zero, nint.Zero, nint.Zero, nint.Zero, 0, out DataBlob plain) == 0)
            {
                throw new InvalidOperationException("Windows could not decrypt the Microsoft token cache.");
            }

            output = plain.Data;
            byte[] result = new byte[plain.Size];
            Marshal.Copy(output, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (output != nint.Zero)
            {
                LocalFree(output);
            }

            Marshal.FreeHGlobal(input);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public nint Data;
    }

    [LibraryImport("crypt32.dll", EntryPoint = "CryptProtectData", SetLastError = true)]
    private static partial int CryptProtectData(in DataBlob input, nint description, nint entropy, nint reserved, nint prompt, uint flags, out DataBlob output);

    [LibraryImport("crypt32.dll", EntryPoint = "CryptUnprotectData", SetLastError = true)]
    private static partial int CryptUnprotectData(in DataBlob input, nint description, nint entropy, nint reserved, nint prompt, uint flags, out DataBlob output);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}

/// <summary>
/// Keeps a window on the desktop on Windows. Show Desktop (Win+D) raises the desktop over every
/// top-level window and hides the rest, and no style flag opts out of that. The only way is to watch
/// the z-order and put the window back: below every normal window while they are in use, and in the
/// topmost band (under the taskbar) while the desktop covers them. Rainmeter uses the same two rules,
/// and the z-order — not the foreground window — is what tells Show Desktop apart from a plain click
/// on the desktop, which raises nothing.
/// </summary>
internal static partial class DesktopPin
{
    private const int GwHwndPrev = 3;
    private const int GwlExStyle = -20;
    private const int WsExTopMost = 0x00000008;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private const uint PlaceFlags = SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder;
    private static readonly nint HwndTopMost = -1;
    private static readonly nint HwndNotTopMost = -2;
    private static readonly nint HwndBottom = 1;

    private static nint _window;
    private static nint _taskbar;
    private static bool _desktopShown;
    private static System.Threading.Timer? _timer;

    public static void Start(nint window)
    {
        if (!OperatingSystem.IsWindows() || window == 0)
        {
            return;
        }

        Stop();
        _window = window;
        _taskbar = FindWindow("Shell_TrayWnd", null);
        _desktopShown = false;
        _timer = new System.Threading.Timer(_ => Tick(), null, 0, 300);
    }

    public static void Stop()
    {
        nint window = _window;
        _window = 0;
        _desktopShown = false;
        _timer?.Dispose();
        _timer = null;

        if (window != 0 && OperatingSystem.IsWindows() && IsWindow(window) != 0 && IsTopMost(window))
        {
            SetWindowPos(window, HwndNotTopMost, 0, 0, 0, 0, PlaceFlags);
        }
    }

    private static void Tick()
    {
        nint window = _window;
        if (window == 0 || IsWindow(window) == 0)
        {
            return;
        }

        if (IsIconic(window) != 0 || IsWindowVisible(window) == 0)
        {
            ShowWindow(window, SwShowNoActivate);
        }

        nint foreground = GetForegroundWindow();
        bool wasDesktopShown = _desktopShown;

        if (!_desktopShown && IsDesktopAbove(window))
        {
            _desktopShown = true;
        }
        else if (_desktopShown && foreground != 0 && !IsDesktopWindow(foreground))
        {
            _desktopShown = false;
        }

        if (_desktopShown)
        {
            PlaceAboveDesktop(window);
            return;
        }

        if (foreground == window)
        {
            // Let the app rise while it is being used, but drop the topmost band the desktop
            // needed as soon as it has focus back.
            if (wasDesktopShown && IsTopMost(window))
            {
                SetWindowPos(window, HwndNotTopMost, 0, 0, 0, 0, PlaceFlags);
            }

            return;
        }

        if (IsTopMost(window))
        {
            SetWindowPos(window, HwndNotTopMost, 0, 0, 0, 0, PlaceFlags);
        }

        SetWindowPos(window, HwndBottom, 0, 0, 0, 0, PlaceFlags);
    }

    private static bool IsTopMost(nint window) =>
        (GetWindowLong(window, GwlExStyle) & WsExTopMost) != 0;

    private static void PlaceAboveDesktop(nint window)
    {
        if (_taskbar == 0 || IsWindow(_taskbar) == 0)
        {
            _taskbar = FindWindow("Shell_TrayWnd", null);
        }

        // Inserting after the taskbar joins the topmost band without covering the taskbar; a
        // normal-band window would sit below the raised desktop and disappear.
        SetWindowPos(window, _taskbar != 0 ? _taskbar : HwndTopMost, 0, 0, 0, 0, PlaceFlags);
    }

    private static bool IsDesktopAbove(nint window)
    {
        nint host = GetDesktopHost();
        if (host == 0)
        {
            return false;
        }

        for (nint above = GetWindow(window, GwHwndPrev); above != 0; above = GetWindow(above, GwHwndPrev))
        {
            if (above == host)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The window the shell raises on Show Desktop: the parent of the desktop icon view. Windows 11
    /// 24H2 moved that view under Progman itself; before that it lived in a WorkerW sibling, and
    /// checking Progman there would watch the wrong window.
    /// </summary>
    private static nint GetDesktopHost()
    {
        nint shell = GetShellWindow();
        if (shell == 0)
        {
            return 0;
        }

        if (FindWindowEx(shell, 0, "SHELLDLL_DefView", null) != 0)
        {
            return shell;
        }

        for (nint worker = FindWindowEx(0, 0, "WorkerW", null); worker != 0; worker = FindWindowEx(0, worker, "WorkerW", null))
        {
            if (FindWindowEx(worker, 0, "SHELLDLL_DefView", null) != 0)
            {
                return worker;
            }
        }

        return shell;
    }

    private static unsafe bool IsDesktopWindow(nint window)
    {
        if (window == 0)
        {
            return false;
        }

        if (window == GetShellWindow())
        {
            return true;
        }

        char* name = stackalloc char[16];
        int length = GetClassName(window, name, 16);
        if (length <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> className = new(name, length);
        return className.SequenceEqual("Progman") || className.SequenceEqual("WorkerW");
    }

    [LibraryImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll", EntryPoint = "GetShellWindow")]
    private static partial nint GetShellWindow();

    [LibraryImport("user32.dll", EntryPoint = "GetWindow")]
    private static partial nint GetWindow(nint window, int command);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static partial int GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint window, char* name, int count);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string? className, string? windowName);

    [LibraryImport("user32.dll", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowEx(nint parent, nint childAfter, string? className, string? windowName);

    [LibraryImport("user32.dll", EntryPoint = "IsWindow")]
    private static partial int IsWindow(nint window);

    [LibraryImport("user32.dll", EntryPoint = "IsIconic")]
    private static partial int IsIconic(nint window);

    [LibraryImport("user32.dll", EntryPoint = "IsWindowVisible")]
    private static partial int IsWindowVisible(nint window);

    [LibraryImport("user32.dll", EntryPoint = "ShowWindow")]
    private static partial int ShowWindow(nint window, int command);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static partial int SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}

internal static class BoardStoreBytes
{
    public static void Write(string path, byte[] bytes)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temp, path, true);
    }
}

internal sealed record GitResult(string Message, string? Error = null);

internal static class Git
{
    public static async Task<GitResult> SyncAsync(string root, string dataPath, CancellationToken ct)
    {
        string relative = Path.GetRelativePath(root, dataPath).Replace('\\', '/');
        GitCommand add = await RunAsync(root, ["add", "--", relative], ct);
        if (add.ExitCode != 0)
        {
            return new GitResult("Saved locally", add.Output);
        }

        GitCommand upstream = await RunAsync(root, ["rev-list", "--count", "@{upstream}..HEAD"], ct);
        bool canPush = upstream.ExitCode == 0 && int.TryParse(upstream.Output.Trim(), out int ahead) && ahead == 0;
        GitCommand diff = await RunAsync(root, ["diff", "--cached", "--quiet", "--", relative], ct);
        bool committed = false;
        if (diff.ExitCode == 1)
        {
            GitCommand commit = await RunAsync(root, ["commit", "-m", "Update kanban board", "--", relative], ct);
            if (commit.ExitCode != 0)
            {
                return new GitResult("Saved locally", commit.Output);
            }

            committed = true;
        }
        else if (diff.ExitCode != 0)
        {
            return new GitResult("Saved locally", diff.Output);
        }

        string localMessage = committed ? "Committed locally" : "Saved locally";
        if (upstream.ExitCode != 0)
        {
            return new GitResult(localMessage + " · no upstream branch");
        }

        if (!canPush)
        {
            return new GitResult(localMessage + " · other unpushed commits need review");
        }

        GitCommand status = await RunAsync(root, ["status", "--porcelain"], ct);
        if (status.ExitCode != 0)
        {
            return new GitResult("Saved locally", status.Output);
        }

        if (string.IsNullOrWhiteSpace(status.Output))
        {
            GitCommand pull = await RunAsync(root, ["pull", "--rebase"], ct);
            if (pull.ExitCode != 0)
            {
                return new GitResult("Saved locally", "Git pull --rebase failed. Pull or resolve repository changes, then save again.");
            }
        }
        GitCommand remote = await RunAsync(root, ["remote", "get-url", "origin"], ct);
        if (remote.ExitCode != 0)
        {
            return new GitResult("Committed locally · no origin remote");
        }

        GitCommand push = await RunAsync(root, ["push", "-u", "origin", "HEAD"], ct);
        return push.ExitCode == 0
            ? new GitResult("Saved and pushed")
            : new GitResult("Saved locally", push.Output);
    }

    private static async Task<GitCommand> RunAsync(string root, string[] args, CancellationToken ct)
    {
        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = new()
        { StartInfo = start };
        try
        {
            if (!process.Start())
            {
                return new GitCommand(-1, "Could not start Git.");
            }

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            string output = (await stdout + await stderr).Trim();
            if (output.Length > 4000)
            {
                output = output[..4000];
            }

            return new GitCommand(process.ExitCode, output);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try
            { process.Kill(true); }
            catch { }
            throw;
        }
        catch (Exception error)
        {
            try
            { process.Kill(true); }
            catch { }
            return new GitCommand(-1, error.Message);
        }
    }

    private readonly record struct GitCommand(int ExitCode, string Output);
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    IncludeFields = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(KanbanData))]
[JsonSerializable(typeof(LocalSettings))]
[JsonSerializable(typeof(TokenCache))]
[JsonSerializable(typeof(DeviceCodeResponse))]
[JsonSerializable(typeof(TokenResponse))]
[JsonSerializable(typeof(GraphUser))]
[JsonSerializable(typeof(GraphCalendarList))]
[JsonSerializable(typeof(GraphEventList))]
[JsonSerializable(typeof(GraphEvent))]
[JsonSerializable(typeof(GraphEventWrite))]
[JsonSerializable(typeof(GraphError))]
internal partial class KanbanJsonContext : JsonSerializerContext { }

