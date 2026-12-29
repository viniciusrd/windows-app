using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

public class SectionReveal : Decorator
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(SectionReveal),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty,value); }

    public void SetExpanded(bool expanded)
    {
        double start = Progress;
        double end = expanded ? 1 : 0;
        BeginAnimation(ProgressProperty,null);
        Progress = end;
        IsEnabled = expanded;
        IsHitTestVisible = expanded;
        if (IsVisible && SystemParameters.ClientAreaAnimation && start != end)
            BeginAnimation(ProgressProperty,new DoubleAnimation(start,end,TimeSpan.FromMilliseconds(240)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            });
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Child == null) return default;
        Child.Measure(new Size(available.Width,double.PositiveInfinity));
        return new Size(Child.DesiredSize.Width,Child.DesiredSize.Height * Progress);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Child?.Arrange(new Rect(0,0,final.Width,Child.DesiredSize.Height));
        Opacity = Progress;
        return final;
    }
}
