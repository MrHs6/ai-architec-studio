using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;

public sealed partial class DesktopConnection
{
    private static XYZ ReadPoint(JsonElement args, string name)
    {
        var coordinates = args.GetProperty(name);
        if (coordinates.GetArrayLength() != 3) throw new ArgumentException("Supply [x, y, z] in metres.");
        return new XYZ(Metres(coordinates[0].GetDouble()), Metres(coordinates[1].GetDouble()), Metres(coordinates[2].GetDouble()));
    }

    private static Level ReadLevel(Document doc, JsonElement args) =>
        Resolve(doc, Text(args, "level_id")) as Level ?? throw new ArgumentException("Choose a project level.");

    private static object CreateServiceSegment(Document doc, JsonElement args, string tool)
    {
        var level = ReadLevel(doc, args);
        var type = Resolve(doc, Text(args, "type_id")) as ElementType ?? throw new ArgumentException("Choose a loaded segment type.");
        var start = ReadPoint(args, "start");
        var end = ReadPoint(args, "end");
        var system = args.TryGetProperty("system_type_id", out var id) ? Resolve(doc, id.GetString()!).Id : ElementId.InvalidElementId;
        using var transaction = new Transaction(doc, "Studio · Create MEP segment");
        transaction.Start();
        var segment = tool switch
        {
            "create_duct_segment" => (MEPCurve)Duct.Create(doc, system, type.Id, level.Id, start, end),
            "create_pipe_segment" => Pipe.Create(doc, system, type.Id, level.Id, start, end),
            "create_conduit_segment" => Conduit.Create(doc, type.Id, start, end, level.Id),
            "create_cable_tray_segment" => CableTray.Create(doc, type.Id, start, end, level.Id),
            _ => throw new ArgumentException("Unsupported segment.")
        };
        doc.Regenerate();
        foreach (var (field, parameter) in new[] {
            ("diameter_m", tool == "create_pipe_segment" ? BuiltInParameter.RBS_PIPE_DIAMETER_PARAM :
                tool == "create_conduit_segment" ? BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM : BuiltInParameter.RBS_CURVE_DIAMETER_PARAM),
            ("width_m", tool == "create_cable_tray_segment" ? BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM : BuiltInParameter.RBS_CURVE_WIDTH_PARAM),
            ("height_m", tool == "create_cable_tray_segment" ? BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM : BuiltInParameter.RBS_CURVE_HEIGHT_PARAM)
        })
            if (args.TryGetProperty(field, out _))
                SetLength(segment.get_Parameter(parameter), PositiveLength(args, field), field);
        Commit(transaction);
        return new { element_id = segment.UniqueId, category = segment.Category.Name, type = type.Name, length_m = ToMetres(((LocationCurve)segment.Location).Curve.Length) };
    }

    private static object ServiceTypes(Document doc, JsonElement args)
    {
        var domain = Text(args, "domain");
        Type[] classes = domain switch
        {
            "mechanical" => new[] { typeof(DuctType), typeof(MechanicalSystemType) },
            "plumbing" => new[] { typeof(PipeType), typeof(PipingSystemType) },
            "electrical" => new[] { typeof(ConduitType), typeof(CableTrayType) },
            _ => throw new ArgumentException("Choose mechanical, plumbing or electrical.")
        };
        using var types = new FilteredElementCollector(doc);
        return types.WhereElementIsElementType().Where(e => classes.Contains(e.GetType()))
            .Cast<ElementType>().Select(e => new { id = e.UniqueId, name = e.Name, kind = e.GetType().Name }).ToArray();
    }

