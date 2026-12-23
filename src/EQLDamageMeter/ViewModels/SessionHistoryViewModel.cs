using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using EQLDamageMeter.Models;
using EQLDamageMeter.Services;

namespace EQLDamageMeter.ViewModels;

public sealed class SessionHistoryViewModel : ObservableObject
{
    private SessionEntryViewModel? _selectedSession;
    private SessionMobLootRowViewModel? _selectedMob;
    private bool _suppressSelectionSideEffects;

    public SessionHistoryViewModel() =>
        WeakEventManager<QuestItemIndex, EventArgs>.AddHandler(QuestItemIndex.Default,
            nameof(QuestItemIndex.Changed), OnQuestItemIndexChanged);

    public ObservableCollection<SessionEntryViewModel> Sessions { get; } = [];
    public event Action? SelectionChanged;

    public SessionEntryViewModel? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (!SetProperty(ref _selectedSession, value)) return;
            if (!_suppressSelectionSideEffects)
                ClearSelectedMob();
            if (_suppressSelectionSideEffects) return;
            SelectionChanged?.Invoke();
        }
    }

    public SessionMobLootRowViewModel? SelectedMob
    {
        get => _selectedMob;
        set
        {
            var previous = _selectedMob;
            if (ReferenceEquals(previous, value)) return;
            var sameMobName = previous is not null && value is not null &&
                              previous.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase);
            if (!SetProperty(ref _selectedMob, value)) return;
            // Live session upserts recreate mob rows; only cancel/reload wiki when the mob changes.
            if (!sameMobName)
                previous?.CancelWikiLoot();
            if (previous is not null) previous.IsSelected = false;
            if (_selectedMob is not null) _selectedMob.IsSelected = true;
            RaisePropertyChanged(nameof(ShowMobDetails));
            RaisePropertyChanged(nameof(ShowSessionDetails));
            RaisePropertyChanged(nameof(MobDetailsVisibility));
            RaisePropertyChanged(nameof(SessionDetailsVisibility));
            if (!sameMobName)
                _selectedMob?.EnsureWikiLootLoaded();
            else if (previous is not null && _selectedMob is not null)
                _selectedMob.AdoptWikiLootFrom(previous);
        }
    }

    public bool ShowMobDetails => SelectedMob is not null;
    public bool ShowSessionDetails => SelectedMob is null;
    public Visibility MobDetailsVisibility => ShowMobDetails ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SessionDetailsVisibility => ShowSessionDetails ? Visibility.Visible : Visibility.Collapsed;

    public void SelectMob(SessionEntryViewModel session, SessionMobLootRowViewModel mob)
    {
        if (!ReferenceEquals(SelectedSession, session))
            SelectedSession = session;
        SelectedMob = mob;
    }

    public void ClearSelectedMob() => SelectedMob = null;

    private void OnQuestItemIndexChanged(object? sender, EventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            SelectedMob?.RefreshQuestLabels();
        else
            dispatcher.BeginInvoke(() => SelectedMob?.RefreshQuestLabels());
    }

    public void LoadHistory(IEnumerable<SessionRecord> records, SessionRecord? current)
    {
        var selectedId = SelectedSession?.Id;
        var selectedMobName = SelectedMob?.Name;
        var expandedIds = Sessions.Where(item => item.IsExpanded).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        _suppressSelectionSideEffects = true;
        try
        {
            Sessions.Clear();
            if (current is not null)
            {
                var live = SessionEntryViewModel.FromRecord(current, isLive: true);
                live.IsExpanded = expandedIds.Contains(live.Id);
                Sessions.Add(live);
            }

            foreach (var record in records
                         .Where(item => current is null ||
                                        !string.Equals(item.Id, current.Id, StringComparison.Ordinal))
                         .OrderByDescending(item => item.StartedAt))
            {
                var entry = SessionEntryViewModel.FromRecord(record, isLive: false);
                entry.IsExpanded = expandedIds.Contains(entry.Id);
                Sessions.Add(entry);
            }

            SelectedSession = Sessions.FirstOrDefault(item => item.Id == selectedId)
                              ?? Sessions.FirstOrDefault(item => item.IsLive)
                              ?? Sessions.FirstOrDefault();
            RestoreSelectedMob(selectedMobName);
        }
        finally
        {
            _suppressSelectionSideEffects = false;
            SelectionChanged?.Invoke();
        }
    }

    public void UpsertCurrent(SessionRecord current)
    {
        var selectedMobName = SelectedMob?.Name;
        var existing = Sessions.FirstOrDefault(item => item.IsLive);
        if (existing is null)
        {
            existing = SessionEntryViewModel.FromRecord(current, isLive: true);
            Sessions.Insert(0, existing);
            SelectedSession ??= existing;
            RestoreSelectedMob(selectedMobName);
            SelectionChanged?.Invoke();
            return;
        }

        var structural = existing.Apply(current, isLive: true);
        if (SelectedSession is null || SelectedSession.IsLive)
            SelectedSession = existing;
        RestoreSelectedMob(selectedMobName);
        // Duration ticks every ~400ms; only reload wiki/loot side panels when data changed.
        if (structural) SelectionChanged?.Invoke();
    }

    public void UpdateCurrentDuration(SessionRecord current)
    {
        var existing = Sessions.FirstOrDefault(item => item.IsLive);
        existing?.UpdateDurationOnly(current);
    }

    private void RestoreSelectedMob(string? mobName)
    {
        if (SelectedSession is null || string.IsNullOrWhiteSpace(mobName))
        {
            SelectedMob = null;
            return;
        }

        var match = SelectedSession.Mobs.FirstOrDefault(item =>
            item.Name.Equals(mobName, StringComparison.OrdinalIgnoreCase));
        if (ReferenceEquals(SelectedMob, match)) return;
        SelectedMob = match;
    }
}

