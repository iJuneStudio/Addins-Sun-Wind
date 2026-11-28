using System;
using System.Collections.Generic;
using System.Threading;

namespace SunWindStudy;

internal readonly record struct TunnelInlet(double From, double Speed)
{
    public string Source { get; init; }
}
internal readonly record struct FlowPoint(V Position, double SpeedRatio);
internal readonly record struct FlowArrow(V Position, V Toward);
internal sealed record IndoorTrace(FlowPoint[] Points, bool HasEntry, bool HasExit);
internal sealed record FlowResult(TunnelInlet Inlet, double Z, double CellFeet, int SolidCells,
    FlowPoint[][] Traces, FlowArrow[] Arrows)
{
    public FlowPoint[][] VolumeTraces { get; init; }
    public FlowArrow[] VolumeArrows { get; init; }
    public IndoorTrace[] IndoorTraces { get; init; }
    public FlowArrow[] IndoorArrows { get; init; }
    public WindOpening[] Openings { get; init; }
    public int DoorCount { get; init; }
    public int WindowCount { get; init; }
    public int EstimatedOpeningCuts { get; init; }
    public bool IsVolume => VolumeTraces != null;
}

internal static class TunnelSolver
{
    internal const int Columns = 150, Rows = 96, Iterations = 1180, TraceSteps = 540;
    internal const float InletLatticeSpeed = .085f;
    private const float Tau = .555f;
    private static readonly int[] X = { 0, 1, 0, -1, 0, 1, -1, -1, 1 };
    private static readonly int[] Y = { 0, 0, 1, 0, -1, 1, 1, -1, -1 };
    private static readonly int[] Opposite = { 0, 3, 4, 1, 2, 7, 8, 5, 6 };
    private static readonly float[] Weight = { 4f/9, 1f/9, 1f/9, 1f/9, 1f/9, 1f/36, 1f/36, 1f/36, 1f/36 };

    public static FlowResult Solve(Scene scene, V center, double span, double z, Rotation rotation, TunnelInlet inlet,
        CancellationToken token)
    {
        var grid = new Domain(center, span, z, Climate.Bearing(scene.North, inlet.From + 180));
        var solid = new bool[Columns * Rows];
        // Exterior concept mask. Project faces reaching the study level onto the tunnel plane.
        foreach (var t in scene.Building)
            grid.Paint(rotation.Apply(t), solid);
        if (Array.FindIndex(solid, value => value) < 0)
            throw new InvalidOperationException("No solid footprint at this level. Choose a lower plan level.");
        token.ThrowIfCancellationRequested();
        foreach (var t in scene.Site)
            grid.Paint(t, solid);

        var (u, v) = Velocity(solid, token);
        var traces = new List<FlowPoint[]>();
        // Closely spaced upstream seeds resolve bypass streams. Wake seeds reveal slow or returning flow.
        for (double y = 5; y <= Rows - 6; y += 2.75)
            Trace(2.5, y);
        for (int x = 42; x <= 110; x += 5)
        {
            for (int y = 25; y <= 70; y += 5)
            {
                int cell = y * Columns + x;
                if (!solid[cell] && Math.Abs(v[cell]) > .009f && u[cell] < InletLatticeSpeed * .65f)
                    Trace(x, y, 80);
            }
        }
        return new FlowResult(inlet, z, grid.CellFeet, Array.FindAll(solid, value => value).Length,
            traces.ToArray(), ArrowSamples(traces, center, grid.CellFeet));

        void Trace(double x, double y, int steps = TraceSteps)
        {
            token.ThrowIfCancellationRequested();
            var points = new List<FlowPoint>();
            for (int i = 0; i < steps; i++)
            {
                if (!Sample(solid, u, v, x, y, out var a) || a.Length < .0004) break;
                double dt = 5.5;
                if (!Sample(solid, u, v, x + a.X * dt * .5, y + a.Y * dt * .5, out var b)) break;
                double nextX = x + b.X * dt, nextY = y + b.Y * dt;
                if (!Sample(solid, u, v, nextX, nextY, out _)) break;
                points.Add(new FlowPoint(grid.World(x, y), a.Length / InletLatticeSpeed));
                x = nextX;
                y = nextY;
            }
            if (points.Count > 10) traces.Add(points.ToArray());
        }
    }

