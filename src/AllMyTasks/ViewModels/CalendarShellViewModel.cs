using System.Collections.ObjectModel;
using System.Globalization;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Changes;
using AllMyTasks.Core.Commands;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Onboarding;
using AllMyTasks.Core.Reminders;
using AllMyTasks.Core.Search;
using AllMyTasks.Core.Settings;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;
using AllMyTasks.Core.Tasks;
using AllMyTasks.Core.Views;
using AllMyTasks.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AllMyTasks.ViewModels;

/// <summary>
/// Owns the current date, the view mode, the shared filter and the refresh command, and tells the active
/// content view model to reload whenever one of them changes.
/// </summary>
public sealed partial class CalendarShellViewModel : ViewModelBase, IDisposable
{
    private readonly IAgendaService _agenda;
    private readonly ISourceRepository _sources;
    private readonly ITaskDetailsService _taskDetails;
    private readonly TimeProvider _clock;
    private readonly TimeZoneInfo _zone;
    private readonly DayViewModel _day;
    private readonly WeekViewModel _week;
    private readonly MonthViewModel _month;
    private readonly UpcomingViewModel _upcoming;
    private readonly TasksViewModel _tasks;
    private readonly TasksViewModel _inbox;
    private readonly ITaskListService _taskList;
    private readonly SearchViewModel? _search;
    private readonly ISearchService? _searchService;
    private readonly RecentCommands? _recent;
    private readonly ITimer _midnightTimer;
    private readonly ViewStateStore? _state;
    private readonly SyncEngine? _engine;
    private readonly Action? _openSources;
    private readonly Action? _openSettings;
    private readonly SettingsService? _settings;
    private readonly ITaskChangeService? _changes;
    private Func<Task>? _undo;
    private int _noticeVersion;
    private readonly Dictionary<string, SourceStatus> _statuses = [];
    private int _reloadScheduled;
    private bool _restoring;
    private CancellationTokenSource? _loading;
    private DateOnly _today;
    private int _detailsRequest;
    private const int _paletteItemLimit = 5;