public sealed class SessionEntryViewModel : ObservableObject
{
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private string _characterText = string.Empty;
    private string _levelXpText = "0.0%";
    private string _levelXpRateText = "—/hr";
    private string _levelsText = "0";
    private string _aaPointsText = "0";
    private string _aaPointsRateText = "—/hr";
    private string _motesText = "0";
    private string _motesRateText = "—/hr";
    private string _fragmentsText = "0";
    private string _fragmentsRateText = "—/hr";
    private string _moneyText = "0c";
    private string _deathsText = "0";
    private string _durationText = "—";
    private bool _isLive;
    private bool _isExpanded;
    private IReadOnlyList<PotentialCountRow> _potentialRows = [];
    private SessionLootData _loot = new();

    public string Id { get; private set; } = string.Empty;
    public SessionLootData Loot => _loot;
    public ObservableCollection<SessionMobLootRowViewModel> Mobs { get; } = [];

    public bool IsLive
    {
        get => _isLive;
        private set => SetProperty(ref _isLive, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value)) return;
            RaisePropertyChanged(nameof(ExpandGlyph));
            RaisePropertyChanged(nameof(LootExpandVisibility));
        }
    }

    public string ExpandGlyph => IsExpanded ? "▼" : "▶";
    public Visibility LootExpandVisibility => IsExpanded ? Visibility.Visible : Visibility.Collapsed;

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    public string CharacterText
    {
        get => _characterText;
        private set => SetProperty(ref _characterText, value);
    }

    public string LevelXpText
    {
        get => _levelXpText;
        private set => SetProperty(ref _levelXpText, value);
    }

    public string LevelXpRateText
    {
        get => _levelXpRateText;
        private set => SetProperty(ref _levelXpRateText, value);
    }

    public string LevelsText
    {
        get => _levelsText;
        private set => SetProperty(ref _levelsText, value);
    }

    public string AaPointsText
    {
        get => _aaPointsText;
        private set => SetProperty(ref _aaPointsText, value);
    }

    public string AaPointsRateText
    {
        get => _aaPointsRateText;
        private set => SetProperty(ref _aaPointsRateText, value);
    }

    public string MotesText
    {
        get => _motesText;
        private set => SetProperty(ref _motesText, value);
    }

    public string MotesRateText
    {
        get => _motesRateText;
        private set => SetProperty(ref _motesRateText, value);
    }

    public string FragmentsText
    {
        get => _fragmentsText;
        private set => SetProperty(ref _fragmentsText, value);
    }

    public string FragmentsRateText
    {
        get => _fragmentsRateText;
        private set => SetProperty(ref _fragmentsRateText, value);
    }

    public string MoneyText
    {
        get => _moneyText;
        private set => SetProperty(ref _moneyText, value);
    }

    public string DeathsText
    {
        get => _deathsText;
        private set => SetProperty(ref _deathsText, value);
    }

    public string DurationText
    {
        get => _durationText;
        private set => SetProperty(ref _durationText, value);
    }

    public IReadOnlyList<PotentialCountRow> PotentialRows
    {
        get => _potentialRows;
        private set => SetProperty(ref _potentialRows, value);
    }

    public static SessionEntryViewModel FromRecord(SessionRecord record, bool isLive)
    {
        var entry = new SessionEntryViewModel();
        entry.Apply(record, isLive);
        return entry;
    }

    /// <returns>True when non-duration session fields or loot/mobs changed.</returns>
    public bool Apply(SessionRecord record, bool isLive)
    {
        Id = record.Id;
        var structural = false;
        structural |= IsLive != isLive;
        IsLive = isLive;

        var title = isLive
            ? "Current session"
            : SessionLogBackfill.IsBackfillId(record.Id)
                ? "Last 3h from log"
                : FormatTitle(record.StartedAt);
        structural |= !string.Equals(Title, title, StringComparison.Ordinal);
        Title = title;

        var characterText = string.IsNullOrWhiteSpace(record.Character)
            ? "—"
            : $"{record.Character} · {record.Server}";
        structural |= !string.Equals(CharacterText, characterText, StringComparison.Ordinal);
        CharacterText = characterText;

        var levelXpText = $"{record.LevelXpPercent.ToString("0.0", CultureInfo.CurrentCulture)}%";
        structural |= !string.Equals(LevelXpText, levelXpText, StringComparison.Ordinal);
        LevelXpText = levelXpText;

        var levelsText = record.StartLevel is { } start && record.EndLevel is { } end
            ? $"+{record.LevelsGained}  ({start} → {end})"
            : $"+{record.LevelsGained}";
        structural |= !string.Equals(LevelsText, levelsText, StringComparison.Ordinal);
        LevelsText = levelsText;

        var aaPointsText = $"+{record.AaPointsGained}";
        structural |= !string.Equals(AaPointsText, aaPointsText, StringComparison.Ordinal);
        AaPointsText = aaPointsText;

        var motesText = record.MotesLooted.ToString(CultureInfo.CurrentCulture);
        structural |= !string.Equals(MotesText, motesText, StringComparison.Ordinal);
        MotesText = motesText;

        var fragmentsText = record.FragmentsLooted.ToString(CultureInfo.CurrentCulture);
        structural |= !string.Equals(FragmentsText, fragmentsText, StringComparison.Ordinal);
        FragmentsText = fragmentsText;

        var deathsText = record.Deaths.ToString(CultureInfo.CurrentCulture);
        structural |= !string.Equals(DeathsText, deathsText, StringComparison.Ordinal);
        DeathsText = deathsText;

        // Duration/subtitle/rates always refresh for live clock; do not treat as structural.
        Subtitle = FormatSubtitle(record, isLive);
        DurationText = FormatDuration(record, isLive);
        LevelXpRateText = FormatPercentPerHour(record.LevelXpPercent, record, isLive);
        AaPointsRateText = FormatCountPerHour(record.AaPointsGained, record, isLive, prefix: "+");
        MotesRateText = FormatCountPerHour(record.MotesLooted, record, isLive);
        FragmentsRateText = FormatCountPerHour(record.FragmentsLooted, record, isLive);

        var potentialRows = record.MotesByName.Concat(record.FragmentsByName)
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new PotentialCountRow(pair.Key, pair.Value))
            .ToArray();
        if (!PotentialRows.SequenceEqual(potentialRows))
        {
            PotentialRows = potentialRows;
            structural = true;
        }

        var loot = SessionLootParser.Clone(record.Loot);
        var moneyText = SessionLootParser.FormatCopper(CalculateMoneyEarned(loot));
        structural |= !string.Equals(MoneyText, moneyText, StringComparison.Ordinal) ||
                      !LootShapeEquals(_loot, loot);
        _loot = loot;
        MoneyText = moneyText;

        // Reuse existing mob rows so an open wiki loot table is not cancelled/reloaded
        // on every live session upsert.
        var previous = Mobs.ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);
        var orderedMobs = loot.Mobs
            .OrderByDescending(item => item.Items.Sum(x => x.Count))
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (Mobs.Count != orderedMobs.Length ||
            !Mobs.Select(item => item.Name).SequenceEqual(orderedMobs.Select(item => item.Name),
                StringComparer.OrdinalIgnoreCase))
        {
            structural = true;
            Mobs.Clear();
            foreach (var mob in orderedMobs)
            {
                if (previous.TryGetValue(mob.Name, out var existing))
                {
                    existing.UpdateFrom(mob);
                    Mobs.Add(existing);
                }
                else
                {
                    Mobs.Add(SessionMobLootRowViewModel.From(mob));
                }
            }
        }
        else
        {
            for (var index = 0; index < orderedMobs.Length; index++)
                Mobs[index].UpdateFrom(orderedMobs[index]);
        }

        return structural;
    }

    public void UpdateDurationOnly(SessionRecord record)
    {
        Subtitle = FormatSubtitle(record, isLive: true);
        DurationText = FormatDuration(record, isLive: true);
        LevelXpRateText = FormatPercentPerHour(record.LevelXpPercent, record, isLive: true);
        AaPointsRateText = FormatCountPerHour(record.AaPointsGained, record, isLive: true, prefix: "+");
        MotesRateText = FormatCountPerHour(record.MotesLooted, record, isLive: true);
        FragmentsRateText = FormatCountPerHour(record.FragmentsLooted, record, isLive: true);
    }

    private static bool LootShapeEquals(SessionLootData left, SessionLootData right)
    {
        if (left.CoinCopper != right.CoinCopper || left.Mobs.Count != right.Mobs.Count) return false;
        for (var i = 0; i < left.Mobs.Count; i++)
        {
            var a = left.Mobs[i];
            var b = right.Mobs[i];
            if (!a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) || a.Items.Count != b.Items.Count)
                return false;
            for (var j = 0; j < a.Items.Count; j++)
            {
                if (a.Items[j].Count != b.Items[j].Count ||
                    !a.Items[j].Name.Equals(b.Items[j].Name, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        return true;
    }

    public void ToggleExpanded() => IsExpanded = !IsExpanded;

    private static long CalculateMoneyEarned(SessionLootData loot)
    {
        var sold = loot.Mobs.SelectMany(mob => mob.Items)
            .Where(item => item.Disposition.Equals("Sold", StringComparison.OrdinalIgnoreCase))
            .Sum(item => item.ValueCopper);
        return loot.CoinCopper + sold;
    }

    private static string FormatTitle(DateTime startedAt) =>
        startedAt.ToLocalTime().ToString("ddd MMM d · h:mm tt", CultureInfo.CurrentCulture);

    private static string FormatSubtitle(SessionRecord record, bool isLive)
    {
        var start = record.StartedAt.ToLocalTime();
        if (isLive)
            return $"Started {start.ToString("t", CultureInfo.CurrentCulture)} · {FormatDuration(record, isLive)}";

        if (record.EndedAt is { } end)
            return $"{start.ToString("t", CultureInfo.CurrentCulture)} – {end.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)} · {FormatDuration(record, false)}";
        if (record.LastSavedAt is { } checkpoint)
            return $"Last saved {checkpoint.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)} · {FormatDuration(record, false)}";
        return "End time unavailable";
    }

    private static string FormatDuration(SessionRecord record, bool isLive)
    {
        if (!isLive && record.EndedAt is null && record.LastSavedAt is null) return "—";
        var span = GetElapsed(record, isLive);
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        if (span.TotalMinutes >= 1)
            return $"{span.Minutes}m {span.Seconds}s";
        return $"{Math.Max(1, (int)span.TotalSeconds)}s";
    }

    private static TimeSpan GetElapsed(SessionRecord record, bool isLive)
    {
        var end = isLive ? DateTime.UtcNow : record.EndedAt ?? record.LastSavedAt;
        if (end is not { } timestamp) return TimeSpan.Zero;
        var span = timestamp.ToUniversalTime() - record.StartedAt.ToUniversalTime();
        return span < TimeSpan.Zero ? TimeSpan.Zero : span;
    }

    private static string FormatPercentPerHour(double percent, SessionRecord record, bool isLive)
    {
        var hours = GetElapsed(record, isLive).TotalHours;
        if (hours < 1.0 / 60.0)
            return "—/hr";
        var rate = percent / hours;
        return $"{rate.ToString("0.0", CultureInfo.CurrentCulture)}%/hr";
    }

    private static string FormatCountPerHour(int count, SessionRecord record, bool isLive, string prefix = "")
    {
        var hours = GetElapsed(record, isLive).TotalHours;
        if (hours < 1.0 / 60.0)
            return "—/hr";
        var rate = count / hours;
        var formatted = rate >= 10
            ? rate.ToString("0", CultureInfo.CurrentCulture)
            : rate.ToString("0.0", CultureInfo.CurrentCulture);
        return $"{prefix}{formatted}/hr";
    }
}

public sealed class SessionMobLootRowViewModel : ObservableObject
{
    private bool _isSelected;
    private string _wikiUrl = string.Empty;
    private string _wikiLootStatus = string.Empty;
    private bool _wikiLootLoaded;
    private bool _wikiLootInFlight;
    private CancellationTokenSource? _wikiLootCts;

    private string _summary = string.Empty;
    private string _historyCoinText = "0c";
    private string _historyItemCountText = "0";
    private string _historySoldText = "0";
    private string _historyKeptStoredText = "0";
    private string _historyMergedText = "0";
    private string _corpsesText = "0";
    private SessionMobKillViewModel? _latestKill;
    private IReadOnlyList<SessionMobKillViewModel> _killHistory = [];
    private IReadOnlyList<SessionLootItemRowViewModel> _historyItems = [];

    public string Name { get; private init; } = string.Empty;
    public string DisplayName => MobDisplayName.Format(Name);
    public string WikiUrl
    {
        get => _wikiUrl;
        private set => SetProperty(ref _wikiUrl, value);
    }
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }
    public string HistoryCoinText
    {
        get => _historyCoinText;
        private set => SetProperty(ref _historyCoinText, value);
    }
    public string HistoryItemCountText
    {
        get => _historyItemCountText;
        private set => SetProperty(ref _historyItemCountText, value);
    }
    public string HistorySoldText
    {
        get => _historySoldText;
        private set => SetProperty(ref _historySoldText, value);
    }
    public string HistoryKeptStoredText
    {
        get => _historyKeptStoredText;
        private set => SetProperty(ref _historyKeptStoredText, value);
    }
    public string HistoryMergedText
    {
        get => _historyMergedText;
        private set => SetProperty(ref _historyMergedText, value);
    }
    public string CorpsesText
    {
        get => _corpsesText;
        private set => SetProperty(ref _corpsesText, value);
    }
    public SessionMobKillViewModel? LatestKill
    {
        get => _latestKill;
        private set => SetProperty(ref _latestKill, value);
    }
    public IReadOnlyList<SessionMobKillViewModel> KillHistory
    {
        get => _killHistory;
        private set => SetProperty(ref _killHistory, value);
    }
    public IReadOnlyList<SessionLootItemRowViewModel> HistoryItems
    {
        get => _historyItems;
        private set => SetProperty(ref _historyItems, value);
    }
    public ObservableCollection<WikiLootItemViewModel> WikiLootItems { get; } = [];

    public string WikiLootStatus
    {
        get => _wikiLootStatus;
        private set
        {
            if (!SetProperty(ref _wikiLootStatus, value)) return;
            RaisePropertyChanged(nameof(WikiLootStatusVisibility));
            RaisePropertyChanged(nameof(WikiLootItemsVisibility));
        }
    }

    public Visibility WikiLootStatusVisibility =>
        string.IsNullOrWhiteSpace(WikiLootStatus) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility WikiLootItemsVisibility =>
        WikiLootItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public void EnsureWikiLootLoaded()
    {
        RefreshQuestLabels();
        if (_wikiLootInFlight) return;
        if (!_wikiLootLoaded || WikiLootItems.Any(item => item.NeedsWikiDetails))
            _ = LoadWikiLootAsync();
    }

    public void CancelWikiLoot()
    {
        var previous = _wikiLootCts;
        _wikiLootCts = null;
        _wikiLootInFlight = false;
        previous?.Cancel();
    }

    private async Task LoadWikiLootAsync()
    {
        using var cts = new CancellationTokenSource();
        _wikiLootCts = cts;
        _wikiLootInFlight = true;
        try
        {
            if (!_wikiLootLoaded)
            {
                await SetWikiLootStatusAsync("Loading loot table from eqlwiki…", cts.Token);
                var (table, error) = await EqWikiMobLoot.FetchAsync(Name, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (table is null)
                {
                    await SetWikiLootStatusAsync(error ?? "No loot table found on the wiki.", cts.Token);
                    return;
                }

                await DispatchAsync(() =>
                {
                    WikiUrl = table.WikiUrl;
                    WikiLootItems.Clear();
                    foreach (var drop in table.Drops)
                        WikiLootItems.Add(new WikiLootItemViewModel(drop.ItemName, drop.DropChance));
                    _wikiLootLoaded = true;
                    WikiLootStatus = table.Drops.Count == 0
                        ? $"Wiki page found ({table.ResolvedTitle}), but no known loot was listed."
                        : $"{table.Drops.Count} possible drops · {table.ResolvedTitle}";
                    RaisePropertyChanged(nameof(WikiLootItemsVisibility));
                }, cts.Token);
            }

            await LoadItemStatsAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Selection changed.
        }
        catch
        {
            if (!cts.IsCancellationRequested && ReferenceEquals(_wikiLootCts, cts) && !_wikiLootLoaded)
                WikiLootStatus = "Could not load this mob's loot table.";
        }
        finally
        {
            if (ReferenceEquals(_wikiLootCts, cts))
            {
                _wikiLootCts = null;
                _wikiLootInFlight = false;
            }
        }
    }

    private async Task LoadItemStatsAsync(CancellationToken cancellationToken)
    {
        var items = WikiLootItems.Where(item => item.NeedsWikiDetails).ToArray();
        if (items.Length == 0) return;
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (item.NeedsStats)
                {
                    var (stats, error) = await EqWikiItemStats.FetchStatsAsync(item.Name, cancellationToken);
                    await DispatchAsync(() => item.ApplyStats(stats, error), cancellationToken);
                }

                if (item.NeedsUses)
                {
                    var (uses, usesError) = await EqWikiItemUses.FetchUsesAsync(item.Name, cancellationToken);
                    await DispatchAsync(() =>
                    {
                        var confirmed = uses.ConfirmedQuestTitles;
                        if (usesError is null && confirmed is not null)
                        {
                            ItemUseIndex.SetWikiQuests(item.Name, confirmed);
                            RefreshQuestLabels(item.Name);
                        }
                        item.ApplyUses(uses.Recipes, usesError, confirmed is not null);
                    }, cancellationToken);
                }
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks);
    }

    private Task SetWikiLootStatusAsync(string status, CancellationToken cancellationToken) =>
        DispatchAsync(() => WikiLootStatus = status, cancellationToken);

    private static Task DispatchAsync(Action action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
        }, DispatcherPriority.Background, cancellationToken).Task;
    }

    public static SessionMobLootRowViewModel From(SessionMobLoot mob)
    {
        var row = new SessionMobLootRowViewModel { Name = mob.Name };
        row.WikiUrl = EqWikiLinks.ForMob(mob.Name);
        row.UpdateFrom(mob);
        return row;
    }

    public void UpdateFrom(SessionMobLoot mob)
    {
        var historyItems = ToItemRows(mob.Items);
        var historyItemCount = historyItems.Sum(item => item.Count);
        var kills = mob.Kills
            .OrderBy(kill => kill.Timestamp)
            .Select(SessionMobKillViewModel.From)
            .ToArray();
        if (kills.Length == 0 &&
            (mob.Items.Count > 0 || mob.CoinCopper > 0 || mob.CorpsesLooted > 0))
        {
            // Older session_info.json without per-kill data: show aggregate as a single kill.
            kills =
            [
                new SessionMobKillViewModel
                {
                    TimeText = "Combined kills",
                    Summary =
                        $"{SessionLootParser.FormatCopper(mob.CoinCopper)} · {historyItemCount} items",
                    CoinText = SessionLootParser.FormatCopper(mob.CoinCopper),
                    ItemCountText = historyItemCount.ToString(CultureInfo.CurrentCulture),
                    SoldText = CountDisposition(historyItems, "Sold").ToString(CultureInfo.CurrentCulture),
                    KeptStoredText = (CountDisposition(historyItems, "Kept") + CountDisposition(historyItems, "Stored"))
                        .ToString(CultureInfo.CurrentCulture),
                    MergedText = CountDisposition(historyItems, "Merged").ToString(CultureInfo.CurrentCulture),
                    Items = historyItems
                }
            ];
        }

        Summary =
            $"{mob.CorpsesLooted} corpses · {SessionLootParser.FormatCopper(mob.CoinCopper)} · {historyItemCount} items";
        HistoryCoinText = SessionLootParser.FormatCopper(mob.CoinCopper);
        HistoryItemCountText = historyItemCount.ToString(CultureInfo.CurrentCulture);
        HistorySoldText = CountDisposition(historyItems, "Sold").ToString(CultureInfo.CurrentCulture);
        HistoryKeptStoredText = (CountDisposition(historyItems, "Kept") + CountDisposition(historyItems, "Stored"))
            .ToString(CultureInfo.CurrentCulture);
        HistoryMergedText = CountDisposition(historyItems, "Merged").ToString(CultureInfo.CurrentCulture);
        CorpsesText = mob.CorpsesLooted.ToString(CultureInfo.CurrentCulture);
        LatestKill = kills.Length > 0 ? kills[^1] : null;
        KillHistory = kills.Length > 0 ? kills.Reverse().ToArray() : [];
        HistoryItems = historyItems;
    }

    /// <summary>
    /// Moves wiki loot UI state onto a replacement row for the same mob (e.g. full history reload).
    /// Live session upserts reuse the same instance and never need this.
    /// </summary>
    public void AdoptWikiLootFrom(SessionMobLootRowViewModel previous)
    {
        if (ReferenceEquals(this, previous)) return;
        previous.CancelWikiLoot();
        WikiUrl = previous.WikiUrl;
        WikiLootStatus = previous.WikiLootStatus;
        WikiLootItems.Clear();
        foreach (var item in previous.WikiLootItems)
            WikiLootItems.Add(item);
        _wikiLootLoaded = previous._wikiLootLoaded || WikiLootItems.Count > 0;
        _wikiLootInFlight = false;
        RaisePropertyChanged(nameof(WikiLootItemsVisibility));
        EnsureWikiLootLoaded();
    }

    internal void RefreshQuestLabels(string? itemName = null)
    {
        var key = QuestItemIndex.NormalizeItemKey(itemName);
        foreach (var row in HistoryItems.Concat(KillHistory.SelectMany(kill => kill.Items)))
            if (Matches(row.Name))
                row.RefreshUses();
        foreach (var row in WikiLootItems)
            if (Matches(row.Name))
                row.RefreshUses();

        bool Matches(string name) =>
            key.Length == 0 || StringComparer.OrdinalIgnoreCase.Equals(key, QuestItemIndex.NormalizeItemKey(name));
    }

    public void OpenWiki()
    {
        if (string.IsNullOrWhiteSpace(WikiUrl)) return;
        Process.Start(new ProcessStartInfo(WikiUrl) { UseShellExecute = true });
    }

    private static IReadOnlyList<SessionLootItemRowViewModel> ToItemRows(IEnumerable<SessionLootItem> items) =>
        items.OrderByDescending(item => item.Count)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(SessionLootItemRowViewModel.From)
            .ToArray();

    private static int CountDisposition(IEnumerable<SessionLootItemRowViewModel> items, string disposition) =>
        items.Where(item => item.Disposition.Equals(disposition, StringComparison.OrdinalIgnoreCase))
            .Sum(item => item.Count);
}

