using System.Windows;
using System.Windows.Controls;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Controls;

public partial class RaidTrackerPanel : UserControl
{
    public RaidTrackerPanel() => InitializeComponent();

    private void ToggleAll_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is RaidTrackerViewModel viewModel)
            viewModel.ToggleAll();
    }
}
