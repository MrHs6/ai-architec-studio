using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using static Studio.CadSelection;

namespace Studio;

internal static class CadProduction
{
    internal static bool Handles(string tool) =>
        tool is "inspect_cad_dynamic_block" or "set_cad_dynamic_property" or "create_cad_sheet" or "create_cad_service_plan";

    internal static void AddTools(JsonArray tools)
    {
        var str = new { type = "string" };
        var number = new { type = "number" };
        var point = new { type = "array", minItems = 3, maxItems = 3, items = number };
        var xy = new { type = "array", minItems = 2, maxItems = 2, items = number };
        void Add(string name, string description, object parameters)
        {
            var props = Wire.Node(parameters).AsObject();
            props["document_id"] = Wire.Node(str);
            tools.Add(Wire.Node(new { name, description, inputSchema = new { type = "object",
                properties = props, required = props.Select(p => p.Key).ToArray(), additionalProperties = false } }));
        }
        Add("inspect_cad_dynamic_block", "Read a dynamic block reference by exact handle from current selection or an insertion receipt. Returns native property names, writable state, values and allowed options.", new { handle = str });
        Add("set_cad_dynamic_property", "Edit one writable property of the specified dynamic block reference and verify AutoCAD accepted it. Inspect the reference first. The value is a string representation; angles are radians, distances are drawing units.", new { handle = str, property = str, value = str });
        Add("create_cad_sheet", "Create a new A3 landscape paper-space layout with a title block and locked top-plan viewport centered on a specified model point. Plot a PDF at paper size. Scale is paper millimetres per model drawing unit, e.g. 0.02 at 1:50 for a millimetre drawing.", new { layout = str, sheet_number = str, title = str, model_center = point, paper_mm_per_unit = number });
        var run = new { type = "object", properties = new {
            tag = str, service = new { type = "string", @enum = new[] { "DUCT", "PIPE", "CONDUIT", "CABLE-TRAY", "WIRE" } },
            width = number, vertices = new { type = "array", minItems = 2, maxItems = 200, items = xy } },
            required = new[] { "tag", "service", "width", "vertices" }, additionalProperties = false };
        Add("create_cad_service_plan", "Draft editable 2D mechanical and electrical routes on dedicated layers, add route tags and a native quantity schedule, and return a group for isolated PDF, DWG or DXF export. Supply routes in drawing units; wire width can be zero. This documents geometry and quantities.", new {
            runs = new { type = "array", minItems = 1, maxItems = 80, items = run }, schedule_origin = point, text_height = number });
    }

    internal static JsonNode Run(object document, string tool, JsonNode args)
    {
        dynamic doc = document;
        if (tool != "inspect_cad_dynamic_block" && Convert.ToInt32(doc.GetVariable("CMDACTIVE")) != 0)
            throw new InvalidOperationException("Finish the current AutoCAD command before applying changes.");
        return tool switch
        {
            "create_cad_sheet" => CreateSheet(doc, args),
            "create_cad_service_plan" => CreateServicePlan(doc, args),
            _ => DynamicBlock(doc, args, tool == "set_cad_dynamic_property")
        };
    }

