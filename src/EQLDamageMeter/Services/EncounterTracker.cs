using System.Text.RegularExpressions;
using EQLDamageMeter.Models;

namespace EQLDamageMeter.Services;

public sealed class AbilityAggregate(string name)
{
    public string Name { get; private set; } = name;
    public long Damage { get; set; }
    public int Hits { get; set; }
    /// <summary>Hits credited as weapon/item/AA procs (spell damage with no matching cast).</summary>
    public int ProcHits { get; set; }
    public long ProcDamage { get; set; }
    public Dictionary<string, AbilityAggregate> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// EQ often omits the Roman rank on the direct hit ("… by Envenomed Bolt") while DoT
    /// ticks keep it ("… from your Envenomed Bolt VI"). Prefer the longer/ranked label.
    /// </summary>
    public void PreferDisplayName(string candidate)
    {
        if (!string.IsNullOrWhiteSpace(candidate) && candidate.Length > Name.Length)
            Name = candidate;
    }
}

public class OutgoingStats
{
    public long Damage { get; set; }
    public int MeleeHits { get; set; }
    public int SpellHits { get; set; }
    public int MeleeCriticalHits { get; set; }
    public int SpellCriticalHits { get; set; }
    public long MeleeDamage { get; set; }
    public int MeleeHitMin { get; set; }
    public int MeleeHitMax { get; set; }
    public int Misses { get; set; }
    public int SpellFizzles { get; set; }
    public int SpellResists { get; set; }
    public int StunsLanded { get; set; }
    public Dictionary<string, AbilityAggregate> Abilities { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal void RecordHit(DamageEvent damage)
    {
        Damage += damage.Amount;
        if (damage.Category == DamageCategory.Melee)
        {
            MeleeHits++;
            MeleeDamage += damage.Amount;
            if (MeleeHitMin == 0 || damage.Amount < MeleeHitMin) MeleeHitMin = damage.Amount;
            if (damage.Amount > MeleeHitMax) MeleeHitMax = damage.Amount;
            if (damage.IsCritical) MeleeCriticalHits++;
        }
        else if (damage.Category is DamageCategory.Spell or DamageCategory.DamageOverTime)
        {
            SpellHits++;
            if (damage.IsCritical) SpellCriticalHits++;
        }
    }

    internal void CopyTotalsTo(OutgoingStats destination)
    {
        destination.Damage = Damage;
        destination.MeleeHits = MeleeHits;
        destination.SpellHits = SpellHits;
        destination.MeleeCriticalHits = MeleeCriticalHits;
        destination.SpellCriticalHits = SpellCriticalHits;
        destination.MeleeDamage = MeleeDamage;
        destination.MeleeHitMin = MeleeHitMin;
        destination.MeleeHitMax = MeleeHitMax;
        destination.Misses = Misses;
        destination.SpellFizzles = SpellFizzles;
        destination.SpellResists = SpellResists;
        destination.StunsLanded = StunsLanded;
    }
}

public sealed class TargetAggregate(string name) : OutgoingStats
{
    public string Name { get; } = name;
    // Store only seconds with damage. Absolute seconds keep buckets valid when pending
    // group damage is replayed and moves the encounter start backwards.
    internal Dictionary<long, long> DamageBuckets { get; } = [];
}

internal struct DefensiveStats
{
    public long DamageTaken;
    public int IncomingHits;
    public int IncomingMeleeHits;
    public int IncomingMisses;
    public int Dodges;
    public int Parries;
    public int Blocks;
    public int Ripostes;
    public int Absorbed;
    public int SpellAbsorbs;
    public int IncomingSpellResists;

    public void RecordHit(DamageEvent damage)
    {
        DamageTaken += damage.Amount;
        IncomingHits++;
        if (damage.Category == DamageCategory.Melee) IncomingMeleeHits++;
    }

