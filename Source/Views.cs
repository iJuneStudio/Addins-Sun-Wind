using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using static SunWindStudy.StyleKit;

namespace SunWindStudy;

internal sealed class OrbitView : Grid
{
    private readonly StudyState state;
    private readonly bool alternative;
    private readonly Viewport3D viewport;
    private readonly Model3DGroup shadows = new();
    private readonly Model3DGroup building;
    private readonly PerspectiveCamera camera = new() { FieldOfView = 44 };
    private double viewWidth;
    private readonly DirectionalLight daylight = new(Colors.White, new Vector3D(-1, 2, -3));
    private readonly Overlay windLegend;
    private readonly SolarPathOverlay solarPath;
    private readonly Model3DGroup windPaths = new();
    private readonly TranslateTransform3D windShift = new();
    private double? windBearing;
    private BitmapSource displayedShadow;
    private V? displayedSun;
    private Rotation? displayedPose;
    private V downwind;
    private bool tunnelMode;
    private FlowResult tunnel;
    private string tunnelStatus;
    private sealed record Marker(FlowPoint[] Points, TranslateTransform3D Shift, QuaternionRotation3D Turn);
    private readonly List<Marker> tunnelMarkers = new();
    private const uint Violet = 0xB566F2;
    private const uint DeepViolet = 0x6B28AC;
    private Point dragStart;
    private double az, el;
    public Action CameraChanged;
    private V Target => state.Center + new V(0, 0, -state.Bounds.Size.Z * .16);

    internal sealed class SceneMeshes(Scene scene)
    {
        public readonly Model3DGroup Site = Meshes(scene.Site, false);
        public readonly Model3DGroup SiteGlass = Meshes(scene.Site, true);
        public readonly Model3DGroup Building = Meshes(scene.Building, false);
        public readonly Model3DGroup BuildingGlass = Meshes(scene.Building, true);
    }

    public OrbitView(StudyState state, bool alternative, SceneMeshes scene)
    {
        this.state = state;
        this.alternative = alternative;
        ClipToBounds = true;
        Background = new LinearGradientBrush(Color.FromRgb(128, 174, 214), Color.FromRgb(230, 240, 247), 90);
        viewport = new Viewport3D { Camera = camera, IsHitTestVisible = false, ClipToBounds = false };
        Children.Add(viewport);
        var world = new Model3DGroup();
        world.Children.Add(new AmbientLight(Color.FromRgb(112, 123, 139)));
        world.Children.Add(new DirectionalLight(Color.FromRgb(58, 73, 95), new Vector3D(.6, -.4, -1)));
        world.Children.Add(new DirectionalLight(Color.FromRgb(33, 30, 25), new Vector3D(-.4, .35, .8)));
        world.Children.Add(daylight);
        world.Children.Add(Quad(Ink(0xA6B083), state.GroundZ - .04, state.Span * 4));
        world.Children.Add(scene.Site);
        world.Children.Add(shadows);
        building = new Model3DGroup();
        building.Children.Add(scene.Building);
        world.Children.Add(building);
        world.Children.Add(scene.SiteGlass);
        var glazing = new Model3DGroup();
        glazing.Children.Add(scene.BuildingGlass);
        world.Children.Add(glazing);
        Glazing = glazing;
        world.Children.Add(windPaths);
        viewport.Children.Add(new ModelVisual3D { Content = world });
        windLegend = new Overlay(this) { IsHitTestVisible = false };
        Children.Add(windLegend);
        solarPath = new SolarPathOverlay(state) { IsHitTestVisible = false };
        Children.Add(solarPath);
        var cube = Button("◇", () =>
        {
            state.CameraAngle = -125; state.CameraElevation = 47; state.Zoom = 1; CameraChanged?.Invoke();
        });
        cube.Content = new ViewCube();
        cube.HorizontalAlignment = HorizontalAlignment.Right;
        cube.VerticalAlignment = VerticalAlignment.Top;
        cube.Margin = new Thickness(0, 10, 12, 0);
        cube.Padding = new Thickness(4);
        cube.Background = Brushes.Transparent;
        cube.BorderThickness = new Thickness(0);
        cube.ToolTip = "ViewCube · reset orbit";
        System.Windows.Automation.AutomationProperties.SetName(cube, "Reset 3D orbit");
        Children.Add(cube);
        MouseLeftButtonDown += (_, e) =>
        {
            dragStart = e.GetPosition(this);
            az = state.CameraAngle; el = state.CameraElevation;
            CaptureMouse();
        };
        MouseMove += (_, e) =>
        {
            if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            Vector delta = e.GetPosition(this) - dragStart;
            state.CameraAngle = az - delta.X * .45;
            state.CameraElevation = Math.Clamp(el + delta.Y * .38, 12, 84);
            CameraChanged?.Invoke();
        };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
        MouseWheel += (_, e) =>
        {
            state.Zoom = Math.Clamp(state.Zoom * (e.Delta > 0 ? 1.14 : 1 / 1.14), .5, 3.4);
            CameraChanged?.Invoke();
        };
        SizeChanged += (_, _) => CameraChanged?.Invoke();
        UpdateGeometry();
        Camera();
    }

    private Model3DGroup Glazing { get; }

    public void Camera()
    {
        double azimuth = state.CameraAngle * Climate.Rad, elevation = state.CameraElevation * Climate.Rad;
        V outward = new(Math.Cos(azimuth) * Math.Cos(elevation), Math.Sin(azimuth) * Math.Cos(elevation), Math.Sin(elevation));
        double ratio = ActualHeight > 10 ? ActualWidth / ActualHeight : 1;
        viewWidth = Math.Max(state.Span * 2.15, state.Bounds.Size.Z * 1.72) * Math.Max(.78, ratio) / state.Zoom;
        double distance = viewWidth / (2 * Math.Tan(camera.FieldOfView * Climate.Rad * .5));
        camera.Position = P(Target + outward * distance);
        camera.LookDirection = D(outward * -1);
        camera.UpDirection = new Vector3D(0, 0, 1);
        camera.NearPlaneDistance = Math.Max(.1, state.Span * .013);
        camera.FarPlaneDistance = state.Span * 30;
    }

