using System.Windows;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf;

// Loads and displays the runtime state exposed by the orchestrator.
public partial class RuntimeDetailsWindow : Window
{
    public RuntimeDetailsWindow()
    {
        InitializeComponent();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.RefreshRuntimeDetailsAsync();
    }
}