    public void RecordOutcome(CombatOutcomeKind kind)
    {
        switch (kind)
        {
            case CombatOutcomeKind.DefensiveDodge: Dodges++; break;
            case CombatOutcomeKind.DefensiveParry: Parries++; break;
            case CombatOutcomeKind.DefensiveBlock: Blocks++; break;
            case CombatOutcomeKind.DefensiveRiposte: Ripostes++; break;
            case CombatOutcomeKind.DefensiveAbsorb: Absorbed++; break;
            case CombatOutcomeKind.DefensiveSpellAbsorb: Absorbed++; SpellAbsorbs++; break;
            case CombatOutcomeKind.DefensiveSpellResist: IncomingSpellResists++; break;
            case CombatOutcomeKind.MissedAttack: IncomingMisses++; break;
        }
    }
}

internal sealed class IncomingSourceAggregate
{
    public DefensiveStats Stats;
    public Dictionary<string, AbilityAggregate> Abilities { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class CombatantAggregate(string name) : OutgoingStats
{
    public string Name { get; } = name;
    public string? OwnerName { get; set; }
    public int Hits { get; set; }
    internal long TimelineStartSecond { get; set; }
    /// <summary>Damage dealt in each whole second since encounter start (index 0 = first second).</summary>
    public List<long> DamageBySecond { get; } = [];
    /// <summary>When pets are combined: owner-only per-second damage for dual-color graphs.</summary>
    public List<long> OwnerDamageBySecond { get; } = [];
    /// <summary>When pets are combined: pet-only per-second damage for dual-color graphs.</summary>
    public List<long> PetDamageBySecond { get; } = [];
    internal List<(string Name, long Damage)> CombinedPets { get; } = [];
    internal DefensiveStats Defense;
    public long DamageTaken { get => Defense.DamageTaken; set => Defense.DamageTaken = value; }
    public int IncomingHits { get => Defense.IncomingHits; set => Defense.IncomingHits = value; }
    public int IncomingMeleeHits { get => Defense.IncomingMeleeHits; set => Defense.IncomingMeleeHits = value; }
    public int IncomingMisses { get => Defense.IncomingMisses; set => Defense.IncomingMisses = value; }
    public int Dodges { get => Defense.Dodges; set => Defense.Dodges = value; }
    public int Parries { get => Defense.Parries; set => Defense.Parries = value; }
    public int Blocks { get => Defense.Blocks; set => Defense.Blocks = value; }
    public int Ripostes { get => Defense.Ripostes; set => Defense.Ripostes = value; }
    public int Absorbed { get => Defense.Absorbed; set => Defense.Absorbed = value; }
    public int SpellAbsorbs { get => Defense.SpellAbsorbs; set => Defense.SpellAbsorbs = value; }
    public int IncomingSpellResists { get => Defense.IncomingSpellResists; set => Defense.IncomingSpellResists = value; }
    public int StunsTaken { get; set; }
    public long Healing { get; set; }
    public long PotentialHealing { get; set; }
    public int DirectHeals { get; set; }
    public int HealOverTimeTicks { get; set; }
    public int CriticalHeals { get; set; }
    public Dictionary<string, AbilityAggregate> IncomingAbilities { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AbilityAggregate> HealingAbilities { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, TargetAggregate> Targets { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Dictionary<string, IncomingSourceAggregate> IncomingSources { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record EncounterSnapshot(DateTime StartedAt, DateTime EndedAt,
    IReadOnlyList<CombatantAggregate> Combatants, IReadOnlyList<string> Targets);

public sealed class EncounterTracker(string localPlayerName)
{
    private readonly record struct RollingDamageEvent(
        DateTime Timestamp, string Source, string? OwnerName, int Amount);
    private readonly record struct PendingCast(DateTime Timestamp, string Source, string SpellFamily);
    private readonly record struct ExplainedFiring(string Source, string SpellFamily, long Second);

    private static readonly Regex BeginsCastOrSong = new(
        @"^(?<source>You|.+?) begin(?:s)? (?:casting|singing) (?<spell>.+?)\.?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Mesmerized = new(
        @"^(?<name>.+?) has been mesmerized\.$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly Dictionary<string, CombatantAggregate> _combatants = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CombatantAggregate> _retiredCombatants = [];
    private readonly HashSet<string> _hostileTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _activeHostileTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hostileSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _mezHeldUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DamageEvent> _pending = [];
    private readonly Queue<RollingDamageEvent> _rollingEvents = [];
    private readonly List<CombatOutcomeEvent> _pendingOutcomes = [];
    private readonly List<PendingCast> _pendingCasts = [];
    private readonly HashSet<ExplainedFiring> _explainedFirings = [];
    private readonly SpecialAttackNames _specials = new();
    private DateTime? _quickBuffUntil;
    private DateTime? _lastPresenceAt;

    public TimeSpan EncounterTimeout { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan KillCompletionGrace { get; set; } = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PendingRetention = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan RollingRetention = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CastMatchWindow = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan QuickBuffWindow = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MezHoldDuration = TimeSpan.FromSeconds(120);
    public DateTime? StartedAt { get; private set; }
    public DateTime? LastDamageAt { get; private set; }
    public DateTime? EndedAt { get; private set; }
    public DateTime? CompletionCandidateAt { get; private set; }
    public bool IsFinalized { get; private set; }

    public bool IsHostileTarget(string? name) =>
        !string.IsNullOrWhiteSpace(name) && _hostileTargets.Contains(name.Trim());
    public IReadOnlyCollection<CombatantAggregate> Combatants =>
        _combatants.Values.Concat(_retiredCombatants).ToArray();

    public CombatantAggregate[] CreateCombatantArray()
    {
        return [.. _combatants.Values.Concat(_retiredCombatants)];
    }

    public void Process(DamageEvent damage, GroupStateTracker group)
    {
        damage = ApplyLocalSpecials(damage);
        var isLocal = damage.Source.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase);
        var sourceIsKnownMember = group.IsConfirmedMemberOrPet(damage.Source);
        var targetIsKnownMember = damage.Target.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) ||
                                  group.IsConfirmedMemberOrPet(damage.Target);
        var isRelevantCombat = isLocal || sourceIsKnownMember || targetIsKnownMember;
        var previousEncounterHasEnded = IsReadyToClose(damage.Timestamp);

        FinalizeCompletedEncounterAt(damage.Timestamp);

        if (IsFinalized)
        {
            if (!isRelevantCombat) return;
            Reset();
        }

        // Keep the completed encounter visible through unrelated nearby combat. A new
        // encounter begins only when the local player or a known group contributor deals damage.
        if (previousEncounterHasEnded)
        {
            if (!isRelevantCombat)
            {
                return;
            }

            Reset();
        }

        // A charm break turns a controlled pet on the group before the log reports the
        // break, so a known contributor damaging another known contributor is hostile
        // damage taken, never group output. Includes local player hitting a grouped ally.
        var friendlyFire = sourceIsKnownMember && targetIsKnownMember &&
                           !damage.Source.Equals(damage.Target, StringComparison.OrdinalIgnoreCase);
        // Charm name collision: a living hostile can share the controlled pet's name.
        // Logs cannot tell them apart, so contributor hits on that name are treated as
        // outgoing DPS (hitting your own pet is rare; same-named NPCs are common).
        if (friendlyFire && IsAmbiguousHostilePetNameHit(damage.Source, damage.Target, group))
        {
            _hostileTargets.Add(damage.Target);
            AddDamage(damage, group);
            ReplayPendingFor(damage.Target, group);
            return;
        }
        if (friendlyFire)
        {
            // Only a controlled/owned pet should become an encounter hostile. Player
            // members hitting allies must not extend fight timers or kill-grace state.
            var hostilePet = group.TryGetPetOwner(damage.Source, out _);
            if (hostilePet)
            {
                _hostileSources.Add(damage.Source);
                _hostileTargets.Add(damage.Source);
                _activeHostileTargets.Add(damage.Source);
            }
            AddIncomingDamage(damage, group, hostilePet);
            return;
        }

        // A non-player source damaging the local player is always incoming damage.
        // This remains true when another living NPC shares a controlled pet's name.
        if (!isLocal && (damage.Target.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) ||
                         targetIsKnownMember && !sourceIsKnownMember))
        {
            var sourceIsAttributed = !damage.Source.Equals(LogLineParser.UnattributedNonMeleeSource,
                                         StringComparison.OrdinalIgnoreCase) &&
                                     !damage.Source.Equals(LogLineParser.UnattributedDamageOverTimeSource,
                                         StringComparison.OrdinalIgnoreCase);
            if (sourceIsAttributed)
            {
                _hostileSources.Add(damage.Source);
                _hostileTargets.Add(damage.Source);
                _activeHostileTargets.Add(damage.Source);
            }
            AddIncomingDamage(damage, group, sourceIsAttributed);
            return;
        }

        if (isLocal || sourceIsKnownMember)
        {
            _hostileTargets.Add(damage.Target);
            AddDamage(damage, group);
            ReplayPendingFor(damage.Target, group);
            return;
        }

        if (!group.IsGrouped)
        {
            return;
        }

        if (group.IsConfirmedMemberOrPet(damage.Target))
        {
            _hostileSources.Add(damage.Source);
            return;
        }

        _pending.Add(damage);
        _pending.RemoveAll(item => damage.Timestamp - item.Timestamp > PendingRetention);
    }

    public void ProcessOutcome(CombatOutcomeEvent outcome, GroupStateTracker group)
    {
        outcome = ApplyLocalSpecials(outcome);
        FinalizeCompletedEncounterAt(outcome.Timestamp);
        if (outcome.Kind is CombatOutcomeKind.StunApplied or CombatOutcomeKind.StunDiminished)
        {
            AddStunOutcome(outcome, group);
            return;
        }

        // A blocked spell reads the same whether a stranger was buffing the player or an
        // enemy was attacking, so it may only annotate a source already fighting the
        // group. Otherwise a zone full of buffers would inflate mitigation, mark
        // bystanders hostile, and open empty encounters.
        if (outcome.Kind == CombatOutcomeKind.DefensiveSpellAbsorb &&
            outcome.Ability.Equals(LogLineParser.ProtectedSpellAbility, StringComparison.Ordinal) &&
            !_hostileSources.Contains(outcome.Source))
        {
            return;
        }

        var sourceIsEligible = outcome.Source.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) ||
                               group.IsConfirmedMemberOrPet(outcome.Source);
        var targetsLocalPlayer = outcome.Target?.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) == true &&
                                 !outcome.Source.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase);
        if (targetsLocalPlayer)
        {
            if (IsFinalized || IsReadyToClose(outcome.Timestamp))
            {
                Reset();
            }

            _hostileSources.Add(outcome.Source);
            _hostileTargets.Add(outcome.Source);
            NoteHostileOutcome(outcome.Source, outcome.Timestamp);
            AddDefensiveOutcome(localPlayerName, outcome, group,
                !sourceIsEligible || group.TryGetPetOwner(outcome.Source, out _));
            return;
        }

        // Mirrors Process: a known contributor swinging at another known contributor is
        // a broken charm attacking the group, so it must not open an encounter against
        // a friendly name or count as group output.
        var friendlyFire = sourceIsEligible && outcome.Target is not null &&
                           !outcome.Source.Equals(outcome.Target, StringComparison.OrdinalIgnoreCase) &&
                           (outcome.Target.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) ||
                            group.IsConfirmedMemberOrPet(outcome.Target));
        if (friendlyFire && outcome.Target is not null &&
            IsAmbiguousHostilePetNameHit(outcome.Source, outcome.Target, group))
            friendlyFire = false;

        var startsNewOffensiveEncounter = sourceIsEligible && !friendlyFire && outcome.Target is not null &&
                                          (!StartedAt.HasValue || IsFinalized || IsReadyToClose(outcome.Timestamp));
        if (startsNewOffensiveEncounter && outcome.Target is not null)
        {
            Reset();
            _hostileTargets.Add(outcome.Target);
            NoteHostileOutcome(outcome.Target, outcome.Timestamp);
            AddOutcome(outcome, group);
            return;
        }

        var defenderIsEligible = outcome.Target is not null &&
                                  (outcome.Target.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) ||
                                   group.IsConfirmedMemberOrPet(outcome.Target));
        if (defenderIsEligible && (!sourceIsEligible || friendlyFire) && outcome.Target is not null)
        {
            if (IsFinalized || IsReadyToClose(outcome.Timestamp))
            {
                Reset();
            }

            var sourceIsHostile = !friendlyFire || group.TryGetPetOwner(outcome.Source, out _);
            if (sourceIsHostile)
            {
                _hostileSources.Add(outcome.Source);
                _hostileTargets.Add(outcome.Source);
                NoteHostileOutcome(outcome.Source, outcome.Timestamp);
            }
            AddDefensiveOutcome(outcome.Target, outcome, group, sourceIsHostile);
            return;
        }

        var targetIsEligible = outcome.Target is null || _hostileTargets.Contains(outcome.Target);
        var withinEncounter = StartedAt.HasValue && !IsFinalized && !IsReadyToClose(outcome.Timestamp);
        if (withinEncounter && sourceIsEligible && !friendlyFire &&
            targetIsEligible)
        {
            if (outcome.Target is not null)
            {
                NoteHostileOutcome(outcome.Target, outcome.Timestamp);
            }
            AddOutcome(outcome, group);
            return;
        }

        _pendingOutcomes.Add(outcome);
        _pendingOutcomes.RemoveAll(item => outcome.Timestamp - item.Timestamp > PendingRetention);
    }

    private void NoteHostileOutcome(string target, DateTime timestamp)
    {
        _activeHostileTargets.Add(target);
        CompletionCandidateAt = null;
        TouchPresence(timestamp);
    }

    public void ProcessHealing(HealingEvent healing, GroupStateTracker group)
    {
        if (!StartedAt.HasValue || IsFinalized) return;
        if (IsReadyToClose(healing.Timestamp)) return;
        if (CompletionCandidateAt.HasValue && healing.Timestamp > CompletionCandidateAt.Value) return;
        var sourceIsEligible = healing.Source.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) ||
                               group.IsConfirmedMemberOrPet(healing.Source);
        if (!sourceIsEligible) return;

        group.TryGetPetOwner(healing.Source, out var owner);
        var combatant = GetOrCreateCombatant(healing.Source, owner);

        combatant.Healing += healing.Amount;
        combatant.PotentialHealing += healing.PotentialAmount;
        if (healing.IsOverTime) combatant.HealOverTimeTicks++;
        else
        {
            combatant.DirectHeals++;
            if (_quickBuffUntil is { } until && healing.Timestamp <= until)
            {
                var family = SpellNameNormalizer.GetFamilyName(healing.Ability);
                if (family.Length > 0)
                    _explainedFirings.Add(new ExplainedFiring(healing.Source, family,
                        healing.Timestamp.Ticks / TimeSpan.TicksPerSecond));
            }
        }
        if (healing.IsCritical) combatant.CriticalHeals++;
        GetOrCreateAbility(combatant.HealingAbilities, healing.Ability).Damage += healing.Amount;
    }

