using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using EQLDamageMeter.Models;
using EQLDamageMeter.Services;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunQuestRegressionTests() =>
        RunQuestRegressionTestsAsync().GetAwaiter().GetResult();

    private static async Task RunQuestRegressionTestsAsync()
    {
        const string crusader = """
            {{Kunark Era}}
            == Rewards ==
            <ul><li>{{:Greenmist}}</li></ul>
            == Checklist ==
            *** Give [[A Bone Key]], [[A Bone Necklace]], and [[A Stone Key]] to [[an enslaved iksar]] in [[Droga Jail]] to receive [[Coarse Iron Needle]]
            *** <s>Kill [[a goblin prison warden]] in [[Droga Jail]] and loot [[Droga Jail Key]]</s>
            ** Kill [[a Alchemist`s Acolyte]] in Chardok's Lower Caves and loot [[Greenish Metal Shard]]
            ** COMBINE FIRST!!! 4 [[Sarnak Whelp Head]] from [[a sarnak whelp]]
            ** Buy a [[Shovel]]
            ** Give [[Coin]] to [[Tracker Azeal]] in [[Firiona Vie]]
            ** In the [[Always Works|Dalnir Grand Forge]] combine [[Greenmist Design Pattern]], [[Chunk of Tynnonium]], and [[Hammer of 1406]] to receive [[Greenmist Khukri Blade]]
            ** Kill [[a goblin penkeeper]] in [[Droga Jail]] and loot
            *** [[Obsidian Token]]
            ** Speak to [[Guard Captain Rook]] in [[Town of Rook]]
            ** Collect <DEL class="old">[[Obsolete Token]]
            and <strike>[[Nested Crown]]</strike></DEL> [[Active Talisman]].
            <!-- ** Loot [[Hidden Crown]] from [[Hidden Mob]]. -->
            ** Loot <s/>[[Visible Talisman]].
            == Walkthrough ==
            ### Unrelated wiki formatting
            === Fourth step ===
            * Pickup [[Rile's Shattered Blade]] in [[Karnor's Castle]].
            === See also ===
            * Loot [[Unrelated Staff]].
            == Related Quests ==
            * Finish [[Visceral Dagger]].
            """;
        var parsed = EqWikiQuestParser.Parse("Crusader's Tests", crusader);
        Check("Greenmist checklist recognizes active components without labeling their source NPCs or zones",
            new[] { "Greenish Metal Shard", "Shovel", "Coin", "Chunk of Tynnonium", "Obsidian Token",
                    "Greenmist", "A Bone Necklace", "Rile's Shattered Blade", "Visible Talisman", "Sarnak Whelp Head" }
                .All(parsed.SuggestedItems.Contains) &&
            !new[] { "Tracker Azeal", "Droga Jail", "Guard Captain Rook", "Always Works", "Town of Rook",
                    "Visceral Dagger", "Unrelated Staff" }
                .Any(parsed.SuggestedItems.Contains), string.Join(", ", parsed.SuggestedItems));
        Check("Struck and commented-out components never appear in the checklist or its suggested items",
            parsed.SuggestedItems.Contains("Active Talisman") &&
            !new[] { "Droga Jail Key", "Obsolete Token", "Nested Crown", "Hidden Crown" }
                .Any(item => parsed.SuggestedItems.Contains(item) || parsed.ChecklistLines.Any(line => line.Contains(item))));
        Check("A historical era template in a comment does not hide an active Kunark quest",
            !EqWikiQuestParser.IsOutOfEraWikitext("<!-- {{Velious Era}} --> {{Kunark Era}}"));
        var dagger = EqWikiQuestParser.Parse("Visceral Dagger", """
            == Walkthrough ==
            * Kill [[an undead blacksmith]]. He drops a [[Forge Hammer of Dalnir]].
            """);
        Check("A drop instruction identifies the hammer, not the NPC",
            dagger.SuggestedItems.Contains("Forge Hammer of Dalnir") &&
            !dagger.SuggestedItems.Contains("an undead blacksmith"));
        Check("Item names retain their proper article after the grammatical article",
            SessionLootParser.TryReadLootedItemName("--You have looted a A Bone Key from a skeleton's corpse.--",
                out var key) && key == "A Bone Key" && parsed.SuggestedItems.Contains(key));

        using var root = new QuestFixtureDirectory();
        await CheckQuestCatalogRegressionAsync(root.Path);
        await CheckQuestLearningRegressionAsync(root.Path);

        var item = new SessionLootItem { Name = "Verify Wiki Component +2" };
        ItemUseIndex.SetWikiQuests(item.Name, ["Verify_Kunark_Trial", "verify kunark trial", "Class Epic Quest List"]);
        Check("Loot rows reuse the confirmed wiki quest for an upgraded drop without opening its quest page",
            SessionLootItemRowViewModel.From(item).Uses.Equals("Quests: Quest · Verify Kunark Trial") &&
            new WikiLootItemViewModel(item.Name, "Rare").Uses.Equals("Quests: Quest · Verify Kunark Trial"));
        ItemUseIndex.SetWikiQuests(item.Name, []);
        Check("A successful wiki result with no confirmed quest removes the previous wiki-only label",
            string.IsNullOrEmpty(SessionLootItemRowViewModel.From(item).Uses));
    }

    private static async Task CheckQuestCatalogRegressionAsync(string root)
    {
        var cache = Path.Combine(root, "quests.json");
        var oldTitles = new[] { "Cabilis Pale Ale (Cabilis)", "Cabilis Pale Ale (Firiona Vie)" };
        File.WriteAllText(cache, JsonSerializer.Serialize(new { FetchedAtUtc = DateTime.UtcNow, Titles = oldTitles }));
        using var http = new HttpClient(new QuestCatalogFixtureHandler());
        var catalog = new EqWikiQuestCatalog(cache, http);
        catalog.LoadCached();
        Check("Fresh legacy catalog still suggests titles but refreshes under the new Kunark rules",
            catalog.NeedsRefresh && catalog.FindMatches("Cabilis_Pale_Ale").Count == 2 &&
            !catalog.TryResolveTitle("Cabilis Pale Ale", out _));
        var persisted = await catalog.RefreshAsync();
        var reloaded = new EqWikiQuestCatalog(cache);
        reloaded.LoadCached();
        Check("Refreshed catalog versions its cache and retains current-era pages from subcategories",
            persisted.Ok && !reloaded.NeedsRefresh &&
            reloaded.Titles.SequenceEqual(["Crusader's Tests", "Testament of Vanear Quest"]));

        // Moving the temporary JSON over a directory fails even when the process has full filesystem rights.
        var blockedCache = Directory.CreateDirectory(Path.Combine(root, "blocked-cache")).FullName;
        var readOnlyCatalog = new EqWikiQuestCatalog(blockedCache, http);
        var fetched = await readOnlyCatalog.RefreshAsync();
        Check("An unwritable cache leaves the freshly fetched catalog usable",
            fetched.Ok && readOnlyCatalog.Titles.SequenceEqual(reloaded.Titles) && !readOnlyCatalog.NeedsRefresh &&
            !Directory.EnumerateFiles(root, "blocked-cache.*.tmp").Any());

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { await catalog.RefreshAsync(canceled.Token); }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested)
        {
            Check("Canceled catalog refresh preserves the current catalog", catalog.Titles.SequenceEqual(reloaded.Titles));
            return;
        }
        Check("Canceled catalog refresh does not report success", false);
    }

    private static async Task CheckQuestLearningRegressionAsync(string root)
    {
        var path = Path.Combine(root, "index.json");
        File.WriteAllText(path, """
            {"Droga Jail Key": ["Crusader's Tests", "Other Quest", "Old Crusader Title"], "Greenish Metal Shard": ["Crusader's Tests"],
             "Greenish_Metal_Shard +1": ["A Second Quest"]}
            """);
        var index = new QuestItemIndex(path);
        var catalogPath = Path.Combine(root, "ambiguous-quests.json");
        File.WriteAllText(catalogPath, JsonSerializer.Serialize(new QuestCatalogDocument
        {
            Version = EqWikiQuestCatalog.CacheVersion,
            FetchedAtUtc = DateTime.UtcNow,
            Titles = ["Cabilis Pale Ale (Cabilis)", "Cabilis Pale Ale (Firiona Vie)", "Champion's Test (Old)"]
        }));
        var catalog = new EqWikiQuestCatalog(catalogPath);
        catalog.LoadCached();
        var stale = new TaskCompletionSource<(QuestDetails?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<string>();
        var staleToken = CancellationToken.None;
        var loadResponse = (Details: (QuestDetails?)null, Error: (string?)EqWikiQuestParser.PageNotFound);
        var tracker = new QuestTrackerViewModel(catalog, (title, token) =>
        {
            requests.Add(title);
            if (title == "Champio")
                return Task.FromResult<(QuestDetails?, string?)>((null, EqWikiQuestParser.PageNotFound));
            if (title != "Canceled Quest") return Task.FromResult(loadResponse);
            staleToken = token;
            return stale.Task;
        }, index);
        var ambiguous = false;
        tracker.AmbiguousSearchSubmitted += (_, _) => ambiguous = true;
        tracker.SearchText = "Cabilis Pale Ale";
        await tracker.LoadSelectedSearchAsync();
        Check("Ambiguous submit checks the full title before opening cached suggestions",
            ambiguous && requests.SequenceEqual(["Cabilis Pale Ale"]) && tracker.FindMatches(tracker.SearchText).Count == 2);

        ambiguous = false;
        requests.Clear();
        loadResponse = (new QuestDetails { Title = "Cabilis Pale Ale" }, null);
        await tracker.LoadSelectedSearchAsync();
        Check("An uncached exact page wins over several cached partial matches",
            !ambiguous && requests.SequenceEqual(["Cabilis Pale Ale"]) && tracker.SelectedQuest?.Title == "Cabilis Pale Ale");

        requests.Clear();
        tracker.SearchText = "Champion's Test";
        loadResponse = (new QuestDetails { Title = "Champion's Test" }, null);
        await tracker.LoadSelectedSearchAsync();
        Check("An uncached exact page wins over one cached partial match",
            requests.SequenceEqual(["Champion's Test"]) && tracker.SelectedQuest?.Title == "Champion's Test");

        requests.Clear();
        tracker.SearchText = "Champio";
        loadResponse = (new QuestDetails { Title = "Champion's Test (Old)" }, null);
        await tracker.LoadSelectedSearchAsync();
        Check("A confirmed missing page can still fall back to its sole cached suggestion",
            requests.SequenceEqual(["Champio", "Champion's Test (Old)"]) &&
            tracker.SelectedQuest?.Title == "Champion's Test (Old)");

        tracker.SearchText = "Crusader's Tests";
        loadResponse = (null, "Wiki request failed.");
        await tracker.LoadSelectedSearchAsync();
        Check("A failed quest load never replaces learned associations",
            index.QuestTitlesFor("Droga Jail Key").Contains("Crusader's Tests"));

        tracker.SearchText = "Canceled Quest";
        var staleLoad = tracker.LoadSelectedSearchAsync();
        tracker.SearchText = "Old Crusader Title";
        loadResponse = (new QuestDetails { Title = "Crusader's Tests", SuggestedItems = ["Greenish Metal Shard"] }, null);
        await tracker.LoadSelectedSearchAsync();
        stale.SetResult((new QuestDetails { Title = "Canceled Quest", SuggestedItems = ["Phantom Item"] }, null));
        await staleLoad;
        var reloaded = new QuestItemIndex(path);
        Check("Successful loads replace stale learned items but preserve other quests and normalized legacy keys",
            reloaded.QuestTitlesFor("Droga Jail Key").SequenceEqual(["Other Quest"]) &&
            reloaded.QuestTitlesFor("greenish metal shard +3").SequenceEqual(["A Second Quest", "Crusader's Tests"]));
        Check("A canceled old request cannot replace either the current details or learned associations",
            staleToken.IsCancellationRequested && tracker.SelectedQuest?.Title == "Crusader's Tests" &&
            !tracker.IsBusy && reloaded.QuestTitlesFor("Phantom Item").Count == 0);

        loadResponse = (new QuestDetails { Title = "Crusader's Tests" }, null);
        await tracker.LoadSelectedSearchAsync();
        Check("A successful parse with no items clears the old associations for that quest only",
            index.QuestTitlesFor("Greenish Metal Shard").SequenceEqual(["A Second Quest"]));

        // Reading a directory as a file is denied on Windows without changing any ACLs.
        var denied = Directory.CreateDirectory(Path.Combine(root, "unreadable-index")).FullName;
        var unreadableIndex = new QuestItemIndex(denied);
        Check("An unreadable index is an empty cache, not a loot-row failure",
            unreadableIndex.QuestTitlesFor("Fixture").Count == 0);
        unreadableIndex.ReplaceQuestItems("Learned Offline", ["Fixture"]);
        Check("An unreadable index can still learn new associations in memory",
            unreadableIndex.QuestTitlesFor("Fixture").SequenceEqual(["Learned Offline"]));

        var shared = Path.Combine(root, "shared-index.json");
        var writerA = new QuestItemIndex(shared);
        var writerB = new QuestItemIndex(shared);
        _ = writerA.QuestTitlesFor("Shared Prize");
        _ = writerB.QuestTitlesFor("Shared Prize");
        writerA.ReplaceQuestItems("First Quest", ["Shared Prize"]);
        writerB.ReplaceQuestItems("Second Quest", ["Shared Prize"]);
        Check("Independent index instances merge their latest on-disk quest changes",
            new QuestItemIndex(shared).QuestTitlesFor("Shared Prize").SequenceEqual(["First Quest", "Second Quest"]));
        writerA.ReplaceQuestItems("First Quest", []);
        Check("Replacing a quest list does not erase another writer's associations",
            new QuestItemIndex(shared).QuestTitlesFor("Shared Prize").SequenceEqual(["Second Quest"]));

        var itemPage = """
            {{Item
            |usedin = <!-- [[Old Quest]] -->
            |quest = [[Active Quest]]
            }}
            <!-- == Related Quests ==
            * [[Deleted Quest]]
            -->
            == Related Quests ==
            * [[Live Walkthrough]] <nowiki>[[Example Quest]]</nowiki>
            """;
        HashSet<string> quests = [], confirmed = [], recipes = [];
        EqWikiItemUses.CollectPageUses(itemPage, quests, confirmed, recipes);
        Check("Only active item-page assertions become quest flags",
            confirmed.SetEquals(["Active Quest", "Live Walkthrough"]) && quests.SetEquals(confirmed) &&
            EqWikiItemUses.ParseExplicitQuestLinks(itemPage).SequenceEqual(["Active Quest"]));
    }

    private sealed class QuestCatalogFixtureHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            string[] titles = query switch
            {
                var q when q.Contains("cmtitle=Category:Quests&cmtype=page&", StringComparison.Ordinal) =>
                    ["Crusader's Tests", "10th Coldain Ring Quest"],
                var q when q.Contains("cmtitle=Category:Quests&cmtype=subcat&", StringComparison.Ordinal) =>
                    ["Category:Cleric Quests"],
                var q when q.Contains("cmtitle=Category:Cleric Quests&", StringComparison.Ordinal) =>
                    ["Testament of Vanear Quest"],
                var q when q.Contains("cmtitle=Category:Velious Era&", StringComparison.Ordinal) =>
                    ["10th Coldain Ring Quest"],
                _ => []
            };
            var payload = JsonSerializer.Serialize(new { query = new { categorymembers = titles.Select(title => new { title }) } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class QuestFixtureDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("eqdm-quest-");
        public string Path => _root.FullName;
        public void Dispose() => _root.Delete(recursive: true);
    }
}
