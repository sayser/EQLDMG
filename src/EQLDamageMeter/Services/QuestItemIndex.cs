using System.IO;
using System.Security.Cryptography;
using System.Text;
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
    private readonly string _mutexName;
    private readonly List<QuestChange> _pending = [];
    private Dictionary<string, List<string>>? _byItem;

    private sealed record QuestChange(string Title, string? Alias, HashSet<string> ItemKeys);

    public QuestItemIndex(string storePath)
    {
        _storePath = Path.GetFullPath(storePath);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_storePath.ToUpperInvariant())));
        _mutexName = $@"Global\EQDM.QuestItemIndex.{hash}";
    }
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
            var change = new QuestChange(title, alias, keys);
            ApplyChange(Load(), change);
            _pending.Add(change);
            TrySavePending();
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

    private static bool ApplyChange(Dictionary<string, List<string>> byItem, QuestChange change)
    {
        var (title, alias, keys) = change;
        var changed = false;
        List<string> emptyKeys = [];
        foreach (var (key, quests) in byItem)
        {
            var keepTitle = keys.Contains(key);
            changed |= quests.RemoveAll(quest =>
                (!keepTitle && StringComparer.OrdinalIgnoreCase.Equals(quest, title)) ||
                StringComparer.OrdinalIgnoreCase.Equals(quest, alias)) > 0;
            if (quests.Count == 0) emptyKeys.Add(key);
        }

        foreach (var key in emptyKeys) byItem.Remove(key);
        foreach (var key in keys)
        {
            if (!byItem.TryGetValue(key, out var quests)) byItem[key] = quests = [];
            if (quests.Contains(title, StringComparer.OrdinalIgnoreCase)) continue;
            quests.Add(title);
            changed = true;
        }
        return changed;
    }

    private Dictionary<string, List<string>> Load()
    {
        if (_byItem is not null) return _byItem;
        try { return _byItem = ReadIndex(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return _byItem = new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private Dictionary<string, List<string>> ReadIndex()
    {
        var byItem = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = new FileStream(_storePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var document = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(stream);
            if (document is null) return byItem;
            foreach (var pair in document)
            {
                var key = NormalizeItemKey(pair.Key);
                if (key.Length == 0 || pair.Value is null) continue;
                byItem.TryGetValue(key, out var quests);
                var combined = pair.Value.Concat(quests ?? [])
                    .Where(title => !string.IsNullOrWhiteSpace(title))
                    .Select(NormalizeQuestTitle)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (combined.Count > 0) byItem[key] = combined;
            }
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        return byItem;
    }

    private void TrySavePending()
    {
        try
        {
            using var mutex = new Mutex(false, _mutexName);
            try { if (!mutex.WaitOne(TimeSpan.FromMilliseconds(250))) return; }
            catch (AbandonedMutexException) { }
            try
            {
                var merged = ReadIndex();
                var changed = false;
                foreach (var change in _pending) changed |= ApplyChange(merged, change);
                if (changed) Save(merged);
                _byItem = merged;
                _pending.Clear();
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Keep the new associations in memory and retry on the next change.
        }
    }

    private void Save(Dictionary<string, List<string>> byItem)
    {
        var temporaryPath = $"{_storePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(byItem));
            File.Move(temporaryPath, _storePath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
