using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AegisSync.Presentation;

namespace AegisSync.Presentation.Wpf.Views;

public partial class RunDetailsView : UserControl
{
    public static readonly DependencyProperty WizardTasksProperty =
        DependencyProperty.Register(
            nameof(WizardTasks),
            typeof(WizardTasksViewModel),
            typeof(RunDetailsView),
            new PropertyMetadata(null));

    public RunDetailsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SubscribeToRunDetails();
        Loaded += (_, _) => SubscribeToRunDetails();
        Unloaded += (_, _) => SubscribeToRunDetails(null);
    }

    private JobDetailsViewModel? _subscribedRunDetails;

    public WizardTasksViewModel? WizardTasks
    {
        get => (WizardTasksViewModel?)GetValue(WizardTasksProperty);
        set => SetValue(WizardTasksProperty, value);
    }

    private void SubscribeToRunDetails()
    {
        var details = DataContext as JobDetailsViewModel;
        SubscribeToRunDetails(details);
    }

    private void SubscribeToRunDetails(JobDetailsViewModel? details)
    {
        if (ReferenceEquals(_subscribedRunDetails, details))
            return;

        if (_subscribedRunDetails is not null)
        {
            _subscribedRunDetails.LiveFileEventsChanged -= OnLiveFileEventsChanged;
            _subscribedRunDetails.LiveRunTerminalStatusReached -= OnLiveRunTerminalStatusReached;
        }

        _subscribedRunDetails = details;

        if (_subscribedRunDetails is not null)
        {
            _subscribedRunDetails.LiveFileEventsChanged += OnLiveFileEventsChanged;
            _subscribedRunDetails.LiveRunTerminalStatusReached += OnLiveRunTerminalStatusReached;
        }
    }

    private void OnLiveRunTerminalStatusReached(object? sender, EventArgs e)
    {
        if (sender is JobDetailsViewModel { PlayCompletionSounds: true })
            PlayCompletionSound();
    }

    private static void PlayCompletionSound()
    {
        try { SystemSounds.Asterisk.Play(); }
        catch { }
    }

    private void OnLiveFileEventsChanged(object? sender, EventArgs e)
    {
        if (sender is not JobDetailsViewModel { IsRunning: true, IsDeepVerification: false, LiveFileEvents.Count: > 0 } details)
            return;

        var last = details.LiveFileEvents[details.LiveFileEvents.Count - 1];
        Dispatcher.BeginInvoke(
            () => RunDetailsEventsGrid.ScrollIntoView(last),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    private static void OpenButtonContextMenu(Button button)
    {
        if (button.ContextMenu is not { } menu)
            return;

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnJobDetailsMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            OpenButtonContextMenu(button);
    }

    private async void OnOpenWizardTasksClick(object sender, RoutedEventArgs e)
    {
        var tasks = sender is FrameworkElement { Tag: WizardTasksViewModel taggedTasks }
            ? taggedTasks
            : WizardTasks;

        if (tasks is null)
            return;

        try
        {
            await tasks.RefreshAsync();
        }
        catch
        {
            // Errors are exposed through the WizardTasksViewModel inside the window.
        }

        var owner = Window.GetWindow(this);
        var window = new Window
        {
            Title = "Preparation tasks",
            Owner = owner,
            FontSize = 14,
            Width = 1050,
            Height = 620,
            MinWidth = 800,
            MinHeight = 450,
            SnapsToDevicePixels = true,
            UseLayoutRounding = true,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Content = new WizardTasksView { DataContext = tasks }
        };

        window.Show();
    }
}
