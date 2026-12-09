using System.Globalization;
using AllMyTasks.Core.About;
using AllMyTasks.Core.Autostart;
using AllMyTasks.Core.Settings;
using AllMyTasks.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AllMyTasks.ViewModels;

/// <summary>One choice in the week start drop-down.</summary>
public sealed record WeekStartOption(WeekStartSetting Value, string Label);

/// <summary>One choice in the accent colour list. <see cref="Swatch"/> is null for the system accent, which has no fixed colour.</summary>
public sealed record AccentChoice(string Id, string Label, Avalonia.Media.IBrush? Swatch);

/// <summary>One choice in a drop-down of minutes.</summary>
public sealed record MinutesOption(int Minutes, string Label);

/// <summary>One choice in the time-of-day drop-down.</summary>
public sealed record TimeOption(TimeOnly Value, string Label);

/// <summary>The Settings dialog. Changes are applied and saved as they are made.</summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly SettingsService _settings;
    private readonly AutostartManager _autostart;
    // True while the properties are being set from stored settings or reverted, so setting them does not touch the OS.
    private bool _applying;

    /// <summary>Version, build and built-in client status shown on the About page.</summary>
    public AboutInfo About { get; }

    public SettingsViewModel(SettingsService settings, AutostartManager autostart, AboutInfo about)
    {
        About = about;
        _settings = settings;
        _autostart = autostart;
        var system = WeekStart.Resolve(WeekStartSetting.System, CultureInfo.CurrentCulture);
        WeekStartOptions =
        [
            new(WeekStartSetting.System, $"System default ({system})"),
            new(WeekStartSetting.Sunday, "Sunday"),
            new(WeekStartSetting.Monday, "Monday"),
        ];
        SelectedWeekStart = WeekStartOptions.First(o => o.Value == settings.Current.WeekStart);
        AccentOptions = [.. AccentColors.Options.Select(o => new AccentChoice(o.Id, o.Label, o.Hex is null ? null : Avalonia.Media.Brush.Parse(o.Hex)))];
        SelectedAccent = AccentOptions.First(o => o.Id == AccentColors.Normalize(settings.Current.Accent));
        CloseToTray = settings.Current.CloseToTray;
        _applying = true;
        LaunchAtLogin = settings.Current.LaunchAtLogin && autostart.IsSupported;
        StartInTrayAtLogin = settings.Current.StartInTrayAtLogin;
        _applying = false;
        AutostartMessage = autostart.UnsupportedReason;

        LeadOptions = MinutesChoices([0, 5, 10, 15, 30, 60], settings.Current.EventReminderMinutes, minutes => minutes == 0 ? "At the start" : $"{Minutes(minutes)} before");
        SnoozeOptions = MinutesChoices([5, 10, 15, 30, 60], settings.Current.SnoozeMinutes, Minutes);
        TaskTimeOptions = TimeChoices(settings.Current.DateOnlyTaskReminderTime);
        ShowWorkload = settings.Current.ShowWorkload;
        MeetingHourOptions = WithCurrent([3, 4, 5, 6, 7, 8, 10], settings.Current.WorkloadMeetingHours);
        TaskCountOptions = WithCurrent([4, 5, 6, 8, 10, 12, 15], settings.Current.WorkloadTasks);
        SelectedMeetingHours = settings.Current.WorkloadMeetingHours;
        SelectedTaskCount = settings.Current.WorkloadTasks;
        HideDuplicateEvents = settings.Current.HideDuplicateEvents;
        HideDuplicateTasks = settings.Current.HideDuplicateTasks;
        RemindersEnabled = settings.Current.RemindersEnabled;
        RemindAboutTasks = settings.Current.RemindAboutTasks;
        SelectedLead = LeadOptions.First(o => o.Minutes == settings.Current.EventReminderMinutes);
        SelectedSnooze = SnoozeOptions.First(o => o.Minutes == settings.Current.SnoozeMinutes);
        SelectedTaskTime = TaskTimeOptions.First(o => o.Value == settings.Current.DateOnlyTaskReminderTime);
        HighlightConflicts = settings.Current.HighlightConflicts;
        CountAllDayBusy = settings.Current.CountAllDayBusy;
        CheckForUpdates = settings.Current.CheckForUpdates;
        CompactLimitOptions = WithCurrent([4, 5, 6, 8, 10, 12, 15, 20], settings.Current.CompactLimit);
        SelectedCompactLimit = settings.Current.CompactLimit;
        CompactAlwaysOnTop = settings.Current.CompactAlwaysOnTop;
        CompactOpacityPercent = settings.Current.CompactOpacityPercent;
        CompactHideWhenMainFocused = settings.Current.CompactHideWhenMainFocused;
    }

    /// <summary>The small upcoming window (docs/design/compact-upcoming-window.md).</summary>
    public IReadOnlyList<int> CompactLimitOptions { get; }

    [ObservableProperty]
    public partial int SelectedCompactLimit { get; set; }

    partial void OnSelectedCompactLimitChanged(int value) =>
        _settings.Update(s => s with { CompactLimit = value });

    [ObservableProperty]
    public partial bool CompactAlwaysOnTop { get; set; }

    partial void OnCompactAlwaysOnTopChanged(bool value) =>
        _settings.Update(s => s with { CompactAlwaysOnTop = value });

    [ObservableProperty]
    public partial bool CompactHideWhenMainFocused { get; set; }

    partial void OnCompactHideWhenMainFocusedChanged(bool value) =>
        _settings.Update(s => s with { CompactHideWhenMainFocused = value });

    [ObservableProperty]
    public partial int CompactOpacityPercent { get; set; }

    partial void OnCompactOpacityPercentChanged(int value) =>
        _settings.Update(s => s with { CompactOpacityPercent = Math.Clamp(value, 40, 100) });

    /// <summary>The always-on-top option is a request; say so where the compositor decides (Linux Wayland).</summary>
    public static string CompactTopmostNote => OperatingSystem.IsLinux()
        ? "On Linux with Wayland the desktop decides whether a window stays on top, so this may have no effect."
        : "Keeps the small window above your other windows.";

    /// <summary>Mark events that overlap in time (docs/design/conflict-highlight.md).</summary>
    [ObservableProperty]
    public partial bool HighlightConflicts { get; set; }

    partial void OnHighlightConflictsChanged(bool value) =>
        _settings.Update(s => s with { HighlightConflicts = value });

    /// <summary>Also let busy all-day events take part in conflicts.</summary>
    [ObservableProperty]
    public partial bool CountAllDayBusy { get; set; }

    partial void OnCountAllDayBusyChanged(bool value) =>
        _settings.Update(s => s with { CountAllDayBusy = value });


    /// <summary>Whether the app may ask GitHub once a day for newer releases (docs/design/update-check.md).</summary>
    [ObservableProperty]
    public partial bool CheckForUpdates { get; set; }

    partial void OnCheckForUpdatesChanged(bool value) =>
        _settings.Update(s => s with { CheckForUpdates = value });

    public IReadOnlyList<MinutesOption> LeadOptions { get; }

    public IReadOnlyList<MinutesOption> SnoozeOptions { get; }

    public IReadOnlyList<TimeOption> TaskTimeOptions { get; }

    public IReadOnlyList<int> MeetingHourOptions { get; }

    public IReadOnlyList<int> TaskCountOptions { get; }

    [ObservableProperty]
    public partial bool ShowWorkload { get; set; }

    partial void OnShowWorkloadChanged(bool value) =>
        _settings.Update(s => s with { ShowWorkload = value });

    [ObservableProperty]
    public partial int SelectedMeetingHours { get; set; }

    partial void OnSelectedMeetingHoursChanged(int value) =>
        _settings.Update(s => s with { WorkloadMeetingHours = value });

    [ObservableProperty]
    public partial int SelectedTaskCount { get; set; }

    partial void OnSelectedTaskCountChanged(int value) =>
        _settings.Update(s => s with { WorkloadTasks = value });

    /// <summary>The standard choices, plus the stored value when it is not one of them (for example from a hand-edited file).</summary>
    private static List<int> WithCurrent(int[] standard, int current) =>
        [.. standard.Append(current).Distinct().Order()];

    [ObservableProperty]
    public partial bool HideDuplicateEvents { get; set; }

    partial void OnHideDuplicateEventsChanged(bool value) =>
        _settings.Update(s => s with { HideDuplicateEvents = value });

    [ObservableProperty]
    public partial bool HideDuplicateTasks { get; set; }

    partial void OnHideDuplicateTasksChanged(bool value) =>
        _settings.Update(s => s with { HideDuplicateTasks = value });

    [ObservableProperty]
    public partial bool RemindersEnabled { get; set; }

    partial void OnRemindersEnabledChanged(bool value) =>
        _settings.Update(s => s with { RemindersEnabled = value });

    [ObservableProperty]
    public partial MinutesOption SelectedLead { get; set; }

    partial void OnSelectedLeadChanged(MinutesOption value) =>
        _settings.Update(s => s with { EventReminderMinutes = value.Minutes });

    [ObservableProperty]
    public partial bool RemindAboutTasks { get; set; }

    partial void OnRemindAboutTasksChanged(bool value) =>
        _settings.Update(s => s with { RemindAboutTasks = value });

    [ObservableProperty]
    public partial TimeOption SelectedTaskTime { get; set; }

    partial void OnSelectedTaskTimeChanged(TimeOption value) =>
        _settings.Update(s => s with { DateOnlyTaskReminderTime = value.Value });

    [ObservableProperty]
    public partial MinutesOption SelectedSnooze { get; set; }

    partial void OnSelectedSnoozeChanged(MinutesOption value) =>
        _settings.Update(s => s with { SnoozeMinutes = value.Minutes });

    private static string Minutes(int minutes) =>
        minutes == 60 ? "1 hour" : minutes % 60 == 0 && minutes > 60 ? $"{minutes / 60} hours" : $"{minutes} minutes";

    /// <summary>The standard choices, plus the stored value if it is not one of them (for example from a hand-edited file).</summary>
    private static List<MinutesOption> MinutesChoices(int[] standard, int current, Func<int, string> label) =>
        [.. standard.Append(current).Distinct().Order().Select(minutes => new MinutesOption(minutes, label(minutes)))];

    private static List<TimeOption> TimeChoices(TimeOnly current)
    {
        var times = Enumerable.Range(0, 48).Select(i => new TimeOnly(i / 2, i % 2 * 30)).Append(current).Distinct().Order();
        return [.. times.Select(t => new TimeOption(t, t.ToString("t", CultureInfo.CurrentCulture)))];
    }

    public IReadOnlyList<AccentChoice> AccentOptions { get; }

    [ObservableProperty]
    public partial AccentChoice SelectedAccent { get; set; }

    partial void OnSelectedAccentChanged(AccentChoice value) =>
        _settings.Update(s => s with { Accent = value.Id });

    public IReadOnlyList<WeekStartOption> WeekStartOptions { get; }

    [ObservableProperty]
    public partial WeekStartOption SelectedWeekStart { get; set; }

    partial void OnSelectedWeekStartChanged(WeekStartOption value) =>
        _settings.Update(s => s with { WeekStart = value.Value });

    [ObservableProperty]
    public partial bool CloseToTray { get; set; }

    partial void OnCloseToTrayChanged(bool value) =>
        _settings.Update(s => s with { CloseToTray = value });

    public bool CanChangeLaunchAtLogin => _autostart.IsSupported;

    [ObservableProperty]
    public partial bool LaunchAtLogin { get; set; }

    /// <summary>Only meaningful, and only editable, while launching at login is on.</summary>
    [ObservableProperty]
    public partial bool StartInTrayAtLogin { get; set; }

    /// <summary>Why launching at login is unavailable, or what went wrong the last time it was changed.</summary>
    [ObservableProperty]
    public partial string? AutostartMessage { get; set; }

    partial void OnLaunchAtLoginChanged(bool value)
    {
        if (_applying)
        {
            return;
        }

        var error = _autostart.Apply(value, StartInTrayAtLogin);
        if (error is not null)
        {
            // The OS refused: show the previous state again and say why.
            _applying = true;
            LaunchAtLogin = !value;
            _applying = false;
            AutostartMessage = error;
            return;
        }

        AutostartMessage = _autostart.UnsupportedReason;
        _settings.Update(s => s with { LaunchAtLogin = value });
    }

    partial void OnStartInTrayAtLoginChanged(bool value)
    {
        if (_applying)
        {
            return;
        }

        if (LaunchAtLogin)
        {
            var error = _autostart.Apply(true, value);
            if (error is not null)
            {
                AutostartMessage = error;
                return;
            }
        }

        _settings.Update(s => s with { StartInTrayAtLogin = value });
    }
}