    public CalendarShellViewModel(
        IAgendaService agenda,
        ITaskListService taskList,
        ITaskDetailsService taskDetails,
        ISourceRepository sources,
        TimeProvider clock,
        TimeZoneInfo zone,
        ViewStateStore? state = null,
        SyncEngine? engine = null,
        Action? openSources = null,
        SettingsService? settings = null,
        Action? openSettings = null,
        ITaskChangeService? changes = null,
        ISearchService? search = null,
        SavedFilterStore? savedFilters = null,
        UpdateBannerViewModel? update = null,
        OnboardingViewModel? onboarding = null,
        RecentCommands? recent = null)
    {
        _recent = recent;
        _searchService = search;
        Palette = new PaletteViewModel(FindPaletteResultsAsync, RememberCommandAsync);
        Update = update;
        Onboarding = onboarding ?? new OnboardingViewModel();
        _state = state;
        _changes = changes;
        if (changes is not null)
        {
            changes.Changed += OnTaskChanged;
        }

        _engine = engine;
        _openSources = openSources;
        _openSettings = openSettings;
        _settings = settings;
        if (settings is not null)
        {
            settings.Changed += OnSettingsChanged;
        }

        if (engine is not null)
        {
            engine.SourceSynced += OnSourceSynced;
            engine.StatusChanged += OnStatusChanged;
        }

        _agenda = agenda;
        _sources = sources;
        _taskDetails = taskDetails;
        _clock = clock;
        _zone = zone;
        _today = Today();
        CurrentDate = _today;
        _day = new DayViewModel(agenda);
        _week = new WeekViewModel(agenda);
        _month = new MonthViewModel(agenda, OpenDay);
        _upcoming = new UpcomingViewModel(agenda, () => _settings?.Current ?? new AppSettings(), OpenDay, OpenOverdueTasks);
        _taskList = taskList;
        _tasks = new TasksViewModel(taskList, clock, state, ToggleTaskAsync, savedFilters, ExistingCollectionsAsync);
        _inbox = new TasksViewModel(taskList, clock, state, ToggleTaskAsync, null, ExistingCollectionsAsync, isInbox: true);
        _search = search is null ? null : new SearchViewModel(search, clock, ShowInCalendarAsync, CloseSearch);
        Content = _day;

        // Rolls the "today" boundary over at midnight without the user having to refresh.
        _midnightTimer = clock.CreateTimer(_ => OnTick(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    /// <summary>The new-version banner, or null when update checks are not wired up.</summary>
    public UpdateBannerViewModel? Update { get; }

    /// <summary>The command palette (Ctrl+K).</summary>
    public PaletteViewModel Palette { get; }

    /// <summary>The welcome state and the first-run checklist.</summary>
    public OnboardingViewModel Onboarding { get; }

    public ObservableCollection<CollectionToggle> Collections { get; } = [];

    [ObservableProperty]
    public partial ViewMode Mode { get; set; } = ViewMode.Day;

    [ObservableProperty]
    public partial DateOnly CurrentDate { get; set; }

    [ObservableProperty]
    public partial ContentViewModel Content { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowEvents { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowTasks { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowCompleted { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string LastRefreshed { get; set; } = string.Empty;

    /// <summary>One line about all sources, such as "All sources up to date" or "1 source needs attention".</summary>
    [ObservableProperty]
    public partial string SyncSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasProblems { get; set; }

    /// <summary>"2 changes waiting" when completed or reopened tasks have not reached their source yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingText))]
    public partial string PendingText { get; set; } = string.Empty;

    public bool HasPendingText => PendingText.Length > 0;

    /// <summary>A short message at the top of the window, such as "Completed …" with an Undo button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string Notice { get; set; } = string.Empty;

    public bool HasNotice => Notice.Length > 0;

    [ObservableProperty]
    public partial bool CanUndo { get; set; }

    [ObservableProperty]
    public partial bool IsSyncing { get; set; }

    /// <summary>
    /// What the details pane shows, or null when it is closed. Any view model with a <c>DataTemplate</c> in
    /// <c>MainWindow.axaml</c> can be shown; see docs/design/details-pane.md.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailsOpen))]
    public partial object? SelectedDetails { get; set; }

    public bool IsDetailsOpen => SelectedDetails is not null;

    /// <summary>Width of the details pane. Set by the window when the user drags the splitter; remembered across restarts.</summary>
    [ObservableProperty]
    public partial double DetailsWidth { get; set; } = DetailsPaneWidth.Default;

    /// <summary>Remembers the width the user dragged the pane to. Out-of-range values are clamped.</summary>
    public void SetDetailsWidth(double width, double windowWidth)
    {
        var clamped = DetailsPaneWidth.Clamp(width, windowWidth);
        if (clamped == DetailsWidth)
        {
            return;
        }

        DetailsWidth = clamped;
        if (_state is not null && !_restoring)
        {
            _ = _state.SaveAsync("view.details", new DetailsState(clamped));
        }
    }

    /// <summary>Whether global search is shown in place of the current view.</summary>
    public bool IsSearching => Content is SearchViewModel;

    /// <summary>Whether search is available (it needs the search service).</summary>
    public bool CanSearch => _search is not null;

    public bool IsDay => Mode == ViewMode.Day;

    public bool IsWeek => Mode == ViewMode.Week;

    public bool IsMonth => Mode == ViewMode.Month;

    public bool IsUpcoming => Mode == ViewMode.Upcoming;

    public bool IsTasks => Mode == ViewMode.Tasks;

    public bool IsInbox => Mode == ViewMode.Inbox;

    /// <summary>Number of open tasks without a date, shown on the Inbox entry of the view switcher.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InboxLabel))]
    public partial int InboxCount { get; set; }

    public string InboxLabel => InboxCount > 0 ? $"Inbox ({InboxCount})" : "Inbox";

    /// <summary>Whether previous/next make sense for the current view.</summary>
    public bool CanNavigate => !IsSearching && Mode is ViewMode.Day or ViewMode.Week or ViewMode.Month;

    /// <summary>Week view: hide Saturday and Sunday.</summary>
    public bool HideWeekends
    {
        get => _week.HideWeekends;
        set
        {
            _week.HideWeekends = value;
            OnPropertyChanged();
            SaveState();
        }
    }

    private DayOfWeek FirstDayOfWeek => _settings?.FirstDayOfWeek ?? WeekStart.Resolve(WeekStartSetting.System, CultureInfo.CurrentCulture);

    partial void OnModeChanged(ViewMode value)
    {
        SaveState();
        CloseDetailsPane();
        Content = ContentFor(value);
        OnPropertyChanged(nameof(IsDay));
        OnPropertyChanged(nameof(IsWeek));
        OnPropertyChanged(nameof(IsMonth));
        OnPropertyChanged(nameof(IsUpcoming));
        OnPropertyChanged(nameof(IsTasks));
        OnPropertyChanged(nameof(IsInbox));
        OnPropertyChanged(nameof(CanNavigate));
        _ = ReloadAsync();
    }

    private async Task<IReadOnlySet<CollectionRef>> ExistingCollectionsAsync() =>
        (await _sources.GetCollectionsAsync()).Select(c => new CollectionRef(c.SourceId, c.Id)).ToHashSet();

    private ContentViewModel ContentFor(ViewMode mode) => mode switch
    {
        ViewMode.Day => _day,
        ViewMode.Week => _week,
        ViewMode.Month => _month,
        ViewMode.Upcoming => _upcoming,
        ViewMode.Inbox => _inbox,
        _ => _tasks,
    };

    partial void OnContentChanged(ContentViewModel value)
    {
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(CanNavigate));
    }

    partial void OnCurrentDateChanged(DateOnly value)
    {
        CloseDetailsPane();
        _ = ReloadAsync();
    }

    partial void OnShowEventsChanged(bool value)
    {
        SaveState();
        _ = ReloadAsync();
    }

    partial void OnShowTasksChanged(bool value)
    {
        SaveState();
        _ = ReloadAsync();
    }

    partial void OnShowCompletedChanged(bool value)
    {
        SaveState();
        _ = ReloadAsync();
    }

    [RelayCommand]
    private void SetMode(ViewMode mode)
    {
        // Choosing the view that is already selected leaves search and returns to it.
        if (mode == Mode)
        {
            CloseSearch();
        }
        else
        {
            Mode = mode;
        }
    }

    /// <summary>Shows global search in place of the current view (Ctrl+F, Cmd+F), or moves focus to its box if it is already shown.</summary>
    [RelayCommand]
    private void OpenSearch()
    {
        if (_search is null)
        {
            return;
        }

        if (!IsSearching)
        {
            CloseDetailsPane();
            Content = _search;
            _ = ReloadAsync();
        }

        _search.RequestFocus();
    }

    /// <summary>Leaves global search and returns to the view that was selected.</summary>
    public void CloseSearch()
    {
        if (!IsSearching)
        {
            return;
        }

        CloseDetailsPane();
        Content = ContentFor(Mode);
        _ = ReloadAsync();
    }

    /// <summary>Shows the details of an event found by search, as it is on its day. Read-only.</summary>
    public async Task ShowEventAsync(EventHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(hit.Start, _zone).DateTime);
        var entries = await _agenda.GetEntriesAsync(new ViewQuery(day, day.AddDays(1), _zone, new ViewFilter()));
        if (entries.OfType<EventEntry>().FirstOrDefault(e => e.Key.Master == hit.Event.Key.Master && e.Start == hit.Start) is { } entry)
        {
            await ShowDetailsAsync(entry);
        }
    }

    // "Show in calendar" on a search result: the day view on the event's date, with its details open.
    private async Task ShowInCalendarAsync(EventHit hit)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(hit.Start, _zone).DateTime);
        CloseSearch();
        Mode = ViewMode.Day;
        CurrentDate = day;
        await ShowEventAsync(hit);
    }

    /// <summary>Opens the command palette (Ctrl+K, Cmd+K).</summary>
    [RelayCommand]
    private void OpenPalette() => Palette.Open();

    private Task RememberCommandAsync(string id) => _recent?.RecordAsync(id) ?? Task.CompletedTask;

    // Everything the palette can run that does not depend on what was typed. Ids are stored, so never rename one.
    private IEnumerable<PaletteCommand> StaticCommands()
    {
        PaletteCommand View(string id, string title, ViewMode mode, string? keywords, string key) =>
            new($"view.{id}", title, () => SetModeCommand.Execute(mode), Keywords: keywords, Detail: $"Key {key}");

        yield return View("day", "Day view", ViewMode.Day, "calendar", "D");
        yield return View("week", "Week view", ViewMode.Week, "calendar", "W");
        yield return View("month", "Month view", ViewMode.Month, "calendar", "M");
        yield return View("upcoming", "Upcoming view", ViewMode.Upcoming, "agenda coming up", "U");
        yield return View("inbox", "Inbox view", ViewMode.Inbox, "undated tasks", "I");
        yield return View("tasks", "All tasks view", ViewMode.Tasks, "list", "A");
        yield return new PaletteCommand("go.today", "Go to today", () => GoToDate(Today()), Keywords: "now", Detail: "Key T");
        yield return new PaletteCommand("refresh", "Refresh all", () => _ = RefreshAsync(), Keywords: "sync reload", Detail: "Key R");
        yield return new PaletteCommand("settings", "Open Settings", () => OpenSettings(), Keywords: "preferences options");
        yield return new PaletteCommand("sources", "Open Sources", () => OpenSources(), Keywords: "accounts providers connections");
        if (CanSearch)
        {
            yield return new PaletteCommand("search", "Search", () => OpenSearch(), Keywords: "find", Detail: "Ctrl+F");
        }

        if (ToggleCompactWindow is { } toggle)
        {
            yield return new PaletteCommand("compact", "Show or hide the compact window", toggle, Keywords: "mini widget", Detail: "Ctrl+Shift+U");
        }
    }

    private void GoToDate(DateOnly day)
    {
        SetModeCommand.Execute(ViewMode.Day);
        CurrentDate = day;
    }

    // The palette's results for what was typed: commands, a date, saved filters, sources and a few found items, in that order.
    private async Task<IReadOnlyList<PaletteCommand>> FindPaletteResultsAsync(string query, CancellationToken cancellationToken)
    {
        var recent = _recent is null ? [] : await _recent.LoadAsync(cancellationToken);
        var results = new List<PaletteCommand>();
        results.AddRange(CommandCatalog.Rank(StaticCommands(), query, recent));
        if (string.IsNullOrWhiteSpace(query))
        {
            return results;
        }

        if (DateExpressionParser.Parse(query, Today(), FirstDayOfWeek, CultureInfo.CurrentCulture) is { } date)
        {
            results.Add(new PaletteCommand(
                "date",
                "Go to " + date.ToString("dddd d MMMM yyyy", CultureInfo.CurrentCulture),
                () => GoToDate(date),
                PaletteGroup.Date));
        }

        var filters = _tasks.SavedFilters.Select(f => new PaletteCommand(
            "filter." + f.Name,
            f.Name,
            () =>
            {
                SetModeCommand.Execute(ViewMode.Tasks);
                f.ApplyCommand.Execute(null);
            },
            PaletteGroup.SavedFilter,
            Detail: "Saved filter"));
        results.AddRange(CommandCatalog.Rank(filters, query));

        var sources = (await _sources.GetSourcesAsync(cancellationToken)).Select(s => new PaletteCommand(
            "source." + s.Id,
            s.DisplayName,
            () => OpenSources(),
            PaletteGroup.Source,
            Keywords: s.Kind,
            Detail: "Source"));
        results.AddRange(CommandCatalog.Rank(sources, query));

        if (_searchService is not null)
        {
            var found = await _searchService.SearchAsync(new SearchQuery(query, Limit: _paletteItemLimit), _zone, cancellationToken);
            var events = found.Events.Select(hit => new PaletteCommand(
                "event." + hit.Event.Key,
                string.IsNullOrWhiteSpace(hit.Event.Title) ? "(no title)" : hit.Event.Title,
                () => _ = ShowInCalendarAsync(hit),
                PaletteGroup.Item,
                Detail: "Event, " + TimeZoneInfo.ConvertTime(hit.Start, _zone).ToString("ddd d MMM", CultureInfo.CurrentCulture))).ToList();
            var tasks = found.Tasks.Select(hit => new PaletteCommand(
                "task." + hit.Task.Key,
                string.IsNullOrWhiteSpace(hit.Task.Title) ? "(no title)" : hit.Task.Title,
                () => _ = ShowTaskDetailsAsync(hit.Task.Key),
                PaletteGroup.Item,
                Detail: "Task, " + hit.CollectionName)).ToList();

            // Take turns, so five events cannot hide every task (or the other way round); each kind keeps its own order.
            var items = new List<PaletteCommand>();
            for (var i = 0; i < Math.Max(events.Count, tasks.Count); i++)
            {
                items.AddRange(events.Skip(i).Take(1));
                items.AddRange(tasks.Skip(i).Take(1));
            }

            results.AddRange(items.Take(_paletteItemLimit));
        }

        return results;
    }

    [RelayCommand]
    private void GoToday() => CurrentDate = Today();

    [RelayCommand]
    private void Previous() => Step(-1);

    [RelayCommand]
    private void Next() => Step(1);

    [RelayCommand]
    private void LoadMore()
    {
        _upcoming.LoadMore();
        _ = ReloadAsync();
    }

    /// <summary>Refresh: syncs every source (when there is an engine) and then re-queries the view.</summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (_engine is not null)
        {
            await _engine.SyncAllAsync();
        }

        await ReloadAsync();
    }

    /// <summary>"2 conflicts this week", shown next to the navigation; empty when nothing overlaps or highlighting is off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConflicts))]
    public partial string ConflictText { get; set; } = string.Empty;

    public bool HasConflicts => ConflictText.Length > 0;

    private ConflictOptions? ConflictOptionsNow() =>
        _settings is null || _settings.Current.HighlightConflicts ? new ConflictOptions(_settings?.Current.CountAllDayBusy ?? false) : null;

    private void UpdateConflicts()
    {
        var count = Content.Conflicts.Count;
        var scope = Content switch
        {
            DayViewModel => "on this day",
            WeekViewModel => "this week",
            MonthViewModel => "this month",
            UpcomingViewModel => "coming up",
            _ => string.Empty,
        };
        ConflictText = count == 0 || scope.Length == 0 ? string.Empty : $"{count} conflict{(count == 1 ? string.Empty : "s")} {scope}";
    }

    /// <summary>Opens the first conflict of the current view: its day, with the first event's details.</summary>
    [RelayCommand]
    private async Task OpenConflictAsync()
    {
        if (Content.Conflicts.Groups.Count == 0)
        {
            return;
        }

        var entry = Content.Conflicts.Groups[0].Entries[0];
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(entry.Start, _zone).DateTime);
        Mode = ViewMode.Day;
        CurrentDate = day;
        await ShowDetailsAsync(entry);
    }

    [RelayCommand]
    private void OpenSources() => _openSources?.Invoke();

    [RelayCommand]
    private void OpenSettings() => _openSettings?.Invoke();

    [RelayCommand]
    private void CloseDetails() => CloseDetailsPane();

    private void CloseDetailsPane()
    {
        // Also cancels a task details load that is still in flight, so it cannot reopen the pane.
        _detailsRequest++;
        SelectedDetails = null;
    }

    /// <summary>Shows the details pane for a calendar entry as it is now. Read-only.</summary>
    public async Task ShowDetailsAsync(AgendaEntry entry)
    {
        if (entry is TaskEntry)
        {
            await ShowTaskDetailsAsync(entry.Key);
            return;
        }

        var sources = await _sources.GetSourcesAsync();
        var sourceName = sources.FirstOrDefault(s => s.Id == entry.Key.SourceId)?.DisplayName;
        SelectedDetails = new CalendarEntryDetailsViewModel(
            EntryDetailsBuilder.Create(entry, _zone, sourceName),
            await OverlapsOfAsync(entry),
            ShowDetailsAsync,
            _zone,
            await EventActionsAsync(entry));
    }

    // Moving is offered for an event whose calendar allows changes and that EventReschedule accepts; otherwise the pane says why.
    private async Task<EventActions?> EventActionsAsync(AgendaEntry entry)
    {
        if (_changes is null || entry is not EventEntry { Occurrence: var occurrence })
        {
            return null;
        }

        var ev = occurrence.Event;
        var snapshot = await _changes.GetSnapshotAsync();
        if (!snapshot.CanChange(ev.Key))
        {
            return null;
        }

        var why = EventReschedule.WhyNot(ev);
        var start = TimeZoneInfo.ConvertTime(entry.Start, _zone);
        var others = ev.Attendees.Any(a => !a.IsSelf) || ev.AttendeeCount > ev.Attendees.Count;
        var key = EventReschedule.KeyOf(occurrence, _zone);
        var repeats = ev.Recurrence is not null || ev.Key.IsOverride;
        var note = why ?? (repeats ? "Only this one is moved; the other events in the series stay as they are." : others ? "Moving this event sends an update to its attendees." : null);
        return new EventActions(
            why is null,
            note,
            DateOnly.FromDateTime(start.DateTime),
            occurrence.Time is TimedEvent ? TimeOnly.FromDateTime(start.DateTime) : null,
            (day, time) => RescheduleEventAsync(ev, day, time, key, occurrence.Time));
    }

    /// <summary>Moves an event: queued, shown at once, sent on the next sync. Undo moves it back for a few seconds.</summary>
    public async Task RescheduleEventAsync(CalendarEvent ev, DateOnly day, TimeOnly? time, ItemKey? key = null, EventTime? shownTime = null)
    {
        if (_changes is null)
        {
            return;
        }

        // For one occurrence of a series the key names the series and the occurrence, and the time is that occurrence's.
        key ??= ev.Key;
        var before = shownTime ?? ev.Time;
        var moved = EventReschedule.Move(before, day, time, _zone);
        if (moved == before)
        {
            return;
        }

        try
        {
            await _changes.RescheduleAsync(key, moved, ChangePayload.VersionOf(ev));
        }
        catch (InvalidOperationException)
        {
            ShowNotice("This source does not allow changes. Switch it on in Sources.", null);
            return;
        }

        CloseDetailsPane();
        var title = string.IsNullOrWhiteSpace(ev.Title) ? "(no title)" : ev.Title;

        // Undo is a move back that is allowed to overwrite: the source was last changed by this app.
        ShowNotice($"Moved \"{title}\".", () => _changes.RescheduleAsync(key, before, null));
    }

    /// <summary>Sets or clears a task's due date (a timed due keeps its time of day). Undo restores the old value for a few seconds.</summary>
    public async Task SetTaskDueAsync(ItemKey key, DateOnly? day, string title)
    {
        if (_changes is null)
        {
            return;
        }

        var before = (await _taskDetails.GetAsync(key, _zone))?.Task.Due;
        TaskDue? after = day is { } d ? EventReschedule.MoveDue(before, d, _zone) : null;
        if (after == before)
        {
            return;
        }

        try
        {
            await _changes.SetDueAsync(key, after);
        }
        catch (InvalidOperationException)
        {
            ShowNotice("This source does not allow changes. Switch it on in Sources.", null);
            return;
        }

        ShowNotice(
            day is { } shown ? $"Due date of \"{title}\" set to {shown.ToString("ddd d MMM", System.Globalization.CultureInfo.CurrentCulture)}." : $"Due date of \"{title}\" cleared.",
            () => _changes.SetDueAsync(key, before));
    }

    // The events that overlap this one, found the same way the views find them (docs/design/conflict-highlight.md).
    private async Task<IReadOnlyList<EventEntry>> OverlapsOfAsync(AgendaEntry entry)
    {
        if (entry is not EventEntry || ConflictOptionsNow() is not { } options)
        {
            return [];
        }

        var entries = await _agenda.GetEntriesAsync(new ViewQuery(entry.FirstDay, entry.LastDayExclusive, _zone, new ViewFilter(ShowEvents: true, ShowTasks: false)));
        return ConflictFinder.Find(entries, options).OverlapsWith(entry);
    }

    /// <summary>Shows the details pane for a task as it is now, or closes it if the task is no longer cached. Read-only.</summary>
    public async Task ShowTaskDetailsAsync(ItemKey key)
    {
        var request = ++_detailsRequest;
        var details = await _taskDetails.GetAsync(key, _zone);
        if (request != _detailsRequest)
        {
            // A newer click superseded this one while it was loading.
            return;
        }

        SelectedDetails = details is null
            ? null
            : new TaskDetailsViewModel(
                TaskDetailsBuilder.Create(details, _zone),
                ShowTaskDetailsAsync,
                new TaskActions(ToggleTaskAsync, RetryChangeAsync, DiscardChangeAsync, SetTaskDueAsync));
    }

    /// <summary>
    /// Completes or reopens a task: the change is queued and shown at once, and sent on the source's next sync.
    /// A completed task that does not repeat can be undone for a few seconds.
    /// </summary>
    public async Task ToggleTaskAsync(ItemKey key, bool complete, bool recurring, string title)
    {
        if (_changes is null)
        {
            return;
        }

        try
        {
            if (complete)
            {
                await _changes.CompleteAsync(key);
            }
            else
            {
                await _changes.ReopenAsync(key);
            }
        }
        catch (InvalidOperationException)
        {
            ShowNotice("This source does not allow changes. Switch it on in Sources.", null);
            return;
        }

        if (complete)
        {
            ShowNotice(
                recurring ? $"Completed \"{title}\". It repeats, so it returns with its next date after the next sync." : $"Completed \"{title}\".",
                recurring ? null : () => _changes.ReopenAsync(key));
        }
        else
        {
            ClearNotice();
        }
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (_undo is { } undo)
        {
            ClearNotice();
            await undo();
        }
    }

    [RelayCommand]
    private void DismissNotice() => ClearNotice();

    private void ShowNotice(string text, Func<Task>? undo)
    {
        var version = ++_noticeVersion;
        _undo = undo;
        CanUndo = undo is not null;
        Notice = text;
        _ = HideNoticeLaterAsync(version);
    }

    private async Task HideNoticeLaterAsync(int version)
    {
        await Task.Delay(TimeSpan.FromSeconds(8), _clock);
        if (version == _noticeVersion)
        {
            ClearNotice();
        }
    }

    private void ClearNotice()
    {
        _noticeVersion++;
        _undo = null;
        CanUndo = false;
        Notice = string.Empty;
    }

    private Task RetryChangeAsync(Guid id) => _changes?.RetryAsync(id) ?? Task.CompletedTask;

    private Task DiscardChangeAsync(Guid id) => _changes?.DiscardAsync(id) ?? Task.CompletedTask;

    // The queue changed (from any thread): show the new state everywhere, including an open details pane.
    private void OnTaskChanged(object? sender, TaskChangeEventArgs e) =>
        Dispatcher.UIThread.Post(async () =>
        {
            await ReloadAsync();
            await RefreshPendingTextAsync();
            if (SelectedDetails is TaskDetailsViewModel open)
            {
                await ShowTaskDetailsAsync(open.Key);
            }
        });

    private async Task RefreshPendingTextAsync()
    {
        if (_changes is null)
        {
            return;
        }

        var snapshot = await _changes.GetSnapshotAsync();
        var queued = snapshot.QueuedCount;
        var failed = snapshot.FailedCount;
        PendingText = (queued, failed) switch
        {
            (0, 0) => string.Empty,
            (_, 0) => queued == 1 ? "1 change waiting" : $"{queued} changes waiting",
            (0, _) => failed == 1 ? "1 change failed" : $"{failed} changes failed",
            _ => $"{queued} waiting, {failed} failed",
        };
    }

    /// <summary>Shows the item a reminder is about: the task's details, or the event's day with its details open.</summary>
    public async Task OpenReminderAsync(Reminder reminder)
    {
        ArgumentNullException.ThrowIfNull(reminder);
        switch (reminder.Kind)
        {
            case ReminderKind.TaskDue:
                await ShowTaskDetailsAsync(reminder.Key);
                break;
            case ReminderKind.EventStart:
                var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(reminder.Occurrence, _zone).DateTime);
                Mode = ViewMode.Day;
                CurrentDate = day;
                var entries = await _agenda.GetEntriesAsync(new ViewQuery(day, day.AddDays(1), _zone, new ViewFilter()));
                if (entries.OfType<EventEntry>().FirstOrDefault(e => e.Key == reminder.Key && e.Start == reminder.Occurrence) is { } entry)
                {
                    await ShowDetailsAsync(entry);
                }

                break;
        }
    }