    public void RebuildWindForCamera()
    {
        windBearing = null;
        if (tunnelMode) BuildTunnelPaths();
        WindFrame();
    }

    public void UpdateGeometry()
    {
        var r = state.Rotation(alternative);
        if (displayedPose == r) return;
        displayedPose = r;
        var rotation = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), -r.Degrees),
            P(r.Pivot));
        var transforms = new Transform3DGroup();
        transforms.Children.Add(rotation);
        transforms.Children.Add(new TranslateTransform3D(D(r.Translate)));
        building.Transform = transforms;
        Glazing.Transform = transforms;
    }

    public void UpdateClimate(BitmapSource shadow)
    {
        V sun = state.Sun;
        if (displayedSun != sun)
        {
            displayedSun = sun;
            daylight.Direction = D(sun.Z > 0 ? sun * -1 : new V(.3, .1, -1));
            daylight.Color = sun.Z > 0 ? Color.FromRgb(174, 157, 132) : Color.FromRgb(53, 67, 94);
        }
        if (!ReferenceEquals(displayedShadow, shadow))
        {
            displayedShadow = shadow;
            shadows.Children.Clear();
            if (shadow != null)
            {
                var brush = new ImageBrush(shadow) { Stretch = Stretch.Fill };
                brush.Freeze();
                shadows.Children.Add(Quad(brush, state.GroundZ + .052, state.ShadowRange));
            }
        }
        windLegend.InvalidateVisual();
        solarPath.InvalidateVisual();
        WindFrame();
    }

    public void WindFrame()
    {
        if (tunnelMode)
        {
            AnimateTunnel();
            return;
        }
        if (state.Wind is not { Speed: > 0 } wind)
        {
            windBearing = null;
            if (windPaths.Children.Count > 0) windPaths.Children.Clear();
            return;
        }
        if (windBearing != wind.From)
        {
            windBearing = wind.From;
            downwind = Climate.Bearing(state.Scene.North, wind.From + 180);
            BuildWindPaths();
        }

        V translation = downwind * (state.WindPhase * WindStreakSpacing);
        windShift.OffsetX = translation.X;
        windShift.OffsetY = translation.Y;
    }

    private double WindStreakSpacing => state.Span * .64;

    // Incoming wind uses one uniform velocity vector. Geometry occludes the ribbons visually.
    private void BuildWindPaths()
    {
        windPaths.Children.Clear();
        double span = state.Span;
        double width = viewWidth / Math.Max(240, ActualWidth);
        double extent = span * 3.8;
        V across = new(-downwind.Y, downwind.X);
        V look = new(camera.LookDirection.X, camera.LookDirection.Y, camera.LookDirection.Z);
        V billboard = downwind.Cross(look).Unit;
        var lanes = new List<V>();
        double height = Math.Max(5, state.Bounds.Size.Z);
        for (int tier = 0; tier < 2; tier++)
        {
            for (int lane = -5; lane <= 5; lane++)
            {
                V basePoint = new(state.Center.X, state.Center.Y, state.GroundZ + height * (.23 + tier * .43));
                lanes.Add(basePoint + across * ((lane + tier * .5) * span * .23));
            }
        }

        var guides = new MeshGeometry3D();
        var tails = new MeshGeometry3D();
        var bodies = new MeshGeometry3D();
        var heads = new MeshGeometry3D();
        var arrows = new MeshGeometry3D();
        var arrowRim = new MeshGeometry3D();
        for (int i = 0; i < lanes.Count; i++)
        {
            V center = lanes[i];
            Ribbon(guides, center - downwind * extent, center + downwind * extent, billboard * (width * .66));
            for (double t = -extent + (i % 3) * span * .22; t < extent; t += span * .80)
                WindHead(arrows, arrowRim, center + downwind * t, downwind, look, width);
            for (double t = -extent - (i % 5) * WindStreakSpacing / 5; t < extent; t += WindStreakSpacing)
            {
                V p = center + downwind * t;
                Ribbon(tails, p, p + downwind * (span * .16), billboard * (width * 1.0));
                Ribbon(bodies, p + downwind * (span * .16), p + downwind * (span * .28), billboard * (width * 1.15));
                Ribbon(heads, p + downwind * (span * .28), p + downwind * (span * .32), billboard * (width * 1.3));
            }
        }

        windPaths.Children.Add(Glow(guides, 0x39C4EA, 122));
        var moving = new Model3DGroup { Transform = windShift };
        moving.Children.Add(Glow(tails, 0x2ACFF1, 175));
        moving.Children.Add(Glow(bodies, 0x69F0FF, 235));
        moving.Children.Add(Glow(heads, 0xD8FCFF, 255));
        windPaths.Children.Add(moving);
        AddWindHeads(arrows, arrowRim);
    }

    public void ShowTunnel(bool enabled, FlowResult result, string status)
    {
        bool geometryChanged = tunnelMode != enabled || !ReferenceEquals(tunnel, result);
        tunnelMode = enabled;
        tunnel = result;
        tunnelStatus = status;
        if (geometryChanged)
        {
            windPaths.Children.Clear();
            tunnelMarkers.Clear();
            windBearing = null;
            if (enabled) BuildTunnelPaths();
        }
        windLegend.InvalidateVisual();
        WindFrame();
    }

    private void BuildTunnelPaths()
    {
        windPaths.Children.Clear();
        tunnelMarkers.Clear();
        if (tunnel == null) return;
        double pixel = viewWidth / Math.Max(240, ActualWidth);
        V look = new(camera.LookDirection.X, camera.LookDirection.Y, camera.LookDirection.Z);
        var bands = FlowColors.Select(_ => new MeshGeometry3D()).ToArray();
        var dot = new MeshGeometry3D();
        V up = new V(0, 0, 1);
        V horizontal = look.Cross(up).Unit * (pixel * 2.2);
        V vertical = horizontal.Cross(look).Unit * (pixel * 2.2);
        Ribbon(dot, horizontal * -1, horizontal, vertical);
        var bead = tunnel.IsVolume ? Tracer(pixel) : Glow(dot, 0xCCFDFF, 255);
        var markers = new Model3DGroup();
        foreach (var trace in tunnel.VolumeTraces ?? tunnel.Traces)
        {
            for (int i = 1; i < trace.Length; i++)
            {
                V a = trace[i - 1].Position, b = trace[i].Position;
                V side = (b - a).Cross(look).Unit * (pixel * (tunnel.IsVolume ? .48 : .96));
                Ribbon(bands[FlowBand(trace[i].SpeedRatio)], a, b, side);
            }
            AddMarker(trace, bead);
        }
        for (int i = 0; i < bands.Length; i++)
            if (bands[i].Positions.Count > 0) windPaths.Children.Add(Glow(bands[i], FlowColors[i], tunnel.IsVolume ? (byte)118 : (byte)224));
        var arrows = new MeshGeometry3D();
        var arrowRim = new MeshGeometry3D();
        foreach (var arrow in tunnel.VolumeArrows ?? tunnel.Arrows)
            WindHead(arrows, arrowRim, arrow.Position, arrow.Toward, look, pixel);
        windPaths.Children.Add(markers);
        AddWindHeads(arrows, arrowRim);

        if (tunnel.IndoorTraces is { Length: > 0 } indoor)
        {
            var dashes = new MeshGeometry3D();
            var violetArrows = new MeshGeometry3D();
            var violetRim = new MeshGeometry3D();
            var indoorBead = Tracer(pixel, Violet, 0xFFF0FF);
            foreach (var trace in indoor)
            {
                double distance = 0, dash = tunnel.CellFeet * .60;
                for (int i = 1; i < trace.Points.Length; i++)
                {
                    V a = trace.Points[i - 1].Position, b = trace.Points[i].Position;
                    V direction = b - a;
                    double length = direction.Length;
                    if (length < 1e-6) continue;
                    V side = direction.Cross(look).Unit * (pixel * 1.15);
                    for (double offset = 0; offset < length - 1e-6;)
                    {
                        int band = (int)Math.Floor((distance + offset) / dash + 1e-8);
                        double end = Math.Min(length, (band + 1) * dash - distance);
                        if (end <= offset) break;
                        if ((band & 1) == 0)
                            Ribbon(dashes, a + direction * (offset / length), a + direction * (end / length), side);
                        offset = end;
                    }
                    distance += length;
                }
            }
            windPaths.Children.Add(Glow(dashes, Violet, 255));
            foreach (var trace in indoor.Where((_, i) => i % 3 == 0))
                AddMarker(trace.Points, indoorBead);
            foreach (var arrow in tunnel.IndoorArrows)
                WindHead(violetArrows, violetRim, arrow.Position, arrow.Toward, look, pixel);
            AddWindHeads(violetArrows, violetRim, DeepViolet);
        }

        void AddMarker(FlowPoint[] trace, Model3D model)
        {
            var shift = new TranslateTransform3D();
            var marker = new Model3DGroup { Transform = shift };
            QuaternionRotation3D turn = null;
            if (tunnel.IsVolume)
            {
                turn = new QuaternionRotation3D();
                var transform = new Transform3DGroup();
                transform.Children.Add(new RotateTransform3D(turn));
                transform.Children.Add(shift);
                marker.Transform = transform;
            }
            marker.Children.Add(model);
            markers.Children.Add(marker);
            tunnelMarkers.Add(new Marker(trace, shift, turn));
        }
    }

    private void AnimateTunnel()
    {
        for (int i = 0; i < tunnelMarkers.Count; i++)
        {
            var (points, shift, turn) = tunnelMarkers[i];
            double index = ((state.TunnelPhase + i * .37211) * TunnelSolver.TraceSteps) % (points.Length - 1);
            int start = (int)index;
            V from = points[start].Position, to = points[Math.Min(start + 1, points.Length - 1)].Position;
            V p = from + (to - from) * (index - start);
            shift.OffsetX = p.X;
            shift.OffsetY = p.Y;
            shift.OffsetZ = p.Z;
            if (turn == null) continue;
            V heading = (to - from).Unit;
            if (heading.Length < .5) continue;
            Vector3D axis = new(0, -heading.Z, heading.Y);
            if (axis.Length < .000001) axis = new Vector3D(0, 0, 1);
            turn.Quaternion = new Quaternion(axis, Math.Acos(Math.Clamp(heading.X, -1, 1)) / Climate.Rad);
        }
    }

    private static Model3D Tracer(double pixel, uint tailColor = 0x30D9FF, uint headColor = 0xDAFCFF)
    {
        var group = new Model3DGroup();
        group.Children.Add(Glow(Spindle(-12, 3, 1.35), tailColor, 215));
        group.Children.Add(Glow(Spindle(-2, 5, 1.75), headColor, 255));
        group.Freeze();
        return group;

        MeshGeometry3D Spindle(double tail, double head, double radius)
        {
            var mesh = new MeshGeometry3D
            {
                Positions = new Point3DCollection
                {
                    new(tail * pixel, 0, 0), new(head * pixel, 0, 0),
                    new(0, radius * pixel, 0), new(0, 0, radius * pixel),
                    new(0, -radius * pixel, 0), new(0, 0, -radius * pixel)
                },
                TriangleIndices = new Int32Collection { 0, 2, 3, 0, 3, 4, 0, 4, 5, 0, 5, 2, 1, 3, 2, 1, 4, 3, 1, 5, 4, 1, 2, 5 }
            };
            return mesh;
        }
    }

    private void AddWindHeads(MeshGeometry3D arrows, MeshGeometry3D rim, uint color = 0x125778)
    {
        if (arrows.Positions.Count == 0) return;
        var group = new Model3DGroup();
        group.Children.Add(Glow(rim, 0xECFDFF, 255));
        group.Children.Add(Glow(arrows, color, 255));
        windPaths.Children.Add(group);
    }

    private static void WindHead(MeshGeometry3D arrows, MeshGeometry3D rim, V point, V direction, V look, double pixel)
    {
        V tangent = direction - look * direction.Dot(look);
        if (tangent.Length < .12) return;
        tangent = tangent.Unit * pixel;
        V side = tangent.Cross(look);
        Triangle(rim, point - look * (pixel * .45), 5.4, 4.2);
        Triangle(arrows, point - look * (pixel * .72), 3.9, 2.75);

        void Triangle(MeshGeometry3D mesh, V center, double length, double width)
        {
            int i = mesh.Positions.Count;
            V tail = center - tangent * (length * .55);
            mesh.Positions.Add(P(center + tangent * length));
            mesh.Positions.Add(P(tail - side * width));
            mesh.Positions.Add(P(tail + side * width));
            mesh.TriangleIndices.Add(i);
            mesh.TriangleIndices.Add(i + 1);
            mesh.TriangleIndices.Add(i + 2);
        }
    }

    private static void Ribbon(MeshGeometry3D mesh, V a, V b, V side)
    {
        int i = mesh.Positions.Count;
        mesh.Positions.Add(P(a - side));
        mesh.Positions.Add(P(b - side));
        mesh.Positions.Add(P(b + side));
        mesh.Positions.Add(P(a + side));
        var indices = mesh.TriangleIndices;
        indices.Add(i); indices.Add(i + 1); indices.Add(i + 2);
        indices.Add(i); indices.Add(i + 2); indices.Add(i + 3);
    }

    private static GeometryModel3D Glow(MeshGeometry3D mesh, uint color, byte alpha)
    {
        mesh.Freeze();
        var material = new EmissiveMaterial(Ink(color, alpha));
        material.Freeze();
        var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
        model.Freeze();
        return model;
    }

    private GeometryModel3D Quad(Brush brush, double z, double range)
    {
        double x = state.Center.X, y = state.Center.Y;
        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection { new(x-range,y+range,z), new(x-range,y-range,z), new(x+range,y-range,z), new(x+range,y+range,z) },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
            TextureCoordinates = new PointCollection { new(0,0), new(0,1), new(1,1), new(1,0) }
        };
        mesh.Freeze();
        return new GeometryModel3D(mesh, new DiffuseMaterial(brush));
    }

    private static Model3DGroup Meshes(IEnumerable<Tri> triangles, bool glass)
    {
        var group = new Model3DGroup();
        foreach (var set in triangles.Where(t => (t.Kind == Surface.Glass) == glass).GroupBy(t => (t.Rgb, t.Kind)))
        {
            var mesh = new MeshGeometry3D();
            foreach (var tri in set)
            {
                mesh.Positions.Add(P(tri.A)); mesh.Positions.Add(P(tri.B)); mesh.Positions.Add(P(tri.C));
                if (tri.Kind is Surface.Ground or Surface.Road or Surface.Tree or Surface.Glass)
                {
                    mesh.TextureCoordinates.Add(SceneMaterials.Uv(tri.A, tri.Kind));
                    mesh.TextureCoordinates.Add(SceneMaterials.Uv(tri.B, tri.Kind));
                    mesh.TextureCoordinates.Add(SceneMaterials.Uv(tri.C, tri.Kind));
                }
                V normal = (tri.B - tri.A).Cross(tri.C - tri.A).Unit;
                mesh.Normals.Add(D(normal)); mesh.Normals.Add(D(normal)); mesh.Normals.Add(D(normal));
            }
            mesh.Freeze();
            var material = SceneMaterials.Make(set.Key.Rgb, set.Key.Kind);
            var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
            model.Freeze();
            group.Children.Add(model);
        }
        group.Freeze();
        return group;
    }

    private static Point3D P(V v) => new(v.X, v.Y, v.Z);
    private static Vector3D D(V v) => new(v.X, v.Y, v.Z);

    private sealed class Overlay(OrbitView view) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            var s = view.state;
            if (ActualWidth < 10 || ActualHeight < 10) return;
            dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            if (view.tunnelMode)
            {
                double boxWidth = Math.Min(281, ActualWidth - 24);
                bool indoors = view.tunnel?.IndoorTraces != null;
                dc.DrawRoundedRectangle(Ink(0xF2FBFF, 246), Stroke(Ink(0x9ABFCC)),
                    new Rect(12, 12, Math.Max(1, boxWidth), view.tunnel == null ? 47 : indoors ? 120 : 100), 5, 5);
                string mode = view.tunnel == null ? "Wind Tunnel  ·  CFD" :
                    indoors ? "Wind Tunnel  ·  Doors/windows open" :
                    view.tunnel.IsVolume ? "Wind Tunnel  ·  3D Animation" : "Wind Tunnel  ·  2D CFD";
                Write(dc, mode, new Point(21, 17), 12, Ink(0x115773), true);
                if (view.tunnel is { } result)
                {
                    Write(dc, Climate.WindDirectionLabel(result.Inlet.From) + "  ·  True North",
                        new Point(21, 35), 12, Ink(0x115773), true);
                    Write(dc, $"Inlet {result.Inlet.Speed:0.0} m/s", new Point(21, 54), 11, Muted);
                    Write(dc, result.Inlet.Source ?? "Manual inlet", new Point(21, 70), 11, Muted);
                    string[] labels = { "Slow", "Inlet", "Above inlet", "Fast" };
                    double x = 21;
                    for (int i = 0; i < labels.Length; i++)
                    {
                        dc.DrawEllipse(Ink(FlowColors[i]), null, new Point(x + 3, 96), 3, 3);
                        Write(dc, labels[i], new Point(x + 9, 89), 10, Text);
                        x += i == 2 ? 63 : 41;
                    }
                    if (indoors)
                        Write(dc, $"{result.DoorCount} doors / {result.WindowCount} windows · violet indoor paths",
                            new Point(21, 107), 11, Ink(DeepViolet), true);
                }
                else Write(dc, view.tunnelStatus ?? "Run Study to solve A/B", new Point(21, 35), 11, Muted);
            }
            else
            {
                Wind? weather = s.Wind;
                string label = weather is Wind w ? $"Incoming Wind  ·  {w.Speed:0.0} m/s" : "Incoming Wind  ·  no EPW hour";
                bool flowing = weather is { Speed: > 0 };
                double boxWidth = Math.Min(260, ActualWidth - 24);
                dc.DrawRoundedRectangle(Ink(0xF2FBFF, 242), Stroke(Ink(0x9ABFCC)),
                    new Rect(12, 12, Math.Max(1, boxWidth), flowing ? 62 : 44), 5, 5);
                Write(dc, label, new Point(21, 17), 12, Ink(0x115773), true);
                if (flowing)
                    Write(dc, Climate.WindDirectionLabel(weather.Value.From) + "  ·  True North",
                        new Point(21, 35), 12, Ink(0x115773), true);
                string detail = s.ActiveWindMode != WindMode.HourlyEpw ? s.WindSourceLabel + " · preset" :
                    weather is { Speed: 0 } ? "EPW · calm" : "EPW streamlines · uniform flow";
                Write(dc, detail,
                    new Point(21, flowing ? 53 : 35), 11, Muted);
            }
            Write(dc, "Drag to orbit   ·   Scroll to zoom", new Point(13, ActualHeight - 24), 11, Ink(0x203040));
            dc.Pop();
        }
    }

    private sealed class ViewCube : FrameworkElement
    {
        public ViewCube() { Width = 65; Height = 66; }
        protected override void OnRender(DrawingContext dc)
        {
            var edge = Stroke(Ink(0x8798A8));
            dc.DrawEllipse(null, Stroke(Brushes.White, 1.6), new Point(33, 48), 30, 13);
            Polygon(dc, Ink(0xFCFDFF), edge, new(32, 5), new(57, 18), new(32, 32), new(8, 18));
            Polygon(dc, Ink(0xD5DEE6), edge, new(8, 18), new(32, 32), new(32, 55), new(8, 41));
            Polygon(dc, Ink(0xEBF0F5), edge, new(32, 32), new(57, 18), new(57, 41), new(32, 55));
            Write(dc, "TOP", new Point(24, 13), 9, Text, true);
            Write(dc, "FR", new Point(13, 29), 9, Text, true);
            Write(dc, "RT", new Point(41, 29), 9, Text, true);
        }
    }
}

