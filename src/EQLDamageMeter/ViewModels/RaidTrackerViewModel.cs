using System.IO;
using EQLDamageMeter.Services;

namespace EQLDamageMeter.ViewModels;

public sealed record RaidCell(string Status, string Detail, string State);
public sealed record RaidBossRow(string Name, string Extra, IReadOnlyList<RaidCell> Difficulties);

public sealed class RaidGroupRow(RaidArea area) : ObservableObject
{
    private bool _isExpanded = true;
    private string? _entryZone;
    private IReadOnlyList<RaidBossRow> _bosses = [];

    internal RaidArea Area { get; } = area;
    public string Title => $"{Area.Era}  /  {EntryZone ?? (Area.ZoneNames.Length == 0 ? "Multiple zones" : "Entry zone not logged")}  /  {Area.Name}";

    public string? EntryZone
    {
        get => _entryZone;
        internal set
        {
            if (SetProperty(ref _entryZone, value)) RaisePropertyChanged(nameof(Title));
        }
    }

    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public IReadOnlyList<RaidBossRow> Bosses { get => _bosses; internal set => SetProperty(ref _bosses, value); }
}

public sealed class RaidTrackerViewModel : ObservableObject
{
    private readonly string? _storePath;
    private readonly Func<string, long, string, string, CancellationToken, RaidLockouts> _readHistory;
    private RaidLockouts? _tracker;
    private CancellationTokenSource? _historyCancellation;
    private List<RaidLockouts.Observation>? _liveDuringReplay;
    private bool _historyUnavailable;
    private string _summary = "Attach a character log to track raid clears.";

    public RaidTrackerViewModel(string? storePath = null) : this(storePath, RaidLockouts.ReadHistory)
    {
    }

    internal RaidTrackerViewModel(string? storePath,
        Func<string, long, string, string, CancellationToken, RaidLockouts> readHistory)
    {
        _storePath = storePath;
        _readHistory = readHistory;
        Groups = RaidCatalog.Areas.Select(area => new RaidGroupRow(area)).ToArray();
        foreach (var group in Groups)
            group.PropertyChanged += OnGroupPropertyChanged;
        Refresh(DateTimeOffset.Now);
    }

    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public IReadOnlyList<RaidGroupRow> Groups { get; }
    public string ToggleAllLabel => AnyExpanded ? "Minimize all" : "Expand all";

    private bool AnyExpanded => Groups.Any(group => group.IsExpanded);

    public void ToggleAll()
    {
        var expand = !AnyExpanded;
        foreach (var group in Groups)
            group.IsExpanded = expand;
    }

