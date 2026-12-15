using System.Globalization;
using System.IO;
using EQLDamageMeter.Services;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunGroupHealingAttributionTests()
    {
        const string dragoon = "an elite dragoon";
        var parser = new LogLineParser("Sayser");
        var healAt = new DateTime(2026, 9, 7, 20, 12, 2);
        var pullAt = new DateTime(2026, 12, 15, 15, 14, 9);
        var group = new GroupStateTracker("Sayser");
        var encounter = new EncounterTracker("Sayser");

        static string Raw(DateTime at, string message) =>
            $"[{at.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {message}";

        // Historical group heals reached a charmed dragoon before we had a pet binding.
        // The restored roster must not make every later dragoon a friendly entity.
        string[] history =
        [
            Raw(healAt.AddMinutes(-1), "You have joined the group."),
            Raw(healAt.AddSeconds(-1), "Cleric has joined the group."),
            Raw(healAt, "Cleric healed an elite dragoon for 104 (204) hit points by Valor."),
            Raw(healAt, "Cleric healed you for 0 (204) hit points by Valor."),
            Raw(healAt, "Cleric healed Scout for 0 (204) hit points by Valor."),
            Raw(healAt, "Cleric healed Scout's pet for 204 hit points by Valor."),
            Raw(pullAt.AddMinutes(-1), "You have entered The Plane of Hate."),
            Raw(pullAt.AddSeconds(-5), "Jonektik told you, 'Attacking a forsaken revenant Master.'")
        ];
        var log = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(log, history);
            GroupContextRestorer.RestoreAsync(log, new FileInfo(log).Length, parser, group)
                .GetAwaiter().GetResult();
        }
        finally
        {
            File.Delete(log);
        }

        Check("A historical group heal still recovers missing player membership",
            group.IsConfirmedMemberOrPet("Scout") && group.KnownMembers.Contains("Scout"));
        Check("Group heals do not put owned pets or multiword NPCs in the player roster",
            group.IsConfirmedMemberOrPet("Scout's pet") && !group.KnownMembers.Contains("Scout's pet") &&
            !group.IsConfirmedMemberOrPet(dragoon));
        Check("Explicit companion evidence still restores pet ownership",
            group.TryGetControlledPetOwner("Jonektik", out var owner) && owner == "Sayser");

        void Feed(int seconds, string message)
        {
            if (!parser.TryParse(Raw(pullAt.AddSeconds(seconds), message), out var parsed) || parsed is null)
                throw new InvalidOperationException("Bad group heal attribution fixture: " + message);
            var change = group.Process(parsed.Message, parsed.Timestamp);
            if (parsed.Damage is { } hit) group.ObserveDamage(hit);
            if (parsed.Outcome is { } result) group.ObserveOutcome(result);
            encounter.ApplyGroupChange(change, parsed.Timestamp);
            encounter.ProcessMessage(parsed.Timestamp, parsed.Message);
            if (parsed.Damage is { } damage) encounter.Process(damage, group);
            if (parsed.Outcome is { } outcome) encounter.ProcessOutcome(outcome, group);
        }

        Feed(0, "You hit an elite dragoon for 551 points of magic damage by Drain Spirit IX.");
        Feed(0, "You slash an elite dragoon for 259 points of damage. (Riposte)");
        Feed(1, "An elite dragoon kicks YOU for 49 points of damage.");
        Feed(2, "You try to bash an elite dragoon, but miss!");
        Feed(12, "Jonektik punches an elite dragoon for 18 points of damage.");
        Feed(24, "An elite dragoon cleaves Jonektik for 209 points of damage.");
        Feed(64, "You have slain an elite dragoon!");
        encounter.FinalizeIfInactive(pullAt.AddSeconds(69));

        var player = encounter.Combatants.SingleOrDefault(c => c.Name == "Sayser");
        var pet = encounter.Combatants.SingleOrDefault(c => c.Name == "Jonektik");
        Check("The elite dragoon fight records player hits and misses as offense",
            player is { Damage: 810, Hits: 2, Misses: 1, DamageTaken: 49 });
        Check("Pet offense and incoming damage are separate; the enemy is not ranked",
            pet is { Damage: 18, DamageTaken: 209 } &&
            !encounter.Combatants.Any(c => c.Name.Equals(dragoon, StringComparison.OrdinalIgnoreCase)));
        Check("Only the hostile dragoon holds the pull open",
            encounter.IsFinalized && encounter.EndedAt == pullAt.AddSeconds(64));
    }
}