    /// <summary>Loads collections and the first view. Call once after the window is shown.</summary>
    public async Task InitializeAsync()
    {
        await RestoreStateAsync();
        await LoadCollectionsAsync();
        if (_engine is not null)
        {
            foreach (var status in await _engine.GetStatusesAsync())
            {
                _statuses[status.SourceId] = status;
            }

            UpdateSummary();
        }

        await RefreshPendingTextAsync();
        await ReloadAsync();
    }

    public void Dispose()
    {
        if (_settings is not null)
        {
            _settings.Changed -= OnSettingsChanged;
        }

        if (_changes is not null)
        {
            _changes.Changed -= OnTaskChanged;
        }

        if (_engine is not null)
        {
            _engine.SourceSynced -= OnSourceSynced;
            _engine.StatusChanged -= OnStatusChanged;
        }

        Update?.Dispose();
        _midnightTimer.Dispose();
        _tasks.Dispose();
        _inbox.Dispose();
        _search?.Dispose();
        Palette.Dispose();
        _loading?.Cancel();
        _loading?.Dispose();
    }

    private async Task RestoreStateAsync()
    {
        if (_state is null)
        {
            return;
        }

        await _tasks.RestoreAsync();
        await _inbox.RestoreAsync();
        if (await _state.LoadAsync<DetailsState>("view.details") is { } details)
        {
            DetailsWidth = DetailsPaneWidth.Clamp(details.Width);
        }

        if (await _state.LoadAsync<ShellState>("view.shell") is not { } saved)
        {
            return;
        }

        _restoring = true;
        try
        {
            ShowEvents = saved.ShowEvents;
            ShowTasks = saved.ShowTasks;
            ShowCompleted = saved.ShowCompleted;
            HideWeekends = saved.HideWeekends;
            if (Enum.TryParse<ViewMode>(saved.Mode, out var mode))
            {
                Mode = mode;
            }
        }
        finally
        {
            _restoring = false;
        }
    }

