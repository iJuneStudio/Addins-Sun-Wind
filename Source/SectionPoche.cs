using System;
using System.Collections.Generic;

namespace SunWindStudy;

internal static class SectionPoche
{
    internal readonly record struct Crossing(double X, int Winding);

    public static void Scan(CutFace[] edges, double z, List<Crossing> hits, List<(double Left, double Right)> spans)
    {
        hits.Clear();
        spans.Clear();
        int total = 0;
        foreach (var edge in edges)
        {
            if (edge.Kind != Surface.Solid && edge.Kind != Surface.Glass) continue;
            double low = Math.Min(edge.A.Z, edge.B.Z), high = Math.Max(edge.A.Z, edge.B.Z);
            if (z < low || z >= high) continue;
            double x = edge.A.X + (edge.B.X - edge.A.X) * (z - edge.A.Z) / (edge.B.Z - edge.A.Z);
            int sign = edge.B.Z > edge.A.Z ? 1 : -1;
            hits.Add(new Crossing(x, sign));
            total += sign;
        }
        // An incomplete mesh cannot establish which side of a lone edge is solid.
        if (total != 0) return;
        hits.Sort(static (a, b) => a.X.CompareTo(b.X));
        int winding = 0;
        double left = 0;
        for (int i = 0; i < hits.Count;)
        {
            double x = hits[i].X;
            int before = winding;
            do
            {
                winding += hits[i].Winding;
                i++;
            }
            while (i < hits.Count && Math.Abs(hits[i].X - x) < .00001);
            if (before == 0 && winding != 0) left = x;
            if (before != 0 && winding == 0 && x - left > .00001) spans.Add((left, x));
        }
    }
}
