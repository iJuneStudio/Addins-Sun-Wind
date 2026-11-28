using System;
using System.Collections.Generic;

namespace SunWindStudy;

internal readonly record struct WindOpening(V Center, V Along, double Width, double Height, double Depth)
{
    public V Normal => new(-Along.Y, Along.X);
    public double Bottom => Center.Z - Height * .5;
    public double Top => Center.Z + Height * .5;
    public WindOpening Rotate(Rotation pose) => this with { Center = pose.Apply(Center), Along = pose.Vector(Along) };
}

internal sealed record WindModel(Tri[] Barriers, WindOpening[] Openings, int Doors, int Windows, int EstimatedCuts);

internal static class WindAperture
{
    public static bool HasGap(Occluders wall, WindOpening opening)
    {
        V reach = opening.Normal * (opening.Depth * .5 + .05);
        // Preserve an existing cut even when a custom family origin is off-center.
        foreach (double x in new[] { 0.0, -.3, .3 })
            foreach (double z in new[] { 0.0, -.23, .23 })
            {
                V point = opening.Center + opening.Along * (opening.Width * x) + new V(0, 0, opening.Height * z);
                if (!wall.Crosses(point - reach, point + reach)) return true;
            }
        return false;
    }

    // Remove only the part of a host-wall triangle inside the fallback opening prism.
    public static Tri[] Cut(IEnumerable<Tri> mesh, WindOpening opening)
    {
        var result = new List<Tri>();
        V normal = opening.Normal;
        foreach (var triangle in mesh)
        {
            V a = Local(triangle.A), b = Local(triangle.B), c = Local(triangle.C);
            if (Outside(a.X, b.X, c.X, opening.Width * .5) ||
                Outside(a.Y, b.Y, c.Y, opening.Depth * .5) ||
                Outside(a.Z, b.Z, c.Z, opening.Height * .5))
            {
                result.Add(triangle);
                continue;
            }
            var inside = new List<V>(6) { a, b, c };
            var remaining = new List<V>(6);
            var outside = new List<V>(6);
            for (int plane = 0; plane < 6 && inside.Count > 0; plane++)
            {
                int axis = plane / 2;
                double limit = (axis == 0 ? opening.Width : axis == 1 ? opening.Depth : opening.Height) * .5;
                double sign = (plane & 1) == 0 ? 1 : -1;
                remaining.Clear();
                outside.Clear();
                V previous = inside[^1];
                double from = sign * previous.At(axis) - limit;
                foreach (V point in inside)
                {
                    double to = sign * point.At(axis) - limit;
                    if ((from > 0) != (to > 0))
                    {
                        V intersection = previous + (point - previous) * (from / (from - to));
                        remaining.Add(intersection);
                        outside.Add(intersection);
                    }
                    (to > 0 ? outside : remaining).Add(point);
                    previous = point;
                    from = to;
                }
                for (int i = 2; i < outside.Count; i++)
                {
                    V p = outside[0], q = outside[i - 1], r = outside[i];
                    V area = (q - p).Cross(r - p);
                    if (area.Dot(area) <= 1e-16) continue;
                    result.Add(triangle with { A = World(p), B = World(q), C = World(r) });
                }
                (inside, remaining) = (remaining, inside);
            }
        }
        return result.ToArray();

        V Local(V p)
        {
            V delta = p - opening.Center;
            return new V(delta.Dot(opening.Along), delta.Dot(normal), delta.Z);
        }
        V World(V p) => opening.Center + opening.Along * p.X + normal * p.Y + new V(0, 0, p.Z);
        static bool Outside(double a, double b, double c, double bound) =>
            (a < -bound && b < -bound && c < -bound) || (a > bound && b > bound && c > bound);
    }
}
