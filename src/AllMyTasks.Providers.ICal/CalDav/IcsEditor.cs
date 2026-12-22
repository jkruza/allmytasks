using System.Globalization;
using System.Text;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Providers;

namespace AllMyTasks.Providers.ICal.CalDav;

/// <summary>What <see cref="IcsEditor.Move"/> produced.</summary>
/// <param name="Text">The whole calendar resource with the new time.</param>
/// <param name="Changed">False when the event already had this time, so nothing needs to be written.</param>
/// <param name="LastModified">The event's <c>LAST-MODIFIED</c> before the change, when it had one.</param>
internal sealed record IcsEdit(string Text, bool Changed, DateTimeOffset? LastModified);

/// <summary>
/// Changes the start and end of one event inside the text of a calendar resource and leaves every other line as the server sent it
/// (including line folding, unknown properties, alarms and time zone definitions). A single event, or one occurrence of a series
/// (an exception, <c>RECURRENCE-ID</c>), can be moved. The series itself, a cancelled event and an event with attendees are
/// refused, because the right change there is not "move this".
/// </summary>
internal static class IcsEditor
{
    /// <summary>
    /// Moves the event with <paramref name="uid"/> to <paramref name="newTime"/>; with <paramref name="occurrence"/> (the original start
    /// of the occurrence, midnight UTC for an all-day one) only that occurrence of the series is moved, as an exception that is
    /// added or changed. Throws <see cref="SourceException"/> when the event is not one that can be moved, and returns null when the
    /// resource has no such event or occurrence (or it is cancelled). <paramref name="zone"/> is the zone floating times mean.
    /// </summary>
    public static IcsEdit? Move(string text, string uid, EventTime newTime, DateTimeOffset now, DateTimeOffset? occurrence = null, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(uid);
        ArgumentNullException.ThrowIfNull(newTime);

        var eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var physical = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var lines = Unfold(physical);
        var matching = Blocks(lines).Where(b => b.Properties.Any(p => p.Name == "UID" && p.Value.Trim() == uid)).ToList();
        if (matching.Count == 0)
        {
            return null;
        }

        zone ??= TimeZoneInfo.Utc;
        Block? master = null;
        var block = matching[0];
        if (occurrence is null)
        {
            if (matching.Count > 1 || IsSeriesPart(block))
            {
                throw new SourceException("This event repeats on the server, so it was not moved from the app.");
            }
        }
        else
        {
            master = matching.FirstOrDefault(b => b.Properties.All(p => p.Name != "RECURRENCE-ID"));
            if (master is null || master.Properties.All(p => p.Name is not ("RRULE" or "RDATE")))
            {
                throw new SourceException("This is not an occurrence of a repeating event on the server, so it was not moved from the app.");
            }

            if (matching.Any(b => b.Properties.Any(p => p.Name == "RECURRENCE-ID" && p.Params.ContainsKey("RANGE"))))
            {
                throw new SourceException("This repeating event has a change that applies to all later events, so it was not moved from the app.");
            }

            block = matching.FirstOrDefault(b => b.Properties.FirstOrDefault(p => p.Name == "RECURRENCE-ID") is { } rid && InstantOf(rid, zone) == occurrence.Value.ToUniversalTime()) ?? master;
        }

        if (IsCancelled(block) || (master is not null && IsCancelled(master)))
        {
            return null;
        }

        if (matching.Any(b => b.Properties.Any(p => p.Name == "ATTENDEE")))
        {
            throw new SourceException("This event has attendees, and the server may tell them about a change, so it was not moved from the app.");
        }

        // No exception for this occurrence yet: it gets one.
        if (occurrence is { } original && ReferenceEquals(block, master))
        {
            return AddException(lines, physical, eol, master!, original, newTime, now, zone);
        }

        return Edit(lines, eol, block, newTime, now);
    }

    private static bool IsSeriesPart(Block block) =>
        block.Properties.Any(p => p.Name is "RECURRENCE-ID" or "RRULE" or "RDATE" or "EXDATE");

