using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

public partial class NewJobView : UserControl
{
    private Window? _detachedPlanReviewWindow;

    public NewJobView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is NewJobWizardViewModel vm)
                await vm.RefreshProfilesAsync();
        };

        Unloaded += (_, _) =>
        {
            if (_detachedPlanReviewWindow is { IsVisible: true } window)
                window.Close();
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

    private void OnDetachPlanReviewClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NewJobWizardViewModel vm || !vm.PlanReviewStep.HasActions)
            return;

        var planReview = vm.PlanReviewStep;
        if (_detachedPlanReviewWindow is { IsVisible: true } existingWindow)
        {
            if (existingWindow.Content is PlanReviewLargeView existingView)
                existingView.DataContext = planReview;

            existingWindow.Title = CreateDetachedPlanReviewTitle(vm);
            existingWindow.WindowState = WindowState.Maximized;
            existingWindow.Activate();
            return;
        }

        var window = new Window
        {
            Title = CreateDetachedPlanReviewTitle(vm),
            FontSize = 14,
            Width = 1500,
            Height = 900,
            MinWidth = 900,
            MinHeight = 560,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = true,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowState = WindowState.Maximized,
            Content = new PlanReviewLargeView { DataContext = planReview }
        };

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_detachedPlanReviewWindow, window))
                _detachedPlanReviewWindow = null;
        };

        _detachedPlanReviewWindow = window;
        window.Show();
        window.Activate();
    }

    private static string CreateDetachedPlanReviewTitle(NewJobWizardViewModel vm) =>
        string.IsNullOrWhiteSpace(vm.JobName)
            ? "Plan review"
            : $"Plan review - {vm.JobName}";

    private void OnPlanReviewGridLoaded(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(
            () => PlanReviewViewportContext.UpdateFromVisibleRows(PlanReviewGrid),
            DispatcherPriority.Loaded);
    }

    private void OnPlanReviewGridScrollChanged(object sender, ScrollChangedEventArgs e) =>
        PlanReviewViewportContext.UpdateFromVisibleRows(PlanReviewGrid);

    private void OnPlanReviewGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (PlanReviewViewportContext.HandleReviewGridKeyDown(PlanReviewGrid, e))
            e.Handled = true;
    }
}
