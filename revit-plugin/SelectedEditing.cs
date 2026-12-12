using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;

public sealed partial class DesktopConnection
{
    private static double ToMetres(double value) => UnitUtils.ConvertFromInternalUnits(value, UnitTypeId.Meters);

    private static Element SelectedTarget(UIDocument ui, JsonElement args, Element? edited = null)
    {
        var ids = ui.Selection.GetElementIds();
        if (ids.Count == 0 && edited != null) return edited;
        if (ids.Count != 1)
            throw new ArgumentException("Select exactly one wall, door, window, stair, run or landing in Revit.");
        var selected = ui.Document.GetElement(ids.Single());
        Element? element = selected switch
        {
            Wall wall => wall,
            FamilyInstance instance when instance.Category?.BuiltInCategory is BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows => instance,
            Floor floor when RebarHostData.IsValidHost(floor) => floor,
            FamilyInstance structural when structural.Category?.BuiltInCategory is BuiltInCategory.OST_StructuralColumns or BuiltInCategory.OST_StructuralFraming => structural,
            Rebar bar => bar,
            Stairs stairs => stairs,
            StairsRun run => run.GetStairs(),
            StairsLanding landing => landing.GetStairs(),
            _ => null
        };
        if (element == null) throw new ArgumentException("The selected object is not a supported wall, opening or stair.");
        if (args.TryGetProperty("element_id", out var expected) && expected.GetString() != element.UniqueId)
            throw new InvalidOperationException("The selection changed. Inspect the current selection before editing or exporting.");
        return element;
    }

    private static object SelectedDetails(Element element, string? editReceipt = null)
    {
        var document = element.Document;
        var type = document.GetElement(element.GetTypeId());
        object dimensions = element switch
        {
            Wall wall => new
            {
                length_m = (wall.Location as LocationCurve) is { } location ? (double?)ToMetres(location.Curve.Length) : null,
                height_m = Length(wall, BuiltInParameter.WALL_USER_HEIGHT_PARAM),
                base_offset_m = Length(wall, BuiltInParameter.WALL_BASE_OFFSET),
                thickness_m = ToMetres(wall.Width)
            },
            FamilyInstance opening when opening.Category?.BuiltInCategory is BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows => new
            {
                width_m = Length(opening, BuiltInParameter.FAMILY_WIDTH_PARAM) ?? Length(type, BuiltInParameter.FAMILY_WIDTH_PARAM),
                height_m = Length(opening, BuiltInParameter.FAMILY_HEIGHT_PARAM) ?? Length(type, BuiltInParameter.FAMILY_HEIGHT_PARAM),
                sill_m = Length(opening, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM),
                host_id = opening.Host?.UniqueId,
                thickness_m = type?.LookupParameter("Leaf Thickness") is { } leaf ? (double?)ToMetres(leaf.AsDouble())
                    : type?.LookupParameter("Glazing Thickness") is { } glazing ? ToMetres(glazing.AsDouble()) : null
            },
            Rebar bar => new { host_id = document.GetElement(bar.GetHostId())?.UniqueId,
                diameter_m = type is RebarBarType barType ? (double?)ToMetres(barType.BarModelDiameter) : null },
            Floor or FamilyInstance => ConcreteDetails(element),
            Stairs stairs => new
            {
                risers = stairs.ActualRisersNumber, tread_depth_m = ToMetres(stairs.ActualTreadDepth),
                runs = stairs.GetStairsRuns().Select(document.GetElement).Cast<StairsRun>()
                    .Select(run => new { id = run.UniqueId, width_m = ToMetres(run.ActualRunWidth) }).ToArray(),
                landings = stairs.GetStairsLandings().Select(document.GetElement).Select(e => e.UniqueId).ToArray(),
                railings = stairs.GetAssociatedRailings().Select(document.GetElement).Select(e => e.UniqueId).ToArray()
            },
            _ => throw new ArgumentException("Unsupported selection.")
        };
        return new { element_id = element.UniqueId, edit_receipt = editReceipt, category = element.Category?.Name, type_id = type?.UniqueId,
            type = type?.Name, mark = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
            comments = element.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString(), dimensions };

        double? Length(Element? source, BuiltInParameter id) =>
            source?.get_Parameter(id) is { StorageType: StorageType.Double, HasValue: true } p ? ToMetres(p.AsDouble()) : null;
    }

