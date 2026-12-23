using System.IO;
using System.Text.Json;
using EQLDamageMeter.Models;
using EQLDamageMeter.Services;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunSessionHistoryTests()
    {
        var path = Path.GetTempFileName();
        try
        {
            var day = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
            var yesterday = new SessionRecord
            {
                Id = "2026-12-20T12:00:00.0000000Z", StartedAt = day.AddDays(-1), Character = "Sayser",
                MotesLooted = 3
            };
            File.WriteAllText(path, JsonSerializer.Serialize(new SessionInfoDocument { Sessions = [yesterday] }));

            var store = new SessionInfoStore(path);
            var otherStore = new SessionInfoStore(path);
            var launch = new SessionTracker();
            launch.StartSession("Sayser", "halas", day);
            launch.Observe(day.AddMinutes(2), "You have gained an ability point!");
            var interrupted = launch.CreateSnapshot()!;
            interrupted.LastSavedAt = day.AddMinutes(30);
            var compete = new SessionTracker();
            compete.StartSession("Sayser", "halas", day.AddHours(3));
            var finished = compete.EndSession(day.AddHours(4))!;
            var nextLaunch = new SessionTracker();
            nextLaunch.StartSession("Sayser", "halas", day.AddDays(1));
            var idle = nextLaunch.CreateSnapshot()!;
            idle.LastSavedAt = idle.StartedAt.AddMinutes(1);

            var saved = Task.WhenAll(store.TrySaveSessionAsync(interrupted), otherStore.TrySaveSessionAsync(finished),
                store.TrySaveSessionAsync(idle)).GetAwaiter().GetResult();
            var rows = new SessionInfoStore(path).TryLoadSessions();
            Check("Separate launches survive saves and appear newest-first, including multiple launches on one day",
                saved.All(x => x) && rows.Select(x => x.Id).SequenceEqual([idle.Id, finished.Id, interrupted.Id, yesterday.Id]));
            var recovered = rows.FirstOrDefault(x => x.Id == interrupted.Id);
            Check("Interrupted-session checkpoints retain the last saved stats and time",
                recovered is { AaPointsGained: 1, EndedAt: null } && recovered.LastSavedAt == day.AddMinutes(30));
            if (recovered is not null)
            {
                var details = SessionEntryViewModel.FromRecord(recovered, isLive: false);
                Check("Interrupted history uses the saved duration, not elapsed time since launch",
                    details.DurationText == "30m 0s" && details.Subtitle.StartsWith("Last saved ") &&
                    details.AaPointsRateText.EndsWith("/hr") && details.AaPointsRateText.StartsWith("+2"));
            }
            else Check("Interrupted session details exist", false);

            var legacyRecord = rows.FirstOrDefault(x => x.Id == yesterday.Id);
            Check("Older unfinished records remain visible without inventing their end time",
                legacyRecord is not null &&
                SessionEntryViewModel.FromRecord(legacyRecord, isLive: false) is
                { Subtitle: "End time unavailable", MotesText: "3", MotesRateText: "—/hr" });

            var closed = launch.EndSession(day.AddMinutes(42))!;
            Check("A clean close replaces its own checkpoint",
                store.TrySaveSessionAsync(closed).GetAwaiter().GetResult() &&
                otherStore.TrySaveSessionAsync(interrupted).GetAwaiter().GetResult() &&
                store.TryLoadSessions() is { Count: 4 } latest &&
                latest.Single(x => x.Id == interrupted.Id).EndedAt == day.AddMinutes(42));

            var oldClose = SessionTracker.Clone(yesterday);
            oldClose.EndedAt = oldClose.StartedAt.AddHours(2);
            var temporaryOnly = new SessionRecord { Id = "missing", StartedAt = day.AddDays(-2) };
            var staleClose = SessionTracker.Clone(finished);
            staleClose.EndedAt = staleClose.StartedAt.AddMinutes(1);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new SessionInfoDocument
            {
                Sessions = [oldClose, temporaryOnly, staleClose]
            }));
            var afterUpgrade = new SessionInfoStore(path);
            var recoveredLegacy = afterUpgrade.TryLoadSessions();
            Check("A stranded legacy save recovers the last close and any missing sessions",
                recoveredLegacy.Count == 5 && recoveredLegacy.Last().Id == temporaryOnly.Id &&
                recoveredLegacy.Single(x => x.Id == yesterday.Id).EndedAt == oldClose.EndedAt &&
                recoveredLegacy.Single(x => x.Id == finished.Id).EndedAt == finished.EndedAt);
            Check("Recovered data is saved in the main history file",
                afterUpgrade.TrySaveSessionAsync(idle).GetAwaiter().GetResult());
            File.WriteAllText(path + ".tmp", "{");
            Check("An incomplete temporary save cannot hide the recovered history",
                new SessionInfoStore(path).TryLoadSessions().Count == 5);

            const string damagedFile = "{";
            File.WriteAllText(path, damagedFile);
            Check("A broken session file is not replaced with a single new session",
                !store.TrySaveSessionAsync(idle).GetAwaiter().GetResult() && File.ReadAllText(path) == damagedFile);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
    }
}
