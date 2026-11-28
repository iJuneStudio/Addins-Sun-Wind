using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;

namespace SunWindStudy;

public sealed class Ribbon : IExternalApplication
{
    public Result OnStartup(UIControlledApplication application)
    {
        const string tab = "Sun & Wind Study";
        application.CreateRibbonTab(tab);
        var study = application.CreateRibbonPanel(tab, "Study");
        var deliver = application.CreateRibbonPanel(tab, "Output and Help");
        var sample = application.CreateRibbonPanel(tab, "Sample");
        var addIns = application.CreateRibbonPanel(tab);
        foreach (var (id, text, command, icon) in new (string, string, Type, string)[]
        {
            ("Study", "Sun & Wind\nStudy", typeof(OpenStudy), "sun"),
            ("Run", "Run\nStudy", typeof(OpenStudy), "play"),
            ("Settings", "Study\nSettings", typeof(OpenSettings), "settings"),
            ("Results", "Results", typeof(OpenResults), "results"),
            ("Export", "Export\nImages", typeof(OpenExport), "export"),
            ("Help", "Help", typeof(ShowHelp), "help")
        })
        {
            AddButton(id is "Study" or "Run" or "Settings" ? study : deliver, id, text, command, icon);
            AddButton(addIns, id, text, command, icon);
        }
        AddButton(study, "Tunnel", "Wind\nTunnel", typeof(OpenWindTunnel), "tunnel");
        AddButton(sample, "Sample", "Create Test" + "\nModel", typeof(CreateSample), "plan");
        return Result.Succeeded;
    }

    private static void AddButton(RibbonPanel panel, string id, string text, Type command, string icon)
    {
        var item = (PushButton)panel.AddItem(new PushButtonData("SunWind." + id, text,
            typeof(Ribbon).Assembly.Location, command.FullName));
        item.LargeImage = StyleKit.Icon(icon, 32);
        item.Image = StyleKit.Icon(icon, 16);
        item.ToolTip = id == "Sample" ? "Create a separate Revit project for the study" :
            text.Replace('\n', ' ') + " · read-only orientation study";
    }

    public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenStudy : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Entry.Open(data, "study");
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenWindTunnel : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Entry.Open(data, "tunnel");
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenSettings : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Entry.Open(data, "settings");
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenResults : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Entry.Open(data, "results");
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenExport : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) => Entry.Open(data, "export");
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class ShowHelp : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        TaskDialog.Show("Sun & Wind Study", Entry.Help);
        return Result.Succeeded;
    }
}

internal static class Entry
{
    internal const string Help =
        "Select the building’s walls, floors, roof, windows and other moving elements in Revit. " +
        "Use a model group or a building-only selection, and keep roads, boundaries and neighboring buildings outside it. " +
        "Visible surrounding geometry is captured as the fixed site. The supplied sample automatically selects its study building.\n\n" +
        "Open Study Settings to review your site coordinates and date, or load a Thai hourly EPW file. " +
        "Drag the blue handle in plan, enter a decimal clockwise angle, or choose Set pivot and click a point. " +
        "Use A/B or Compare and scrub the time bar. Drag in 3D to orbit. Drag the A–A line vertically in plan or use the section slider to inspect another room.\n\n" +
        "Direct Sun marks sampled floor/wall surfaces with line of sight to the sun. Incoming Wind uses a Thai seasonal scenario or hourly EPW data. " +
        "The default Wind Tunnel mode treats Revit Doors and Windows in the selected building as open for wind. " +
        "Use Run Study to solve A/B, then look for violet dashed indoor traces and opening markers in 2D Plan.";

    internal static Result Open(ExternalCommandData data, string action)
    {
        try
        {
            var ui = data.Application.ActiveUIDocument;
            if (ui == null || ui.Document.IsFamilyDocument)
                throw new InvalidOperationException("Open a Revit project first.");
            var scene = Snapshot.Read(ui);
            var window = new StudyWindow(scene, action);
            new WindowInteropHelper(window).Owner = data.Application.MainWindowHandle;
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            TaskDialog.Show("Sun & Wind Study", ex.Message);
        }
        return Result.Succeeded;
    }
}

