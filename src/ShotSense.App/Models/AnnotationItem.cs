using System.Windows;
using System.Windows.Media;

namespace ShotSense.App.Models;

public enum AnnotationTool
{
    Select,
    Crop,
    Arrow,
    Line,
    Rectangle,
    Ellipse,
    Pen,
    Highlighter,
    StepBadge,
    Text,
    Redact,   // Recommended irreversible solid blackout
    Blur,
    Pixelate
}

public sealed class AnnotationItem
{
    public Guid Id { get; } = Guid.NewGuid();
    public AnnotationTool Tool { get; set; }
    public System.Windows.Media.Color StrokeColor { get; set; } = System.Windows.Media.Color.FromRgb(56, 189, 248);
    public double Thickness { get; set; } = 3.5;
    public double EffectIntensity { get; set; } = 16; // Gaussian radius or pixelate block size
    public System.Windows.Point Start { get; set; }
    public System.Windows.Point End { get; set; }
    public List<System.Windows.Point> Points { get; set; } = [];
    public string Text { get; set; } = string.Empty;
    public int StepNumber { get; set; } = 1;
    public double FontSize { get; set; } = 18;
    public bool Filled { get; set; }
    public double Opacity { get; set; } = 1.0;
    public bool IsBold { get; set; } = true;

    public Rect Bounds
    {
        get
        {
            if (Tool is AnnotationTool.Pen or AnnotationTool.Highlighter && Points.Count > 0)
            {
                double minX = Points.Min(p => p.X);
                double minY = Points.Min(p => p.Y);
                double maxX = Points.Max(p => p.X);
                double maxY = Points.Max(p => p.Y);
                return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
            }

            if (Tool == AnnotationTool.StepBadge)
            {
                double r = Math.Max(13, FontSize * 0.78);
                return new Rect(Start.X - r, Start.Y - r, r * 2, r * 2);
            }

            if (Tool == AnnotationTool.Text)
            {
                double estW = Math.Max(40, (Text.Length == 0 ? 4 : Text.Length) * FontSize * 0.62);
                double estH = Math.Max(FontSize * 1.45, 24);
                return new Rect(Start.X, Start.Y, estW, estH);
            }

            double x1 = Math.Min(Start.X, End.X);
            double y1 = Math.Min(Start.Y, End.Y);
            double x2 = Math.Max(Start.X, End.X);
            double y2 = Math.Max(Start.Y, End.Y);
            return new Rect(x1, y1, Math.Max(1, x2 - x1), Math.Max(1, y2 - y1));
        }
    }

    public AnnotationItem Clone() => new()
    {
        Tool = Tool,
        StrokeColor = StrokeColor,
        Thickness = Thickness,
        EffectIntensity = EffectIntensity,
        Start = Start,
        End = End,
        Points = new List<System.Windows.Point>(Points),
        Text = Text,
        StepNumber = StepNumber,
        FontSize = FontSize,
        Filled = Filled,
        Opacity = Opacity,
        IsBold = IsBold
    };

    public void Translate(double dx, double dy)
    {
        Start = new System.Windows.Point(Start.X + dx, Start.Y + dy);
        End = new System.Windows.Point(End.X + dx, End.Y + dy);
        for (int i = 0; i < Points.Count; i++)
            Points[i] = new System.Windows.Point(Points[i].X + dx, Points[i].Y + dy);
    }

    public bool HitTest(System.Windows.Point pt, double tolerance = 8)
    {
        var expanded = Bounds;
        expanded.Inflate(tolerance, tolerance);
        return expanded.Contains(pt);
    }
}
