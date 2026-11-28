using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SunWindStudy;

internal sealed class StudyState
{
    public Scene Scene { get; }
    public Box Bounds { get; }
    public V Center => Bounds.Center;
    public double Span { get; }
    public V Pivot { get; private set; }
    private V buildingAnchor;
    public double B;
    public int Level;
    public double CutY;
    public double CutMin => Center.Y - Span * .85;
    public double CutMax => Center.Y + Span * .85;
    public bool SetPivot;
    public DateTime Date = DateTime.UtcNow.AddHours(7).Date;
    public int Minute = 900;
    public int FirstMinute = 360, LastMinute = 1080;
    public double Latitude, Longitude;
    public Weather Weather;
    public WindMode WindSource = WindMode.ThaiByDate;
    public double WindPhase, TunnelPhase;
    public double CameraAngle = -125;
    public double CameraElevation = 47;
    public double Zoom = 1;
    public DateTime Time => Date.Date.AddMinutes(Minute);
    public V Sun => Climate.Sun(Time, Latitude, Longitude, Scene.North);
    public WindMode ActiveWindMode => ThaiSeasonalWind.Resolve(WindSource, Date);
    public string WindSourceLabel => ThaiSeasonalWind.Label(ActiveWindMode);
    public Wind? Wind => ActiveWindMode == WindMode.HourlyEpw ? Weather?.At(Time) : ThaiSeasonalWind.Scenario(ActiveWindMode);
    public double GroundZ { get; }
    public double ShadowRange => Span * 1.65;
    public double PlanCutZ => Scene.Levels[Level].Z + 4;
    public Rotation Rotation(bool b) => b ? new Rotation(buildingAnchor, B, Pivot - buildingAnchor) : default;

    public void MovePivot(V point)
    {
        buildingAnchor = Rotation(true).Unapply(point);
        Pivot = point;
    }

    private readonly Occluders building, site;

    internal StudyState(Scene scene)
    {
        Scene = scene;
        Latitude = scene.Lat;
        Longitude = scene.Lon;
        Bounds = scene.Building.Select(t => t.Bounds).Aggregate((a, b) => a.Merge(b));
        Span = Math.Max(12, Math.Max(Bounds.Size.X, Bounds.Size.Y));
        Pivot = buildingAnchor = new V(Center.X, Center.Y, Bounds.Min.Z);
        CutY = Center.Y - Bounds.Size.Y * .17;
        Level = Array.FindIndex(scene.Levels, l => l.Z >= Bounds.Min.Z - .1);
        if (Level < 0) Level = 0;
        building = new Occluders(scene.Building);
        site = new Occluders(scene.Site);
        var surfaces = scene.Site.Where(t => t.Kind == Surface.Ground && t.Bounds.Min.X <= Center.X &&
            t.Bounds.Max.X >= Center.X && t.Bounds.Min.Y <= Center.Y && t.Bounds.Max.Y >= Center.Y)
            .Select(t => t.Center.Z).Where(z => z <= Bounds.Min.Z + 2).ToArray();
        GroundZ = surfaces.Length > 0 ? surfaces.Max() : Bounds.Min.Z - .08;
    }

    public bool Blocked(V point, V toward, Rotation rotation) =>
        site.Blocks(point, toward) || building.Blocks(rotation.Unapply(point), new Rotation(default, -rotation.Degrees).Vector(toward));

    public ShadowKey ShadowInput(bool b) => new(Sun, Rotation(b));
    public SectionKey SectionInput(bool b) => new(Level, CutY, Rotation(b));

