using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using EQLDamageMeter.Models;

namespace EQLDamageMeter.Services;

/// <summary>
/// Quest labels for loot rows, from the bundled Sky catalog, parsed quests,
/// and confirmed item uses looked up while viewing possible drops.
/// </summary>
public static class ItemUseIndex
{
    private static readonly Lazy<Dictionary<string, string[]>> SkyUses = new(BuildSkyUses);
    private static readonly ConcurrentDictionary<string, string[]> WikiUses = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> ParsedQuestTitles = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> QuestsFor(string? itemName)
    {
        var key = QuestItemIndex.NormalizeItemKey(itemName);
        if (key.Length == 0) return [];
        return SkyUses.Value.TryGetValue(key, out var uses) ? uses : [];
    }

    public static void SetWikiQuests(string itemName, IEnumerable<string> questTitles)
    {
        var key = QuestItemIndex.NormalizeItemKey(itemName);
        if (key.Length == 0) return;
        var titles = questTitles.Where(title => !EqWikiQuestCatalog.IsExcludedTitle(title))
            .Select(QuestItemIndex.NormalizeQuestTitle)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (titles.Length == 0) WikiUses.TryRemove(key, out _);
        else WikiUses[key] = titles;
    }

    // A quest parsed directly in this session is authoritative over any older item-side links.
    internal static void InvalidateWikiQuest(string questTitle) => ParsedQuestTitles.TryAdd(questTitle, 0);

    public static string Summary(string? itemName)
    {
        var key = QuestItemIndex.NormalizeItemKey(itemName);
        if (key.Length == 0) return string.Empty;
        WikiUses.TryGetValue(key, out var fromWiki);
        var labels = QuestsFor(key).Concat(QuestItemIndex.LabelsFor(key))
            .Concat((fromWiki ?? []).Where(quest => !ParsedQuestTitles.ContainsKey(quest))
                .Select(quest => "Quest · " + quest))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray();
        return labels.Length == 0 ? string.Empty : "Quests: " + string.Join(", ", labels);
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
                        var key = QuestItemIndex.NormalizeItemKey(item.ItemName);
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
