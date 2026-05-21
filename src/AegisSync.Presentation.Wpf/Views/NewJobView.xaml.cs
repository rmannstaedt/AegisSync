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
}
