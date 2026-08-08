using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace FastLoad.App;

public static class ProgressAnimation
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached(
        "Target", typeof(double), typeof(ProgressAnimation), new PropertyMetadata(0d, OnTargetChanged));

    public static void SetTarget(DependencyObject element, double value) => element.SetValue(TargetProperty, value);
    public static double GetTarget(DependencyObject element) => (double)element.GetValue(TargetProperty);

    private static void OnTargetChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not ProgressBar progress || args.NewValue is not double target) return;
        target = Math.Clamp(target, progress.Minimum, progress.Maximum);
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            progress.BeginAnimation(ProgressBar.ValueProperty, null);
            progress.Value = target;
            return;
        }
        var animation = new DoubleAnimation(progress.Value, target, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) => progress.Value = target;
        progress.BeginAnimation(ProgressBar.ValueProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }
}
