using System.Globalization;
using System.Windows.Media;
using EQLDamageMeter.Services;

namespace EQLDamageMeter.ViewModels;

public sealed record DpsOverlayDamageRow(string Name, long Damage, string DpsText, double Share,
    ImageSource? Icon, bool IsPet)
{
    public string DamageText => Damage.ToString("N0", CultureInfo.CurrentCulture);

    public static DpsOverlayDamageRow[] Create(CombatantAggregate actor, double seconds, bool warmingUp,
        Func<string, ImageSource> getAbilityIcon)
    {
        string Dps(long damage) => warmingUp ? "—" :
            (damage / Math.Max(1, seconds)).ToString("N1", CultureInfo.CurrentCulture);
        double ShareOfTotal(long damage) => damage * 100d / Math.Max(1, actor.Damage);

        var abilities = actor.Abilities.Values
            .Where(item => item.Damage > 0 && item.Name != FightStats.PetDamageAbilityName)
            .Select(item => new DpsOverlayDamageRow(item.Name, item.Damage, Dps(item.Damage),
                ShareOfTotal(item.Damage), getAbilityIcon(item.Name), IsPet: false));
        var pets = actor.CombinedPets
            // Same display name can have several ownership segments in a pull.
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var damage = group.Sum(item => item.Damage);
                return new DpsOverlayDamageRow(group.Key, damage, Dps(damage), ShareOfTotal(damage),
                    Icon: null, IsPet: true);
            });

        return abilities.Concat(pets)
            .OrderByDescending(item => item.Damage)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
