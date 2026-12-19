using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AegisSync.Application;
using AegisSync.Domain;
using AegisSync.Infrastructure;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Views;

namespace AegisSync.Presentation.Wpf.Tests;

// Verifies how Review lays out file rows and overall progress as execution updates arrive.
[Collection(UiTestCollection.Name)]
public sealed class PlanReviewStateProgressRowTests
{
    [Fact]
    public void ReviewColumnLabelsStayFixedAndFolderPairRowsShowBothRoots()
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.LoadCombined([Pair(0, "A"), Pair(1, "B")]);
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            string[] headings = ["Left path", "Action", "Right path", "State"];

            ArrangeReviewAndReadGridTop(view, grid);

            Assert.Equal(headings, grid.Columns.Select(column => Assert.IsType<string>(column.Header)).ToArray());
            var renderedHeadings = VisualDescendants(grid).OfType<DataGridColumnHeader>()
                .Where(header => header.Column is not null).OrderBy(header => header.Column!.DisplayIndex).ToArray();
            Assert.Equal(headings, renderedHeadings.Select(header => Assert.IsType<string>(header.Content)).ToArray());

            var pairRows = wizard.PlanReviewStep.ReviewRows.OfType<FolderTreeHeaderRowViewModel>()
                .Where(row => row.Depth == 0).ToArray();
            Assert.Collection(pairRows, row => AssertPairRow(row, "A"), row => AssertPairRow(row, "B"));

            wizard.PlanReviewStep.FilterText = "B.txt";
            ArrangeReviewAndReadGridTop(view, grid);

