using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using static SunWindStudy.StyleKit;

namespace SunWindStudy;

internal static class SceneMaterials
{
    public static Point Uv(V p, Surface surface) => surface switch
    {
        Surface.Ground or Surface.Road => new Point(p.X / 8, p.Y / 8),
        Surface.Tree => new Point((p.X + p.Y) / 6, p.Z / 6),
        Surface.Glass => new Point((p.X + p.Y) * .15, p.Z * .11),
        _ => default
    };

    public static Material Make(uint color, Surface surface)
    {
        Brush baseColor;
        if (surface == Surface.Glass)
        {
            var reflection = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1), SpreadMethod = GradientSpreadMethod.Reflect
            };
            reflection.GradientStops.Add(new GradientStop(Color.FromRgb(49, 82, 106), 0));
            reflection.GradientStops.Add(new GradientStop(Color.FromRgb(100, 166, 194), .29));
            reflection.GradientStops.Add(new GradientStop(Color.FromRgb(165, 213, 228), .48));
            reflection.GradientStops.Add(new GradientStop(Color.FromRgb(83, 135, 163), .64));
            reflection.GradientStops.Add(new GradientStop(Color.FromRgb(58, 105, 133), 1));
            reflection.Freeze();
            baseColor = reflection;
        }
        else if (surface is Surface.Ground or Surface.Road or Surface.Tree)
            baseColor = Tile(color, surface);
        else
            baseColor = Ink(color);

        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(baseColor));
        if (surface == Surface.Glass)
        {
            group.Children.Add(new SpecularMaterial(Ink(0xDDF5FF, 128), 28));
            group.Children.Add(new EmissiveMaterial(Ink(0x32586D, 74)));
        }
        else if (surface == Surface.Solid)
            group.Children.Add(new SpecularMaterial(Ink(0xEEE7D8, 27), 15));
        group.Freeze();
        return group;
    }

    private static Brush Tile(uint color, Surface kind)
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        double amount = kind == Surface.Ground ? 14 : kind == Surface.Tree ? 18 : 8;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                uint hash = unchecked((uint)(x * 709607 + y * 131869) * 2654435761u);
                hash ^= hash >> 13;
                double noise = ((hash & 255) / 255.0 - .5) * amount
                    + 2.2 * Math.Sin(x * Math.PI / 8) * Math.Cos(y * Math.PI / 8);
                int i = (y * size + x) * 4;
                pixels[i] = Channel(0, noise);
                pixels[i + 1] = Channel(8, noise);
                pixels[i + 2] = Channel(16, noise);
                pixels[i + 3] = 255;
            }
        }
        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        image.Freeze();
        var brush = new ImageBrush(image)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 1, 1),
            Stretch = Stretch.Fill
        };
        brush.Freeze();
        return brush;

        byte Channel(int shift, double noise) => (byte)Math.Clamp(Math.Round(((color >> shift) & 255) + noise), 0, 255);
    }
}