    internal static FlowArrow[] ArrowSamples(IEnumerable<FlowPoint[]> traces, V origin, double cell, bool volumetric = false)
    {
        var arrows = new List<FlowArrow>();
        var occupied = new HashSet<(int X, int Y, int Z)>();
        double spacing = cell * 7.5;
        double bin = cell * 3.4;
        foreach (var trace in traces)
        {
            double distance = 0;
            double next = spacing * .55;
            for (int i = 1; i < trace.Length; i++)
            {
                V start = trace[i - 1].Position;
                V delta = trace[i].Position - start;
                double length = delta.Length;
                if (length < 1e-7) continue;
                while (next <= distance + length)
                {
                    V point = start + delta * ((next - distance) / length);
                    V relative = point - origin;
                    var key = ((int)Math.Floor(relative.X / bin), (int)Math.Floor(relative.Y / bin),
                        volumetric ? (int)Math.Floor(relative.Z / bin) : 0);
                    if (occupied.Add(key))
                        arrows.Add(new FlowArrow(point, delta * (1 / length)));
                    next += spacing;
                }
                distance += length;
            }
        }
        return arrows.ToArray();
    }

    internal static (float[] U, float[] V) Velocity(bool[] solid, CancellationToken token)
    {
        int cells = Columns * Rows;
        var f = new float[cells * 9];
        var next = new float[f.Length];
        var inlet = new float[9];
        for (int k = 0; k < 9; k++) inlet[k] = Equilibrium(k, 1, InletLatticeSpeed, 0);
        for (int i = 0; i < cells; i++)
            if (!solid[i]) Array.Copy(inlet, 0, f, i * 9, 9);

        for (int step = 0; step < Iterations; step++)
        {
            if (step % 16 == 0) token.ThrowIfCancellationRequested();
            for (int y = 1; y < Rows - 1; y++)
            {
                for (int x = 1; x < Columns - 1; x++)
                {
                    int cell = y * Columns + x;
                    if (solid[cell]) continue;
                    int at = cell * 9;
                    Moment(f, at, out float rho, out float ux, out float uy);
                    for (int k = 0; k < 9; k++)
                    {
                        float post = f[at + k] + (Equilibrium(k, rho, ux, uy) - f[at + k]) / Tau;
                        int other = cell + Y[k] * Columns + X[k];
                        if (solid[other])
                            next[at + Opposite[k]] = post;
                        else
                            next[other * 9 + k] = post;
                    }
                }
            }

            // Equilibrium far field at the inlet and lateral edges. The outlet uses zero-gradient outflow.
            for (int y = 0; y < Rows; y++)
            {
                int left = y * Columns * 9, right = left + (Columns - 1) * 9;
                Array.Copy(inlet, 0, next, left, 9);
                Array.Copy(f, right - 9, next, right, 9);
            }
            for (int x = 0; x < Columns; x++)
            {
                Array.Copy(inlet, 0, next, x * 9, 9);
                Array.Copy(inlet, 0, next, ((Rows - 1) * Columns + x) * 9, 9);
            }

            // The interior push skips the outer cells. Supply the incoming populations from those cells.
            for (int y = 1; y < Rows - 1; y++)
            {
                SupplyBoundaryCell(next, 1, y);
                SupplyBoundaryCell(next, Columns - 2, y);
            }
            for (int x = 2; x < Columns - 2; x++)
            {
                SupplyBoundaryCell(next, x, 1);
                SupplyBoundaryCell(next, x, Rows - 2);
            }

            (f, next) = (next, f);
        }

        var u = new float[cells];
        var v = new float[cells];
        for (int i = 0; i < cells; i++)
        {
            if (solid[i]) continue;
            Moment(f, i * 9, out var rho, out u[i], out v[i]);
            if (!float.IsFinite(rho) || rho < .8f || rho > 1.2f ||
                !float.IsFinite(u[i]) || !float.IsFinite(v[i]) || Math.Abs(u[i]) > .3f || Math.Abs(v[i]) > .3f)
                throw new InvalidOperationException("The 2D tunnel produced an unstable field for this geometry.");
        }
        return (u, v);
    }

