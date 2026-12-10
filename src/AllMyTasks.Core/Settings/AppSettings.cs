using System.Globalization;
using System.Text.Json;
using AllMyTasks.Core.Views;

namespace AllMyTasks.Core.Settings;

/// <summary>App-wide preferences edited in the Settings dialog. Add a property here to add a setting.</summary>
public sealed record AppSettings
{
    /// <summary>Key in the settings store.</summary>
    public const string StoreKey = "settings.app";

    public WeekStartSetting WeekStart { get; init; } = WeekStartSetting.System;

    /// <summary>Id of the app accent, one of <see cref="AccentColors.Options"/>.</summary>
    public string Accent { get; init; } = AccentColors.Blue;

    /// <summary>Closing the main window hides it to the system tray instead of quitting.</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>Start All My Tasks when the user logs in to the OS.</summary>
    public bool LaunchAtLogin { get; init; }

    /// <summary>The login launch starts with only the tray icon (<c>--tray</c>). Regular launches are not affected.</summary>
    public bool StartInTrayAtLogin { get; init; }

    /// <summary>Show reminders for events and tasks while the app is running.</summary>
    public bool RemindersEnabled { get; init; } = true;

    /// <summary>Minutes before an event starts that its reminder appears. 0 means at the start.</summary>
    public int EventReminderMinutes { get; init; } = 10;

    /// <summary>Remind about tasks when they are due.</summary>
    public bool RemindAboutTasks { get; init; } = true;

    /// <summary>Time of day, in the display zone, at which tasks that have a date but no time are reminded.</summary>
    public TimeOnly DateOnlyTaskReminderTime { get; init; } = new(9, 0);

    /// <summary>Minutes a snoozed reminder waits.</summary>
    public int SnoozeMinutes { get; init; } = 10;

    /// <summary>Mark events that overlap in time (docs/design/conflict-highlight.md).</summary>
    public bool HighlightConflicts { get; init; } = true;

    /// <summary>Also let all-day events that the source marks as busy take part in conflicts.</summary>
    public bool CountAllDayBusy { get; init; }

    /// <summary>Ask GitHub once a day whether a newer release exists. When off, the app makes no such request.</summary>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>The user closed the first-run checklist for good (docs/design/first-run-onboarding.md).</summary>
    public bool OnboardingDismissed { get; init; }

    /// <summary>Show an event once when the same event arrives from two sources (docs/design/duplicate-detection.md).</summary>
    public bool HideDuplicateEvents { get; init; } = true;

    /// <summary>Show a task once when the same task (same title, due date and link) arrives from two sources.</summary>
    public bool HideDuplicateTasks { get; init; }

    /// <summary>Show the seven-day workload strip at the top of Upcoming (docs/design/workload-glance.md).</summary>
    public bool ShowWorkload { get; init; } = true;

    /// <summary>Hours of meetings at which a day counts as heavy.</summary>
    public int WorkloadMeetingHours { get; init; } = 6;

    /// <summary>Number of tasks due at which a day counts as heavy.</summary>
    public int WorkloadTasks { get; init; } = 8;

    /// <summary>Entries the compact window lists (docs/design/compact-upcoming-window.md).</summary>
    public int CompactLimit { get; init; } = CompactUpcoming.DefaultLimit;

    /// <summary>Keep the compact window above other windows. Linux Wayland compositors may ignore it.</summary>
    public bool CompactAlwaysOnTop { get; init; }

    /// <summary>Opacity of the compact window in percent, 40 to 100.</summary>
    public int CompactOpacityPercent { get; init; } = 100;

    /// <summary>Hide the compact window while the main window is the active one.</summary>
    public bool CompactHideWhenMainFocused { get; init; }

    /// <summary>Reads settings from JSON. Missing, unknown or corrupt values give the defaults.</summary>
    public static AppSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AppSettings();
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var result = new AppSettings();
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            if (root.TryGetProperty("weekStart", out var week)
                && week.ValueKind == JsonValueKind.String
                && Enum.TryParse<WeekStartSetting>(week.GetString(), ignoreCase: true, out var parsed)
                && Enum.IsDefined(parsed))
            {
                result = result with { WeekStart = parsed };
            }

            if (root.TryGetProperty("closeToTray", out var tray) && tray.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                result = result with { CloseToTray = tray.GetBoolean() };
            }

