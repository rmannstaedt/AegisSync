using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using AegisSync.Presentation;
using AegisSync.Presentation.Wpf.Services;
using AegisSync.Presentation.Wpf.Views;

namespace AegisSync.Presentation.Wpf;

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
            {
                await vm.ServiceStatus.RefreshAsync();
                await vm.NewJob.InitializeFreshDefinitionAsync();
                await vm.JobsList.RefreshAsync();
            }
        };
        Closing += (_, _) => SaveWindowLayout();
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
        MessageBox.Show(
            this,
            $"AegisSync\nVersion {DisplayVersion}\nAuthor: Ruben Mannstaedt\n(C) 2026 Ruben Mannstaedt\nvisualtech.dk",
            "About AegisSync",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static string DisplayVersion =>
        typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
        ?? typeof(MainWindow).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";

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

    private async void AddJob_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm ||
            vm.JobsList.DefinitionEditor is null ||
            !await vm.JobsList.PrepareEmptyDefinitionForEditingAsync())
        {
            return;
        }

        var editor = vm.JobsList.DefinitionEditor;
        var window = new Window
        {
            Title = "Add job",
            Owner = this,
            FontSize = 14,
            Width = 1050,
            Height = 620,
            MinWidth = 800,
            MinHeight = 450,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new JobDefinitionEditorView { DataContext = editor }
        };
        window.Closed += async (_, _) =>
        {
            var savedName = editor.ProfileName;
            try
            {
                await vm.JobsList.RefreshAsync();
                if (!string.IsNullOrWhiteSpace(savedName))
                {
                    vm.JobsList.SelectedDefinition = vm.JobsList.JobDefinitions.FirstOrDefault(
                        d => string.Equals(d.Key, savedName, StringComparison.OrdinalIgnoreCase));
                }
            }
            catch
            {
                // Refresh errors are surfaced through the Jobs view on the next explicit refresh.
            }
        };

        window.Show();
    }
}
