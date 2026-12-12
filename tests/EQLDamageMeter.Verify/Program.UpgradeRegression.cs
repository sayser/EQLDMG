using EQLDamageMeter.Services;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private const string UpgradeHiltTitle = "Severely Damaged Dragon Head Hilt";
    private const string UpgradeJaggedTitle = "Jagged Blade of War";
    private const string UpgradeHiltStats = "MAGIC ITEM  LORE ITEM  NO DROP\nWT: 0.5  Size: SMALL\nClass: ALL\nRace: ALL";
    private const string UpgradeJaggedStats =
        "Slot: PRIMARY\nSkill: 2H Slashing  Atk Delay: 41\nDMG: 36\nSTR: +20  DEX: +15  STA: +15  HP: +100\nWT: 6.0";
    private const string UpgradeAmplificationWiki = """
        {{Spellpagesmart|
        | spellname = Amplification
        | description = Focuses the power of your voice, causing all songs that use the singing skill to increase in power by 10%.
        | classes =
        * [[Bard]] - Level 30
        | slots =
        {{SpellSlotRowSmart | 1 | Increase singing skill by 0.7% }}
        | casting_time = 3.00
        | recast_time = 0.00
        | duration = 0:30
        | spell_type = Beneficial
        }}
        """;

    private static void RunUpgradeRegressionTests()
    {
        RunUpgradeParsingTests();
        RunUpgradeSelectionTestsAsync().GetAwaiter().GetResult();
        RunUpgradeOverlapTestsAsync().GetAwaiter().GetResult();
    }

    private static void RunUpgradeParsingTests()
    {
        Check("A non-equippable hilt keeps its complete base stats at +11",
            EqWikiItemUpgrade.ApplyTier(UpgradeHiltStats, 11) == UpgradeHiltStats &&
            !EqWikiItemUpgrade.IsEquipment("Effect: Slot: PRIMARY\nWT: 0.5") &&
            !EqWikiItemUpgrade.IsEquipment("Slot: NONE\nWT: 0.5"));
        var statsBlock = EqWikiItemStats.ExtractStatsBlock("""
            {{Itempage
             | StatsBlock = MAGIC ITEM<br>
             Slot: PRIMARY<br />
             DMG: 36
             | relatedquests = [[Warrior Epic Quest]]
             }}
            """);
        Check("Item stats stop at the next indented template field",
            statsBlock.ReplaceLineEndings("\n") == "MAGIC ITEM\nSlot: PRIMARY\nDMG: 36", statsBlock);

        Check("Rank XI requires an exact ranked equipment page",
            EqWikiItemStats.ExactRankElevenStats(
                UpgradeGear(UpgradeJaggedTitle + " +11", UpgradeJaggedStats), UpgradeJaggedTitle + " +11") ==
            UpgradeJaggedStats &&
            EqWikiItemStats.ExactRankElevenStats(
                UpgradeGear(UpgradeJaggedTitle, UpgradeJaggedStats), UpgradeJaggedTitle + " +11") is null &&
            EqWikiItemStats.ExactRankElevenStats(
                UpgradeGear("Other Blade +11", UpgradeJaggedStats), UpgradeJaggedTitle + " +11") is null &&
            EqWikiItemStats.ExactRankElevenStats(
                UpgradeGear("Jagged BLADE of War +11", UpgradeJaggedStats), UpgradeJaggedTitle + " +11") is null &&
            EqWikiItemStats.ExactRankElevenStats(
                UpgradeGear(UpgradeJaggedTitle + " +11", UpgradeHiltStats), UpgradeJaggedTitle + " +11") is null);

        var amplification = UpgradeAmplificationSpell();
        var rankEleven = EqWikiSpellPage.Format(amplification, 11);
        Check("Amplification +11 scales its 0:30 duration but preserves the wiki singing effect",
            EqWikiSpellPage.Format(amplification, 0).Contains("Duration: 0:30", StringComparison.Ordinal) &&
            rankEleven.Contains("Duration: 63 sec", StringComparison.Ordinal) &&
            rankEleven.Contains("Increase singing skill by 0.7%", StringComparison.Ordinal) &&
            EqWikiSpellPage.BonusSummary(11, amplification).Contains("duration +110%", StringComparison.Ordinal),
            rankEleven);
        Check("Wiki durations parse clock, compound units and ticks without dropping seconds",
            EqWikiSpellPage.TryParseDurationSeconds("12:09", out var mmss) && mmss == 729 &&
            EqWikiSpellPage.TryParseDurationSeconds("1:02:03", out var hhmmss) && hhmmss == 3723 &&
            EqWikiSpellPage.TryParseDurationSeconds("1 hour 2 min 3 secs", out var units) && units == 3723 &&
            EqWikiSpellPage.TryParseDurationSeconds("60 secs (10 ticks)", out var annotated) && annotated == 60 &&
            EqWikiSpellPage.TryParseDurationSeconds("10 ticks", out var ticks) && ticks == 60);
        foreach (var raw in new[] { "0:60", "1:60:00", "1:2:03", "-1:30", "0:30 to 1:00", "99999999999:00", "0:00" })
        {
            var spell = amplification with { DurationRaw = raw };
            Check($"Invalid or unsupported duration ({raw}) does not become an estimate",
                !EqWikiSpellPage.TryParseDurationSeconds(raw, out _) &&
                EqWikiSpellPage.Format(spell, 11).Contains($"Duration: {raw}", StringComparison.Ordinal) &&
                !EqWikiSpellPage.BonusSummary(11, spell).Contains("duration +", StringComparison.Ordinal));
        }
        var oversized = amplification with { DurationRaw = "2147483647 sec" };
        Check("A duration that would overflow when scaled is not advertised as an estimate",
            EqWikiSpellPage.Format(oversized, 11).Contains("Duration: 2147483647 sec", StringComparison.Ordinal) &&
            !EqWikiSpellPage.BonusSummary(11, oversized).Contains("duration +", StringComparison.Ordinal));

        Check("Mesmerize uses the crowd-control upgrade family",
            EqWikiSpellPage.Classify("Mesmerize", "Detrimental", "4 ticks", [],
                "Causes your opponent to fall into an enchanted sleep.") == SpellUpgradeFamily.CrowdControl);
        Check("A zero recast stays zero under spell rank scaling",
            EqWikiSpellPage.Format(amplification with { Family = SpellUpgradeFamily.DirectDamage }, 11)
                .Contains("Recast: 0.00s", StringComparison.Ordinal));
        Check("A level-based healing range scales both endpoints, not its level labels",
            EqWikiSpellPage.Format(amplification with
            {
                Family = SpellUpgradeFamily.Heal,
                Slots = ["1: Increase Hitpoints by 135 (L10) to 175 (L20)"]
            }, 11).Contains("Increase Hitpoints by 179 (L10) to 232 (L20)", StringComparison.Ordinal));
        Check("A pasted heroic tooltip accepts adjacent attributes but rejects duplicates and trailing junk",
            EqWikiItemUpgrade.TryFormatHeroicBonuses("Heroic STR: +4  hSTA: +3\r\nhINT: -1", out var heroic) &&
            heroic == "hSTR +4  ·  hSTA +3  ·  hINT -1" &&
            !EqWikiItemUpgrade.TryFormatHeroicBonuses("hSTR: +4 STR: +3", out _) &&
            !EqWikiItemUpgrade.TryFormatHeroicBonuses("hSTR: +4 from tooltip", out _));
    }

    private static async Task RunUpgradeSelectionTestsAsync()
    {
        var oldSearch = new TaskCompletionSource<(IReadOnlyList<string>, string?)>();
        var newSearch = new TaskCompletionSource<(IReadOnlyList<string>, string?)>();
        var editedSearch = new TaskCompletionSource<(IReadOnlyList<string>, string?)>();
        var rankLookups = new List<string>();
        CancellationToken oldSearchToken = default;
        var items = new ItemsViewModel(
            (query, token) =>
            {
                if (query == UpgradeHiltTitle)
                {
                    oldSearchToken = token;
                    return oldSearch.Task;
                }
                return query == "Amplification" ? editedSearch.Task : newSearch.Task;
            },
            (title, _) => Task.FromResult(title switch
            {
                "Amplification" => new EqWikiItemStats.FetchResult(EqWikiItemStats.PageKind.Spell, "",
                    UpgradeAmplificationSpell(), null) { PageTitle = title },
                UpgradeJaggedTitle => UpgradeGear(UpgradeJaggedTitle, UpgradeJaggedStats),
                _ => UpgradeGear(title, UpgradeHiltStats)
            }),
            UpgradeNoUses,
            (title, _) =>
            {
                rankLookups.Add(title);
                return Task.FromResult<string?>(null);
            })
        {
            UpgradeTier = 4,
            SearchText = UpgradeHiltTitle + " +11"
        };
        await items.SelectResultAsync(UpgradeHiltTitle);
        var stale = items.SearchAsync();
        items.SearchText = "JAGGED_BLADE_OF_WAR +11";
        var latest = items.SearchAsync();
        oldSearch.SetResult(([UpgradeHiltTitle], null));
        await stale;
        Check("A superseded search cannot inject results, clear the busy state, or change the current tier",
            oldSearchToken.IsCancellationRequested && items.SearchResults.Count == 0 &&
            items.IsBusy && items.UpgradeTier == 4 && items.StatusText == "Searching wiki…");

        const string relatedTitle = "Jagged Blade of War Guide";
        newSearch.SetResult(([relatedTitle, UpgradeJaggedTitle], null));
        await latest;
        Check("Search completion does not change the already-selected item's tier",
            items.SearchResults.SequenceEqual([relatedTitle, UpgradeJaggedTitle]) &&
            items.SelectedTitle == UpgradeHiltTitle && items.UpgradeTier == 4 && !items.IsBusy);
        await items.SelectResultAsync(relatedTitle);
        Check("A related result does not inherit the requested rank", items.UpgradeTier == 4);
        await items.SelectResultAsync(UpgradeJaggedTitle);
        Check("The exact normalized Jagged Blade search result gets an estimate at +11",
            items.SelectedTierChoice?.Tier == 11 && rankLookups.SequenceEqual([UpgradeJaggedTitle]) &&
            items.UpgradeSummary.Contains("estimated", StringComparison.OrdinalIgnoreCase) &&
            items.DisplayStats.Contains("DMG: +75", StringComparison.Ordinal) &&
            items.DisplayStats.Contains("Atk Delay: 41", StringComparison.Ordinal) &&
            items.DisplayStats.Contains("Ratio: 1.829", StringComparison.Ordinal) &&
            items.HeroicBonusText.Contains("not available", StringComparison.Ordinal), items.DisplayStats);

        items.HeroicTooltipInput = "STR +4, STA +3, INT -1";
        Check("Tooltip input is identified as user-provided and not mixed into regular stats",
            items.HeroicBonusText == "Amplification (from your tooltip): hSTR +4  ·  hSTA +3  ·  hINT -1" &&
            items.DisplayStats.Contains("STR: +42", StringComparison.Ordinal) &&
            !items.DisplayStats.Contains("hSTR", StringComparison.OrdinalIgnoreCase));
        await items.SelectResultAsync(UpgradeHiltTitle + " +11");
        Check("A non-gear +11 selection shows its original stats with no upgrade or heroic summary",
            items.UpgradeTier == 11 && items.DisplayStats == items.BaseStats &&
            items.BaseStats == UpgradeHiltStats && items.UpgradeSummary.Length == 0 && !items.ShowHeroicBonus &&
            items.HeroicTooltipInput.Length == 0 && rankLookups.Count == 1);
        await items.SelectResultAsync("Amplification +11");
        Check("Selecting Amplification directly with +11 scales only supported effects",
            items.UpgradeTier == 11 && !items.ShowHeroicBonus &&
            items.DisplayStats.Contains("Duration: 63 sec", StringComparison.Ordinal));
        await items.SelectResultAsync(UpgradeJaggedTitle);
        Check("Tooltip input is retained only for the original item",
            items.HeroicTooltipInput == "STR +4, STA +3, INT -1");

        items.SearchText = "Amplification +11";
        var edited = items.SearchAsync();
        items.SearchText = "Different query";
        editedSearch.SetResult((["Amplification"], null));
        await edited;
        await items.SelectResultAsync("Amplification");
        Check("Editing a running query discards its results and its tier request",
            items.SearchResults.Count == 0 && !items.IsBusy && items.UpgradeTier == 4);
    }

    private static async Task RunUpgradeOverlapTestsAsync()
    {
        const string alias = "Warrior Epic Blade Alias";
        const string other = "Other Blade";
        const string publishedOther = "Slot: PRIMARY\nDMG: 57\nAtk Delay: 27\nHeroic STR: +2";
        var slowSearch = new TaskCompletionSource<(IReadOnlyList<string>, string?)>();
        var staleBase = new TaskCompletionSource<EqWikiItemStats.FetchResult>();
        var staleRank = new TaskCompletionSource<string?>();
        CancellationToken staleBaseToken = default;
        CancellationToken staleRankToken = default;
        var aliasFetches = 0;
        var jaggedRankFetches = 0;
        var items = new ItemsViewModel(
            (_, _) => slowSearch.Task,
            (title, token) =>
            {
                if (title == UpgradeHiltTitle)
                {
                    staleBaseToken = token;
                    return staleBase.Task;
                }
                if (title == alias) aliasFetches++;
                return Task.FromResult(UpgradeGear(title == alias ? UpgradeJaggedTitle : title, UpgradeJaggedStats));
            },
            (title, _) => Task.FromResult<(EqWikiItemUses.ItemUseInfo, string?)>(
                (new EqWikiItemUses.ItemUseInfo([title + " Quest"], [], ""), null)),
            (title, token) =>
            {
                if (title != UpgradeJaggedTitle) return Task.FromResult<string?>(publishedOther);
                if (++jaggedRankFetches != 1) return Task.FromResult<string?>(null);
                staleRankToken = token;
                return staleRank.Task;
            });

        var oldItem = items.SelectResultAsync(UpgradeHiltTitle);
        var rankedAlias = items.SelectResultAsync(alias + " +11");
        await items.SelectResultAsync(alias);
        staleBase.SetResult(UpgradeGear(UpgradeHiltTitle, UpgradeHiltStats));
        await oldItem;
        Check("Overlapping base selection and duplicate click preserve the latest base item and uses",
            staleBaseToken.IsCancellationRequested && aliasFetches == 1 && items.SelectedTitle == alias &&
            items.WikiUrl.EndsWith("Jagged_Blade_of_War", StringComparison.Ordinal) &&
            items.QuestUses.Select(link => link.Name).SequenceEqual([alias + " Quest"]) &&
            items.DisplayStats.Contains("DMG: +75", StringComparison.Ordinal));
        items.HeroicTooltipInput = "hSTR: +4";

        items.SearchText = UpgradeHiltTitle + " +11";
        var overlappedSearch = items.SearchAsync();
        await items.SelectResultAsync(other + " +11");
        Check("A finished item selection leaves an overlapping search busy", items.IsBusy);
        slowSearch.SetResult(([UpgradeHiltTitle], null));
        await overlappedSearch;
        staleRank.SetResult("Slot: PRIMARY\nDMG: 999");
        await rankedAlias;
        Check("A slow rank response cannot replace another item's published XI stats, status, or tooltip",
            staleRankToken.IsCancellationRequested && items.SelectedTitle == other &&
            items.DisplayStats == publishedOther && items.HeroicTooltipInput.Length == 0 &&
            items.UpgradeSummary.Contains("ranked wiki page", StringComparison.Ordinal) &&
            items.StatusText == $"Loaded {other}." && !items.IsBusy);

        items.UpgradeTier = 10;
        Check("Published XI stats are not shown below XI", items.DisplayStats != publishedOther);
        items.UpgradeTier = 11;
        Check("Returning to XI reuses the already-loaded wiki stats", items.DisplayStats == publishedOther);

        await items.SelectResultAsync(UpgradeJaggedTitle + " +11");
        Check("Heroic values follow the resolved wiki item and survive selection by another alias",
            items.HeroicTooltipInput == "hSTR: +4");
    }

    private static EqWikiSpellPage.SpellInfo UpgradeAmplificationSpell() =>
        EqWikiSpellPage.TryParse(UpgradeAmplificationWiki, out var spell) && spell is not null
            ? spell
            : throw new InvalidOperationException("Amplification fixture did not parse.");

    private static EqWikiItemStats.FetchResult UpgradeGear(string title, string stats) =>
        new(EqWikiItemStats.PageKind.Item, stats, null, null) { PageTitle = title };

    private static Task<(EqWikiItemUses.ItemUseInfo, string?)> UpgradeNoUses(string _, CancellationToken __) =>
        Task.FromResult<(EqWikiItemUses.ItemUseInfo, string?)>((new([], [], ""), null));
}
