using System.Windows;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                await vm.ServiceStatus.RefreshAsync();
                await vm.JobsList.RefreshAsync();
                await vm.WizardTasks.RefreshAsync();
            }
        };
    }
}
