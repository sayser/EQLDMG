using System.IO;
using EQLDamageMeter.Services;

namespace EQLDamageMeter.ViewModels;

public sealed class ReincarnationViewModel : ObservableObject
{
    private readonly ReincarnationStore _store;
    private readonly Dictionary<string, ReincarnationRow> _rows;
    private readonly Dictionary<string, Dictionary<string, ReincarnationEdit>> _pending = [];
    private CancellationTokenSource? _scan;
    private string? _profile;
    private string _character = "No character log loaded";
    private string _logStatus = "Load a character log to track progress.";
    private string _saveStatus = "";

    public ReincarnationViewModel() : this(null) { }

    internal ReincarnationViewModel(string? storePath)
    {
        _store = new ReincarnationStore(storePath);
        Classes = ReincarnationCatalog.Classes.Select(entry => new ReincarnationRow(entry, SetManual)).ToArray();
        Races = ReincarnationCatalog.Races.Select(entry => new ReincarnationRow(entry, SetManual)).ToArray();
        _rows = Classes.Concat(Races).ToDictionary(row => row.Key);
    }

    public IReadOnlyList<ReincarnationRow> Classes { get; }
    public IReadOnlyList<ReincarnationRow> Races { get; }
    public string ClassSummary => Summarize(Classes);
    public string RaceSummary => Summarize(Races);
    public bool HasCharacter => _profile is not null;
    public bool CanRetrySave => _pending.Count > 0;
    public string Character { get => _character; private set => SetProperty(ref _character, value); }
    public string LogStatus { get => _logStatus; private set => SetProperty(ref _logStatus, value); }
    public string SaveStatus { get => _saveStatus; private set => SetProperty(ref _saveStatus, value); }

    internal async Task AttachAsync(string path, long end, LogIdentity identity, CancellationToken token)
    {
        StopAndFlush();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(token);
        _scan = scan;
        var profile = ReincarnationStore.ProfileKey(identity);
        _profile = profile;
        Character = $"{identity.Character} · {identity.Server}";
        RaisePropertyChanged(nameof(HasCharacter));
        Dictionary<string, ReincarnationProgress> saved = [];
        try
        {
            saved = _store.Load(profile);
            if (!CanRetrySave) SaveStatus = "";
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            SaveStatus = "Saved ranks could not be read. The existing tracker file was left unchanged.";
        }
        var unsaved = _pending.GetValueOrDefault(profile);
        foreach (var row in _rows.Values)
        {
            var previous = saved.GetValueOrDefault(row.Key);
            row.Apply(unsaved?.GetValueOrDefault(row.Key)?.Apply(previous) ?? previous ?? new());
        }
        RefreshSummary();

        LogStatus = "Scanning the character log for reincarnation AA records…";
        try
        {
            var found = await Task.Run(() => ReincarnationLog.ReadHistory(path, end, identity.Character, scan.Token),
                scan.Token);
            if (!ReferenceEquals(_scan, scan) || scan.IsCancellationRequested) return;
            // Merge absolute ranks so live lines received during the scan are safe.
            foreach (var (key, rank) in found) Record(key, rank);
            Flush();
            LogStatus = found.Count > 0
                ? "History scanned. Watching the log for AA records."
                : "No reincarnation AA records found in this log’s history. Watching for new records.";
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception ex) when (IsStorageError(ex))
        {
            if (ReferenceEquals(_scan, scan))
                LogStatus = "Could not scan log history. Saved ranks and live tracking are still available.";
        }
        finally
        {
            if (ReferenceEquals(_scan, scan)) _scan = null;
        }
    }

    internal void Observe(DateTime at, string message)
    {
        if (HasCharacter && ReincarnationLog.TryParse(at, message, out var key, out var rank) && Record(key, rank!))
        {
            Flush();
            if (_scan is null) LogStatus = "Reincarnation AA rank detected. Watching for new records.";
        }
    }

