using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;

public sealed partial class DesktopConnection
{
    private static double Metres(double value) => UnitUtils.ConvertToInternalUnits(value, UnitTypeId.Meters);

    private static string NewExportDirectory()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "AI Archi-Tec", "Exports", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Commit(Transaction transaction)
    {
        if (transaction.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit did not commit the edit.");
    }

    private static string Text(JsonElement args, string name) =>
        args.GetProperty(name).GetString()?.Trim() ?? throw new ArgumentException(name);

    private static double PositiveLength(JsonElement args, string name)
    {
        var value = args.GetProperty(name).GetDouble();
        if (value is < 0.01 or > 1000 || double.IsNaN(value))
            throw new ArgumentException($"{name} must be between 0.01 and 1000 metres.");
        return Metres(value);
    }

    private static object CreateParametricFamily(UIApplication app, JsonElement args)
    {
        var name = Text(args, "name");
        if (name.Length is 0 or > 80 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith("."))
            throw new ArgumentException("Choose a valid RFA file name without the extension.");
        var width = PositiveLength(args, "width_m");
        var depth = PositiveLength(args, "depth_m");
        var height = PositiveLength(args, "height_m");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Autodesk", "RVT " + app.Application.VersionNumber, "Family Templates", "English");
        var category = args.TryGetProperty("category", out var choice) ? choice.GetString() : "Generic Model";
        if (category is not ("Generic Model" or "Furniture" or "Casework")) throw new ArgumentException("Choose Generic Model, Furniture or Casework.");
        var template = Path.Combine(root, "Metric " + category + ".rft");
        if (!File.Exists(template))
            throw new FileNotFoundException("Install the requested English metric family template in Revit.", template);

        var family = app.Application.NewFamilyDocument(template)
            ?? throw new InvalidOperationException("Revit could not open the family template.");
        var stage = "initialize family";
        try
        {
            using var transaction = new Transaction(family, "Studio · Parametric family");
            transaction.Start();
            var manager = family.FamilyManager;
            manager.NewType("Standard");
            FamilyParameter DimensionParameter(string name)
            {
                var existing = manager.GetParameters().SingleOrDefault(p => p.Definition.Name == name);
                return manager.AddParameter(existing == null ? name : "Studio " + name,
                    GroupTypeId.Geometry, SpecTypeId.Length, false);
            }
            var heightParam = DimensionParameter("Height");
            stage = "locate reference level";
            var view = new FilteredElementCollector(family).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .First(v => !v.IsTemplate && v.GenLevel != null);
            var z = view.GenLevel.Elevation;
            var plane = SketchPlane.Create(family, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, z)));
            var pts = new[] { new XYZ(0,0,z), new XYZ(width,0,z), new XYZ(width,depth,z), new XYZ(0,depth,z) };
            var profile = new CurveArray();
            for (var i = 0; i < pts.Length; i++)
                profile.Append(Line.CreateBound(pts[i], pts[(i + 1) % pts.Length]));
            var shapes = new CurveArrArray();
            shapes.Append(profile);
            stage = "create extrusion";
            var form = family.FamilyCreate.NewExtrusion(true, shapes, plane, height);
            stage = "associate extrusion Height";
            manager.AssociateElementParameterToFamilyParameter(form.get_Parameter(BuiltInParameter.EXTRUSION_END_PARAM), heightParam);
            manager.Set(heightParam, height);
            family.Regenerate();

            FamilyParameter Constrain(string label, XYZ axis, XYZ cross, double distance)
            {
                ReferencePlane MakePlane(double offset)
                {
                    var origin = axis * offset + XYZ.BasisZ * z;
                    return family.FamilyCreate.NewReferencePlane(origin - cross * 5, origin + cross * 5, XYZ.BasisZ, view);
                }
                stage = "create reference planes for " + label;
            var start = MakePlane(0);
                var end = MakePlane(distance);
                start.Pinned = true;
                family.Regenerate();
                stage = "read regenerated solid faces for " + label;
                var solid = form.get_Geometry(new Options { ComputeReferences = true }).OfType<Solid>()
                    .Single(x => x.Volume > 0);
                var faces = solid.Faces.Cast<Face>().OfType<PlanarFace>().ToArray();
                var first = faces.Single(f => f.FaceNormal.IsAlmostEqualTo(-axis));
                var last = faces.Single(f => f.FaceNormal.IsAlmostEqualTo(axis));
                stage = "align profile to " + label;
                family.FamilyCreate.NewAlignment(view, start.GetReference(), first.Reference);
                family.FamilyCreate.NewAlignment(view, end.GetReference(), last.Reference);
                stage = "dimension " + label;
                var references = new ReferenceArray();
                references.Append(start.GetReference());
                references.Append(end.GetReference());
                var position = -cross * 2 + XYZ.BasisZ * z;
                var dimension = family.FamilyCreate.NewLinearDimension(view, Line.CreateBound(position, position + axis * distance), references);
                var parameter = DimensionParameter(label);
                dimension.FamilyLabel = parameter;
                manager.Set(parameter, distance);
                return parameter;
            }

            var widthParam = Constrain("Width", XYZ.BasisX, XYZ.BasisY, width);
            var depthParam = Constrain("Depth", XYZ.BasisY, XYZ.BasisX, depth);
            stage = "flex Large family type";
            manager.NewType("Large");
            manager.Set(widthParam, width * 1.25);
            manager.Set(depthParam, depth * 1.25);
            manager.Set(heightParam, height * 1.25);
            family.Regenerate();
            VerifyDimensions(1.25);
            manager.CurrentType = manager.Types.Cast<FamilyType>().Single(t => t.Name == "Standard");
            family.Regenerate();
            VerifyDimensions(1);

            void VerifyDimensions(double factor)
            {
                var bounds = form.get_BoundingBox(null);
                var actual = bounds.Max - bounds.Min;
                bool Matches(double measured, double target) => Math.Abs(measured - target * factor) < 0.0001;
                if (!Matches(actual.X, width) || !Matches(actual.Y, depth) || !Matches(actual.Z, height))
                    throw new InvalidOperationException("The generated family did not resize with its dimension parameters.");
            }
            Commit(transaction);
            var path = Path.Combine(NewExportDirectory(), name + ".rfa");
            stage = "save RFA";
            using var options = new SaveAsOptions { OverwriteExistingFile = false };
            family.SaveAs(path, options);
            return new { path, category = family.OwnerFamily.FamilyCategory.Name, types = new[] { "Standard", "Large" }, parameters = new[] { widthParam.Definition.Name, depthParam.Definition.Name, heightParam.Definition.Name } };
        }
        catch (Exception ex) { throw new InvalidOperationException($"Family workflow failed at {stage}. {ex.Message}", ex); }
        finally { family.Close(false); }
    }

    private static object CreateWallSectionSheet(Document doc, JsonElement args)
    {
        var wall = Resolve(doc, Text(args, "wall_id")) as Wall ?? throw new ArgumentException("Choose a wall.");
        var axis = (wall.Location as LocationCurve)?.Curve as Line
            ?? throw new ArgumentException("Choose a straight wall.");
        var sectionType = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .FirstOrDefault(t => t.ViewFamily == ViewFamily.Section)
            ?? throw new InvalidOperationException("The project has no Section view type.");
        var titleBlock = Resolve(doc, Text(args, "title_block_type_id")) as FamilySymbol;
        if (titleBlock?.Category?.BuiltInCategory != BuiltInCategory.OST_TitleBlocks)
            throw new ArgumentException("Choose a loaded title block type.");
        var scale = args.GetProperty("scale").GetInt32();
        if (scale is < 1 or > 1000) throw new ArgumentException("Choose a scale from 1 to 1000.");
        var bbox = wall.get_BoundingBox(null) ?? throw new ArgumentException("The wall has no model bounds.");
        var direction = new XYZ(axis.Direction.X, axis.Direction.Y, 0).Normalize();
        var up = XYZ.BasisZ;
        var right = up.CrossProduct(direction);
        var middle = axis.Evaluate(0.5, true);
        var transform = Transform.Identity;
        transform.Origin = new XYZ(middle.X, middle.Y, (bbox.Min.Z + bbox.Max.Z) / 2);
        transform.BasisX = right;
        transform.BasisY = up;
        transform.BasisZ = direction;
        var halfWidth = wall.Width / 2 + Metres(0.8);
        var halfHeight = (bbox.Max.Z - bbox.Min.Z) / 2 + Metres(0.4);
        var box = new BoundingBoxXYZ {
            Transform = transform,
            Min = new XYZ(-halfWidth, -halfHeight, 0),
            Max = new XYZ(halfWidth, halfHeight, Math.Min(axis.Length / 2, Metres(2)))
        };

        using var group = new TransactionGroup(doc, "Studio · Wall section and sheet");
        group.Start();
        ViewSection section;
        ViewSheet sheet;
        using (var transaction = new Transaction(doc, "Create section, sheet and viewport"))
        {
            transaction.Start();
            section = ViewSection.CreateSection(doc, sectionType.Id, box);
            section.Scale = scale;
            section.DetailLevel = ViewDetailLevel.Fine;
            sheet = ViewSheet.Create(doc, titleBlock.Id);
            sheet.Name = Text(args, "sheet_name");
            sheet.SheetNumber = Text(args, "sheet_number");
            var outline = sheet.Outline;
            var center = new XYZ((outline.Min.U + outline.Max.U) / 2, (outline.Min.V + outline.Max.V) / 2, 0);
            var viewPort = Viewport.Create(doc, sheet.Id, section.Id, center);
            doc.Regenerate();
            var extent = viewPort.GetBoxOutline();
            if (extent.MinimumPoint.X < outline.Min.U || extent.MinimumPoint.Y < outline.Min.V ||
                extent.MaximumPoint.X > outline.Max.U || extent.MaximumPoint.Y > outline.Max.V)
                throw new ArgumentException("The section does not fit the sheet at this scale. Choose a smaller drawing scale.");
            Commit(transaction);
        }

        var folder = NewExportDirectory();
        using var options = new PDFExportOptions { Combine = true, FileName = "Wall section" };
        var pdf = Path.Combine(folder, "Wall section.pdf");
        if (!doc.Export(folder, new List<ElementId> { sheet.Id }, options) || !File.Exists(pdf) || new FileInfo(pdf).Length == 0)
            throw new IOException("Revit did not export the wall section sheet.");
        if (group.Assimilate() != TransactionStatus.Committed)
            throw new InvalidOperationException("The sheet did not commit.");
        return new { section_id = section.UniqueId, sheet_id = sheet.UniqueId, sheet_number = sheet.SheetNumber, pdf };
    }

    private static object PlaceHostedOpening(Document doc, JsonElement args)
    {
        var wall = Resolve(doc, Text(args, "wall_id")) as Wall ?? throw new ArgumentException("Choose a wall.");
        var symbol = Resolve(doc, Text(args, "type_id")) as FamilySymbol ?? throw new ArgumentException("Choose a loaded family type.");
        if (symbol.Category?.BuiltInCategory is not (BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows))
            throw new ArgumentException("Choose a door or window type.");
        var level = doc.GetElement(wall.LevelId) as Level ?? throw new ArgumentException("The host wall needs a base level.");
        var fraction = args.GetProperty("along_wall").GetDouble();
        if (!(fraction > 0 && fraction < 1)) throw new ArgumentException("Use a wall position between 0 and 1.");
        var sill = args.GetProperty("sill_m").GetDouble();
        if (!(sill >= 0 && sill <= 100)) throw new ArgumentException("Invalid sill height.");
        var axis = (wall.Location as LocationCurve)?.Curve ?? throw new ArgumentException("The wall needs a location curve.");
        var point = axis.Evaluate(fraction, true);
        using var transaction = new Transaction(doc, "Studio · Place door or window");
        transaction.Start();
        if (!symbol.IsActive) symbol.Activate();
        var instance = doc.Create.NewFamilyInstance(new XYZ(point.X, point.Y, level.Elevation + Metres(sill)),
            symbol, wall, level, StructuralType.NonStructural);
        if (symbol.Category.BuiltInCategory == BuiltInCategory.OST_Windows &&
            instance.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM) is { IsReadOnly: false } sillParam)
            sillParam.Set(Metres(sill));
        Commit(transaction);
        return new { element_id = instance.UniqueId, host_id = wall.UniqueId, type = symbol.Name };
    }
    private static object ExportIfc(Document doc)
    {
        var folder = NewExportDirectory();
        var path = Path.Combine(folder, "Model.ifc");
        using var transaction = new Transaction(doc, "Studio · IFC export");
        transaction.Start();
        using var options = new IFCExportOptions();
        if (!doc.Export(folder, "Model.ifc", options) || !File.Exists(path) || new FileInfo(path).Length == 0)
            throw new IOException("Revit did not produce an IFC file.");
        transaction.RollBack();
        return new { path };
    }

    private sealed class StairFailures : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor) =>
            accessor.GetSeverity() == FailureSeverity.None ? FailureProcessingResult.Continue : FailureProcessingResult.ProceedWithRollBack;
    }

    private static object CreateStraightStair(Document doc, JsonElement args)
    {
        var lower = Resolve(doc, Text(args, "base_level_id")) as Level;
        var upper = Resolve(doc, Text(args, "top_level_id")) as Level;
        if (lower == null || upper == null || lower.Elevation >= upper.Elevation)
            throw new ArgumentException("Choose two levels in ascending order.");
        var width = PositiveLength(args, "width_m");
        var angle = args.GetProperty("direction_degrees").GetDouble() * Math.PI / 180;
        var start = new XYZ(Metres(args.GetProperty("x_m").GetDouble()), Metres(args.GetProperty("y_m").GetDouble()), lower.Elevation);
        var direction = new XYZ(Math.Cos(angle), Math.Sin(angle), 0);
        using var scope = new StairsEditScope(doc, "Studio · Straight stair");
        var id = scope.Start(lower.Id, upper.Id);
        var stairs = (Autodesk.Revit.DB.Architecture.Stairs)doc.GetElement(id);
        var risers = stairs.DesiredRisersNumber;
        using (var transaction = new Transaction(doc, "Create straight run"))
        {
            transaction.Start();
            var line = Line.CreateBound(start, start + direction * stairs.ActualTreadDepth * (risers - 1));
            var run = Autodesk.Revit.DB.Architecture.StairsRun.CreateStraightRun(doc, id, line,
                Autodesk.Revit.DB.Architecture.StairsRunJustification.Center);
            run.ActualRunWidth = width;
            doc.Regenerate();
            if (stairs.ActualRisersNumber != risers)
                throw new InvalidOperationException("The generated stair did not reach the upper level.");
            Commit(transaction);
        }
        scope.Commit(new StairFailures());
        if (!stairs.IsValidObject) throw new InvalidOperationException("Revit rejected the stairs.");
        return new { element_id = stairs.UniqueId, risers, base_level = lower.Name, top_level = upper.Name };
    }
    private static object ListProjectViews(UIDocument ui, JsonElement args)
    {
        var query = Text(args, "query");
        var open = new HashSet<ElementId>(ui.GetOpenUIViews().Select(v => v.ViewId));
        return new FilteredElementCollector(ui.Document).OfClass(typeof(View)).Cast<View>()
            .Where(v => !v.IsTemplate && v.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderBy(v => v.Name).Take(100).Select(v => new {
                id = v.UniqueId, name = v.Name, kind = v.ViewType.ToString(), open = open.Contains(v.Id),
                active = v.Id == ui.ActiveView.Id, printable = v.CanBePrinted
            }).ToArray();
    }

    private static object FocusElement(UIDocument ui, JsonElement args)
    {
        var element = Resolve(ui.Document, Text(args, "element_id"));
        ui.ShowElements(element.Id);
        ui.Selection.SetElementIds(new[] { element.Id });
        return new { element_id = element.UniqueId, view = ui.ActiveView.Name };
    }

    private static object LoadFamily(Document doc, JsonElement args)
    {
        var path = Path.GetFullPath(Text(args, "rfa"));
        if (!string.Equals(Path.GetExtension(path), ".rfa", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new FileNotFoundException("Choose an existing .rfa family file.", path);
        using var transaction = new Transaction(doc, "Studio · Load family");
        transaction.Start();
        if (!doc.LoadFamily(path, out var family))
            throw new InvalidOperationException("Revit could not load the family or it is already loaded.");
        Commit(transaction);
        return new { family_id = family.UniqueId, name = family.Name,
            types = family.GetFamilySymbolIds().Select(doc.GetElement).Select(e => new { id = e.UniqueId, name = e.Name }).ToArray() };
    }

    private static object CreateDatum(Document doc, JsonElement args, string tool)
    {
        using var transaction = new Transaction(doc, "Studio · Create datum");
        transaction.Start();
        Element datum;
        if (tool == "create_level")
            datum = Level.Create(doc, Metres(args.GetProperty("elevation_m").GetDouble()));
        else
        {
            XYZ Point(string key) => new XYZ(Metres(args.GetProperty("x" + key + "_m").GetDouble()),
                Metres(args.GetProperty("y" + key + "_m").GetDouble()), 0);
            datum = Grid.Create(doc, Line.CreateBound(Point("1"), Point("2")));
        }
        datum.Name = Text(args, "name");
        Commit(transaction);
        return new { element_id = datum.UniqueId, name = datum.Name };
    }
    private static WallType ResolveWallType(Document doc, string key) => Resolve(doc, key) switch
    {
        WallType type => type,
        Wall wall => wall.WallType,
        _ => throw new ArgumentException("Choose a basic wall or wall type.")
    };

    private static object InspectWallLayers(Document doc, WallType type)
    {
        using var structure = type.GetCompoundStructure()
            ?? throw new ArgumentException("This wall type has no compound layers.");
        return new { type_id = type.UniqueId, name = type.Name, layers = structure.GetLayers().Select((layer, index) => new {
            index, role = layer.Function.ToString(), thickness_m = UnitUtils.ConvertFromInternalUnits(layer.Width, UnitTypeId.Meters),
            material_id = doc.GetElement(layer.MaterialId)?.UniqueId, material = doc.GetElement(layer.MaterialId)?.Name
        }).ToArray() };
    }

    private static object DuplicateWallType(Document doc, JsonElement args)
    {
        var source = ResolveWallType(doc, Text(args, "wall_or_type_id"));
        var index = args.GetProperty("layer_index").GetInt32();
        var width = PositiveLength(args, "thickness_m");
        using var structure = source.GetCompoundStructure()
            ?? throw new ArgumentException("Choose a wall type with compound layers.");
        if (index < 0 || index >= structure.LayerCount || structure.GetLayers()[index].Function == MaterialFunctionAssignment.Membrane)
            throw new ArgumentException("Choose the index of a non-membrane layer.");
        using var transaction = new Transaction(doc, "Studio · Duplicate wall type and edit layer");
        transaction.Start();
        var copy = (WallType)source.Duplicate(Text(args, "new_name"));
        structure.SetLayerWidth(index, width);
        copy.SetCompoundStructure(structure);
        var key = Text(args, "apply_to_wall_id");
        if (key.Length > 0)
        {
            var wall = Resolve(doc, key) as Wall ?? throw new ArgumentException("Choose a wall for the new type.");
            if (!wall.IsValidType(copy.Id)) throw new ArgumentException("This type is not valid for the chosen wall.");
            wall.ChangeTypeId(copy.Id);
        }
        Commit(transaction);
        return InspectWallLayers(doc, copy);
    }
    private static object Inventory(Document doc, string key, string categoryName, JsonElement args)
    {
        if (!Enum.TryParse(categoryName, out BuiltInCategory category))
            throw new InvalidOperationException("This category is unavailable in this Revit edition.");
        var offset = args.GetProperty("offset").GetInt32();
        var mode = Text(args, "scope");
        if (offset < 0 || mode is not ("instances" or "types" or "active_view"))
            throw new ArgumentException("Choose instances, types or active_view and a nonnegative offset.");
        if (mode == "active_view" && !FilteredElementCollector.IsViewValidForElementIteration(doc, doc.ActiveView.Id))
            throw new ArgumentException("The current view does not support element inventory.");
        using var collector = mode == "active_view" ? new FilteredElementCollector(doc, doc.ActiveView.Id) : new FilteredElementCollector(doc);
        collector.OfCategory(category);
        if (mode == "types") collector.WhereElementIsElementType(); else collector.WhereElementIsNotElementType();
        var members = collector.ToElementIds().OrderBy(id => id.Value).Skip(offset).Take(101).ToArray();
        return new { category = key, scope = mode, next_offset = members.Length > 100 ? (int?)(offset + 100) : null,
            elements = members.Take(100).Select(doc.GetElement).Select(element => new {
                id = element.UniqueId, name = element.Name, kind = element.GetType().Name,
                type_id = doc.GetElement(element.GetTypeId())?.UniqueId,
                level = doc.GetElement(element.LevelId)?.Name,
                view_specific = element.ViewSpecific
            }).ToArray() };
    }
}