    private static void SupplyBoundaryCell(float[] next, int x, int y)
    {
        int cell = y * Columns + x;
        for (int k = 1; k < 9; k++)
        {
            int sx = x - X[k], sy = y - Y[k];
            if (sx == 0 || sx == Columns - 1 || sy == 0 || sy == Rows - 1)
                next[cell * 9 + k] = next[(sy * Columns + sx) * 9 + k];
        }
    }

    private static float Equilibrium(int k, float rho, float ux, float uy)
    {
        float e = ux * X[k] + uy * Y[k];
        return Weight[k] * rho * (1 + 3 * e + 4.5f * e * e - 1.5f * (ux * ux + uy * uy));
    }

    private static void Moment(float[] f, int i, out float rho, out float ux, out float uy)
    {
        float f0 = f[i], e = f[i+1], n = f[i+2], w = f[i+3], s = f[i+4];
        float ne = f[i+5], nw = f[i+6], sw = f[i+7], se = f[i+8];
        rho = f0 + e + n + w + s + ne + nw + sw + se;
        ux = (e + ne + se - w - nw - sw) / rho;
        uy = (n + ne + nw - s - sw - se) / rho;
    }

    private static bool Sample(bool[] solid, float[] u, float[] v, double x, double y, out V velocity)
    {
        velocity = default;
        if (x < 1 || x >= Columns - 2 || y < 1 || y >= Rows - 2) return false;
        if (solid[(int)Math.Round(y) * Columns + (int)Math.Round(x)]) return false;
        int ix = (int)x, iy = (int)y, a = iy * Columns + ix;
        double fx = x - ix, fy = y - iy;
        double Blend(float[] field) =>
            (field[a] * (1 - fx) + field[a+1] * fx) * (1 - fy)
            + (field[a+Columns] * (1 - fx) + field[a+Columns+1] * fx) * fy;
        velocity = new V(Blend(u), Blend(v));
        return true;
    }

    private sealed class Domain(V center, double span, double z, V forward)
    {
        private readonly V across = new(-forward.Y, forward.X);
        public double CellFeet => span / 22;
        public V World(double x, double y) =>
            new V(center.X, center.Y, z) + forward * ((x - Columns * .37) * CellFeet)
                + across * ((y - (Rows - 1) * .5) * CellFeet);
        private V Grid(V world)
        {
            V delta = world - center;
            return new V(delta.Dot(forward) / CellFeet + Columns * .37,
                delta.Dot(across) / CellFeet + (Rows - 1) * .5);
        }

        public void Paint(Tri t, bool[] solid)
        {
            if (t.Kind is not (Surface.Solid or Surface.Glass) || Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z)) < z)
                return;
            V a = Grid(t.A), b = Grid(t.B), c = Grid(t.C);
            double area = Cross(a, b, c);
            if (Math.Abs(area) < 1e-7) return;
            int left = Math.Max(3, (int)Math.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X))));
            int right = Math.Min(Columns - 4, (int)Math.Floor(Math.Max(a.X, Math.Max(b.X, c.X))));
            int bottom = Math.Max(3, (int)Math.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
            int top = Math.Min(Rows - 4, (int)Math.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
            for (int y = bottom; y <= top; y++)
            {
                for (int x = left; x <= right; x++)
                {
                    V p = new(x, y);
                    if (Cross(a, b, p) / area >= -.00001 && Cross(b, c, p) / area >= -.00001 &&
                        Cross(c, a, p) / area >= -.00001)
                        solid[y * Columns + x] = true;
                }
            }
        }

        private static double Cross(V a, V b, V c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
    }
}






