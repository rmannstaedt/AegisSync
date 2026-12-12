using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;

namespace AegisSync.Presentation.Wpf.Behaviors;

// Animates changes in the presentation value without owning execution progress.
public static class AnimatedProgressBar
{
    public static readonly DependencyProperty TargetValueProperty =
        DependencyProperty.RegisterAttached(
            "TargetValue",
            typeof(double),
            typeof(AnimatedProgressBar),
            new PropertyMetadata(0d, OnTargetValueChanged));

    public static readonly DependencyProperty AnimationDurationMillisecondsProperty =
        DependencyProperty.RegisterAttached(
            "AnimationDurationMilliseconds",
            typeof(int),
            typeof(AnimatedProgressBar),
            new PropertyMetadata(1200));

    public static readonly DependencyProperty ResetToMinimumWhenHiddenProperty =
        DependencyProperty.RegisterAttached(
            "ResetToMinimumWhenHidden",
            typeof(bool),
            typeof(AnimatedProgressBar),
            new PropertyMetadata(false));

    private static readonly DependencyProperty HandlersAttachedProperty =
        DependencyProperty.RegisterAttached(
            "HandlersAttached",
            typeof(bool),
            typeof(AnimatedProgressBar),
            new PropertyMetadata(false));

    public static double GetTargetValue(DependencyObject element) =>
        (double)element.GetValue(TargetValueProperty);

    public static void SetTargetValue(DependencyObject element, double value) =>
        element.SetValue(TargetValueProperty, value);

    public static int GetAnimationDurationMilliseconds(DependencyObject element) =>
        (int)element.GetValue(AnimationDurationMillisecondsProperty);

    public static void SetAnimationDurationMilliseconds(DependencyObject element, int value) =>
        element.SetValue(AnimationDurationMillisecondsProperty, value);

    public static bool GetResetToMinimumWhenHidden(DependencyObject element) =>
        (bool)element.GetValue(ResetToMinimumWhenHiddenProperty);

    public static void SetResetToMinimumWhenHidden(DependencyObject element, bool value) =>
        element.SetValue(ResetToMinimumWhenHiddenProperty, value);

    private static void OnTargetValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ProgressBar progressBar || e.NewValue is not double rawTarget)
            return;

        AttachHandlers(progressBar);
        AnimateToTarget(progressBar, rawTarget);
    }

    private static void AttachHandlers(ProgressBar progressBar)
    {
        if ((bool)progressBar.GetValue(HandlersAttachedProperty))
            return;

        progressBar.SetValue(HandlersAttachedProperty, true);
        progressBar.Loaded += OnProgressBarReady;
        progressBar.IsVisibleChanged += OnProgressBarReady;
    }

    private static void OnProgressBarReady(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not ProgressBar progressBar)
            return;

        if (!progressBar.IsVisible && GetResetToMinimumWhenHidden(progressBar))
        {
            SetValueImmediately(progressBar, progressBar.Minimum);
            return;
        }

        AnimateToTarget(progressBar, GetTargetValue(progressBar));
    }

    private static void OnProgressBarReady(object sender, RoutedEventArgs e)
    {
        if (sender is ProgressBar progressBar)
            AnimateToTarget(progressBar, GetTargetValue(progressBar));
    }

    private static void AnimateToTarget(ProgressBar progressBar, double rawTarget)
    {
        var target = ClampToRange(progressBar, rawTarget);
        if (!progressBar.IsLoaded)
            return;

        var current = ClampToRange(progressBar, progressBar.Value);
        if (!progressBar.IsVisible)
        {
            SetValueImmediately(
                progressBar,
                GetResetToMinimumWhenHidden(progressBar) ? progressBar.Minimum : target);
            return;
        }

        if (progressBar.IsIndeterminate)
        {
            SetValueImmediately(progressBar, target);
            return;
        }

        var durationMs = GetAnimationDurationMilliseconds(progressBar);
        if (durationMs <= 0 ||
            target < current ||
            Math.Abs(target - current) < 0.01)
        {
            SetValueImmediately(progressBar, target);
            return;
        }

        var animation = new DoubleAnimation
        {
            From = current,
            To = target,
            Duration = TimeSpan.FromMilliseconds(durationMs),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };

        progressBar.BeginAnimation(RangeBase.ValueProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private static void SetValueImmediately(ProgressBar progressBar, double value)
    {
        progressBar.BeginAnimation(RangeBase.ValueProperty, null);
        progressBar.SetCurrentValue(RangeBase.ValueProperty, value);
    }

    private static double ClampToRange(ProgressBar progressBar, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return progressBar.Minimum;

        return Math.Clamp(value, progressBar.Minimum, progressBar.Maximum);
    }
}