internal sealed class PlanView : FrameworkElement
{
    private readonly StudyState s;
    private readonly bool alternative;
    private readonly Action edit;
    private readonly Action<double> setCut;
    private readonly Tri[] context;
    private bool rotating, movingCut, cutHover;
    private double lastAngle, cutGrabY;
    private int drawnLevel = -1;
    private CutFace[] levelEdges = Array.Empty<CutFace>();
    private Tri[] levelFloor = Array.Empty<Tri>();
    private Size siteSize;
    private DrawingGroup siteGround, siteContext;
    private const double HandleOffset = -64;
    public BitmapSource Shadow;
    public FlowResult Flow;
    private static readonly Pen[] FlowPens = FlowColors.Select(rgb => Stroke(Ink(rgb, 205), 1.35)).ToArray();
    private static readonly Pen FlowArrowOutline = Stroke(Brushes.White, 1.1);
    private static readonly Brush FlowArrowFill = Ink(0x174C73);
    private static readonly Brush IndoorInk = Ink(0x6B28AC);
    private static readonly Pen IndoorDash = Stroke(IndoorInk, 2.35, true);
    private static readonly Pen OpeningMark = Stroke(IndoorInk, 4);
    private double Scale => Math.Max(.001, Math.Min(ActualWidth, ActualHeight) / (s.Span * 2.05));
    private Point Middle => new(ActualWidth * .5, ActualHeight * .52);
    private double Ring => s.Span * .70 * Scale;

