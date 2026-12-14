using System.Globalization;
using AllMyTasks.Core.Commands;
using AllMyTasks.Core.Storage;

namespace AllMyTasks.Core.Tests;

public class CommandPaletteTests
{
    // Wednesday.
    private static readonly DateOnly Today = new(2026, 12, 9);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    private static DateOnly? Parse(string text, DayOfWeek start = DayOfWeek.Monday, CultureInfo? culture = null) =>
        DateExpressionParser.Parse(text, Today, start, culture ?? English);

    [Theory]
    [InlineData("today", "2026-12-09")]
    [InlineData("Tomorrow", "2026-12-10")]
    [InlineData("yesterday", "2026-12-08")]
    [InlineData("2026-12-24", "2026-12-24")]
    [InlineData("wednesday", "2026-12-09")]
    [InlineData("friday", "2026-12-11")]
    [InlineData("mon", "2026-12-14")]
    [InlineData("in 3 days", "2026-12-12")]
    [InlineData("in 2 weeks", "2026-12-23")]
    [InlineData("24 dec", "2026-12-24")]
    [InlineData("Dec 24", "2026-12-24")]
    [InlineData("1 jan", "2027-01-01")]
    [InlineData("1 jan 2030", "2030-01-01")]
    public void Understands_phrases(string text, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, CultureInfo.InvariantCulture), Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("soon")]
    [InlineData("12/10/2026")]
    [InlineData("31 feb")]
    [InlineData("in 0 days")]
    [InlineData("in 3 fortnights")]
    [InlineData("next")]
    [InlineData("24")]
    [InlineData("2026-13-01")]
    public void Ignores_anything_unclear(string text) => Assert.Null(Parse(text));

    [Fact]
    public void Next_weekday_depends_on_the_week_start()
    {
        // The week of Wed 9 Dec starts Mon 7 Dec (Monday) or Sun 6 Dec (Sunday).
        Assert.Equal(new DateOnly(2026, 12, 18), Parse("next friday", DayOfWeek.Monday));
        Assert.Equal(new DateOnly(2026, 12, 18), Parse("next friday", DayOfWeek.Sunday));
        Assert.Equal(new DateOnly(2026, 12, 14), Parse("next monday", DayOfWeek.Monday));
        Assert.Equal(new DateOnly(2026, 12, 13), Parse("next sunday", DayOfWeek.Sunday));
        Assert.Equal(new DateOnly(2026, 12, 20), Parse("next sunday", DayOfWeek.Monday));
    }

    [Fact]
    public void Reads_names_of_the_culture_and_folds_accents()
    {
        Assert.Equal(new DateOnly(2026, 12, 11), Parse("piątek", culture: Polish));
        Assert.Equal(new DateOnly(2026, 12, 11), Parse("piatek", culture: Polish));
        Assert.Equal(new DateOnly(2026, 12, 24), Parse("24 grudnia", culture: Polish));
        Assert.Equal(new DateOnly(2026, 12, 24), Parse("24 grudzień", culture: Polish));
    }

    [Fact]
    public void A_date_without_a_year_that_has_passed_means_next_year() =>
        Assert.Equal(new DateOnly(2027, 12, 8), Parse("8 dec"));

    [Fact]
    public void Leap_day_without_a_year_finds_the_next_leap_year() =>
        Assert.Equal(new DateOnly(2028, 2, 29), Parse("29 feb"));

    private static PaletteCommand Command(string id, string title, string? keywords = null) => new(id, title, () => { }, Keywords: keywords);

    private static readonly PaletteCommand[] Commands =
    [
        Command("view.day", "Day view"),
        Command("view.week", "Week view"),
        Command("view.upcoming", "Upcoming view", "agenda coming up"),
        Command("go.today", "Go to today"),
        Command("refresh", "Refresh all", "sync"),
        Command("settings", "Open Settings", "preferences"),
        Command("sources", "Open Sources", "accounts"),
    ];

    [Fact]
    public void Empty_query_lists_recent_commands_only()
    {
        Assert.Empty(CommandCatalog.Rank(Commands, ""));
        Assert.Equal(["refresh", "view.day"], CommandCatalog.Rank(Commands, "  ", ["refresh", "gone", "view.day"]).Select(c => c.Id));
    }

    [Fact]
    public void Matches_word_prefixes_in_title_and_keywords()
    {
        Assert.Equal(["view.upcoming"], CommandCatalog.Rank(Commands, "agen").Select(c => c.Id));
        Assert.Equal(["refresh"], CommandCatalog.Rank(Commands, "SYNC").Select(c => c.Id));
        Assert.Equal(["view.day", "view.upcoming", "view.week"], CommandCatalog.Rank(Commands, "view").Select(c => c.Id));
        Assert.Empty(CommandCatalog.Rank(Commands, "zzz"));
    }

    [Fact]
    public void Folds_accents_when_matching()
    {
        PaletteCommand[] commands = [Command("a", "Żółty widok")];
        Assert.Single(CommandCatalog.Rank(commands, "zolty"));
    }

    [Fact]
    public void Titles_that_start_with_the_query_come_first_then_recent_then_alphabetical()
    {
        // Both titles start with "open": the recently used one is first.
        Assert.Equal(["sources", "settings"], CommandCatalog.Rank(Commands, "o", ["sources"]).Select(c => c.Id));

        // "view" starts three titles; "Go to today" only has "to" and "today", so a query for "to" finds it after none.
        Assert.Equal(["go.today"], CommandCatalog.Rank(Commands, "to").Select(c => c.Id));

        Assert.Equal(["settings", "sources"], CommandCatalog.Rank(Commands, "open").Select(c => c.Id));
    }

    [Fact]
    public void Long_lists_are_capped()
    {
        var many = Enumerable.Range(0, 30).Select(i => Command("c" + i, "Command " + i)).ToList();
        Assert.Equal(CommandCatalog.DefaultLimit, CommandCatalog.Rank(many, "command").Count);
        Assert.Equal(3, CommandCatalog.Rank(many, "command", limit: 3).Count);
    }

    [Fact]
    public async Task Recent_commands_keep_newest_first_without_duplicates_up_to_the_capacity()
    {
        var recent = new RecentCommands(new InMemorySettingsStore());
        for (var i = 0; i < RecentCommands.Capacity + 3; i++)
        {
            await recent.RecordAsync("c" + i, TestContext.Current.CancellationToken);
        }

        await recent.RecordAsync("c5", TestContext.Current.CancellationToken);

        var loaded = await recent.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(RecentCommands.Capacity, loaded.Count);
        Assert.Equal("c5", loaded[0]);
        Assert.Equal(loaded.Count, loaded.Distinct().Count());
    }

    [Fact]
    public async Task Damaged_recent_value_gives_an_empty_list()
    {
        var store = new InMemorySettingsStore();
        await store.SetAsync(RecentCommands.Key, "{not json", TestContext.Current.CancellationToken);
        Assert.Empty(await new RecentCommands(store).LoadAsync(TestContext.Current.CancellationToken));
    }
}