            result = result with
            {
                Accent = root.TryGetProperty("accent", out var accent) && accent.ValueKind == JsonValueKind.String
                    ? AccentColors.Normalize(accent.GetString())
                    : result.Accent,
                LaunchAtLogin = ReadBool(root, "launchAtLogin", result.LaunchAtLogin),
                StartInTrayAtLogin = ReadBool(root, "startInTrayAtLogin", result.StartInTrayAtLogin),
                RemindersEnabled = ReadBool(root, "remindersEnabled", result.RemindersEnabled),
                EventReminderMinutes = ReadMinutes(root, "eventReminderMinutes", result.EventReminderMinutes, 0),
                RemindAboutTasks = ReadBool(root, "remindAboutTasks", result.RemindAboutTasks),
                DateOnlyTaskReminderTime = ReadTime(root, "dateOnlyTaskReminderTime", result.DateOnlyTaskReminderTime),
                SnoozeMinutes = ReadMinutes(root, "snoozeMinutes", result.SnoozeMinutes, 1),
                HighlightConflicts = ReadBool(root, "highlightConflicts", result.HighlightConflicts),
                CountAllDayBusy = ReadBool(root, "countAllDayBusy", result.CountAllDayBusy),
                CheckForUpdates = ReadBool(root, "checkForUpdates", result.CheckForUpdates),
                OnboardingDismissed = ReadBool(root, "onboardingDismissed", result.OnboardingDismissed),
                HideDuplicateEvents = ReadBool(root, "hideDuplicateEvents", result.HideDuplicateEvents),
                HideDuplicateTasks = ReadBool(root, "hideDuplicateTasks", result.HideDuplicateTasks),
                ShowWorkload = ReadBool(root, "showWorkload", result.ShowWorkload),
                WorkloadMeetingHours = ReadInt(root, "workloadMeetingHours", result.WorkloadMeetingHours, 1, 16),
                WorkloadTasks = ReadInt(root, "workloadTasks", result.WorkloadTasks, 1, 50),
                CompactLimit = ReadInt(root, "compactLimit", result.CompactLimit, CompactUpcoming.MinimumLimit, CompactUpcoming.MaximumLimit),
                CompactAlwaysOnTop = ReadBool(root, "compactAlwaysOnTop", result.CompactAlwaysOnTop),
                CompactOpacityPercent = ReadInt(root, "compactOpacityPercent", result.CompactOpacityPercent, 40, 100),
                CompactHideWhenMainFocused = ReadBool(root, "compactHideWhenMainFocused", result.CompactHideWhenMainFocused),
            };

            return result;
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public DuplicateOptions ToDuplicateOptions() => new(HideDuplicateEvents, HideDuplicateTasks);
    public WorkloadOptions ToWorkloadOptions() => new(TimeSpan.FromHours(Math.Clamp(WorkloadMeetingHours, 1, 16)), Math.Clamp(WorkloadTasks, 1, 50));

    public string ToJson() => JsonSerializer.Serialize(
        new Dictionary<string, object>
        {
            ["weekStart"] = WeekStart.ToString(),
            ["accent"] = AccentColors.Normalize(Accent),
            ["closeToTray"] = CloseToTray,
            ["launchAtLogin"] = LaunchAtLogin,
            ["startInTrayAtLogin"] = StartInTrayAtLogin,
            ["remindersEnabled"] = RemindersEnabled,
            ["eventReminderMinutes"] = EventReminderMinutes,
            ["remindAboutTasks"] = RemindAboutTasks,
            ["dateOnlyTaskReminderTime"] = DateOnlyTaskReminderTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            ["snoozeMinutes"] = SnoozeMinutes,
            ["highlightConflicts"] = HighlightConflicts,
            ["countAllDayBusy"] = CountAllDayBusy,
            ["checkForUpdates"] = CheckForUpdates,
            ["onboardingDismissed"] = OnboardingDismissed,
            ["hideDuplicateEvents"] = HideDuplicateEvents,
            ["hideDuplicateTasks"] = HideDuplicateTasks,
            ["showWorkload"] = ShowWorkload,
            ["workloadMeetingHours"] = WorkloadMeetingHours,
            ["workloadTasks"] = WorkloadTasks,
            ["compactLimit"] = Math.Clamp(CompactLimit, CompactUpcoming.MinimumLimit, CompactUpcoming.MaximumLimit),
            ["compactAlwaysOnTop"] = CompactAlwaysOnTop,
            ["compactOpacityPercent"] = Math.Clamp(CompactOpacityPercent, 40, 100),
            ["compactHideWhenMainFocused"] = CompactHideWhenMainFocused,
        });

    private static bool ReadBool(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

    private static int ReadInt(JsonElement root, string name, int fallback, int minimum, int maximum) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= minimum && number <= maximum
            ? number
            : fallback;

    private static int ReadMinutes(JsonElement root, string name, int fallback, int minimum) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var minutes) && minutes >= minimum && minutes <= 24 * 60
            ? minutes
            : fallback;

    private static TimeOnly ReadTime(JsonElement root, string name, TimeOnly fallback) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && TimeOnly.TryParseExact(value.GetString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : fallback;
}
