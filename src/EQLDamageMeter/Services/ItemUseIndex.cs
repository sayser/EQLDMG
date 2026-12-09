using System.IO;
using System.Text.Json;
using EQLDamageMeter.Models;

namespace EQLDamageMeter.Services;

/// <summary>
/// Local map from an item name to the Plane of Sky quests that require it.
/// Wiki backlinks are merged on top of this when the loot table loads.
/// </summary>
public static class ItemUseIndex
{
    private static readonly Lazy<Dictionary<string, string[]>> SkyUses = new(BuildSkyUses);

    public static IReadOnlyList<string> QuestsFor(string? itemName)
    {
        var key = SkyItemName.Normalize(itemName);
        if (key.Length == 0) return [];
        return SkyUses.Value.TryGetValue(key, out var uses) ? uses : [];
    }

    public static string Summary(string? itemName)
    {
        var quests = QuestsFor(itemName);
        return quests.Count == 0 ? string.Empty : "Quests: " + string.Join(", ", quests);
    }

    private static Dictionary<string, string[]> BuildSkyUses()
    {
        var bag = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = typeof(ItemUseIndex).Assembly
                .GetManifestResourceStream("EQLDamageMeter.Assets.Data.sky_catalog.json");
            if (stream is null) return new(StringComparer.OrdinalIgnoreCase);
            using var reader = new StreamReader(stream);
            var document = JsonSerializer.Deserialize<SkyCatalogDocument>(reader.ReadToEnd());
            if (document?.Classes is null) return new(StringComparer.OrdinalIgnoreCase);
            foreach (var cls in document.Classes)
            {
                foreach (var reward in cls.Rewards)
                {
                    var label = $"Plane of Sky · {cls.ClassName} · {ShortQuest(reward.QuestName, cls.ClassName)}";
                    foreach (var item in reward.RequiredItems)
                    {
                        var key = SkyItemName.Normalize(item.ItemName);
                        if (key.Length == 0) continue;
                        if (!bag.TryGetValue(key, out var set))
                        {
                            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            bag[key] = set;
                        }

                        set.Add(label);
                    }
                }
            }
        }
        catch (JsonException)
        {
        }
        catch (IOException)
        {
        }

        return bag.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.OrderBy(label => label, StringComparer.OrdinalIgnoreCase).Take(12).ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static string ShortQuest(string questName, string className)
    {
        if (string.IsNullOrWhiteSpace(questName)) return "Quest";
        var trimmed = questName.Trim();
        if (!string.IsNullOrWhiteSpace(className) &&
            trimmed.StartsWith(className, StringComparison.OrdinalIgnoreCase))
        {
            var rest = trimmed[className.Length..].TrimStart(' ', '-', '·');
            if (rest.Length > 0) return rest;
        }

        return trimmed;
    }
}