internal static class Snapshot
{
    internal const string DemoId = "SunWindStudy.Sample";
    private const int TriangleLimit = 220_000;
    private const double ContextRadius = 180 / .3048;

    internal static Scene Read(UIDocument ui)
    {
        Document doc = ui.Document;
        var ids = new HashSet<ElementId>();
        foreach (var id in ui.Selection.GetElementIds()) AddMoving(doc.GetElement(id), ids);
        if (ids.Count == 0 && ui.Selection.GetElementIds().Count == 0)
            foreach (DirectShape item in new FilteredElementCollector(doc).OfClass(typeof(DirectShape)))
                if (item.ApplicationId == DemoId && item.ApplicationDataId == "building") ids.Add(item.Id);
        if (ids.Count == 0)
            throw new InvalidOperationException("Select the study building in Revit before opening the study.");

        var openingCategories = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows });
        foreach (var insert in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance))
                     .WherePasses(openingCategories).Cast<FamilyInstance>())
            if (!ids.Contains(insert.Id) && insert.Host is { } host && ids.Contains(host.Id))
                AddMoving(insert, ids);

        var moving = new List<Tri>();
        var site = new List<Tri>();
        var options = new Options { DetailLevel = ViewDetailLevel.Medium, IncludeNonVisibleObjects = false };
        int skipped = 0, links = 0;
        var elements = ids.Select(id => doc.GetElement(id)).ToArray();
        var inserts = elements.OfType<FamilyInstance>().Where(IsWindOpening).ToArray();
        var omitted = new HashSet<ElementId>();
        var apertures = new List<(ElementId Host, WindOpening Opening)>();
        foreach (var insert in inserts)
        {
            OmitInsert(insert, omitted);
            if (ReadOpening(insert) is { } opening)
                apertures.Add((insert.Host?.Id ?? ElementId.InvalidElementId, opening));
        }
        var byHost = apertures.ToLookup(a => a.Host, a => a.Opening);
        var wind = inserts.Length == 0 ? null : new List<Tri>();
        int estimatedCuts = 0;
        foreach (var element in elements)
        {
            int start = moving.Count;
            AddElement(element, Transform.Identity, options, moving, ref skipped);
            if (wind == null || omitted.Contains(element.Id)) continue;
            if (element is Wall wall && wall.Location is LocationCurve { Curve: Line } && byHost.Contains(element.Id))
            {
                var geometry = moving.GetRange(start, moving.Count - start).ToArray();
                var original = new Occluders(geometry, true);
                foreach (var opening in byHost[element.Id])
                {
                    if (WindAperture.HasGap(original, opening)) continue;
                    geometry = WindAperture.Cut(geometry, opening);
                    estimatedCuts++;
                }
                wind.AddRange(geometry);
            }
            else
                for (int i = start; i < moving.Count; i++) wind.Add(moving[i]);
        }
        if (moving.Count == 0) throw new InvalidOperationException("The selection has no usable model surfaces.");

        Box building = moving.Select(t => t.Bounds).Aggregate((a, b) => a.Merge(b));
        V center = building.Center;
        var visible = FilteredElementCollector.IsViewValidForElementIteration(doc, doc.ActiveView.Id)
            ? new FilteredElementCollector(doc, doc.ActiveView.Id)
            : new FilteredElementCollector(doc);
        foreach (var e in visible.WhereElementIsNotElementType())
        {
            if (ids.Contains(e.Id)) continue;
            if (e is RevitLinkInstance link)
            {
                var linked = link.GetLinkDocument();
                if (linked == null) continue;
                links++;
                Transform tf = link.GetTotalTransform();
                var linkedView = new FilteredElementCollector(doc, doc.ActiveView.Id, link.Id);
                foreach (var item in linkedView.WhereElementIsNotElementType())
                    if (IsCandidate(item) && Near(item, tf, center, building.Size))
                        AddElement(item, tf, options, site, ref skipped);
            }
            else if (IsCandidate(e) && Near(e, Transform.Identity, center, building.Size))
                AddElement(e, Transform.Identity, options, site, ref skipped);
        }
        if (site.Count + moving.Count > TriangleLimit) ThrowLimit();

        var location = doc.ActiveProjectLocation;
        var zero = location.GetProjectPosition(XYZ.Zero);
        var x = location.GetProjectPosition(XYZ.BasisX);
        var y = location.GetProjectPosition(XYZ.BasisY);
        V north = new V(x.NorthSouth - zero.NorthSouth, y.NorthSouth - zero.NorthSouth).Unit;
        if (north.Length < .5) throw new InvalidOperationException("Could not read the Revit shared True North axes.");
        var siteLocation = doc.SiteLocation;
        double ground = building.Min.Z;
        bool isDemo = ids.Any(id => doc.GetElement(id) is DirectShape shape && shape.ApplicationId == DemoId);
        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .Where(l => !isDemo || !l.Name.StartsWith("Sample ", StringComparison.Ordinal))
            .Where(l => l.ProjectElevation >= ground - 6 && l.ProjectElevation <= building.Max.Z + .1)
            .OrderBy(l => l.ProjectElevation).Select(l => new Story(l.Name, l.ProjectElevation)).ToArray();
        if (levels.Length == 0) levels = new[] { new Story("Base level", ground) };
        int doors = inserts.Count(f => f.Category.Id.Value == (long)BuiltInCategory.OST_Doors);
        return new Scene(doc.Title, moving.ToArray(), site.ToArray(), levels, north,
            siteLocation.Latitude / Climate.Rad, siteLocation.Longitude / Climate.Rad, links, skipped)
        {
            WindWithOpenings = wind == null ? null :
                new WindModel(wind.ToArray(), apertures.Select(a => a.Opening).ToArray(), doors, inserts.Length - doors, estimatedCuts)
        };
    }

    private static bool IsWindOpening(FamilyInstance instance) =>
        instance.Category?.Id.Value is (long)BuiltInCategory.OST_Doors or (long)BuiltInCategory.OST_Windows;

    private static void OmitInsert(FamilyInstance instance, HashSet<ElementId> omitted)
    {
        if (!omitted.Add(instance.Id)) return;
        foreach (var id in instance.GetSubComponentIds())
        {
            if (instance.Document.GetElement(id) is FamilyInstance child) OmitInsert(child, omitted);
            else omitted.Add(id);
        }
    }

    private static WindOpening? ReadOpening(FamilyInstance instance)
    {
        var bounds = instance.get_BoundingBox(null);
        XYZ insertion = (instance.Location as LocationPoint)?.Point;
        XYZ anchor = insertion ?? (bounds == null ? null : bounds.Transform.OfPoint((bounds.Min + bounds.Max) * .5));
        if (anchor == null) return null;
        var facing = instance.FacingOrientation;
        V normal = new V(facing.X, facing.Y).Unit;
        double depth = 1.5;
        if (instance.Host is Wall wall)
        {
            // A wall location line can sit on either finish face.
            depth = 2 * wall.Width + .4;
            if (wall.Location is LocationCurve { Curve: Line line })
            {
                XYZ origin = line.GetEndPoint(0);
                V alongWall = new V(line.Direction.X, line.Direction.Y).Unit;
                V delta = ToV(anchor) - ToV(origin);
                V onWall = ToV(origin) + alongWall * delta.Dot(alongWall);
                anchor = new XYZ(onWall.X, onWall.Y, anchor.Z);
                normal = new V(-alongWall.Y, alongWall.X);
            }
        }
        if (normal.Length < .5) return null;
        V along = new(normal.Y, -normal.X);
        bool door = instance.Category.Id.Value == (long)BuiltInCategory.OST_Doors;
        double width = Dimension(door ? BuiltInParameter.DOOR_WIDTH : BuiltInParameter.WINDOW_WIDTH, BuiltInParameter.FAMILY_WIDTH_PARAM);
        double height = Dimension(door ? BuiltInParameter.DOOR_HEIGHT : BuiltInParameter.WINDOW_HEIGHT, BuiltInParameter.FAMILY_HEIGHT_PARAM);
        if (width <= .1 || height <= .1) return null;
        double bottom = bounds != null ? bounds.Transform.OfPoint(bounds.Min).Z : anchor.Z;
        var sill = instance.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
        if (sill is { HasValue: true, StorageType: StorageType.Double } &&
            instance.Document.GetElement(instance.LevelId) is Level level)
            bottom = level.ProjectElevation + sill.AsDouble();
        else if (door && insertion != null) bottom = insertion.Z;
        return new WindOpening(new V(anchor.X, anchor.Y, bottom + height * .5), along, width, height, depth);

        double Dimension(BuiltInParameter first, BuiltInParameter fallback)
        {
            foreach (var id in new[] { first, fallback })
                foreach (var element in new Element[] { instance, instance.Symbol })
                    if (element?.get_Parameter(id) is { HasValue: true, StorageType: StorageType.Double } parameter &&
                        parameter.AsDouble() > .1)
                        return parameter.AsDouble();
            return 0;
        }
    }

    private static void AddMoving(Element e, HashSet<ElementId> ids)
    {
        if (e == null) return;
        if (e is Group group)
        {
            foreach (var id in group.GetMemberIds()) AddMoving(e.Document.GetElement(id), ids);
            return;
        }
        if (!IsCandidate(e) || IsFixedSite(e) || !ids.Add(e.Id)) return;
        if (e is Wall wall)
            foreach (var id in wall.FindInserts(true, false, true, true))
                AddMoving(e.Document.GetElement(id), ids);
        if (e is FamilyInstance family)
            foreach (var id in family.GetSubComponentIds()) AddMoving(e.Document.GetElement(id), ids);
    }

    private static bool IsFixedSite(Element e)
    {
        if (e is DirectShape shape && shape.ApplicationId == DemoId)
            return shape.ApplicationDataId != "building";
        return e.Category?.Id.Value is (long)BuiltInCategory.OST_Planting or (long)BuiltInCategory.OST_Topography
            or (long)BuiltInCategory.OST_Toposolid or (long)BuiltInCategory.OST_SiteProperty;
    }

    private static bool IsCandidate(Element e) =>
        e is not Group && e is not RevitLinkInstance && !e.ViewSpecific && e.Category?.CategoryType == CategoryType.Model;

    private static bool Near(Element e, Transform transform, V center, V size)
    {
        var box = e.get_BoundingBox(null);
        if (box == null) return false;
        V boundsCenter = ToV(transform.OfPoint(box.Transform.OfPoint((box.Max + box.Min) * .5)));
        V delta = boundsCenter - center;
        double padding = (box.Max - box.Min).GetLength() * .5;
        return Math.Abs(delta.X) < ContextRadius + size.X * .5 + padding &&
               Math.Abs(delta.Y) < ContextRadius + size.Y * .5 + padding;
    }

    private static void AddElement(Element element, Transform transform, Options options, List<Tri> result, ref int skipped)
    {
        long category = element.Category?.Id.Value ?? 0;
        Surface kind = category switch
        {
            (long)BuiltInCategory.OST_Planting => Surface.Tree,
            (long)BuiltInCategory.OST_Topography or (long)BuiltInCategory.OST_Toposolid => Surface.Ground,
            (long)BuiltInCategory.OST_SiteProperty => Surface.SiteLine,
            _ => Surface.Solid
        };
        if (element is DirectShape ds && ds.ApplicationId == DemoId)
            kind = ds.ApplicationDataId switch
            {
                "ground" => Surface.Ground, "road" => Surface.Road, "tree" => Surface.Tree,
                "line" => Surface.SiteLine, _ => Surface.Solid
            };
        int start = result.Count;
        try
        {
            var geometry = element.get_Geometry(options);
            if (geometry != null) Walk(element.Document, geometry, transform, kind, result);
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException)
        {
            result.RemoveRange(start, result.Count - start);
            skipped++;
        }
        if (result.Count > TriangleLimit) ThrowLimit();
    }

    private static void Walk(Document doc, GeometryElement geometry, Transform transform, Surface kind, List<Tri> result)
    {
        foreach (var item in geometry)
        {
            switch (item)
            {
                case GeometryInstance instance:
                    Walk(doc, instance.GetSymbolGeometry(), transform.Multiply(instance.Transform), kind, result);
                    break;
                case Solid solid when solid.Faces.Size > 0:
                    ReadSolid(doc, solid, transform, kind, result);
                    break;
                case Mesh mesh:
                    ReadMesh(doc, mesh, transform, mesh.MaterialElementId, kind, result);
                    break;
                case Curve curve when kind == Surface.SiteLine:
                    var pts = curve.Tessellate();
                    for (int i = 1; i < pts.Count; i++)
                    {
                        V a = ToV(transform.OfPoint(pts[i - 1])), b = ToV(transform.OfPoint(pts[i]));
                        V n = new V(b.Y - a.Y, a.X - b.X).Unit * .035;
                        result.Add(new Tri(a + n, a - n, b + n, 0x53637A, kind));
                        result.Add(new Tri(a - n, b - n, b + n, 0x53637A, kind));
                    }
                    break;
            }
            if (result.Count > TriangleLimit) ThrowLimit();
        }
    }

    private static void ReadSolid(Document doc, Solid solid, Transform transform, Surface kind, List<Tri> result)
    {
        int start = result.Count;
        foreach (Face face in solid.Faces)
        {
            ReadMesh(doc, face.Triangulate(kind == Surface.Tree ? 0 : .55), transform, face.MaterialElementId, kind, result);
            if (kind != Surface.Tree || result.Count - start <= 1_200) continue;
            uint color = result[start].Rgb;
            result.RemoveRange(start, result.Count - start);
            ReadPlantEnvelope(solid.GetBoundingBox(), transform, color, result);
            return;
        }
    }

    // Preserve a heavy planting solid's location, extents and material with a bounded foliage mesh.
    private static void ReadPlantEnvelope(BoundingBoxXYZ bounds, Transform transform, uint rgb, List<Tri> result)
    {
        Transform pose = transform.Multiply(bounds.Transform);
        XYZ center = (bounds.Min + bounds.Max) * .5, size = bounds.Max - bounds.Min;
        V Ring(int segment, double z, double radius)
        {
            double angle = segment * Math.PI / 6;
            return ToV(pose.OfPoint(new XYZ(center.X + Math.Cos(angle) * size.X * radius * .5,
                center.Y + Math.Sin(angle) * size.Y * radius * .5, bounds.Min.Z + z * size.Z)));
        }
        double[] heights = { .03, .25, .49, .74, .96 };
        double[] radii = { .30, .85, 1, .78, .29 };
        for (int i = 0; i < 12; i++)
        {
            for (int j = 1; j < heights.Length; j++)
            {
                V a = Ring(i, heights[j - 1], radii[j - 1]), b = Ring(i + 1, heights[j - 1], radii[j - 1]);
                V c = Ring(i + 1, heights[j], radii[j]), d = Ring(i, heights[j], radii[j]);
                result.Add(new Tri(a, b, c, rgb, Surface.Tree));
                result.Add(new Tri(a, c, d, rgb, Surface.Tree));
            }
            result.Add(new Tri(Ring(i + 1, heights[0], radii[0]), Ring(i, heights[0], radii[0]), Ring(0, 0, 0),
                rgb, Surface.Tree));
            result.Add(new Tri(Ring(i, heights[^1], radii[^1]), Ring(i + 1, heights[^1], radii[^1]), Ring(0, 1, 0),
                rgb, Surface.Tree));
        }
    }

    private static void ReadMesh(Document doc, Mesh mesh, Transform transform, ElementId matId, Surface kind, List<Tri> result)
    {
        var material = doc.GetElement(matId) as Material;
        uint rgb = kind switch { Surface.Tree => 0x6D9454, Surface.Ground => 0xA9BA80, _ => 0xD2D4D4 };
        if (material?.Color?.IsValid == true)
        {
            var c = material.Color;
            rgb = (uint)(c.Red << 16 | c.Green << 8 | c.Blue);
        }
        if (kind == Surface.Solid && material != null &&
            (material.Transparency >= 55 || string.Equals(material.MaterialClass, "Glass", StringComparison.OrdinalIgnoreCase)))
        {
            kind = Surface.Glass;
            rgb = 0x87BBD5;
        }
        for (int i = 0; i < mesh.NumTriangles; i++)
        {
            var t = mesh.get_Triangle(i);
            V a = ToV(transform.OfPoint(t.get_Vertex(0))), b = ToV(transform.OfPoint(t.get_Vertex(1)));
            V c = ToV(transform.OfPoint(t.get_Vertex(2)));
            if ((b - a).Cross(c - a).Length > 1e-8)
                result.Add(new Tri(a, b, c, rgb, kind));
        }
    }

    private static V ToV(XYZ p) => new(p.X, p.Y, p.Z);
    private static void ThrowLimit() =>
        throw new InvalidOperationException("The study exceeds 220,000 triangles. Use a dedicated Revit 3D view with categories and links reduced.");
}

