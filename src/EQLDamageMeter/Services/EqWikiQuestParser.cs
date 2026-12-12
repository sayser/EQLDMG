using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Text;
using EQLDamageMeter.Models;

namespace EQLDamageMeter.Services;

public static partial class EqWikiQuestParser
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly HashSet<string> NoiseLinks = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bard", "Cleric", "Druid", "Enchanter", "Magician", "Monk", "Necromancer",
        "Paladin", "Ranger", "Rogue", "Shadow Knight", "Shaman", "Warrior", "Wizard",
        "Quests", "Category", "File", "Image", "Faction", "All",
        "Arcane Scientists", "Knights of Truth", "Opal Darkbriar", "Freeport Militia",
        "Priests of Life", "Knights of Thunder", "Guards of Qeynos", "Bloodsabers",
        "Antonius Bayle", "Merchants of Qeynos", "Coalition of Tradefolk",
        "Classic Era", "Velious Era", "Kunark Era", "CheckboxList", "End", "exp",
        "Screenshot Needed", "YouGainExperience", "Item Lore", "Itempage",
        "Keepers of the Art", "Coldain Ring War"
    };

    private static readonly HashSet<string> ReferenceHeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "Related Quests", "Related NPCs", "Related Zones", "See Also", "References"
    };

    /// <summary>
    /// Wiki era templates that Template:PageEra currently marks as Out of Era.
    /// </summary>
    private static readonly string[] OutOfEraTemplateMarkers =
    [
        "{{Velious Era",
        "{{Luclin Era",
        "{{Chardok Era",
        "{{Chardok Revamp Era",
        "{{FearHateRevamp Era",
        "{{Hole VP Era",
        "{{WarrensFearHateRevamp Era",
        "{{Unknown Era",
        "{{PageEra|velious",
        "{{PageEra|luclin",
        "{{PageEra|chardok",
        "{{PageEra|chardokrevamp",
        "{{PageEra|fearhaterevamp",
        "{{PageEra|holevp",
        "{{PageEra|warrensfearhaterevamp",
        "{{PageEra|unknown"
    ];

    internal const string PageNotFound = "That quest page could not be loaded from the wiki.";

    public static async Task<(QuestDetails? Details, string? Error)> FetchAsync(string title,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(title))
            return (null, "Choose a quest first.");

        if (EqWikiQuestCatalog.IsExcludedTitle(title))
            return (null, "Choose an individual quest, not a wiki index page.");

        try
        {
            var url =
                "https://eqlwiki.com/api.php?action=parse&prop=wikitext%7Ccategories&format=json&redirects=1&page=" +
                Uri.EscapeDataString(title.Trim());
            await using var stream = await Http.GetStreamAsync(url, cancellationToken);
            var payload = await JsonSerializer.DeserializeAsync<ParseResponse>(stream,
                cancellationToken: cancellationToken);
            if (payload?.Error?.Code == "missingtitle") return (null, PageNotFound);
            var wikitext = payload?.Parse?.Wikitext?.Text;
            if (string.IsNullOrWhiteSpace(wikitext))
                return (null, "The wiki did not return quest content.");
            wikitext = StripInactiveMarkup(wikitext);
            if (string.IsNullOrWhiteSpace(wikitext))
                return (null, "That quest page has no active content.");

            var pageTitle = payload?.Parse?.Title?.Trim() is { Length: > 0 } parsedTitle
                ? parsedTitle
                : title.Trim();
            var categories = payload?.Parse?.Categories?.Select(category => category.Name ?? "").ToArray() ?? [];
            if (categories.Any(EqWikiQuestCatalog.IsUnsupportedCategory) || HasOutOfEraMarker(wikitext))
                return (null, "The wiki lists this quest as out of era or unimplemented.");
            if (EqWikiQuestCatalog.IsExcludedTitle(pageTitle) ||
                (!categories.Any(EqWikiQuestCatalog.IsQuestCategory) &&
                 !wikitext.Contains("questTopTable", StringComparison.OrdinalIgnoreCase)))
                return (null, "That wiki page is not a quest.");

            var details = ParseActivePage(pageTitle, wikitext);
            cancellationToken.ThrowIfCancellationRequested();
            return (details, null);
        }
        catch (HttpRequestException)
        {
            return (null, "Could not reach eqlwiki.com. Check your network connection.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, "The wiki request timed out.");
        }
        catch (JsonException)
        {
            return (null, "The wiki response could not be read.");
        }
        catch (System.IO.IOException)
        {
            return (null, "The wiki response could not be read.");
        }
    }

    public static bool IsOutOfEraWikitext(string? wikitext) =>
        !string.IsNullOrWhiteSpace(wikitext) && HasOutOfEraMarker(StripInactiveMarkup(wikitext));

    private static bool HasOutOfEraMarker(string activeWikitext) =>
        OutOfEraTemplateMarkers.Any(marker => activeWikitext.Contains(marker, StringComparison.OrdinalIgnoreCase));

    public static QuestDetails Parse(string title, string wikitext) =>
        ParseActivePage(title, StripInactiveMarkup(wikitext));

    private static QuestDetails ParseActivePage(string title, string wikitext)
    {
        var checklistSection = ExcludeReferenceSections(ExtractSectionBody(wikitext, "Checklist"));
        var walkthroughSection = ExcludeReferenceSections(ExtractSectionBody(wikitext, "Walkthrough"));
        var shortWalkthrough = ExcludeReferenceSections(ExtractSectionBody(wikitext, "Short Walkthrough"));
        // Some quests use custom headings ("Key to Old Sebilis") instead of a walkthrough heading.
        var proseFallback = string.IsNullOrWhiteSpace(checklistSection) &&
                            string.IsNullOrWhiteSpace(walkthroughSection) &&
                            string.IsNullOrWhiteSpace(shortWalkthrough)
            ? ExcludeReferenceSections(StripCategories(InfoTableRegex().Replace(wikitext, string.Empty)))
            : string.Empty;

        var sourceForSteps = !string.IsNullOrWhiteSpace(checklistSection)
            ? checklistSection
            : FirstNonEmpty(walkthroughSection, shortWalkthrough, proseFallback);
        var checklist = ExtractStepLines(sourceForSteps);
        var suggested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in new[] { checklistSection, walkthroughSection, shortWalkthrough, proseFallback })
            AddSuggestedItems(suggested, source);
        foreach (var section in new[] { "Related Items", "Required Items", "Reward", "Rewards" })
            AddSuggestedItems(suggested, ExtractSectionBody(wikitext, section), itemList: true);

        var startZone = ReadTableField(wikitext, "Start Zone");
        if (string.IsNullOrWhiteSpace(startZone))
            startZone = InferZoneFromCategories(wikitext);

        return new QuestDetails
        {
            Title = title,
            WikiUrl = EqWikiLinks.ForPage(title),
            StartZone = CleanField(startZone),
            QuestGiver = CleanField(ReadTableField(wikitext, "Quest Giver")),
            RecommendedLevel = CleanField(
                FirstNonEmpty(
                    ReadTableField(wikitext, "Recommended Level"),
                    ReadTableField(wikitext, "Minimum Level"))),
            Classes = CleanField(ReadTableField(wikitext, "Classes")),
            RelatedZones = CleanField(ReadTableField(wikitext, "Related Zones")),
            RelatedNpcs = CleanField(ReadTableField(wikitext, "Related NPCs")),
            ChecklistLines = checklist,
            SuggestedItems = suggested.OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToArray()
        };
    }

    private static string ReadTableField(string wikitext, string label)
    {
        foreach (Match row in TableRowRegex().Matches(wikitext))
        {
            var header = row.Groups["header"].Value;
            if (!header.Trim().TrimEnd(':').TrimEnd().Equals(label, StringComparison.OrdinalIgnoreCase)) continue;
            return row.Groups["value"].Value.Trim();
        }

        var compact = new Regex(
            @"!\s*'''\s*" + Regex.Escape(label) + @"\s*:?\s*'''\s*\|\s*(?<value>.+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var match = compact.Match(wikitext);
        return match.Success ? match.Groups["value"].Value.Trim() : string.Empty;
    }

    private static string ExtractSectionBody(string wikitext, string heading)
    {
        var start = -1;
        var level = 0;
        foreach (Match match in HeadingRegex().Matches(wikitext))
        {
            var currentLevel = match.Groups["level"].Length;
            if (start >= 0)
            {
                if (currentLevel <= level) return wikitext[start..match.Index];
                continue;
            }

            if (!match.Groups["title"].Value.Trim().Equals(heading, StringComparison.OrdinalIgnoreCase)) continue;
            start = match.Index + match.Length;
            level = currentLevel;
        }
        return start < 0 ? string.Empty : wikitext[start..];
    }

    private static string ExcludeReferenceSections(string wikitext)
    {
        if (wikitext.Length == 0) return wikitext;
        var result = new StringBuilder(wikitext.Length);
        var copyFrom = 0;
        var skipLevel = 0;
        foreach (Match match in HeadingRegex().Matches(wikitext))
        {
            var level = match.Groups["level"].Length;
            if (skipLevel != 0)
            {
                if (level > skipLevel) continue;
                skipLevel = 0;
                copyFrom = match.Index;
            }

            var heading = match.Groups["title"].Value.Trim();
            if (!ReferenceHeadings.Contains(heading)) continue;
            result.Append(wikitext, copyFrom, match.Index - copyFrom);
            skipLevel = level;
        }
        if (skipLevel == 0)
            result.Append(wikitext, copyFrom, wikitext.Length - copyFrom);
        return result.ToString();
    }

    private static IReadOnlyList<string> ExtractStepLines(string sectionBody)
    {
        if (string.IsNullOrWhiteSpace(sectionBody)) return [];

        var lines = new List<string>();
        foreach (var raw in sectionBody.Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;

            if ((trimmed[0] is '*' or '#') && !trimmed.StartsWith("#REDIRECT", StringComparison.OrdinalIgnoreCase))
            {
                var bullet = CleanWikiMarkup(trimmed.TrimStart('*', '#').Trim());
                if (bullet.Length == 0 || IsFactionStandingLine(bullet) || IsNoiseStep(bullet))
                    continue;
                // Skip bare mob-name bullets from wave lists (e.g. Coldain ring war).
                if (bullet.Length < 40 && !ItemCueRegex().IsMatch(bullet) && LooksLikeNpc(bullet))
                    continue;
                lines.Add(bullet);
                continue;
            }

            // Prose walkthroughs often put key steps in bold lines (full or leading).
            if (trimmed.StartsWith("'''"))
            {
                var step = CleanWikiMarkup(trimmed);
                if (step.Length > 0 && !IsFactionStandingLine(step) && !IsNoiseStep(step))
                    lines.Add(step);
                continue;
            }

            // Or actionable sentences that mention give/loot/receive/bring.
            if (!trimmed.StartsWith(':') &&
                !trimmed.StartsWith("You say", StringComparison.OrdinalIgnoreCase) &&
                ItemCueRegex().IsMatch(trimmed) &&
                (WikiLinkRegex().IsMatch(trimmed) || ItemTransclusionRegex().IsMatch(trimmed)))
            {
                var step = CleanWikiMarkup(trimmed);
                if (step.Length > 12 && !IsFactionStandingLine(step) && !IsNoiseStep(step))
                    lines.Add(step);
            }
        }

        return DeduplicatePreserveOrder(lines);
    }

    private static void AddSuggestedItems(HashSet<string> items, string rawWikitext, bool itemList = false)
    {
        var itemParents = new HashSet<int>();
        foreach (var raw in rawWikitext.Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;
            var line = trimmed.TrimStart('*', '#').TrimStart();
            var depth = trimmed.Length - trimmed.TrimStart('*', '#').Length;
            itemParents.RemoveWhere(parent => parent >= depth);
            if (line.Length == 0 || line.StartsWith(':') ||
                IsNoiseStep(CleanWikiMarkup(line)) || IsFactionStandingLine(line)) continue;

            var links = WikiLinkRegex().Matches(line);
            var isItem = itemParents.Count > 0 ? true : (bool?)null;
            var canExchange = ExchangeCueRegex().IsMatch(line);
            var previous = 0;
            foreach (Match match in links)
            {
                isItem = ApplyItemContext(line[previous..match.Index], isItem, canExchange);
                previous = match.Index + match.Length;
                var name = NormalizeLink(match.Groups["target"].Value);
                if (!IsPossibleItem(name)) continue;

                var bareLink = BareLinkAffixRegex().IsMatch(line[..match.Index]) &&
                               BareLinkAffixRegex().IsMatch(line[previous..]);
                if (isItem == true || (isItem is null &&
                        (itemList || ItemSubjectRegex().IsMatch(line[previous..]) ||
                         (bareLink && LooksLikeItem(name)))))
                    items.Add(name);
            }

            if (depth > 0 && ItemListIntroRegex().IsMatch(line))
                itemParents.Add(depth);

            // Explicit page transclusions (e.g. {{:Greenmist}}) are how the wiki displays item stats.
            foreach (Match match in ItemTransclusionRegex().Matches(line))
            {
                var name = match.Groups["item"].Value.Replace('_', ' ').Trim();
                if (IsPossibleItem(name) &&
                    (match.Groups["page"].Success || (itemList && LooksLikeItem(name))))
                    items.Add(name);
            }
        }
    }

    private static bool? ApplyItemContext(string gap, bool? isItem, bool canExchange)
    {
        // The live checklist sometimes emphasizes the instruction before a
        // quantity ("COMBINE FIRST!!! 4 [[Sarnak Whelp Head]]").
        if (gap.Contains("!!", StringComparison.Ordinal))
            gap = ItemQuantityEmphasisRegex().Replace(gap, "");
        foreach (Match match in ItemContextRegex().Matches(gap))
        {
            if (match.Groups["pause"].Success) isItem = null;
            else isItem = match.Groups["item"].Success || (match.Groups["exchange"].Success && canExchange);
        }
        return isItem;
    }

    private static bool IsPossibleItem(string link)
    {
        if (link.Length == 0 ||
            (link.Contains(':') && !link.StartsWith("Spell:", StringComparison.OrdinalIgnoreCase) &&
             !link.StartsWith("Song:", StringComparison.OrdinalIgnoreCase)) || NoiseLinks.Contains(link) ||
            link.StartsWith("Skill ", StringComparison.OrdinalIgnoreCase) ||
            QuestTitleRegex().IsMatch(link) ||
            link.Equals("Minor Items", StringComparison.OrdinalIgnoreCase) ||
            FactionNameRegex().IsMatch(link) || MobTitleRegex().IsMatch(link))
            return false;

        // An item name can contain a zone word (Kedge Backbone, Solusek Mining Company Invoice).
        return LooksLikeItem(link) || (!LooksLikeZone(link) &&
               !link.StartsWith("a ", StringComparison.OrdinalIgnoreCase) &&
               !link.StartsWith("an ", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsFactionStandingLine(string text) =>
        text.Contains("faction standing", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("faction has been adjusted", StringComparison.OrdinalIgnoreCase);

    private static bool IsNoiseStep(string text)
    {
        var normalized = text.Trim().TrimStart('\'').Trim();
        return normalized.Equals("{{exp}}", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("Your faction standing", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("NOTE:", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("Notes on faction", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("WARNING:", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("Overview:", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("At apprehensive faction", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("At a higher faction", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("You say,", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeLink(string target)
    {
        var end = target.IndexOfAny(['|', '#']);
        return (end < 0 ? target : target[..end]).Replace('_', ' ').Trim();
    }

    public static string StripInactiveMarkup(string text)
    {
        text = InactiveBlockRegex().Replace(text, string.Empty);
        if (!StruckTagRegex().IsMatch(text)) return text;
        var result = new StringBuilder(text.Length);
        var depth = 0;
        var position = 0;
        foreach (Match tag in StruckTagRegex().Matches(text))
        {
            if (depth == 0)
                result.Append(text, position, tag.Index - position);
            if (tag.Groups["close"].Success)
                depth = Math.Max(0, depth - 1);
            else if (!tag.Value.AsSpan(0, tag.Length - 1).TrimEnd().EndsWith("/"))
                depth++;
            position = tag.Index + tag.Length;
        }
        if (depth == 0)
            result.Append(text, position, text.Length - position);
        return result.ToString();
    }

    private static string CleanField(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "—";
        var cleaned = CleanWikiMarkup(value);
        return string.IsNullOrWhiteSpace(cleaned) ? "—" : cleaned;
    }

    private static string CleanWikiMarkup(string value)
    {
        var text = value;
        text = WikiLinkRegex().Replace(text, match =>
        {
            var target = match.Groups["target"].Value;
            var pipe = target.IndexOf('|');
            var display = (pipe >= 0 ? target[(pipe + 1)..] : target).Replace('_', ' ').Trim();
            var hash = display.IndexOf('#');
            if (hash >= 0) display = display[..hash].Trim();
            return display;
        });
        text = ItemTransclusionRegex().Replace(text, match =>
        {
            var name = match.Groups["item"].Value.Replace('_', ' ').Trim();
            if (NoiseLinks.Contains(name) || name.Length < 3) return string.Empty;
            return name;
        });
        text = TemplateRegex().Replace(text, string.Empty);
        text = BoldItalicRegex().Replace(text, "$1");
        text = HtmlTagRegex().Replace(text, string.Empty);
        text = WhitespaceRegex().Replace(text, " ").Trim();
        return text;
    }

    private static string StripCategories(string wikitext) =>
        CategoryLinkRegex().Replace(wikitext, string.Empty);

    private static string InferZoneFromCategories(string wikitext)
    {
        foreach (Match match in CategoryLinkRegex().Matches(wikitext))
        {
            var category = match.Groups["cat"].Value.Replace('_', ' ').Trim();
            if (category.EndsWith(" Quests", StringComparison.OrdinalIgnoreCase)) continue;
            if (category.Equals("Quests", StringComparison.OrdinalIgnoreCase)) continue;
            if (category.Contains("Equipment", StringComparison.OrdinalIgnoreCase)) continue;
            if (category.Contains("Items", StringComparison.OrdinalIgnoreCase)) continue;
            if (LooksLikeZone(category) || category.Length > 2)
                return category;
        }

        return string.Empty;
    }

    private static bool LooksLikeItem(string name)
    {
        if (ItemNameHintRegex().IsMatch(name) ||
            name.EndsWith(" Ears", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Ear", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Pie", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Scales", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Strings", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Ring", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Head", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Card", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Book", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Orders", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Recipe", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Testimony", StringComparison.OrdinalIgnoreCase))
            return true;

        // "Paw of Opolla" / "Cloak of the Undead Eye" — but not zones/mobs like "Ocean of Tears".
        if (!name.Contains(" of ", StringComparison.OrdinalIgnoreCase)) return false;
        if (LooksLikeZone(name)) return false;
        if (MobTitleRegex().IsMatch(name)) return false;
        if (FactionNameRegex().IsMatch(name)) return false;
        return true;
    }

    private static bool LooksLikeNpc(string name)
    {
        if (LooksLikeItem(name) || LooksLikeZone(name)) return false;
        if (name.StartsWith("a ", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("an ", StringComparison.OrdinalIgnoreCase))
            return true;
        return NpcNameHintRegex().IsMatch(name);
    }

    private static bool LooksLikeZone(string name) =>
        ZoneHintRegex().IsMatch(name);

    private static IReadOnlyList<string> DeduplicatePreserveOrder(IEnumerable<string> lines)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var line in lines)
        {
            if (!seen.Add(line)) continue;
            result.Add(line);
        }

        return result;
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppUpdateService.ProductUserAgent);
        return client;
    }

    [GeneratedRegex(@"\[\[(?<target>[^\]]+)\]\]", RegexOptions.CultureInvariant)]
    private static partial Regex WikiLinkRegex();

    [GeneratedRegex(@"\{\{[^{}]*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateRegex();

    [GeneratedRegex(@"'{2,3}(.+?)'{2,3}", RegexOptions.CultureInvariant)]
    private static partial Regex BoldItalicRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"<!--.*?(?:-->|\z)|<nowiki(?:\s[^>]*?)?(?:/\s*>|>.*?(?:</nowiki\s*>|\z))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex InactiveBlockRegex();

    [GeneratedRegex(@"<(?<close>/)?(?:s|strike|del)(?=[\s/>])[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StruckTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(
            @"!\s*'''\s*(?<header>[^']+?)\s*'''\s*\|\s*(?<value>.+?)(?=\r?\n\s*\|-|\r?\n\s*!|\r?\n\s*\|\})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex TableRowRegex();

    [GeneratedRegex(@"^(?<level>={2,6})(?!=)[ \t]*(?<title>[^=\r\n].*?)[ \t]*\k<level>[ \t]*\r?$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\{\|[^\r\n]*\bquestTopTable\b.*?^\|\}[ \t]*\r?$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex InfoTableRegex();

    [GeneratedRegex(
        @"\b(loot(?:ed)?|receiv\w+|give|bring|hand in|turn in|need|requires?|drop(?:s|ped)?|camp|combine|recipe|collect|trade|pick ?up|buy|obtain|acquire)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ItemCueRegex();

    [GeneratedRegex(
        @"\b(Ring|Scythe|Heart|Sword|Shield|Amulet|Cloak|Boots|Helm|Cap|Tome|Page|Note|Torch|Gut|Scales?|Skull|Bone|Blood|Gem|Crystal|Idol|Totem|Key|Badge|Sash|Shackle|Headband|Horn|Lute|Doll|Invoice|Tendril|Backbone|Bits|Ears?|Pie|Paw|Flour|Spirits|Recipe|Head|Strings|Bongos|Dirk|Declaration|Insignia|Crown|Choker|Earring|Faceguard|Protection|Testimony|Kiss|Ale|Khukri|Core|Tooth|Medallion|Disguise|Shard|Blade|Pattern|Necklace|Coin|Needle|Dagger)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ItemNameHintRegex();

    [GeneratedRegex(
        @"(?<pause>[.!?;])|\b(?:(?<item>turn in|hand in|pick ?up|loot(?:ed)?|drop(?:s|ped)?|receiv(?:e|es|ed)|bring|give|combine|collect|trade|get|buy|purchase|obtain|acquire|take|forge|create|fashion(?:ed)?)|(?<exchange>for)|(?:look for|speak with|speak to|talk to|go to|kill(?:ing|ed)?|hail|visit|enter|camp|find|spawns?|from|off of|off|to|in|into|within|with|at|by|on|near))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ItemContextRegex();

    [GeneratedRegex(@"!{2,}(?=\s+\d+\s*$)", RegexOptions.CultureInvariant)]
    private static partial Regex ItemQuantityEmphasisRegex();

    [GeneratedRegex(@"\b(kill(?:ing|ed)?|trade|offer|give|turn in|hand in|exchange)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExchangeCueRegex();

    [GeneratedRegex(@"^\s*(?:s\s+)?(?:(?:drops?|is dropped|can be looted) (?:from|off|by)|is (?:needed|required))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ItemSubjectRegex();

    [GeneratedRegex(@"\b(loot|combine|collect|gather|obtain|requires?|ingredients|components|items|rewards)(?:\s+the following)?\s*[:!]?\s*'{0,3}\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ItemListIntroRegex();

    [GeneratedRegex(@"^\s*(?:</?(?:ul|li|br)\s*/?>\s*|'{2,3}\s*|[.,:]|\d+\s*)*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareLinkAffixRegex();

    [GeneratedRegex(@"\bQuests?(?:\)|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuestTitleRegex();

    [GeneratedRegex(
        @"^(?:a |an |the )?(?:High )?((?:Priest|Cleric|Warrior|Warlord|Captain|General|Recruit|Veteran|Spearman|Archer|Guard)(?: of .+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MobTitleRegex();

    [GeneratedRegex(@"\{\{(?<page>:)?(?<item>[^{}|]+)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex ItemTransclusionRegex();

    [GeneratedRegex(@"\[\[Category:(?<cat>[^\]]+)\]\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CategoryLinkRegex();

    [GeneratedRegex(
        @"\b(Mountains?|Hills?|Plains?|Desert|Swamp|Forest|Woods?|Keep|Castle|Temple|City|Town|Ruins?|Tunnel|Caverns?|Isle|Island|Ocean|Lake|River|Thicket|Aqueducts|Karana|Qeynos|Freeport|Felwit|Cabilis|Halas|Oggok|Grobb|Rivervale|Ak'Anon|Erudin|Neriak|Paineel|Kunark|Velious|Fear|Hate|Sky|Sebilis|Kedge|Permafrost|Solusek|Mistmoore|Unrest|Najena|Crushbone|Blackburrow|Everfrost|Toxxulia|Steamfont|Butcherblock|Dreadlands|Burning Woods|Skyfire|Karnor's|Kaladim|Cauldron|Plane of)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZoneHintRegex();

    [GeneratedRegex(@"^[A-Z][A-Za-z'`\-]+(?:\s+[A-Z][A-Za-z'`\-]+){0,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex NpcNameHintRegex();

    [GeneratedRegex(
        @"\b(Guards|Knights|Priests|Merchants|Militia|Scientists|Coalition|Bloodsabers|Bayle)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FactionNameRegex();

    private sealed class ParseResponse
    {
        [JsonPropertyName("parse")]
        public ParseBlock? Parse { get; set; }

        [JsonPropertyName("error")]
        public ApiError? Error { get; set; }
    }

    private sealed class ApiError
    {
        [JsonPropertyName("code")]
        public string? Code { get; set; }
    }

    private sealed class ParseBlock
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("wikitext")]
        public WikitextBlock? Wikitext { get; set; }

        [JsonPropertyName("categories")]
        public List<WikiCategory>? Categories { get; set; }
    }

    private sealed class WikiCategory
    {
        [JsonPropertyName("*")]
        public string? Name { get; set; }
    }

    private sealed class WikitextBlock
    {
        [JsonPropertyName("*")]
        public string? Text { get; set; }
    }
}
