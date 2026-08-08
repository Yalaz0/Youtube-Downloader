using System.Windows;
using System.Windows.Media;

namespace FastLoad.App.Controls;

public sealed class ThroughputSparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(ThroughputSparkline),
        new FrameworkPropertyMetadata(Array.Empty<double>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double> Values
    {
        get => (IReadOnlyList<double>)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (Values.Count < 2 || ActualWidth <= 0 || ActualHeight <= 0) return;
        var maximum = Values.Max();
        if (maximum <= 0) return;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(0, ActualHeight - Values[0] / maximum * ActualHeight), false, false);
            for (var i = 1; i < Values.Count; i++)
                context.LineTo(new Point(i * ActualWidth / (Values.Count - 1), ActualHeight - Values[i] / maximum * ActualHeight), true, false);
        }
        geometry.Freeze();
        var brush = TryFindResource("AccentBrush") as Brush ?? SystemColors.HighlightBrush;
        drawingContext.DrawGeometry(null, new Pen(brush, 1.5), geometry);
    }
}
