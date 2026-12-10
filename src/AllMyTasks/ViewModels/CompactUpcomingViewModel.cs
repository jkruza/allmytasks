using System.Collections.ObjectModel;
using AllMyTasks.Core.Views;
using AllMyTasks.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AllMyTasks.ViewModels;

/// <summary>A row of the compact window: an entry plus the "Now" marker.</summary>
public sealed class CompactRowItem(CompactRow row, DateTimeOffset now, TimeZoneInfo zone) : EntryItem(row.Segment, now, zone)
{
    public bool IsNow { get; } = row.IsNow;

    public DateOnly Day { get; } = row.Segment.Day;
}

/// <summary>The next few entries in a small window (docs/design/compact-upcoming-window.md). Read-only.</summary>
public sealed partial class CompactUpcomingViewModel(
    IAgendaService agenda,
    SettingsService settings,
    TimeProvider clock,
    TimeZoneInfo zone,
    Func<AgendaEntry, DateOnly, Task> openEntry,
    Action openOverdue) : ViewModelBase
{
    private const int _days = 14;

    public ObservableCollection<CompactRowItem> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverdue))]
    public partial string OverdueText { get; set; } = string.Empty;

    public bool HasOverdue => OverdueText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore))]
    public partial string MoreText { get; set; } = string.Empty;

    public bool HasMore => MoreText.Length > 0;

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var query = new ViewQuery(today, today.AddDays(_days), zone, new ViewFilter(), IncludeOverdue: true);
        var entries = await agenda.GetEntriesAsync(query, cancellationToken);
        var compact = CompactUpcoming.Build(UpcomingList.Build(entries, now, zone, _days), now, settings.Current.CompactLimit);

        Items.Clear();
        foreach (var row in compact.Rows)
        {
            Items.Add(new CompactRowItem(row, now, zone));
        }

        OverdueText = compact.OverdueCount switch
        {
            0 => string.Empty,
            1 => "1 overdue task",
            var n => $"{n} overdue tasks",
        };
        MoreText = compact.MoreCount > 0 ? $"+{compact.MoreCount} more" : string.Empty;
        IsEmpty = compact.IsEmpty;
    }

    [RelayCommand]
    private Task OpenAsync(CompactRowItem? item) => item is null ? Task.CompletedTask : openEntry(item.Entry, item.Day);

    [RelayCommand]
    private void OpenOverdue() => openOverdue();
}
