namespace EQLDamageMeter.Services;

public static class FightStats
{
    public const string WholePull = "Whole pull";
    internal const string PetDamageAbilityName = "PET DMG";

    public static List<long> SumDamageBySecond(IEnumerable<IReadOnlyList<long>> series)
    {
        var totals = new List<long>();
        foreach (var row in series)
        {
            for (var i = 0; i < row.Count; i++)
            {
                if (i == totals.Count) totals.Add(0);
                totals[i] += row[i];
            }
        }

        return totals;
    }

    public static string FormatRecentAverage(IReadOnlyList<double> newestFirst)
    {
        if (newestFirst.Count == 0) return "Avg of last 10: —";
        var take = Math.Min(10, newestFirst.Count);
        double sum = 0;
        for (var i = 0; i < take; i++) sum += newestFirst[i];
        var label = take == 10 ? "last 10" : $"last {take}";
        return $"Avg of {label}: {sum / take:N0} DPS";
    }

    internal static long GetCharacterDamage(IEnumerable<CombatantAggregate> combatants,
        string characterName, bool combinePetDamage, Func<CombatantAggregate, string?>? resolveLiveOwner = null) =>
        combatants.Where(actor =>
            string.Equals(actor.Name, characterName, StringComparison.OrdinalIgnoreCase) ||
            (combinePetDamage && string.Equals(resolveLiveOwner is null ? actor.OwnerName : resolveLiveOwner(actor),
                characterName, StringComparison.OrdinalIgnoreCase)))
            .Sum(actor => actor.Damage);

    public static CombatantAggregate[] CombinePetAggregates(CombatantAggregate[] combatants)
    {
        if (!combatants.Any(item => !string.IsNullOrWhiteSpace(item.OwnerName))) return combatants;

        var owners = combatants.Where(item => string.IsNullOrWhiteSpace(item.OwnerName))
            .ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);
        var petsByOwner = combatants.Where(item => !string.IsNullOrWhiteSpace(item.OwnerName))
            .ToLookup(item => item.OwnerName!, StringComparer.OrdinalIgnoreCase);
        foreach (var pets in petsByOwner)
        {
            if (!owners.ContainsKey(pets.Key)) owners.Add(pets.Key, new CombatantAggregate(pets.Key));
        }

