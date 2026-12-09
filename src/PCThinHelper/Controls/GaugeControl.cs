using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCThinHelper.Controls;

/// <summary>纯 WPF 自绘仪表盘：圆环 + 中心数值 + 说明，零第三方依赖。</summary>
public sealed class GaugeControl : Control
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(GaugeControl),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterTextProperty = DependencyProperty.Register(
        nameof(CenterText), typeof(string), typeof(GaugeControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SubTextProperty = DependencyProperty.Register(
        nameof(SubText), typeof(string), typeof(GaugeControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CaptionProperty = DependencyProperty.Register(
        nameof(Caption), typeof(string), typeof(GaugeControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(GaugeControl),
        new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string CenterText
    {
        get => (string)GetValue(CenterTextProperty);
        set => SetValue(CenterTextProperty, value);
    }

    public string SubText
    {
        get => (string)GetValue(SubTextProperty);
        set => SetValue(SubTextProperty, value);
    }

    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public Brush Accent
    {
        get => (Brush)GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var centerY = (height - 18) / 2d;
        var radius = Math.Max(12d, Math.Min(width, height - 24) / 2d - 8d);
        var thickness = Math.Max(5d, radius * 0.13d);
        var center = new Point(width / 2d, centerY);

        var track = new Pen(new SolidColorBrush(Color.FromRgb(0x2C, 0x37, 0x4A)), thickness);
        context.DrawGeometry(null, track, BuildArc(center, radius, -90d, 359.99d));

        var value = GaugeMath.Clamp(Value);
        if (value > 0)
        {
            var foreground = new Pen(Accent, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            context.DrawGeometry(null, foreground,
                BuildArc(center, radius, -90d, Math.Max(0.6d, GaugeMath.SweepAngle(value))));
        }

        DrawCentered(context, CenterText, center.X, center.Y - 8d, Math.Max(16d, radius * 0.44d),
            FontWeights.SemiBold, Brushes.White);
        DrawCentered(context, SubText, center.X, center.Y + 15d, 10.5d,
            FontWeights.Normal, new SolidColorBrush(Color.FromRgb(0xB9, 0xC3, 0xD1)));
        DrawCentered(context, Caption, width / 2d, height - 11d, 12d,
            FontWeights.Normal, new SolidColorBrush(Color.FromRgb(0x8F, 0x9C, 0xAF)));
    }

    private static StreamGeometry BuildArc(Point center, double radius, double startAngle, double sweepAngle)
    {
        var geometry = new StreamGeometry();
        using (var geometryContext = geometry.Open())
        {
            var start = PointAt(center, radius, startAngle);
            var end = PointAt(center, radius, startAngle + sweepAngle);
            geometryContext.BeginFigure(start, false, false);
            geometryContext.ArcTo(
                end,
                new Size(radius, radius),
                0d,
                sweepAngle > 180d,
                SweepDirection.Clockwise,
                true,
                true);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point PointAt(Point center, double radius, double angle)
    {
        var radians = angle * Math.PI / 180d;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }

    private static void DrawCentered(
        DrawingContext context, string text, double centerX, double centerY,
        double size, FontWeight weight, Brush brush)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal);
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            typeface,
            size,
            brush,
            1.0)
        {
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        context.DrawText(formatted, new Point(centerX - formatted.Width / 2d, centerY - formatted.Height / 2d));
    }
}

public static class GaugeMath
{
    public static double Clamp(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? 0d : Math.Clamp(value, 0d, 100d);

    public static double SweepAngle(double value) => Clamp(value) * 3.6d;
}
