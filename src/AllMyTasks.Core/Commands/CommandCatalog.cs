using AllMyTasks.Core.Search;

namespace AllMyTasks.Core.Commands;

/// <summary>The kind of palette result; the palette lists them in this order.</summary>
public enum PaletteGroup
{
    Command,
    Date,
    SavedFilter,
    Source,
    Item,
}

/// <summary>One thing the palette can run. Adding a command is registering one of these; the palette itself does not change.</summary>
/// <param name="Id">Stable id, used for the recently used order. Must not change between versions.</param>
/// <param name="Title">What the user sees and searches, such as "Go to today".</param>
/// <param name="Run">What to do when chosen.</param>
/// <param name="Group">Which group it is listed in.</param>
/// <param name="Keywords">Extra search words, such as "agenda" for the Upcoming view.</param>
/// <param name="Detail">Optional second line, such as a shortcut.</param>
public sealed record PaletteCommand(string Id, string Title, Action Run, PaletteGroup Group = PaletteGroup.Command, string? Keywords = null, string? Detail = null);

/// <summary>Finds and orders palette commands for what the user typed (docs/design/command-palette.md).</summary>
public static class CommandCatalog
{
    /// <summary>The most results a group shows.</summary>
    public const int DefaultLimit = 8;

    /// <summary>
    /// The commands that match <paramref name="query"/>. An empty query gives the recently used ones (newest first), so
    /// nothing is listed on a fresh install. Otherwise every word must start a word of the title or keywords; titles that
    /// start with the query come first, then recently used ones, then alphabetical order.
    /// </summary>
    public static IReadOnlyList<PaletteCommand> Rank(
        IEnumerable<PaletteCommand> commands,
        string? query,
        IReadOnlyList<string>? recent = null,
        int limit = DefaultLimit)
    {
        ArgumentNullException.ThrowIfNull(commands);
        recent ??= [];
        limit = Math.Max(limit, 0);
        var all = commands.ToList();
        var parsed = TextQuery.Parse(query);
        if (parsed.IsEmpty)
        {
            return
            [
                .. recent
                    .Select(id => all.FirstOrDefault(c => c.Id == id && c.Group == PaletteGroup.Command))
                    .OfType<PaletteCommand>()
                    .DistinctBy(c => c.Id)
                    .Take(limit),
            ];
        }

        var typed = TextMatcher.Normalize(query).Trim();
        return
        [
            .. all
                .Where(c => parsed.Matches([c.Title, c.Keywords]))
                .OrderBy(c => TextMatcher.Normalize(c.Title).StartsWith(typed, StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(c => RecentRank(recent, c.Id))
                .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)
                .Take(limit),
        ];
    }

    private static int RecentRank(IReadOnlyList<string> recent, string id)
    {
        for (var i = 0; i < recent.Count; i++)
        {
            if (recent[i] == id)
            {
                return i;
            }
        }

        return int.MaxValue;
    }
}
