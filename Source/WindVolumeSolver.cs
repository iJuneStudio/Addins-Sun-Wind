using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SunWindStudy;

internal static class WindVolumeSolver
{
    internal const int Columns = 80, Rows = 48, Floors = 28, Iterations = 450;
    internal const float GridInlet = .10f;
    private const float Omega = 1 / .56f;
    private const int Q = 19, Slab = Columns * Rows;
    private static readonly int[] X = { 0, 1, -1, 0, 0, 0, 0, 1, -1, 1, -1, 1, -1, 1, -1, 0, 0, 0, 0 };
    private static readonly int[] Y = { 0, 0, 0, 1, -1, 0, 0, 1, -1, -1, 1, 0, 0, 0, 0, 1, -1, 1, -1 };
    private static readonly int[] Z = { 0, 0, 0, 0, 0, 1, -1, 0, 0, 0, 0, 1, -1, -1, 1, 1, -1, -1, 1 };

    public static FlowResult Solve(Scene scene, V center, double span, double height, double ground, double cutZ,
        Rotation pose, TunnelInlet inlet, CancellationToken token, bool openings = false)
    {
        double cell = openings ? Math.Max(span / 28, height / 20) : Math.Max(span / 16, height / 15);
        var grid = new Domain(center, ground, cell, Climate.Bearing(scene.North, inlet.From + 180));
        var windModel = openings ? scene.WindWithOpenings : null;
        var portals = windModel?.Openings.Select(o => o.Rotate(pose)).ToArray() ?? Array.Empty<WindOpening>();
        var building = (windModel?.Barriers ?? scene.Building).Select(pose.Apply).ToArray();
        var roof = new double[Slab];
        foreach (var t in building) grid.Paint(t, roof);
        if (!roof.Any(h => h >= 1))
            throw new InvalidOperationException("The 3D wind domain does not contain a usable building mass.");
        token.ThrowIfCancellationRequested();
        var tops = openings ? new double[Slab] : roof;
        foreach (var t in scene.Site) grid.Paint(t, tops);

        var solid = new bool[Slab * Floors];
        Array.Fill(solid, true, 0, Slab);
        int obstacleCells = 0;
        for (int i = 0; i < Slab; i++)
        {
            for (int z = 1; z <= Math.Min(Floors - 4, Math.Floor(tops[i])); z++)
            {
                solid[z * Slab + i] = true;
                obstacleCells++;
            }
        }
        Occluders walls = openings ? new Occluders(building.Where(t => t.Kind is Surface.Solid or Surface.Glass), true) : null;
        var links = walls == null ? null : grid.WallLinks(building, walls, solid, token);
        var velocity = Velocity(solid, token, blockedLinks: links, shelteredRoof: openings ? roof : null);
        var plane = new List<FlowPoint[]>();
        var volume = new List<FlowPoint[]>();
        double layer = Math.Clamp((cutZ - ground) / cell, 1, Floors - 2.01);
        for (double y = 3.5; y < Rows - 3; y += 1.65)
            Trace(2, y, layer, true, plane);
        for (double y = 5; y < Rows - 5; y += 3.5)
            for (double z = 2; z < 21; z += 3.4)
                Trace(2, y + (z % 2) * .35, z, false, volume);

        // A few seeds in the wake reveal returning flow where it occurs.
        for (int y = 14; y < 35; y += 5)
        {
            for (int x = 35; x < 55; x += 5)
            {
                int z = (int)Math.Clamp(Math.Round(layer), 1, Floors - 2);
                V v = velocity[z * Slab + y * Columns + x];
                if (v.Length > .004 && v.X < GridInlet * .65)
                {
                    Trace(x, y, layer, true, plane, 100);
                    Trace(x, y, Math.Min(Floors - 3, z + 3), false, volume, 100);
                }
            }
        }

        var indoor = openings ? FindIndoor() : null;
        return new FlowResult(inlet, ground + layer * cell, cell, obstacleCells, plane.ToArray(), TunnelSolver.ArrowSamples(plane, center, cell))
        {
            VolumeTraces = volume.ToArray(),
            VolumeArrows = TunnelSolver.ArrowSamples(volume.Where((_, i) => i % 3 == 0), center, cell * 1.30, true),
            IndoorTraces = indoor,
            IndoorArrows = indoor == null ? null : TunnelSolver.ArrowSamples(indoor.Select(t => t.Points), center, cell * .46, true),
            Openings = portals, DoorCount = windModel?.Doors ?? 0, WindowCount = windModel?.Windows ?? 0,
            EstimatedOpeningCuts = windModel?.EstimatedCuts ?? 0
        };

        void Trace(double x, double y, double z, bool planar, List<FlowPoint[]> output, int steps = 290)
        {
            token.ThrowIfCancellationRequested();
            V p = new(x, y, z);
            const double dt = 4.4;
            var path = new List<FlowPoint>();
            for (int i = 0; i < steps; i++)
            {
                if (openings && Inside(p)) break;
                if (!Sample(velocity, solid, p, out V raw)) break;
                V a = planar ? new V(raw.X, raw.Y) : raw;
                if (a.Length < .001 || !Sample(velocity, solid, p + a * (dt * .5), out V mid)) break;
                V b = planar ? new V(mid.X, mid.Y) : mid;
                V next = p + b * dt;
                if (!Sample(velocity, solid, next, out _) || Crosses(p, next)) break;
                path.Add(new FlowPoint(grid.World(p), a.Length / GridInlet));
                p = next;
            }
            if (path.Count > 12) output.Add(path.ToArray());
        }

        bool Crosses(V a, V b) => walls != null && walls.Crosses(grid.World(a), grid.World(b));

        bool Inside(V p)
        {
            int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
            return x >= 0 && x < Columns && y >= 0 && y < Rows &&
                p.Z > .8 && p.Z < roof[y * Columns + x] - .20;
        }

        IndoorTrace[] FindIndoor()
        {
            var found = new List<IndoorTrace>();
            // Try the opening itself as well as its two faces. A sparse general seed grid can skip a window.
            foreach (var opening in portals.OrderBy(o => Math.Abs(o.Center.Z - cutZ)))
            {
                if (found.Count >= 28) break;
                int start = found.Count;
                foreach (double depth in new[] { 0.0, opening.Depth * .5 + cell * .32, -opening.Depth * .5 - cell * .32 })
                {
                    foreach (double offset in new[] { 0.0, -.27, .27 })
                    {
                        double z = Math.Clamp(cutZ, opening.Bottom + opening.Height * .24, opening.Top - opening.Height * .24);
                        V seed = new V(opening.Center.X, opening.Center.Y, z) +
                            opening.Normal * depth + opening.Along * (opening.Width * offset);
                        AddSeed(grid.Grid(seed));
                        if (found.Count >= Math.Min(start + 2, 28)) break;
                    }
                    if (found.Count >= Math.Min(start + 2, 28)) break;
                }
            }
            var seedLayers = new[] { layer }.Concat(Enumerable.Range(2, Floors - 5).Where(z => Math.Abs(z - layer) >= 1.5)
                .Where(z => z % 2 == 0).Select(z => (double)z));
            foreach (double z in seedLayers)
            {
                for (int x = 9; x < Columns - 14 && found.Count < 28; x += 3)
                {
                    for (int y = 6; y < Rows - 6 && found.Count < 28; y += 3)
                    {
                        V seed = new(x, y, z);
                        if (Inside(seed)) AddSeed(seed);
                    }
                }
            }
            return found.ToArray();

            void AddSeed(V seed)
            {
                token.ThrowIfCancellationRequested();
                if (!Sample(velocity, solid, seed, out V start) || start.Length < .006) return;
                var (before, entry) = Follow(seed, -1);
                var (after, exit) = Follow(seed, 1);
                if (before.Count + after.Count < 12 || (!entry && !exit)) return;
                var track = before.AsEnumerable().Reverse().Concat(after).ToArray();
                if (!track.Any(p => Inside(p.Point))) return;
                var path = track.Select(p => new FlowPoint(grid.World(p.Point), p.Speed / GridInlet)).ToArray();
                found.Add(new IndoorTrace(path, entry, exit));
            }
        }

        (List<(V Point, double Speed)> Path, bool Outside) Follow(V seed, int direction)
        {
            var path = new List<(V Point, double Speed)>();
            V p = seed;
            double outside = 0;
            for (int i = 0; i < 200; i++)
            {
                if (!Sample(velocity, solid, p, out V a) || a.Length < .003) break;
                const double dt = 3.6;
                V midpoint = p + a * (dt * direction * .5);
                if (Crosses(p, midpoint) || !Sample(velocity, solid, midpoint, out V b)) break;
                V next = p + b * (dt * direction);
                if (Crosses(p, next) || !Sample(velocity, solid, next, out _)) break;
                path.Add((p, a.Length));
                outside = Inside(next) ? 0 : outside + (next - p).Length;
                p = next;
                if (outside >= 1.4)
                {
                    path.Add((p, a.Length));
                    return (path, true);
                }
            }
            return (path, false);
        }
    }

