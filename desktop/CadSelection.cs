using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Studio;

internal static class CadSelection
{
    internal static string Field(JsonNode args, string name) =>
        (string?)args[name] ?? throw new ArgumentException("Supply " + name + ".");
    internal static double Number(JsonNode args, string name)
    {
        if (args[name] is not JsonValue json || !json.TryGetValue<double>(out var value) || !double.IsFinite(value))
            throw new ArgumentException("Supply a finite " + name + ".");
        return value;
    }
    internal static double Positive(JsonNode args, string name)
    {
        double value = Number(args, name);
        if (value <= 0) throw new ArgumentException("Supply a positive " + name + ".");
        return value;
    }
    internal static int Count(JsonNode args, string name, int min, int max)
    {
        double value = Number(args, name);
        if (value != Math.Truncate(value) || value < min || value > max)
            throw new ArgumentException($"{name} must be a whole number between {min} and {max}.");
        return (int)value;
    }
    internal static JsonNode Result(object result) => Wire.Text(Wire.Node(result).ToJsonString());

    internal static DispatchWrapper[] DispatchArray(IEnumerable<object> entities) => entities.Select(entity => new DispatchWrapper(entity)).ToArray();

    internal static object[] LiveSelection(dynamic doc)
    {
        dynamic selection = doc.PickfirstSelectionSet;
        int count = selection.Count;
        if (count > 500) throw new ArgumentException("Select at most 500 objects for this operation.");
        var entities = new object[count];
        for (int i = 0; i < count; i++) entities[i] = selection.Item(i);
        return entities;
    }

