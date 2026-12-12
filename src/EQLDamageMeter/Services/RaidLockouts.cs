using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EQLDamageMeter.Models;

namespace EQLDamageMeter.Services;

public sealed record RaidKill(string Name, DateTime At, int? Difficulty, string? Mode,
    string? CharacterKey = null, bool ConfirmedInstance = false);

public sealed partial class RaidLockouts
{
    internal readonly record struct Observation(
        DateTime At, string Message, (RaidArea Area, RaidBoss Boss)? Kill = null);

    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
    private const string AvailableSuffix = " is now available to you.";
    private const string RemovalMarker = " has been removed from ";
    private const string Loading = "LOADING, PLEASE WAIT...";
    private const string Login = "Welcome to EverQuest Legends!";
    private const string SlainBy = " has been slain by ";
    private readonly string? _storePath;
    private Dictionary<(string Owner, string Boss, DateTime At), RaidKill> _kills = [];
    private readonly Dictionary<(string Owner, string Boss, DateTime At), RaidKill> _unsaved = [];
    private readonly string _character;
    private readonly string _characterKey;
    private RaidArea? _area;
    private int? _difficulty;
    private string? _mode;
    private bool _confirmedInstance;
    private (RaidArea Area, DateTime At)? _availableInstance;
    private readonly Dictionary<RaidArea, int> _activeExpeditions = [];
    private readonly Dictionary<RaidArea, string> _entryZones = [];
    private (string Name, RaidArea? Area)? _lastLoggedZone;