[Transaction(TransactionMode.Manual)]
public sealed class CreateSample : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var save = new SaveFileDialog { Filter = "Revit project (*.rvt)|*.rvt", FileName = "SunWind-Showcase.rvt", AddExtension = true };
        if (save.ShowDialog() != true) return Result.Cancelled;
        try
        {
            using (var doc = data.Application.Application.NewProjectDocument(UnitSystem.Metric))
            {
                using var tx = new Transaction(doc, "Create isolated Sun & Wind sample");
                tx.Start();
                Sample.Build(doc);
                tx.Commit();
                doc.SaveAs(save.FileName, new SaveAsOptions { OverwriteExistingFile = true });
                doc.Close(false);
            }
            data.Application.OpenAndActivateDocument(save.FileName);
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
    }
}

internal static class Sample
{
    private sealed record Palette(ElementId Wall, ElementId Slab, ElementId Glass, ElementId Frame,
        ElementId Ground, ElementId Road, ElementId Paint, ElementId Context, ElementId Tree, ElementId Trunk,
        ElementId Paving, ElementId Metal, ElementId YoungLeaves);

    public static void Build(Document doc)
    {
        var p = new Palette(Mat(doc, "Plaster", 0xE1D8C9), Mat(doc, "Concrete", 0xA8A8A2),
            Mat(doc, "Glazing", 0x87BBD5, 78), Mat(doc, "Frames", 0x53636E), Mat(doc, "Lawn", 0xA6B779),
            Mat(doc, "Asphalt", 0x8B9199), Mat(doc, "Lane paint", 0xF3F1E7), Mat(doc, "Context", 0xB9BDC1),
            Mat(doc, "Canopy", 0x53763C), Mat(doc, "Trunk", 0x80674C),
            Mat(doc, "Paving", 0xC3BDB0), Mat(doc, "Roof flashing", 0xC9D2D7), Mat(doc, "Young leaves", 0x81A553));

        foreach (var level in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToArray())
            level.Name = "Sample " + level.Name;
        for (int i = 0; i < 4; i++)
            Level.Create(doc, i * 10.0).Name = "Level " + (i + 1);
        var type3D = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .First(t => t.ViewFamily == ViewFamily.ThreeDimensional);
        var overview = View3D.CreateIsometric(doc, type3D.Id);
        overview.Name = "Sun & Wind · Test Overview";
        XYZ forward = new XYZ(-115, 150, -115).Normalize();
        XYZ right = forward.CrossProduct(XYZ.BasisZ).Normalize();
        overview.SetOrientation(new ViewOrientation3D(new XYZ(115, -150, 140),
            right.CrossProduct(forward).Normalize(), forward));
        StartingViewSettings.GetStartingViewSettings(doc).ViewId = overview.Id;
        doc.SiteLocation.Latitude = 13.7563 * Climate.Rad;
        doc.SiteLocation.Longitude = 100.5018 * Climate.Rad;

        var solids = new List<GeometryObject>();
        var glass = new List<GeometryObject>();
        for (int floor = 0; floor < 4; floor++)
        {
            double z = floor * 10;
            solids.Add(Cuboid(-17, -16, z - .6, 17, 16, z, p.Slab));
            if (floor == 0)
            {
                solids.Add(Cuboid(-16.5, -.25, z, -15, .25, z + 9.4, p.Wall));
                solids.Add(Cuboid(-9, -.25, z, 16.5, .25, z + 9.4, p.Wall));
                solids.Add(Cuboid(-15, -.25, z + 8, -9, .25, z + 9.4, p.Wall));
            }
            else solids.Add(Cuboid(-16.5, -.25, z, 16.5, .25, z + 9.4, p.Wall));
            solids.Add(Cuboid(-.25, -16, z, .25, 0, z + 9.4, p.Wall));
            solids.Add(Cuboid(16.45, -16, z, 17, 16, z + 9.4, p.Wall)); // opaque test wall
            for (int i = 0; i < 4; i++)
            {
                double a = -16 + i * 8, b = a + 8;
                bool open = floor == 0 && i == 0;
                Facade(solids, glass, a, b, -16, z, false, p, open);
                Facade(solids, glass, a, b, 15.45, z, false, p, open);
                Facade(solids, glass, a, b, -17, z, true, p);
            }
        }
        solids.Add(Cuboid(-17.4, -16.4, 39.4, 17.4, 16.4, 40.2, p.Slab));
        solids.Add(Cuboid(-4, -5, 40.2, 4, 4, 43, p.Wall));
        solids.Add(Cuboid(-4.28, -5.28, 43, 4.28, 4.28, 43.30, p.Metal));
        solids.Add(Cuboid(-17.35, -16.35, 40.2, 17.35, -15.94, 41.32, p.Wall));
        solids.Add(Cuboid(-17.35, 15.94, 40.2, 17.35, 16.35, 41.32, p.Wall));
        solids.Add(Cuboid(-17.35, -15.94, 40.2, -16.94, 15.94, 41.32, p.Wall));
        solids.Add(Cuboid(16.94, -15.94, 40.2, 17.35, 15.94, 41.32, p.Wall));
        solids.Add(Cuboid(-17.46, -16.46, 41.32, 17.46, -15.84, 41.52, p.Metal));
        solids.Add(Cuboid(-17.46, 15.84, 41.32, 17.46, 16.46, 41.52, p.Metal));
        solids.Add(Cuboid(-17.46, -15.84, 41.32, -16.84, 15.84, 41.52, p.Metal));
        solids.Add(Cuboid(16.84, -15.84, 41.32, 17.46, 15.84, 41.52, p.Metal));
        Shape(doc, "Study building · structure and opaque walls", "building", solids);
        Shape(doc, "Study building · glass at open bays", "building", glass);

        Shape(doc, "Site lawn", "ground", new[] { Cuboid(-66, -63, -1.8, 66, 61, -1, p.Ground) });
        var roads = new List<GeometryObject>
        {
            Cuboid(-66, -47, -.99, 66, -34, -.91, p.Road),
            Cuboid(-66, -34, -.98, 66, -33.50, -.74, p.Slab),
            Cuboid(-66, -33.50, -.98, 66, -29.65, -.81, p.Paving),
            Cuboid(-2.6, -29.65, -.99, 2.6, -16.08, -.92, p.Paving)
        };
        for (int i = -64; i < 66; i += 4)
            roads.Add(Cuboid(i, -33.48, -.813, i + .025, -29.7, -.805, p.Slab));
        for (int i = -60; i < 65; i += 9)
            roads.Add(Cuboid(i, -41, -.9, i + 5, -40.75, -.88, p.Paint));
        Shape(doc, "Fixed road and lane markings", "road", roads);
        Shape(doc, "Fixed context masses", "context", new[]
        {
            Cuboid(-53, 17, -1, -32, 47, 34, p.Context),
            Cuboid(27, 24, -1, 53, 47, 29, p.Context),
            Cuboid(34, -25, -1, 56, 4, 23, p.Context),
            Cuboid(-59, -29, -1, -44, 8, 19, p.Context)
        });
        var trees = new List<GeometryObject>();
        foreach (var (x, y) in new[] { (-26,-25), (-9,-25), (24,-25), (-28,6), (-22,27), (17,26), (22,13) })
        {
            trees.Add(Cuboid(x - .35, y - .35, -1, x + .35, y + .35, 8, p.Trunk));
            trees.Add(Canopy(x, y, p.Tree, 1, 0));
            trees.Add(Canopy(x - 1.9, y + 1.4, p.YoungLeaves, .65, 3.2));
            trees.Add(Canopy(x + 1.7, y + .8, p.Tree, .61, 4.6));
            trees.Add(Canopy(x + .45, y - 1.6, p.YoungLeaves, .64, 3.4));
        }
        Shape(doc, "Fixed trees", "tree", trees);
        Shape(doc, "Fixed plot boundary", "line", new[]
        {
            Cuboid(-30,-30,-.94,29,-29.9,-.9,p.Frame), Cuboid(-30,31,-.94,29,31.1,-.9,p.Frame),
            Cuboid(-30,-30,-.94,-29.9,31,-.9,p.Frame), Cuboid(29,-30,-.94,29.1,31,-.9,p.Frame)
        });
    }

