namespace EQLDamageMeter.Services;

public sealed record RaidBoss(string Name, bool WeeklyLoot, params string[] Aliases);

public sealed record RaidArea(string Era, string Name, string[] ZoneNames, RaidBoss[] Bosses);

public static class RaidCatalog
{
    // EQ Legends raid encounter wiki, official Kunark launch/hotfix notes,
    // and in-game zone/kill names. Named encounters without a verified raid
    // loot timer are tracked separately and never get an invented unlock.
    public static IReadOnlyList<RaidArea> Areas { get; } =
    [
        new("Classic", "The Hole", ["The Ruins of Old Paineel", "The Hole"],
            [new("Master Yael", true)]),
        new("Classic", "Kedge Keep", ["Kedge Keep"],
            [new("Phinigel Autropos", true)]),
        new("Classic", "Permafrost", ["The Permafrost Caverns", "Permafrost"],
            [new("Lady Vox", true)]),
        new("Classic", "Nagafen’s Lair", ["Nagafen's Lair"],
            [new("King Tranix", true), new("Warlord Skarlon", true), new("Magus Rokyl", true, "Magi Rokyl"),
             new("Lord Nagafen", true)]),
        new("Classic", "Plane of Hate", ["The Plane of Hate", "Plane of Hate"],
            [new("Maestro of Rancor", true), new("Innoruuk", true, "Innoruuk, the Prince of Hate"),
             new("Ashenbone Broodmaster", false), new("Avatar of Abhorrence", false), new("Coercer T'vala", false),
             new("Grandmaster R'Tal", false), new("High Priest M'kari", false), new("Lord of Ire", false),
             new("Lord of Loathing", false), new("Magi P'Tasa", false), new("Mistress of Scorn", false)]),
        new("Classic", "Plane of Fear", ["The Plane of Fear", "Plane of Fear"],
            [new("Dread", true), new("Fright", true), new("Terror", true),
             new("Dracoliche", false, "A dracoliche"), new("Cazic-Thule", true, "Cazic Thule")]),
        new("Kunark", "Karnor’s Castle", ["Karnor's Castle"],
            [new("Watch Captain Troveg", true), new("Mortiferous Protector", true, "Protector Mortiferous"),
             new("Praesidium Protector", true, "Protector Praesidium"), new("Atrox Protector", true, "Protector Atrox"),
             new("Drusella Sathir", true)]),
        new("Kunark", "Veeshan’s Peak", ["Veeshan's Peak", "Veeshans Peak"],
            [new("Commander Grimsnarl", false), new("Silverwing", true), new("Xygoz", true),
             new("Phara Dar", true), new("Druushk", true), new("Nexona", true), new("Hoshkar", true)]),
        new("Kunark", "The Ruins of Sebilis", ["The Ruins of Sebilis", "Old Sebilis"],
            [new("Trakanon", true)]),
        new("Kunark", "Skyfire Mountains", ["The Skyfire Mountains", "Skyfire Mountains"],
            [new("Severilous", true), new("Talendor", true), new("Gorenaire", true)]),
        new("Kunark", "Chardok Royals", ["Chardok"],
            [new("Prince Selrach Di'zok", false), new("Overking Bathezid", false), new("Queen Velazul Di'zok", false)]),
        new("Other encounters", "Plane of Sky · non-raid instance", ["The Plane of Sky", "Plane of Sky"],
            [new("Protector of Sky", false), new("Noble Dojorn", false), new("Gorgalosk", false),
             new("Keeper of Souls", false), new("Overseer of Air", false), new("The Spiroc Lord", false),
             new("Bazzt Zzzt", false), new("Sister of the Spire", false), new("The Hand of Veeshan", false),
             new("Eye of Veeshan", false)]),
        new("Other encounters", "World and triggered targets", [],
            [new("Venril Sathir", false), new("Faydedar", false), new("King Xorbb", false), new("Cazel", false)])
    ];

    private static readonly Dictionary<string, RaidArea> Zones = Areas
        .SelectMany(area => area.ZoneNames.Select(zone => (Zone: Normalize(zone), Area: area)))
        .ToDictionary(entry => entry.Zone, entry => entry.Area, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, (RaidArea Area, RaidBoss Boss)> Bosses = Areas
        .SelectMany(area => area.Bosses.SelectMany(boss => boss.Aliases.Prepend(boss.Name)
            .Select(name => (Name: Normalize(name), Area: area, Boss: boss))))
        .ToDictionary(entry => entry.Name, entry => (entry.Area, entry.Boss), StringComparer.OrdinalIgnoreCase);

    public static RaidArea? FindArea(string zone) => Zones.GetValueOrDefault(Normalize(zone));

    public static bool TryFindBoss(string name, out (RaidArea Area, RaidBoss Boss) result) =>
        Bosses.TryGetValue(Normalize(name), out result);

    private static string Normalize(string value) => value.Trim().Replace('`', '\'').Replace('’', '\'');
}
