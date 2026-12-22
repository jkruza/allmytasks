using System.Net;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Providers.ICal.CalDav;

namespace AllMyTasks.Providers.ICal.Tests;

public class CalDavWriteTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static string Ics(string body) => Fixtures.Wrap(body);

    private const string _single = "BEGIN:VEVENT\nUID:e1\nDTSTAMP:20261001T000000Z\nDTSTART:20261019T090000Z\nDTEND:20261019T100000Z\nSUMMARY:Meeting\nLAST-MODIFIED:20261002T120000Z\nSEQUENCE:2\nEND:VEVENT";

    private static TimedEvent Utc(int day, int hour, int length = 1) =>
        new(new DateTimeOffset(2026, 10, day, hour, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, day, hour + length, 0, 0, TimeSpan.Zero));

    // ---- IcsEditor ---------------------------------------------------------------------------

    [Fact]
    public void Moving_a_utc_event_rewrites_only_start_end_and_bookkeeping()
    {
        var edit = IcsEditor.Move(Ics(_single), "e1", Utc(20, 14), Now)!;

        Assert.True(edit.Changed);
        Assert.Equal(new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero), edit.LastModified);
        Assert.Contains("DTSTART:20261020T140000Z\r\n", edit.Text);
        Assert.Contains("DTEND:20261020T150000Z\r\n", edit.Text);
        Assert.Contains("LAST-MODIFIED:20261222T100000Z\r\n", edit.Text);
        Assert.Contains("SEQUENCE:3\r\n", edit.Text);
        Assert.Contains("SUMMARY:Meeting\r\n", edit.Text);
        Assert.Contains("PRODID:-//Test//EN", edit.Text);
    }

    [Fact]
    public void A_zoned_event_keeps_its_zone_name_and_gets_the_wall_clock_of_that_zone()
    {
        var text = Ics("BEGIN:VEVENT\nUID:z1\nDTSTART;TZID=Europe/Warsaw:20261019T100000\nDTEND;TZID=Europe/Warsaw:20261019T113000\nEND:VEVENT");
        var warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
        var start = new DateTimeOffset(2026, 10, 21, 16, 0, 0, warsaw.GetUtcOffset(new DateTime(2026, 10, 21, 16, 0, 0)));

        var edit = IcsEditor.Move(text, "z1", new TimedEvent(start, start.AddMinutes(90), "Europe/Warsaw"), Now)!;

        Assert.Contains("DTSTART;TZID=Europe/Warsaw:20261021T160000\r\n", edit.Text);
        Assert.Contains("DTEND;TZID=Europe/Warsaw:20261021T173000\r\n", edit.Text);
        Assert.Contains("SEQUENCE:1\r\n", edit.Text);
        Assert.Contains("LAST-MODIFIED:20261222T100000Z\r\n", edit.Text);
    }

    [Fact]
    public void An_unknown_zone_is_written_in_utc_and_a_floating_time_stays_floating()
    {
        var unknown = Ics("BEGIN:VEVENT\nUID:u1\nDTSTART;TZID=Mars/Olympus:20261019T100000\nDTEND;TZID=Mars/Olympus:20261019T110000\nEND:VEVENT");
        var floating = Ics("BEGIN:VEVENT\nUID:f1\nDTSTART:20261020T080000\nDTEND:20261020T081500\nEND:VEVENT");
        var start = new DateTimeOffset(2026, 10, 21, 8, 0, 0, TimeSpan.FromHours(2));

        var a = IcsEditor.Move(unknown, "u1", new TimedEvent(start, start.AddHours(1)), Now)!;
        var b = IcsEditor.Move(floating, "f1", new TimedEvent(start, start.AddMinutes(15)), Now)!;

        Assert.Contains("DTSTART:20261021T060000Z\r\n", a.Text);
        Assert.Contains("DTSTART:20261021T080000\r\n", b.Text);
        Assert.Contains("DTEND:20261021T081500\r\n", b.Text);
    }

    [Fact]
    public void An_all_day_event_moves_by_date_and_a_duration_is_left_alone()
    {
        var withEnd = Ics("BEGIN:VEVENT\nUID:d1\nDTSTART;VALUE=DATE:20261224\nDTEND;VALUE=DATE:20261227\nEND:VEVENT");
        var withDuration = Ics("BEGIN:VEVENT\nUID:d2\nDTSTART;VALUE=DATE:20261110\nDURATION:P3D\nEND:VEVENT");

        var a = IcsEditor.Move(withEnd, "d1", new AllDayEvent(new DateOnly(2026, 12, 28), new DateOnly(2026, 12, 31)), Now)!;
        var b = IcsEditor.Move(withDuration, "d2", new AllDayEvent(new DateOnly(2026, 11, 12), new DateOnly(2026, 11, 15)), Now)!;

        Assert.Contains("DTSTART;VALUE=DATE:20261228\r\n", a.Text);
        Assert.Contains("DTEND;VALUE=DATE:20261231\r\n", a.Text);
        Assert.Contains("DTSTART;VALUE=DATE:20261112\r\n", b.Text);
        Assert.Contains("DURATION:P3D\r\n", b.Text);
        Assert.DoesNotContain("DTEND", b.Text);
    }

    [Fact]
    public void Folded_lines_and_alarms_survive_and_an_unchanged_time_is_reported()
    {
        var text = Ics("BEGIN:VEVENT\nUID:e1\nDTSTART:20261019T090000Z\nDTEND:20261019T100000Z\nDESCRIPTION:A long\n  folded line\nBEGIN:VALARM\nTRIGGER:-PT15M\nACTION:DISPLAY\nEND:VALARM\nEND:VEVENT");

        var same = IcsEditor.Move(text, "e1", Utc(19, 9), Now)!;
        var moved = IcsEditor.Move(text, "e1", Utc(19, 11), Now)!;

        Assert.False(same.Changed);
        Assert.Equal(text, same.Text);
        Assert.Contains("DESCRIPTION:A long\r\n  folded line\r\n", moved.Text);
        Assert.Contains("BEGIN:VALARM\r\nTRIGGER:-PT15M\r\nACTION:DISPLAY\r\nEND:VALARM\r\n", moved.Text);
    }

    [Theory]
    [InlineData("RRULE:FREQ=DAILY")]
    [InlineData("RDATE:20261101T090000Z")]
    [InlineData("ATTENDEE:mailto:a@example.com")]
    public void Series_and_attendee_events_are_refused(string extra)
    {
        var text = Ics($"BEGIN:VEVENT\nUID:e1\nDTSTART:20261019T090000Z\nDTEND:20261019T100000Z\n{extra}\nEND:VEVENT");

        Assert.Throws<SourceException>(() => IcsEditor.Move(text, "e1", Utc(20, 9), Now));
    }

    [Fact]
    public void A_resource_with_an_override_a_cancelled_event_or_another_uid_is_handled()
    {
        var withOverride = Ics("BEGIN:VEVENT\nUID:e1\nDTSTART:20261019T090000Z\nDTEND:20261019T100000Z\nEND:VEVENT\nBEGIN:VEVENT\nUID:e1\nRECURRENCE-ID:20261020T090000Z\nDTSTART:20261020T100000Z\nDTEND:20261020T110000Z\nEND:VEVENT");
        var cancelled = Ics("BEGIN:VEVENT\nUID:e1\nSTATUS:CANCELLED\nDTSTART:20261019T090000Z\nDTEND:20261019T100000Z\nEND:VEVENT");

        Assert.Throws<SourceException>(() => IcsEditor.Move(withOverride, "e1", Utc(20, 9), Now));
        Assert.Null(IcsEditor.Move(cancelled, "e1", Utc(20, 9), Now));
        Assert.Null(IcsEditor.Move(Ics(_single), "other", Utc(20, 9), Now));
    }

    // ---- One occurrence of a series ------------------------------------------------------------

    private const string _series = "BEGIN:VEVENT\nUID:s1\nDTSTAMP:20261001T000000Z\nDTSTART:20261019T090000Z\nDTEND:20261019T100000Z\nRRULE:FREQ=DAILY\nSUMMARY:Standup\nSEQUENCE:4\nBEGIN:VALARM\nTRIGGER:-PT10M\nACTION:DISPLAY\nEND:VALARM\nEND:VEVENT";

    [Fact]
    public void An_occurrence_without_an_exception_gets_one_that_copies_the_series_event_without_its_rule()
    {
        var edit = IcsEditor.Move(Ics(_series), "s1", Utc(21, 14), Now, Utc(21, 9).Start)!;

        Assert.True(edit.Changed);
        Assert.Equal(2, edit.Text.Split("BEGIN:VEVENT").Length - 1);
        var added = edit.Text[edit.Text.LastIndexOf("BEGIN:VEVENT", StringComparison.Ordinal)..];
        Assert.Contains("UID:s1\r\n", added);
        Assert.Contains("RECURRENCE-ID:20261021T090000Z\r\n", added);
        Assert.Contains("DTSTART:20261021T140000Z\r\n", added);
        Assert.Contains("DTEND:20261021T150000Z\r\n", added);
        Assert.Contains("SUMMARY:Standup\r\n", added);
        Assert.Contains("BEGIN:VALARM\r\nTRIGGER:-PT10M\r\nACTION:DISPLAY\r\nEND:VALARM\r\n", added);
        Assert.DoesNotContain("RRULE", added);
        Assert.EndsWith("END:VEVENT\r\nEND:VCALENDAR\r\n", edit.Text);

        // The series' own event is exactly as it was.
        var master = edit.Text[..edit.Text.IndexOf("END:VEVENT", StringComparison.Ordinal)];
        Assert.Contains("RRULE:FREQ=DAILY\r\n", master);
        Assert.Contains("DTSTART:20261019T090000Z\r\n", master);
        Assert.Contains("SEQUENCE:4\r\n", master);
    }

    [Fact]
    public void An_existing_exception_is_changed_in_place_and_is_found_by_its_recurrence_id()
    {
        var withException = _series.Replace("END:VEVENT", "END:VEVENT\nBEGIN:VEVENT\nUID:s1\nRECURRENCE-ID:20261021T090000Z\nDTSTART:20261021T100000Z\nDTEND:20261021T110000Z\nSUMMARY:Standup (late)\nLAST-MODIFIED:20261003T000000Z\nEND:VEVENT");
        var text = Ics(withException);

        var edit = IcsEditor.Move(text, "s1", Utc(22, 8), Now, Utc(21, 9).Start)!;

        Assert.Equal(new DateTimeOffset(2026, 10, 3, 0, 0, 0, TimeSpan.Zero), edit.LastModified);
        Assert.Equal(2, edit.Text.Split("BEGIN:VEVENT").Length - 1);
        Assert.Contains("DTSTART:20261022T080000Z\r\n", edit.Text);
        Assert.Contains("RECURRENCE-ID:20261021T090000Z\r\n", edit.Text);
        Assert.Contains("SUMMARY:Standup (late)\r\n", edit.Text);
    }

    [Fact]
    public void Occurrences_of_all_day_and_zoned_series_are_identified_in_the_series_own_form()
    {
        var allDay = Ics("BEGIN:VEVENT\nUID:a1\nDTSTART;VALUE=DATE:20261201\nDTEND;VALUE=DATE:20261202\nRRULE:FREQ=WEEKLY\nEND:VEVENT");
        var zoned = Ics("BEGIN:VEVENT\nUID:z1\nDTSTART;TZID=Europe/Warsaw:20261019T100000\nDTEND;TZID=Europe/Warsaw:20261019T110000\nRRULE:FREQ=DAILY\nEND:VEVENT");
        var warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
        var original = new DateTimeOffset(2026, 10, 21, 8, 0, 0, TimeSpan.Zero);
        var moved = new DateTimeOffset(2026, 10, 22, 16, 0, 0, TimeSpan.FromHours(2));

        var a = IcsEditor.Move(allDay, "a1", new AllDayEvent(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11)), Now, new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero))!;
        var z = IcsEditor.Move(zoned, "z1", new TimedEvent(moved, moved.AddHours(1), "Europe/Warsaw"), Now, original, warsaw)!;

        Assert.Contains("RECURRENCE-ID;VALUE=DATE:20261208\r\n", a.Text);
        Assert.Contains("DTSTART;VALUE=DATE:20261210\r\n", a.Text);
        Assert.Contains("DTEND;VALUE=DATE:20261211\r\n", a.Text);
        Assert.Contains("RECURRENCE-ID;TZID=Europe/Warsaw:20261021T100000\r\n", z.Text);
        Assert.Contains("DTSTART;TZID=Europe/Warsaw:20261022T160000\r\n", z.Text);
    }

    [Fact]
    public void Moving_an_occurrence_to_where_the_series_has_it_changes_nothing_and_unsuitable_series_are_refused()
    {
        var same = IcsEditor.Move(Ics(_series), "s1", Utc(21, 9), Now, Utc(21, 9).Start)!;
        var withAttendee = Ics(_series.Replace("SUMMARY:Standup", "ATTENDEE:mailto:a@example.com\nSUMMARY:Standup"));
        var thisAndFuture = Ics(_series.Replace("END:VEVENT", "END:VEVENT\nBEGIN:VEVENT\nUID:s1\nRECURRENCE-ID;RANGE=THISANDFUTURE:20261030T090000Z\nDTSTART:20261030T100000Z\nEND:VEVENT"));
        var cancelledException = Ics(_series.Replace("END:VEVENT", "END:VEVENT\nBEGIN:VEVENT\nUID:s1\nRECURRENCE-ID:20261021T090000Z\nSTATUS:CANCELLED\nDTSTART:20261021T090000Z\nEND:VEVENT"));

        Assert.False(same.Changed);
        Assert.Throws<SourceException>(() => IcsEditor.Move(withAttendee, "s1", Utc(21, 14), Now, Utc(21, 9).Start));
        Assert.Throws<SourceException>(() => IcsEditor.Move(thisAndFuture, "s1", Utc(21, 14), Now, Utc(21, 9).Start));
        Assert.Throws<SourceException>(() => IcsEditor.Move(Ics(_single), "e1", Utc(21, 14), Now, Utc(21, 9).Start));
        Assert.Null(IcsEditor.Move(cancelledException, "s1", Utc(21, 14), Now, Utc(21, 9).Start));
    }

    [Fact]
    public void A_date_event_cannot_become_a_timed_one()
    {
        var allDay = Ics("BEGIN:VEVENT\nUID:d1\nDTSTART;VALUE=DATE:20261224\nEND:VEVENT");

        Assert.Throws<SourceConflictException>(() => IcsEditor.Move(allDay, "d1", Utc(20, 9), Now));
    }

    // ---- Source ------------------------------------------------------------------------------

    private static async Task<(FakeCalDavServer Server, CalDavSource Source, FakeCalDavServer.Calendar Calendar)> CreateAsync(bool allow = true, string[]? privileges = null, string ics = "")
    {
        var server = new FakeCalDavServer();
        var calendar = server.Add("work", "Work");
        calendar.Privileges = privileges ?? ["read", "write", "write-content"];
        calendar.Put("e1.ics", ics.Length > 0 ? ics : Ics(_single));
        var secrets = new InMemorySecretStore();
        await secrets.SetAsync("dav-1", "password", "pw", Ct);
        using var factory = new CalDavFactory(server);
        var config = new SourceConfig(new Dictionary<string, string>
        {
            ["url"] = "https://dav.example.com/",
            ["username"] = "me",
            ["allowChanges"] = allow ? "true" : "false",
        });
        var source = (CalDavSource)factory.Create("dav-1", "My server", config, secrets);
        return (server, source, calendar);
    }

    private static ItemKey Key(string uid = "e1") => new("dav-1", "/dav/cal/work/", uid);

    [Fact]
    public async Task Without_the_switch_every_calendar_stays_read_only_and_nothing_can_be_written()
    {
        var (_, source, _) = await CreateAsync(allow: false);

        var collections = await source.GetCollectionsAsync(Ct);

        Assert.All(collections, c => Assert.True(c.IsReadOnly));
        Assert.IsNotAssignableFrom<IWritableCalendarSource>(source);
    }

    [Fact]
    public async Task With_the_switch_only_calendars_the_server_lets_the_user_write_are_writable()
    {
        var (server, source, _) = await CreateAsync();
        server.Add("shared", "Shared").Privileges = ["read"];
        server.Add("unknown", "Unknown");

        var collections = await source.GetCollectionsAsync(Ct);

        Assert.Equal(
            [("Shared", true), ("Unknown", true), ("Work", false)],
            collections.Select(c => (c.DisplayName, c.IsReadOnly)).OrderBy(c => c.DisplayName));
    }

    [Fact]
    public async Task A_move_reads_the_event_then_puts_it_back_with_if_match_and_changes_only_the_time()
    {
        var (server, source, calendar) = await CreateAsync();
        var writable = Assert.IsAssignableFrom<IWritableCalendarSource>(source);
        var seen = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero).ToString("O", System.Globalization.CultureInfo.InvariantCulture);

        var result = await writable.RescheduleAsync(Key(), Utc(20, 14), seen, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        var put = Assert.Single(server.Puts);
        Assert.Equal("/dav/cal/work/e1.ics", put.Path);
        Assert.Equal("\"2\"", put.IfMatch);
        Assert.Contains("DTSTART:20261020T140000Z", put.Body);
        Assert.Contains("SUMMARY:Meeting", put.Body);
        Assert.Contains("DTSTART:20261020T140000Z", calendar.Resources["/dav/cal/work/e1.ics"].Ics);
    }

    [Fact]
    public async Task The_move_is_found_even_when_the_server_ignores_the_uid_filter_and_the_next_sync_sees_it()
    {
        var (_, source, calendar) = await CreateAsync();
        var writable = (IWritableCalendarSource)source;
        calendar.Put("other.ics", Ics("BEGIN:VEVENT\nUID:other\nDTSTART:20261101T090000Z\nDTEND:20261101T100000Z\nEND:VEVENT"));
        var info = (await source.GetCollectionsAsync(Ct)).Single();
        var first = await source.SyncEventsAsync(info, null, Ct);

        await writable.RescheduleAsync(Key("other"), Utc(25, 8), null, Guid.NewGuid(), Ct);
        var second = await source.SyncEventsAsync(info, first.NewState, Ct);

        Assert.Equal(2, first.Upserts.Count);
        var moved = Assert.Single(second.Upserts);
        Assert.Equal("other", moved.Key.ItemId);
        Assert.Equal(Utc(25, 8).Start, ((TimedEvent)moved.Time).Start);
    }

    [Theory]
    [InlineData("Honour", 1)]
    [InlineData("Ignore", 1)]
    [InlineData("Reject", 2)]
    public async Task The_event_is_found_whether_the_server_honours_ignores_or_rejects_the_uid_filter(string behaviour, int queries)
    {
        var (server, source, calendar) = await CreateAsync();
        calendar.Put("other.ics", Ics("BEGIN:VEVENT\nUID:other\nDTSTART:20261101T090000Z\nDTEND:20261101T100000Z\nEND:VEVENT"));
        server.UidFilter = Enum.Parse<FakeCalDavServer.UidFilterBehaviour>(behaviour);

        var result = await ((IWritableCalendarSource)source).RescheduleAsync(Key("other"), Utc(25, 8), null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        Assert.Equal("/dav/cal/work/other.ics", Assert.Single(server.Puts).Path);
        Assert.Equal(queries, server.Count("calendar-query"));
    }

    [Fact]
    public async Task A_rate_limit_answer_keeps_the_source_working_and_the_change_queued()
    {
        var (server, source, _) = await CreateAsync();
        server.PutStatus = (HttpStatusCode)429;

        await Assert.ThrowsAsync<SourceUnavailableException>(() => ((IWritableCalendarSource)source).RescheduleAsync(Key(), Utc(20, 14), null, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task An_event_that_changed_after_the_user_saw_it_is_a_conflict_and_is_not_written()
    {
        var (server, source, _) = await CreateAsync();
        var writable = (IWritableCalendarSource)source;
        var older = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero).ToString("O", System.Globalization.CultureInfo.InvariantCulture);

        await Assert.ThrowsAsync<SourceConflictException>(() => writable.RescheduleAsync(Key(), Utc(20, 14), older, Guid.NewGuid(), Ct));

        Assert.Empty(server.Puts);
    }

    [Fact]
    public async Task A_precondition_failure_from_the_server_is_a_conflict()
    {
        var (server, source, _) = await CreateAsync();
        server.PutStatus = HttpStatusCode.PreconditionFailed;

        await Assert.ThrowsAsync<SourceConflictException>(() => ((IWritableCalendarSource)source).RescheduleAsync(Key(), Utc(20, 14), null, Guid.NewGuid(), Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "does not let you")]
    [InlineData(HttpStatusCode.UnsupportedMediaType, "HTTP 415")]
    public async Task A_refused_write_fails_that_change_with_a_plain_message(HttpStatusCode status, string expected)
    {
        var (server, source, _) = await CreateAsync();
        server.PutStatus = status;

        var error = await Assert.ThrowsAsync<SourceException>(() => ((IWritableCalendarSource)source).RescheduleAsync(Key(), Utc(20, 14), null, Guid.NewGuid(), Ct));

        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("pw", error.Message);
    }

    [Fact]
    public async Task A_vanished_event_is_not_found_and_the_same_time_is_already_in_state()
    {
        var (server, source, _) = await CreateAsync();
        var writable = (IWritableCalendarSource)source;

        var gone = await writable.RescheduleAsync(Key("nope"), Utc(20, 14), null, Guid.NewGuid(), Ct);
        var same = await writable.RescheduleAsync(Key(), Utc(19, 9), null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.NotFound, gone.Outcome);
        Assert.Equal(WriteOutcome.AlreadyInState, same.Outcome);
        Assert.Empty(server.Puts);
    }

    [Fact]
    public async Task One_occurrence_is_moved_by_putting_the_resource_back_with_an_added_exception()
    {
        var (server, source, calendar) = await CreateAsync(ics: Ics(_series));
        var writable = (IWritableCalendarSource)source;
        var key = new ItemKey("dav-1", "/dav/cal/work/", "s1", Utc(21, 9).Start);

        var result = await writable.RescheduleAsync(key, Utc(21, 14), null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        var put = Assert.Single(server.Puts);
        Assert.Equal("\"2\"", put.IfMatch);
        Assert.Contains("RECURRENCE-ID:20261021T090000Z", put.Body);
        Assert.Contains("RRULE:FREQ=DAILY", calendar.Resources["/dav/cal/work/e1.ics"].Ics);

        // After the next sync the series shows the exception as an override of that occurrence.
        var info = (await source.GetCollectionsAsync(Ct)).Single();
        var synced = await source.SyncEventsAsync(info, null, Ct);
        var exception = Assert.Single(synced.Upserts, e => e.Key.IsOverride);
        Assert.Equal(Utc(21, 14).Start, ((TimedEvent)exception.Time).Start);
        Assert.Equal(Utc(21, 9).Start, exception.Key.RecurrenceId);
    }

    [Fact]
    public async Task A_read_only_calendar_the_whole_series_and_another_sources_key_are_refused()
    {
        var series = Ics("BEGIN:VEVENT\nUID:r1\nDTSTART:20261019T090000Z\nDTEND:20261019T100000Z\nRRULE:FREQ=WEEKLY\nEND:VEVENT");
        var (server, source, calendar) = await CreateAsync(ics: series);
        var writable = (IWritableCalendarSource)source;

        await Assert.ThrowsAsync<SourceException>(() => writable.RescheduleAsync(Key("r1"), Utc(20, 14), null, Guid.NewGuid(), Ct));
        await Assert.ThrowsAsync<SourceException>(() => writable.RescheduleAsync(new ItemKey("other", "/dav/cal/work/", "r1"), Utc(20, 14), null, Guid.NewGuid(), Ct));
        calendar.Privileges = ["read"];
        await source.GetCollectionsAsync(Ct);
        await Assert.ThrowsAsync<SourceException>(() => writable.RescheduleAsync(Key("r1"), Utc(20, 14), null, Guid.NewGuid(), Ct));

        Assert.Empty(server.Puts);
    }
}
