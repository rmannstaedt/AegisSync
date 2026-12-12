using System.Windows;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf;

// Loads and displays settings through the configuration view model.
public partial class ConfigurationWindow : Window
{
    public ConfigurationWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.LoadConfigurationAsync();
    }
}
