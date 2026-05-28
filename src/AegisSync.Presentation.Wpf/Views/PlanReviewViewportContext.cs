using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

internal static class PlanReviewViewportContext
{
    public static void UpdateFromVisibleRows(DataGrid grid)
    {
        if (grid.DataContext is not PlanReviewStepViewModel viewModel)
            return;

        if (viewModel.SelectedViewMode != SyncPlanViewMode.TreeWithFilePath)
            return;

        viewModel.SetViewportReviewRow(FindFirstVisibleReviewRow(grid));
    }

    public static bool HandleReviewGridKeyDown(DataGrid grid, KeyEventArgs e)
    {
        if (grid.DataContext is not PlanReviewStepViewModel viewModel)
            return false;

        return e.Key switch
        {
            Key.Left => CollapseSelectedFolder(grid, viewModel),
            Key.Right => ExpandSelectedFolder(grid, viewModel),
            Key.Down => MoveSelection(grid, viewModel, 1),
            Key.Up => MoveSelection(grid, viewModel, -1),
            Key.Home => SelectAbsoluteRow(grid, viewModel, 0),
            Key.End => SelectAbsoluteRow(grid, viewModel, viewModel.ReviewRows.Count - 1),
            _ => false
        };
    }

    public static SyncPlanRowViewModel? FindFirstVisibleReviewRow(DataGrid grid)
    {
        grid.UpdateLayout();

        return FindVisualChildren<DataGridRow>(grid)
            .Select(row => new
            {
                Row = row,
                Bounds = row.TransformToAncestor(grid).TransformBounds(
                    new Rect(0, 0, row.ActualWidth, row.ActualHeight))
            })
            .Where(item => item.Bounds.Bottom > 0 && item.Bounds.Top < grid.ActualHeight)
            .OrderBy(item => item.Bounds.Top)
            .Select(item => item.Row.DataContext as SyncPlanRowViewModel)
            .FirstOrDefault(row => row is not null);
    }

    private static bool CollapseSelectedFolder(DataGrid grid, PlanReviewStepViewModel viewModel)
    {
        if (!viewModel.CollapseSelectedFolder())
            return false;

        BringSelectedRowIntoView(grid, viewModel);
        return true;
    }

    private static bool ExpandSelectedFolder(DataGrid grid, PlanReviewStepViewModel viewModel)
    {
        if (!viewModel.ExpandSelectedFolderAndDescendants())
            return false;

        BringSelectedRowIntoView(grid, viewModel);
        return true;
    }

    private static bool MoveSelection(DataGrid grid, PlanReviewStepViewModel viewModel, int offset)
    {
        if (viewModel.ReviewRows.Count == 0)
            return false;

        var current = viewModel.SelectedReviewRow;
        if (current is null)
        {
            if (offset <= 0)
                return false;

            SelectRow(grid, viewModel, FindFirstVisibleReviewRow(grid) ?? viewModel.ReviewRows.First());
            return true;
        }

        var index = viewModel.ReviewRows.IndexOf(current);
        if (index < 0)
            return false;

        var nextIndex = Math.Clamp(index + offset, 0, viewModel.ReviewRows.Count - 1);
        if (nextIndex == index)
            return false;

        SelectRow(grid, viewModel, viewModel.ReviewRows[nextIndex]);
        return true;
    }

    private static bool SelectAbsoluteRow(DataGrid grid, PlanReviewStepViewModel viewModel, int index)
    {
        if (index < 0 || index >= viewModel.ReviewRows.Count)
            return false;

        SelectRow(grid, viewModel, viewModel.ReviewRows[index]);
        return true;
    }

    private static void SelectRow(DataGrid grid, PlanReviewStepViewModel viewModel, SyncPlanRowViewModel row)
    {
        viewModel.SelectedReviewRow = row;
        grid.SelectedItem = row;
        grid.CurrentItem = row;
        grid.ScrollIntoView(row);
        grid.UpdateLayout();

        if (grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow dataGridRow)
            dataGridRow.Focus();
        else
            grid.Focus();
    }

    private static void BringSelectedRowIntoView(DataGrid grid, PlanReviewStepViewModel viewModel)
    {
        if (viewModel.SelectedReviewRow is null)
            return;

        grid.SelectedItem = viewModel.SelectedReviewRow;
        grid.CurrentItem = viewModel.SelectedReviewRow;
        grid.ScrollIntoView(viewModel.SelectedReviewRow);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent)
        where T : DependencyObject
    {
        var childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < childCount; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
                yield return typed;

            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }
}
