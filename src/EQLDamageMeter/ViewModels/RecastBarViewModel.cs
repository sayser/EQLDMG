using EQLDamageMeter.Services;

namespace EQLDamageMeter.ViewModels;

public sealed class RecastBarViewModel : ObservableObject
{
    private string _caption = "";
    private double _barWidth;

    public string SpellName { get; private set; } = "";

    public string Caption
    {
        get => _caption;
        private set => SetProperty(ref _caption, value);
    }

    public double BarWidth
    {
        get => _barWidth;
        private set => SetProperty(ref _barWidth, value);
    }

    public void Apply(RecastBar bar, DateTime now)
    {
        SpellName = bar.SpellName;
        var remaining = bar.RemainingSeconds(now);
        Caption = $"{bar.SpellName}  {remaining:0.0}s";
        BarWidth = 260d * remaining / bar.TotalSeconds;
    }
}