    internal static V[] Velocity(bool[] solid, CancellationToken token, int steps = Iterations,
        uint[] blockedLinks = null, double[] shelteredRoof = null)
    {
        var current = new float[solid.Length * Q];
        var next = new float[current.Length];
        var equilibrium = new float[Q];
        var weights = Enumerable.Range(0, Q).Select(k => k == 0 ? 1f / 3 : k <= 6 ? 1f / 18 : 1f / 36).ToArray();
        for (int k = 0; k < Q; k++)
        {
            float dot = GridInlet * X[k];
            equilibrium[k] = weights[k] * (1 + 3 * dot + 4.5f * dot * dot - 1.5f * GridInlet * GridInlet);
        }

        var destinations = new int[current.Length];
        var fluid = new List<int>();
        var edges = new List<(int Destination, int Copy, float FreeStream)>();
        for (int z = 1; z < Floors - 1; z++)
        {
            for (int y = 1; y < Rows - 1; y++)
            {
                for (int x = 1; x < Columns - 1; x++)
                {
                    int i = z * Slab + y * Columns + x;
                    if (solid[i]) continue;
                    fluid.Add(i);
                    int at = i * Q;
                    if (shelteredRoof != null && z < shelteredRoof[i % Slab] - .20)
                        Array.Copy(weights, 0, current, at, Q);
                    else
                        Array.Copy(equilibrium, 0, current, at, Q);
                    for (int k = 0; k < Q; k++)
                    {
                        int offset = X[k] + Y[k] * Columns + Z[k] * Slab;
                        int other = i + offset;
                        int opposite = k == 0 ? 0 : (k % 2 == 1 ? k + 1 : k - 1);
                        bool wall = blockedLinks != null && (blockedLinks[i] & (1u << k)) != 0;
                        destinations[at + k] = solid[other] || wall ? at + opposite : other * Q + k;
                        int sx = x - X[k], sy = y - Y[k], sz = z - Z[k];
                        if (sx == 0 || sy == 0 || sy == Rows - 1 || sz == Floors - 1)
                        {
                            if (!solid[i - offset]) edges.Add((at + k, -1, equilibrium[k]));
                        }
                        else if (sx == Columns - 1 && !solid[i - offset])
                            edges.Add((at + k, at + k, 0));
                    }
                }
            }
        }

        int workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);
        int chunk = (fluid.Count + workers - 1) / workers;
        int[] cells = fluid.ToArray();
        for (int step = 0; step < steps; step++)
        {
            if ((step & 7) == 0) token.ThrowIfCancellationRequested();
            Parallel.For(0, workers, worker =>
            {
                int end = Math.Min((worker + 1) * chunk, cells.Length);
                for (int i = worker * chunk; i < end; i++)
                {
                    int at = cells[i] * Q;
                    Moment(current, at, out float rho, out float u, out float v, out float w);
                    float rest = 1 - 1.5f * (u * u + v * v + w * w);
                    for (int k = 0; k < Q; k++)
                    {
                        float dot = u * X[k] + v * Y[k] + w * Z[k];
                        float post = current[at + k] + Omega *
                            (weights[k] * rho * (rest + dot * (3 + 4.5f * dot)) - current[at + k]);
                        next[destinations[at + k]] = post;
                    }
                }
            });

            foreach (var edge in edges)
                next[edge.Destination] = edge.Copy >= 0 ? current[edge.Copy] : edge.FreeStream;
            (current, next) = (next, current);
        }

