using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace AegisSync.Presentation.Wpf.Views;

// Gives the pointer time to reach the popup without taking focus or capturing the mouse.
internal sealed class ReviewActionHover
{
    private readonly Popup _popup;
    private readonly Panel _choices;
    private readonly Func<Button, IReadOnlyList<Button>> _buildChoices;
    private readonly DispatcherTimer _openDelay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _closeDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Button? _anchor;
    private Window? _window;

    public ReviewActionHover(Popup popup, Panel choices, Func<Button, IReadOnlyList<Button>> buildChoices)
    {
        _popup = popup;
        _choices = choices;
        _buildChoices = buildChoices;
        _openDelay.Tick += (_, _) => Open();
        _closeDelay.Tick += (_, _) => Close();
        popup.Child.MouseEnter += (_, _) => _closeDelay.Stop();
        popup.Child.MouseLeave += (_, _) =>
        {
            if (IsOpen)
                _closeDelay.Start();
        };
    }

    public bool IsOpen => _popup.IsOpen;

    public void EnterAnchor(Button anchor)
    {
        if (ReferenceEquals(_anchor, anchor))
        {
            _closeDelay.Stop();
            return;
        }

        Close();
        if (!anchor.IsEnabled || !anchor.IsVisible)
            return;

        _anchor = anchor;
        anchor.Unloaded += OnAnchorUnloaded;
        anchor.DataContextChanged += OnAnchorChanged;
        anchor.IsEnabledChanged += OnAnchorChanged;
        _window = Window.GetWindow(anchor);
        if (_window is not null)
            _window.Deactivated += OnWindowDeactivated;
        _openDelay.Start();
    }

    public void LeaveAnchor(Button anchor)
    {
        if (!ReferenceEquals(_anchor, anchor))
            return;

        if (IsOpen)
            _closeDelay.Start();
        else
            Close();
    }

    public void Close()
    {
        _openDelay.Stop();
        if (_anchor is not null)
        {
            _anchor.Unloaded -= OnAnchorUnloaded;
            _anchor.DataContextChanged -= OnAnchorChanged;
            _anchor.IsEnabledChanged -= OnAnchorChanged;
            _anchor = null;
        }
        if (_window is not null)
        {
            _window.Deactivated -= OnWindowDeactivated;
            _window = null;
        }

        _popup.IsOpen = false;
        _popup.PlacementTarget = null;
        _choices.Children.Clear();
        _closeDelay.Stop();
    }

    private void Open()
    {
        _openDelay.Stop();
        if (_anchor is not { IsVisible: true, IsEnabled: true } anchor)
        {
            Close();
            return;
        }

        var choices = _buildChoices(anchor);
        if (choices.Count == 0)
        {
            Close();
            return;
        }

        foreach (var choice in choices)
            _choices.Children.Add(choice);

        _popup.PlacementTarget = anchor;
        _popup.IsOpen = true;
    }

    private void OnAnchorUnloaded(object sender, RoutedEventArgs e) => Close();
    private void OnAnchorChanged(object sender, DependencyPropertyChangedEventArgs e) => Close();
    private void OnWindowDeactivated(object? sender, EventArgs e) => Close();
}
