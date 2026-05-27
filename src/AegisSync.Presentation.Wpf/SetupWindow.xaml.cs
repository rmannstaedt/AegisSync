using System.Windows;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf;

public partial class SetupWindow : Window
{
    public SetupWindow()
    {
        InitializeComponent();
    }

    private async void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        var confirmed = MessageBox.Show(
            this,
            "Clear all AegisSync jobs, profiles, drafts, and run data? This does not delete your source or destination folders.",
            "Clear all data",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (confirmed != MessageBoxResult.Yes)
            return;

        await vm.ClearAllAsync();
    }
}