public sealed class SessionMobKillViewModel
{
    public string TimeText { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string CoinText { get; init; } = "0c";
    public string ItemCountText { get; init; } = "0";
    public string SoldText { get; init; } = "0";
    public string KeptStoredText { get; init; } = "0";
    public string MergedText { get; init; } = "0";
    public IReadOnlyList<SessionLootItemRowViewModel> Items { get; init; } = [];

    public static SessionMobKillViewModel From(SessionMobKill kill)
    {
        var items = kill.Items
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(SessionLootItemRowViewModel.From)
            .ToArray();
        var itemCount = items.Sum(item => item.Count);
        var sold = items.Where(item => item.Disposition.Equals("Sold", StringComparison.OrdinalIgnoreCase))
            .Sum(item => item.Count);
        var keptStored = items.Where(item =>
                item.Disposition.Equals("Kept", StringComparison.OrdinalIgnoreCase) ||
                item.Disposition.Equals("Stored", StringComparison.OrdinalIgnoreCase))
            .Sum(item => item.Count);
        var merged = items.Where(item => item.Disposition.Equals("Merged", StringComparison.OrdinalIgnoreCase))
            .Sum(item => item.Count);
        return new SessionMobKillViewModel
        {
            TimeText = kill.Timestamp.ToLocalTime().ToString("t", CultureInfo.CurrentCulture),
            Summary = $"{SessionLootParser.FormatCopper(kill.CoinCopper)} · {itemCount} items",
            CoinText = SessionLootParser.FormatCopper(kill.CoinCopper),
            ItemCountText = itemCount.ToString(CultureInfo.CurrentCulture),
            SoldText = sold.ToString(CultureInfo.CurrentCulture),
            KeptStoredText = keptStored.ToString(CultureInfo.CurrentCulture),
            MergedText = merged.ToString(CultureInfo.CurrentCulture),
            Items = items
        };
    }
}

public sealed class SessionLootItemRowViewModel : ObservableObject
{
    private string _uses = string.Empty;
    public string Name { get; private init; } = string.Empty;
    public string Disposition { get; private init; } = string.Empty;
    public string ValueText { get; private init; } = string.Empty;
    public int Count { get; private init; }
    public string Uses => _uses;
    public string CountText => Count.ToString(CultureInfo.CurrentCulture);
    public Visibility UsesVisibility =>
        string.IsNullOrWhiteSpace(Uses) ? Visibility.Collapsed : Visibility.Visible;

