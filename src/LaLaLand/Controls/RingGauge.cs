using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace LaLaLand.Controls;

/// <summary>Circular gauge that empties clockwise from the top. Needs an explicit Width; redraws only when the value moves.</summary>
public sealed partial class RingGauge : Grid
{
    private readonly Ellipse _track = new();
    private readonly Path _arc = new() { StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private double _value = double.NaN;

    public RingGauge()
    {
        IsHitTestVisible = false;
        Children.Add(_track);
        Children.Add(_arc);
    }

    public double Thickness
    {
        get => _track.StrokeThickness;
        set => _track.StrokeThickness = _arc.StrokeThickness = value;
    }

    /// <summary>0 = empty, 1 = full circle.</summary>
    public double Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(value - _value) < 0.0005)
                return;
            _value = value;
            double size = Width, radius = (size - Thickness) / 2, centre = size / 2;
            // An arc cannot end where it starts, so a full circle stops just short of it.
            double angle = Math.Min(value, 0.9999) * 2 * Math.PI;
            Point At(double a) => new(centre + radius * Math.Sin(a), centre - radius * Math.Cos(a));
            var figure = new PathFigure { StartPoint = At(2 * Math.PI - angle) };
            figure.Segments.Add(new ArcSegment
            {
                Point = At(0),
                Size = new Size(radius, radius),
                IsLargeArc = angle > Math.PI,
                SweepDirection = SweepDirection.Clockwise,
            });
            _arc.Data = value <= 0 ? null : new PathGeometry { Figures = { figure } };
        }
    }

    public void SetBrushes(Brush track, Brush fill)
    {
        _track.Stroke = track;
        _arc.Stroke = fill;
    }
}
