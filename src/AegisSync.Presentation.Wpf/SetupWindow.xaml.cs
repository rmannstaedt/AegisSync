using System;
using System.Linq;
using System.Windows;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf;

// Displays cleanup previews and maps explicit user selections to view-model commands.
public partial class SetupWindow : Window
{
    public SetupWindow()
    {
        InitializeComponent();
        Loaded += SetupWindow_Loaded;
    }

    private async void SetupWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        await vm.RefreshClearAllPreviewAsync();
        SynchronizeSelectedPreviewEntries();
    }

    private void ClearTargetSelection_Changed(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(SynchronizeSelectedPreviewEntries));
    }

    private void SynchronizeSelectedPreviewEntries()
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        var selectedKinds = vm.SelectedClearAllPreviewTargetKinds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        SetupPreviewEntriesGrid.SelectedItems.Clear();
        object? firstSelected = null;

        foreach (var entry in vm.ClearAllPreviewEntries)
        {
            if (selectedKinds.Contains(entry.TargetKind))
            {
                SetupPreviewEntriesGrid.SelectedItems.Add(entry);
                firstSelected ??= entry;
            }
        }

        if (firstSelected is not null)
            SetupPreviewEntriesGrid.ScrollIntoView(firstSelected);
    }

    private async void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        await vm.RefreshClearAllPreviewAsync();
        SynchronizeSelectedPreviewEntries();
        var revision = vm.ClearPreviewRevision;
        if (vm.ErrorMessage is not null || revision is null)
            return;

        var itemCount = vm.ClearAllPreviewEntryCount;
        var itemText = itemCount == 1 ? "1 listed file/folder" : $"{itemCount:N0} listed files/folders";
        var confirmed = MessageBox.Show(
            this,
            $"Clear all AegisSync setup data and remove {itemText}?\n\nReview the list in this window. A listed folder includes its previewed contents.",
            "Clear setup",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (confirmed != MessageBoxResult.Yes)
            return;

        await vm.ClearConfirmedAsync(Array.Empty<string>(), revision);
    }

    private async void ClearSelected_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;

        var targetKinds = vm.SelectedClearAllPreviewTargetKinds;
        if (targetKinds.Count == 0)
        {
            MessageBox.Show(
                this,
                "Select one or more reset areas in the Clear column before clearing selected setup data.",
                "Clear setup",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await vm.RefreshSelectedClearPreviewAsync(targetKinds);
        SynchronizeSelectedPreviewEntries();
        var revision = vm.ClearPreviewRevision;
        if (vm.ErrorMessage is not null || revision is null)
            return;

        var itemCount = vm.ClearAllPreviewEntryCount;
        var itemText = itemCount == 1 ? "1 listed file/folder" : $"{itemCount:N0} listed files/folders";
        var areaText = string.Join(", ", vm.ClearAllPreviewTargets.Select(t => t.Name));
        var confirmed = MessageBox.Show(
            this,
            $"Clear selected setup areas ({areaText}) and remove {itemText}?\n\nReview the list in this window. A listed folder includes its previewed contents.",
            "Clear setup",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (confirmed != MessageBoxResult.Yes)
            return;

        await vm.ClearConfirmedAsync(targetKinds, revision);
    }
}