    public BitmapSource Shadow(ShadowKey input, CancellationToken token)
    {
        const int size = 160;
        V sun = input.Sun;
        if (sun.Z <= .005) return null;
        var occupied = new bool[size * size];
        double step = ShadowRange * 2 / size;
        Rotation rotation = input.Pose;
        var inverse = new Rotation(rotation.Pivot, -rotation.Degrees);
        V localSun = inverse.Vector(sun);
        // Leave worker capacity available for Revit and WPF while tracing the ground shadow.
        var options = new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
        };
        Parallel.For(0, size, options, j =>
        {
            double y = Center.Y + ShadowRange - (j + .5) * step;
            for (int i = 0; i < size; i++)
            {
                V p = new(Center.X - ShadowRange + (i + .5) * step, y, GroundZ + .045);
                occupied[i + j * size] = site.Blocks(p, sun) ||
                    building.Blocks(inverse.Apply(p - rotation.Translate), localSun);
            }
        });
        var display = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < size; x++)
            {
                int neighbors = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int i = Math.Clamp(y + dy, 0, size - 1) * size + Math.Clamp(x + dx, 0, size - 1);
                        neighbors += occupied[i] ? (dx == 0 ? 2 : 1) * (dy == 0 ? 2 : 1) : 0;
                    }
                }
                int at = (y * size + x) * 4;
                display[at] = (byte)(32 * neighbors / 16);
                display[at + 1] = (byte)(25 * neighbors / 16);
                display[at + 2] = (byte)(19 * neighbors / 16);
                display[at + 3] = (byte)(124 * neighbors / 16);
            }
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, display, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    public SectionData Section(SectionKey input, CancellationToken token)
    {
        Rotation rotation = input.Pose;
        double cutY = input.CutY;
        var list = new List<CutFace>();
        var points = new List<Receiver>();
        double zMin = Scene.Levels[input.Level].Z - Span * .32;
        double zMax = Scene.Levels[input.Level].Z + Span * .78;
        var inverse = new Rotation(rotation.Pivot, -rotation.Degrees);
        for (int triangle = 0; triangle < Scene.Building.Length; triangle++)
        {
            if ((triangle & 127) == 0) token.ThrowIfCancellationRequested();
            var t = rotation.Apply(Scene.Building[triangle]);
            if (t.Bounds.Min.Z > zMax || t.Bounds.Max.Z < zMin) continue;
            var slice = t.Slice(1, cutY);
            if (!slice.HasValue) continue;
            var (a, c) = slice.Value;
            V n = (t.B - t.A).Cross(t.C - t.A).Unit;
            V tangent = new(-n.Z, 0, n.X);
            if ((c - a).Dot(tangent) < 0) (a, c) = (c, a);
            list.Add(new CutFace(a, c, t.Kind));
            if (!t.Opaque || n.Z < -.15 || points.Count >= 12_000) continue;
            double length = (a - c).Length;
            int intervals = Math.Clamp((int)Math.Ceiling(length / Math.Max(.15, Span / 165)), 1, 250);
            for (int i = 0; i < intervals; i++)
            {
                V p = a + (c - a) * ((i + .5) / intervals);
                if (p.Z < zMin || p.Z > zMax) continue;
                // Skip uncovered roof and exterior paving. An enclosed receiver has opaque geometry overhead.
                V inside = p + n * .025;
                if (building.Blocks(inverse.Apply(inside - rotation.Translate), new V(0, 0, 1)))
                    points.Add(new Receiver(p, n, length / intervals));
            }
        }
        return new SectionData(list.ToArray(), points.ToArray());
    }

    public Receiver[] Sunlit(SectionData section, SectionLightKey input, CancellationToken token)
    {
        V sun = input.Sun;
        if (sun.Z <= 0) return Array.Empty<Receiver>();
        var hits = new List<Receiver>();
        var pose = input.Section.Pose;
        var inverse = new Rotation(pose.Pivot, -pose.Degrees);
        V localSun = inverse.Vector(sun);
        foreach (var receiver in section.Receivers)
        {
            token.ThrowIfCancellationRequested();
            if (receiver.Normal.Dot(sun) <= .005) continue;
            V point = receiver.Point + receiver.Normal * .018 + sun * .006;
            if (!site.Blocks(point, sun) && !building.Blocks(inverse.Apply(point - pose.Translate), localSun))
                hits.Add(receiver);
        }
        return hits.ToArray();
    }

    public BitmapSource Shadow(bool b) => Shadow(ShadowInput(b), CancellationToken.None);
    public SectionData Section(bool b) => Section(SectionInput(b), CancellationToken.None);
    public Receiver[] Sunlit(bool b)
    {
        var input = new SectionLightKey(Sun, SectionInput(b));
        return Sunlit(Section(input.Section, CancellationToken.None), input, CancellationToken.None);
    }
}

internal readonly record struct ShadowKey(V Sun, Rotation Pose);
internal readonly record struct SectionKey(int Level, double CutY, Rotation Pose);
internal readonly record struct SectionLightKey(V Sun, SectionKey Section);
internal readonly record struct CutFace(V A, V B, Surface Kind);
internal readonly record struct Receiver(V Point, V Normal, double Length);
internal sealed record SectionData(CutFace[] Edges, Receiver[] Receivers);