    public PlanView(StudyState state, bool alternative, Action edit, Action<double> setCut)
    {
        s = state;
        this.alternative = alternative;
        this.edit = edit;
        this.setCut = setCut;
        Focusable = true;
        ClipToBounds = true;
        context = s.Scene.Site.Where(t => (t.B - t.A).Cross(t.C - t.A).Z > .0001)
            .OrderBy(t => t.Center.Z).ToArray();
        MouseLeftButtonDown += Start;
        MouseMove += Move;
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
        LostMouseCapture += (_, _) => { rotating = movingCut = false; HoverCut(false); };
        MouseLeave += (_, _) => { if (!movingCut) HoverCut(false); };
    }

    private Point P(V v) => Middle + new Vector((v.X - s.Center.X) * Scale, -(v.Y - s.Center.Y) * Scale);
    private V World(Point p) => new(s.Center.X + (p.X - Middle.X) / Scale,
        s.Center.Y - (p.Y - Middle.Y) / Scale, s.Pivot.Z);
    private static double Angle(Point p, Point pivot) => Math.Atan2(p.Y - pivot.Y, p.X - pivot.X) / Climate.Rad;
    private Point Handle(Point pivot)
    {
        double angle = (HandleOffset + s.B) * Climate.Rad;
        return pivot + new Vector(Math.Cos(angle), Math.Sin(angle)) * Ring;
    }