    public void ApplyGroupChange(GroupChange change, DateTime timestamp)
    {
        if (change.Kind == GroupChangeKind.PetControlled && change.Member is not null)
        {
            _hostileTargets.Remove(change.Member);
            var stoppedFighting = _activeHostileTargets.Remove(change.Member);
            _hostileSources.Remove(change.Member);
            stoppedFighting |= _mezHeldUntil.Remove(change.Member);
            if (stoppedFighting && StartedAt.HasValue && !IsFinalized)
                NoteHostileResolved(timestamp);
            // A new control period must not inherit damage or outcomes queued while
            // this same NPC name was hostile after an earlier Charm break.
            _pending.RemoveAll(item => item.Source.Equals(change.Member, StringComparison.OrdinalIgnoreCase));
            _pendingOutcomes.RemoveAll(item =>
                item.Source.Equals(change.Member, StringComparison.OrdinalIgnoreCase));
            if (_combatants.TryGetValue(change.Member, out var pet))
            {
                if (!string.IsNullOrWhiteSpace(pet.OwnerName) &&
                    !pet.OwnerName.Equals(change.Owner, StringComparison.OrdinalIgnoreCase))
                {
                    _combatants.Remove(change.Member);
                    _retiredCombatants.Add(pet);
                }
                else
                {
                    pet.OwnerName = change.Owner;
                }
            }
            if (!_combatants.ContainsKey(change.Member))
            {
                ReactivateRetiredCombatant(change.Member, change.Owner);
            }
        }
        else if (change.Kind == GroupChangeKind.MemberLeft && change.Member is not null)
        {
            RetireCombatant(change.Member);
            foreach (var pet in _combatants.Where(item =>
                         item.Value.OwnerName?.Equals(change.Member, StringComparison.OrdinalIgnoreCase) == true ||
                         GroupStateTracker.IsOwnedPet(item.Value.Name, change.Member)).Select(item => item.Key).ToArray())
            {
                RetireCombatant(pet);
            }
        }
        else if (change.Kind == GroupChangeKind.MemberJoined && change.Member is not null)
        {
            ReactivateRetiredCombatant(change.Member, null);
        }
        else if (change.Kind == GroupChangeKind.LocalPlayerLeft)
        {
            var local = _combatants.TryGetValue(localPlayerName, out var value) ? value : null;
            _combatants.Clear();
            _retiredCombatants.Clear();
            if (local is not null)
            {
                _combatants[localPlayerName] = local;
            }
            _pending.Clear();
        }
    }

