using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace SunWindStudy;

internal readonly record struct V(double X, double Y, double Z = 0)
{
    public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V operator *(V a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public double Dot(V b) => X * b.X + Y * b.Y + Z * b.Z;
    public V Cross(V b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    public V Unit => Length > 1e-12 ? this * (1 / Length) : default;
    public double At(int axis) => axis == 0 ? X : axis == 1 ? Y : Z;
}

internal readonly record struct Box(V Min, V Max)
{
    public V Center => (Min + Max) * .5;
    public V Size => Max - Min;
    public Box Merge(Box b) => new(
        new V(Math.Min(Min.X, b.Min.X), Math.Min(Min.Y, b.Min.Y), Math.Min(Min.Z, b.Min.Z)),
        new V(Math.Max(Max.X, b.Max.X), Math.Max(Max.Y, b.Max.Y), Math.Max(Max.Z, b.Max.Z)));
    public bool Hits(V o, V d, double max = double.PositiveInfinity)
    {
        double lo = .001, hi = max;
        for (int i = 0; i < 3; i++)
        {
            double x = o.At(i), v = d.At(i), a = Min.At(i), b = Max.At(i);
            if (Math.Abs(v) < 1e-10)
            {
                if (x < a || x > b) return false;
                continue;
            }
            double t = (a - x) / v, u = (b - x) / v;
            lo = Math.Max(lo, Math.Min(t, u));
            hi = Math.Min(hi, Math.Max(t, u));
            if (hi < lo) return false;
        }
        return true;
    }
}

internal enum Surface { Solid, Glass, Ground, Road, Tree, SiteLine }
internal readonly record struct Tri(V A, V B, V C, uint Rgb, Surface Kind)
{
    public Box Bounds => new Box(A, A).Merge(new Box(B, B)).Merge(new Box(C, C));
    public V Center => (A + B + C) * (1.0 / 3);
    public bool Opaque => Kind != Surface.Glass && Kind != Surface.SiteLine;
    public bool Hits(V origin, V direction, double max = double.PositiveInfinity)
    {
        V e = B - A, f = C - A, p = direction.Cross(f);
        double det = e.Dot(p);
        if (Math.Abs(det) < 1e-10) return false;
        V offset = origin - A;
        double u = offset.Dot(p) / det;
        if (u < 0 || u > 1) return false;
        V q = offset.Cross(e);
        double v = direction.Dot(q) / det;
        if (v < 0 || u + v > 1) return false;
        double distance = f.Dot(q) / det;
        return distance > .001 && distance <= max;
    }

    // Intersect a triangle with a plane of constant X, Y or Z.
    public (V Start, V End)? Slice(int axis, double at)
    {
        V first = default;
        bool found = false;
        V second = default;
        double a = A.At(axis) - at, b = B.At(axis) - at, c = C.At(axis) - at;
        return Edge(A, B, a, b) || Edge(B, C, b, c) || Edge(C, A, c, a) ? (first, second) : null;

        bool Edge(V start, V end, double d, double e)
        {
            if ((d < 0) == (e < 0)) return false;
            V p = start + (end - start) * (d / (d - e));
            if (found && (p - first).Length > .0001)
            {
                second = p;
                return true;
            }
            first = p;
            found = true;
            return false;
        }
    }
}

internal sealed class Occluders
{
    private readonly Tri[] triangles;
    private readonly Node root;
    private sealed record Node(Box Box, int First, int Count, Node Left, Node Right);

    public Occluders(IEnumerable<Tri> source, bool includeGlass = false)
    {
        triangles = source.Where(t => t.Opaque || (includeGlass && t.Kind == Surface.Glass)).ToArray();
        if (triangles.Length > 0) root = Build(0, triangles.Length);
    }

    private Node Build(int first, int count)
    {
        Box box = triangles[first].Bounds;
        for (int i = first + 1; i < first + count; i++) box = box.Merge(triangles[i].Bounds);
        if (count <= 12) return new Node(box, first, count, null, null);
        V size = box.Size;
        int axis = size.X > size.Y ? (size.X > size.Z ? 0 : 2) : (size.Y > size.Z ? 1 : 2);
        Array.Sort(triangles, first, count,
            Comparer<Tri>.Create((a, b) => a.Center.At(axis).CompareTo(b.Center.At(axis))));
        int half = count / 2;
        return new Node(box, first, count, Build(first, half), Build(first + half, count - half));
    }

    public bool Blocks(V point, V direction) => Blocks(root, point, direction, double.PositiveInfinity);
    public bool Crosses(V from, V to)
    {
        V delta = to - from;
        double length = delta.Length;
        if (length < 1e-6) return false;
        V direction = delta * (1 / length);
        return Blocks(root, from - direction * .002, direction, length + .004);
    }

    private bool Blocks(Node node, V point, V direction, double max)
    {
        if (node == null || !node.Box.Hits(point, direction, max)) return false;
        if (node.Left != null) return Blocks(node.Left, point, direction, max) || Blocks(node.Right, point, direction, max);
        for (int i = node.First; i < node.First + node.Count; i++)
            if (triangles[i].Hits(point, direction, max)) return true;
        return false;
    }
}

internal sealed record Story(string Name, double Z);
internal sealed record Scene(string Title, Tri[] Building, Tri[] Site, Story[] Levels, V North, double Lat, double Lon,
    int LinkedModels, int Skipped)
{
    public WindModel WindWithOpenings { get; init; }
}
internal readonly record struct Rotation(V Pivot, double Degrees, V Translate = default)
{
    public V Apply(V point) => Pivot + Vector(point - Pivot) + Translate;
    public V Unapply(V point) => new Rotation(Pivot, -Degrees).Apply(point - Translate);
    public V Vector(V vector)
    {
        double rad = -Degrees * Climate.Rad;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        return new V(cos * vector.X - sin * vector.Y, sin * vector.X + cos * vector.Y, vector.Z);
    }
    public Tri Apply(Tri t) => t with { A = Apply(t.A), B = Apply(t.B), C = Apply(t.C) };
}

internal static class Climate
{
    public const double Rad = Math.PI / 180;
    public static double Wrap(double degrees) => ((degrees % 360) + 360) % 360;
    public static bool Number(string s, out double number) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);

    public static bool Coordinates(string value, out double lat, out double lon)
    {
        lat = lon = 0;
        var fields = value.Split(new[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        return fields.Length == 2 && Number(fields[0], out lat) && Number(fields[1], out lon) &&
            Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
    }

    public static (string Name, double Lat, double Lon)[] ReadKml(string path)
    {
        var document = XDocument.Load(path);
        return document.Descendants().Where(n => n.Name.LocalName == "Placemark")
            .SelectMany(mark => mark.Descendants().Where(n => n.Name.LocalName == "Point").Select(point =>
            {
                string[] fields = (point.Elements().FirstOrDefault(n => n.Name.LocalName == "coordinates")?.Value ?? "")
                    .Trim().Split(',');
                string name = mark.Elements().FirstOrDefault(n => n.Name.LocalName == "name")?.Value ?? "Unnamed pin";
                if (fields.Length >= 2 && Coordinates(fields[1] + "," + fields[0], out var lat, out var lon))
                    return (name, lat, lon);
                return (name, double.NaN, double.NaN);
            })).Where(pin => double.IsFinite(pin.Item2)).ToArray();
    }

    public static V East(V north) => new(north.Y, -north.X);
    public static V Bearing(V north, double degrees) => north * Math.Cos(degrees * Rad) + East(north) * Math.Sin(degrees * Rad);

    private static readonly string[] Compass = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

    public static string WindDirectionLabel(double from)
    {
        string Format(double bearing)
        {
            double degrees = Wrap(Math.Round(bearing, 1));
            int sector = (int)Math.Floor((degrees + 22.5) / 45) % Compass.Length;
            return FormattableString.Invariant($"{Compass[sector]} {degrees:000.#}°");
        }
        return $"{Format(from)} → {Format(from + 180)}";
    }

    public static V Sun(DateTime ict, double lat, double lon, V north)
    {
        double gamma = 2 * Math.PI * (ict.DayOfYear - 1 + (ict.TimeOfDay.TotalHours - 12) / 24)
            / (DateTime.IsLeapYear(ict.Year) ? 366 : 365);
        double eot = 229.18 * (.000075 + .001868 * Math.Cos(gamma) - .032077 * Math.Sin(gamma)
            - .014615 * Math.Cos(2 * gamma) - .040849 * Math.Sin(2 * gamma));
        double dec = .006918 - .399912 * Math.Cos(gamma) + .070257 * Math.Sin(gamma)
            - .006758 * Math.Cos(2 * gamma) + .000907 * Math.Sin(2 * gamma)
            - .002697 * Math.Cos(3 * gamma) + .001480 * Math.Sin(3 * gamma);
        double h = (ict.TimeOfDay.TotalMinutes + eot + 4 * lon - 420) / 4 * Rad - Math.PI;
        double phi = lat * Rad;
        double east = -Math.Cos(dec) * Math.Sin(h);
        double n = Math.Sin(dec) * Math.Cos(phi) - Math.Cos(dec) * Math.Cos(h) * Math.Sin(phi);
        double up = Math.Sin(phi) * Math.Sin(dec) + Math.Cos(phi) * Math.Cos(dec) * Math.Cos(h);
        return East(north) * east + north * n + new V(0, 0, up);
    }
}

internal readonly record struct Wind(double From, double Speed);
internal sealed class Weather
{
    private readonly Dictionary<(int Month, int Day, int Hour), List<(int Year, Wind? Wind)>> records = new();
    public string Station { get; private set; }
    public string Source { get; private set; }
    public string Period { get; private set; }
    public string Path { get; private set; }

    public static Weather Load(string path)
    {
        using var reader = new StreamReader(path);
        var location = reader.ReadLine()?.Split(',');
        if (location == null || location.Length < 10 || !location[0].Equals("LOCATION", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("The file has no EPW LOCATION header.");
        if (!Climate.Number(location[8], out var timezone) || timezone != 7)
            throw new FormatException("Choose an hourly EPW station on UTC+07:00 for this ICT study.");
        string header = null;
        string comment = null;
        for (int i = 1; i < 8; i++)
        {
            header = reader.ReadLine();
            if (i == 5) comment = header;
        }
        var period = header?.Split(',');
        if (period == null || period.Length < 7 || period[0].Trim() != "DATA PERIODS" || period[2].Trim() != "1")
            throw new FormatException("Only hourly EPW records are supported.");
        var result = new Weather
        {
            Station = string.Join(", ", location.Skip(1).Take(3).Where(s => !string.IsNullOrWhiteSpace(s))),
            Source = location[4].Trim() + " · WMO " + location[5].Trim(),
            Path = path
        };
        DateTime min = DateTime.MaxValue, max = DateTime.MinValue;
        int count = 0;
        string row;
        while ((row = reader.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(row)) continue;
            var f = row.Split(',');
            if (f.Length < 22 || !int.TryParse(f[0], out int year) || !int.TryParse(f[1], out int month)
                || !int.TryParse(f[2], out int day) || !int.TryParse(f[3], out int hour) || hour < 1 || hour > 24
                || year < 1 || year > 9999 || month < 1 || month > 12 || day < 1
                || day > DateTime.DaysInMonth(year, month))
                throw new FormatException("Invalid EPW data row " + (count + 9) + ".");
            var stamp = new DateTime(year, month, day, hour - 1, 0, 0);
            if (stamp < min) min = stamp;
            if (stamp > max) max = stamp;
            Wind? wind = null;
            if (Climate.Number(f[21], out double speed) && speed >= 0 && speed <= 40)
            {
                if (speed == 0) wind = new Wind(0, 0);
                else if (Climate.Number(f[20], out double direction) && direction >= 0 && direction <= 360)
                    wind = new Wind(direction % 360, speed);
            }
            var key = (month, day, hour);
            if (!result.records.TryGetValue(key, out var list)) result.records[key] = list = new();
            if (list.Any(r => r.Year == year)) throw new FormatException("Duplicate EPW hour.");
            list.Add((year, wind));
            count++;
        }
        if (count == 0) throw new FormatException("No hourly EPW data.");
        result.Period = string.Join(" / ", Enumerable.Range(0, (period.Length - 3) / 4)
            .Select(i => period[3 + 4 * i].Trim() + " " + period[5 + 4 * i].Trim() + "–" + period[6 + 4 * i].Trim()))
            + $" · {count:N0} hourly records · source dates {min:yyyy-MM-dd} to {max:yyyy-MM-dd}";
        const string periodTag = "Period of Record=";
        int sourcePeriodStart = comment?.IndexOf(periodTag, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (sourcePeriodStart >= 0)
        {
            string years = comment[(sourcePeriodStart + periodTag.Length)..].Split(';', '"')[0].Trim();
            if (years.Length is > 0 and < 50) result.Period += " · dataset period " + years;
        }
        return result;
    }

    public Wind? At(DateTime ict)
    {
        // EPW hours 1–24 label the end of each clock-hour interval.
        if (!records.TryGetValue((ict.Month, ict.Day, ict.Hour + 1), out var choices)) return null;
        foreach (var row in choices)
            if (row.Year == ict.Year) return row.Wind;
        return choices.Count == 1 ? choices[0].Wind : null;
    }
}