    private static void SetLength(Parameter? parameter, double value, string name)
    {
        if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.Double)
            throw new ArgumentException($"{name} is unavailable or constrained in this model.");
        if (Math.Abs(parameter.AsDouble() - value) > 1e-8 && !parameter.Set(value))
            throw new ArgumentException($"Revit refused {name}.");
    }

    private static void SetSelectedText(Element element, JsonElement args, string name, BuiltInParameter id)
    {
        if (!args.TryGetProperty(name, out var value)) return;
        var parameter = element.get_Parameter(id);
        var text = value.GetString() ?? throw new ArgumentException(name);
        if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String)
            throw new ArgumentException($"The selected element does not have a writable {name}.");
        if (parameter.AsString() != text && !parameter.Set(text)) throw new ArgumentException($"Revit refused {name}.");
    }

    private static object EditSelectedElement(UIDocument ui, JsonElement args, string tool)
    {
        _ = Text(args, "element_id");
        var target = SelectedTarget(ui, args);
        var originalSelection = ui.Selection.GetElementIds().ToArray();
        var doc = ui.Document;
        var stair = target as Stairs;
        var changeWidth = args.TryGetProperty("width_m", out _);
        if (tool == "edit_selected_wall" && target is not Wall ||
            tool == "edit_selected_opening" && target.Category?.BuiltInCategory is not (BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows) ||
            tool == "edit_selected_stair" && stair == null)
            throw new ArgumentException("The selected element does not match the requested edit.");
        bool Has(string field) => args.TryGetProperty(field, out _);
        if (args.EnumerateObject().All(p => p.Name is "document_id" or "request_id" or "element_id"))
            throw new ArgumentException("Provide at least one field to edit.");
        if (target.Pinned) throw new ArgumentException("The selected element is pinned.");

        using var scope = stair != null && changeWidth ? new StairsEditScope(doc, "Studio · Adjust stair run width") : null;
        scope?.Start(stair!.Id);
        using var change = new Transaction(doc, "Studio · Edit selected element");
        change.Start();
        change.SetFailureHandlingOptions(change.GetFailureHandlingOptions().SetFailuresPreprocessor(new SwitchbackFailures()).SetClearAfterRollback(true));
        SetSelectedText(target, args, "mark", BuiltInParameter.ALL_MODEL_MARK);
        SetSelectedText(target, args, "comments", BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);

        if (target is Wall wall)
        {
            if (Has("height_m"))
            {
                if (wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.AsElementId() != ElementId.InvalidElementId)
                    throw new ArgumentException("The wall top is constrained to a level. Choose an unconnected wall to set its height.");
                SetLength(wall.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM), PositiveLength(args, "height_m"), "wall height");
            }
            if (Has("base_offset_m"))
            {
                var offset = args.GetProperty("base_offset_m").GetDouble();
                if (Math.Abs(offset) > 1000 || double.IsNaN(offset)) throw new ArgumentException("Invalid wall base offset.");
                SetLength(wall.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET), Metres(offset), "base offset");
            }
            if (Has("length_m"))
            {
                if ((wall.Location as LocationCurve)?.Curve is not Line line)
                    throw new ArgumentException("Length can be edited directly on straight walls.");
                var curve = (LocationCurve)wall.Location;
                curve.Curve = Line.CreateBound(line.GetEndPoint(0), line.GetEndPoint(0) + line.Direction * PositiveLength(args, "length_m"));
            }
            if (Has("layer_index") != Has("layer_thickness_m"))
                throw new ArgumentException("Supply both the wall layer index and its new thickness.");
            if (Has("layer_index"))
            {
                var source = wall.WallType;
                using var structure = source.GetCompoundStructure() ?? throw new ArgumentException("This wall type has no compound layers.");
                var index = args.GetProperty("layer_index").GetInt32();
                if (index < 0 || index >= structure.LayerCount || structure.GetLayers()[index].Function == MaterialFunctionAssignment.Membrane)
                    throw new ArgumentException("Choose the index of a non-membrane layer.");
                var copy = (WallType)source.Duplicate("Studio wall " + Guid.NewGuid().ToString("N").Substring(0, 8));
                structure.SetLayerWidth(index, PositiveLength(args, "layer_thickness_m"));
                copy.SetCompoundStructure(structure);
                wall.ChangeTypeId(copy.Id);
            }
        }
        else if (target is FamilyInstance opening)
        {
            if (Has("sill_m"))
            {
                var sill = args.GetProperty("sill_m").GetDouble();
                if (opening.Category?.BuiltInCategory != BuiltInCategory.OST_Windows || !(sill >= 0 && sill <= 100))
                    throw new ArgumentException("Sill height applies to windows and must be 0 to 100 metres.");
                SetLength(opening.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM), Metres(sill), "sill height");
            }
            var fields = new[] { ("width_m", BuiltInParameter.FAMILY_WIDTH_PARAM), ("height_m", BuiltInParameter.FAMILY_HEIGHT_PARAM) };
            FamilySymbol? privateType = null;
            FamilySymbol PrivateType() => privateType ??= (FamilySymbol)opening.Symbol.Duplicate("Studio opening " + Guid.NewGuid().ToString("N").Substring(0, 8));
            foreach (var (field, id) in fields.Where(f => Has(f.Item1)))
            {
                var value = PositiveLength(args, field);
                var type = opening.Symbol.get_Parameter(id);
                if (type is { IsReadOnly: false, StorageType: StorageType.Double })
                    SetLength(PrivateType().get_Parameter(id), value, field);
                else
                    SetLength(opening.get_Parameter(id), value, field);
            }
            if (Has("thickness_m"))
            {
                var label = opening.Category?.BuiltInCategory == BuiltInCategory.OST_Doors ? "Leaf Thickness" : "Glazing Thickness";
                var symbol = PrivateType();
                SetLength(symbol.LookupParameter(label) ?? symbol.get_Parameter(BuiltInParameter.FAMILY_THICKNESS_PARAM),
                    PositiveLength(args, "thickness_m"), label);
            }
            if (privateType != null)
            {
                if (!privateType.IsActive) privateType.Activate();
                opening.Symbol = privateType;
            }
        }
        else if (stair != null && changeWidth)
        {
            var width = PositiveLength(args, "width_m");
            foreach (var run in stair.GetStairsRuns().Select(doc.GetElement).Cast<StairsRun>())
                run.ActualRunWidth = width;
        }

        doc.Regenerate();
        Commit(change);
        scope?.Commit(new SwitchbackFailures());
        if (!target.IsValidObject) throw new InvalidOperationException("Revit rejected the selected edit.");
        if (stair != null && changeWidth &&
            stair.GetStairsRuns().Select(doc.GetElement).Cast<StairsRun>().Any(r => Math.Abs(r.ActualRunWidth - PositiveLength(args, "width_m")) > 0.0001))
            throw new InvalidOperationException("Revit did not apply the requested width to every run.");
        // Entering stair edit mode can clear Revit's selection. Preserve the selected run when it still exists.
        var stillPresent = originalSelection.Where(id => doc.GetElement(id) != null).ToArray();
        if (!ui.Selection.GetElementIds().SequenceEqual(stillPresent))
            ui.Selection.SetElementIds(stillPresent.Length == 0 ? new[] { target.Id } : stillPresent);
        return SelectedDetails(target, Text(args, "request_id"));
    }

    private static object ExportSelectedElement(UIDocument ui, JsonElement args, Element? edited)
    {
        _ = Text(args, "element_id");
        var selected = SelectedTarget(ui, args, edited);
        var format = Text(args, "format").ToUpperInvariant();
        if (format is not ("JSON" or "PDF" or "DWG"))
            throw new ArgumentException("Choose JSON, PDF or DWG.");
        var details = SelectedDetails(selected);
        var folder = NewExportDirectory();
        var report = Path.Combine(folder, "Selection.json");
        File.WriteAllText(report, JsonSerializer.Serialize(details, new JsonSerializerOptions { WriteIndented = true }));
        if (format == "JSON") return new { element_id = selected.UniqueId, format, path = report };

        var doc = ui.Document;
        var family = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional)
            ?? throw new ArgumentException("The project has no 3D view type.");
        using var group = new TransactionGroup(doc, "Studio · Selected model export");
        group.Start();
        View3D view;
        using (var setup = new Transaction(doc, "Create isolated 3D export view"))
        {
            setup.Start();
            view = View3D.CreateIsometric(doc, family.Id);
            var ids = new HashSet<ElementId> { selected.Id };
            if (selected is Stairs stair)
            {
                ids.UnionWith(stair.GetStairsRuns());
                ids.UnionWith(stair.GetStairsLandings());
                ids.UnionWith(stair.GetAssociatedRailings());
            }
            using var reinforcement = RebarHostData.GetRebarHostData(selected);
            if (reinforcement != null && reinforcement.IsValidHost())
            {
                view.DetailLevel = ViewDetailLevel.Fine;
                foreach (var bar in reinforcement.GetRebarsInHost())
                {
                    ids.Add(bar.Id);
                    bar.SetUnobscuredInView(view, true);
                }
            }
            view.IsolateElementsTemporary(ids.ToList());
            view.ConvertTemporaryHideIsolateToPermanent();
            Commit(setup);
        }
        var viewIds = new List<ElementId> { view.Id };
        bool success;
        if (format == "PDF")
        {
            using var options = new PDFExportOptions { Combine = true, FileName = "Selection" };
            success = doc.Export(folder, viewIds, options);
        }
        else
        {
            using var options = new DWGExportOptions();
            success = doc.Export(folder, "Selection", viewIds, options);
        }
        var file = Directory.GetFiles(folder).FirstOrDefault(f =>
            Path.GetExtension(f).Equals("." + format, StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length > 0);
        if (!success || file == null) throw new IOException("Revit did not produce the selected element export.");
        group.RollBack();
        return new { element_id = selected.UniqueId, format, path = file, report };
    }
}