    public void ProcessMessage(DateTime timestamp, string message)
    {
        if (!ShouldProcessMessage(message)) return;

        _specials.Observe(message);

        if (message.StartsWith("You activate Quick Buff", StringComparison.OrdinalIgnoreCase))
        {
            _quickBuffUntil = timestamp + QuickBuffWindow;
            return;
        }

        if (ZoneLogMessage.IsEntrance(message))
        {
            Reset();
            return;
        }

        if (BeginsCastOrSong.Match(message) is { Success: true } castMatch)
        {
            var source = castMatch.Groups["source"].Value;
            if (source.Equals("You", StringComparison.OrdinalIgnoreCase))
                source = localPlayerName;
            var family = SpellNameNormalizer.GetFamilyName(castMatch.Groups["spell"].Value);
            if (family.Length > 0)
            {
                _pendingCasts.Add(new PendingCast(timestamp, source, family));
                PrunePendingCasts(timestamp);
            }
        }

        var mez = Mesmerized.Match(message);
        if (mez.Success)
        {
            var name = mez.Groups["name"].Value;
            if (_hostileTargets.Contains(name) || _activeHostileTargets.Contains(name))
            {
                _mezHeldUntil[name] = timestamp + MezHoldDuration;
                TouchPresence(timestamp);
            }
        }

        if (IsLocalCastFailure(message))
        {
            ConsumeLatestCast(localPlayerName, timestamp);
        }

        string? defeatedTarget = null;
        const string localPrefix = "You have slain ";
        if (message.StartsWith(localPrefix, StringComparison.OrdinalIgnoreCase) && message.EndsWith('!'))
        {
            defeatedTarget = message[localPrefix.Length..^1];
        }
        else
        {
            const string marker = " has been slain by ";
            var markerIndex = message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIndex > 0 && message.EndsWith('!'))
            {
                defeatedTarget = message[..markerIndex];
            }
        }

        if (defeatedTarget is null)
        {
            if (message.EndsWith(" has died.", StringComparison.OrdinalIgnoreCase))
                defeatedTarget = message[..^" has died.".Length];
            else if (message.EndsWith(" died.", StringComparison.OrdinalIgnoreCase))
                defeatedTarget = message[..^" died.".Length];
        }

        if (defeatedTarget is null || !_hostileTargets.Contains(defeatedTarget)) return;
        _activeHostileTargets.Remove(defeatedTarget);
        _mezHeldUntil.Remove(defeatedTarget);
        // NPC summons logged as "<owner> pet" can vanish without a death line.
        // Retire that exact name from the active set only. Keep its recorded stats,
        // and let any further attacks (including a surviving same-named pet) reengage.
        _activeHostileTargets.Remove($"{defeatedTarget} pet");
        // Enemy names are not unique in the log. Two living enemies can share the
        // same name, so a kill message cannot safely prove that combat has ended.
        // Give another same-named target a short window to produce combat before
        // treating the name-only death message as encounter completion.
        NoteHostileResolved(timestamp);
    }

    private void NoteHostileResolved(DateTime timestamp)
    {
        TouchPresence(timestamp);
        PruneMezHolds(timestamp);
        if (_activeHostileTargets.Count == 0 && !HasMezHold())
        {
            CompletionCandidateAt = timestamp;
        }
    }