    private double CutScreenY => P(new V(s.Center.X, s.CutY)).Y;

    private bool OverCut(Point p) =>
        Math.Abs(p.Y - CutScreenY) <= 10 && p.X >= 12 && p.X <= ActualWidth - 12;

    private void HoverCut(bool value)
    {
        Cursor = value ? Cursors.SizeNS : null;
        if (cutHover == value) return;
        cutHover = value;
        InvalidateVisual();
    }

    private void Start(object sender, MouseButtonEventArgs e)
    {
        Focus();
        Point p = e.GetPosition(this), pivot = P(s.Pivot);
        if (alternative && s.SetPivot)
        {
            s.MovePivot(World(p));
            s.SetPivot = false;
            edit();
            e.Handled = true;
            return;
        }

        bool onHandle = alternative && (p - Handle(pivot)).Length <= 16;
        if (!onHandle && OverCut(p))
        {
            if (!CaptureMouse()) return;
            movingCut = true;
            cutGrabY = p.Y - CutScreenY;
            HoverCut(true);
        }
        else if (alternative && (onHandle || Math.Abs((p - pivot).Length - Ring) <= 10))
        {
            if (!CaptureMouse()) return;
            rotating = true;
            lastAngle = Angle(p, pivot);
        }
        else return;
        e.Handled = true;
    }

