using System.Globalization;
using System.Text.RegularExpressions;

namespace EQLDamageMeter.Services;

/// <summary>
/// Applies EverQuest Legends item upgrade tiers to wiki base stats.
/// Calibrated against in-game tooltips and eqlegendstools.com scaling
/// (wiki's "+5% weapon damage" note does not match live DMG):
/// - Most stats: if |base| &lt; 10 → +1 per tier; else floor(base × (1 + 0.1×tier))
/// - Weapon DMG: always floor(base × (1 + 0.1×tier))
/// - Haste: base + tier (percentage points)
/// - Weight: each tier multiplies current weight by 0.9, floored to 0.1, min 0.1
/// - Delay / Size / Skill / Range: unchanged
/// </summary>
public static partial class EqWikiItemUpgrade
{
    public const int MaxTier = 11;

    public static bool IsEquipment(string stats) => EquipmentSlotRegex().IsMatch(stats);

    public static string ApplyTier(string baseStats, int tier)
    {
        if (string.IsNullOrWhiteSpace(baseStats))
            return string.Empty;

        if (!IsEquipment(baseStats))
            return baseStats;

        tier = Math.Clamp(tier, 0, MaxTier);
        var text = baseStats;
        if (tier > 0)
        {
            var lines = baseStats.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Split('\n');
            for (var i = 0; i < lines.Length; i++)
                lines[i] = ScaleLine(lines[i], tier);
            text = string.Join(Environment.NewLine, lines);
        }

        return WithWeaponRatio(text);
    }

    /// <summary>
    /// Adds or refreshes Ratio = DMG / Delay (3 decimals), matching in-game weapon tooltips.
    /// </summary>
    public static string WithWeaponRatio(string stats)
    {
        if (string.IsNullOrWhiteSpace(stats))
            return string.Empty;

        var normalized = stats.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized
            .Split('\n')
            .Where(line => !RatioLineRegex().IsMatch(line.Trim()))
            .ToList();

        int? dmg = null;
        int? delay = null;
        var dmgLineIndex = -1;
        var delayLineIndex = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            foreach (Match match in StatTokenRegex().Matches(line))
            {
                var key = match.Groups["key"].Value.Trim();
                if (!int.TryParse(match.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var number))
                    continue;

                if (IsWeaponDamage(key))
                {
                    dmg = number;
                    dmgLineIndex = i;
                }
                else if (IsDelay(key))
                {
                    delay = number;
                    delayLineIndex = i;
                }
            }
        }

        if (dmg is null or <= 0 || delay is null or <= 0)
            return string.Join(Environment.NewLine, lines);