    internal void RefreshUses()
    {
        if (SetProperty(ref _uses, ItemUseIndex.Summary(Name), nameof(Uses)))
            RaisePropertyChanged(nameof(UsesVisibility));
    }

    public static SessionLootItemRowViewModel From(SessionLootItem item)
    {
        var row = new SessionLootItemRowViewModel
        {
            Name = item.Name,
            Disposition = item.Disposition,
            Count = item.Count,
            ValueText = item.Disposition switch
            {
                "Sold" => SessionLootParser.FormatCopper(item.ValueCopper),
                "Stored" => item.Note ?? "currency",
                "Merged" => item.Note is null ? "merged" : $"→ {item.Note}",
                _ => "—"
            }
        };
        row.RefreshUses();
        return row;
    }
}

public sealed class WikiLootItemViewModel : ObservableObject
{
    private string _stats = string.Empty;
    private string _statsStatus = "Loading item info…";
    private string _uses = string.Empty;
    private string? _usesError;
    private IReadOnlyList<string> _recipes = [];

    public WikiLootItemViewModel(string name, string dropChance)
    {
        Name = name;
        DropChanceText = string.IsNullOrWhiteSpace(dropChance) ? "—" : dropChance;
        RefreshUses();
    }

    public string Name { get; }
    public string DropChanceText { get; }
    internal bool NeedsStats { get; private set; } = true;
    internal bool NeedsUses { get; private set; } = true;
    internal bool NeedsWikiDetails => NeedsStats || NeedsUses;

