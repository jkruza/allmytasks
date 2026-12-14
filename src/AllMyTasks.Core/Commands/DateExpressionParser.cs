using System.Globalization;
using AllMyTasks.Core.Search;

namespace AllMyTasks.Core.Commands;

/// <summary>
/// Reads the short date phrases of the command palette (docs/design/command-palette.md#date-phrases). Only unambiguous
/// forms are accepted; anything else gives null so the palette shows no date result.
/// </summary>
public static class DateExpressionParser
{
    /// <summary>
    /// Understands: <c>today</c>, <c>tomorrow</c>, <c>yesterday</c>, <c>yyyy-MM-dd</c>, a weekday name (the next such day, today
    /// included), <c>next &lt;weekday&gt;</c> (that day in the following week), <c>in N days|weeks</c>, and a day with a month
    /// name (<c>24 dec</c>, <c>dec 24</c>, optionally followed by a year). Weekday and month names are the English ones and
    /// those of <paramref name="culture"/>; case and accents are ignored.
    /// </summary>
    /// <param name="text">What the user typed.</param>
    /// <param name="today">Today's date in the display zone.</param>
    /// <param name="firstDayOfWeek">First day of the week, which decides what "next friday" means.</param>
    /// <param name="culture">Supplies the day and month names.</param>
    public static DateOnly? Parse(string? text, DateOnly today, DayOfWeek firstDayOfWeek, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        if (trimmed.Length == 10 && DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso))
        {
            return iso;
        }

        var words = TextMatcher.Normalize(trimmed).Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        switch (words)
        {
            case ["today"]:
                return today;
            case ["tomorrow"]:
                return today.AddDays(1);
            case ["yesterday"]:
                return today.AddDays(-1);
            case [var day] when WeekdayOf(day, culture) is { } weekday:
                return today.AddDays((weekday - today.DayOfWeek + 7) % 7);
            case ["next", var day] when WeekdayOf(day, culture) is { } weekday:
                var startOfNextWeek = today.AddDays(7 - ((today.DayOfWeek - firstDayOfWeek + 7) % 7));
                return startOfNextWeek.AddDays((weekday - firstDayOfWeek + 7) % 7);
            case ["in", var count, var unit] when int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 1000:
                return unit switch
                {
                    "day" or "days" => today.AddDays(n),
                    "week" or "weeks" => today.AddDays(7 * n),
                    _ => null,
                };
        }

        return ParseDayAndMonth(words, today, culture);
    }

    private static DateOnly? ParseDayAndMonth(string[] words, DateOnly today, CultureInfo culture)
    {
        if (words.Length is < 2 or > 3)
        {
            return null;
        }

        int? day = null;
        int? month = null;
        int? year = null;
        foreach (var word in words)
        {
            if (int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                if (word.Length == 4 && year is null)
                {
                    year = number;
                }
                else if (word.Length <= 2 && day is null)
                {
                    day = number;
                }
                else
                {
                    return null;
                }
            }
            else if (MonthOf(word, culture) is { } m && month is null)
            {
                month = m;
            }
            else
            {
                return null;
            }
        }

        if (day is null || month is null)
        {
            return null;
        }

        if (year is { } given)
        {
            return given is >= 1 and <= 9999 && day <= DateTime.DaysInMonth(given, month.Value) && day >= 1
                ? new DateOnly(given, month.Value, day.Value)
                : null;
        }

        // Without a year, the next such date (up to four years ahead, so 29 feb finds the next leap year).
        for (var candidateYear = today.Year; candidateYear <= today.Year + 4; candidateYear++)
        {
            if (day >= 1 && day <= DateTime.DaysInMonth(candidateYear, month.Value))
            {
                var candidate = new DateOnly(candidateYear, month.Value, day.Value);
                if (candidate >= today)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static DayOfWeek? WeekdayOf(string word, CultureInfo culture)
    {
        if (word.Length < 3)
        {
            return null;
        }

        foreach (var weekday in Enum.GetValues<DayOfWeek>())
        {
            if (NamesOf(weekday, culture).Contains(word))
            {
                return weekday;
            }
        }

        return null;
    }

    private static HashSet<string> NamesOf(DayOfWeek weekday, CultureInfo culture)
    {
        var format = culture.DateTimeFormat;
        return
        [
            TextMatcher.Normalize(CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(weekday)),
            TextMatcher.Normalize(CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedDayName(weekday)),
            TextMatcher.Normalize(format.GetDayName(weekday)),
            TextMatcher.Normalize(format.GetAbbreviatedDayName(weekday).TrimEnd('.')),
        ];
    }

    private static int? MonthOf(string word, CultureInfo culture)
    {
        if (word.Length < 3)
        {
            return null;
        }

        var format = culture.DateTimeFormat;
        for (var month = 1; month <= 12; month++)
        {
            var names = new[]
            {
                CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month),
                CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(month),
                format.GetMonthName(month),
                format.GetAbbreviatedMonthName(month).TrimEnd('.'),
                format.MonthGenitiveNames[month - 1],
            };
            if (names.Any(n => TextMatcher.Normalize(n) == word))
            {
                return month;
            }
        }

        return null;
    }
}
