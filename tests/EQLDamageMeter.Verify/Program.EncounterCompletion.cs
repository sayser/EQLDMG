using System.Globalization;
using EQLDamageMeter.Services;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunEncounterCompletionTests()
    {
        var start = new DateTime(2026, 12, 13, 20, 38, 38);
        var encounter = new EncounterTracker("Sayser");
        var group = new GroupStateTracker("Sayser");
        var parser = new LogLineParser("Sayser");

        void Feed(int seconds, string message)
        {
            var at = start.AddSeconds(seconds);
            encounter.FinalizeIfInactive(at);
            var raw = $"[{at.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {message}";
            if (!parser.TryParse(raw, out var line) || line is null)
                throw new InvalidOperationException("Bad encounter completion fixture: " + raw);
            var change = group.Process(line.Message, line.Timestamp);
            if (line.Damage is { } damage) group.ObserveDamage(damage);
            if (line.Outcome is { } outcome) group.ObserveOutcome(outcome);
            encounter.ApplyGroupChange(change, line.Timestamp);
            encounter.ProcessMessage(line.Timestamp, line.Message);
            if (line.Damage is { } hit) encounter.Process(hit, group);
            if (line.Outcome is { } result) encounter.ProcessOutcome(result, group);
        }

        // Befallen: the pet stops when its owner dies, with no pet death in the log.
        Feed(1, "A Teir`Dal shadowknight slashes YOU for 30 points of damage.");
        Feed(3, "A shadowknight pet hits YOU for 1 point of damage.");
        Feed(16, "A shadowknight pet tries to bash YOU, but misses!");
        Feed(17, "You shoot a shadowknight for 322 points of damage. (Double Bow Shot)");
        Feed(17, "You have slain a shadowknight!");
        encounter.FinalizeIfInactive(start.AddSeconds(22));
        Check("A vanished pet does not close the fight while a different enemy remains",
            !encounter.IsFinalized && encounter.CompletionCandidateAt is null);
        Feed(38, "You shoot a Teir`Dal shadowknight for 325 points of damage. (Double Bow Shot)");
        Feed(38, "You have slain a Teir`Dal shadowknight!");
        encounter.FinalizeIfInactive(start.AddSeconds(42));
        Check("Last kill still gives the full grace window", !encounter.IsFinalized);
        encounter.FinalizeIfInactive(start.AddSeconds(43));
        var completed = encounter.CreateSnapshot(start.AddSeconds(43));
        Check("The vanished pet no longer leaves the completed Befallen pull live",
            encounter.IsFinalized && encounter.EndedAt == start.AddSeconds(38));
        Check("Retiring a pet preserves its damage and place in the fight breakdown",
            completed?.Targets.Contains("A shadowknight pet", StringComparer.OrdinalIgnoreCase) == true &&
            completed.Combatants.Single(c => c.Name == "Sayser").DamageTaken == 31);
        Feed(49, "You hit Knight V`Tal for 20 points of damage.");
        Check("The next pull starts a fresh encounter instead of merging into Befallen's previous pull",
            encounter.StartedAt == start.AddSeconds(49) &&
            encounter.Combatants.Single(c => c.Name == "Sayser").Damage == 20);

        encounter.Reset();
        Feed(60, "You hit a shadowknight for 20 points of damage.");
        Feed(61, "A shadowknight pet hits YOU for 1 point of damage.");
        Feed(62, "You have slain a shadowknight!");
        Check("The owner kill starts normal grace when only its pet is left",
            encounter.CompletionCandidateAt == start.AddSeconds(62));
        Feed(64, "A shadowknight pet tries to hit YOU, but misses!");
        encounter.FinalizeIfInactive(start.AddSeconds(67));
        Check("A same-named pet still attacking during grace keeps the encounter live",
            !encounter.IsFinalized && encounter.CompletionCandidateAt is null);
        Feed(69, "You have slain a shadowknight pet!");
        encounter.FinalizeIfInactive(start.AddSeconds(74));
        Check("A pet that stays active closes on its own kill", encounter.EndedAt == start.AddSeconds(69));

        encounter.Reset();
        Feed(80, "You hit a shadowknight for 20 points of damage.");
        Feed(81, "A Teir`Dal shadowknight pet hits YOU for 1 point of damage.");
        Feed(82, "You have slain a shadowknight!");
        encounter.FinalizeIfInactive(start.AddSeconds(87));
        Check("An unrelated pet with a similar name still holds the pull open",
            !encounter.IsFinalized && encounter.CompletionCandidateAt is null);
    }
}