    /// <summary>
    /// Cast attribution, kill detection, mez, zone lines, and special-attack grants.
    /// </summary>
    public static bool ShouldProcessMessage(string message)
    {
        if (message.Length < 8) return false;
        return message.Contains("begin casting", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("begins casting", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("begin singing", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("begins singing", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("slain", StringComparison.OrdinalIgnoreCase) ||
               message.Contains(" died", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("has died", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("activate Quick Buff", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("has been mesmerized", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("You have entered ", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("spell fizzles!", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("spell is interrupted", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("melody has been interrupted", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("will now use", StringComparison.OrdinalIgnoreCase);
    }

    public void FinalizeIfInactive(DateTime now)
    {
        if (IsFinalized) return;
        if (IsReadyToClose(now))
        {
            FinalizeEncounter(CompletionTime(now));
        }
    }

    internal void FinalizeAt(DateTime timestamp) => FinalizeEncounter(timestamp);

    private void FinalizeCompletedEncounterAt(DateTime timestamp)
    {
        if (!IsFinalized && IsReadyToClose(timestamp))
        {
            FinalizeEncounter(CompletionTime(timestamp));
        }
    }

    internal DateTime CompletionTime(DateTime fallback) =>
        EndedAt ?? CompletionCandidateAt ?? _lastPresenceAt ?? LastDamageAt ?? fallback;

    internal DateTime? GetClosingTime(DateTime now) =>
        IsFinalized ? EndedAt : IsReadyToClose(now) ? CompletionTime(now) : null;

    private bool IsReadyToClose(DateTime now)
    {
        if (!StartedAt.HasValue || IsFinalized) return false;
        PruneMezHolds(now);
        if (HasMezHold()) return false;
        if (_activeHostileTargets.Count == 0 && CompletionCandidateAt is { } killed &&
            now - killed >= KillCompletionGrace)
            return true;
        if (_lastPresenceAt is { } presence && now - presence >= EncounterTimeout)
            return true;
        return false;
    }

    private bool HasMezHold() => _mezHeldUntil.Count > 0;

    private void PruneMezHolds(DateTime now)
    {
        if (_mezHeldUntil.Count == 0) return;
        List<string>? expired = null;
        foreach (var pair in _mezHeldUntil)
        {
            if (pair.Value > now) continue;
            expired ??= [];
            expired.Add(pair.Key);
        }

        if (expired is null) return;
        foreach (var name in expired)
            _mezHeldUntil.Remove(name);
    }

    public double GetElapsedSeconds(DateTime now)
    {
        if (!StartedAt.HasValue) return 0;
        var endpoint = IsFinalized
            ? EndedAt ?? LastDamageAt ?? StartedAt.Value
            : CompletionCandidateAt ?? now;
        return Math.Max(1, (endpoint - StartedAt.Value).TotalSeconds);
    }

    public long GetRollingDamageForOwner(string owner, bool includePets, DateTime now, TimeSpan window)
    {
        // Keep rolling DPS live through the kill-completion grace; only stop once finalized.
        if (IsFinalized) return 0;
        var cutoff = now - window;
        PruneRollingEvents(now);
        long total = 0;
        foreach (var item in _rollingEvents)
        {
            if (item.Timestamp <= cutoff) continue;
            if (item.Source.Equals(owner, StringComparison.OrdinalIgnoreCase) ||
                includePets && item.OwnerName?.Equals(owner, StringComparison.OrdinalIgnoreCase) == true)
                total += item.Amount;
        }
        return total;
    }

    public EncounterSnapshot? CreateSnapshot(DateTime now, GroupStateTracker? group = null)
    {
        if (!StartedAt.HasValue) return null;
        var end = IsFinalized ? EndedAt ?? LastDamageAt ?? StartedAt.Value : CompletionCandidateAt ?? now;
        return new EncounterSnapshot(StartedAt.Value, end,
            _combatants.Values.Concat(_retiredCombatants).Select(item => CloneCombatant(item, group)).ToArray(),
            _hostileTargets.OrderBy(name => name).ToArray());
    }

    public EncounterSnapshot? CreateSnapshotBeforeZoneChange(DateTime timestamp, string message,
        GroupStateTracker? group = null) =>
        ZoneLogMessage.IsEntrance(message) ? CreateSnapshot(CompletionTime(timestamp), group) : null;

    public void Reset()
    {
        _combatants.Clear();
        _retiredCombatants.Clear();
        _hostileTargets.Clear();
        _activeHostileTargets.Clear();
        _hostileSources.Clear();
        _pending.Clear();
        _rollingEvents.Clear();
        _pendingOutcomes.Clear();
        _mezHeldUntil.Clear();
        _explainedFirings.Clear();
        _lastPresenceAt = null;
        // Keep begin-casting records and special-attack names across fight boundaries
        // so a spell started before the next pull (or during the previous fight's idle)
        // is not tagged as a weapon proc on the first land.
        StartedAt = null;
        LastDamageAt = null;
        EndedAt = null;
        CompletionCandidateAt = null;
        IsFinalized = false;
    }

    private void ReplayPendingFor(string target, GroupStateTracker group)
    {
        if (_pending.Count == 0) return;
        foreach (var pending in _pending.Where(item =>
                     item.Target.Equals(target, StringComparison.OrdinalIgnoreCase) &&
                     !_hostileSources.Contains(item.Source) &&
                     group.IsConfirmedMemberOrPet(item.Source) &&
                     group.WasConfirmedMemberOrPetAt(item.Source, item.Timestamp)).ToArray())
        {
            AddDamage(pending, group);
            _pending.Remove(pending);
        }
    }

    private void AddDamage(DamageEvent damage, GroupStateTracker group)
    {
        _hostileTargets.Add(damage.Target);
        _activeHostileTargets.Add(damage.Target);
        _mezHeldUntil.Remove(damage.Target);
        TouchEncounter(damage.Timestamp);
        group.TryGetPetOwner(damage.Source, out var owner);
        var combatant = GetOrCreateCombatant(damage.Source, owner);

        _rollingEvents.Enqueue(new RollingDamageEvent(damage.Timestamp, damage.Source, combatant.OwnerName,
            damage.Amount));
        PruneRollingEvents(damage.Timestamp);

        combatant.Hits++;
        combatant.RecordHit(damage);
        var target = GetOrCreateTarget(combatant, damage.Target);
        target.RecordHit(damage);
        RecordDamageBySecond(combatant, target, damage.Timestamp, damage.Amount);

        var abilityName = AbilityListName(damage);
        var abilityKey = SpellNameNormalizer.GetFamilyName(abilityName);
        var isProc = damage.Category == DamageCategory.Spell && !TryConsumeMatchingCast(damage);
        RecordAbilityHit(GetOrCreateAbility(combatant.Abilities, abilityName, abilityKey), damage.Amount, isProc);
        RecordAbilityHit(GetOrCreateAbility(target.Abilities, abilityName, abilityKey), damage.Amount, isProc);

        ReplayPendingOutcomes(damage, group);
    }

    private void ReplayPendingOutcomes(DamageEvent confirmingDamage, GroupStateTracker group)
    {
        if (_pendingOutcomes.Count == 0) return;
        foreach (var outcome in _pendingOutcomes.Where(item =>
                     confirmingDamage.Timestamp - item.Timestamp <= PendingRetention &&
                     item.Timestamp <= confirmingDamage.Timestamp &&
                     item.Source.Equals(confirmingDamage.Source, StringComparison.OrdinalIgnoreCase) &&
                     (item.Target is null || item.Target.Equals(confirmingDamage.Target, StringComparison.OrdinalIgnoreCase)))
                 .ToArray())
        {
            AddOutcome(outcome, group);
            _pendingOutcomes.Remove(outcome);
        }
    }

    private void AddOutcome(CombatOutcomeEvent outcome, GroupStateTracker group)
    {
        group.TryGetPetOwner(outcome.Source, out var owner);
        var combatant = GetOrCreateCombatant(outcome.Source, owner);
        var target = outcome.Target is not null && outcome.Kind != CombatOutcomeKind.DefensiveSpellResist
            ? GetOrCreateTarget(combatant, outcome.Target)
            : null;

        switch (outcome.Kind)
        {
            case CombatOutcomeKind.MissedAttack:
            case CombatOutcomeKind.DefensiveDodge:
            case CombatOutcomeKind.DefensiveParry:
            case CombatOutcomeKind.DefensiveBlock:
            case CombatOutcomeKind.DefensiveRiposte:
            case CombatOutcomeKind.DefensiveAbsorb:
            case CombatOutcomeKind.DefensiveSpellAbsorb:
                combatant.Misses++;
                if (target is not null) target.Misses++;
                break;
            case CombatOutcomeKind.SpellFizzle:
                combatant.SpellFizzles++;
                if (target is not null) target.SpellFizzles++;
                ConsumeLatestCast(outcome.Source, outcome.Timestamp);
                break;
            case CombatOutcomeKind.SpellResist:
                combatant.SpellResists++;
                if (target is not null) target.SpellResists++;
                if (!ExplainSpellFiring(outcome.Source, outcome.Ability, outcome.Timestamp))
                    NoteUnexplainedSpellProc(combatant, target, outcome.Ability);
                break;
        }
    }

    private void AddStunOutcome(CombatOutcomeEvent outcome, GroupStateTracker group)
    {
        // A stun line carries no attacker, so it can annotate a fight that is already
        // running but must never open one or revive a finished one.
        if (!StartedAt.HasValue || IsFinalized) return;
        if (IsReadyToClose(outcome.Timestamp)) return;

        // A stun shortened by diminishing returns still landed, and melee stuns are
        // reported by the game only when they are shortened.
        if (outcome.Kind == CombatOutcomeKind.StunDiminished)
        {
            GetOrCreateCombatant(outcome.Source, null).StunsLanded++;
            return;
        }

        if (outcome.Target is not { } target) return;
        var targetIsFriendly = target.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) ||
                               group.IsConfirmedMemberOrPet(target);

        if (targetIsFriendly)
        {
            // Stun on a charm-shared name is usually the hostile; credit the recent caster.
            if (group.TryGetControlledPetOwner(target, out _) &&
                group.TryGetRecentEligibleCaster(outcome.Timestamp, out var stunCaster) &&
                stunCaster is not null)
            {
                group.TryGetPetOwner(stunCaster, out var stunCasterOwner);
                var combatant = GetOrCreateCombatant(stunCaster, stunCasterOwner);
                combatant.StunsLanded++;
                GetOrCreateTarget(combatant, target).StunsLanded++;
                return;
            }

            group.TryGetPetOwner(target, out var stunnedOwner);
            GetOrCreateCombatant(target, stunnedOwner).StunsTaken++;
            return;
        }

        if (!_hostileTargets.Contains(target) ||
            !group.TryGetRecentEligibleCaster(outcome.Timestamp, out var caster) || caster is null)
        {
            return;
        }

        group.TryGetPetOwner(caster, out var casterOwner);
        var attacker = GetOrCreateCombatant(caster, casterOwner);
        attacker.StunsLanded++;
        GetOrCreateTarget(attacker, target).StunsLanded++;
    }

    /// <summary>
    /// True when a group contributor damages/misses a name bound as a controlled pet.
    /// Often a same-named hostile rather than the pet itself. Source==target lines are
    /// handled separately (they never enter friendlyFire).
    /// </summary>
    private bool IsAmbiguousHostilePetNameHit(string source, string target, GroupStateTracker group)
    {
        if (source.Equals(target, StringComparison.OrdinalIgnoreCase)) return false;
        if (!group.TryGetControlledPetOwner(target, out _)) return false;
        return source.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase) ||
               group.IsConfirmedMemberOrPet(source);
    }

    private void AddIncomingDamage(DamageEvent damage, GroupStateTracker group, bool sourceIsHostile)
    {
        TouchEncounter(damage.Timestamp);
        group.TryGetPetOwner(damage.Target, out var owner);
        var defender = GetOrCreateCombatant(damage.Target, owner);

        var abilityName = AbilityListName(damage);
        var abilityKey = SpellNameNormalizer.GetFamilyName(abilityName);
        defender.Defense.RecordHit(damage);
        RecordAbilityHit(GetOrCreateAbility(defender.IncomingAbilities, abilityName, abilityKey), damage.Amount);
        if (sourceIsHostile)
        {
            var incoming = GetOrCreateIncomingSource(defender, damage.Source);
            incoming.Stats.RecordHit(damage);
            RecordAbilityHit(GetOrCreateAbility(incoming.Abilities, abilityName, abilityKey), damage.Amount);
        }
    }

    private static bool IsLocalCastFailure(string message) =>
        message.Equals("Your melody has been interrupted!", StringComparison.OrdinalIgnoreCase) ||
        (message.StartsWith("Your ", StringComparison.OrdinalIgnoreCase) &&
         (message.Contains(" spell fizzles!", StringComparison.OrdinalIgnoreCase) ||
          message.Contains(" spell is interrupted.", StringComparison.OrdinalIgnoreCase)));

    private bool TryConsumeMatchingCast(DamageEvent damage)
    {
        if (damage.Category == DamageCategory.DamageOverTime) return true;
        return ExplainSpellFiring(damage.Source, damage.Ability, damage.Timestamp);
    }

    private bool ExplainSpellFiring(string source, string ability, DateTime timestamp)
    {
        PrunePendingCasts(timestamp);
        var family = SpellNameNormalizer.GetFamilyName(ability);
        if (family.Length == 0) return false;
        var second = timestamp.Ticks / TimeSpan.TicksPerSecond;
        var firing = new ExplainedFiring(source, family, second);
        if (_explainedFirings.Contains(firing)) return true;

        for (var i = _pendingCasts.Count - 1; i >= 0; i--)
        {
            var cast = _pendingCasts[i];
            if (!cast.Source.Equals(source, StringComparison.OrdinalIgnoreCase)) continue;
            if (!cast.SpellFamily.Equals(family, StringComparison.OrdinalIgnoreCase)) continue;
            if (timestamp < cast.Timestamp) continue;
            if (timestamp - cast.Timestamp > CastMatchWindow) continue;
            _pendingCasts.RemoveAt(i);
            _explainedFirings.Add(firing);
            PruneExplainedFirings(second);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A resist with no matching begin-cast is a weapon/item proc only after that
    /// ability has already landed as unexplained spell damage this fight (Earthshaker
    /// Earthquake). Bard-song DoT resists and resist-only debuffs (Blade Dance) are not procs.
    /// </summary>
    private static void NoteUnexplainedSpellProc(CombatantAggregate combatant, TargetAggregate? target,
        string abilityName)
    {
        if (string.IsNullOrWhiteSpace(abilityName)) return;
        if (SpellDataCatalog.LooksLikeBardSongName(abilityName)) return;
        var key = SpellNameNormalizer.GetFamilyName(abilityName);
        if (!combatant.Abilities.TryGetValue(key, out var ability)) return;
        if (ability.ProcDamage <= 0) return;
        if (ability.Damage > ability.ProcDamage) return;
        ability.ProcHits++;
        if (target is not null) GetOrCreateAbility(target.Abilities, abilityName, key).ProcHits++;
    }

    private void ConsumeLatestCast(string source, DateTime timestamp)
    {
        PrunePendingCasts(timestamp);
        var index = _pendingCasts.FindLastIndex(cast =>
            cast.Source.Equals(source, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) _pendingCasts.RemoveAt(index);
    }

    private void PrunePendingCasts(DateTime now)
    {
        _pendingCasts.RemoveAll(cast => now - cast.Timestamp > CastMatchWindow);
    }

    private void PruneExplainedFirings(long currentSecond)
    {
        if (_explainedFirings.Count < 24) return;
        _explainedFirings.RemoveWhere(item => item.Second < currentSecond - 2);
    }

    private DamageEvent ApplyLocalSpecials(DamageEvent damage)
    {
        if (damage.Category != DamageCategory.Melee) return damage;
        if (!damage.Source.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase)) return damage;
        var named = _specials.Resolve(damage.Ability);
        return named.Equals(damage.Ability, StringComparison.OrdinalIgnoreCase)
            ? damage
            : damage with { Ability = named };
    }

    private CombatOutcomeEvent ApplyLocalSpecials(CombatOutcomeEvent outcome)
    {
        if (!outcome.Source.Equals(localPlayerName, StringComparison.OrdinalIgnoreCase)) return outcome;
        var named = _specials.Resolve(outcome.Ability);
        return named.Equals(outcome.Ability, StringComparison.OrdinalIgnoreCase)
            ? outcome
            : outcome with { Ability = named };
    }

    private static string AbilityListName(DamageEvent damage) =>
        string.IsNullOrWhiteSpace(damage.AbilityRow) ? damage.Ability : damage.AbilityRow;

    private static AbilityAggregate GetOrCreateAbility(Dictionary<string, AbilityAggregate> abilities,
        string abilityName, string? key = null)
    {
        key ??= SpellNameNormalizer.GetFamilyName(abilityName);
        if (!abilities.TryGetValue(key, out var ability))
        {
            ability = new AbilityAggregate(abilityName);
            abilities[key] = ability;
        }
        else
        {
            ability.PreferDisplayName(abilityName);
        }

        return ability;
    }

    private static void RecordAbilityHit(AbilityAggregate ability, int amount, bool isProc = false)
    {
        ability.Damage += amount;
        ability.Hits++;
        if (!isProc) return;
        ability.ProcHits++;
        ability.ProcDamage += amount;
    }

    private static TargetAggregate GetOrCreateTarget(CombatantAggregate combatant, string name)
    {
        if (!combatant.Targets.TryGetValue(name, out var target))
            combatant.Targets[name] = target = new TargetAggregate(name);
        return target;
    }

    private static IncomingSourceAggregate GetOrCreateIncomingSource(CombatantAggregate defender, string name)
    {
        if (!defender.IncomingSources.TryGetValue(name, out var incoming))
            defender.IncomingSources[name] = incoming = new IncomingSourceAggregate();
        return incoming;
    }

    private void AddDefensiveOutcome(string defenderName, CombatOutcomeEvent outcome, GroupStateTracker group,
        bool sourceIsHostile)
    {
        group.TryGetPetOwner(defenderName, out var owner);
        var defender = GetOrCreateCombatant(defenderName, owner);
        defender.Defense.RecordOutcome(outcome.Kind);
        if (sourceIsHostile && outcome.Kind is
            (CombatOutcomeKind.DefensiveDodge or CombatOutcomeKind.DefensiveParry or CombatOutcomeKind.DefensiveBlock or
             CombatOutcomeKind.DefensiveRiposte or CombatOutcomeKind.DefensiveAbsorb or
             CombatOutcomeKind.DefensiveSpellAbsorb or CombatOutcomeKind.DefensiveSpellResist or
             CombatOutcomeKind.MissedAttack))
        {
            GetOrCreateIncomingSource(defender, outcome.Source).Stats.RecordOutcome(outcome.Kind);
        }
    }

    private void TouchEncounter(DateTime timestamp)
    {
        CompletionCandidateAt = null;
        if (StartedAt is { } start && timestamp < start)
        {
            var newOrigin = WholeSecond(timestamp);
            var shift = (int)(WholeSecond(start) - newOrigin);
            if (shift > 0)
            {
                var leadingZeros = new long[shift];
                foreach (var combatant in _combatants.Values.Concat(_retiredCombatants))
                {
                    if (combatant.DamageBySecond.Count > 0)
                        combatant.DamageBySecond.InsertRange(0, leadingZeros);
                    combatant.TimelineStartSecond = newOrigin;
                }
            }
            StartedAt = timestamp;
        }
        LastDamageAt = !LastDamageAt.HasValue || timestamp > LastDamageAt ? timestamp : LastDamageAt;
        TouchPresence(timestamp);
    }

    private void TouchPresence(DateTime timestamp)
    {
        _lastPresenceAt = !_lastPresenceAt.HasValue || timestamp > _lastPresenceAt
            ? timestamp
            : _lastPresenceAt;
        if (!StartedAt.HasValue)
        {
            StartedAt = timestamp;
            var origin = WholeSecond(timestamp);
            // Friendly outcomes can create a defense-only row before any mob
            // engages. Give those rows the origin of the eventual pull as well.
            foreach (var combatant in _combatants.Values.Concat(_retiredCombatants))
                combatant.TimelineStartSecond = origin;
        }
    }

    private static long WholeSecond(DateTime timestamp) => timestamp.Ticks / TimeSpan.TicksPerSecond;

    private static void RecordDamageBySecond(CombatantAggregate combatant, TargetAggregate target,
        DateTime timestamp, int amount)
    {
        if (amount <= 0) return;
        var bucket = WholeSecond(timestamp);
        var second = (int)(bucket - combatant.TimelineStartSecond);
        while (combatant.DamageBySecond.Count <= second)
            combatant.DamageBySecond.Add(0);
        combatant.DamageBySecond[second] += amount;
        target.DamageBuckets[bucket] = target.DamageBuckets.GetValueOrDefault(bucket) + amount;
    }

    private CombatantAggregate GetOrCreateCombatant(string name, string? owner)
    {
        if (_combatants.TryGetValue(name, out var combatant))
        {
            if (!string.IsNullOrWhiteSpace(owner)) combatant.OwnerName = owner;
            return combatant;
        }

        combatant = ReactivateRetiredCombatant(name, owner) ?? new CombatantAggregate(name)
        {
            OwnerName = owner,
            TimelineStartSecond = StartedAt is { } start ? WholeSecond(start) : 0
        };
        _combatants[name] = combatant;
        return combatant;
    }

    private CombatantAggregate? ReactivateRetiredCombatant(string name, string? owner)
    {
        var combatant = _retiredCombatants.LastOrDefault(item =>
            item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.OwnerName, owner, StringComparison.OrdinalIgnoreCase));
        if (combatant is null) return null;
        _retiredCombatants.Remove(combatant);
        _combatants[name] = combatant;
        return combatant;
    }

    private void RetireCombatant(string name)
    {
        if (!_combatants.Remove(name, out var combatant)) return;
        _retiredCombatants.Add(combatant);
    }

    private void PruneRollingEvents(DateTime now)
    {
        var cutoff = now - RollingRetention;
        while (_rollingEvents.TryPeek(out var oldest) && oldest.Timestamp <= cutoff)
        {
            _rollingEvents.Dequeue();
        }
    }

    private void FinalizeEncounter(DateTime timestamp)
    {
        if (!StartedAt.HasValue || IsFinalized) return;
        IsFinalized = true;
        EndedAt = timestamp < StartedAt.Value ? LastDamageAt : timestamp;
        _mezHeldUntil.Clear();
    }

    private static CombatantAggregate CloneCombatant(CombatantAggregate source, GroupStateTracker? group)
    {
        var owner = source.OwnerName;
        if (string.IsNullOrWhiteSpace(owner) && group is not null &&
            group.TryGetPetOwner(source.Name, out var inferred) &&
            !source.Name.Equals(inferred, StringComparison.OrdinalIgnoreCase))
        {
            owner = inferred;
        }

        var clone = new CombatantAggregate(source.Name)
        {
            OwnerName = owner,
            Hits = source.Hits,
            TimelineStartSecond = source.TimelineStartSecond,
            Defense = source.Defense,
            StunsTaken = source.StunsTaken,
            Healing = source.Healing,
            PotentialHealing = source.PotentialHealing,
            DirectHeals = source.DirectHeals,
            HealOverTimeTicks = source.HealOverTimeTicks,
            CriticalHeals = source.CriticalHeals
        };
        source.CopyTotalsTo(clone);
        clone.DamageBySecond.AddRange(source.DamageBySecond);
        CloneAbilities(source.Abilities, clone.Abilities);
        CloneAbilities(source.IncomingAbilities, clone.IncomingAbilities);
        CloneAbilities(source.HealingAbilities, clone.HealingAbilities);
        foreach (var (name, target) in source.Targets)
        {
            var targetClone = new TargetAggregate(target.Name);
            target.CopyTotalsTo(targetClone);
            CloneAbilities(target.Abilities, targetClone.Abilities);
            foreach (var bucket in target.DamageBuckets) targetClone.DamageBuckets.Add(bucket.Key, bucket.Value);
            clone.Targets.Add(name, targetClone);
        }
        foreach (var (name, incoming) in source.IncomingSources)
        {
            var incomingClone = new IncomingSourceAggregate { Stats = incoming.Stats };
            CloneAbilities(incoming.Abilities, incomingClone.Abilities);
            clone.IncomingSources.Add(name, incomingClone);
        }
        return clone;
    }

    private static void CloneAbilities(Dictionary<string, AbilityAggregate> source,
        Dictionary<string, AbilityAggregate> destination)
    {
        foreach (var (key, ability) in source)
            destination.Add(key, CloneAbility(ability));
    }

    private static AbilityAggregate CloneAbility(AbilityAggregate source) => new(source.Name)
    {
        Damage = source.Damage,
        Hits = source.Hits,
        ProcHits = source.ProcHits,
        ProcDamage = source.ProcDamage
    };
}