    private static void Facade(List<GeometryObject> opaque, List<GeometryObject> glass,
        double a, double b, double position, double z, bool side, Palette p, bool open = false)
    {
        Solid Part(double x1, double x2, double z1, double z2, ElementId m, double offset = 0, double thickness = .55) =>
            side ? Cuboid(position + offset, x1, z + z1, position + offset + thickness, x2, z + z2, m)
                : Cuboid(x1, position + offset, z + z1, x2, position + offset + thickness, z + z2, m);
        opaque.Add(Part(a, b, 0, 2.1, p.Wall));
        opaque.Add(Part(a, b, 8.2, 9.4, p.Wall));
        opaque.Add(Part(a, a + 1, 2.1, 8.2, p.Wall));
        opaque.Add(Part(b - 1, b, 2.1, 8.2, p.Wall));
        if (!open) opaque.Add(Part((a + b) / 2 - .10, (a + b) / 2 + .10, 2.1, 8.2, p.Frame));
        opaque.Add(Part(a + 1, b - 1, 2.10, 2.28, p.Frame, .1, .31));
        opaque.Add(Part(a + 1, b - 1, 8.02, 8.20, p.Frame, .1, .31));
        opaque.Add(Part(a + 1, a + 1.16, 2.28, 8.02, p.Frame, .1, .31));
        opaque.Add(Part(b - 1.16, b - 1, 2.28, 8.02, p.Frame, .1, .31));
        if (!open) glass.Add(Part(a + 1, b - 1, 2.1, 8.2, p.Glass, .24, .07));
    }