    private void SaveState()
    {
        if (_state is null || _restoring)
        {
            return;
        }

        _ = _state.SaveAsync("view.shell", new ShellState(Mode.ToString(), ShowEvents, ShowTasks, ShowCompleted, HideWeekends));
    }

    /// <summary>Re-reads collections and the current view after the user changed a collection's visibility or colour.</summary>
    public async Task OnCollectionsChangedAsync()
    {
        await LoadCollectionsAsync();
        await ReloadAsync();
    }

    // Sync events arrive on background threads and often in bursts (one per source), so they are coalesced.
    private void OnSourceSynced(object? sender, SourceSyncedEventArgs e)
    {
        if (Interlocked.Exchange(ref _reloadScheduled, 1) == 1)
        {
            return;
        }

        Dispatcher.UIThread.Post(async () =>
        {
            Interlocked.Exchange(ref _reloadScheduled, 0);
            await LoadCollectionsAsync();
            await RefreshPendingTextAsync();
            await ReloadAsync();
        });
    }

    private void OnSettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            _ = ReloadAsync();
            _ = RefreshOnboardingAsync();
        });

    private void OnStatusChanged(object? sender, SourceStatus status) =>
        Dispatcher.UIThread.Post(() =>
        {
            _statuses[status.SourceId] = status;
            UpdateSummary();
            _ = RefreshPendingTextAsync();
            _ = RefreshOnboardingAsync();
        });

    private void UpdateSummary()
    {
        var all = _statuses.Values.ToList();
        var attention = all.Count(s => s.Kind is SourceStatusKind.NeedsAttention);
        var errors = all.Count(s => s.Kind is SourceStatusKind.Error);
        var offline = all.Count(s => s.Kind is SourceStatusKind.Offline);
        IsSyncing = all.Any(s => s.Kind == SourceStatusKind.Syncing);
        HasProblems = attention + errors + offline > 0;
        SyncSummary = IsSyncing ? "Syncing…"
            : attention > 0 ? $"{attention} source{(attention == 1 ? string.Empty : "s")} need{(attention == 1 ? "s" : string.Empty)} attention"
            : errors > 0 ? $"{errors} source{(errors == 1 ? string.Empty : "s")} failed to sync"
            : offline > 0 ? "Offline: showing saved data"
            : all.Count == 0 ? "No sources"
            : "All sources up to date";
    }

    private void OpenDay(DateOnly day)
    {
        CurrentDate = day;
        Mode = ViewMode.Day;
    }

    /// <summary>Shows or hides the compact upcoming window; set by the app once the window service exists.</summary>
    public Action? ToggleCompactWindow { get; set; }

    /// <summary>Opens the main view on an entry from the compact window: a task's details, or the event's day with its details.</summary>
    public async Task OpenEntryAsync(AgendaEntry entry, DateOnly day)
    {
        if (entry is TaskEntry)
        {
            await ShowTaskDetailsAsync(entry.Key);
            return;
        }

        Mode = ViewMode.Day;
        CurrentDate = day;
        await ShowDetailsAsync(entry);
    }

    /// <summary>Opens the All tasks view limited to overdue tasks.</summary>
    public void ShowOverdueTasks() => OpenOverdueTasks();

    private void OpenOverdueTasks()
    {
        _tasks.Due = TasksViewModel.DueChoices.First(c => c.Value == DueOption.Overdue);
        Mode = ViewMode.Tasks;
    }

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), _zone).DateTime);

    private void OnTick()
    {
        var today = Today();
        if (today == _today)
        {
            return;
        }

        // Keep following "today" if the user was looking at it.
        var wasToday = CurrentDate == _today;
        _today = today;
        if (wasToday)
        {
            CurrentDate = today;
        }
        else
        {
            _ = ReloadAsync();
        }
    }

    private void Step(int direction)
    {
        CurrentDate = Mode switch
        {
            ViewMode.Day => CurrentDate.AddDays(direction),
            ViewMode.Week => CurrentDate.AddDays(7 * direction),
            ViewMode.Month => CurrentDate.AddMonths(direction),
            _ => CurrentDate,
        };
    }

    private async Task LoadCollectionsAsync()
    {
        var collections = await _sources.GetCollectionsAsync();
        Collections.Clear();
        foreach (var c in collections.OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            Collections.Add(new CollectionToggle(c, _sources, ReloadAsync));
        }

        await RefreshOnboardingAsync();
    }

    // Welcome state and checklist follow the source list, the sync statuses and the settings (docs/design/first-run-onboarding.md).
    private async Task RefreshOnboardingAsync()
    {
        if (_settings is null)
        {
            return;
        }

        var wasPending = Onboarding.IsFirstSyncPending;
        Onboarding.Apply(OnboardingState.Compute(await _sources.GetSourcesAsync(), [.. _statuses.Values], _settings.Current));
        if (wasPending && !Onboarding.IsFirstSyncPending)
        {
            // The first sync ended, so "waiting for the first sync" must go from the empty views.
            _ = ReloadAsync();
        }
    }

    private async Task ReloadAsync()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        var cts = _loading = new CancellationTokenSource();
        var now = _clock.GetUtcNow();
        var culture = CultureInfo.CurrentCulture;
        Title = FormatTitle(culture);

        var context = new ViewContext(CurrentDate, new ViewFilter(ShowEvents, ShowTasks, ShowCompleted), now, _zone, FirstDayOfWeek, ConflictOptionsNow(), FirstSyncRunning: Onboarding.IsFirstSyncPending);
        IsLoading = true;
        try
        {
            await Content.LoadAsync(context, cts.Token);
            UpdateConflicts();
            InboxCount = await _taskList.CountAsync(TaskFilter.Inbox, _zone, cts.Token);
            LastRefreshed = $"Updated {TimeZoneInfo.ConvertTime(now, _zone).ToString("t", culture)}";
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request.
        }
        finally
        {
            if (!cts.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    private string FormatTitle(CultureInfo culture)
    {
        if (IsSearching)
        {
            return "Search";
        }

        switch (Mode)
        {
            case ViewMode.Day:
                return CurrentDate.ToString("D", culture);
            case ViewMode.Week:
                var start = WeekLayout.StartOfWeek(CurrentDate, FirstDayOfWeek);
                var end = start.AddDays(6);
                return start.Month == end.Month
                    ? $"{start.Day}–{end.ToString("d MMM yyyy", culture)}"
                    : $"{start.ToString("d MMM", culture)} – {end.ToString("d MMM yyyy", culture)}";
            case ViewMode.Month:
                return CurrentDate.ToString("MMMM yyyy", culture);
            case ViewMode.Upcoming:
                return "Upcoming";
            case ViewMode.Inbox:
                return "Inbox";
            default:
                return "All tasks";
        }
    }
}