        return owners.Values.Select(owner =>
        {
            if (!petsByOwner.Contains(owner.Name)) return owner;

            var combined = new CombatantAggregate(owner.Name);
            Accumulate(combined, owner);
            MergeAbilities(combined.Abilities, owner.Abilities.Values);
            combined.OwnerDamageBySecond.AddRange(owner.DamageBySecond);

            var petSummary = new AbilityAggregate(PetDamageAbilityName);
            foreach (var pet in petsByOwner[owner.Name])
            {
                Accumulate(combined, pet);
                if (pet.Damage > 0) combined.CombinedPets.Add((pet.Name, pet.Damage));
                petSummary.Damage += pet.Damage;
                MergeAbilities(petSummary.Children, pet.Abilities.Values);
                AddDamageBySecond(combined.PetDamageBySecond, pet.DamageBySecond);
            }
            if (petSummary.Damage > 0 || petSummary.Children.Values.Any(item => item.ProcHits > 0))
                combined.Abilities[petSummary.Name] = petSummary;

            AddDamageBySecond(combined.DamageBySecond, combined.OwnerDamageBySecond);
            AddDamageBySecond(combined.DamageBySecond, combined.PetDamageBySecond);
            return combined;
        }).ToArray();
    }

    private static void Accumulate(CombatantAggregate combined, CombatantAggregate actor)
    {
        combined.Damage += actor.Damage;
        combined.Hits += actor.Hits;
        combined.MeleeHits += actor.MeleeHits;
        combined.SpellHits += actor.SpellHits;
        combined.MeleeCriticalHits += actor.MeleeCriticalHits;
        combined.SpellCriticalHits += actor.SpellCriticalHits;
        combined.MeleeDamage += actor.MeleeDamage;
        if (actor.MeleeHitMin > 0 && (combined.MeleeHitMin == 0 || actor.MeleeHitMin < combined.MeleeHitMin))
            combined.MeleeHitMin = actor.MeleeHitMin;
        combined.MeleeHitMax = Math.Max(combined.MeleeHitMax, actor.MeleeHitMax);
        combined.Misses += actor.Misses;
        combined.SpellFizzles += actor.SpellFizzles;
        combined.SpellResists += actor.SpellResists;
        combined.DamageTaken += actor.DamageTaken;
        combined.IncomingHits += actor.IncomingHits;
        combined.IncomingMeleeHits += actor.IncomingMeleeHits;
        combined.IncomingMisses += actor.IncomingMisses;
        combined.Dodges += actor.Dodges;
        combined.Parries += actor.Parries;
        combined.Blocks += actor.Blocks;
        combined.Ripostes += actor.Ripostes;
        combined.Absorbed += actor.Absorbed;
        combined.SpellAbsorbs += actor.SpellAbsorbs;
        combined.IncomingSpellResists += actor.IncomingSpellResists;
        combined.StunsLanded += actor.StunsLanded;
        combined.StunsTaken += actor.StunsTaken;
        combined.Healing += actor.Healing;
        combined.PotentialHealing += actor.PotentialHealing;
        combined.DirectHeals += actor.DirectHeals;
        combined.HealOverTimeTicks += actor.HealOverTimeTicks;
        combined.CriticalHeals += actor.CriticalHeals;
        MergeAbilities(combined.IncomingAbilities, actor.IncomingAbilities.Values);
        MergeAbilities(combined.HealingAbilities, actor.HealingAbilities.Values);
    }

    private static void MergeAbilities(Dictionary<string, AbilityAggregate> destination,
        IEnumerable<AbilityAggregate> abilities)
    {
        foreach (var ability in abilities)
        {
            var key = SpellNameNormalizer.GetFamilyName(ability.Name);
            if (!destination.TryGetValue(key, out var aggregate))
                destination[key] = aggregate = new AbilityAggregate(ability.Name);
            else
                aggregate.PreferDisplayName(ability.Name);
            aggregate.Damage += ability.Damage;
            aggregate.Hits += ability.Hits;
            aggregate.ProcHits += ability.ProcHits;
            aggregate.ProcDamage += ability.ProcDamage;
        }
    }

    private static void AddDamageBySecond(List<long> destination, IReadOnlyList<long> source)
    {
        while (destination.Count < source.Count) destination.Add(0);
        for (var i = 0; i < source.Count; i++) destination[i] += source[i];
    }
}

public sealed record FightTargetOption(string? EnemyName)
{
    public static FightTargetOption WholePull { get; } = new(EnemyName: null);
    public string Label => EnemyName ?? FightStats.WholePull;
}

public static class EncounterSplit
{
    public static string[] EnemyNames(IEnumerable<CombatantAggregate> sources) =>
        sources.SelectMany(source => source.Targets.Keys.Concat(source.IncomingSources.Keys))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public static CombatantAggregate[] Project(IEnumerable<CombatantAggregate> sources, string enemy) =>
        sources.Where(source => source.Targets.ContainsKey(enemy) || source.IncomingSources.ContainsKey(enemy))
            .Select(source => ForEnemy(source, enemy))
            .ToArray();

    public static CombatantAggregate ForEnemy(CombatantAggregate source, string enemy)
    {
        var projected = new CombatantAggregate(source.Name)
        {
            OwnerName = source.OwnerName
        };
        if (source.IncomingSources.TryGetValue(enemy, out var incoming))
        {
            projected.Defense = incoming.Stats;
            foreach (var ability in incoming.Abilities)
                projected.IncomingAbilities.Add(ability.Key, ability.Value);
        }

        if (!source.Targets.TryGetValue(enemy, out var slice)) return projected;
        slice.CopyTotalsTo(projected);
        foreach (var (key, ability) in slice.Abilities)
        {
            projected.Abilities.Add(key, ability);
            projected.Hits += ability.Hits;
        }
        foreach (var (bucket, damage) in slice.DamageBuckets)
        {
            var second = (int)(bucket - source.TimelineStartSecond);
            while (projected.DamageBySecond.Count <= second) projected.DamageBySecond.Add(0);
            projected.DamageBySecond[second] = damage;
        }

        return projected;
    }
}
