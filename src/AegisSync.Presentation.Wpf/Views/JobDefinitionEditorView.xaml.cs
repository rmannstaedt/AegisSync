using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

// Handles WPF save, cancel and folder-pair reordering mechanics.
public partial class JobDefinitionEditorView : UserControl
{
    private Point? _folderPairDragStart;
    private EditableFolderPair? _draggedFolderPair;

    public JobDefinitionEditorView() => InitializeComponent();

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ProfileEditorViewModel viewModel)
            return;

        await viewModel.SaveAsync();
        if (!viewModel.IsDirty && string.IsNullOrWhiteSpace(viewModel.ErrorMessage))
            Window.GetWindow(this)?.Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) =>
        Window.GetWindow(this)?.Close();

    private void OnFolderPairDragHandlePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _folderPairDragStart = null;
        _draggedFolderPair = null;

        if (sender is not FrameworkElement { DataContext: EditableFolderPair pair })
            return;

        _folderPairDragStart = e.GetPosition(FolderPairsGrid);
        _draggedFolderPair = pair;
        e.Handled = true;
    }

    private void OnFolderPairDragHandlePreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            _folderPairDragStart is not { } start ||
            _draggedFolderPair is not { } pair)
        {
            return;
        }

        var current = e.GetPosition(FolderPairsGrid);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        DragDrop.DoDragDrop(FolderPairsGrid, pair, DragDropEffects.Move);
        _folderPairDragStart = null;
        _draggedFolderPair = null;
        e.Handled = true;
    }

    private void OnFolderPairsGridDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(EditableFolderPair))
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnFolderPairsGridDrop(object sender, DragEventArgs e)
    {
        if (DataContext is not ProfileEditorViewModel vm ||
            e.Data.GetData(typeof(EditableFolderPair)) is not EditableFolderPair pair)
        {
            return;
        }

        var targetRow = FindVisualParent<DataGridRow>(e.OriginalSource as DependencyObject);
        var targetIndex = targetRow?.Item is EditableFolderPair target
            ? vm.FolderPairs.IndexOf(target)
            : vm.FolderPairs.Count - 1;

        vm.MovePair(pair, targetIndex);
        e.Handled = true;
    }

    private static T? FindVisualParent<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
                return match;

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }
}