    private bool Record(string key, ReincarnationRank logged)
    {
        var row = _rows[key];
        if (!logged.IsBetterThan(row.Progress.LoggedRank)) return false;
        var edits = PendingRows();
        var edit = edits.GetValueOrDefault(key) ?? new();
        edits[key] = edit with { LoggedRank = logged };
        row.Apply(row.Progress with { LoggedRank = logged });
        RefreshSummary();
        return true;
    }

    private void SetManual(ReincarnationRow row, int? rank)
    {
        if (!HasCharacter || rank == row.Progress.ManualRank) return;
        var edits = PendingRows();
        var edit = edits.GetValueOrDefault(row.Key) ?? new();
        edits[row.Key] = edit with { SetManual = true, ManualRank = rank };
        row.Apply(row.Progress with { ManualRank = rank });
        RefreshSummary();
        Flush();
    }

    private Dictionary<string, ReincarnationEdit> PendingRows()
    {
        if (!_pending.TryGetValue(_profile!, out var edits)) _pending[_profile!] = edits = [];
        return edits;
    }

    internal void Flush()
    {
        if (_pending.Count == 0) return;
        try
        {
            _store.Save(_pending);
            _pending.Clear();
            SaveStatus = "";
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            SaveStatus = "Could not save reincarnation progress. Use Retry save before closing EQDM.";
        }
        RaisePropertyChanged(nameof(CanRetrySave));
    }

    internal void StopAndFlush()
    {
        _scan?.Cancel();
        _scan = null;
        Flush();
    }

    private void RefreshSummary()
    {
        RaisePropertyChanged(nameof(ClassSummary));
        RaisePropertyChanged(nameof(RaceSummary));
    }

    private static bool IsStorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException;

    private static string Summarize(IReadOnlyList<ReincarnationRow> rows) =>
        $"{rows.Count(row => row.Rank > 0)} / {rows.Count} recorded  ·  " +
        $"{rows.Count(row => row.Rank == ReincarnationCatalog.MaxRank)} at rank III";
}

public sealed class ReincarnationRow : ObservableObject
{
    private readonly ReincarnationEntry _entry;
    private readonly Action<ReincarnationRow, int?> _setManual;

    internal ReincarnationRow(ReincarnationEntry entry, Action<ReincarnationRow, int?> setManual) =>
        (_entry, _setManual) = (entry, setManual);

    internal string Key => _entry.Key;
    internal ReincarnationProgress Progress { get; private set; } = new();
    public string Name => _entry.Name;
    public int Rank => Progress.Rank ?? -1;
    public string RankLabel => Rank switch { 0 => "0 / III", 1 => "I / III", 2 => "II / III", 3 => "III / III", _ => "Unknown" };
    public string Evidence => Progress.LoggedRank is { } logged && logged.Rank == Rank
        ? $"Log · {logged.SeenAt:g}"
        : Progress.ManualRank is not null ? "Entered from AA window" : "No rank recorded";
    public string Passive => _entry.Passive;
    public string RankOneBenefit => _entry.RankOne;
    public string RankTwoBenefit => _entry.RankTwo;
    public string RankThreeBenefit => _entry.RankThree;
    public string? Active => _entry.Active is { } active ? $"Rank III unlock: {active}" : null;
    public int SelectedRankIndex
    {
        get => Progress.ManualRank is { } rank ? rank + 1 : 0;
        set
        {
            if (value is >= 0 and <= ReincarnationCatalog.MaxRank + 1)
                _setManual(this, value == 0 ? null : value - 1);
        }
    }

    internal void Apply(ReincarnationProgress progress)
    {
        if (Progress == progress) return;
        var previousIndex = SelectedRankIndex;
        Progress = progress;
        RaisePropertyChanged(nameof(Rank));
        RaisePropertyChanged(nameof(RankLabel));
        RaisePropertyChanged(nameof(Evidence));
        if (SelectedRankIndex != previousIndex) RaisePropertyChanged(nameof(SelectedRankIndex));
    }
}
