using System.IO;
using System.Text.Json;

namespace EQLDamageMeter.Services;

/// <summary>
/// Item associations learned from successfully parsed quest pages.
/// </summary>
public sealed class QuestItemIndex
{
    internal static QuestItemIndex Default { get; } = new(AppPaths.Combine("quest_item_index.json"));

    private readonly object _gate = new();
    private readonly string _storePath;
    private Dictionary<string, List<string>>? _byItem;
    private bool _canSave = true;
    private bool _savePending;

    public QuestItemIndex(string storePath) => _storePath = storePath;
    public event EventHandler<EventArgs>? Changed;

    public static void Remember(string? questTitle, IEnumerable<string> itemNames) =>
        Default.ReplaceQuestItems(questTitle, itemNames);

    public static IReadOnlyList<string> LabelsFor(string? itemName) =>
        Default.QuestTitlesFor(itemName).Select(quest => "Quest · " + quest).ToArray();

    public void ReplaceQuestItems(string? questTitle, IEnumerable<string> itemNames) =>
        ReplaceQuestItems(questTitle, itemNames, null);

    internal void ReplaceQuestItems(string? questTitle, IEnumerable<string> itemNames, string? previousTitle)
    {
        if (string.IsNullOrWhiteSpace(questTitle)) return;
        var title = NormalizeQuestTitle(questTitle);
        var alias = string.IsNullOrWhiteSpace(previousTitle) ? null : NormalizeQuestTitle(previousTitle);
        if (StringComparer.OrdinalIgnoreCase.Equals(title, alias)) alias = null;
        var keys = itemNames.Select(NormalizeItemKey).Where(key => key.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            var byItem = Load();
            List<string> emptyKeys = [];
            foreach (var (key, quests) in byItem)
            {
                var keepTitle = keys.Contains(key);
                var removed = quests.RemoveAll(quest =>
                    (!keepTitle && StringComparer.OrdinalIgnoreCase.Equals(quest, title)) ||
                    StringComparer.OrdinalIgnoreCase.Equals(quest, alias));
                if (removed > 0) _savePending = true;
                if (quests.Count == 0) emptyKeys.Add(key);
            }

            foreach (var key in emptyKeys)
                byItem.Remove(key);

            foreach (var key in keys)
            {
                if (!byItem.TryGetValue(key, out var quests))
                {
                    quests = [];
                    byItem[key] = quests;
                }

                if (quests.Contains(title, StringComparer.OrdinalIgnoreCase)) continue;
                quests.Add(title);
                _savePending = true;
            }

            if (_canSave && _savePending) _savePending = !TrySave(byItem);
        }

        if (ReferenceEquals(this, Default))
        {
            ItemUseIndex.InvalidateWikiQuest(title);
            if (alias is not null) ItemUseIndex.InvalidateWikiQuest(alias);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<string> QuestTitlesFor(string? itemName)
    {
        var key = NormalizeItemKey(itemName);
        if (key.Length == 0) return [];
        lock (_gate)
        {
            var byItem = Load();
            if (!byItem.TryGetValue(key, out var quests) || quests.Count == 0) return [];
            return quests.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    internal static string NormalizeItemKey(string? itemName) =>
        SkyItemName.Normalize(itemName?.Replace('_', ' '));

    internal static string NormalizeQuestTitle(string title) => title.Replace('_', ' ').Trim();

    private Dictionary<string, List<string>> Load()
    {
        if (_byItem is not null) return _byItem;
        _byItem = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var document = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(_storePath));
            if (document is null) return _byItem;
            foreach (var pair in document)
            {
                var key = NormalizeItemKey(pair.Key);
                if (key.Length == 0 || pair.Value is null) continue;
                _byItem.TryGetValue(key, out var quests);
                var combined = pair.Value.Concat(quests ?? [])
                    .Where(title => !string.IsNullOrWhiteSpace(title))
                    .Select(NormalizeQuestTitle)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (combined.Count > 0) _byItem[key] = combined;
            }
        }
        catch (JsonException)
        {
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Do not replace user data we couldn't read, even if the directory allows writes.
            _canSave = false;
        }

        return _byItem;
    }

    private bool TrySave(Dictionary<string, List<string>> byItem)
    {
        var temporaryPath = $"{_storePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(byItem));
            File.Move(temporaryPath, _storePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
