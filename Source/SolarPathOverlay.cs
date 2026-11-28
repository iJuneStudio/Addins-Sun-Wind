using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using static SunWindStudy.StyleKit;

namespace SunWindStudy;

internal sealed class SolarPathOverlay(StudyState study) : FrameworkElement
{
    private readonly record struct Moment(int Minute, V Direction);
    private readonly record struct PathKey(DateTime Date, double Lat, double Lon, int First, int Last);
    private PathKey? currentKey;
    private Moment[] path = Array.Empty<Moment>();
    private static readonly Brush AmberTrack = Ink(0xBD7812, 183);
    private static readonly Brush AmberText = Ink(0x704B19);
    private static readonly Pen Horizon = Stroke(Ink(0xAE9977, 143));
    private static readonly Pen Track = Stroke(AmberTrack, 1.25, true);

    private Moment[] TrackForDay()
    {
        var key = new PathKey(study.Date.Date, study.Latitude, study.Longitude, study.FirstMinute, study.LastMinute);
        if (currentKey == key) return path;
        var samples = new List<Moment>();
        for (int minute = key.First; minute <= key.Last; minute += 5)
            samples.Add(new Moment(minute, Climate.Sun(key.Date.AddMinutes(minute), key.Lat, key.Lon, study.Scene.North)));
        if (samples.Count == 0 || samples[^1].Minute != key.Last)
            samples.Add(new Moment(key.Last, Climate.Sun(key.Date.AddMinutes(key.Last), key.Lat, key.Lon, study.Scene.North)));
        currentKey = key;
        path = samples.ToArray();
        return path;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 145 || ActualHeight < 130) return;
        double size = Math.Min(146, Math.Min(ActualWidth * .43, ActualHeight - 40));
        double x = ActualWidth - size - 11;
        double y = ActualHeight - size - 13;
        dc.DrawRoundedRectangle(Ink(0xFFF9EC, 214), Stroke(Ink(0xC8AD7D, 170)), new Rect(x, y, size, size), 7, 7);
        Write(dc, "Sun Path · " + study.Time.ToString("HH:mm"), new Point(x + 8, y + 5), 11, AmberText, true);
        double r = (size - 54) * .5;
        Point center = new(x + size * .5, y + size * .56);
        V north = study.Scene.North, east = Climate.East(north);
        Point Project(V direction) => center + new Vector(direction.Dot(east) * r, -direction.Dot(north) * r);

        dc.DrawEllipse(null, Horizon, center, r, r);
        dc.DrawEllipse(null, Horizon, center, r * .5, r * .5);
        dc.DrawLine(Horizon, center - new Vector(r, 0), center + new Vector(r, 0));
        dc.DrawLine(Horizon, center - new Vector(0, r), center + new Vector(0, r));
        Write(dc, "N", center + new Vector(-3, -r - 12), 9, AmberText, true);
        Write(dc, "E", center + new Vector(r + 5, -6), 9, AmberText, true);
        Write(dc, "S", center + new Vector(-3, r + 1), 9, AmberText, true);
        Write(dc, "W", center + new Vector(-r - 14, -6), 9, AmberText, true);

        Moment[] daylight = TrackForDay().Where(p => p.Direction.Z >= 0).ToArray();
        for (int i = 1; i < daylight.Length; i++)
        {
            if (daylight[i].Minute - daylight[i - 1].Minute > 5) continue;
            dc.DrawLine(Track, Project(daylight[i - 1].Direction), Project(daylight[i].Direction));
        }

        // Two arrowheads face increasing local time along the visible daylight track.
        for (int i = 1; i <= 2 && daylight.Length >= 6; i++)
        {
            int index = Math.Clamp(daylight.Length * i / 3, 2, daylight.Length - 3);
            Point p = Project(daylight[index].Direction);
            Vector direction = Project(daylight[index + 2].Direction) - Project(daylight[index - 2].Direction);
            if (direction.Length < .01) continue;
            direction.Normalize();
            Vector side = new(-direction.Y, direction.X);
            Polygon(dc, AmberTrack, null, p + direction * 3.8, p - direction * 3.4 + side * 2.6,
                p - direction * 3.4 - side * 2.6);
        }

        if (size >= 130)
        {
            foreach (var sample in daylight.Where(p => p.Minute is 540 or 720 or 900))
            {
                Point mark = Project(sample.Direction);
                dc.DrawEllipse(AmberTrack, null, mark, 1.6, 1.6);
                Write(dc, (sample.Minute / 60).ToString("00"), mark + new Vector(-5, -13), 8.5, AmberText);
            }
        }

        V sun = study.Sun;
        string footer = sun.Z > 0 ? $"{Math.Asin(Math.Clamp(sun.Z, 0, 1)) / Climate.Rad:0}° alt · ICT" : "Below horizon · ICT";
        if (sun.Z > 0)
        {
            Point p = Project(sun);
            dc.DrawEllipse(Ink(0xFFCB63, 49), null, p, 12, 12);
            dc.DrawEllipse(Ink(0xFFD473, 133), Stroke(AmberTrack, 1.25), p, 6.2, 6.2);
        }
        Write(dc, footer, new Point(x + 8, y + size - 15), 10, AmberText);
    }
}

