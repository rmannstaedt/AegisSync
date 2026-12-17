using System.Windows;
using System.Windows.Controls;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;

namespace AegisSync.Presentation.Wpf;

// Hosts the WPF pages and preserves window layout and close behavior.
public partial class MainWindow : Window
{
    private const double DefaultWidth = 1100;
    private const double DefaultHeight = 700;
    private readonly UiLayoutStore _layoutStore;

    public MainWindow()
        : this(UiLayoutStore.Shared)
    {
    }

    internal MainWindow(UiLayoutStore layoutStore)
    {
        _layoutStore = layoutStore;
        InitializeComponent();
        ApplySavedWindowLayout();
        Loaded += async (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
                await vm.InitializeStartupAsync();
        };
        Closing += OnClosing;
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveWindowLayout();

        if (DataContext is not MainWindowViewModel vm)
            return;

        if (!vm.ShouldNavigateToJobsForWindowClose)
            return;

        e.Cancel = true;
        await vm.TryNavigateToJobsForWindowCloseAsync();
    }

    private void ApplySavedWindowLayout()
    {
        var layout = _layoutStore.Load().Window;
        if (IsSavedWindowLayoutUsable(layout))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = layout.Left!.Value;
            Top = layout.Top!.Value;
            Width = layout.Width!.Value;
            Height = layout.Height!.Value;
            if (layout.IsMaximized)
                WindowState = WindowState.Maximized;
            return;
        }

        Width = DefaultWidth;
        Height = DefaultHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private static bool IsSavedWindowLayoutUsable(WindowLayoutState layout)
    {
        if (layout.Left is null || layout.Top is null || layout.Width is null || layout.Height is null)
            return false;
        if (layout.Width < 800 || layout.Height < 500)
            return false;

        var left = layout.Left.Value;
        var top = layout.Top.Value;
        var right = left + layout.Width.Value;
        var bottom = top + layout.Height.Value;

        return left >= SystemParameters.VirtualScreenLeft &&
               top >= SystemParameters.VirtualScreenTop &&
               right <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
               bottom <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
    }

    private void SaveWindowLayout()
    {
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;

        if (bounds.Width < 800 || bounds.Height < 500)
            return;

        _layoutStore.Update(state =>
        {
            state.Window.Left = bounds.Left;
            state.Window.Top = bounds.Top;
            state.Window.Width = bounds.Width;
            state.Window.Height = bounds.Height;
            state.Window.IsMaximized = WindowState == WindowState.Maximized;
        });
    }

    private void SettingsMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is null)
            return;

        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.IsOpen = true;
    }

    private void AboutAegisSync_Click(object sender, RoutedEventArgs e)
    {
        var window = new AboutWindow { Owner = this };
        window.ShowDialog();
    }

    private void Setup_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var window = new SetupWindow
        {
            Owner = this,
            DataContext = vm.Settings
        };
        window.ShowDialog();
    }

    private void RuntimeDetails_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var window = new RuntimeDetailsWindow
        {
            Owner = this,
            DataContext = vm.Settings
        };
        window.ShowDialog();
    }

    private void Configuration_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
            return;

        var window = new ConfigurationWindow
        {
            Owner = this,
            DataContext = vm.Settings
        };
        window.ShowDialog();
    }

    private void ResetLayout_Click(object sender, RoutedEventArgs e)
    {
        var saved = _layoutStore.ResetToDefaults();
        var workArea = SystemParameters.WorkArea;
        WindowState = WindowState.Normal;
        Width = Math.Clamp(workArea.Width, MinWidth, DefaultWidth);
        Height = Math.Clamp(workArea.Height, MinHeight, DefaultHeight);
        Left = workArea.Left + Math.Max(0, workArea.Width - Width) / 2;
        Top = workArea.Top + Math.Max(0, workArea.Height - Height) / 2;

        if (!saved)
        {
            MessageBox.Show(this, "The layout was reset for this session. AegisSync could not save it for the next launch.",
                "Reset to default layout", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
