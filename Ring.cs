using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace UsageRings;

/// <summary>
/// One Apple Activity-style ring: a soft tinted track with a gradient arc and round caps.
/// Several are stacked concentrically. Percent is a dependency property so it can animate.
/// </summary>
public class Ring : FrameworkElement
{
    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent), typeof(double), typeof(Ring),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Percent
    {
        get => (double)GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    public Color Color { get; set; } = Colors.White;
    public double Radius { get; set; } = 50;
    public double Thickness { get; set; } = 12;
    public bool LightTheme { get; set; }

    public void AnimateTo(double target)
    {
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(900))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        BeginAnimation(PercentProperty, anim);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = Radius;

        var trackColor = Color.FromArgb(LightTheme ? (byte)45 : (byte)55, Color.R, Color.G, Color.B);
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(trackColor), Thickness), c, r, r);

        double pct = Math.Clamp(Percent, 0, 100);
        if (pct <= 0.05) return;

        // Gradient runs from a lighter tint at the start of the arc to the full color at its head.
        var light = Lerp(Color, Colors.White, 0.35);
        double angle = Math.Max(pct / 100 * 360, 0.5);
        Point At(double deg)
        {
            double rad = (deg - 90) * Math.PI / 180;
            return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
        }

        var brush = new LinearGradientBrush(light, Color, new Point(0, 0), new Point(1, 1))
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = At(0),
            EndPoint = angle > 180 ? At(angle * 0.6) : At(angle),
        };
        var pen = new Pen(brush, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        if (angle >= 359.9)
        {
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color), Thickness), c, r, r);
            return;
        }

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(At(0), false, false);
            ctx.ArcTo(At(angle), new Size(r, r), 0, angle > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