    private void Move(object sender, MouseEventArgs e)
    {
        Point p = e.GetPosition(this);
        if (movingCut && e.LeftButton == MouseButtonState.Pressed)
        {
            setCut(World(new Point(p.X, p.Y - cutGrabY)).Y);
            return;
        }
        if (rotating && e.LeftButton == MouseButtonState.Pressed)
        {
            double angle = Angle(p, P(s.Pivot));
            double step = Climate.Wrap(angle - lastAngle + 180) - 180;
            s.B = (s.B + step) % 360;
            lastAngle = angle;
            edit();
            return;
        }
        HoverCut(!(alternative && s.SetPivot) && OverCut(p));
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Ink(0xF2F4F6), null, new Rect(RenderSize));
        if (ActualWidth < 40 || ActualHeight < 40) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        if (siteGround == null || siteSize != RenderSize) CacheSite();
        dc.DrawDrawing(siteGround);
        if (Shadow != null)
        {
            var nw = P(s.Center + new V(-s.ShadowRange, s.ShadowRange));
            var se = P(s.Center + new V(s.ShadowRange, -s.ShadowRange));
            dc.PushOpacity(.60);
            dc.DrawImage(Shadow, new Rect(nw, se));
            dc.Pop();
        }
        dc.DrawDrawing(siteContext);

        if (Flow is { } field)
        {
            foreach (var trace in field.Traces)
            {
                for (int i = 3; i < trace.Length; i += 3)
                    dc.DrawLine(FlowPens[FlowBand(trace[i].SpeedRatio)], P(trace[i - 3].Position), P(trace[i].Position));
            }
            foreach (var arrow in field.Arrows)
            {
                Point p = P(arrow.Position);
                Vector tangent = new(arrow.Toward.X, -arrow.Toward.Y);
                Vector normal = new(-tangent.Y, tangent.X);
                Polygon(dc, FlowArrowFill, FlowArrowOutline, p + tangent * 5.6,
                    p - tangent * 3.4 + normal * 3.7, p - tangent * 3.4 - normal * 3.7);
            }
        }

        if (drawnLevel != s.Level)
        {
            drawnLevel = s.Level;
            levelEdges = s.Scene.Building.Select(t => (t.Slice(2, s.PlanCutZ), t.Kind))
                .Where(item => item.Item1.HasValue).Select(item => new CutFace(item.Item1.Value.Start, item.Item1.Value.End, item.Kind)).ToArray();
            double planZ = s.PlanCutZ;
            levelFloor = s.Scene.Building.Where(t => t.A.Z < planZ && t.A.Z >= planZ - 6 &&
                Math.Abs(t.B.Z - t.A.Z) <= .05 && Math.Abs(t.C.Z - t.A.Z) <= .05 &&
                (t.B - t.A).Cross(t.C - t.A).Z >= 0).ToArray();
        }
        var rotation = s.Rotation(alternative);
        V lo = s.Bounds.Min, hi = s.Bounds.Max;
        V[] corners = { new(lo.X, lo.Y), new(hi.X, lo.Y), new(hi.X, hi.Y), new(lo.X, hi.Y) };
        if (alternative)
            Polygon(dc, null, Stroke(Ink(0x566474), 1.7, true), corners.Select(P).ToArray());
        // Horizontal triangles just below the cut give the actual floor footprint and furniture silhouettes.
        var floorColor = Ink(0xFCFBF7);
        foreach (var t in levelFloor)
            Polygon(dc, floorColor, null, P(rotation.Apply(t.A)), P(rotation.Apply(t.B)), P(rotation.Apply(t.C)));
        var wall = Stroke(Ink(0x303A43), 3.3);
        var glazing = Stroke(Ink(0x6397B2), 2.0);
        foreach (var edge in levelEdges)
            dc.DrawLine(edge.Kind == Surface.Glass ? glazing : wall, P(rotation.Apply(edge.A)), P(rotation.Apply(edge.B)));
        if (Flow is { IndoorTraces: not null } indoor) DrawIndoor(dc, indoor);

        double y = CutScreenY;
        var cutBrush = cutHover ? Blue : Ink(0x26333E);
        var cut = Stroke(cutBrush, cutHover ? 2.25 : 1.55, true);
        dc.DrawLine(cut, new Point(27, y), new Point(ActualWidth - 27, y));
        foreach (double x in new[] { 19.0, ActualWidth - 26 })
        {
            Write(dc, "A", new Point(x - 4, y - 23), 15, Text, true);
            Polygon(dc, cutBrush, null, new(x, y - 2), new(x - 5, y + 8), new(x + 5, y + 8));
        }

        double gripX = ActualWidth - 67;
        dc.DrawRoundedRectangle(Brushes.White, Stroke(cutBrush), new Rect(gripX, y - 10, 25, 20), 4, 4);
        Write(dc, "↕", new Point(gripX + 8, y - 9), 13, cutBrush, true);

        Point n = new(ActualWidth - 38, 56);
        Vector north = new(s.Scene.North.X, -s.Scene.North.Y);
        Arrow(dc, n - north * 8, n + north * 21, Text, 2.3);
        Write(dc, "N", n + north * 33 - new Vector(5, 6), 16, Text, true);

