using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using EQLDamageMeter.Models;

namespace EQLDamageMeter.Services;

public sealed class EqWikiQuestCatalog
{
    public const int CacheVersion = 2;

    private readonly string _cachePath;
    private readonly HttpClient _http;
    private static readonly HttpClient Http = CreateClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// Index / list pages that are in Category:Quests but are not trackable quests.
    /// </summary>
    private static readonly HashSet<string> ExcludedTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Class Race Quest List",
        "Class Epic Quest List",
        "Popular Quests by Level",
        "Popular Quests by Reward",
        "Deity Specific Quests",
        "All Positive Faction Quests",
        "Armor Size",
        "Quests"
    };

    /// <summary>
    /// Wiki era categories marked Out of Era by Template:PageEra (eqlwiki).
    /// </summary>
    private static readonly string[] OutOfEraCategories =
    [
        "Category:Velious Era",
        "Category:Luclin Era",
        "Category:Chardok Era",
        "Category:Chardok Revamp Era",
        "Category:FearHateRevamp Era",
        "Category:Hole VP Era",
        "Category:WarrensFearHateRevamp Era",
        "Category:UNKNOWN ERA, please correct!",
        "Category:Unimplemented Quests"
    ];

    private QuestCatalogDocument? _catalog;

    public EqWikiQuestCatalog(string? cachePath = null, HttpClient? http = null)
    {
        _cachePath = cachePath ?? AppPaths.Combine("quest_catalog.json");
        _http = http ?? Http;
    }

    public IReadOnlyList<string> Titles => _catalog?.Titles ?? [];
    public DateTime? FetchedAtUtc => _catalog?.FetchedAtUtc;
    public bool IsLoaded => Titles.Count > 0;
    // Older catalogs still provide offline suggestions, but don't defer fetching the expanded Kunark list.
    public bool NeedsRefresh => _catalog is not { Version: CacheVersion, Titles.Count: > 0 } catalog ||
                                DateTime.UtcNow - catalog.FetchedAtUtc >= TimeSpan.FromDays(1);

    public void LoadCached()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;
            var document = JsonSerializer.Deserialize<QuestCatalogDocument>(File.ReadAllText(_cachePath), JsonOptions);
            if (document?.Titles is not { Count: > 0 }) return;
            document.Titles = NormalizeTitles(document.Titles);
            if (document.Titles.Count > 0)
                _catalog = document;
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (JsonException)
        {
        }
    }

    public async Task<(bool Ok, string? Error)> RefreshAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var titles = await FetchCategoryTitlesAsync("Category:Quests", "page", cancellationToken);

            // Some pages (e.g. Testament of Vanear Quest) appear under their
            // class categories but are missing the top-level Quests tag.
            foreach (var category in await FetchCategoryTitlesAsync("Category:Quests", "subcat", cancellationToken))
            {
                if (IsQuestCategory(category) && !IsUnsupportedCategory(category))
                    titles.AddRange(await FetchCategoryTitlesAsync(category, "page", cancellationToken));
            }

            var exclusions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var category in OutOfEraCategories)
                exclusions.UnionWith(await FetchCategoryTitlesAsync(category, "page", cancellationToken));

            var document = new QuestCatalogDocument
            {
                Version = CacheVersion,
                FetchedAtUtc = DateTime.UtcNow,
                Titles = NormalizeTitles(titles.Where(title => !exclusions.Contains(title)))
            };
            cancellationToken.ThrowIfCancellationRequested();
            if (document.Titles.Count == 0)
                return (false, "No supported quests were returned from the wiki.");

            await TrySaveAsync(document, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _catalog = document;
            return (true, null);
        }
        catch (HttpRequestException)
        {
            return (false, "Could not reach eqlwiki.com. Check your network connection.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, "The wiki request timed out.");
        }
        catch (IOException)
        {
            return (false, "Could not read the wiki response.");
        }
        catch (JsonException)
        {
            return (false, "The wiki response could not be read.");
        }
    }

    private async Task TrySaveAsync(QuestCatalogDocument document, CancellationToken cancellationToken)
    {
        var temporaryPath = $"{_cachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(document, JsonOptions),
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, _cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only or inaccessible cache does not make the downloaded catalog unusable.
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public IReadOnlyList<string> FindMatches(string query, int limit = 250)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var needle = NormalizeTitle(query);
        // Prefer titles that start with the query, then alphabetical contains matches.
        var startsWith = new List<string>();
        var contains = new List<string>();
        foreach (var title in Titles)
        {
            if (!title.Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;
            if (title.StartsWith(needle, StringComparison.OrdinalIgnoreCase)) startsWith.Add(title);
            else contains.Add(title);
        }

        return startsWith.Concat(contains).Take(limit).ToArray();
    }

    public bool TryResolveTitle(string query, out string title)
    {
        if (TryGetExactTitle(query, out title)) return true;
        var matches = FindMatches(query, 2);
        if (matches.Count != 1) return false;
        title = matches[0];
        return true;
    }

    internal bool TryGetExactTitle(string query, out string title)
    {
        title = "";
        if (string.IsNullOrWhiteSpace(query)) return false;
        var needle = NormalizeTitle(query);
        title = Titles.FirstOrDefault(item => item.Equals(needle, StringComparison.OrdinalIgnoreCase)) ?? "";
        return title.Length > 0;
    }

    public static bool IsExcludedTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return true;
        return ExcludedTitles.Contains(NormalizeTitle(title));
    }

    public static bool IsQuestCategory(string category)
    {
        var name = NormalizeCategory(category);
        return name.Equals("Quests", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(" Quests", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsUnsupportedCategory(string category) =>
        OutOfEraCategories.Any(excluded => NormalizeCategory(excluded).Equals(
            NormalizeCategory(category), StringComparison.OrdinalIgnoreCase));

    private static string NormalizeCategory(string category) =>
        (category.StartsWith("Category:", StringComparison.OrdinalIgnoreCase) ? category[9..] : category)
        .Replace('_', ' ').Trim();

    private static string NormalizeTitle(string title) => title.Replace('_', ' ').Trim();

    private static List<string> NormalizeTitles(IEnumerable<string> titles) =>
        titles
            .Where(title => !IsExcludedTitle(title))
            .Select(NormalizeTitle)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(title => title, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private async Task<List<string>> FetchCategoryTitlesAsync(string categoryTitle, string memberType,
        CancellationToken cancellationToken)
    {
        var titles = new List<string>();
        string? continueToken = null;
        do
        {
            var url =
                "https://eqlwiki.com/api.php?action=query&list=categorymembers" +
                "&cmtitle=" + Uri.EscapeDataString(categoryTitle) +
                "&cmtype=" + memberType + "&cmlimit=500&format=json" +
                (continueToken is null
                    ? string.Empty
                    : "&cmcontinue=" + Uri.EscapeDataString(continueToken));
            await using var stream = await _http.GetStreamAsync(url, cancellationToken);
            var payload = await JsonSerializer.DeserializeAsync<CategoryMembersResponse>(stream,
                cancellationToken: cancellationToken);
            if (payload?.Query?.CategoryMembers is null)
                throw new JsonException($"Wiki did not return members for {categoryTitle}.");
            if (payload?.Query?.CategoryMembers is { Count: > 0 } members)
            {
                foreach (var member in members)
                {
                    if (string.IsNullOrWhiteSpace(member.Title)) continue;
                    titles.Add(NormalizeTitle(member.Title));
                }
            }

            continueToken = payload?.Continue?.CmContinue;
        } while (!string.IsNullOrWhiteSpace(continueToken));

        return titles;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppUpdateService.ProductUserAgent);
        return client;
    }

    private sealed class CategoryMembersResponse
    {
        [JsonPropertyName("continue")]
        public ContinueToken? Continue { get; set; }

        [JsonPropertyName("query")]
        public QueryBlock? Query { get; set; }
    }

    private sealed class ContinueToken
    {
        [JsonPropertyName("cmcontinue")]
        public string? CmContinue { get; set; }
    }

    private sealed class QueryBlock
    {
        [JsonPropertyName("categorymembers")]
        public List<CategoryMember>? CategoryMembers { get; set; }
    }

    private sealed class CategoryMember
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }
    }
}
