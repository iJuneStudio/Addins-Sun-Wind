using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SunWindStudy;

internal static class StyleKit
{
    public static readonly Brush Blue = Ink(0x0659DF);
    public static readonly Brush Text = Ink(0x1B2533);
    public static readonly Brush Muted = Ink(0x56677A);
    public static readonly Brush Border = Ink(0xC8D1DE);
    public static readonly Brush Paper = Ink(0xF5F7FA);
    public static readonly Brush Cyan = Ink(0x49DFF6);
    public static readonly Brush Amber = Ink(0xF4AE27);
    public static readonly uint[] FlowColors = { 0x327CCC, 0x06BFD4, 0x18AA8A, 0xF3AB2D };
    public static int FlowBand(double speed) => speed < .66 ? 0 : speed < 1.03 ? 1 : speed < 1.17 ? 2 : 3;

    public static SolidColorBrush Ink(uint rgb, byte alpha = 255)
    {
        var b = new SolidColorBrush(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        b.Freeze();
        return b;
    }

    public static Pen Stroke(Brush brush, double width = 1, bool dashed = false)
    {
        var p = new Pen(brush, width);
        if (dashed) p.DashStyle = DashStyles.Dash;
        p.Freeze();
        return p;
    }

    public static DrawingImage Icon(string key, double size)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 32, 32));
            var pen = Stroke(Blue, 1.8);
            void Line(double x, double y, double a, double b) => dc.DrawLine(pen, new Point(x, y), new Point(a, b));
            void Path(string path, Brush fill = null) => dc.DrawGeometry(fill, pen, Geometry.Parse(path));
            switch (key)
            {
                case "sun":
                    var amber = Stroke(Amber, 1.7);
                    dc.DrawEllipse(Ink(0xFFE29D), amber, new Point(10, 15), 5, 5);
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4;
                        dc.DrawLine(amber, new Point(10 + 7 * Math.Cos(a), 15 + 7 * Math.Sin(a)),
                            new Point(10 + 9 * Math.Cos(a), 15 + 9 * Math.Sin(a)));
                    }
                    Path("M20,11 H27 Q31,11 30,8 Q29,5 26,8 M18,16 H28 M19,21 H25 Q29,21 28,24 Q27,27 24,25");
                    break;
                case "tunnel":
                    Path("M3,8 C10,8 10,3 17,4 S23,8 29,8 M3,16 C9,16 10,10 16,10 H22 L28,16 M3,24 C11,24 10,29 17,28 S23,24 29,24");
                    Path("M24,13 L29,16 24,19");
                    break;
                case "play": Path("M10,5 L26,16 10,27 Z"); break;
                case "settings":
                    Line(5, 8, 27, 8); Line(5, 16, 27, 16); Line(5, 24, 27, 24);
                    dc.DrawEllipse(Brushes.White, pen, new Point(12, 8), 3, 3);
                    dc.DrawEllipse(Brushes.White, pen, new Point(21, 16), 3, 3);
                    dc.DrawEllipse(Brushes.White, pen, new Point(15, 24), 3, 3);
                    break;
                case "results": Path("M5,26 V17 H10 V26 Z M13,26 V12 H18 V26 Z M21,26 V6 H26 V26 Z"); break;
                case "export": Path("M7,4 H20 L26,10 V28 H7 Z M20,4 V10 H26 M11,15 H22 M11,20 H22 M11,24 H18"); break;
                case "help":
                    dc.DrawEllipse(null, pen, new Point(16, 16), 11, 11);
                    Path("M12,12 Q12,8 16,8 Q21,8 21,12 Q21,15 17,16 L16,19");
                    dc.DrawEllipse(Blue, null, new Point(16, 23), 1, 1);
                    break;
                case "plan": Path("M4,4 H28 V28 H4 Z M13,4 V17 H4 M13,12 H28 M21,12 V28 M4,22 H14"); break;
                case "section": Path("M4,23 V9 H28 V23 M10,23 V16 H22 V23 M16,5 V26 M12,10 L16,6 20,10"); break;
                default: Path("M16,3 L28,10 V22 L16,29 4,22 V10 Z M4,10 L16,17 28,10 M16,17 V29"); break;
            }
        }
        drawing.Freeze();
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    public static TextBlock Label(string text, double size = 13, bool bold = false, Brush brush = null) =>
        new() { Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = brush ?? Text, VerticalAlignment = VerticalAlignment.Center };

    public static Button Button(string label, Action action, string icon = null, bool active = false)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon != null)
            stack.Children.Add(new Image { Source = Icon(icon, 18), Width = 18, Height = 18, Margin = new Thickness(0, 0, 7, 0) });
        stack.Children.Add(Label(label, 13, active, active ? Blue : Text));
        var b = new Button { Content = stack, Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(0, 0, 6, 0),
            Background = active ? Ink(0xDCEBFF) : Brushes.White, BorderBrush = active ? Blue : Border,
            VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null };
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        b.Click += (_, _) => action();
        return b;
    }

    public static void Write(DrawingContext dc, string text, Point p, double size = 13, Brush brush = null, bool bold = false)
    {
        var fmt = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal,
                FontStretches.Normal), size, brush ?? Text, 1);
        dc.DrawText(fmt, p);
    }

    public static void Arrow(DrawingContext dc, Point start, Point end, Brush brush, double width, bool dash = false)
    {
        Vector v = end - start;
        if (v.Length < 2) return;
        v.Normalize();
        Vector n = new(-v.Y, v.X);
        dc.DrawLine(Stroke(brush, width, dash), start, end - v * 3);
        Polygon(dc, brush, null, end, end - v * 10 + n * 4, end - v * 10 - n * 4);
    }

    public static void Polygon(DrawingContext dc, Brush brush, Pen pen, params Point[] points)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(points[0], brush != null, true);
            for (int i = 1; i < points.Length; i++) c.LineTo(points[i], true, false);
        }
        g.Freeze();
        dc.DrawGeometry(brush, pen, g);
    }
}


