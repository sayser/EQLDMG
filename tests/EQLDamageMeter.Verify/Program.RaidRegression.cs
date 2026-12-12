using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using EQLDamageMeter.Controls;
using EQLDamageMeter.Services;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunRaidRegressionTests()
    {
        using var root = new RaidRegressionDirectory();
        var at = new DateTime(2026, 12, 10, 20, 0, 0);
        const string sebilis = "You have entered The Ruins of Sebilis - Solo 2 (Adaptive).";
        const string trakanon = "Trakanon has been slain by sebilite juggernaut!";
        const string vox = "Lady Vox has been slain by a priest of Nagafen!";
        const string boltran = "You begin casting Boltran's Agacerie.";
        const string juggernautCharmed = "sebilite juggernaut has been charmed.";
        const string boltranWornOff = "Your Boltran's Agacerie spell has worn off of sebilite juggernaut.";

        var bufferedPath = root.File("buffered-clears.json");
        using (var finishHistory = new ManualResetEventSlim())
        {
            var tracker = new RaidTrackerViewModel(bufferedPath, (path, _, character, server, token) =>
            {
                if (path == "pending") finishHistory.Wait();
                token.ThrowIfCancellationRequested();
                return new RaidLockouts(character, server, inMemory: true);
            });
            var oldHistory = tracker.AttachAsync("pending", 0, "Sayser", "Halas", default);
            tracker.Observe(at, sebilis);
            tracker.Observe(at.AddSeconds(1), "You have slain Trakanon!");
            var newHistory = tracker.AttachAsync("pending", 0, "Other", "Halas", default);
            tracker.Observe(at.AddSeconds(2), "You have slain Lady Vox!");
            tracker.StopAndFlush();
            finishHistory.Set();
            Task.WhenAll(oldHistory, newHistory).GetAwaiter().GetResult();
            Check("Switching logs drains buffered raids to the old character with any observed difficulty",
                new RaidLockouts("Sayser", "Halas", bufferedPath).Kills.SingleOrDefault() is
                    { Name: "Trakanon", Difficulty: 2, ConfirmedInstance: true });
            Check("Shutdown during replay saves observed clears without inventing their tier",
                new RaidLockouts("Other", "Halas", bufferedPath).Kills.SingleOrDefault() is
                    { Name: "Lady Vox", Difficulty: null, ConfirmedInstance: false });
        }

        var group = new GroupStateTracker("Sayser");
        var live = new RaidLockouts("Sayser", "Halas", inMemory: true);
        live.Observe(at, sebilis, group);
        Check("A hostile NPC with the charm target's name cannot claim the clear",
            !live.Observe(at, trakanon, group));
        group.Process(boltran, at);
        group.Process(juggernautCharmed, at.AddSeconds(3));
        group.Process("sebilite juggernaut has been slain by Sayser!", at.AddSeconds(4));
        Check("An unrelated same-name death does not clear active local charm",
            live.Observe(at.AddSeconds(5), trakanon, group) &&
            live.Kills.Single() is { Name: "Trakanon", Difficulty: 2, ConfirmedInstance: true });
        group.Process(boltranWornOff, at.AddSeconds(6));
        group.KnownMembers.Add("sebilite juggernaut"); // Healing can misclassify an NPC as a member.
        Check("A former pet cannot claim a later clear after charm wears off",
            !live.Observe(at.AddSeconds(7), trakanon, group));
        Check("An explicit group pet name needs active group ownership",
            !live.Observe(at.AddSeconds(8), "Trakanon has been slain by Alice’s pet!", group));
        group.Process("Alice tells the group, 'hello'", at.AddSeconds(8));
        Check("An explicit group pet name supports the curly apostrophe",
            live.Observe(at.AddSeconds(9), "Trakanon has been slain by Alice’s pet!", group));

        var historyPath = root.File("raid-history.txt");
        string[] history =
        [
            sebilis, trakanon, boltran, juggernautCharmed, trakanon, boltranWornOff, trakanon,
            "You have entered The Permafrost Caverns - Solo.",
            "You begin casting Allure.", "a priest of Nagafen has been charmed.", vox,
            "Your Allure spell has worn off of a priest of Nagafen.", vox,
            "Alice tells the group, 'hello'", "Alice healed Sayser for 42 hit points by Healing.",
            "Bob healed Sayser for 42 hit points by Healing.",
            "Alice healed Bob for 42 hit points by Healing.", // Group heal confirms Bob.
            "Bob begins casting Allure.", "a priest of Nagafen has been charmed.", vox,
            "A priest of Nagafen hits YOU for 10 points of damage.", vox,
            "Bob begins casting Allure.", "a priest of Nagafen has been charmed.",
            "Bob has left the group.", vox
        ];
        File.WriteAllText(historyPath, string.Concat(history.Select((message, index) =>
            RaidLogLine(at.AddSeconds(index is 15 or 16 ? 14 : index), message))));
        var replay = RaidLockouts.ReadHistory(historyPath, new FileInfo(historyPath).Length, "Sayser", "Halas", default);
        Check("History credits both real charm-killer names without crediting hostile copies",
            replay.Kills.OrderBy(kill => kill.At).Select(kill => (kill.Name, kill.Difficulty, kill.ConfirmedInstance, kill.At))
                .SequenceEqual(new (string, int?, bool, DateTime)[]
                {
                    ("Trakanon", 2, true, at.AddSeconds(4)),
                    ("Lady Vox", 0, true, at.AddSeconds(10)),
                    ("Lady Vox", 0, true, at.AddSeconds(19))
                }));

        string[] areaNotices =
        [
            "You have entered The Ruins of Old Paineel - Solo 1 (Awakened).",
            "You have entered an area where levitation effects do not function.",
            "You have entered an area where Bind Affinity is allowed.",
            "You have slain Master Yael!",
            "You have entered The Permafrost Caverns - Group 1 (Awakened).",
            "Alice tells the group, 'hello'", "Alice begins casting Allure.",
            "a priest of Nagafen has been charmed.", "You have been removed from the group.", vox
        ];
        var noticesPath = root.File("raid-notices.txt");
        File.WriteAllText(noticesPath, string.Concat(areaNotices.Select((message, index) =>
            RaidLogLine(at.AddSeconds(index), message))));
        var notices = RaidLockouts.ReadHistory(noticesPath, new FileInfo(noticesPath).Length, "Sayser", "Halas", default);
        Check("Area notices preserve verified raid tier and a removed group member's pet cannot credit a clear",
            notices.Kills.Single() is { Name: "Master Yael", Difficulty: 1, ConfirmedInstance: true });

        var expedition = new RaidLockouts("Sayser", "Halas", inMemory: true);
        expedition.Observe(at, "Karnor's Castle is now available to you.");
        expedition.Observe(at.AddSeconds(1), "LOADING, PLEASE WAIT...");
        expedition.Observe(at.AddSeconds(16), "You have entered Karnor's Castle 4 (Refined).");
        expedition.Observe(at.AddHours(1), "LOADING, PLEASE WAIT...");
        expedition.Observe(at.AddHours(1), "You have entered Karnor's Castle.");
        expedition.Observe(at.AddHours(1), "Sayser has been removed from The Plane of Sky.");
        expedition.Observe(at.AddHours(1), "Sayser has been removed from Karnor's Castle - Solo.");
        var reentry = at.AddHours(1).AddMinutes(17);
        expedition.Observe(reentry, "LOADING, PLEASE WAIT...");
        expedition.Observe(reentry, "You have entered Karnor's Castle 4 (Refined).");
        Check("Mode-less reentry keeps expedition confirmation through unrelated removals",
            expedition.Observe(reentry, "You have slain Watch Captain Troveg!") &&
            expedition.Kills.Single() is { Difficulty: 4, Mode: null, ConfirmedInstance: true });
        expedition.Observe(reentry, "You have entered Karnor's Castle 2 (Adaptive).");
        Check("Mode-less reentry cannot borrow confirmation from a different tier",
            expedition.Observe(reentry.AddSeconds(1), "You have slain Drusella Sathir!") &&
            expedition.Kills.Single(kill => kill.Name == "Drusella Sathir") is { Difficulty: 2, ConfirmedInstance: false });
        expedition.Observe(reentry, "Sayser has been removed from Karnor's Castle.");
        expedition.Observe(reentry, "You have entered Karnor's Castle 4 (Refined).");
        Check("Named expedition removal revokes future mode-less confirmation",
            expedition.Observe(reentry.AddSeconds(2), "You have slain Drusella Sathir!") &&
            expedition.Kills.Single(kill => kill.At == reentry.AddSeconds(2)) is { Difficulty: 4, ConfirmedInstance: false });
        expedition.Observe(reentry, "Karnor's Castle is now available to you.");
        expedition.Observe(reentry.AddMinutes(4), "You have entered Karnor's Castle 4 (Refined).");
        Check("A stale availability notice alone does not confirm a new numbered entry",
            expedition.Observe(reentry.AddMinutes(4), "You have slain Watch Captain Troveg!") &&
            expedition.Kills.Single(kill => kill.At == reentry.AddMinutes(4)) is { Difficulty: 4, ConfirmedInstance: false });

        var sharedStore = root.File("shared.json");
        var first = new RaidLockouts("Sayser", "Halas", sharedStore);
        var second = new RaidLockouts("Alice", "Halas", sharedStore);
        var duplicate = new RaidLockouts("sayser", "halas", sharedStore);
        first.Observe(at, sebilis);
        first.Observe(at, "You have slain Trakanon!");
        second.Observe(at, "You have slain Lady Vox!");
        duplicate.Observe(at, "You have slain Trakanon!");
        duplicate.Observe(at.AddSeconds(1), "You have slain Trakanon!");
        first.Flush();
        Task.WaitAll(Task.Run(second.Flush), Task.Run(duplicate.Flush));
        var persisted = new RaidLockouts("Sayser", "Halas", sharedStore).Kills.OrderBy(kill => kill.At).ToArray();
        Check("Stale concurrent instances preserve both characters and the strongest duplicate",
            persisted is [{ Difficulty: 2, ConfirmedInstance: true }, { Difficulty: null, ConfirmedInstance: false }] &&
            new RaidLockouts("Alice", "Halas", sharedStore).Kills.Single().Name == "Lady Vox");

        VerifyRaidMonitorHandoffAsync(root.File("split-entry.txt"), root.File("split-entry.json"), at, sebilis,
            "You have slain Trakanon!", splitClear: false).GetAwaiter().GetResult();
        VerifyRaidMonitorHandoffAsync(root.File("split-kill.txt"), root.File("split-kill.json"), at, sebilis,
            "You have slain Trakanon!", splitClear: true).GetAwaiter().GetResult();
        VerifyRotatedLogAsync(root.File("rotation.txt"), at, leavePathMissing: false, partial: false)
            .GetAwaiter().GetResult();
        VerifyRotatedLogAsync(root.File("rotation-partial.txt"), at, leavePathMissing: true, partial: true)
            .GetAwaiter().GetResult();
        VerifyRaidTimerSourceAsync(root.File("timer.txt"), root.File("timer.json")).GetAwaiter().GetResult();
        VerifyRaidEntryZonesAsync(root.File("entry-zones.txt"), root.File("entry-zones.json"), at)
            .GetAwaiter().GetResult();
        VerifyRaidExpander();
    }

    private static async Task VerifyRaidEntryZonesAsync(string log, string store, DateTime at)
    {
        string[] entries =
        [
            "You have entered The Dreadlands.", "LOADING, PLEASE WAIT...",
            "You have entered Karnor's Castle.", "LOADING, PLEASE WAIT...",
            "You have entered Karnor's Castle - Solo 4 (Refined).",
            "You have entered an area where levitation effects do not function.",
            "You have entered Trakanon's Teeth.", "You have entered The Ruins of Sebilis.",
            "You have entered The Ruins of Sebilis - Solo 2 (Adaptive).",
            "Welcome to EverQuest Legends!", "You have entered The Plane of Hate - Solo."
        ];
        File.WriteAllText(log, string.Concat(entries.Select((message, index) =>
            RaidLogLine(at.AddSeconds(index), message))));
        var view = new RaidTrackerViewModel(store);
        await view.AttachAsync(log, new FileInfo(log).Length, "Sayser", "Halas", default);
        var karnors = view.Groups.Single(group => group.Bosses.Any(boss => boss.Name == "Drusella Sathir"));
        var sebilis = view.Groups.Single(group => group.Bosses.Any(boss => boss.Name == "Trakanon"));
        var hate = view.Groups.Single(group => group.Bosses.Any(boss => boss.Name == "Innoruuk"));
        Check("Raid headers show era, distinct prior zone and dungeon from historical logs",
            karnors.Title == "Kunark  /  The Dreadlands  /  Karnor’s Castle" &&
            sebilis.Title == "Kunark  /  Trakanon's Teeth  /  The Ruins of Sebilis");
        Check("Login alone does not connect the new dungeon to the prior session's last zone",
            hate.EntryZone is null && hate.Title.Contains("Entry zone not logged", StringComparison.Ordinal));
        karnors.IsExpanded = false;
        view.Observe(at.AddMinutes(1), "You have entered Tomar's Terrorfields.");
        view.Observe(at.AddMinutes(2), "You have entered Karnor's Castle - Solo 3 (Fused).");
        Check("A distinct live entry updates the header without expanding the dungeon",
            karnors.EntryZone == "Tomar's Terrorfields" && !karnors.IsExpanded);
        view.Observe(at.AddMinutes(3), "You have slain Drusella Sathir!");
        view.Refresh(new DateTimeOffset(at.AddHours(1)));
        Check("Boss kills and timer refreshes keep the same collapsed row and update its contents",
            view.Groups.Contains(karnors) && !karnors.IsExpanded && sebilis.IsExpanded &&
            karnors.Bosses.Single(boss => boss.Name == "Drusella Sathir").Difficulties[3].State == "Locked");
    }

    private static void VerifyRaidExpander()
    {
        bool toggled = false;
        bool toggledAll = false;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var view = new RaidTrackerViewModel();
                var panel = new RaidTrackerPanel { DataContext = view };
                panel.Measure(new Size(1400, 900));
                panel.Arrange(new Rect(0, 0, 1400, 900));
                panel.UpdateLayout();
                var expander = FindExpander(panel);
                if (expander?.Template.FindName("HeaderSite", expander) is not ToggleButton header ||
                    expander.Template.FindName("BossRows", expander) is not ContentPresenter rows ||
                    expander.DataContext is not RaidGroupRow group) return;
                var visible = rows.Visibility == Visibility.Visible;
                header.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                var collapsed = !group.IsExpanded && rows.Visibility == Visibility.Collapsed;
                header.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                toggled = visible && collapsed && group.IsExpanded && rows.Visibility == Visibility.Visible;

                if (panel.FindName("ToggleAllButton") is not Button button) return;
                var initialLabel = Equals(button.Content, "Minimize all");
                header.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                var mixedLabel = Equals(button.Content, "Minimize all") && view.Groups.Any(row => row.IsExpanded);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var allClosed = Equals(button.Content, "Expand all") && view.Groups.All(row => !row.IsExpanded) &&
                                rows.Visibility == Visibility.Collapsed;
                view.Refresh(DateTimeOffset.Now);
                var stayedClosed = Equals(button.Content, "Expand all") && view.Groups.All(row => !row.IsExpanded);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var allOpen = Equals(button.Content, "Minimize all") && view.Groups.All(row => row.IsExpanded) &&
                              rows.Visibility == Visibility.Visible;
                foreach (var row in view.Groups) row.IsExpanded = false;
                var manualCollapse = Equals(button.Content, "Expand all");
                header.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                toggledAll = initialLabel && mixedLabel && allClosed && stayedClosed && allOpen && manualCollapse &&
                             Equals(button.Content, "Minimize all");
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Check("WPF dungeon header collapses and expands its boss rows", toggled, error?.Message);
        Check("WPF raid toggle updates every dungeon and follows individual changes and refreshes", toggledAll,
            error?.Message);

        static Expander? FindExpander(DependencyObject root)
        {
            if (root is Expander expander) return expander;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindExpander(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
            return null;
        }
    }

    private static async Task VerifyRaidMonitorHandoffAsync(string log, string store, DateTime at,
        string zone, string kill, bool splitClear)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var prefix = splitClear ? RaidLogLine(at, zone) : "";
        var split = RaidLogLine(at.AddSeconds(1), splitClear ? kill : zone);
        var last = RaidLogLine(at.AddSeconds(2), splitClear ? "You have gained experience!" : kill);
        // Split CR/LF: the message looks complete, but replay must wait for the real newline.
        File.WriteAllText(log, prefix + split[..^1]);
        var start = await LogFileMonitor.CaptureLiveStartAsync(log, timeout.Token);
        Check($"Split {(splitClear ? "clear" : "entry")} is owned by the monitor",
            start.StartsWithPartialLine && start.ResumePosition == prefix.Length && !start.DiscardInitialPartialLine);

        var received = new TaskCompletionSource<(string Line, bool ContextOnly)[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lines = new List<(string Line, bool ContextOnly)>();
        await using var monitor = new LogFileMonitor(log, start, (line, contextOnly, _) =>
        {
            lines.Add((line, contextOnly));
            if (lines.Count == 2) received.TrySetResult(lines.ToArray());
            return Task.CompletedTask;
        });
        monitor.Start();
        File.AppendAllText(log, split[^1..] + last);
        var observed = await received.Task.WaitAsync(timeout.Token);
        Check($"Only the split {(splitClear ? "clear" : "entry")} is marked non-live",
            observed.SequenceEqual(new[] { (split.TrimEnd('\r', '\n'), true), (last.TrimEnd('\r', '\n'), false) }));
        var view = new RaidTrackerViewModel(store);
        var parser = new LogLineParser("Sayser");
        // Model the UI dispatch order: live events can arrive before the history
        // continuation runs, even if the bounded scan is already done on its worker.
        using var dispatcher = new RaidRegressionDispatcher();
        var previousDispatcher = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(dispatcher);
        try
        {
            var attach = view.AttachAsync(log, start.ResumePosition, "Sayser", "Halas", timeout.Token);
            foreach (var (line, _) in observed)
                if (parser.TryParseEnvelope(line, out var timestamp, out var message))
                    view.Observe(timestamp, message);
            dispatcher.Finish(attach, timeout.Token);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousDispatcher); }
        var kills = new RaidLockouts("Sayser", "Halas", store).Kills.ToArray();
        Check($"Split {(splitClear ? "clear" : "entry")} leads to exactly one verified clear",
            kills is [{ Name: "Trakanon", Difficulty: 2, ConfirmedInstance: true }] &&
            kills[0].At == at.AddSeconds(splitClear ? 1 : 2));
    }

    private static async Task VerifyRotatedLogAsync(string log, DateTime at, bool leavePathMissing, bool partial)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var historical = RaidLogLine(at, "You begin casting Fire.");
        var split = RaidLogLine(at.AddSeconds(1), "You have entered Old Sebilis.");
        var first = RaidLogLine(at.AddSeconds(2), "You have slain Trakanon!");
        var second = RaidLogLine(at.AddSeconds(3), "You have gained experience!");
        File.WriteAllText(log, historical);
        File.WriteAllText(log + ".new", historical + historical + (partial ? split[..^1] : ""));
        // A replaced log may have the same timestamp and be longer than the old one.
        File.SetCreationTimeUtc(log + ".new", File.GetCreationTimeUtc(log));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var missing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reopened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource<(string Line, bool ContextOnly)[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new List<(string, bool)>();
        await using var monitor = new LogFileMonitor(log, await LogFileMonitor.CaptureLiveStartAsync(log, timeout.Token),
            (line, contextOnly, _) =>
            {
                observed.Add((line, contextOnly));
                if (line == second.TrimEnd('\r', '\n')) received.TrySetResult(observed.ToArray());
                return Task.CompletedTask;
            }, healthy =>
            {
                if (!healthy) missing.TrySetResult();
                else if (!ready.TrySetResult()) reopened.TrySetResult();
                return Task.CompletedTask;
            });
        monitor.Start();
        await ready.Task.WaitAsync(timeout.Token);
        File.Move(log, log + ".old");
        if (leavePathMissing) await missing.Task.WaitAsync(timeout.Token);
        File.Move(log + ".new", log);
        await reopened.Task.WaitAsync(timeout.Token);
        File.AppendAllText(log, (partial ? split[^1..] : "") + first + second);
        var actual = await received.Task.WaitAsync(timeout.Token);
        var expected = new List<(string, bool)>();
        if (partial) expected.Add((split.TrimEnd('\r', '\n'), true));
        expected.Add((first.TrimEnd('\r', '\n'), false));
        expected.Add((second.TrimEnd('\r', '\n'), false));
        Check(partial ? "Log replacement after a missing file recovers a partial line as context only"
                      : "A newline-terminated replacement with the same creation time keeps the first live line",
            actual.SequenceEqual(expected), string.Join(" / ", actual));
    }

    private static async Task VerifyRaidTimerSourceAsync(string log, string store)
    {
        var reset = new DateTimeOffset(2026, 12, 15, 16, 0, 0, TimeSpan.Zero);
        var verified = reset.AddHours(-20).LocalDateTime;
        var unverified = reset.AddHours(1).LocalDateTime;
        File.WriteAllText(log, RaidLogLine(verified, "You have entered The Plane of Hate - Solo 4 (Refined).") +
            RaidLogLine(verified, "You have slain Innoruuk!") +
            RaidLogLine(unverified, "You have entered The Plane of Hate 4 (Refined).") +
            RaidLogLine(unverified, "You have slain Innoruuk!"));
        var view = new RaidTrackerViewModel(store);
        await view.AttachAsync(log, new FileInfo(log).Length, "Sayser", "Halas", default);
        view.Refresh(reset.AddHours(2));
        var cell = view.Groups.SelectMany(group => group.Bosses).Single(boss => boss.Name == "Innoruuk").Difficulties[4];
        Check("The latest unverified clear is explicitly distinct from the timer source",
            cell.Status.StartsWith("Unverified clear:", StringComparison.Ordinal) &&
            cell.Detail.StartsWith("Timer clear:", StringComparison.Ordinal) &&
            cell.Detail.Contains("Weekly reset passed", StringComparison.Ordinal) &&
            view.Summary.Contains("0 boss/difficulty clears", StringComparison.Ordinal));
    }

    private static string RaidLogLine(DateTime at, string message) =>
        $"[{at.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {message}\r\n";

    private sealed class RaidRegressionDirectory : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("eqdm-raid-regression-");
        public string File(string name) => Path.Combine(_root.FullName, name);
        public void Dispose() => _root.Delete(recursive: true);
    }

    private sealed class RaidRegressionDispatcher : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _calls = [];
        public override void Post(SendOrPostCallback callback, object? state) => _calls.Add((callback, state));

        public void Finish(Task task, CancellationToken token)
        {
            while (!task.IsCompleted)
            {
                var (callback, state) = _calls.Take(token);
                callback(state);
            }
            task.GetAwaiter().GetResult();
        }

        public void Dispose() => _calls.Dispose();
    }
}