    public RaidLockouts(string character, string server, string? storePath = null, bool inMemory = false)
    {
        _character = character;
        _characterKey = $"{character}_{server}".ToUpperInvariant();
        _storePath = inMemory ? null : Path.GetFullPath(storePath ?? AppPaths.Combine("raid_lockouts.json"));
        if (_storePath is not null)
        {
            try { _kills = ReadStore(_storePath); }
            catch (JsonException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public IEnumerable<RaidKill> Kills => _kills.Values.Where(kill => kill.CharacterKey == _characterKey);
    public string? GetLastEntryZone(RaidArea area) => _entryZones.GetValueOrDefault(area);
    public static readonly TimeSpan EstimatedReplayDelay = TimeSpan.FromHours(18);

    public static (DateTimeOffset Start, DateTimeOffset Next) GetLootWeek(DateTimeOffset now)
    {
        var date = TimeZoneInfo.ConvertTime(now, Pacific).Date;
        var tuesday = date.AddDays(-((7 + (int)date.DayOfWeek - (int)DayOfWeek.Tuesday) % 7)).AddHours(8);
        if (now < AtPacific(tuesday)) tuesday = tuesday.AddDays(-7);
        return (AtPacific(tuesday), AtPacific(tuesday.AddDays(7)));
    }

    private static DateTimeOffset AtPacific(DateTime wallTime) =>
        new(wallTime, Pacific.GetUtcOffset(wallTime));

    public bool Observe(DateTime at, string message, GroupStateTracker? group = null) =>
        CaptureObservation(at, message, group) is { } observation && Observe(observation);

    internal Observation? CaptureObservation(DateTime at, string message, GroupStateTracker? group)
    {
        if (ZoneLogMessage.IsEntrance(message) ||
            message.Equals(Loading, StringComparison.OrdinalIgnoreCase) ||
            message.Equals(Login, StringComparison.OrdinalIgnoreCase) ||
            message.EndsWith(AvailableSuffix, StringComparison.OrdinalIgnoreCase) ||
            LocalRemoval(message) is not null)
            return new Observation(at, message);
        if (!message.Contains("slain ", StringComparison.OrdinalIgnoreCase) ||
            !NamedNpc.TryReadSlainName(message, out var slain) ||
            !RaidCatalog.TryFindBoss(slain, out var target) || !IsPlayerKill(message, group))
            return null;
        return new Observation(at, message, target);
    }

    internal bool Observe(Observation observation)
    {
        var (at, message, kill) = observation;
        if (kill is { } target)
        {
            var matchedZone = _area == target.Area;
            return Add(new RaidKill(target.Boss.Name, at, matchedZone ? _difficulty : null,
                matchedZone ? _mode : null, _characterKey, matchedZone && _confirmedInstance));
        }

        if (message.EndsWith(AvailableSuffix, StringComparison.OrdinalIgnoreCase) &&
            RaidCatalog.FindArea(message[..^AvailableSuffix.Length]) is { } available)
        {
            _activeExpeditions.Remove(available);
            _availableInstance = (available, at);
            return false;
        }

        if (ZoneLogMessage.IsEntrance(message))
        {
            var descriptor = message[ZoneLogMessage.EnteredPrefix.Length..];
            (_area, _mode, _difficulty, var name) = ParseZone(descriptor);
            if (name is not null)
            {
                if (_area is { } dungeon && _lastLoggedZone is { } previous &&
                    previous.Area != dungeon && !name.Equals(previous.Name, StringComparison.OrdinalIgnoreCase))
                    _entryZones[dungeon] = previous.Name;
                _lastLoggedZone = (name, _area);
            }
            _confirmedInstance = _area is not null && _mode is not null && _difficulty.HasValue;
            if (_area is { } area && _mode is null && _difficulty is { } tier)
            {
                if (_availableInstance is { } pending && pending.Area == area)
                {
                    _availableInstance = null;
                    if (at >= pending.At && at - pending.At <= TimeSpan.FromMinutes(3))
                        _activeExpeditions[area] = tier;
                }
                // The log shows numbered reentry into the same active expedition after
                // leaving the zone. The loot reset/replay timers are not membership expiry.
                _confirmedInstance = _activeExpeditions.TryGetValue(area, out var activeTier) && tier == activeTier;
            }
            return false;
        }

        // A login is not a transition from the last zone of the prior session.
        // Loading messages, in contrast, are part of a normal zone transition.
        if (message.Equals(Login, StringComparison.OrdinalIgnoreCase))
        {
            _lastLoggedZone = null;
            return false;
        }

        if (message.Equals(Loading, StringComparison.OrdinalIgnoreCase))
            ClearCurrentZone();
        else if (LocalRemoval(message) is { } removal)
        {
            if (removal.Equals("the expedition.", StringComparison.OrdinalIgnoreCase))
            {
                _activeExpeditions.Clear();
                _availableInstance = null;
                ClearCurrentZone();
            }
            else if (ParseZone(removal) is ({ } area, var mode, var tier, _))
            {
                if (mode is null)
                {
                    if (_activeExpeditions.TryGetValue(area, out var activeTier) && (tier is null || tier == activeTier))
                        _activeExpeditions.Remove(area);
                    if (_availableInstance?.Area == area)
                        _availableInstance = null;
                }
                if (_area == area && _mode == mode && (tier is null || _difficulty == tier))
                    ClearCurrentZone();
            }
        }
        return false;
    }

    private string? LocalRemoval(string message) =>
        message.Length > _character.Length + RemovalMarker.Length &&
        message.StartsWith(_character, StringComparison.OrdinalIgnoreCase) &&
        message.AsSpan(_character.Length).StartsWith(RemovalMarker, StringComparison.OrdinalIgnoreCase)
            ? message[(_character.Length + RemovalMarker.Length)..] : null;

    private static (RaidArea? Area, string? Mode, int? Tier, string? Name) ParseZone(string descriptor)
    {
        var match = ZoneDescriptor().Match(descriptor);
        if (!match.Success) return default;
        var zone = match.Groups["zone"].Value;
        var area = RaidCatalog.FindArea(zone);
        if (area is null) return (null, null, null, descriptor[..^1].Trim());
        var mode = match.Groups["mode"].Value.ToLowerInvariant() switch
        {
            "solo" => "Solo", "group" or "multiplayer" => "Group", _ => null
        };
        int? tier = int.TryParse(match.Groups["level"].Value, out var level) && level is >= 0 and <= 4 ? level :
            !match.Groups["level"].Success && mode is not null ? 0 : null;
        return (area, mode, tier, zone);
    }

    private void ClearCurrentZone() => (_area, _mode, _difficulty, _confirmedInstance) = (null, null, null, false);

    private bool IsPlayerKill(string message, GroupStateTracker? group)
    {
        if (message.StartsWith("You have slain ", StringComparison.OrdinalIgnoreCase)) return true;
        var index = message.IndexOf(SlainBy, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return false;
        var killer = message[(index + SlainBy.Length)..^1].Trim();
        // Use the active binding only, never the DPS tracker’s last-known owner or
        // a multi-word NPC name mistakenly inferred as a member from a group heal.
        if (group is not null && group.TryGetControlledPetOwner(killer, out var owner) &&
            owner is not null && IsGroupPlayer(owner)) return true;
        if (killer.Length > 6 && (killer[^6] is '\'' or '`' or '’') &&
            killer.AsSpan(^5).Equals("s pet", StringComparison.OrdinalIgnoreCase))
            return IsGroupPlayer(killer[..^6]);
        // Keep ordinary player/summoned-pet lines from public raids, where not all
        // participating players are necessarily in the local group.
        return IsPlayerName(killer);

        bool IsGroupPlayer(string name) =>
            name.Equals(_character, StringComparison.OrdinalIgnoreCase) ||
            IsPlayerName(name) && group?.KnownMembers.Contains(name) == true;

        static bool IsPlayerName(string name) =>
            name.Length >= 2 && name.All(char.IsLetter) && !RaidCatalog.TryFindBoss(name, out _);
    }

    public void MergeReplay(RaidLockouts replay)
    {
        foreach (var kill in replay.Kills) Add(kill);
        _area = replay._area;
        _difficulty = replay._difficulty;
        _mode = replay._mode;
        _confirmedInstance = replay._confirmedInstance;
        _availableInstance = replay._availableInstance;
        _activeExpeditions.Clear();
        foreach (var (area, tier) in replay._activeExpeditions) _activeExpeditions.Add(area, tier);
        _entryZones.Clear();
        foreach (var (area, zone) in replay._entryZones) _entryZones.Add(area, zone);
        _lastLoggedZone = replay._lastLoggedZone;
    }

    private bool Add(RaidKill kill)
    {
        var key = (kill.CharacterKey ?? "", kill.Name, kill.At);
        if (!MergeKill(_kills, key, kill)) return false;
        if (_storePath is not null) _unsaved[key] = kill;
        return true;
    }

    private static bool MergeKill(Dictionary<(string Owner, string Boss, DateTime At), RaidKill> kills,
        (string Owner, string Boss, DateTime At) key, RaidKill kill)
    {
        // Do not attribute a legacy clear merely by loading it; a matching observation
        // is the evidence which lets us remove the unattributed copy.
        if (kill.CharacterKey is not null) kills.Remove(("", kill.Name, kill.At));
        if (kills.TryGetValue(key, out var previous) &&
            (previous.ConfirmedInstance || previous.Difficulty.HasValue && !kill.ConfirmedInstance ||
             previous == kill)) return false;
        kills[key] = kill;
        return true;
    }

    public void Flush()
    {
        if (_unsaved.Count == 0 || _storePath is null) return;
        try
        {
            // Same store across processes (including other characters) must serialize
            // the entire read/merge/replace, not just the filesystem rename.
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_storePath.ToUpperInvariant())));
            using var mutex = new Mutex(false, $@"Global\EQDM.RaidLockouts.{hash}");
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromMilliseconds(250))) return; // Retry at the next flush.
            }
            catch (AbandonedMutexException) { } // We acquired it; only the completed JSON file is read.
            try
            {
                var merged = ReadStore(_storePath);
                foreach (var (key, kill) in _unsaved) MergeKill(merged, key, kill);
                var temporary = _storePath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(merged.Values.OrderBy(kill => kill.At)));
                File.Move(temporary, _storePath, overwrite: true);
                _kills = merged;
                _unsaved.Clear();
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (JsonException) { } // Do not replace an unreadable store with a partial snapshot.
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static Dictionary<(string Owner, string Boss, DateTime At), RaidKill> ReadStore(string path)
    {
        Dictionary<(string Owner, string Boss, DateTime At), RaidKill> kills = [];
        List<RaidKill> entries;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            entries = JsonSerializer.Deserialize<List<RaidKill>>(reader.ReadToEnd()) ?? [];
        }
        catch (FileNotFoundException) { return kills; }
        foreach (var kill in entries)
        {
            if (kill is null || string.IsNullOrWhiteSpace(kill.Name)) continue;
            var name = RaidCatalog.TryFindBoss(kill.Name, out var target) ? target.Boss.Name : kill.Name;
            var entry = kill with { Name = name, CharacterKey = kill.CharacterKey?.ToUpperInvariant() };
            MergeKill(kills, (entry.CharacterKey ?? "", name, entry.At), entry);
        }
        return kills;
    }

    public static RaidLockouts ReadHistory(string path, long end, string character, string server, CancellationToken token)
    {
        var result = new RaidLockouts(character, server, inMemory: true);
        var parser = new LogLineParser(character);
        var group = new GroupStateTracker(character);
        var remotePets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);
        var buffer = new byte[64 * 1024];
        var characters = new char[buffer.Length];
        using var pending = new MemoryStream();
        var oversize = false;
        while (end > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end));
            if (count == 0) throw new EndOfStreamException("The log shrank before the raid replay reached its boundary.");
            end -= count;
            var offset = 0;
            while (offset < count)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', offset, count - offset);
                var length = (newline < 0 ? count : newline) - offset;
                if (pending.Length + length > buffer.Length) oversize = true;
                if (!oversize)
                {
                    if (newline < 0) pending.Write(buffer, offset, length);
                    else if (pending.Length == 0) Observe(buffer.AsSpan(offset, length));
                    else
                    {
                        pending.Write(buffer, offset, length);
                        Observe(pending.GetBuffer().AsSpan(0, (int)pending.Length));
                    }
                }
                if (newline < 0) break;
                pending.SetLength(0);
                oversize = false;
                offset = newline + 1;
            }
        }
        return result;

        void Observe(ReadOnlySpan<byte> line)
        {
            var text = characters.AsSpan(0, Encoding.UTF8.GetChars(line, characters)).TrimStart('\uFEFF').TrimEnd('\r');
            var envelopeEnd = text.IndexOf("] ", StringComparison.Ordinal);
            if (envelopeEnd < 0) return;
            var payload = text[(envelopeEnd + 2)..];
            // Healing can establish a member. Only parse other combat events for
            // known remote pets, whose attacks on the group can invalidate control.
            var combat = group.IsGrouped && payload.Contains(" healed ", StringComparison.OrdinalIgnoreCase);
            if (!combat)
            {
                foreach (var pet in remotePets)
                {
                    if (!payload.Contains(pet, StringComparison.OrdinalIgnoreCase)) continue;
                    combat = true;
                    break;
                }
            }
            if (!combat && !payload.ContainsAny(ContextMarkers)) return;
            var raw = text.ToString();
            ParsedLogLine? parsed = null;
            DateTime at;
            string message;
            if (combat)
            {
                if (!parser.TryParse(raw, out parsed) || parsed is null) return;
                (at, message) = (parsed.Timestamp, parsed.Message);
            }
            else if (!parser.TryParseEnvelope(raw, out at, out message)) return;
            result.Observe(at, message, group);

            // Process uses GroupStateTracker.ShouldProcessMessage before running
            // the membership, cast, binding and wear-off recognizers.
            var change = group.Process(message, at);
            if (change is { Kind: GroupChangeKind.PetControlled, Member: { } controlled, Owner: { } owner } &&
                !owner.Equals(character, StringComparison.OrdinalIgnoreCase))
                remotePets.Add(controlled);
            if (parsed?.Healing is { } heal) group.ObserveHealing(heal);
            if (parsed?.Damage is { } damage) group.ObserveDamage(damage);
            if (parsed?.Outcome is { } outcome) group.ObserveOutcome(outcome);
            if (remotePets.Count != 0)
                remotePets.RemoveWhere(name => !group.TryGetControlledPetOwner(name, out var activeOwner) ||
                    string.Equals(activeOwner, character, StringComparison.OrdinalIgnoreCase));
        }
    }

    // Byte scanning bounds line assembly; this character prefilter is allocation-free
    // for the ordinary log traffic, and is a superset of the group message prefilter.
    private static readonly SearchValues<string> ContextMarkers = SearchValues.Create(
    [
        "loading", "entered ", Login, RemovalMarker, AvailableSuffix, "slain", " died",
        "invites you to join", "joined the group", "left the group", "leave the group", "disbanded", "removed from the group",
        "tell the group", "tells the group", "begin casting", "begins casting", "has been charmed",
        "worn off", "fizzles", "interrupted", "taken hold", "resisted", "spirit",
        "Master.", "My leader is", "cancel the invitation"
    ], StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(?<zone>.+?)(?: - (?<mode>Solo|Group|Multiplayer))?(?: (?<level>\d+))?(?: \([^)]+\))?\.$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ZoneDescriptor();
}
