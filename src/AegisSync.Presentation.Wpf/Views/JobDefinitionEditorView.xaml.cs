using System.Windows;
using System.Windows.Controls;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

public partial class JobDefinitionEditorView : UserControl
{
    public JobDefinitionEditorView() => InitializeComponent();

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileEditorViewModel viewModel)
            return;

        await viewModel.SaveAsync();
        if (string.IsNullOrWhiteSpace(viewModel.ErrorMessage))
            Window.GetWindow(this)?.Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) =>
        Window.GetWindow(this)?.Close();
}