    public string Stats
    {
        get => _stats;
        private set
        {
            if (!SetProperty(ref _stats, value)) return;
            RaisePropertyChanged(nameof(StatsVisibility));
        }
    }

    public string StatsStatus
    {
        get => _statsStatus;
        private set
        {
            if (!SetProperty(ref _statsStatus, value)) return;
            RaisePropertyChanged(nameof(StatsStatusVisibility));
        }
    }

    public string Uses
    {
        get => _uses;
        private set
        {
            if (!SetProperty(ref _uses, value)) return;
            RaisePropertyChanged(nameof(UsesVisibility));
        }
    }

    public Visibility StatsVisibility =>
        string.IsNullOrWhiteSpace(Stats) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility StatsStatusVisibility =>
        string.IsNullOrWhiteSpace(StatsStatus) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility UsesVisibility =>
        string.IsNullOrWhiteSpace(Uses) ? Visibility.Collapsed : Visibility.Visible;

    public void ApplyStats(string stats, string? error)
    {
        NeedsStats = !string.IsNullOrWhiteSpace(error);
        if (!string.IsNullOrWhiteSpace(stats))
        {
            Stats = stats;
            StatsStatus = string.Empty;
            return;
        }

        Stats = string.Empty;
        StatsStatus = string.IsNullOrWhiteSpace(error) ? "No item stats on wiki." : error;
    }

    internal void ApplyUses(IReadOnlyList<string> recipes, string? error, bool completed)
    {
        NeedsUses = !completed || !string.IsNullOrWhiteSpace(error);
        _recipes = recipes;
        _usesError = error;
        RefreshUses();
    }

    internal void RefreshUses()
    {
        var quests = ItemUseIndex.Summary(Name);
        if (_recipes.Count > 0)
        {
            var recipes = "Recipes: " + string.Join(", ", _recipes);
            Uses = quests.Length == 0 ? recipes : quests + Environment.NewLine + recipes;
        }
        else
            Uses = quests.Length > 0 ? quests : _usesError ?? (NeedsUses ? string.Empty : "No known quest/recipe uses on wiki.");
    }
}

public sealed record PotentialCountRow(string Name, int Count);
