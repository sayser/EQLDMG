using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using EQLDamageMeter.ViewModels;

namespace EQLDamageMeter.Controls;

public partial class ReincarnationPanel : UserControl
{
    public ReincarnationPanel() => InitializeComponent();

    private void RetrySave_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ReincarnationViewModel viewModel) viewModel.Flush();
    }

    private void OpenReference_Click(object sender, RoutedEventArgs e)
    {
        const string url = "https://eqlwiki.com/Alternate_Advancement#Special_AAs";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Win32Exception)
        {
            MessageBox.Show($"Open this address in your browser:\n{url}", "Reincarnation AA reference");
        }
    }
}