    private static Solid Canopy(double x, double y, ElementId m, double scale, double rise)
    {
        CurveLoop Ring(double z, double r)
        {
            var pts = Enumerable.Range(0, 8).Select(i =>
                new XYZ(x + Math.Cos(i * Math.PI / 4) * r * scale, y + Math.Sin(i * Math.PI / 4) * r * scale, z * scale + rise)).ToArray();
            return CurveLoop.Create(pts.Select((pt, i) => (Curve)Line.CreateBound(pt, pts[(i + 1) % pts.Length])).ToList());
        }
        return GeometryCreationUtilities.CreateLoftGeometry(new[] { Ring(5, 1.9), Ring(8, 3.8), Ring(11, 2.9), Ring(13, .5) },
            new SolidOptions(m, ElementId.InvalidElementId));
    }

    private static Solid Cuboid(double x, double y, double z, double maxX, double maxY, double maxZ, ElementId m)
    {
        XYZ[] p = { new(x, y, z), new(maxX, y, z), new(maxX, maxY, z), new(x, maxY, z) };
        var loop = CurveLoop.Create(p.Select((pt, i) => (Curve)Line.CreateBound(pt, p[(i + 1) % 4])).ToList());
        return GeometryCreationUtilities.CreateExtrusionGeometry(new[] { loop }, XYZ.BasisZ, maxZ - z,
            new SolidOptions(m, ElementId.InvalidElementId));
    }

    private static ElementId Mat(Document doc, string name, uint rgb, int transparency = 0)
    {
        var id = Material.Create(doc, "SunWind · " + name);
        var mat = (Material)doc.GetElement(id);
        mat.Color = new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        mat.Transparency = transparency;
        return id;
    }

    private static void Shape(Document doc, string name, string tag, IEnumerable<GeometryObject> geometry)
    {
        var shape = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
        shape.Name = name;
        shape.ApplicationId = Snapshot.DemoId;
        shape.ApplicationDataId = tag;
        shape.SetShape(geometry.ToList());
    }
}









