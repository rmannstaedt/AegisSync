using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AegisSync.Presentation.Wpf.Views;

public partial class PlanReviewLargeView : UserControl
{
    public PlanReviewLargeView()
    {
        InitializeComponent();
    }

    private void OnLargePlanReviewGridLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(
            () => PlanReviewViewportContext.UpdateFromVisibleRows(LargePlanReviewGrid),
            DispatcherPriority.Loaded);
    }

    private void OnLargePlanReviewGridScrollChanged(object sender, ScrollChangedEventArgs e) =>
        PlanReviewViewportContext.UpdateFromVisibleRows(LargePlanReviewGrid);

    private void OnLargePlanReviewGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (PlanReviewViewportContext.HandleReviewGridKeyDown(LargePlanReviewGrid, e))
            e.Handled = true;
    }
}