        if (alternative)
        {
            var pivot = P(s.Pivot);
            var handle = Handle(pivot);
            dc.DrawEllipse(null, Stroke(Blue, 1.5), pivot, Ring, Ring);
            dc.DrawLine(Stroke(Blue, 2.6), pivot, handle);
            dc.DrawEllipse(Brushes.White, Stroke(Blue, 2), pivot, 10, 10);
            dc.DrawLine(Stroke(Blue, 2), pivot - new Vector(6, 0), pivot + new Vector(6, 0));
            dc.DrawLine(Stroke(Blue, 2), pivot - new Vector(0, 6), pivot + new Vector(0, 6));
            dc.DrawEllipse(Blue, Stroke(Brushes.White, 1.5), handle, 9, 9);
            var label = new Point(Math.Clamp(handle.X + 10, 6, Math.Max(6, ActualWidth - 123)),
                Math.Clamp(handle.Y - 40, 6, ActualHeight - 38));
            dc.DrawRoundedRectangle(Brushes.White, Stroke(Blue, 1.4), new Rect(label, new Size(114, 30)), 5, 5);
            Write(dc, StudyWindow.AngleLabel(s.B, true), label + new Vector(8, 4), 17, Blue, true);
        }
        Write(dc, s.SetPivot && alternative ? "Click the new pivot" : alternative ? "Drag ring to rotate B   ·   Drag A–A to move section" : "A · original orientation   ·   Drag A–A to move section",
            new Point(12, ActualHeight - 23), 12, Muted, true);
        dc.Pop();
    }

    private void DrawIndoor(DrawingContext dc, FlowResult field)
    {
        double bottom = s.Scene.Levels[s.Level].Z;
        double top = s.Scene.Levels.Skip(s.Level + 1).Select(l => l.Z)
            .Where(z => z >= bottom + 5).DefaultIfEmpty(bottom + 12).First();
        top = Math.Min(top, bottom + 12);
        bool NearLevel(V p) => p.Z >= bottom - .15 && p.Z < top;
        int openingsAtLevel = 0;
        foreach (var opening in field.Openings ?? Array.Empty<WindOpening>())
        {
            if (opening.Top <= bottom + .15 || opening.Bottom >= top) continue;
            V halfWidth = opening.Along * (opening.Width * .5);
            dc.DrawLine(OpeningMark, P(opening.Center - halfWidth), P(opening.Center + halfWidth));
            openingsAtLevel++;
        }
        bool atLevel = false, through = false;
        foreach (var trace in field.IndoorTraces)
        {
            var path = new StreamGeometry();
            bool drawing = false, visible = false;
            using (var pen = path.Open())
            {
                for (int i = 1; i < trace.Points.Length; i++)
                {
                    V a = trace.Points[i - 1].Position, b = trace.Points[i].Position;
                    if (!NearLevel(a) || !NearLevel(b)) { drawing = false; continue; }
                    if (!drawing) pen.BeginFigure(P(a), false, false);
                    pen.LineTo(P(b), true, false);
                    drawing = visible = true;
                }
            }
            if (!visible) continue;
            dc.DrawGeometry(null, IndoorDash, path);
            atLevel = true;
            through |= trace.HasEntry && trace.HasExit;
        }
        foreach (var arrow in field.IndoorArrows)
        {
            if (!NearLevel(arrow.Position)) continue;
            Point p = P(arrow.Position);
            Vector tangent = new(arrow.Toward.X, -arrow.Toward.Y);
            if (tangent.Length < .12) continue;
            tangent.Normalize();
            Vector normal = new(-tangent.Y, tangent.X);
            Polygon(dc, IndoorInk, FlowArrowOutline, p + tangent * 5.6,
                p - tangent * 3.4 + normal * 3.7, p - tangent * 3.4 - normal * 3.7);
        }
        string caption = through ? "Indoor wind · entry-to-exit path" : atLevel
            ? "Indoor wind · partial path" : "Indoor wind · no path resolved here";
        dc.DrawRoundedRectangle(Ink(0xFBF4FF, 242), Stroke(IndoorInk),
            new Rect(10, 10, 195, openingsAtLevel > 0 ? 42 : 24), 4, 4);
        Write(dc, caption, new Point(17, 14), 11, IndoorInk, true);
        if (openingsAtLevel > 0)
            Write(dc, $"{openingsAtLevel} marked openings at this level", new Point(17, 31), 11, IndoorInk);
    }

    private void CacheSite()
    {
        siteSize = RenderSize;
        siteGround = new DrawingGroup();
        siteContext = new DrawingGroup();
        using (var ground = siteGround.Open())
        using (var upper = siteContext.Open())
        {
            var pen = Stroke(Ink(0xE2E7EC));
            for (int i = -10; i <= 10; i++)
            {
                double off = i * 5 * Scale;
                ground.DrawLine(pen, new Point(Middle.X + off, 0), new Point(Middle.X + off, ActualHeight));
                ground.DrawLine(pen, new Point(0, Middle.Y + off), new Point(ActualWidth, Middle.Y + off));
            }
            foreach (var tri in context)
                SiteTriangle(tri.Kind is Surface.Ground or Surface.Road or Surface.SiteLine ? ground : upper, tri);
        }
        siteGround.Freeze();
        siteContext.Freeze();
    }

    private void SiteTriangle(DrawingContext dc, Tri t)
    {
        var color = t.Kind switch
        {
            Surface.Ground => Ink(0xEFF1EB),
            Surface.Tree => Ink(0xB6C5A3),
            Surface.Road => Ink(t.Rgb == 0xF3F1E7 ? 0xF5F5F1u : 0xB7BCC4u),
            Surface.SiteLine => Ink(0xB3BAC1),
            _ => Ink(0xD0D4D8)
        };
        Polygon(dc, color, null, P(t.A), P(t.B), P(t.C));
    }
}

internal sealed class SectionView : FrameworkElement
{
    private readonly StudyState s;
    private readonly bool alternative;
    private SectionData filledSection;
    private Size filledSize;
    private Geometry solidFill, glazingFill;
    private SectionLightKey? requested;
    private ClimateFrame climate;
    private static readonly Brush CutHatch = MakeCutHatch();

    public SectionView(StudyState state, bool alternative) { s = state; this.alternative = alternative; ClipToBounds = true; }

    public void SetClimate(SectionLightKey input, ClimateFrame frame)
    {
        if (frame?.Input.Section?.Section != input.Section) frame = null;
        if (requested == input && ReferenceEquals(climate, frame)) return;
        requested = input;
        climate = frame;
        InvalidateVisual();
    }

