namespace EQLDamageMeter.Services;

internal sealed record ReincarnationEntry(string Kind, string Name, string Passive,
    string RankOne, string RankTwo, string RankThree, string? Active = null)
{
    public string Key => $"{Kind} Reincarnation: {Name}";
}

// https://eqlwiki.com/Alternate_Advancement#Special_AAs
// These are the total benefits at each rank, not increments added to the previous rank.
internal static class ReincarnationCatalog
{
    public const int MaxRank = 3;

    public static IReadOnlyList<ReincarnationEntry> Classes { get; } =
    [
        new("Class", "Bard", "Movement speed", "+3%", "+6%", "+9%", "Fading Memories"),
        new("Class", "Beastlord", "Pet attack delay", "−3%", "−6%", "−9%", "Bestial Fury"),
        new("Class", "Berserker", "Endurance costs", "−3%", "−6%", "−9%", "Blood Scar"),
        new("Class", "Cleric", "Mana cost for healing spells", "−2%", "−4%", "−6%", "Divine Wrath"),
        new("Class", "Druid", "Spell cast time", "−2%", "−4%", "−6%", "Nature's Revenge"),
        new("Class", "Enchanter", "Mana cost for non-damaging detrimental spells", "−3%", "−6%", "−9%", "Rune of Acceleration"),
        new("Class", "Magician", "Pet damage", "+3%", "+6%", "+9%", "Summoner's Rune"),
        new("Class", "Monk", "Dodge chance", "+2%", "+4%", "+6%", "Perfect Self"),
        new("Class", "Necromancer", "Mana cost for damage-over-time spells", "−2%", "−4%", "−6%", "Defiled Rune"),
        new("Class", "Paladin", "Effectiveness of incoming instant heals", "+3%", "+6%", "+9%", "Healing Touch"),
        new("Class", "Ranger", "Hit chance", "+3%", "+6%", "+9%", "Perfect Technique"),
        new("Class", "Rogue", "Activated combat skill damage", "+3%", "+6%", "+9%", "Preparation"),
        new("Class", "Shadow Knight", "Instant lifetap damage", "+3%", "+6%", "+9%", "Drain Touch"),
        new("Class", "Shaman", "Mana cost for beneficial non-healing spells", "−3%", "−6%", "−9%", "Judgement"),
        new("Class", "Warrior", "Incoming melee damage", "−2%", "−4%", "−6%", "Thrash"),
        new("Class", "Wizard", "Mana cost for direct damage spells", "−2%", "−4%", "−6%", "Rune of Twincast")
    ];

    public static IReadOnlyList<ReincarnationEntry> Races { get; } =
    [
        new("Race", "Barbarian", "Incoming cold damage", "−3%", "−6%", "−9%"),
        new("Race", "Dark Elf", "Incoming fire damage", "−3%", "−6%", "−9%"),
        new("Race", "Dwarf", "Chance to resist fear", "+10%", "+20%", "+30%"),
        new("Race", "Erudite", "Mana regeneration", "+2", "+4", "+6"),
        new("Race", "Froglok", "HP regeneration and jump power",
            "+1 HP regen, +10% jump", "+2 HP regen, +20% jump", "+3 HP regen, +30% jump"),
        new("Race", "Gnome", "Chance to resist charm and mez", "+10%", "+20%", "+30%"),
        new("Race", "Half Dark Elf", "Tracking and map awareness range", "+10%", "+20%", "+30%"),
        new("Race", "Half Elf", "Base stat caps and all resists", "+3 each", "+6 each", "+9 each"),
        new("Race", "Halfling", "Effect of movement slows", "−15%", "−30%", "−45%"),
        new("Race", "High Elf", "Incoming magic damage", "−3%", "−6%", "−9%"),
        new("Race", "Human", "Base stat caps", "+5", "+10", "+15"),
        new("Race", "Iksar", "HP regeneration and base armor class",
            "+2 HP regen, +5 AC", "+4 HP regen, +10 AC", "+6 HP regen, +15 AC"),
        new("Race", "Kerran", "Endurance regeneration and Safe Fall",
            "+2 END regen, +10 Safe Fall", "+4 END regen, +20 Safe Fall", "+6 END regen, +30 Safe Fall"),
        new("Race", "Ogre", "Chance to resist stun", "+10%", "+20%", "+30%"),
        new("Race", "Troll", "HP regeneration", "+3", "+6", "+9"),
        new("Race", "Wood Elf", "Spell and ranged attack range", "+10 units", "+20 units", "+30 units")
    ];

    private static readonly Dictionary<string, string> Keys = Classes.Concat(Races)
        .ToDictionary(entry => entry.Key, entry => entry.Key, StringComparer.OrdinalIgnoreCase);

    public static bool TryGetKey(string ability, out string key) => Keys.TryGetValue(ability, out key!);
}
