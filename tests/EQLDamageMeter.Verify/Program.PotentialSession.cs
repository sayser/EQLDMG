using System.Globalization;
using System.IO;
using System.Text.Json;
using EQLDamageMeter.Models;
using EQLDamageMeter.Services;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunPotentialSessionTests()
    {
        const string minorMote = "Mote of Minor Potential";
        const string majorFragment = "Fragment of Major Potential";
        string[] lines =
        [
            "You looted a Mote of Lesser Potential from Reward Chest and stored it in your currency",
            $"You looted 2 {minorMote} from Reward Chest and stored it in your currency",
            $"You looted 3 {majorFragment} from Reward Chest and stored it in your currency",
            "You looted a Mote of Potential from Flaming Wraith's corpse and stored it in your currency",
            "--You have looted 4 Fragment of Potential from Chest .--",
            $"--You have looted a {minorMote} from a skeleton's corpse.--",
            $"You looted 2 {majorFragment} from a skeleton's corpse and stored it in your currency.",
            "--You have looted 4 Bone Chips from Reward Chest.--",
            "You looted a Spiderling Eye from Reward Chest and sold it for 7 copper.",
            $"You purchased 99 {majorFragment} from a merchant for  4 platinum.",
            $"You looted 0 {majorFragment} from Reward Chest and stored it in your currency",
            $"You looted 99999999999 {minorMote} from Reward Chest and stored it in your currency"
        ];
        var at = new DateTime(2026, 12, 18, 12, 11, 46);
        var tracker = new SessionTracker();
        tracker.StartSession("Sayser", "halas", at);
        foreach (var line in lines) tracker.Observe(at, line);
        var live = tracker.Current!;
        Check("Session counts mote quantities, including the unqualified tier",
            live.MotesLooted == 5 && live.MotesByName.GetValueOrDefault(minorMote) == 3 &&
            live.MotesByName.GetValueOrDefault("Mote of Potential") == 1);
        Check("Session counts same-second fragment stacks from chest and corpse",
            live.FragmentsLooted == 9 && live.FragmentsByName.GetValueOrDefault(majorFragment) == 5 &&
            live.FragmentsByName.GetValueOrDefault("Fragment of Potential") == 4);
        var chest = live.Loot.Mobs.SingleOrDefault(mob => mob.Name == "Reward Chest");
        Check("Reward Chest item ledger uses the same quantities and records other loot",
            chest?.Items.Any(item => item.Name == minorMote && item.Count == 2 && item.Disposition == "Stored") == true &&
            chest.Items.Any(item => item.Name == majorFragment && item.Count == 3) &&
            chest.Items.Any(item => item.Name == "Bone Chips" && item.Count == 4) &&
            chest.Items.Any(item => item.Name == "Spiderling Eye" && item.ValueCopper == 7));

        var snapshot = tracker.CreateSnapshot()!;
        tracker.Observe(at.AddSeconds(1), lines[2]);
        var saved = JsonSerializer.Deserialize<SessionRecord>(JsonSerializer.Serialize(snapshot))!;
        Check("Fragment snapshots and saved sessions retain independent totals",
            tracker.Current!.FragmentsLooted == 12 && saved.FragmentsLooted == 9 &&
            saved.FragmentsByName.GetValueOrDefault(majorFragment) == 5);
        var details = SessionEntryViewModel.FromRecord(saved, isLive: false);
        Check("Session Details shows separate totals and both item types in the breakdown",
            details.MotesText == "5" && details.FragmentsText == "9" &&
            details.PotentialRows.Contains(new PotentialCountRow(minorMote, 3)) &&
            details.PotentialRows.Contains(new PotentialCountRow(majorFragment, 5)));
        var legacy = JsonSerializer.Deserialize<SessionRecord>(
            """{"MotesLooted":2,"MotesByName":{"Mote of Lesser Potential":2}}""")!;
        var legacyDetails = SessionEntryViewModel.FromRecord(legacy, isLive: false);
        Check("Older session files still display their stored mote totals",
            legacyDetails.MotesText == "2" && legacyDetails.FragmentsText == "0" &&
            legacyDetails.PotentialRows.Count == 1);

        var path = Path.GetTempFileName();
        try
        {
            var prefix = $"[{at.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] ";
            File.WriteAllLines(path, lines.Select(line => prefix + line));
            var backfilled = SessionLogBackfill.TryBuild(path, "Sayser", "halas", TimeSpan.FromHours(3));
            Check("Backfill recovers missed chest pickups from the log",
                backfilled is { MotesLooted: 5, FragmentsLooted: 9 } &&
                backfilled.FragmentsByName.GetValueOrDefault(majorFragment) == 5);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
