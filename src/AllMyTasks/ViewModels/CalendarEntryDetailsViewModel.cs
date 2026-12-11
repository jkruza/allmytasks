using AllMyTasks.Core.Notes;
using AllMyTasks.Core.Views;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AllMyTasks.ViewModels;

/// <summary>An event that overlaps the one shown: its title and time, and a command that opens it.</summary>
public sealed record OverlapLine(string Title, string TimeText, System.Windows.Input.ICommand OpenCommand);

/// <summary>
/// What the details pane can do to an event: move it. <paramref name="Reschedule"/> takes the new day and, for a timed event, the new start time.
/// </summary>
/// <param name="CanReschedule">The source allows changes and the event may be moved (see <c>EventReschedule.WhyNot</c>).</param>
/// <param name="Note">Why it cannot be moved, or a note on what moving does (attendees are told); null when there is nothing to say.</param>
/// <param name="Day">The day the event starts, in the display zone.</param>
/// <param name="Time">The start time in the display zone; null for an all-day event.</param>
public sealed record EventActions(bool CanReschedule, string? Note, DateOnly Day, TimeOnly? Time, Func<DateOnly, TimeOnly?, Task> Reschedule);

/// <summary>Details of one calendar entry, shown in the details pane, with a way to move the event when its source allows.</summary>
public sealed partial class CalendarEntryDetailsViewModel : ViewModelBase
{
    public CalendarEntryDetailsViewModel(
        EntryDetails details,
        IReadOnlyList<EventEntry>? overlaps = null,
        Func<AgendaEntry, Task>? open = null,
        TimeZoneInfo? zone = null,
        EventActions? actions = null)
    {
        CanReschedule = actions is { CanReschedule: true };
        RescheduleNote = actions?.Note ?? string.Empty;
        IsTimed = actions?.Time is not null;
        _pickedDay = actions is null ? null : actions.Day.ToDateTime(TimeOnly.MinValue);
        _pickedTime = actions?.Time?.ToTimeSpan();
        RescheduleCommand = new AsyncRelayCommand(
            () => actions is not null && _pickedDay is { } day
                ? actions.Reschedule(DateOnly.FromDateTime(day), IsTimed && _pickedTime is { } time ? TimeOnly.FromTimeSpan(time) : null)
                : Task.CompletedTask);
        Overlaps = [.. (overlaps ?? []).Select(o => new OverlapLine(
            string.IsNullOrWhiteSpace(o.Title) ? "(no title)" : o.Title,
            o.TimeRangeText(zone ?? TimeZoneInfo.Local),
            new RelayCommand(() => _ = open?.Invoke(o))))];
        Title = details.Title;
        IsTask = details.IsTask;
        Accent = Brush.Parse(details.AccentColor);
        Rows = details.Rows;
        Link = details.Link;
        Description = details.Description;
        DescriptionDocument = NoteFormatter.Format(details.Description);
        _details = details;
        MeetingUrl = details.MeetingUrl;
        MeetingLabel = details.MeetingLabel;
        MeetingHost = details.MeetingHost;
    }

    private readonly EntryDetails _details;
    private DateTime? _pickedDay;
    private TimeSpan? _pickedTime;

    /// <summary>Whether the pane offers to move the event.</summary>
    public bool CanReschedule { get; }

    /// <summary>Why the event cannot be moved, or what moving it does; empty when there is nothing to say.</summary>
    public string RescheduleNote { get; }

    public bool HasRescheduleNote => RescheduleNote.Length > 0;

    /// <summary>False for an all-day event, which has no start time to pick.</summary>
    public bool IsTimed { get; }

    public DateTime? PickedDay
    {
        get => _pickedDay;
        set => SetProperty(ref _pickedDay, value);
    }

    public TimeSpan? PickedTime
    {
        get => _pickedTime;
        set => SetProperty(ref _pickedTime, value);
    }

    public System.Windows.Input.ICommand RescheduleCommand { get; }

    /// <summary>The other events that overlap this one; each opens its own details.</summary>
    public IReadOnlyList<OverlapLine> Overlaps { get; }

    public bool HasOverlaps => Overlaps.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisiblePeople), nameof(CanShowAll))]
    public partial bool ShowAllPeople { get; set; }

    /// <summary>The online meeting link; always <c>https</c> (Core drops anything else). Opened only when the user clicks Join.</summary>
    public Uri? MeetingUrl { get; }

    public string? MeetingLabel { get; }

    public string? MeetingHost { get; }

    public bool HasMeeting => MeetingUrl is not null;

    public IReadOnlyList<PersonLine> VisiblePeople => _details.VisiblePeople(ShowAllPeople);

    public bool HasPeople => _details.People.Count > 0;

    public bool CanShowAll => !ShowAllPeople && _details.People.Count > EntryDetails.CollapsedCount;

    public string ShowAllText => $"Show all ({_details.People.Count})";

    public bool HasMoreAttendees => _details.MoreAttendees > 0;

    public string MoreAttendeesText => $"and {_details.MoreAttendees} more";

    [RelayCommand]
    private void ShowAll() => ShowAllPeople = true;

    public string Title { get; }

    public bool IsTask { get; }

    public IBrush Accent { get; }

    public IReadOnlyList<DetailRow> Rows { get; }

    public Uri? Link { get; }

    public string? Description { get; }

    /// <summary>The description with Markdown or HTML turned into whitelisted blocks; see formatted-notes.md.</summary>
    public NoteDocument DescriptionDocument { get; }

    public bool HasLink => Link is not null;

    /// <summary>The address, shown only as the tooltip of Open link.</summary>
    public string? LinkTooltip => Link?.AbsoluteUri;

    /// <summary>The meeting address, shown only as the tooltip of Join.</summary>
    public string? MeetingTooltip => MeetingUrl?.AbsoluteUri;

    public bool HasDescription => DescriptionDocument.Blocks.Count > 0;

    public string AutomationName => $"Details for {Title}";
}