    internal static object SelectedOne(dynamic doc, JsonNode args)
    {
        object[] selection = LiveSelection(doc);
        if (selection.Length != 1) throw new ArgumentException("Select exactly one object in AutoCAD.");
        dynamic entity = selection[0];
        if (!string.Equals(Field(args, "handle"), (string)entity.Handle, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The selected object changed. Inspect the active selection again.");
        return entity;
    }

    internal static object Describe(dynamic entity)
    {
        string kind = entity.ObjectName;
        object? min = null, max = null;
        try { entity.GetBoundingBox(out min, out max); } catch (COMException) { }
        object properties = kind switch
        {
            "AcDbLine" => new { start = (object)entity.StartPoint, end = (object)entity.EndPoint, length = (double)entity.Length },
            "AcDbCircle" => new { center = (object)entity.Center, radius = (double)entity.Radius, area = (double)entity.Area },
            "AcDbArc" => new { center = (object)entity.Center, radius = (double)entity.Radius, start_angle = (double)entity.StartAngle, end_angle = (double)entity.EndAngle },
            "AcDbPolyline" => new { coordinates = (object)entity.Coordinates, closed = (bool)entity.Closed, length = (double)entity.Length, area = (bool)entity.Closed ? (double?)entity.Area : null },
            "AcDbText" or "AcDbMText" => new { text = (string)entity.TextString, height = (double)entity.Height, rotation = (double)entity.Rotation },
            "AcDbBlockReference" => new { block = (string)entity.EffectiveName, insertion = (object)entity.InsertionPoint, rotation = (double)entity.Rotation,
                scale = new[] { (double)entity.XScaleFactor, (double)entity.YScaleFactor, (double)entity.ZScaleFactor }, attributes = BlockAttributes(entity) },
            "AcDbTable" => new { rows = (int)entity.Rows, columns = (int)entity.Columns },
            "AcDb3dSolid" => new { volume = (double)entity.Volume, centroid = (object)entity.Centroid },
            _ => new { }
        };
        return new { handle = (string)entity.Handle, kind, layer = (string)entity.Layer, color = (int)entity.Color,
            linetype = (string)entity.Linetype, min, max, properties };
    }

    private static Array EditableAttributes(dynamic entity) => (bool)entity.HasAttributes
        ? (Array)entity.GetAttributes() : Array.Empty<object>();

    private static object[] BlockAttributes(dynamic entity) => ((Array)EditableAttributes(entity)).Cast<object>()
        .Select(attribute => {
            dynamic item = attribute;
            return (object)new { tag = (string)item.TagString, text = (string)item.TextString };
        }).ToArray();

    internal static JsonNode Inspect(dynamic doc)
    {
        object[] objects = LiveSelection(doc);
        return Result(new { count = objects.Length, entities = objects.Select(e => Describe((dynamic)e)).ToArray() });
    }

    internal static JsonNode Edit(dynamic doc, string tool, JsonNode args)
    {
        dynamic entity = SelectedOne(doc, args);
        string kind = entity.ObjectName;
        void Require(params string[] kinds) { if (!kinds.Contains(kind)) throw new ArgumentException("The selected object has an incompatible type."); }
        doc.StartUndoMark();
        try
        {
            switch (tool)
            {
                case "set_selected_line_length":
                    Require("AcDbLine");
                    var start = (double[])entity.StartPoint;
                    var end = (double[])entity.EndPoint;
                    double target = Positive(args, "length"), length = entity.Length;
                    if (length <= 0) throw new ArgumentException("The selected line has no direction.");
                    entity.EndPoint = start.Select((v, i) => v + (end[i] - v) * target / length).ToArray();
                    break;
                case "set_selected_circle_radius":
                    Require("AcDbCircle", "AcDbArc");
                    entity.Radius = Positive(args, "radius");
                    break;
                case "set_selected_polyline_width":
                    Require("AcDbPolyline");
                    var width = Number(args, "width");
                    if (width < 0) throw new ArgumentException("Width cannot be negative.");
                    entity.ConstantWidth = width;
                    break;
                case "set_selected_polyline_closed":
                    Require("AcDbPolyline");
                    if ((bool)args["closed"]! && ((double[])entity.Coordinates).Length < 6)
                        throw new ArgumentException("A closed outline requires at least three vertices.");
                    entity.Closed = (bool)args["closed"]!;
                    break;
                case "replace_selected_text":
                    Require("AcDbText", "AcDbMText");
                    entity.TextString = Field(args, "text");
                    break;
                case "set_selected_text_height":
                    Require("AcDbText", "AcDbMText");
                    entity.Height = Positive(args, "height");
                    break;
                case "set_selected_dimension_override":
                    if (!kind.StartsWith("AcDb") || !kind.EndsWith("Dimension"))
                        throw new ArgumentException("Select a dimension.");
                    entity.TextOverride = Field(args, "text");
                    break;
                case "set_selected_block_attribute":
                    Require("AcDbBlockReference");
                    string tag = Field(args, "tag");
                    var attributes = ((Array)EditableAttributes(entity)).Cast<object>().Where(a =>
                        string.Equals((string)((dynamic)a).TagString, tag, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (attributes.Length != 1) throw new ArgumentException("Choose one editable attribute tag from the selected block.");
                    dynamic attribute = attributes[0];
                    attribute.TextString = Field(args, "text");
                    attribute.Update();
                    break;
                case "set_selected_layer":
                    entity.Layer = (string)doc.Layers.Item(Field(args, "layer")).Name;
                    break;
                case "set_selected_color":
                    var color = Number(args, "color");
                    if (color != Math.Truncate(color) || color < 0 || color > 256) throw new ArgumentException("Use an AutoCAD color index from 0 to 256.");
                    entity.Color = (int)color;
                    break;
                case "set_selected_linetype":
                    var linetype = Field(args, "linetype");
                    if (!linetype.Equals("ByLayer", StringComparison.OrdinalIgnoreCase) && !linetype.Equals("ByBlock", StringComparison.OrdinalIgnoreCase))
                        linetype = (string)doc.Linetypes.Item(linetype).Name;
                    entity.Linetype = linetype;
                    break;
                case "move_selected":
                    entity.Move(WindowsAutomation.Point(args["start"]), WindowsAutomation.Point(args["end"]));
                    break;
                case "rotate_selected":
                    entity.Rotate(WindowsAutomation.Point(args["base"]), Number(args, "angle_degrees") * Math.PI / 180);
                    break;
                case "scale_selected":
                    entity.ScaleEntity(WindowsAutomation.Point(args["base"]), Positive(args, "factor"));
                    break;
                case "copy_selected":
                    var from = WindowsAutomation.Point(args["start"]);
                    var to = WindowsAutomation.Point(args["end"]);
                    dynamic copy = entity.Copy();
                    try { copy.Move(from, to); }
                    catch { copy.Delete(); throw; }
                    return Result(Describe(copy));
                case "mirror_selected":
                    return Result(Describe(entity.Mirror(WindowsAutomation.Point(args["start"]), WindowsAutomation.Point(args["end"]))));
                case "offset_selected":
                    Require("AcDbLine", "AcDbPolyline", "AcDbCircle", "AcDbArc", "AcDbEllipse");
                    var distance = Number(args, "distance");
                    if (Math.Abs(distance) < 1e-8) throw new ArgumentException("Offset distance must be nonzero.");
                    return CadSelection.Result(((Array)entity.Offset(distance)).Cast<object>().Select(e => Describe((dynamic)e)).ToArray());
                case "array_selected_rectangular":
                    int rows = Count(args, "rows", 1, 25), cols = Count(args, "columns", 1, 25);
                    if (rows * cols is < 2 or > 200) throw new ArgumentException("Use between 2 and 200 total items.");
                    var array = (Array)entity.ArrayRectangular(rows, cols, 1, Number(args, "row_spacing"), Number(args, "column_spacing"), 1d);
                    return CadSelection.Result(array.Cast<object>().Select(e => Describe((dynamic)e)).ToArray());
                case "set_selected_polyline_vertex":
                    Require("AcDbPolyline");
                    var normal = (double[])entity.Normal;
                    if (Math.Abs(normal[0]) > 1e-8 || Math.Abs(normal[1]) > 1e-8 || normal[2] < 0.999999)
                        throw new ArgumentException("Choose a polyline in the WCS XY plane.");
                    var coordinates = (double[])entity.Coordinates;
                    var index = Count(args, "vertex", 0, coordinates.Length / 2 - 1);
                    coordinates[index * 2] = Number(args, "x");
                    coordinates[index * 2 + 1] = Number(args, "y");
                    entity.Coordinates = coordinates;
                    break;
                case "set_selected_table_cell":
                    Require("AcDbTable");
                    int row = Count(args, "row", 0, (int)entity.Rows - 1), col = Count(args, "column", 0, (int)entity.Columns - 1);
                    entity.SetText(row, col, Field(args, "text"));
                    break;
                case "hatch_selected_boundary":
                    Require("AcDbCircle", "AcDbEllipse", "AcDbPolyline");
                    if (kind == "AcDbPolyline" && !(bool)entity.Closed) throw new ArgumentException("Close the boundary first.");
                    var pattern = Field(args, "pattern");
                    var patternScale = Positive(args, "scale");
                    dynamic hatch = doc.ModelSpace.AddHatch(0, pattern, true, 0);
                    var boundary = new object[] { (object)entity };
                    try
                    {
                        hatch.AppendOuterLoop(DispatchArray(boundary));
                        if (!pattern.Equals("SOLID", StringComparison.OrdinalIgnoreCase)) hatch.PatternScale = patternScale;
                        hatch.Evaluate();
                        return Result(Describe(hatch));
                    }
                    catch { hatch.Delete(); throw; }
                default:
                    throw new ArgumentException("Unknown selected-object edit.");
            }
            entity.Update();
            return Result(Describe(entity));
        }
        finally { doc.EndUndoMark(); }
    }

    internal static JsonNode Export(dynamic doc, JsonNode args, bool selected)
    {
        object[] entities;
        if (selected)
        {
            entities = LiveSelection(doc);
            var expected = args["handles"]?.AsArray().Select(value => (string)value!).ToHashSet(StringComparer.OrdinalIgnoreCase)
                ?? throw new ArgumentException("Inspect the selected handles first.");
            if (!expected.SetEquals(entities.Select(e => (string)((dynamic)e).Handle)))
                throw new ArgumentException("Selection changed before export.");
        }
        else
        {
            var name = Field(args, "group");
            if (!name.StartsWith("AT_", StringComparison.Ordinal)) throw new ArgumentException("Choose the group returned by Studio.");
            dynamic group = doc.Groups.Item(name);
            int count = group.Count;
            entities = Enumerable.Range(0, count).Select(i => (object)group.Item(i)).ToArray();
        }
        return WriteExport(doc, args, entities);
    }

    internal static JsonNode ExportModelObjects(dynamic doc, JsonNode args)
    {
        var handles = args["handles"]?.AsArray() ?? throw new ArgumentException("Supply inspected model-space handles.");
        if (handles.Count is < 1 or > 500) throw new ArgumentException("Supply 1–500 model-space handles.");
        var entities = new List<object>(handles.Count);
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long model = Convert.ToInt64(doc.ModelSpace.ObjectID);
        foreach (var value in handles)
        {
            string handle = (string?)value ?? "";
            if (handle.Length is < 1 or > 16 || !handle.All(Uri.IsHexDigit) || !distinct.Add(handle))
                throw new ArgumentException("Supply distinct hexadecimal entity handles.");
            dynamic entity = doc.HandleToObject(handle);
            if (Convert.ToInt64(entity.OwnerID) != model || !string.Equals(handle, (string)entity.Handle, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Every handle must identify an entity in the active drawing's model space.");
            entities.Add(entity);
        }
        return WriteExport(doc, args, entities.ToArray());
    }

    internal static JsonNode ExportPlan(dynamic doc,JsonNode args)
    {
        if(Convert.ToInt32(doc.GetVariable("CMDACTIVE"))!=0)
            throw new InvalidOperationException("Finish the current AutoCAD command before transferring the plan.");
        var scope=Field(args,"scope");
        if(scope is not ("selected" or "model"))throw new ArgumentException("Choose selected or model scope.");
        var layers=args["layers"]?.AsArray().Select(v=>(string)v!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long model=Convert.ToInt64(doc.ModelSpace.ObjectID);
        var curves=new List<object>();
        var source=scope=="selected"?(System.Collections.IEnumerable)LiveSelection(doc):(System.Collections.IEnumerable)doc.ModelSpace;
        foreach(dynamic obj in source)
        {
            string kind=obj.ObjectName;
            if(kind is not ("AcDbLine" or "AcDbPolyline" or "AcDb2dPolyline" or "AcDb3dPolyline" or "AcDbArc" or "AcDbCircle" or "AcDbSpline" or "AcDbEllipse"))continue;
            if(Convert.ToInt64(obj.OwnerID)!=model || layers is { Count: >0 } && !layers.Contains((string)obj.Layer))continue;
            curves.Add(obj);
            if(curves.Count>10000)throw new ArgumentException("Choose fewer layers or select up to 10,000 model-space curves.");
        }
        if(curves.Count==0)throw new ArgumentException("No supported model-space curves matched the selected scope.");
        var units=Convert.ToInt32(doc.GetVariable("INSUNITS")) switch
        {
            1=>"Inches",2=>"Feet",4=>"Millimeters",5=>"Centimeters",6=>"Meters",_=>null
        };
        var chosen=(string?)args["source_unit"];
        if(chosen is not null && chosen is not ("Millimeters" or "Centimeters" or "Meters" or "Inches" or "Feet"))
            throw new ArgumentException("Supply supported source drawing units.");
        units=chosen??units??throw new ArgumentException("The drawing units are unspecified or unsupported. Provide source_unit.");
        JsonNode result=WriteExport(doc,Wire.Node(new {format="DWG"}),curves.ToArray());
        var file=JsonNode.Parse(Wire.Describe(result))!;
        return Result(new {path=(string)file["path"]!,entity_count=curves.Count,source_unit=units});
    }

    private static JsonNode WriteExport(dynamic doc, JsonNode args, object[] entities)
    {
        var format = Field(args, "format").ToUpperInvariant();
        if (format is not ("DWG" or "DXF" or "PDF")) throw new ArgumentException("Choose DWG, DXF or PDF.");
        if (entities.Length == 0) throw new ArgumentException("No drawing entities to export.");
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "AI Archi-Tec", "Exports", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var basename = Path.Combine(folder, "Objects");
        var path = basename + "." + format.ToLowerInvariant();
        dynamic set = doc.SelectionSets.Add("ARCHITEC_" + Guid.NewGuid().ToString("N"));
        try
        {
            set.AddItems(DispatchArray(entities));
            if (format == "DXF") doc.Export(basename, "DXF", set);
            else doc.WBlock(basename + ".dwg", set);
        }
        finally { set.Delete(); }
        if (format == "PDF") PlotIsolated(doc, basename + ".dwg", path);
        var file = new FileInfo(path);
        if (!file.Exists || file.Length == 0) throw new IOException("AutoCAD did not produce the requested file.");
        return Result(new { format, path, bytes = file.Length, entity_count = entities.Length });
    }

    private static void PlotIsolated(dynamic source, string drawing, string pdf)
    {
        dynamic app = source.Application;
        dynamic snapshot = app.Documents.Open(drawing, false);
        object background = snapshot.GetVariable("BACKGROUNDPLOT");
        try
        {
            snapshot.Activate();
            snapshot.SetVariable("TILEMODE", (short)1);
            snapshot.SetVariable("BACKGROUNDPLOT", (short)0);
            dynamic plot = snapshot.ActiveLayout;
            plot.ConfigName = "DWG To PDF.pc3";
            plot.RefreshPlotDeviceInfo();
            plot.PlotType = 1; // acExtents
            plot.UseStandardScale = true;
            plot.StandardScale = 0; // acScaleToFit
            plot.CenterPlot = true;
            snapshot.Regen(1);
            snapshot.Plot.QuietErrorMode = true;
            if (!(bool)snapshot.Plot.PlotToFile(pdf, "DWG To PDF.pc3")) throw new IOException("PDF plot failed.");
        }
        finally
        {
            try { snapshot.SetVariable("BACKGROUNDPLOT", background); }
            finally { snapshot.Close(false); source.Activate(); }
        }
        CadPdfMetadata.Repair(pdf);
        File.Delete(drawing);
    }
}