    private void OnGroupPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RaidGroupRow.IsExpanded))
            RaisePropertyChanged(nameof(ToggleAllLabel));
    }

    public async Task AttachAsync(string path, long end, string character, string server, CancellationToken token)
    {
        StopAndFlush();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _historyCancellation = cancellation;
        var tracker = new RaidLockouts(character, server, _storePath);
        _tracker = tracker;
        var live = new List<RaidLockouts.Observation>();
        _liveDuringReplay = live;
        _historyUnavailable = false;
        Refresh(DateTimeOffset.Now);
        try
        {
            RaidLockouts? replay = null;
            try
            {
                replay = await Task.Run(() => _readHistory(path, end, character, server, cancellation.Token),
                    cancellation.Token);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            if (cancellation.IsCancellationRequested || !ReferenceEquals(_tracker, tracker)) return;
            _historyUnavailable = replay is null;
            if (replay is not null) tracker.MergeReplay(replay);
            // The UI can consume other live features during replay. Apply only the
            // small stream of raid events, in order, over the restored boundary state.
            DrainLiveObservations(tracker);
            Flush();
            Refresh(DateTimeOffset.Now);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_historyCancellation, cancellation)) _historyCancellation = null;
            if (ReferenceEquals(_liveDuringReplay, live))
            {
                _historyUnavailable = true;
                DrainLiveObservations(tracker);
                tracker.Flush();
                Refresh(DateTimeOffset.Now);
            }
        }
    }

    public void Observe(DateTime at, string message, GroupStateTracker? group = null)
    {
        if (_tracker is not { } tracker || tracker.CaptureObservation(at, message, group) is not { } observation)
            return;
        if (_liveDuringReplay is { } live)
        {
            live.Add(observation);
            return;
        }
        if (tracker.Observe(observation))
        {
            Flush();
            Refresh(DateTimeOffset.Now);
        }
        else if (ZoneLogMessage.IsEntrance(message))
            UpdateEntryZones();
    }

    public void Flush() => _tracker?.Flush();

    public void StopAndFlush()
    {
        _historyCancellation?.Cancel();
        if (_tracker is not { } tracker) return;
        DrainLiveObservations(tracker);
        tracker.Flush();
    }

    private void DrainLiveObservations(RaidLockouts tracker)
    {
        if (_liveDuringReplay is not { } live) return;
        _liveDuringReplay = null;
        foreach (var observation in live) tracker.Observe(observation);
    }

    public void Refresh(DateTimeOffset now)
    {
        var (start, reset) = RaidLockouts.GetLootWeek(now);
        var kills = (_tracker?.Kills ?? []).Where(kill => ToOffset(kill.At) <= now)
            .ToLookup(kill => kill.Name, StringComparer.OrdinalIgnoreCase);
        var weeklyClears = kills.SelectMany(group => group)
            .Where(kill => kill.ConfirmedInstance && ToOffset(kill.At) >= start &&
                           RaidCatalog.TryFindBoss(kill.Name, out var target) && target.Boss.WeeklyLoot)
            .Select(kill => (kill.Name, kill.Difficulty)).Distinct().Count();
        if (_tracker is not null)
            Summary = $"Weekly bonus-loot reset: {LocalTime(reset)} (Tuesday 8 AM Pacific)  •  " +
                      $"{TimeLeft(reset - now)} left  •  {weeklyClears} boss/difficulty clears this week" +
                      (_liveDuringReplay is not null ? "  •  Reading raid history…" :
                          _historyUnavailable ? "  •  Raid history unavailable; monitoring new clears" : "");

        UpdateEntryZones();
        foreach (var group in Groups)
        {
            group.Bosses = group.Area.Bosses.Select(boss =>
            {
                var lastUnknown = kills[boss.Name].Where(kill => !kill.Difficulty.HasValue)
                    .OrderByDescending(kill => kill.At).FirstOrDefault();
                var extra = lastUnknown is { } unknown
                    ? $"Unverified, unknown tier: {LocalTime(ToOffset(unknown.At))}"
                    : boss.WeeklyLoot ? "" : "Clear history only";
                return new RaidBossRow(boss.Name, extra, Enumerable.Range(0, 5)
                    .Select(difficulty => Cell(boss, kills[boss.Name], difficulty, now, start, reset)).ToArray());
            }).ToArray();
        }
    }

    private void UpdateEntryZones()
    {
        foreach (var group in Groups)
            group.EntryZone = _tracker?.GetLastEntryZone(group.Area);
    }

    private static RaidCell Cell(RaidBoss boss, IEnumerable<RaidKill> kills, int difficulty,
        DateTimeOffset now, DateTimeOffset weekStart, DateTimeOffset reset)
    {
        var tierKills = kills.Where(kill => kill.Difficulty == difficulty)
            .OrderByDescending(kill => kill.At).ToArray();
        if (tierKills.FirstOrDefault() is not { } last)
            return new("No clear logged", "", "Unknown");
        var clear = $"{(last.ConfirmedInstance ? "Clear" : "Unverified clear")}: {LocalTime(ToOffset(last.At))}" +
                    (last.Mode is { Length: > 0 } ? $" · {last.Mode}" : "");
        var confirmed = tierKills.FirstOrDefault(kill => kill.ConfirmedInstance);
        if (!boss.WeeklyLoot || confirmed is null)
            return new(clear, "No verified loot timer", "Recorded");

        var lastInstance = ToOffset(confirmed.At);
        var replay = lastInstance + RaidLockouts.EstimatedReplayDelay;
        var weekly = lastInstance >= weekStart ? $"Full loot: {LocalTime(reset)}" : "Weekly reset passed";
        var timerSource = last.ConfirmedInstance ? "" : $"Timer clear: {LocalTime(lastInstance)}\n";
        return replay > now
            ? new(clear, $"{timerSource}Loot replay ~{LocalTime(replay)} ({TimeLeft(replay - now)})\n{weekly}", "Locked")
            : new(clear, timerSource + (lastInstance >= weekStart ? $"Loot replay window open (est.)\n{weekly}" : weekly),
                lastInstance >= weekStart ? "Limited" : "Ready");
    }

    // EQ log timestamps are local wall-clock timestamps, not Pacific or UTC.
    private static DateTimeOffset ToOffset(DateTime time) => new(time);
    private static string LocalTime(DateTimeOffset time) => time.ToLocalTime().ToString("MMM d, h:mm tt");
    private static string TimeLeft(TimeSpan remaining) =>
        remaining.TotalDays >= 1 ? $"{(int)remaining.TotalDays}d {remaining.Hours}h" :
        remaining.TotalHours >= 1 ? $"{(int)remaining.TotalHours}h {remaining.Minutes}m" :
        $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))}m";
}