    private static JsonNode DynamicBlock(dynamic doc, JsonNode args, bool update)
    {
        var handle = Field(args, "handle");
        if (handle.Length is < 1 or > 16 || !handle.All(Uri.IsHexDigit))
            throw new ArgumentException("Supply an inspected block reference handle.");
        dynamic block = doc.HandleToObject(handle);
        if ((string)block.ObjectName != "AcDbBlockReference" || !(bool)block.IsDynamicBlock)
            throw new ArgumentException("Choose a native dynamic block reference.");
        object[] properties = ((Array)block.GetDynamicBlockProperties()).Cast<object>().ToArray();
        if (update)
        {
            var name = Field(args, "property");
            dynamic property = properties.SingleOrDefault(p => string.Equals((string)((dynamic)p).PropertyName, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException("Choose a property returned by block inspection.");
            if ((bool)property.ReadOnly) throw new ArgumentException("The selected dynamic property is read-only.");
            object current = property.Value;
            if (current is not (string or short or int or double or float or bool or byte))
                throw new ArgumentException("This property has a value type that requires a native block editor.");
            var requested = Convert.ChangeType(Field(args, "value"), current.GetType(), CultureInfo.InvariantCulture);
            if (requested is double d && !double.IsFinite(d) || requested is float f && !float.IsFinite(f))
                throw new ArgumentException("Supply a finite property value.");
            var allowed = (property.AllowedValues as Array)?.Cast<object>().ToArray() ?? [];
            if (allowed.Length > 0 && !allowed.Contains(requested))
                throw new ArgumentException("Choose one of the block property's allowed values.");
            doc.StartUndoMark();
            try
            {
                property.Value = requested;
                block.Update();
                if (!Equals((object)property.Value, requested))
                    throw new InvalidOperationException("AutoCAD did not accept the requested property value. Inspect the current block.");
            }
            finally { doc.EndUndoMark(); }
        }
        return Result(new { handle = (string)block.Handle, name = (string)block.EffectiveName,
            properties = ((Array)block.GetDynamicBlockProperties()).Cast<object>().Select(item =>
            {
                dynamic p = item;
                return new { name = (string)p.PropertyName, value = (object)p.Value, read_only = (bool)p.ReadOnly,
                    units = (int)p.UnitsType, allowed_values = p.AllowedValues as Array };
            }).ToArray() });
    }

    private static JsonNode CreateSheet(dynamic doc, JsonNode args)
    {
        var center = WindowsAutomation.Point(args["model_center"]);
        var scale = Positive(args, "paper_mm_per_unit");
        var name = Field(args, "layout").Trim();
        var title = Field(args, "title").Trim();
        var number = Field(args, "sheet_number").Trim();
        if (name.Length == 0 || title.Length is < 1 or > 70 || number.Length is < 1 or > 16 ||
            title.Any(char.IsControl) || number.Any(char.IsControl))
            throw new ArgumentException("Supply a layout name, a short title, and a sheet number.");
        foreach (dynamic existing in doc.Layouts)
            if (string.Equals(name, (string)existing.Name, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use an unused layout name.");
        dynamic oldLayout = doc.ActiveLayout;
        dynamic plot = doc.Plot;
        bool quiet = plot.QuietErrorMode;
        object background = doc.GetVariable("BACKGROUNDPLOT");
        dynamic? layout = null;
        doc.StartUndoMark();
        try
        {
            layout = doc.Layouts.Add(name);
            doc.ActiveLayout = layout;
            doc.MSpace = false;
            layout.ConfigName = "DWG To PDF.pc3";
            layout.RefreshPlotDeviceInfo();
            string[] media = ((Array)layout.GetCanonicalMediaNames()).Cast<string>().ToArray();
            var paper = media.FirstOrDefault(m => m.StartsWith("ISO_full_bleed_A3_(420.00_x_297.00", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("The AutoCAD PDF driver does not expose landscape ISO full-bleed A3.");
            layout.CanonicalMediaName = paper;
            layout.PaperUnits = 1; // Millimetres
            layout.PlotRotation = 0;
            layout.PlotType = 5; // Layout
            layout.PlotViewportBorders = false;
            layout.UseStandardScale = false;
            layout.SetCustomScale(1d, 1d);
            dynamic space = doc.PaperSpace;
            // Some templates insert a default floating viewport when a new layout first activates.
            var defaultViewports = ((System.Collections.IEnumerable)space).Cast<object>().Where(e =>
                (string)((dynamic)e).ObjectName == "AcDbViewport").Skip(1).ToArray();
            CadDrafting.Polyline(space, new double[] { 10, 10, 410, 10, 410, 287, 10, 287 }, true);
            space.AddLine(new double[] { 10, 32, 0 }, new double[] { 410, 32, 0 });
            space.AddLine(new double[] { 340, 10, 0 }, new double[] { 340, 32, 0 });
            space.AddText(title, new double[] { 17, 18, 0 }, 5d);
            space.AddText(number, new double[] { 346, 18, 0 }, 5d);
            dynamic view = space.AddPViewport(new double[] { 210, 158, 0 }, 390d, 244d);
            view.Direction = new double[] { 0, 0, 1 };
            view.Target = center;
            view.Display(true);
            view.StandardScale = 1; // Custom viewport scale
            view.CustomScale = scale;
            view.DisplayLocked = true;
            foreach (dynamic viewport in defaultViewports) viewport.Delete();
            doc.Regen(1);
            if (Math.Abs((double)view.CustomScale - scale) > scale * 1e-8)
                throw new InvalidOperationException("AutoCAD did not retain the requested viewport scale.");
            doc.SetVariable("BACKGROUNDPLOT", (short)0);
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AI Archi-Tec", "Exports", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "Sheet.pdf");
            plot.QuietErrorMode = true;
            if (!(bool)plot.PlotToFile(path, "DWG To PDF.pc3"))
                throw new IOException("AutoCAD did not plot the sheet.");
            CadPdfMetadata.Repair(path);
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0) throw new IOException("AutoCAD did not write the PDF.");
            return Result(new { layout = name, sheet_number = number, viewport = (string)view.Handle,
                paper = "ISO A3 landscape", paper_mm_per_unit = (double)view.CustomScale, path, bytes = file.Length });
        }
        catch
        {
            if (layout != null)
            {
                doc.MSpace = false;
                doc.ActiveLayout = oldLayout;
                layout.Delete();
            }
            throw;
        }
        finally
        {
            try { plot.QuietErrorMode = quiet; doc.SetVariable("BACKGROUNDPLOT", background); }
            finally { doc.EndUndoMark(); }
        }
    }

    private sealed record Route(string Tag, string Service, double Width, double[] Points, double Length);

    private static JsonNode CreateServicePlan(dynamic doc, JsonNode args)
    {
        var origin = WindowsAutomation.Point(args["schedule_origin"]);
        var height = Positive(args, "text_height");
        var items = args["runs"]?.AsArray() ?? throw new ArgumentException("Supply service runs.");
        if (items.Count is < 1 or > 80) throw new ArgumentException("Supply 1–80 service runs.");
        var routes = items.Select(item =>
        {
            var run = item ?? throw new ArgumentException("Supply a route object.");
            var tag = Field(run, "tag").Trim();
            var service = Field(run, "service");
            var width = Number(run, "width");
            var vertices = run["vertices"]?.AsArray() ?? throw new ArgumentException("Supply route vertices.");
            if (tag.Length is < 1 or > 32 || tag.Any(char.IsControl) || service is not ("DUCT" or "PIPE" or "CONDUIT" or "CABLE-TRAY" or "WIRE") ||
                width < 0 || width == 0 && service != "WIRE" || vertices.Count is < 2 or > 200)
                throw new ArgumentException("Supply a valid service, short tag, width and 2–200 route vertices.");
            var points = vertices.SelectMany(v => v is JsonArray pair && pair.Count == 2 ? pair.Select(n =>
                n is JsonValue value && value.TryGetValue<double>(out var d) && double.IsFinite(d) ? d :
                    throw new ArgumentException("Supply finite XY coordinates.")) : throw new ArgumentException("Supply XY pairs.")).ToArray();
            double length = 0;
            for (int i = 2; i < points.Length; i += 2)
            {
                var dx = points[i] - points[i - 2];
                var dy = points[i + 1] - points[i - 1];
                var segment = Math.Sqrt(dx * dx + dy * dy);
                if (!double.IsFinite(segment) || segment == 0) throw new ArgumentException("Use distinct consecutive route points.");
                length += segment;
            }
            if (!double.IsFinite(length)) throw new ArgumentException("Supply a finite route length.");
            return new Route(tag, service, width, points, length);
        }).ToArray();
        if (routes.Select(r => r.Tag).Distinct(StringComparer.OrdinalIgnoreCase).Count() != routes.Length)
            throw new ArgumentException("Use a unique tag for each run.");
        dynamic space = doc.ModelSpace;
        var created = new List<object>();
        dynamic? group = null;
        var groupName = "AT_MEP_" + Guid.NewGuid().ToString("N");
        doc.StartUndoMark();
        try
        {
            foreach (var route in routes)
            {
                dynamic layer = CadDrafting.Layer(doc, "AT-MEP-" + route.Service);
                dynamic path = CadDrafting.Polyline(space, route.Points, false);
                created.Add(path);
                path.Layer = layer.Name;
                path.ConstantWidth = route.Width;
                dynamic label = space.AddText(route.Tag, new[] { route.Points[0], route.Points[1] + route.Width / 2 + height, 0d }, height);
                created.Add(label);
                label.Layer = layer.Name;
            }
            string[][] rows = [new[] { "Tag", "Service", "Width", "Length" }, .. routes.Select(r =>
                new[] { r.Tag, r.Service, r.Width.ToString("0.###", CultureInfo.InvariantCulture), r.Length.ToString("0.###", CultureInfo.InvariantCulture) })];
            dynamic table = CadDrafting.Table(space, origin, rows, height * 3, height * 16);
            created.Add(table);
            group = doc.Groups.Add(groupName);
            group.AppendItems(DispatchArray(created));
            return Result(new { group = groupName, schedule = (string)table.Handle, insunits = Convert.ToInt32(doc.GetVariable("INSUNITS")),
                runs = routes.Select((r, i) => new { tag = r.Tag, service = r.Service, width = r.Width, length = r.Length, handle = (string)((dynamic)created[i * 2]).Handle }).ToArray() });
        }
        catch
        {
            if (group != null) group.Delete();
            foreach (dynamic entity in created.AsEnumerable().Reverse()) entity.Delete();
            throw;
        }
        finally { doc.EndUndoMark(); }
    }
}