    private static bool IsCancelled(Block block) =>
        block.Properties.Any(p => p.Name == "STATUS" && p.Value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase));

    /// <summary>Rewrites the start and end of the event of <paramref name="block"/> in place.</summary>
    private static IcsEdit Edit(List<Logical> lines, string eol, Block block, EventTime newTime, DateTimeOffset now)
    {
        var start = block.Properties.FirstOrDefault(p => p.Name == "DTSTART")
            ?? throw new SourceException("This event has no start time, so it was not moved from the app.");
        var end = block.Properties.FirstOrDefault(p => p.Name == "DTEND");
        var startKind = Kind.Of(start);

        // A move keeps the kind of the event; a resource that disagrees with what the app showed has changed since.
        if ((newTime is AllDayEvent) != startKind.IsDate)
        {
            throw new SourceConflictException("The event was changed on the server after you saw it. Retry to move it anyway, or discard this change.");
        }

        var newStart = Render("DTSTART", newTime, isEnd: false, startKind, startKind);
        var newEnd = end is null ? null : Render("DTEND", newTime, isEnd: true, Kind.Of(end), startKind);

        var changed = !SameLine(start, newStart) || (end is not null && !SameLine(end, newEnd!));
        var lastModified = block.Properties.FirstOrDefault(p => p.Name == "LAST-MODIFIED") is { } lm ? ParseUtc(lm.Value) : null;
        if (!changed)
        {
            return new IcsEdit(string.Join(eol, lines.SelectMany(l => l.Physical)), false, lastModified);
        }

        var replace = new Dictionary<Logical, string?> { [start] = newStart };
        if (end is not null)
        {
            replace[end] = newEnd;
        }

        var stamp = "LAST-MODIFIED:" + now.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var sequence = block.Properties.FirstOrDefault(p => p.Name == "SEQUENCE");
        var addAfter = start;
        if (block.Properties.FirstOrDefault(p => p.Name == "LAST-MODIFIED") is { } existing)
        {
            replace[existing] = stamp;
        }

        if (sequence is not null)
        {
            var next = int.TryParse(sequence.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n + 1 : 1;
            replace[sequence] = "SEQUENCE:" + next.ToString(CultureInfo.InvariantCulture);
        }

        var output = new List<string>();
        foreach (var line in lines)
        {
            if (replace.TryGetValue(line, out var changedLine))
            {
                output.Add(changedLine!);
            }
            else
            {
                output.AddRange(line.Physical);
            }

            if (ReferenceEquals(line, addAfter))
            {
                if (block.Properties.All(p => p.Name != "LAST-MODIFIED"))
                {
                    output.Add(stamp);
                }

                if (sequence is null)
                {
                    output.Add("SEQUENCE:1");
                }
            }
        }

        return new IcsEdit(string.Join(eol, output), true, lastModified);
    }

    /// <summary>
    /// Adds an exception for one occurrence: a copy of the series' event without its repeat rule, with <c>RECURRENCE-ID</c> set to
    /// the original start and the new start and end. Everything else of the series' event (title, notes, alarms...) is copied.
    /// </summary>
    private static IcsEdit AddException(List<Logical> lines, List<string> physical, string eol, Block master, DateTimeOffset original, EventTime newTime, DateTimeOffset now, TimeZoneInfo zone)
    {
        var start = master.Properties.FirstOrDefault(p => p.Name == "DTSTART")
            ?? throw new SourceException("This event has no start time, so it was not moved from the app.");
        var startKind = Kind.Of(start);
        if ((newTime is AllDayEvent) != startKind.IsDate)
        {
            throw new SourceConflictException("The event was changed on the server after you saw it. Retry to move it anyway, or discard this change.");
        }

        var lastModified = master.Properties.FirstOrDefault(p => p.Name == "LAST-MODIFIED") is { } lm ? ParseUtc(lm.Value) : null;

        // The occurrence as the series generates it, written the way the series writes its start.
        EventTime generated = newTime is AllDayEvent
            ? new AllDayEvent(DateOnly.FromDateTime(original.UtcDateTime), DateOnly.FromDateTime(original.UtcDateTime).AddDays(1))
            : new TimedEvent(TimeZoneInfo.ConvertTime(original, startKind.IsFloating ? zone : TimeZoneInfo.Utc), TimeZoneInfo.ConvertTime(original, startKind.IsFloating ? zone : TimeZoneInfo.Utc));
        var sameAsGenerated = newTime switch
        {
            AllDayEvent a => generated is AllDayEvent g && a.Start == g.Start,
            TimedEvent t => t.Start == original,
            _ => false,
        };
        if (sameAsGenerated)
        {
            return new IcsEdit(string.Join(eol, physical), false, lastModified);
        }

        var skipped = new HashSet<string> { "UID", "DTSTAMP", "DTSTART", "DTEND", "DURATION", "RRULE", "RDATE", "EXDATE", "EXRULE", "RECURRENCE-ID", "SEQUENCE", "LAST-MODIFIED" };
        var copy = new List<string>
        {
            "BEGIN:VEVENT",
            "UID:" + master.Properties.First(p => p.Name == "UID").Value.Trim(),
            "DTSTAMP:" + now.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
            Render("RECURRENCE-ID", generated, isEnd: false, startKind, startKind),
            Render("DTSTART", newTime, isEnd: false, startKind, startKind),
            Render("DTEND", newTime, isEnd: true, master.Properties.FirstOrDefault(p => p.Name == "DTEND") is { } e ? Kind.Of(e) : startKind, startKind),
            "LAST-MODIFIED:" + now.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
            "SEQUENCE:" + (master.Properties.FirstOrDefault(p => p.Name == "SEQUENCE") is { } sq && int.TryParse(sq.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seq) ? seq : 0).ToString(CultureInfo.InvariantCulture),
        };
        var depth = 0;
        foreach (var line in lines.Skip(master.Begin + 1).Take(master.End - master.Begin - 1))
        {
            var upper = line.Unfolded.Trim().ToUpperInvariant();
            var isBegin = upper.StartsWith("BEGIN:", StringComparison.Ordinal);
            if (depth == 0 && !isBegin && skipped.Contains(line.Name))
            {
                continue;
            }

            copy.AddRange(line.Physical);
            depth += isBegin ? 1 : upper.StartsWith("END:", StringComparison.Ordinal) ? -1 : 0;
        }

        copy.Add("END:VEVENT");

        // After the last event of the resource, or before END:VCALENDAR when there is none (not possible here: the series is one).
        var lastEnd = Blocks(lines).Max(b => b.End);
        var output = new List<string>();
        for (var i = 0; i < lines.Count; i++)
        {
            output.AddRange(lines[i].Physical);
            if (i == lastEnd)
            {
                output.AddRange(copy);
            }
        }

        return new IcsEdit(string.Join(eol, output), true, lastModified);
    }

    /// <summary>The instant a <c>DTSTART</c> or <c>RECURRENCE-ID</c> names: midnight UTC for a date, else the UTC instant (floating times in <paramref name="zone"/>).</summary>
    private static DateTimeOffset? InstantOf(Logical property, TimeZoneInfo zone)
    {
        var kind = Kind.Of(property);
        var value = property.Value.Trim();
        if (kind.IsDate)
        {
            return DateTimeOffset.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day) ? day : null;
        }

        if (kind.IsUtc)
        {
            return ParseUtc(value);
        }

        if (!DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var wall))
        {
            return null;
        }

        var local = kind.Resolved ?? zone;
        return new DateTimeOffset(wall, local.GetUtcOffset(wall)).ToUniversalTime();
    }

    /// <summary>The <c>LAST-MODIFIED</c> of the event with this UID, for the version check; null when there is none or no such event.</summary>
    public static (bool Found, DateTimeOffset? LastModified) Probe(string text, string uid)
    {
        var block = Blocks(Unfold(text.Split('\n').Select(l => l.TrimEnd('\r')).ToList()))
            .FirstOrDefault(b => b.Properties.Any(p => p.Name == "UID" && p.Value.Trim() == uid));
        if (block is null)
        {
            return (false, null);
        }

        return (true, block.Properties.FirstOrDefault(p => p.Name == "LAST-MODIFIED") is { } lm ? ParseUtc(lm.Value) : null);
    }

    private static bool SameLine(Logical existing, string rendered) =>
        string.Equals(existing.Unfolded.Trim(), rendered, StringComparison.OrdinalIgnoreCase);

    private static DateTimeOffset? ParseUtc(string value) =>
        DateTimeOffset.TryParseExact(value.Trim(), "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed) ? parsed : null;

    /// <summary>
    /// The new property line. A UTC value stays UTC; a value with a zone the app knows keeps that zone name; a floating value
    /// stays floating; anything else is written in UTC, which every server and client reads.
    /// </summary>
    private static string Render(string name, EventTime time, bool isEnd, Kind own, Kind start)
    {
        switch (time)
        {
            case AllDayEvent a:
                var day = isEnd ? a.EndExclusive : a.Start;
                return name + ";VALUE=DATE:" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            case TimedEvent t:
                var instant = isEnd ? t.End : t.Start;
                var kind = own.Resolved is not null || own.IsUtc || own.IsFloating ? own : start;
                if (kind.IsFloating)
                {
                    return name + ":" + instant.DateTime.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
                }

                if (kind.Resolved is { } zone)
                {
                    var wall = TimeZoneInfo.ConvertTime(instant, zone).DateTime;
                    return name + ";TZID=" + kind.TzidText + ":" + wall.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
                }

                return name + ":" + instant.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            default:
                throw new ArgumentException("Unknown event time kind.", nameof(time));
        }
    }

    private sealed record Kind(bool IsDate, bool IsUtc, bool IsFloating, TimeZoneInfo? Resolved, string? TzidText)
    {
        public static Kind Of(Logical property)
        {
            var isDate = property.Params.Any(p => p.Key == "VALUE" && p.Value.Equals("DATE", StringComparison.OrdinalIgnoreCase))
                || (property.Value.Trim().Length == 8 && property.Value.Trim().All(char.IsAsciiDigit));
            if (isDate)
            {
                return new Kind(true, false, false, null, null);
            }

            if (property.Value.Trim().EndsWith('Z'))
            {
                return new Kind(false, true, false, null, null);
            }

            var tzid = property.Params.FirstOrDefault(p => p.Key == "TZID").Value;
            if (string.IsNullOrWhiteSpace(tzid))
            {
                return new Kind(false, false, true, null, null);
            }

            // Written back exactly as the file had it, so the VTIMEZONE (or well-known name) it refers to still matches.
            var resolved = ZoneResolver.Resolve(tzid);
            var needsQuotes = tzid.Contains(':', StringComparison.Ordinal) || tzid.Contains(';', StringComparison.Ordinal) || tzid.Contains(',', StringComparison.Ordinal);
            return new Kind(false, false, false, resolved?.Zone, needsQuotes && !tzid.StartsWith('"') ? "\"" + tzid + "\"" : tzid);
        }
    }

    // ---- Lines ----------------------------------------------------------------------------------

    private sealed class Logical(List<string> physical)
    {
        public List<string> Physical { get; } = physical;

        public string Unfolded { get; } = string.Concat(physical.Select((l, i) => i == 0 ? l : l[1..]));

        public string Name { get; } = NameOf(string.Concat(physical.Select((l, i) => i == 0 ? l : l[1..])));

        public Dictionary<string, string> Params { get; } = ParamsOf(string.Concat(physical.Select((l, i) => i == 0 ? l : l[1..])));

        public string Value { get; } = ValueOf(string.Concat(physical.Select((l, i) => i == 0 ? l : l[1..])));
    }

    /// <summary>One <c>VEVENT</c>: the indexes of its BEGIN and END lines and the property lines that sit directly in it (not in an alarm).</summary>
    private sealed record Block(int Begin, List<Logical> Properties)
    {
        public int End { get; set; }
    }

    private static List<Logical> Unfold(List<string> physical)
    {
        var result = new List<List<string>>();
        foreach (var line in physical)
        {
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && result.Count > 0)
            {
                result[^1].Add(line);
            }
            else
            {
                result.Add([line]);
            }
        }

        return [.. result.Select(r => new Logical(r))];
    }

    private static List<Block> Blocks(List<Logical> lines)
    {
        var blocks = new List<Block>();
        Block? current = null;
        var nested = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var upper = line.Unfolded.Trim().ToUpperInvariant();
            if (current is null)
            {
                if (upper == "BEGIN:VEVENT")
                {
                    current = new Block(i, []);
                }

                continue;
            }

            if (upper.StartsWith("BEGIN:", StringComparison.Ordinal))
            {
                nested++;
            }
            else if (upper == "END:VEVENT" && nested == 0)
            {
                current.End = i;
                blocks.Add(current);
                current = null;
            }
            else if (upper.StartsWith("END:", StringComparison.Ordinal))
            {
                nested--;
            }
            else if (nested == 0)
            {
                current.Properties.Add(line);
            }
        }

        return blocks;
    }

    private static string NameOf(string line)
    {
        var end = line.IndexOfAny([';', ':']);
        return (end < 0 ? line : line[..end]).Trim().ToUpperInvariant();
    }

    /// <summary>The index of the colon that starts the value (not one inside a quoted parameter value).</summary>
    private static int ValueStart(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
            }
            else if (line[i] == ':' && !quoted)
            {
                return i;
            }
        }

        return -1;
    }

    private static string ValueOf(string line)
    {
        var colon = ValueStart(line);
        return colon < 0 ? string.Empty : line[(colon + 1)..];
    }

    private static Dictionary<string, string> ParamsOf(string line)
    {
        var colon = ValueStart(line);
        var head = colon < 0 ? line : line[..colon];
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var parts = new List<string>();
        var builder = new StringBuilder();
        var quoted = false;
        foreach (var c in head)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }

            if (c == ';' && !quoted)
            {
                parts.Add(builder.ToString());
                builder.Clear();
            }
            else
            {
                builder.Append(c);
            }
        }

        parts.Add(builder.ToString());
        foreach (var part in parts.Skip(1))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                result[part[..eq].Trim().ToUpperInvariant()] = part[(eq + 1)..].Trim().Trim('"');
            }
        }

        return result;
    }
}