            Assert.Equal(headings, grid.Columns.Select(column => Assert.IsType<string>(column.Header)).ToArray());
            AssertPairRow(Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FolderTreeHeaderRowViewModel>()), "B");

            void AssertPairRow(FolderTreeHeaderRowViewModel pairRow, string suffix)
            {
                var row = GetGeneratedRow(grid, pairRow);
                var left = FindElement<TextBlock>(row, "TreeFolderNameText");
                var right = FindElement<TextBlock>(row, "RightFolderNameText");
                Assert.Equal($"Left-{suffix}", pairRow.LeftFolderPresenceText);
                Assert.EndsWith(suffix, left.Text);
                Assert.Equal($"Right-{suffix}", right.Text);
                Assert.Equal(Visibility.Visible, FindElement<Grid>(row, "RightFolderPanel").Visibility);
            }

            static SyncPlanReviewSource Pair(int index, string suffix) =>
                new(index, $"pair-{suffix}", $"Pair {suffix}", new PlanResultDto(
                    $@"C:\Jobs\plan-{suffix}.json", $@"C:\Left-{suffix}", $@"D:\Right-{suffix}",
                    "OneWayLeftToRight", "Checksum", 1, 1, 0, 0, 10,
                    [new("copy", $"{suffix}.txt", "CopyNew", "MissingRight", 10)]));
        });
    }

    [Fact]
    public void ReviewFiltersDisplayTooltipsAndClearTheirBoundSelections()
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.Load(new(@"C:\Jobs\plan.json", @"C:\Left", @"D:\Right",
                "OneWayLeftToRight", "Checksum", 2, 1, 1, 0, 20,
                [new("copy", "new.txt", "CopyNew", "MissingRight", 10),
                 new("skip", "old.txt", "CopyOverwrite", "NewerLeft", 10, Approval: "Ignore")]));
            var view = new NewJobView { DataContext = wizard, FontSize = 14 };
            ArrangeReviewAndReadGridTop(view, Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid")));

            var clear = Assert.Single(VisualDescendants(view).OfType<Button>(), button => Equals(button.Content, "Clear filters"));
            var text = Assert.Single(VisualDescendants(view).OfType<TextBox>(),
                control => AutomationProperties.GetName(control) == "Filter by text");
            var reason = Assert.Single(VisualDescendants(view).OfType<ComboBox>(),
                control => AutomationProperties.GetName(control) == "Filter by reason");
            var checkboxes = VisualDescendants(view).OfType<CheckBox>()
                .Where(control => control.DataContext is PlanActionTypeFilterOption).ToArray();
            Assert.Equal(wizard.PlanReviewStep.TypeFilters.Count, checkboxes.Length);
            Assert.True(clear.TranslatePoint(new Point(), view).X < text.TranslatePoint(new Point(), view).X);
            Assert.True(text.TranslatePoint(new Point(), view).X < reason.TranslatePoint(new Point(), view).X);
            Assert.All(checkboxes, checkbox =>
            {
                Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(checkbox.ToolTip)));
                Assert.True(reason.TranslatePoint(new Point(reason.ActualWidth, 0), view).X < checkbox.TranslatePoint(new Point(), view).X);
                Assert.InRange(Math.Abs(CenterY(reason) - CenterY(checkbox)), 0, 1);
                var glyph = checkbox.Template.FindName("checkBoxBorder", checkbox) as FrameworkElement
                    ?? VisualDescendants(checkbox).OfType<BulletDecorator>().SingleOrDefault()?.Bullet as FrameworkElement;
                Assert.NotNull(glyph);
                var caption = Assert.Single(VisualDescendants(checkbox).OfType<TextBlock>(),
                    label => Equals(label.Text, checkbox.Content));
                Assert.InRange(Math.Abs(CenterY(glyph) - CenterY(caption)), 0, 1);
            });
            var skip = Assert.Single(checkboxes, checkbox => Equals(checkbox.Content, "Skip"));

            skip.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            reason.SetCurrentValue(Selector.SelectedItemProperty, "Newer: left");
            PumpDispatcher();
            Assert.Equal("skip", Assert.Single(wizard.PlanReviewStep.FilteredActions).ActionId);
            clear.Command.Execute(null);
            PumpDispatcher();
            Assert.All(checkboxes, checkbox => Assert.Equal(false, checkbox.IsChecked));
            Assert.Equal("All reasons", reason.SelectedItem);
            Assert.Equal(2, wizard.PlanReviewStep.FilteredActions.Count);

            double CenterY(FrameworkElement element) =>
                element.TranslatePoint(new Point(0, element.ActualHeight / 2), view).Y;
        });
    }

    [Fact]
    public void ReviewFooterCentersTheLiveSummaryAboveTheRunMessage()
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.Load(new PlanResultDto(@"C:\Jobs\plan.json", @"C:\Left", @"D:\Right",
                "OneWayLeftToRight", "Checksum", 2, 1, 0, 0, 10,
                [
                    new("copy", "new.txt", "CopyNew", "MissingRight", 10),
                    new("delete", "extra.txt", "Delete", "MissingLeft", null, ExpectedDestinationSizeBytes: 10)
                ]));
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var summary = Assert.IsType<TextBlock>(view.FindName("ReviewActionSummary"));
            var runMessage = Assert.IsType<TextBlock>(view.FindName("ReviewRunDirection"));

            ArrangeReviewAndReadGridTop(view, grid);

            Assert.True(wizard.PlanReviewStep.HasSafetyWarning);
            Assert.Equal(Visibility.Visible, summary.Visibility);
            Assert.Equal(TextAlignment.Center, summary.TextAlignment);
            Assert.Equal(wizard.PlanReviewStep.Summary, summary.Text);
            Assert.Contains("Remove=1", summary.Text);
            Assert.StartsWith("Run approves the included removals", runMessage.Text);
            Assert.True(grid.TranslatePoint(new Point(0, grid.ActualHeight), view).Y < summary.TranslatePoint(new Point(), view).Y);
            Assert.True(summary.TranslatePoint(new Point(), view).Y < runMessage.TranslatePoint(new Point(), view).Y);

            var removal = Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>(),
                row => row.Action.Type == "Delete");
            wizard.PlanReviewStep.ApplyApprovalToRows([removal], "Ignore");
            PumpDispatcher();
            Assert.False(wizard.PlanReviewStep.HasSafetyWarning);
            Assert.Equal(Visibility.Visible, summary.Visibility);
            Assert.Equal(wizard.PlanReviewStep.Summary, summary.Text);
            Assert.DoesNotContain("Remove=1", summary.Text);
        });
    }

    [Fact]
    public void ClickingAnActionIconOpensTheThreeLabeledArrowsWithKeyboardNavigation()
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.Load(new PlanResultDto(@"C:\Jobs\plan.json", @"C:\Left", @"D:\Right",
                "TwoWay", "Checksum", 1, 0, 0, 0, 0,
                [new("act", "file.txt", "Conflict", "SyncConflict", 10, ExpectedDestinationSizeBytes: 12,
                    NeedsResolution: true, TwoWayChoice: nameof(TwoWayChoice.TwoWay))]));
            wizard.PlanReviewStep.SelectedReviewRow = null;
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var window = new Window { Content = view, Width = 1000, Height = 750, ShowInTaskbar = false };
            try
            {
                window.Show();
                PumpDispatcher();
                var source = PresentationSource.FromVisual(grid);
                Assert.NotNull(source);
                PlanReviewViewportContext.HandleReviewGridKeyDown(grid,
                    new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Home));
                var folder = Assert.IsType<FolderTreeHeaderRowViewModel>(wizard.PlanReviewStep.SelectedReviewRow);
                Assert.True(PlanReviewViewportContext.HandleReviewGridKeyDown(grid,
                    new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Down)));
                var row = Assert.IsType<FileSyncRowViewModel>(wizard.PlanReviewStep.SelectedReviewRow);
                Assert.Equal("file.txt", row.RelativePath);
                grid.SelectedItems.Add(folder);
                var fileRow = GetGeneratedRow(grid, row);
                foreach (var conflictRow in new[] { fileRow, GetGeneratedRow(grid, folder) })
                {
                    var symbol = FindElement<TextBlock>(conflictRow, "OperationSymbol");
                    Assert.True(symbol.IsVisible);
                    Assert.Equal("?", symbol.Text);
                    var background = FindElement<Border>(conflictRow, "OperationBackground");
                    Assert.Equal(Color.FromRgb(255, 242, 204), Assert.IsType<SolidColorBrush>(background.Background).Color);
                }

                var button = FindActionMenuButton(fileRow);
                Assert.True(button.IsEnabled);
                Assert.True(button.Focusable);
                Assert.True(button.IsTabStop);
                var buttonBody = FindElement<Border>(button, "OperationBackground");
                var dropDown = FindElement<System.Windows.Shapes.Path>(button, "ActionDropDownChevron");
                Assert.Contains(dropDown, VisualDescendants(buttonBody));
                Assert.Equal(button.ActualWidth, buttonBody.ActualWidth);
                Assert.Equal(button.ActualHeight, buttonBody.ActualHeight);
                Assert.True(dropDown.IsVisible);
                var dropDownPosition = dropDown.TranslatePoint(new Point(), button);
                Assert.True(dropDownPosition.X > button.ActualWidth / 2);
                Assert.True(dropDownPosition.X + dropDown.ActualWidth <= button.ActualWidth);
                Assert.StartsWith("Choose a direction", AutomationProperties.GetName(button));
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var popup = Assert.IsType<ContextMenu>(button.ContextMenu);
                Assert.True(popup.IsOpen);
                PumpDispatcher();
                var items = popup.Items.Cast<MenuItem>().ToArray();
                string[] labels = ["Mirror left to right", "Mirror right to left", "Synchronise"];
                Assert.Equal(labels, items.Select(AutomationProperties.GetName).ToArray());
                Assert.All(items, item =>
                {
                    var label = Assert.IsType<ReviewActionOption>(item.Header).Label;
                    Assert.Contains(VisualDescendants(item).OfType<TextBlock>(), text => text.Text == label);
                    Assert.Single(VisualDescendants(item).OfType<System.Windows.Shapes.Path>());
                    Assert.True(item.IsEnabled);
                });
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetDirectionalNavigation(popup));
                popup.IsOpen = false;
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void HoverShowsLabeledActionsWithoutChangingSelectionAndChoiceAppliesToSelectedRows()
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.Load(new PlanResultDto(@"C:\Jobs\plan.json", @"C:\Left", @"D:\Right",
                "OneWayLeftToRight", "Checksum", 3, 3, 0, 3, 30,
                [
                    new("first", "first.txt", "CopyNew", "MissingRight", 10, Approval: "Ignore"),
                    new("second", "second.txt", "CopyNew", "MissingRight", 10, Approval: "Ignore"),
                    new("other", "other.txt", "CopyNew", "MissingRight", 10, Approval: "Ignore")
                ]));
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var popup = Assert.IsType<Popup>(view.FindName("ReviewActionHoverPopup"));
            var choices = Assert.IsType<StackPanel>(view.FindName("ReviewActionHoverChoices"));
            var window = new Window { Content = view, Width = 1000, Height = 750, ShowInTaskbar = false };
            try
            {
                window.Show();
                PumpDispatcher();
                var rows = wizard.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>().ToArray();
                var first = Assert.Single(rows, row => row.Action.ActionId == "first");
                var second = Assert.Single(rows, row => row.Action.ActionId == "second");
                grid.SelectedItems.Add(first);
                grid.SelectedItems.Add(second);
                var button = FindActionMenuButton(GetGeneratedRow(grid, first));
                var focusedElement = Keyboard.FocusedElement;

                RaiseMouseEvent(button, Mouse.MouseEnterEvent);
                PumpDispatcherFor(TimeSpan.FromMilliseconds(500));

                Assert.True(popup.IsOpen);
                Assert.True(popup.StaysOpen);
                Assert.Same(button, popup.PlacementTarget);
                Assert.Same(focusedElement, Keyboard.FocusedElement);
                Assert.Equal(new[] { first, second }, grid.SelectedItems.OfType<FileSyncRowViewModel>());
                Assert.All(wizard.PlanReviewStep.Actions, action => Assert.True(action.IsSkipped));
                var items = choices.Children.OfType<Button>().ToArray();
                Assert.Equal(["Mirror left to right", "Mirror right to left", "Synchronise"],
                    items.Select(AutomationProperties.GetName).ToArray());

                RaiseMouseEvent(button, Mouse.MouseLeaveEvent);
                RaiseMouseEvent(popup.Child, Mouse.MouseEnterEvent);
                PumpDispatcherFor(TimeSpan.FromMilliseconds(350));
                Assert.True(popup.IsOpen);

                RaiseMouseEvent(popup.Child, Mouse.MouseLeaveEvent);
                PumpDispatcherFor(TimeSpan.FromMilliseconds(350));
                Assert.False(popup.IsOpen);

                RaiseMouseEvent(button, Mouse.MouseEnterEvent);
                PumpDispatcherFor(TimeSpan.FromMilliseconds(500));
                Assert.True(popup.IsOpen);
                Assert.IsType<Button>(choices.Children[0]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.False(popup.IsOpen);
                Assert.Equal(["first", "second"],
                    wizard.PlanReviewStep.Actions.Where(action => action.IsIncluded).Select(action => action.ActionId).ToArray());
                PumpDispatcher();
                var retained = grid.SelectedItems.OfType<FileSyncRowViewModel>().ToArray();
                Assert.Equal(["first", "second"], retained.Select(row => row.Action.ActionId));
                Assert.NotSame(first, retained[0]);

                var dash = FindElement<ToggleButton>(GetGeneratedRow(grid, retained[0]), "SkipToggle");
                dash.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                PumpDispatcher();
                Assert.All(wizard.PlanReviewStep.Actions, action => Assert.True(action.IsSkipped));
                Assert.Equal(["first", "second"],
                    grid.SelectedItems.OfType<FileSyncRowViewModel>().Select(row => row.Action.ActionId));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReviewArrowsDistinguishTwoWayResultsFromDirectionalChoices(bool hasOneWayDefault)
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            var cases = new (PlanActionDto Action, bool Chevron, double ScaleX)[]
            {
                (new("default", "default.txt", "CopyOverwrite", "HashDiffers", 10,
                    ReviewedSourceSide: "Left"), !hasOneWayDefault, 1),
                (new("sync-left", "sync-left.txt", "CopyOverwrite", "HashDiffers", 10,
                    ReviewedSourceSide: "Left", TwoWayChoice: nameof(TwoWayChoice.TwoWay)), true, 1),
                (new("sync-right", "sync-right.txt", "CopyNew", "MissingLeft", 10,
                    ReviewedSourceSide: "Right", TwoWayChoice: nameof(TwoWayChoice.TwoWay)), true, -1),
                (new("choose-left", "choose-left.txt", "CopyOverwrite", "HashDiffers", 10,
                    ReviewedSourceSide: "Left", TwoWayChoice: nameof(TwoWayChoice.LeftToRight)), false, 1),
                (new("choose-right", "choose-right.txt", "CopyOverwrite", "HashDiffers", 10,
                    ReviewedSourceSide: "Right", TwoWayChoice: nameof(TwoWayChoice.RightToLeft)), false, -1)
            };
            wizard.PlanReviewStep.Load(new PlanResultDto(@"C:\Jobs\plan.json", @"C:\Left", @"D:\Right",
                "TwoWay", "Checksum", cases.Length, 1, 4, 0, 50, cases.Select(item => item.Action).ToArray(),
                AllowsSkip: hasOneWayDefault));
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var window = new Window { Content = view, Width = 1000, Height = 750, ShowInTaskbar = false };
            try
            {
                window.Show();
                PumpDispatcher();
                var chevron = Assert.IsAssignableFrom<Geometry>(view.FindResource("ReviewTwoWayChevron"));
                foreach (var (action, usesChevron, scaleX) in cases)
                {
                    var file = Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FileSyncRowViewModel>(),
                        row => row.Action.ActionId == action.ActionId);
                    var row = GetGeneratedRow(grid, file);
                    var arrow = FindElement<System.Windows.Shapes.Path>(row, "DirectionArrow");
                    Assert.True(arrow.IsVisible);
                    Assert.Equal(usesChevron, chevron.ToString() == arrow.Data.ToString());
                    Assert.Equal(scaleX, arrow.RenderTransform.Value.M11);
                    var name = AutomationProperties.GetName(FindActionMenuButton(row));
                    Assert.Equal(usesChevron, name.Contains("(two-way sync)", StringComparison.Ordinal));
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MixedFolderDirectionsRenderTheFullColourArrow()
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.Load(new PlanResultDto(@"C:\Jobs\plan.json", @"C:\Left", @"D:\Right",
                "TwoWay", "Checksum", 2, 0, 2, 0, 20,
                [
                    new("left", "album/first.txt", "CopyOverwrite", "HashDiffers", 10, ReviewedSourceSide: "Left"),
                    new("right", "album/second.txt", "CopyOverwrite", "HashDiffers", 10, ReviewedSourceSide: "Right")
                ]));
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var window = new Window { Content = view, Width = 1000, Height = 750, ShowInTaskbar = false };
            try
            {
                window.Show();
                PumpDispatcher();
                var folder = Assert.Single(wizard.PlanReviewStep.ReviewRows.OfType<FolderTreeHeaderRowViewModel>(),
                    row => row.RelativePath == "album");
                var row = GetGeneratedRow(grid, folder);
                var arrow = FindElement<System.Windows.Shapes.Path>(row, "MixedDirectionArrow");
                Assert.True(arrow.IsVisible);
                Assert.Equal(24, arrow.ActualWidth);
                var body = FindElement<Border>(row, "OperationBackground");
                Assert.Equal(Color.FromRgb(185, 244, 204), Assert.IsType<SolidColorBrush>(body.Background).Color);
                Assert.Equal(12, arrow.ActualHeight);
                Assert.Equal("#FF00A83B", arrow.Fill.ToString());
                Assert.Same(view.FindResource("ReviewTwoWayArrow"), arrow.Data);
                Assert.False(FindElement<TextBlock>(row, "OperationSymbol").IsVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void DirectoryCreationRendersOnTheFolderRowWithATwistyAndADirectionalArrow()
    {
        RunOnStaThread(() =>
        {
            using var client = new HttpOrchestratorControlClient(new HttpClient());
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            const string folderName = "Corelli - Geminiani - Vivaldi - Concerto Grosso";
            wizard.PlanReviewStep.Load(new PlanResultDto(@"C:\Jobs\plan.json", @"C:\Left-B", @"D:\Right-B",
                "TwoWay", "Checksum", 2, 1, 0, 0, 10,
                [
                    new("create", folderName, "CreateDirectory", "MissingRight", null,
                        ReviewedSourceSide: "Left", IsTwoWayDirectory: true),
                    new("copy", $"{folderName}/01.flac", "CopyNew", "MissingRight", 10, ReviewedSourceSide: "Left")
                ], AllowsSkip: true));
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var window = new Window { Content = view, Width = 1000, Height = 750, ShowInTaskbar = false };
            try
            {
                window.Show();
                PumpDispatcher();
                var folder = Assert.IsType<FolderTreeHeaderRowViewModel>(
                    Assert.Single(wizard.PlanReviewStep.ReviewRows, row => row.RelativePath == folderName));
                var row = GetGeneratedRow(grid, folder);
                Assert.True(FindElement<Grid>(row, "TreeHeaderPanel").IsVisible);
                Assert.False(FindElement<Grid>(row, "FilePanel").IsVisible);
                Assert.True(FindElement<Grid>(row, "LeftFolderIcon").IsVisible);
                Assert.True(FindElement<Button>(row, "FolderExpander").IsVisible);
                Assert.Equal("<not present>", FindElement<TextBlock>(row, "RightFolderNameText").Text);
                Assert.True(FindElement<System.Windows.Shapes.Path>(row, "DirectionArrow").IsVisible);
                Assert.False(FindElement<TextBlock>(row, "OperationSymbol").IsVisible);
                Assert.Contains("Create folder on the right", AutomationProperties.GetName(FindActionMenuButton(row)));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PlanReviewGrid_KeepsItsPositionDuringProgressGaps()
    {
        RunOnStaThread(() =>
        {
            using var http = new HttpClient();
            using var client = new HttpOrchestratorControlClient(http);
            var wizard = new NewJobWizardViewModel(client) { CurrentStep = WizardStep.PlanReview };
            wizard.PlanReviewStep.Load(new PlanResultDto(
                PlanPath: @"C:\Jobs\example\plan.json",
                LeftRoot: @"C:\Left",
                RightRoot: @"C:\Right",
                SyncMode: "OneWayLeftToRight",
                CompareMode: "Checksum",
                TotalActions: 1,
                CopyNew: 1,
                CopyOverwrite: 0,
                Skipped: 0,
                TotalCopyBytes: 200,
                Actions: [new PlanActionDto("act-0001", "example.bin", "CopyNew", "MissingRight", 200)]));
            var view = new NewJobView { DataContext = wizard };
            var grid = Assert.IsType<DataGrid>(view.FindName("PlanReviewGrid"));
            var topBeforeFirstSnapshot = ArrangeReviewAndReadGridTop(view, grid);
            var progress = new JobExecutionProgressDto(200, 100, 100, null, null, null, null,
                TotalVerifyBytes: 200, RemainingVerifyBytes: 200);

            wizard.PlanReviewStep.SetRunExecutionProgress(progress);
            var topWhileProgressIsVisible = ArrangeReviewAndReadGridTop(view, grid);
            Assert.True(topWhileProgressIsVisible > topBeforeFirstSnapshot);

            wizard.PlanReviewStep.SetRunExecutionProgress(null);
            Assert.Equal(topWhileProgressIsVisible, ArrangeReviewAndReadGridTop(view, grid), precision: 3);

            wizard.PlanReviewStep.SetRunExecutionProgress(progress with { CopiedBytes = 150, RemainingCopyBytes = 50 });
            Assert.Equal(topWhileProgressIsVisible, ArrangeReviewAndReadGridTop(view, grid), precision: 3);
        });
    }

    [Fact]
    public void PlanReviewRow_WithStateProgressBar_ExpandsOnlyWhileProgressIsVisible()
    {
        RunOnStaThread(() =>
        {
            const long gib = 1024L * 1024 * 1024;
            var started = DateTimeOffset.UtcNow;
            var action = new PlanActionReviewViewModel(new PlanActionDto(
                "act-0001",
                "large.bin",
                "CopyNew",
                "MissingRight",
                30 * gib));
            var rowViewModel = new FileSyncRowViewModel(action, useCompactPathRow: true);
            var view = new NewJobView();
            var rowStyle = (Style)view.FindResource("PlanReviewRowStyle");
            var grid = new DataGrid
            {
                AutoGenerateColumns = false,
                RowStyle = rowStyle,
                ItemsSource = new[] { rowViewModel }
            };
            grid.Columns.Add(new DataGridTextColumn
            {
                Binding = new Binding(nameof(SyncPlanRowViewModel.StateLabel))
            });
            var window = new Window
            {
                Content = grid,
                Width = 400,
                Height = 120,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None
            };

            try
            {
                window.Show();
                PumpDispatcher();
                grid.UpdateLayout();

                var row = GetGeneratedRow(grid, rowViewModel);
                Assert.Equal(28, row.Height);

                action.ApplyExecutionEvent(new ActionEventDto(
                    0,
                    "act-0001",
                    started,
                    ActionState.Approved,
                    ActionState.CopyingToStaging,
                    "copying",
                    "large.bin",
                    BytesProcessed: 0,
                    TotalBytes: 30 * gib));
                action.ApplyExecutionEvent(new ActionEventDto(
                    1,
                    "act-0001",
                    started.AddSeconds(1),
                    ActionState.CopyingToStaging,
                    ActionState.CopyingToStaging,
                    "copying",
                    "large.bin",
                    BytesProcessed: 1 * gib,
                    TotalBytes: 30 * gib));
                PumpDispatcher();
                grid.UpdateLayout();

                Assert.Equal(42, row.Height);

                action.ApplyExecutionEvent(new ActionEventDto(
                    2,
                    "act-0001",
                    started.AddSeconds(2),
                    ActionState.CopyingToStaging,
                    ActionState.Finalized,
                    "done",
                    "large.bin",
                    BytesProcessed: 30 * gib,
                    TotalBytes: 30 * gib));
                PumpDispatcher();
                grid.UpdateLayout();

                Assert.Equal(28, row.Height);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static double ArrangeReviewAndReadGridTop(NewJobView view, DataGrid grid)
    {
        PumpDispatcher();
        var viewport = new Size(1440, 1000);
        view.Measure(viewport);
        view.Arrange(new Rect(viewport));
        view.UpdateLayout();
        Assert.True(grid.ActualHeight > 0);
        return grid.TranslatePoint(new Point(), view).Y;
    }

    private static DataGridRow GetGeneratedRow(DataGrid grid, object item)
    {
        var row = (DataGridRow?)grid.ItemContainerGenerator.ContainerFromItem(item);
        return row ?? throw new InvalidOperationException("The plan review row was not generated.");
    }

    private static Button FindActionMenuButton(DependencyObject root) =>
        Find(root) ?? throw new InvalidOperationException("The Review action menu button was not generated.");

    private static T FindElement<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Assert.Single(VisualDescendants(root).OfType<T>(), element => element.Name == name);

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject element)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            var child = VisualTreeHelper.GetChild(element, index);
            yield return child;
            foreach (var descendant in VisualDescendants(child))
                yield return descendant;
        }
    }

    private static Button? Find(DependencyObject element)
    {
        if (element is Button { Name: "ReviewActionMenuButton" } button)
            return button;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            if (Find(VisualTreeHelper.GetChild(element, index)) is { } child)
                return child;
        }
        return null;
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void RaiseMouseEvent(UIElement element, RoutedEvent routedEvent) =>
        element.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = routedEvent });

    private static void PumpDispatcherFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }
}
