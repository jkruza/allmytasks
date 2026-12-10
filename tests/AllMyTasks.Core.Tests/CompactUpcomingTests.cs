using AllMyTasks.Core.Settings;
using AllMyTasks.Core.Views;
using static AllMyTasks.Core.Tests.ViewTestKit;

namespace AllMyTasks.Core.Tests;

public class CompactUpcomingTests
{
    private static readonly DateTimeOffset Now = Utc_(2026, 10, 19, 12);

    private static UpcomingList List(params AgendaEntry[] entries) => UpcomingList.Build(entries, Now, Utc);

    [Fact]
    public void Takes_the_first_entries_in_upcoming_order_and_counts_the_rest()
    {
        var entries = Enumerable.Range(0, 5).Select(i => (AgendaEntry)Event($"e{i}", Utc_(2026, 10, 19, 13 + i), Utc_(2026, 10, 19, 14 + i))).ToArray();

        var compact = CompactUpcoming.Build(List(entries), Now, limit: 3);

        Assert.Equal(["e0", "e1", "e2"], compact.Rows.Select(r => r.Segment.Entry.Title));
        Assert.Equal(2, compact.MoreCount);
    }

    [Fact]
    public void Overdue_tasks_are_counted_not_listed()
    {
        var compact = CompactUpcoming.Build(
            List(Task("old", new DateOnly(2026, 10, 15), overdue: true), Task("older", new DateOnly(2026, 10, 10), overdue: true), Event("soon", Utc_(2026, 10, 19, 13), Utc_(2026, 10, 19, 14))),
            Now);

        Assert.Equal(2, compact.OverdueCount);
        Assert.Equal(["soon"], compact.Rows.Select(r => r.Segment.Entry.Title));
        Assert.Equal(0, compact.MoreCount);
    }

    [Fact]
    public void Marks_only_a_timed_event_that_is_on_now()
    {
        var compact = CompactUpcoming.Build(
            List(
                Event("running", Utc_(2026, 10, 19, 11), Utc_(2026, 10, 19, 13)),
                AllDay("holiday", new DateOnly(2026, 10, 19), new DateOnly(2026, 10, 20)),
                Event("later", Utc_(2026, 10, 19, 15), Utc_(2026, 10, 19, 16))),
            Now);

        Assert.Equal(["running"], compact.Rows.Where(r => r.IsNow).Select(r => r.Segment.Entry.Title));
        Assert.Equal(3, compact.Rows.Count);
    }

    [Fact]
    public void A_started_event_is_on_and_a_future_one_is_not()
    {
        var compact = CompactUpcoming.Build(List(Event("ends", Utc_(2026, 10, 19, 11), Utc_(2026, 10, 19, 12, 1))), Now);
        Assert.True(compact.Rows.Single().IsNow);

        var later = CompactUpcoming.Build(List(Event("future", Utc_(2026, 10, 19, 12, 30), Utc_(2026, 10, 19, 13))), Now);
        Assert.False(later.Rows.Single().IsNow);
    }

    [Fact]
    public void Empty_list_is_empty_but_overdue_alone_is_not()
    {
        Assert.True(CompactUpcoming.Build(List(), Now).IsEmpty);
        Assert.False(CompactUpcoming.Build(List(Task("old", new DateOnly(2026, 10, 15), overdue: true)), Now).IsEmpty);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 3)]
    [InlineData(8, 8)]
    [InlineData(500, 20)]
    public void Limit_is_kept_within_the_allowed_range(int limit, int expectedRows)
    {
        var entries = Enumerable.Range(0, 40).Select(i => (AgendaEntry)Event($"e{i}", Utc_(2026, 10, 19, 13, i), Utc_(2026, 10, 19, 14, i))).ToArray();

        Assert.Equal(expectedRows, CompactUpcoming.Build(List(entries), Now, limit).Rows.Count);
    }
}

public class WindowBoundsTests
{
    private static readonly Area Left = new(0, 0, 1920, 1080);
    private static readonly Area Right = new(1920, 0, 1280, 1024);

    [Fact]
    public void Nothing_saved_or_no_screens_lets_the_system_place_the_window()
    {
        Assert.Null(WindowBounds.Restore(null, [Left]));
        Assert.Null(WindowBounds.Restore(new Area(10, 10, 300, 300), []));
    }

    [Fact]
    public void Bounds_on_a_screen_are_kept()
    {
        var saved = new Area(100, 120, 320, 400);
        Assert.Equal(saved, WindowBounds.Restore(saved, [Left, Right]));
    }

    [Fact]
    public void A_window_on_a_screen_that_is_gone_moves_onto_a_visible_one()
    {
        var restored = WindowBounds.Restore(new Area(4000, 200, 320, 400), [Left]);

        Assert.Equal(new Area(1600, 200, 320, 400), restored);
    }

    [Fact]
    public void A_window_partly_off_screen_is_pulled_back_in()
    {
        var restored = WindowBounds.Restore(new Area(1800, 1000, 320, 400), [Left]);

        Assert.Equal(new Area(1600, 680, 320, 400), restored);
    }

    [Fact]
    public void Uses_the_screen_it_overlaps_most()
    {
        var restored = WindowBounds.Restore(new Area(1900, 50, 320, 400), [Left, Right])!.Value;

        Assert.Equal(1920, restored.X);
    }

    [Fact]
    public void Size_is_kept_between_the_minimum_and_the_screen()
    {
        var tiny = WindowBounds.Restore(new Area(10, 10, 5, 5), [Left])!.Value;
        Assert.Equal(WindowBounds.MinimumWidth, tiny.Width);
        Assert.Equal(WindowBounds.MinimumHeight, tiny.Height);

        var huge = WindowBounds.Restore(new Area(0, 0, 9000, 9000), [Left])!.Value;
        Assert.Equal(1920, huge.Width);
        Assert.Equal(1080, huge.Height);
    }

    [Fact]
    public void Not_a_number_gives_no_bounds() =>
        Assert.Null(WindowBounds.Restore(new Area(double.NaN, 0, 300, 300), [Left]));
}