        var ratio = dmg.Value / (double)delay.Value;
        var ratioLine = $"Ratio: {ratio.ToString("0.000", CultureInfo.InvariantCulture)}";
        var insertAt = Math.Max(dmgLineIndex, delayLineIndex) + 1;
        lines.Insert(insertAt, ratioLine);
        return string.Join(Environment.NewLine, lines);
    }

    private static string ScaleLine(string line, int tier) =>
        StatTokenRegex().Replace(line, match =>
        {
            var key = match.Groups["key"].Value.Trim();
            var sign = match.Groups["sign"].Value;
            var numberText = match.Groups["num"].Value;
            var suffix = match.Groups["suffix"].Value;
            if (!double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                return match.Value;
            if (sign == "-")
                value = -value;

            if (IsNonScaling(key))
                return match.Value;

            if (IsWeight(key))
            {
                var reduced = ReduceWeight(Math.Abs(value), tier);
                return $"{key}: {reduced.ToString("0.0", CultureInfo.InvariantCulture)}{suffix}";
            }

            if (IsHaste(key))
            {
                // Haste on gear is always a positive %; keep absolute tier bump.
                var haste = (int)Math.Abs(value) + tier;
                return $"{key}: +{haste.ToString(CultureInfo.InvariantCulture)}{suffix}";
            }

            var scaled = ScaleStat(value, tier, isWeaponDamage: IsWeaponDamage(key));
            var asInt = (int)scaled;
            if (asInt > 0)
                return $"{key}: +{asInt.ToString(CultureInfo.InvariantCulture)}{suffix}";
            if (asInt < 0)
                return $"{key}: {asInt.ToString(CultureInfo.InvariantCulture)}{suffix}";
            return $"{key}: 0{suffix}";
        });

    /// <summary>Matches eqlegendstools scaledWeaponTooltipStatValue / DMG scaling.</summary>
    internal static double ScaleStat(double value, int tier, bool isWeaponDamage)
    {
        tier = Math.Clamp(tier, 0, MaxTier);
        if (tier == 0) return value;

        if (value < 0)
            return Math.Min(0, value + tier);

        if (isWeaponDamage || Math.Abs(value) >= 10)
            return Math.Floor(value * (100 + 10 * tier) / 100);

        // Small stats (|base| &lt; 10): +1 per tier (covers wiki "min +1 at tier start").
        return value + tier;
    }

    /// <summary>Compound −10% per tier, floored to one decimal each step (matches Sunderfury +4 = 4.8).</summary>
    internal static double ReduceWeight(double baseWeight, int tier)
    {
        tier = Math.Clamp(tier, 0, MaxTier);
        var current = baseWeight;
        for (var i = 0; i < tier; i++)
        {
            current = Math.Floor(current * 0.9 * 10.0) / 10.0;
            if (current < 0.1) current = 0.1;
        }

        return current;
    }

    private static bool IsNonScaling(string key) =>
        IsHeroic(key) ||
        IsDelay(key) ||
        key.Equals("Size", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Skill", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Range", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("Level", StringComparison.OrdinalIgnoreCase);

    private static bool IsHeroic(string key) =>
        key.StartsWith("Heroic", StringComparison.OrdinalIgnoreCase) ||
        key.Length == 4 && (key[0] is 'H' or 'h');

    private static bool IsDelay(string key) =>
        key.Equals("Delay", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Atk Delay", StringComparison.OrdinalIgnoreCase);

    private static bool IsWeight(string key) =>
        key.Equals("WT", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Weight", StringComparison.OrdinalIgnoreCase);

    private static bool IsWeaponDamage(string key) =>
        key.Equals("DMG", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Damage", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("Base Dmg", StringComparison.OrdinalIgnoreCase);

    private static bool IsHaste(string key) =>
        key.Equals("Haste", StringComparison.OrdinalIgnoreCase);

    public static Dictionary<string, double> ParseStatValues(string stats)
    {
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(stats)) return map;
        foreach (Match match in StatTokenRegex().Matches(stats))
        {
            var key = match.Groups["key"].Value.Trim();
            if (!double.TryParse(match.Groups["num"].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var value))
                continue;
            if (match.Groups["sign"].Value == "-")
                value = -value;
            if (IsDelay(key))
            {
                map["DELAY"] = Math.Abs(value);
                continue;
            }
            if (IsWeight(key) ||
                key.Equals("Size", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Skill", StringComparison.OrdinalIgnoreCase))
                continue;
            var normalized = NormalizeStatKey(key);
            // SV* keys collapse to one bucket — sum so multi-resist items keep full value.
            if (normalized.Equals("SV", StringComparison.OrdinalIgnoreCase))
                map["SV"] = map.GetValueOrDefault("SV") + value;
            else
                map[normalized] = value;
        }

        double? ratio = null;
        foreach (Match ratioMatch in Regex.Matches(stats, @"Ratio:\s*\(?(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase))
        {
            if (double.TryParse(ratioMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var parsed))
                ratio = parsed;
        }

        if (ratio is > 0)
            map["RATIO"] = ratio.Value;
        return map;
    }

    private static string NormalizeStatKey(string key)
    {
        if (IsHeroic(key)) return "H" + key[^3..].ToUpperInvariant();
        if (key.Equals("Damage", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("Base Dmg", StringComparison.OrdinalIgnoreCase))
            return "DMG";
        if (key.Equals("END", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("ENDUR", StringComparison.OrdinalIgnoreCase))
            return "ENDUR";
        if (key.Contains("Regen", StringComparison.OrdinalIgnoreCase))
            return key.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (key.StartsWith("SV", StringComparison.OrdinalIgnoreCase))
            return "SV";
        return key.ToUpperInvariant();
    }

    public static string TierLabel(int tier) => $"+{Math.Clamp(tier, 0, MaxTier)}";

    public static string BonusSummary(int tier)
    {
        tier = Math.Clamp(tier, 0, MaxTier);
        if (tier == 0) return "Base wiki stats (no upgrade).";
        if (tier == MaxTier)
            return "+11 preview: estimated regular stats. Amplification heroic bonuses are separate and are only shown when known.";
        var pct = tier * 10;
        return $"+{tier}: ~+{pct}% on larger stats/DMG, +{tier} on small stats, regen & haste; weight −10%/tier (compound). Matched to in-game scaling.";
    }

    public static bool TryFormatHeroicBonuses(string input, out string bonuses)
    {
        bonuses = "";
        var stats = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var text = input.Trim();
        var end = 0;
        foreach (Match match in HeroicInputRegex().Matches(text))
        {
            if (match.Index != end ||
                !int.TryParse(match.Groups["value"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ||
                !stats.TryAdd(match.Groups["stat"].Value.ToUpperInvariant(), value))
                return false;
            end = match.Index + match.Length;
        }

        if (stats.Count == 0 || end != text.Length) return false;
        bonuses = string.Join("  ·  ", stats.Select(stat =>
            $"h{stat.Key} {stat.Value.ToString("+0;-0;0", CultureInfo.InvariantCulture)}"));
        return true;
    }

    [GeneratedRegex(@"\G[\s,;]*(?:Heroic[ \t]+|H)?(?<stat>STR|STA|AGI|DEX|WIS|INT|CHA)(?:[ \t]*:[ \t]*|[ \t]+)(?<value>[+-]?[0-9]+)(?=[\s,;]|\z)[\s,;]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeroicInputRegex();

    [GeneratedRegex(@"^[ \t]*Slot[ \t]*:[ \t]*(?!NONE\b|N/A\b)\S",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex EquipmentSlotRegex();

    [GeneratedRegex(
        @"\b(?<key>(?:Heroic\s+|H)(?:STR|STA|AGI|DEX|WIS|INT|CHA)|HP\s+Regen|Mana\s+Regen|Endurance\s+Regen|End\s+Regen|Spell\s+Shield|DoT\s+Shielding|Stun\s+Resist|Damage\s+Shield|Combat\s+Effects|Heal\s+Amount|Spell\s+Damage|Base\s+Dmg|Atk\s+Delay|SV\s+[A-Za-z]+|Accuracy|Avoidance|Shielding|Clairvoyance|AC|HP|MANA|ENDUR|END|ATK|Attack|STR|STA|AGI|DEX|WIS|INT|CHA|WT|Weight|DMG|Damage|Haste|Delay|SVP|SVM|SVC|SVF|SVD)\s*:\s*(?<sign>[+-]?)(?<num>\d+(?:\.\d+)?)(?<suffix>%?)",
        RegexOptions.IgnoreCase)]
    private static partial Regex StatTokenRegex();

    [GeneratedRegex(@"^\s*Ratio\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex RatioLineRegex();
}
