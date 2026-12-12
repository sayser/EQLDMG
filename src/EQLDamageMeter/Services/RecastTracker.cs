using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace EQLDamageMeter.Services;

public sealed class RecastTable
{
    public static RecastTable Empty { get; } = new(
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));

    private readonly Dictionary<string, double> _secondsByName;
    private readonly Dictionary<string, double> _secondsByFamily;

    private RecastTable(Dictionary<string, double> secondsByName, Dictionary<string, double> secondsByFamily) =>
        (_secondsByName, _secondsByFamily) = (secondsByName, secondsByFamily);

    public double SecondsFor(string spellName)
    {
        if (string.IsNullOrWhiteSpace(spellName)) return 0;
        if (_secondsByName.TryGetValue(SpellNameNormalizer.NormalizeEqName(spellName), out var seconds))
            return seconds;
        var family = SpellNameNormalizer.GetFamilyName(spellName);
        if (_secondsByName.TryGetValue(family, out seconds)) return seconds;
        return _secondsByFamily.TryGetValue(family, out seconds) ? seconds : 0;
    }

    public static RecastTable TryLoadForLog(string? logPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(logPath)) return Empty;
            var logDirectory = Path.GetDirectoryName(Path.GetFullPath(logPath));
            var installDirectory = logDirectory is null ? null : Directory.GetParent(logDirectory)?.FullName;
            if (installDirectory is null) return Empty;
            var spellsPath = Path.Combine(installDirectory, "spells_us.txt");
            return File.Exists(spellsPath) ? Load(spellsPath) : Empty;
        }
        catch (IOException)
        {
            return Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    public static RecastTable Load(string spellsPath)
    {
        var seconds = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var stream = new FileStream(spellsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var fields = line.Split('^');
            if (fields.Length <= RecastFieldIndex) continue;
            var name = SpellNameNormalizer.NormalizeEqName(fields[1]);
            if (name.Length == 0) continue;
            if (!double.TryParse(fields[RecastFieldIndex], NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var milliseconds) || !double.IsFinite(milliseconds) || milliseconds < 0 ||
                milliseconds > int.MaxValue)
                continue;
            var recastSeconds = milliseconds / 1000d;
            // Some NPC and player records share a title. Retain a positive
            // exact value over its zero duplicate, but never borrow across
            // ranks when the exact title explicitly specifies zero.
            if (recastSeconds > 0 || !seconds.ContainsKey(name))
                seconds[name] = recastSeconds;
        }

        var families = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in seconds.GroupBy(row => SpellNameNormalizer.GetFamilyName(row.Key),
                     StringComparer.OrdinalIgnoreCase))
        {
            var value = family.First().Value;
            if (family.All(row => row.Value == value)) families[family.Key] = value;
        }
        return new RecastTable(seconds, families);
    }

    /// <summary>
    /// spells_us.txt: field 8 is cast time, field 11 is the duration formula.
    /// Field 10 is the recast delay in milliseconds.
    /// </summary>
    public const int RecastFieldIndex = 10;
}

public sealed class RecastBar
{
    public RecastBar(string spellName, DateTime startedAt, double totalSeconds)
    {
        SpellName = spellName;
        StartedAt = startedAt;
        TotalSeconds = Math.Max(0.1, totalSeconds);
        EndsAt = startedAt.AddSeconds(TotalSeconds);
    }

    public string SpellName { get; }
    public DateTime StartedAt { get; }
    public DateTime EndsAt { get; }
    public double TotalSeconds { get; }

    public double RemainingSeconds(DateTime now) => Math.Max(0, (EndsAt - now).TotalSeconds);
}

public sealed class RecastTracker
{
    private static readonly Regex BeginCast = new(
        @"^You begin (?:casting|singing) (?<spell>.+?)\.$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FailedCast = new(
        @"^Your (?:(?<spell>.+?) )?spell (?:fizzles!|is interrupted[.!])$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly TimeSpan FailureWindow = TimeSpan.FromSeconds(30);

    private readonly List<RecastBar> _bars = [];
    private (string Spell, DateTime At, RecastBar? Bar)? _latestCast;

    public IReadOnlyList<RecastBar> Bars => _bars;

    public void Observe(DateTime timestamp, string message, RecastTable table, DateTime? now = null)
    {
        if (message.StartsWith("Your ", StringComparison.OrdinalIgnoreCase) &&
            (message.Contains("fizzles", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("interrupted", StringComparison.OrdinalIgnoreCase)))
        {
            var failure = FailedCast.Match(message);
            if (failure.Success ||
                message.StartsWith("Your casting has been interrupted", StringComparison.OrdinalIgnoreCase))
            {
                if (_latestCast is { } cast && timestamp >= cast.At && timestamp - cast.At <= FailureWindow &&
                    (!failure.Groups["spell"].Success ||
                     SpellNameNormalizer.BelongsToFamily(failure.Groups["spell"].Value,
                         SpellNameNormalizer.GetFamilyName(cast.Spell))))
                {
                    if (cast.Bar is not null) _bars.Remove(cast.Bar);
                    _latestCast = null;
                }
                return;
            }
        }

        if (!message.Contains("begin casting", StringComparison.OrdinalIgnoreCase) &&
            !message.Contains("begin singing", StringComparison.OrdinalIgnoreCase))
            return;

        var match = BeginCast.Match(message);
        if (!match.Success) return;
        var spell = match.Groups["spell"].Value.Trim();
        _latestCast = (spell, timestamp, null);
        var seconds = table.SecondsFor(spell);
        if (seconds < 0.5) return;
        if ((now ?? DateTime.Now) - timestamp >= TimeSpan.FromSeconds(seconds)) return;
        _bars.RemoveAll(bar => bar.SpellName.Equals(spell, StringComparison.OrdinalIgnoreCase));
        var bar = new RecastBar(spell, timestamp, seconds);
        _bars.Add(bar);
        _latestCast = (spell, timestamp, bar);
        if (_bars.Count > 6) _bars.RemoveAt(0);
    }

    public void Reset()
    {
        _bars.Clear();
        _latestCast = null;
    }

    public bool Tick(DateTime now)
    {
        var removed = _bars.RemoveAll(bar => bar.EndsAt <= now) > 0;
        return removed || _bars.Count > 0;
    }
}