    private static Brush MakeCutHatch()
    {
        var tile = new DrawingGroup();
        using (var dc = tile.Open())
        {
            dc.DrawRectangle(Ink(0x46525B), null, new Rect(0, 0, 8, 8));
            var diagonal = Stroke(Ink(0x829098, 130), .75);
            dc.DrawLine(diagonal, new Point(0, 8), new Point(8, 0));
            dc.DrawLine(diagonal, new Point(-1, 1), new Point(1, -1));
            dc.DrawLine(diagonal, new Point(7, 9), new Point(9, 7));
        }
        tile.Freeze();
        var brush = new DrawingBrush(tile)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 8, 8),
            Viewbox = new Rect(0, 0, 8, 8),
            Stretch = Stretch.Fill
        };
        brush.Freeze();
        return brush;
    }

    private Geometry Fill(CutFace[] edges, double level, double scale)
    {
        var hits = new List<SectionPoche.Crossing>();
        var spans = new List<(double Left, double Right)>();
        var figure = new StreamGeometry { FillRule = FillRule.Nonzero };
        double baseY = ActualHeight * .72, centerX = ActualWidth * .5;
        using (var path = figure.Open())
        {
            const double step = .90;
            for (double row = 0; row < ActualHeight; row += step)
            {
                double z = level + (baseY - row - step * .5) / scale;
                SectionPoche.Scan(edges, z, hits, spans);
                foreach (var (left, right) in spans)
                {
                    double a = centerX + (left - s.Center.X) * scale;
                    double b = centerX + (right - s.Center.X) * scale;
                    if (a >= ActualWidth || b <= 0) continue;
                    path.BeginFigure(new Point(a, row), true, true);
                    path.LineTo(new Point(b, row), false, false);
                    path.LineTo(new Point(b, row + step + .07), false, false);
                    path.LineTo(new Point(a, row + step + .07), false, false);
                }
            }
        }
        figure.Freeze();
        return figure;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(235, 232, 226), Color.FromRgb(250, 248, 241), 90),
            null, new Rect(RenderSize));
        if (ActualWidth < 30 || ActualHeight < 30) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        double level = s.Scene.Levels[s.Level].Z;
        double scale = Math.Min(ActualWidth / (s.Span * 1.52), ActualHeight / (s.Span * 1.04));
        Point P(V v) => new(ActualWidth / 2 + (v.X - s.Center.X) * scale,
            ActualHeight * .72 - (v.Z - level) * scale);
        var data = climate?.Input.Section?.Section == s.SectionInput(alternative) ? climate.Section : null;
        double baseY = P(new V(0, 0, s.GroundZ)).Y;
        dc.DrawRectangle(Ink(0xD8D5CB), null, new Rect(0, Math.Clamp(baseY, 0, ActualHeight),
            ActualWidth, Math.Max(0, ActualHeight - baseY)));
        foreach (var story in s.Scene.Levels)
        {
            double y = P(new V(0, 0, story.Z)).Y;
            dc.DrawLine(Stroke(Ink(0xB6B4AD), 1, true), new Point(0, y), new Point(ActualWidth, y));
            if (y > 46 && y < ActualHeight - 25) Write(dc, story.Name, new Point(11, y - 17), 10, Muted);
        }
        if (data != null && (!ReferenceEquals(filledSection, data) || filledSize != RenderSize))
        {
            filledSection = data;
            filledSize = RenderSize;
            solidFill = Fill(data.Edges.Where(e => e.Kind == Surface.Solid).ToArray(), level, scale);
            glazingFill = Fill(data.Edges.Where(e => e.Kind == Surface.Glass).ToArray(), level, scale);
        }
        if (data != null)
        {
            dc.DrawGeometry(CutHatch, null, solidFill);
            dc.DrawGeometry(Ink(0xA8D4E9, 155), null, glazingFill);
            var dark = Stroke(Ink(0x313B43), Math.Clamp(scale * .16, 1.25, 2.4));
            var glass = Stroke(Ink(0x6199B9), Math.Clamp(scale * .14, 1.2, 2.1));
            foreach (var e in data.Edges)
                dc.DrawLine(e.Kind == Surface.Glass ? glass : dark, P(e.A), P(e.B));
        }

        var sun = climate?.Input.Section?.Sun ?? s.Sun;
        var hits = data != null && s.Sun.Z > 0 ? climate.Sunlit : Array.Empty<Receiver>();
        var lit = Ink(0xFCB726);
        var litPen = Stroke(lit, 5);
        foreach (var hit in hits)
        {
            Point p = P(hit.Point);
            Vector segment = Math.Abs(hit.Normal.Z) > .4 ? new Vector(hit.Length * scale * .72, 0)
                : new Vector(0, hit.Length * scale * .72);
            dc.DrawLine(litPen, p - segment, p + segment);
        }
        var visible = hits.Where(h => P(h.Point).X > 9 && P(h.Point).X < ActualWidth - 9 &&
            P(h.Point).Y > 65 && P(h.Point).Y < ActualHeight - 20).ToArray();
        if (visible.Length > 0)
        {
            var p = P(visible[visible.Length / 2].Point);
            var d = new Vector(sun.X, -sun.Z);
            if (d.Length > .001)
            {
                d.Normalize();
                var cross = new Vector(-d.Y, d.X);
                var q = p + d * Math.Min(ActualWidth * .47, 170);
                Polygon(dc, Ink(0xFFCA57, 72), null, p - cross * 7, q - cross * 16, q + cross * 16, p + cross * 7);
                Arrow(dc, q, p, Ink(0xDF920C), 1.8);
            }
        }
        var label = climate?.Input.Section != requested || data == null ? "Direct Sun  ·  updating…" :
            sun.Z <= 0 ? "Direct Sun  ·  below horizon" : hits.Length == 0
            ? "Direct Sun  ·  no lit receivers" : "Direct Sun  ·  lit surfaces";
        dc.DrawRoundedRectangle(Ink(0xFFF7DD, 244), Stroke(Ink(0xDFC078)), new Rect(12, 12, 188, 29), 5, 5);
        Write(dc, label, new Point(21, 18), 12, Ink(0x78520C), true);
        dc.DrawRectangle(CutHatch, Stroke(Ink(0x36414A)), new Rect(12, ActualHeight - 25, 13, 12));
        Write(dc, "Cut material · A–A", new Point(31, ActualHeight - 26), 11, Muted);
        dc.Pop();
    }
}















