using System.Globalization;
using EQLDamageMeter.Services;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunMultiplePetTests()
    {
        const string owner = "Sayser";
        const string target = "Baron Telyx V`Zher";
        var start = new DateTime(2026, 12, 23, 11, 16, 15);
        var group = new GroupStateTracker(owner);
        var encounter = new EncounterTracker(owner);
        var parser = new LogLineParser(owner);

        GroupChange Feed(int seconds, string message)
        {
            var timestamp = start.AddSeconds(seconds);
            var envelope = timestamp.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture);
            if (!parser.TryParse($"[{envelope}] {message}", out var parsed) || parsed is null)
                throw new InvalidOperationException($"Could not parse regression line: {message}");

            var change = group.Process(parsed.Message, parsed.Timestamp);
            if (parsed.Damage is { } damage) group.ObserveDamage(damage);
            encounter.ApplyGroupChange(change, parsed.Timestamp);
            encounter.ProcessMessage(parsed.Timestamp, parsed.Message);
            if (parsed.Damage is { } hit) encounter.Process(hit, group);
            return change;
        }

        bool IsOwned(string pet) => group.TryGetControlledPetOwner(pet, out var actual) && actual == owner;

        // The position reply, paired attack replies and crush hits are from the live log.
        // Add a third pet and another reply to check that ownership starts only once.
        var position = Feed(0, "Xeker says, 'Changing position, Master.'");
        Check("A pet's position reply identifies it before its first attack tell",
            position.Kind == GroupChangeKind.PetControlled && IsOwned("Xeker"));
        Feed(1, $"Xeker told you, 'Attacking {target} Master.'");
        Feed(1, $"Zobober told you, 'Attacking {target} Master.'");
        Feed(1, $"Jarobtik says, 'My leader is {owner}.'");
        Check("One owner keeps three pets registered", IsOwned("Xeker") && IsOwned("Zobober") && IsOwned("Jarobtik"));
        var repeated = Feed(2, $"Xeker told you, 'Attacking {target} Master.'");
        Check("Repeated master tell retains the first ownership timestamp",
            repeated.Kind == GroupChangeKind.None && group.WasConfirmedMemberOrPetAt("Xeker", start));

        Feed(3, $"You slash {target} for 100 points of damage.");
        Feed(3, $"Xeker crushes {target} for 164 points of damage.");
        Feed(4, $"Zobober crushes {target} for 164 points of damage.");
        Feed(4, $"Jarobtik kicks {target} for 72 points of damage.");
        var saved = encounter.CreateSnapshot(start.AddSeconds(4), group)!;
        var combined = FightStats.CombinePetAggregates(saved.Combatants.ToArray()).Single(row => row.Name == owner);
        Check("Pet hits all count in the owner's combined damage", combined.Damage == 500, $"actual={combined.Damage}");
        var rows = DpsOverlayDamageRow.Create(combined, 5, false, _ => null!)
            .Where(row => row.IsPet).ToDictionary(row => row.Name, row => row.Damage);
        Check("Combined overlay lists all three pet damage totals",
            rows.Count == 3 && rows.GetValueOrDefault("Xeker") == 164 &&
            rows.GetValueOrDefault("Zobober") == 164 && rows.GetValueOrDefault("Jarobtik") == 72);

        Feed(5, $"Zobober has been slain by {target}!");
        Check("Losing one pet preserves the other two", !IsOwned("Zobober") && IsOwned("Xeker") && IsOwned("Jarobtik"));
        Feed(6, "You begin casting Allure.");
        Feed(7, "a revenant has been charmed.");
        Check("A new charm leaves summoned pets registered", IsOwned("a revenant") && IsOwned("Xeker") && IsOwned("Jarobtik"));
        Feed(8, "You begin casting Allure.");
        Feed(9, "a sentinel has been charmed.");
        Check("Replacing a charm only detaches the previous charm",
            !IsOwned("a revenant") && IsOwned("a sentinel") && IsOwned("Xeker") && IsOwned("Jarobtik"));
        Feed(10, "Your Allure spell has worn off of a sentinel.");
        Check("Charm wear-off leaves summoned pets registered",
            !IsOwned("a sentinel") && IsOwned("Xeker") && IsOwned("Jarobtik"));
        Feed(11, "LOADING, PLEASE WAIT...");
        Check("Zoning clears all local pet bindings", !IsOwned("Xeker") && !IsOwned("Jarobtik"));
    }
}
