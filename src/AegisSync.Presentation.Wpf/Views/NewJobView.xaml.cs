using System.Windows;
using System.Windows.Controls;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

public partial class NewJobView : UserControl
{
    public NewJobView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is NewJobWizardViewModel vm)
                await vm.RefreshProfilesAsync();
        };
    }

    private async void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NewJobWizardViewModel vm)
            return;

        if (vm.ShouldConfirmBackFromRunningPreparation)
        {
            var result = MessageBox.Show(
                Window.GetWindow(this),
                "AegisSync is still preparing this run. Stop preparation and go back?",
                "Stop preparation?",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);

            if (result != MessageBoxResult.Yes)
                return;
        }

        await vm.BackFromUserAsync();
    }
}
