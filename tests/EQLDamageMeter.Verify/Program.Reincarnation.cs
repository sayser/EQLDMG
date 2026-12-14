using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EQLDamageMeter.Controls;
using EQLDamageMeter.Services;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunReincarnationTests()
    {
        using var root = new RaidRegressionDirectory();
        var store = root.File("reincarnation.json");
        var log = root.File("eqlog_Sayser_halas.txt");
        var at = new DateTime(2026, 12, 13, 16, 0, 0);
        const string warrior = "Class Reincarnation: Warrior";
        const string halfDarkElf = "Race Reincarnation: Half Dark Elf";
        var gain = $"You have gained the ability \"{warrior}\" at a cost of 0 ability points.";
        var upgrade = $"You have improved {warrior} 3 at a cost of 0 ability points.";
        var race = $"You have improved {halfDarkElf} 2 at a cost of 0 ability points.";
        Check("The reincarnation catalog includes all documented classes and playable races",
            ReincarnationCatalog.Classes.Count == 16 && ReincarnationCatalog.Races.Count == 16 &&
            ReincarnationCatalog.Classes.All(row => row.Active is not null) &&
            ReincarnationCatalog.Races.All(row => row.Active is null));
        Check("The Warrior AA has the wiki's total melee reductions and rank III ability",
            ReincarnationCatalog.Classes.Single(row => row.Name == "Warrior") is
                { RankOne: "−2%", RankTwo: "−4%", RankThree: "−6%", Active: "Thrash" });
        Check("Race rank totals preserve both modifiers and their units",
            ReincarnationCatalog.Races.Single(row => row.Name == "Iksar") is
                { RankOne: "+2 HP regen, +5 AC", RankTwo: "+4 HP regen, +10 AC", RankThree: "+6 HP regen, +15 AC" } &&
            ReincarnationCatalog.Races.Single(row => row.Name == "Froglok").RankThree == "+3 HP regen, +30% jump");
        Check("Only local AA records with known, exact names and ranks count",
            ReincarnationLog.TryParse(at, gain, out var key, out var rank) && key == warrior && rank?.Rank == 1 &&
            ReincarnationLog.TryParse(at, race, out key, out rank) && key == halfDarkElf && rank?.Rank == 2 &&
            new[]
            {
                "You looted a Token of Reincarnation.",
                "You say, '" + gain + "'",
                "Otherplayer tells General:1, '" + upgrade + "'",
                "You have gained the ability \"Reincarnation: Race Completionist\" at a cost of 0 ability points.",
                "You have gained the ability \"Race Reincarnation: Drakkin\" at a cost of 0 ability points.",
                upgrade.Replace(" 3 ", " 4 ", StringComparison.Ordinal),
                upgrade + " More text"
            }.All(line => !ReincarnationLog.TryParse(at, line, out _, out _)));

        string Line(string message, int second = 0) =>
            $"[{at.AddSeconds(second).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {message}\r\n";

        // Force a real record across the scanner's buffer boundary and include an oversized line.
        var text = new string('x', 64 * 1024 - 20) + "\n" + Line(gain) + Line(gain, 1) +
            new string('x', 68 * 1024) + "\n" + Line(race.ToUpperInvariant(), 2);
        var boundary = Encoding.UTF8.GetByteCount(text);
        File.WriteAllText(log, text + Line(upgrade, 3));
        var found = ReincarnationLog.ReadHistory(log, boundary + 20, "Sayser", default);
        Check("Log scan reads cross-buffer records once and does not consume a partial record at the live boundary",
            found.Count == 2 && found.GetValueOrDefault(warrior) is { Rank: 1, SeenAt: var timestamp } && timestamp == at &&
            found.GetValueOrDefault(halfDarkElf)?.Rank == 2);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var observedCancel = false;
        try { ReincarnationLog.ReadHistory(log, boundary, "Sayser", canceled.Token); }
        catch (OperationCanceledException) { observedCancel = true; }
        Check("The history reader honors cancellation", observedCancel);

        var local = new LogIdentity("Sayser", "Halas");
        var view = new ReincarnationViewModel(store);
        var current = SynchronizationContext.Current;
        using (var dispatcher = new RaidRegressionDispatcher())
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            SynchronizationContext.SetSynchronizationContext(dispatcher);
            try
            {
                var attaching = view.AttachAsync(log, boundary, local, timeout.Token);
                view.Observe(at.AddSeconds(3), upgrade);
                view.Observe(at.AddSeconds(4), upgrade);
                dispatcher.Finish(attaching, timeout.Token);
            }
            finally { SynchronizationContext.SetSynchronizationContext(current); }
        }

        var warriorRow = view.Classes.Single(row => row.Name == "Warrior");
        var bard = view.Classes.Single(row => row.Name == "Bard");
        Check("Live rank III survives a replay of earlier rank I and duplicate notices do not inflate it",
            warriorRow.Rank == 3 && warriorRow.Progress.LoggedRank?.SeenAt == at.AddSeconds(3) &&
            view.Races.Single(row => row.Name == "Half Dark Elf").Rank == 2);
        bard.SelectedRankIndex = 3; // Rank II
        warriorRow.SelectedRankIndex = 1; // Explicit rank 0 must not erase positive log evidence.
        Check("Manual progress is distinguished from log evidence",
            bard.Rank == 2 && bard.Evidence == "Entered from AA window" &&
            warriorRow.Rank == 3 && warriorRow.Evidence.StartsWith("Log", StringComparison.Ordinal));

        view.AttachAsync(log, 0, new LogIdentity("Sayser", "Other"), default).GetAwaiter().GetResult();
        Check("Same-name characters on another server do not share ranks", warriorRow.Rank == -1 && bard.Rank == -1);
        bard.SelectedRankIndex = 2;
        var reopened = new ReincarnationViewModel(store);
        reopened.AttachAsync(log, 0, new LogIdentity("sayser", "HALAS"), default).GetAwaiter().GetResult();
        Check("Manual and log evidence persist across restarts without sharing different characters",
            reopened.Classes.Single(row => row.Name == "Bard").Rank == 2 &&
            reopened.Classes.Single(row => row.Name == "Warrior").Rank == 3 &&
            new ReincarnationStore(store).Load(ReincarnationStore.ProfileKey(new("Alice", "Halas"))).Count == 0);
        reopened.Classes.Single(row => row.Name == "Bard").SelectedRankIndex = 0;
        reopened.Classes.Single(row => row.Name == "Warrior").SelectedRankIndex = 0;
        Check("Auto clears only the manual entry",
            reopened.Classes.Single(row => row.Name == "Bard").Rank == -1 &&
            reopened.Classes.Single(row => row.Name == "Warrior").Rank == 3);

        var switchStore = root.File("switch-reincarnation.json");
        var switching = new ReincarnationViewModel(switchStore);
        using (var dispatcher = new RaidRegressionDispatcher())
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            SynchronizationContext.SetSynchronizationContext(dispatcher);
            try
            {
                var previous = switching.AttachAsync(log, boundary, local, timeout.Token);
                var replacement = switching.AttachAsync(log, 0, new LogIdentity("Alice", "Halas"), timeout.Token);
                dispatcher.Finish(Task.WhenAll(previous, replacement), timeout.Token);
            }
            finally { SynchronizationContext.SetSynchronizationContext(current); }
        }
        Check("A canceled scan neither crosses characters nor creates a blank store",
            switching.Character.StartsWith("Alice", StringComparison.Ordinal) &&
            switching.Classes.All(row => row.Rank == -1) && switching.Races.All(row => row.Rank == -1) &&
            !File.Exists(switchStore));

        var corruptPath = root.File("corrupt-reincarnation.json");
        const string damaged = "{ broken";
        File.WriteAllText(corruptPath, damaged);
        var broken = new ReincarnationViewModel(corruptPath);
        broken.AttachAsync(log, 0, local, default).GetAwaiter().GetResult();
        broken.Classes[0].SelectedRankIndex = 2;
        Check("An unreadable existing store is not overwritten by an edit",
            File.ReadAllText(corruptPath) == damaged && broken.Classes[0].Rank == 1 && broken.CanRetrySave);
        File.Delete(corruptPath);
        broken.Flush();
        Check("Retry saves unsaved edits once storage is available",
            !broken.CanRetrySave && broken.SaveStatus == "" && new ReincarnationStore(corruptPath)
                .Load(ReincarnationStore.ProfileKey(local)).Values.Single().Rank == 1 &&
            UserDataGuard.ProtectedFileNames.Contains("reincarnation.json"));

        VerifyReincarnationPanel(root.File("ui-progress.json"), log, local);
    }

    private static void VerifyReincarnationPanel(string store, string log, LogIdentity identity)
    {
        var passed = false;
        var readableChoices = false;
        var allRanksVisible = false;
        var renderedLabels = "";
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var view = new ReincarnationViewModel(store);
                var panel = new ReincarnationPanel { DataContext = view };
                panel.Measure(new Size(1080, 650));
                panel.Arrange(new Rect(0, 0, 1080, 650));
                panel.UpdateLayout();
                var combo = Visuals<ComboBox>(panel).FirstOrDefault();
                if (combo is null || combo.IsEnabled || combo.SelectedIndex != 0) return;
                // This headless panel has no presentation source; inspect the
                // template's visibility and the labels on the first class card.
                var labels = Visuals<TextBlock>(panel)
                    .Where(text => text.Visibility == Visibility.Visible && ReferenceEquals(text.DataContext, combo.DataContext))
                    .Select(text => text.Text).ToHashSet();
                renderedLabels = string.Join(" | ", labels);
                allRanksVisible = labels.Contains("I: +3%") && labels.Contains("II: +6%") &&
                    labels.Contains("III: +9%") && labels.Contains("Rank III unlock: Fading Memories");
                var sync = SynchronizationContext.Current;
                using var dispatcher = new RaidRegressionDispatcher();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                SynchronizationContext.SetSynchronizationContext(dispatcher);
                try { dispatcher.Finish(view.AttachAsync(log, 0, identity, timeout.Token), timeout.Token); }
                finally { SynchronizationContext.SetSynchronizationContext(sync); }
                if (!combo.IsEnabled || combo.DataContext is not ReincarnationRow row) return;
                combo.SetCurrentValue(ComboBox.SelectedIndexProperty, 4);
                combo.GetBindingExpression(ComboBox.SelectedIndexProperty)?.UpdateSource();
                passed = row.Rank == 3 && row.RankLabel == "III / III" && File.Exists(store);
                readableChoices = combo.Items.Cast<string>().SequenceEqual(["Auto", "Rank 0", "Rank I", "Rank II", "Rank III"]) &&
                    Equals(combo.SelectionBoxItem, "Rank III") && combo.ItemTemplate is { } template &&
                    ReferenceEquals(combo.SelectionBoxItemTemplate, template) &&
                    template.LoadContent() is TextBlock choice &&
                    choice.ReadLocalValue(TextBlock.ForegroundProperty) is SolidColorBrush brush &&
                    brush.Color == Color.FromRgb(0x13, 0x28, 0x3A);
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Check("The WPF tab enables rank entry only for an attached character and saves the selection", passed, error?.ToString());
        Check("The closed rank picker and popup share a dark text template for every choice", readableChoices, error?.ToString());
        Check("The WPF row displays every rank total and the rank III unlock before any rank is recorded",
            allRanksVisible, error?.ToString() ?? renderedLabels);

        static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T match) yield return match;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var child in Visuals<T>(VisualTreeHelper.GetChild(root, i)))
                    yield return child;
        }
    }
}
