using System.Windows.Controls;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

public partial class DraftsView : UserControl
{
    public DraftsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is DraftsViewModel vm)
            await vm.RefreshAsync();
    }
}