    private static object CreateConcreteMember(Document doc, JsonElement args, string tool)
    {
        var level = ReadLevel(doc, args);
        using var transaction = new Transaction(doc, "Studio · Concrete structure");
        transaction.Start();
        Element element;
        if (tool == "create_concrete_slab")
        {
            var material = Resolve(doc, Text(args, "material_id")) as Material ?? throw new ArgumentException("Choose a concrete material.");
            var physical = doc.GetElement(material.StructuralAssetId) as PropertySetElement;
            if (physical?.GetStructuralAsset().StructuralAssetClass != StructuralAssetClass.Concrete)
                throw new ArgumentException("The selected material needs a physical concrete asset.");
            var existing = doc.GetElement(Floor.GetDefaultFloorType(doc, false)) as FloorType ?? throw new ArgumentException("Load a floor type.");
            var type = (FloorType)existing.Duplicate("Studio structural slab " + Guid.NewGuid().ToString("N").Substring(0, 8));
            var layer = new CompoundStructureLayer(PositiveLength(args, "thickness_m"), MaterialFunctionAssignment.Structure, material.Id);
            using var structure = type.GetCompoundStructure() ?? throw new ArgumentException("The selected floor type does not have a layered structure.");
            var endCap = structure.EndCap;
            var wrapping = structure.OpeningWrapping;
            structure.SetLayers(new[] { layer });
            structure.EndCap = endCap;
            structure.OpeningWrapping = wrapping;
            structure.StructuralMaterialIndex = 0;
            type.SetCompoundStructure(structure);
            var width = PositiveLength(args, "width_m");
            var length = PositiveLength(args, "length_m");
            var p = ReadPoint(args, "start");
            var origin = new XYZ(p.X, p.Y, level.Elevation);
            var points = new[] { origin, origin + XYZ.BasisX * length, origin + XYZ.BasisX * length + XYZ.BasisY * width, origin + XYZ.BasisY * width };
            var loop = new CurveLoop();
            for (var index = 0; index < points.Length; index++) loop.Append(Line.CreateBound(points[index], points[(index + 1) % points.Length]));
            var floor = Floor.Create(doc, new[] { loop }, type.Id, level.Id, true, null, 0);
            SetLength(floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM), p.Z - level.Elevation, "slab offset");
            element = floor;
        }
        else
        {
            var isBeam = tool == "create_concrete_beam";
            var symbol = Resolve(doc, Text(args, "type_id")) as FamilySymbol ?? throw new ArgumentException("Choose a loaded concrete structural family type.");
            if (symbol.Category?.BuiltInCategory != (isBeam ? BuiltInCategory.OST_StructuralFraming : BuiltInCategory.OST_StructuralColumns))
                throw new ArgumentException("Choose a structural family type for this member.");
            if (!symbol.IsActive) symbol.Activate();
            var start = ReadPoint(args, "start");
            if (isBeam)
                element = doc.Create.NewFamilyInstance(Line.CreateBound(start, ReadPoint(args, "end")), symbol, level, StructuralType.Beam);
            else
            {
                var column = doc.Create.NewFamilyInstance(new XYZ(start.X, start.Y, level.Elevation), symbol, level, StructuralType.Column);
                var upper = Resolve(doc, Text(args, "top_level_id")) as Level ?? throw new ArgumentException("Choose an upper level.");
                if (upper.Elevation <= start.Z) throw new ArgumentException("The upper level must be above the column base.");
                var top = column.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM);
                if (top == null || top.IsReadOnly || (!top.AsElementId().Equals(upper.Id) && !top.Set(upper.Id)))
                    throw new ArgumentException("The column's top level is constrained.");
                SetLength(column.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM), start.Z - level.Elevation, "column base offset");
                element = column;
            }
        }
        doc.Regenerate();
        if (!RebarHostData.IsValidHost(element))
            throw new ArgumentException("The selected type did not create a valid concrete reinforcement host.");
        Commit(transaction);
        return new { element_id = element.UniqueId, category = element.Category.Name, reinforcement_host = true };
    }

    private static IEnumerable<Solid> HostSolids(GeometryElement geometry)
    {
        foreach (var item in geometry)
            if (item is Solid solid && solid.Volume > 0) yield return solid;
            else if (item is GeometryInstance instance)
                foreach (var nested in HostSolids(instance.GetInstanceGeometry())) yield return nested;
    }

    private static object CreateRebarBarType(Document doc, JsonElement args)
    {
        var diameter = PositiveLength(args, "diameter_m");
        using var transaction = new Transaction(doc, "Studio · Create reinforcement bar type");
        transaction.Start();
        var type = (RebarBarType)doc.GetElement(RebarBarType.CreateDefaultRebarBarType(doc));
        type.Name = Text(args, "name");
        type.BarNominalDiameter = diameter;
        type.BarModelDiameter = diameter;
        Commit(transaction);
        return new { type_id = type.UniqueId, name = type.Name, diameter_m = ToMetres(type.BarModelDiameter) };
    }

    private static object AddSelectedRebar(UIDocument ui, JsonElement args)
    {
        var ids = ui.Selection.GetElementIds();
        var doc = ui.Document;
        if (ids.Count != 1 || doc.GetElement(ids.Single()) is not Element host || host.UniqueId != Text(args, "element_id"))
            throw new ArgumentException("Select the concrete host currently being reinforced.");
        if (!RebarHostData.IsValidHost(host)) throw new ArgumentException("The selected object is not a valid rebar host.");
        var barType = Resolve(doc, Text(args, "bar_type_id")) as RebarBarType ?? throw new ArgumentException("Choose a loaded rebar bar type.");
        var axis = Line.CreateBound(ReadPoint(args, "start"), ReadPoint(args, "end"));
        using var options = new SolidCurveIntersectionOptions();
        using var geometryOptions = new Options { DetailLevel = ViewDetailLevel.Fine };
        bool ContainsLine(Solid solid)
        {
            using var intersection = solid.IntersectWithCurve(axis, options);
            return intersection.SegmentCount == 1 && Math.Abs(intersection.GetCurveSegment(0).Length - axis.Length) < 0.0001;
        }
        if (!HostSolids(host.get_Geometry(geometryOptions)).Any(ContainsLine))
            throw new ArgumentException("The straight bar centerline must lie inside one solid of the selected host.");
        var direction = axis.Direction;
        var normal = direction.CrossProduct(Math.Abs(direction.Z) > 0.95 ? XYZ.BasisX : XYZ.BasisZ).Normalize();
        using var transaction = new Transaction(doc, "Studio · Host straight rebar");
        transaction.Start();
#if NET10_0_OR_GREATER
        using var ends = new BarTerminationsData(doc);
        var rebar = Rebar.CreateFromCurves(doc, RebarStyle.Standard, barType, host, normal, new List<Curve> { axis }, ends, true, true)
#else
        var rebar = Rebar.CreateFromCurves(doc, RebarStyle.Standard, barType, null, null, host, normal, new List<Curve> { axis },
            RebarHookOrientation.Left, RebarHookOrientation.Left, true, true)
#endif
            ?? throw new InvalidOperationException("Revit did not create a straight bar.");
        if (rebar.GetHostId() != host.Id) throw new InvalidOperationException("Revit did not associate the bar with its intended host.");
        Commit(transaction);
        return new { element_id = rebar.UniqueId, host_id = host.UniqueId, diameter_m = ToMetres(barType.BarModelDiameter), length_m = ToMetres(axis.Length) };
    }

    private static object InspectReinforcement(UIDocument ui)
    {
        var selection = ui.Selection.GetElementIds();
        if (selection.Count != 1) throw new ArgumentException("Select one structural member.");
        var host = ui.Document.GetElement(selection.Single());
        using var hostData = RebarHostData.GetRebarHostData(host)
            ?? throw new ArgumentException("The selected member does not expose host reinforcement.");
        var bars = hostData.GetRebarsInHost().Select(r => new { id = r.UniqueId, type = ui.Document.GetElement(r.GetTypeId())?.Name }).ToArray();
        return new { element_id = host.UniqueId, category = host.Category?.Name, valid_host = hostData.IsValidHost(), bars };
    }
    private static object ConcreteDetails(Element host)
    {
        using var data = RebarHostData.GetRebarHostData(host);
        var volume = host.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED);
        return new { volume_m3 = volume is { HasValue: true, StorageType: StorageType.Double }
                ? (double?)UnitUtils.ConvertFromInternalUnits(volume.AsDouble(), UnitTypeId.CubicMeters) : null,
            valid_host = data?.IsValidHost() ?? false,
            bars = data?.GetRebarsInHost().Select(r => r.UniqueId).ToArray() ?? Array.Empty<string>() };
    }
}