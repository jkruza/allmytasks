using System.Text.Json;
using AllMyTasks.Core.Storage;

namespace AllMyTasks.Core.Commands;

/// <summary>Remembers which palette commands were used last, in the settings store. Only ids are kept, never what was typed.</summary>
public sealed class RecentCommands(ISettingsStore settings)
{
    /// <summary>The settings key.</summary>
    public const string Key = "palette.recent";

    /// <summary>How many ids are kept.</summary>
    public const int Capacity = 8;

    /// <summary>Command ids, newest first. A missing or damaged value gives an empty list.</summary>
    public async Task<IReadOnlyList<string>> LoadAsync(CancellationToken cancellationToken = default)
    {
        var json = await settings.GetAsync(Key, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json)?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().Take(Capacity).ToList() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Moves <paramref name="id"/> to the front.</summary>
    public async Task RecordAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var current = await LoadAsync(cancellationToken).ConfigureAwait(false);
        var next = new[] { id }.Concat(current.Where(c => c != id)).Take(Capacity).ToList();
        await settings.SetAsync(Key, JsonSerializer.Serialize(next), cancellationToken).ConfigureAwait(false);
    }
}
