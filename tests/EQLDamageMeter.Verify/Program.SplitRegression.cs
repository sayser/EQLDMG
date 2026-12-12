using System.Globalization;
using EQLDamageMeter.Models;
using EQLDamageMeter.Services;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Verify;

internal static partial class Program
{
    private static void RunSplitRegressionTests()
    {
        const string owner = "Sayser";
        const string pet = "Sayser's pet";
        const string ally = "Alice";
        const string rat = "a rat";
        const string bat = "a bat";
        const string mole = "a mole";
        const string beetle = "a beetle";
        var start = new DateTime(2026, 12, 9, 12, 0, 0);
        var group = new GroupStateTracker(owner);
        group.Process("You have joined the group.", start);
        group.Process("Alice has joined the group.", start);
        group.Process("Bob has joined the group.", start);
        var afterFriendlyMiss = new EncounterTracker(owner);
        afterFriendlyMiss.ProcessOutcome(new CombatOutcomeEvent(start, ally, "Bob", "Slash",
            CombatOutcomeKind.MissedAttack), group);
        afterFriendlyMiss.Process(new DamageEvent(start.AddSeconds(1), "Bob", rat, 10, "Slash",
            DamageCategory.Melee, false), group);
        Check("A defense row created before the pull uses the first hit's timeline origin",
            afterFriendlyMiss.Combatants.Single(row => row.Name == "Bob").DamageBySecond.SequenceEqual([10L]));
        var tracker = new EncounterTracker(owner);

        void Hit(int second, string actor, string target, int amount, string ability = "Slash",
            DamageCategory category = DamageCategory.Melee, bool critical = false) =>
            tracker.Process(new DamageEvent(start.AddSeconds(second), actor, target, amount,
                ability, category, critical), group);
        void Outcome(int second, string actor, string? target, CombatOutcomeKind kind, string ability = "Slash") =>
            tracker.ProcessOutcome(new CombatOutcomeEvent(start.AddSeconds(second), actor, target, ability, kind), group);

        Hit(0, owner, rat, 80, critical: true);
        Hit(1, owner, bat, 200);
        Hit(2, owner, rat, 20);
        Hit(3, owner, rat, 30, "Earthquake", DamageCategory.Spell, critical: true);
        Outcome(4, owner, rat, CombatOutcomeKind.SpellResist, "Earthquake");
        Outcome(4, owner, bat, CombatOutcomeKind.SpellResist, "Earthquake");
        tracker.ProcessMessage(start.AddSeconds(4), "You begin casting Flame.");
        Hit(5, owner, bat, 40, "Flame", DamageCategory.Spell);
        Hit(5, pet, rat, 10, "Bite");
        Hit(6, rat, ally, 15, "Bite");
        Hit(6, rat, owner, 25, "Claw");
        Hit(6, bat, owner, 90, "Gust", DamageCategory.Spell);
        Hit(6, bat, pet, 100, "Gust", DamageCategory.Spell);
        Hit(6, LogLineParser.UnattributedNonMeleeSource, owner, 5, "Non-melee", DamageCategory.Spell);
        Outcome(7, owner, rat, CombatOutcomeKind.MissedAttack);
        Outcome(7, owner, null, CombatOutcomeKind.SpellFizzle, "Ice");
        Outcome(7, string.Empty, owner, CombatOutcomeKind.StunApplied, "Stun");
        Outcome(7, owner, null, CombatOutcomeKind.StunDiminished, "Stun");
        Outcome(7, rat, owner, CombatOutcomeKind.DefensiveParry);
        Outcome(7, rat, pet, CombatOutcomeKind.DefensiveDodge);
        Outcome(7, bat, owner, CombatOutcomeKind.DefensiveSpellResist);
        Outcome(7, beetle, ally, CombatOutcomeKind.MissedAttack);
        tracker.ProcessHealing(new HealingEvent(start.AddSeconds(8), owner, ally, 70, 100, "Heal", false, true), group);
        Hit(9, pet, mole, 65, "Bite");

        var raw = tracker.CreateCombatantArray();
        var wholeOwner = raw.Single(row => row.Name == owner);
        var ratRows = EncounterSplit.Project(raw, "A RAT");
        var ownerOnRat = ratRows.Single(row => row.Name == owner);
        Check("Enemy splits count only their landed hits and criticals",
            ownerOnRat.Damage == 130 && ownerOnRat.Hits == 3 && ownerOnRat.MeleeHits == 2 &&
            ownerOnRat.MeleeDamage == 100 && ownerOnRat.MeleeHitMin == 20 && ownerOnRat.MeleeHitMax == 80 &&
            ownerOnRat.SpellHits == 1 && ownerOnRat.MeleeCriticalHits == 1 && ownerOnRat.SpellCriticalHits == 1 &&
            ownerOnRat.Misses == 1 && ownerOnRat.SpellResists == 1);
        var batOwner = EncounterSplit.ForEnemy(wholeOwner, bat);
        Check("Enemy splits distinguish cast damage from a proc and keep attributed resist attempts",
            ownerOnRat.Abilities["Earthquake"] is { Hits: 1, ProcHits: 2, ProcDamage: 30 } &&
            batOwner.Abilities["Earthquake"] is { Hits: 0, ProcHits: 1, ProcDamage: 0 } &&
            batOwner.Abilities["Flame"] is { Hits: 1, ProcHits: 0 } &&
            wholeOwner.Abilities["Earthquake"] is { Hits: 1, ProcHits: 3, ProcDamage: 30 });
        Check("Enemy splits exclude other sources and unattributed incoming damage",
            ownerOnRat.DamageTaken == 25 && ownerOnRat.IncomingHits == 1 && ownerOnRat.IncomingMeleeHits == 1 &&
            ownerOnRat.Parries == 1 && ownerOnRat.IncomingSpellResists == 0 &&
            ownerOnRat.IncomingAbilities.Count == 1 && ownerOnRat.IncomingAbilities["Claw"].Damage == 25 &&
            batOwner.DamageTaken == 90 && batOwner.IncomingMeleeHits == 0 && batOwner.Parries == 0 &&
            batOwner.IncomingSpellResists == 1 && wholeOwner.DamageTaken == 120);
        Check("Enemy splits keep defense-only and miss-only contributors",
            ratRows.Single(row => row.Name == ally) is { Damage: 0, DamageTaken: 15 } &&
            EncounterSplit.Project(raw, beetle).Single() is { Name: ally, Damage: 0, IncomingMisses: 1 } &&
            EncounterSplit.EnemyNames(raw).SequenceEqual([bat, beetle, mole, rat]));
        Check("Enemy splits do not claim whole-pull healing, untargeted fizzles or unidentified stuns",
            ownerOnRat.Healing == 0 && ownerOnRat.HealingAbilities.Count == 0 && ownerOnRat.SpellFizzles == 0 &&
            ownerOnRat.StunsTaken == 0 && ownerOnRat.StunsLanded == 0 &&
            wholeOwner is { Healing: 70, PotentialHealing: 100, CriticalHeals: 1, SpellFizzles: 1,
                StunsTaken: 1, StunsLanded: 1 });
        Check("Enemy timelines retain pull-relative timing",
            ownerOnRat.DamageBySecond.SequenceEqual([80L, 0L, 20L, 30L]) &&
            FightStats.SumDamageBySecond(ratRows.Select(row => (IReadOnlyList<long>)row.DamageBySecond))
                .SequenceEqual([80L, 0L, 20L, 30L, 0L, 10L]));

        var splitOwner = FightStats.CombinePetAggregates(ratRows).Single(row => row.Name == owner);
        var combinedWhole = FightStats.CombinePetAggregates(raw).Single(row => row.Name == owner);
        Check("Combining pets preserves enemy slices and the pet damage breakdown",
            splitOwner is { Damage: 140, DamageTaken: 25, Parries: 1, Dodges: 1, MeleeHitMin: 10, Hits: 4 } &&
            splitOwner.Abilities["PET DMG"].Children["Bite"].Damage == 10 &&
            splitOwner.OwnerDamageBySecond.SequenceEqual([80L, 0L, 20L, 30L]) &&
            splitOwner.PetDamageBySecond.SequenceEqual([0L, 0L, 0L, 0L, 0L, 10L]) &&
            combinedWhole is { Damage: 445, DamageTaken: 220, Healing: 70 } &&
            combinedWhole.Abilities["PET DMG"].Children["Bite"].Damage == 75 &&
            combinedWhole.DamageBySecond.SequenceEqual([80L, 200L, 20L, 30L, 0L, 50L, 0L, 0L, 0L, 65L]));
        var overlay = OverlayRows(splitOwner);
        Check("Overlay keeps named pet damage separate from ranked owner abilities without double-counting",
            overlay.Select(row => row.Name).SequenceEqual(["Slash", "Earthquake", pet]) &&
            overlay.Sum(row => row.Damage) == splitOwner.Damage &&
            Math.Abs(overlay.Sum(row => row.Share) - 100d) < .001 &&
            overlay[^1].IsPet && overlay[^1].Icon is null &&
            overlay[0].Icon is not null && overlay[0].DpsText == 10d.ToString("N1", CultureInfo.CurrentCulture));
        Check("Overlay obeys the pet merge toggle and hides non-damaging attempts",
            OverlayRows(ownerOnRat).All(row => !row.IsPet) &&
            OverlayRows(ratRows.Single(row => row.Name == pet)).Single() is { Name: "Bite", IsPet: false } &&
            OverlayRows(batOwner).All(row => row.Name != "Earthquake") &&
            DpsOverlayDamageRow.Create(splitOwner, 1, true, _ => SpellIconAtlas.GenericIcon)
                .All(row => row.DpsText == "—"));
        var petOnly = FightStats.CombinePetAggregates(EncounterSplit.Project(raw, mole)).Single();
        Check("Overlay credits a pet-only fight slice to its owner",
            OverlayRows(petOnly).Single() is { Name: pet, Damage: 65, IsPet: true });
        var rowVm = new CombatantViewModel();
        rowVm.ApplySummary(petOnly, 13, false, 1, timelineLength: 14);
        Check("Pet-only owner graphs do not draw the same damage on both series",
            rowVm.DpsTimeline.Length == 0 && rowVm.PetDpsTimeline.Length == 14 &&
            rowVm.PetDpsTimeline.Take(9).All(point => point == 0) && rowVm.PetDpsTimeline[9] == 13 &&
            rowVm.DpsText == 5d.ToString("N1", CultureInfo.CurrentCulture));
        Check("A split graph can span the whole pull and decay in inactive seconds",
            CombatantViewModel.BuildDpsTimeline([50L], 7).SequenceEqual([10d, 10d, 10d, 10d, 10d, 0d, 0d]));

        var snapshot = tracker.CreateSnapshot(start.AddSeconds(13), group)!;
        Hit(10, pet, rat, 100, "Bite");
        Hit(10, rat, owner, 30, "Claw");
        var archivedOwner = FightStats.CombinePetAggregates(EncounterSplit.Project(snapshot.Combatants, rat))
            .Single(row => row.Name == owner);
        Check("Archived splits retain their own damage, incoming abilities and pet timelines",
            snapshot.EndedAt - snapshot.StartedAt == TimeSpan.FromSeconds(13) &&
            archivedOwner is { Damage: 140, DamageTaken: 25 } &&
            archivedOwner.IncomingAbilities["Claw"].Damage == 25 &&
            archivedOwner.Abilities["PET DMG"].Children["Bite"].Damage == 10 &&
            archivedOwner.PetDamageBySecond.SequenceEqual([0L, 0L, 0L, 0L, 0L, 10L]));
        Check("Overlay history shows the saved pet damage, not the current pet damage",
            OverlayRows(archivedOwner).Single(row => row.IsPet).Damage == 10);

        var petOnlySnapshot = new EncounterSnapshot(start, start.AddSeconds(5),
        [
            new CombatantAggregate(pet) { OwnerName = "sayser", Damage = 100 },
            new CombatantAggregate("Alice's pet") { OwnerName = ally, Damage = 500 }
        ], [rat]);
        var petOnlyCard = EncounterHistoryViewModel.CreateArchived(petOnlySnapshot, "GROUP", owner, combinePetDamage: true);
        var mixedCard = EncounterHistoryViewModel.CreateArchived(snapshot, "GROUP", owner);
        Check("A combined archived card includes a player's pet even if the player dealt no damage",
            petOnlyCard is { Damage: 100, Dps: 20 } && mixedCard.Damage == 370);
        petOnlyCard.UpdateArchivedDamage(false);
        mixedCard.UpdateArchivedDamage(true);
        Check("Changing the pet setting recalculates past DPS from frozen per-owner totals",
            petOnlyCard is { Damage: 0, Dps: 0 } && mixedCard.Damage == 445);
        petOnlyCard.UpdateArchivedDamage(true);
        Check("Recent average can include pet-only archived DPS and excludes other players' pets",
            FightStats.FormatRecentAverage([petOnlyCard.Dps, mixedCard.Dps]) ==
            $"Avg of last 2: {(20 + 445d / 13) / 2:N0} DPS" &&
            petOnlySnapshot.Combatants.Select(row => row.Damage).SequenceEqual([100L, 500L]));

        var multiplePets = FightStats.CombinePetAggregates(
        [
            new CombatantAggregate(owner),
            new CombatantAggregate("First pet") { OwnerName = owner, Damage = 40 },
            new CombatantAggregate("FIRST PET") { OwnerName = owner, Damage = 10 },
            new CombatantAggregate("Second pet") { OwnerName = owner, Damage = 20 }
        ]).Single();
        Check("Overlay shows each combined pet once, with all of its ownership segments",
            OverlayRows(multiplePets) is
            [
                { Name: "First pet", Damage: 50, IsPet: true },
                { Name: "Second pet", Damage: 20, IsPet: true }
            ]);

        // A pending hit can be credited after another target already established the
        // pull start. It must move the time origin for existing actors as well.
        tracker.Reset();
        Hit(1, "Scout", rat, 11);
        Hit(2, owner, bat, 20);
        group.KnownMembers.Add("Scout");
        Hit(4, owner, rat, 40);
        raw = tracker.CreateCombatantArray();
        Check("Replayed group damage rebases both timelines without moving other attacks",
            tracker.StartedAt == start.AddSeconds(1) &&
            raw.Single(row => row.Name == owner).DamageBySecond.SequenceEqual([0L, 20L, 0L, 40L]) &&
            FightStats.SumDamageBySecond(EncounterSplit.Project(raw, rat)
                .Select(row => (IReadOnlyList<long>)row.DamageBySecond)).SequenceEqual([11L, 0L, 0L, 40L]));

        tracker.Reset();
        Hit(0, rat, owner, 9);
        group.Process("You begin casting Charm.", start.AddSeconds(1));
        tracker.ApplyGroupChange(group.Process("a rat has been charmed.", start.AddSeconds(2)), start.AddSeconds(2));
        Hit(3, rat, bat, 20, "Bite");
        var afterCharm = tracker.CreateCombatantArray();
        Check("A charmed name keeps its earlier incoming slice and its later pet damage separate",
            EncounterSplit.Project(afterCharm, rat).Single() is { Name: owner, DamageTaken: 9, Damage: 0 } &&
            FightStats.CombinePetAggregates(EncounterSplit.Project(afterCharm, bat)).Single()
                is { Name: owner, Damage: 20, DamageTaken: 0 });

        tracker.Reset();
        Outcome(0, beetle, ally, CombatOutcomeKind.MissedAttack);
        tracker.FinalizeIfInactive(start + tracker.EncounterTimeout);
        var defenseOnly = tracker.CreateSnapshot(start.AddMinutes(2))!;
        Check("A defense-only encounter can finalize and retain its enemy in history",
            tracker.IsFinalized && defenseOnly.EndedAt == start &&
            EncounterSplit.Project(defenseOnly.Combatants, beetle).Single() is { Name: ally, IncomingMisses: 1 });

        static DpsOverlayDamageRow[] OverlayRows(CombatantAggregate actor) =>
            DpsOverlayDamageRow.Create(actor, 10, false, _ => SpellIconAtlas.GenericIcon);
    }
}