        var field = new V[solid.Length];
        foreach (int cell in cells)
        {
            Moment(current, cell * Q, out float rho, out float u, out float v, out float w);
            V value = new(u, v, w);
            if (!float.IsFinite(rho) || rho < .72f || rho > 1.30f || !double.IsFinite(value.Length) || value.Length > .34)
                throw new InvalidOperationException("The reduced 3D tunnel produced an unstable field for this geometry.");
            field[cell] = value;
        }
        return field;
    }

    private static void Moment(float[] f, int i, out float rho, out float u, out float v, out float w)
    {
        rho = f[i];
        for (int k = 1; k < Q; k++) rho += f[i + k];
        float inv = 1 / rho;
        u = (f[i+1]-f[i+2]+f[i+7]-f[i+8]+f[i+9]-f[i+10]+f[i+11]-f[i+12]+f[i+13]-f[i+14]) * inv;
        v = (f[i+3]-f[i+4]+f[i+7]-f[i+8]-f[i+9]+f[i+10]+f[i+15]-f[i+16]+f[i+17]-f[i+18]) * inv;
        w = (f[i+5]-f[i+6]+f[i+11]-f[i+12]-f[i+13]+f[i+14]+f[i+15]-f[i+16]-f[i+17]+f[i+18]) * inv;
    }

    private static bool Sample(V[] field, bool[] solid, V p, out V velocity)
    {
        velocity = default;
        if (p.X < 1 || p.X >= Columns - 2 || p.Y < 1 || p.Y >= Rows - 2 || p.Z < .55 || p.Z >= Floors - 2)
            return false;
        if (solid[(int)Math.Round(p.Z) * Slab + (int)Math.Round(p.Y) * Columns + (int)Math.Round(p.X)])
            return false;
        int x = (int)p.X, y = (int)p.Y, z = (int)p.Z;
        double fx = p.X - x, fy = p.Y - y, fz = p.Z - z;
        int i = z * Slab + y * Columns + x;
        V Plane(int index) => (field[index] * (1 - fx) + field[index + 1] * fx) * (1 - fy) +
            (field[index + Columns] * (1 - fx) + field[index + Columns + 1] * fx) * fy;
        velocity = Plane(i) * (1 - fz) + Plane(i + Slab) * fz;
        return true;
    }

    private sealed class Domain(V center, double ground, double cell, V forward)
    {
        private readonly V cross = new(-forward.Y, forward.X);
        public V World(V lattice) => new V(center.X, center.Y, ground + lattice.Z * cell) +
            forward * ((lattice.X - Columns * .36) * cell) + cross * ((lattice.Y - (Rows - 1) * .5) * cell);
        public V Grid(V world)
        {
            V d = world - center;
            return new V(d.Dot(forward) / cell + Columns * .36,
                d.Dot(cross) / cell + (Rows - 1) * .5, (world.Z - ground) / cell);
        }

        public uint[] WallLinks(Tri[] building, Occluders walls, bool[] solid, CancellationToken token)
        {
            var limits = building.Select(t =>
                new Box(Grid(t.A), Grid(t.A)).Merge(new Box(Grid(t.B), Grid(t.B))).Merge(new Box(Grid(t.C), Grid(t.C))))
                .Aggregate((a, b) => a.Merge(b));
            int left = Math.Max(2, (int)Math.Floor(limits.Min.X) - 1);
            int right = Math.Min(Columns - 3, (int)Math.Ceiling(limits.Max.X) + 1);
            int bottom = Math.Max(2, (int)Math.Floor(limits.Min.Y) - 1);
            int top = Math.Min(Rows - 3, (int)Math.Ceiling(limits.Max.Y) + 1);
            int low = Math.Max(1, (int)Math.Floor(limits.Min.Z) - 1);
            int high = Math.Min(Floors - 3, (int)Math.Ceiling(limits.Max.Z) + 1);
            var links = new uint[solid.Length];
            for (int z = low; z <= high; z++)
            {
                token.ThrowIfCancellationRequested();
                for (int y = bottom; y <= top; y++)
                {
                    for (int x = left; x <= right; x++)
                    {
                        int i = z * Slab + y * Columns + x;
                        if (solid[i]) continue;
                        V start = World(new V(x, y, z));
                        for (int k = 1; k < Q; k += 2)
                        {
                            int j = i + X[k] + Y[k] * Columns + Z[k] * Slab;
                            if (solid[j] || !walls.Crosses(start, World(new V(x + X[k], y + Y[k], z + Z[k])))) continue;
                            links[i] |= 1u << k;
                            links[j] |= 1u << (k + 1);
                        }
                    }
                }
            }
            return links;
        }

        public void Paint(Tri t, double[] tops)
        {
            if (t.Kind is not (Surface.Solid or Surface.Glass)) return;
            V a = Grid(t.A), b = Grid(t.B), c = Grid(t.C);
            if (Math.Max(a.Z, Math.Max(b.Z, c.Z)) < .95) return;
            double determinant = Cross(a, b, c);
            if (Math.Abs(determinant) < 1e-8) return;
            int left = (int)Math.Max(3, Math.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X))));
            int right = (int)Math.Min(Columns - 4, Math.Floor(Math.Max(a.X, Math.Max(b.X, c.X))));
            int bottom = (int)Math.Max(3, Math.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
            int top = (int)Math.Min(Rows - 4, Math.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
            for (int y = bottom; y <= top; y++)
            {
                for (int x = left; x <= right; x++)
                {
                    V p = new(x, y);
                    double u = Cross(b, c, p) / determinant, v = Cross(c, a, p) / determinant, w = 1 - u - v;
                    if (u >= -.0001 && v >= -.0001 && w >= -.0001)
                        tops[y * Columns + x] = Math.Max(tops[y * Columns + x], u * a.Z + v * b.Z + w * c.Z);
                }
            }
        }

        private static double Cross(V a, V b, V c) =>
            (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
    }
}


