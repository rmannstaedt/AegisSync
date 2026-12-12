using System.Windows.Controls;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

// Loads named job definitions when the WPF view is shown.
public partial class ProfilesView : UserControl
{
    public ProfilesView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ProfilesViewModel vm)
            await vm.RefreshAsync();
    }
}
