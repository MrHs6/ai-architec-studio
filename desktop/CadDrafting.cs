using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace Studio;

internal static class CadDrafting
{
    internal static readonly string[] CreationTools =
    [
        "create_circle", "create_arc", "create_ellipse", "create_rectangle", "create_polygon",
        "create_cylinder", "create_sphere", "add_mtext", "add_point", "add_rotated_dimension",
        "add_radial_dimension", "add_diameter_dimension", "add_angular_dimension", "create_block_with_attribute",
        "edit_block_definition_attribute", "inspect_block_definition", "list_cad_layouts", "create_cad_layout",
        "activate_cad_layout", "inspect_layer_styles", "set_layer_visibility", "set_layer_lock",
        "create_cad_table", "create_service_run_2d", "create_rebar_detail", "create_architectural_block",
        "list_cad_xrefs", "attach_cad_xref"
    ];

    internal static object Polyline(dynamic space, double[] coords, bool closed)
    {
        dynamic polyline = space.AddLightWeightPolyline(coords);
        try { polyline.Closed = closed; }
        catch { polyline.Delete(); throw; }
        return polyline;
    }

    internal static dynamic Layer(dynamic doc, string name)
    {
        foreach (dynamic layer in doc.Layers)
            if (string.Equals((string)layer.Name, name, StringComparison.OrdinalIgnoreCase)) return layer;
        return doc.Layers.Add(name);
    }

    private static object[] Attributes(dynamic definition)
    {
        var attrs = new List<object>();
        foreach (dynamic item in definition)
            if ((string)item.ObjectName == "AcDbAttributeDefinition") attrs.Add(item);
        return attrs.ToArray();
    }

    internal static JsonNode Run(dynamic doc, string name, JsonNode args)
    {
        string Text(string key) => CadSelection.Field(args, key);
        double N(string key) => CadSelection.Number(args, key);
        double P(string key) => CadSelection.Positive(args, key);
        double[] X(string key) => WindowsAutomation.Point(args[key]);
        double Angle(string key) => N(key) * Math.PI / 180;
        dynamic space = doc.ModelSpace;
        object Entity(dynamic entity) => new { handle = (string)entity.Handle, kind = (string)entity.ObjectName };

        if (name == "create_rebar_detail") return Reinforcement(doc, args);
        if (name == "list_cad_xrefs")
        {
            var xrefs = new List<object>();
            foreach (dynamic block in doc.Blocks)
                if ((bool)block.IsXRef) xrefs.Add(new { name = (string)block.Name, path = (string)block.Path });
            return CadSelection.Result(xrefs);
        }
        if (name == "attach_cad_xref")
        {
            var path = Text("path");
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                !Path.GetExtension(path).Equals(".dwg", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                throw new ArgumentException("Choose an existing local DWG by absolute path.");
            path = Path.GetFullPath(path);
            if (string.Equals(path, (string)doc.FullName, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A drawing cannot reference itself.");
            string referenceName = Text("name").Trim();
            if (referenceName.Length == 0) throw new ArgumentException("Supply an external reference name.");
            double scale = P("scale");
            bool overlay = (bool)args["overlay"]!;
            dynamic reference = space.AttachExternalReference(path, referenceName, X("position"),
                scale, scale, scale, Angle("rotation_degrees"), overlay);
            return CadSelection.Result(new { handle = (string)reference.Handle, name = (string)reference.Name,
                path = (string)reference.Path, overlay });
        }
        if (name == "list_cad_layouts")
        {
            var layouts = new List<object>();
            foreach (dynamic layout in doc.Layouts)
                layouts.Add(new { name = (string)layout.Name, order = (int)layout.TabOrder, model = (bool)layout.ModelType });
            return CadSelection.Result(new { active = (string)doc.ActiveLayout.Name, layouts });
        }
        if (name is "create_cad_layout" or "activate_cad_layout")
        {
            dynamic layout = name == "create_cad_layout" ? doc.Layouts.Add(Text("name")) : doc.Layouts.Item(Text("name"));
            doc.ActiveLayout = layout;
            return CadSelection.Result(new { active = (string)doc.ActiveLayout.Name });
        }
        if (name == "inspect_layer_styles")
        {
            var rows = new List<object>();
            foreach (dynamic layer in doc.Layers)
                rows.Add(new { name = (string)layer.Name, visible = (bool)layer.LayerOn, locked = (bool)layer.Lock, frozen = (bool)layer.Freeze,
                    color = (int)layer.Color, linetype = (string)layer.Linetype });
            return CadSelection.Result(rows);
        }
        if (name is "set_layer_visibility" or "set_layer_lock")
        {
            dynamic layer = doc.Layers.Item(Text("layer"));
            var enabled = (bool)args["enabled"]!;
            if (name == "set_layer_visibility") layer.LayerOn = enabled;
            else layer.Lock = enabled;
            return CadSelection.Result(new { layer = (string)layer.Name, visible = (bool)layer.LayerOn, locked = (bool)layer.Lock });
        }
        if (name is "inspect_block_definition" or "edit_block_definition_attribute")
        {
            dynamic definition = doc.Blocks.Item(Text("name"));
            if ((bool)definition.IsXRef || (bool)definition.IsLayout) throw new ArgumentException("Choose a local drawing block.");
            object[] attributes = Attributes(definition);
            if (name == "edit_block_definition_attribute")
            {
                var tag = Text("tag");
                dynamic target = attributes.SingleOrDefault(a => string.Equals((string)((dynamic)a).TagString, tag, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException("The block definition has no matching attribute.");
                target.TextString = Text("text");
                target.Update();
            }
            return CadSelection.Result(new { block = (string)definition.Name, objects = (int)definition.Count,
                defaults = attributes.Select(a => new { tag = (string)((dynamic)a).TagString, text = (string)((dynamic)a).TextString }).ToArray() });
        }
        if (name == "create_architectural_block")
        {
            var kind = Text("kind");
            if (kind is not ("door" or "window" or "straight_stair")) throw new ArgumentException("Choose a supported plan symbol.");
            var width = P("width");
            var depth = P("depth");
            var treads = kind == "straight_stair" ? CadSelection.Count(args, "treads", 2, 60) : 0;
            dynamic block = doc.Blocks.Add(new double[3], Text("name"));
            try
            {
                if (kind == "door")
                {
                    block.AddLine(new double[] { 0, 0, 0 }, new double[] { 0, width, 0 });
                    block.AddArc(new double[3], width, 0d, Math.PI / 2);
                    block.AddLine(new double[] { 0, -depth, 0 }, new double[3]);
                    block.AddLine(new double[] { width, -depth, 0 }, new double[] { width, 0, 0 });
                }
                else
                {
                    Polyline(block, new double[] { 0, 0, width, 0, width, depth, 0, depth }, true);
                    if (kind == "window")
                    {
                        foreach (var y in new[] { depth / 3, 2 * depth / 3 })
                            block.AddLine(new double[] { 0, y, 0 }, new double[] { width, y, 0 });
                    }
                    else
                    {
                        for (int i = 1; i < treads; i++)
                        {
                            var y = depth * i / treads;
                            block.AddLine(new double[] { 0, y, 0 }, new double[] { width, y, 0 });
                        }
                    }
                }
                return CadSelection.Result(new { name = (string)block.Name, kind, definition_objects = (int)block.Count });
            }
            catch { block.Delete(); throw; }
        }
        if (name == "create_block_with_attribute")
        {
            string tag = Text("tag").Trim();
            if (tag.Length == 0 || tag.Any(c => !char.IsLetterOrDigit(c) && c != '_')) throw new ArgumentException("Use an attribute tag of letters, digits or underscores.");
            double width = P("width"), height = P("height");
            dynamic block = doc.Blocks.Add(new double[3], Text("name"));
            try
            {
                Polyline(block, new double[] { 0, 0, width, 0, width, height, 0, height }, true);
                block.AddAttribute(P("text_height"), 0, tag, new[] { width * 0.1, height * 0.5, 0d }, tag, Text("text"));
                return CadSelection.Result(new { name = (string)block.Name, tag });
            }
            catch { block.Delete(); throw; }
        }
        if (name == "create_cad_table")
        {
            var rows = args["rows"]?.AsArray() ?? throw new ArgumentException("Supply table rows.");
            if (rows.Count is < 1 or > 100 || rows[0] is not JsonArray first || first.Count is < 1 or > 20 ||
                rows.Any(row => row is not JsonArray array || array.Count != first.Count))
                throw new ArgumentException("Supply a rectangular table with up to 100 rows and 20 columns.");
            return CadSelection.Result(Entity(Table(space, X("position"), rows.Select(r => r!.AsArray()
                .Select(c => (string?)c ?? "").ToArray()).ToArray(), P("row_height"), P("column_width"))));
        }

        object shape = name switch
        {
            "create_circle" => space.AddCircle(X("center"), P("radius")),
            "create_arc" => space.AddArc(X("center"), P("radius"), Angle("start_degrees"), Angle("end_degrees")),
            "create_ellipse" when N("ratio") > 0 && N("ratio") <= 1 => space.AddEllipse(X("center"), X("major_axis"), N("ratio")),
            "create_rectangle" => AtElevation(Rectangle()),
            "create_polygon" => AtElevation(Polygon()),
            "create_cylinder" => space.AddCylinder(X("position"), P("radius"), P("height")),
            "create_sphere" => space.AddSphere(X("position"), P("radius")),
            "add_mtext" => space.AddMText(X("position"), P("width"), Text("text")),
            "add_point" => space.AddPoint(X("position")),
            "add_rotated_dimension" => space.AddDimRotated(X("start"), X("end"), X("position"), Angle("angle_degrees")),
            "add_radial_dimension" => space.AddDimRadial(X("center"), X("chord"), P("leader_length")),
            "add_diameter_dimension" => space.AddDimDiametric(X("first"), X("second"), P("leader_length")),
            "add_angular_dimension" => space.AddDimAngular(X("vertex"), X("first"), X("second"), X("position")),
            "create_service_run_2d" => ServiceRun(),
            _ => throw new ArgumentException("Unsupported operation or invalid geometry.")
        };
        return CadSelection.Result(Entity((dynamic)shape));

        object AtElevation(double[] coords)
        {
            dynamic poly = Polyline(space, coords, true);
            try { poly.Elevation = X("position")[2]; }
            catch { poly.Delete(); throw; }
            return poly;
        }
        double[] Rectangle()
        {
            var origin = X("position");
            double x = origin[0], y = origin[1], w = P("width"), h = P("height");
            return [x, y, x + w, y, x + w, y + h, x, y + h];
        }
        double[] Polygon()
        {
            double count = N("sides");
            if (count < 3 || count > 100 || count != Math.Truncate(count)) throw new ArgumentException("Choose 3 to 100 whole sides.");
            var center = X("position");
            double radius = P("radius"), angle = Angle("angle_degrees");
            return Enumerable.Range(0, (int)count).SelectMany(i => {
                double a = angle + i * 2 * Math.PI / count;
                return new[] { center[0] + radius * Math.Cos(a), center[1] + radius * Math.Sin(a) };
            }).ToArray();
        }
        object ServiceRun()
        {
            var kind = Text("service");
            if (kind is not ("DUCT" or "PIPE" or "CONDUIT" or "CABLE-TRAY"))
                throw new ArgumentException("Choose DUCT, PIPE, CONDUIT or CABLE-TRAY.");
            var points = args["vertices"]?.AsArray() ?? throw new ArgumentException("Supply a route.");
            if (points.Count < 2 || points.Count > 200) throw new ArgumentException("Use 2 to 200 points.");
            var coords = points.SelectMany(p => {
                if (p is not JsonArray pair || pair.Count != 2) throw new ArgumentException("Supply XY coordinates.");
                return pair.Select(v => v is JsonValue n && n.TryGetValue<double>(out var d) && double.IsFinite(d)
                    ? d : throw new ArgumentException("Supply finite XY coordinates."));
            }).ToArray();
            double width = P("width");
            dynamic layer = Layer(doc, "AT-MEP-" + kind);
            dynamic poly = Polyline(space, coords, false);
            try { poly.Layer = layer.Name; poly.ConstantWidth = width; poly.Update(); return poly; }
            catch { poly.Delete(); throw; }
        }
    }

    internal static object Table(dynamic space, double[] origin, string[][] rows, double rowHeight, double columnWidth)
    {
        dynamic table = space.AddTable(origin, rows.Length, rows[0].Length, rowHeight, columnWidth);
        try
        {
            table.TitleSuppressed = true;
            table.HeaderSuppressed = true;
            table.RegenerateTableSuppressed = true;
            try
            {
                if (rows[0].Length > 1) table.UnmergeCells(0, 0, 0, rows[0].Length - 1);
                for (int row = 0; row < rows.Length; row++)
                    for (int col = 0; col < rows[row].Length; col++)
                    {
                        table.SetText(row, col, rows[row][col]);
                        table.SetCellTextHeight(row, col, rowHeight * 0.42);
                    }
            }
            finally { table.RegenerateTableSuppressed = false; }
            return table;
        }
        catch { table.Delete(); throw; }
    }

    private static JsonNode Reinforcement(dynamic doc, JsonNode args)
    {
        dynamic host = CadSelection.SelectedOne(doc, args);
        if ((string)host.ObjectName != "AcDbPolyline" || !(bool)host.Closed)
            throw new ArgumentException("Select one closed rectangular lightweight polyline.");
        var normal = (double[])host.Normal;
        if (Math.Abs(normal[0]) > 1e-8 || Math.Abs(normal[1]) > 1e-8 || normal[2] < 0.999999)
            throw new ArgumentException("Choose a rectangle in the WCS XY plane.");
        var coords = (double[])host.Coordinates;
        if (coords.Length != 8 || Enumerable.Range(0, 4).Any(i => Math.Abs((double)host.GetBulge(i)) > 1e-8))
            throw new ArgumentException("Choose a four-corner straight rectangle.");
        var dx = coords[2] - coords[0]; var dy = coords[3] - coords[1];
        var ex = coords[6] - coords[0]; var ey = coords[7] - coords[1];
        var a = Math.Sqrt(dx * dx + dy * dy); var b = Math.Sqrt(ex * ex + ey * ey);
        if (!(a > 0 && b > 0) || Math.Abs(dx * ex + dy * ey) > a * b * 1e-8 ||
            Math.Abs(coords[4] - coords[0] - dx - ex) > 1e-6 || Math.Abs(coords[5] - coords[1] - dy - ey) > 1e-6)
            throw new ArgumentException("The selection is not rectangular.");
        string member = CadSelection.Field(args, "member");
        if (member is not ("beam" or "column" or "slab")) throw new ArgumentException("Choose beam, column or slab.");
        double cover = CadSelection.Positive(args, "cover"), barSize = CadSelection.Positive(args, "main_diameter");
        double secondarySize = CadSelection.Positive(args, "secondary_diameter"), spacing = CadSelection.Positive(args, "spacing");
        double textHeight = CadSelection.Positive(args, "text_height");
        double inset = cover + barSize / 2, secondaryInset = cover + secondarySize / 2;
        double sectionWidth = member == "slab" ? 0 : CadSelection.Positive(args, "section_width");
        if (Math.Min(a, b) <= 2 * Math.Max(inset, secondaryInset) ||
            member != "slab" && sectionWidth <= 2 * (cover + secondarySize + barSize))
            throw new ArgumentException("The supplied cover and diameters do not fit.");
        double gap = Math.Max(Math.Max(a,b) * 0.1, textHeight * 6);
        int BayCount(double extent)
        {
            var intervals = Math.Max(1, Math.Ceiling(extent / spacing));
            if (intervals > 250) throw new ArgumentException("This drawing would create more than 251 bars in one direction.");
            return (int)intervals;
        }
        double[] Point(double x, double y) => [coords[0] + x * dx / a + y * ex / b, coords[1] + x * dy / a + y * ey / b, (double)host.Elevation];
        var groups = new List<(string Mark, double Diameter, int Count, double PathLength)>();
        var entities = new List<object>();
        dynamic space = doc.ModelSpace;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AI Archi-Tec", "Exports", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var csv = Path.Combine(folder, "Rebar schedule.csv");
        void Track(object e, string layer)
        {
            entities.Add(e);
            ((dynamic)e).Layer = Layer(doc, layer).Name;
        }
        void Line(double x, double y, double u, double v, string layer) => Track(space.AddLine(Point(x, y), Point(u, v)), layer);
        void Rect(double x, double y, double w, double h, string layer)
        {
            var rectangle = new[] { Point(x,y), Point(x+w,y), Point(x+w,y+h), Point(x,y+h) };
            dynamic poly = Polyline(space, rectangle.SelectMany(p => p.Take(2)).ToArray(), true);
            Track(poly, layer);
            poly.Elevation = (double)host.Elevation;
        }
        void Label(string label, double x, double y) => Track(space.AddText(label, Point(x, y), textHeight), "AT-REBAR-TEXT");

        dynamic? group = null;
        doc.StartUndoMark();
        try
        {
            double x0 = a + gap;
            if (member == "slab")
            {
                int countA = BayCount(b - 2*inset), countB = BayCount(a - 2*secondaryInset);
                foreach (var face in new[] { "BOTTOM", "TOP" })
                {
                    var offset = face == "TOP" ? x0 + a + gap : x0;
                    Rect(offset, 0, a, b, "AT-CONCRETE");
                    Label(face + " MAT", offset, b + textHeight);
                    for (var k = 0; k <= countA; k++)
                    {
                        var y = inset + (b - 2*inset) * k / countA;
                        Line(offset + inset, y, offset + a - inset, y, "AT-REBAR-" + face);
                    }
                    for (var k = 0; k <= countB; k++)
                    {
                        var x = secondaryInset + (a - 2*secondaryInset) * k / countB;
                        Line(offset + x, secondaryInset, offset + x, b - secondaryInset, "AT-REBAR-" + face);
                    }
                    groups.Add((face + "-X", barSize, countA + 1, a - 2*inset));
                    groups.Add((face + "-Y", secondarySize, countB + 1, b - 2*secondaryInset));
                }
            }
            else
            {
                int tieBays = BayCount(a - 2*secondaryInset);
                double clear = cover + secondarySize + barSize / 2;
                if (b <= 2*clear || a <= 2*clear || sectionWidth <= 2*clear) throw new ArgumentException("The longitudinal bars do not fit inside the stirrup.");
                Rect(x0, 0, a, b, "AT-CONCRETE");
                Label(member.ToUpperInvariant() + " ELEVATION", x0, b + textHeight);
                Line(x0 + clear, clear, x0 + a - clear, clear, "AT-REBAR-MAIN");
                Line(x0 + clear, b - clear, x0 + a - clear, b - clear, "AT-REBAR-MAIN");
                for (int k = 0; k <= tieBays; k++)
                {
                    var x = x0 + secondaryInset + (a - 2*secondaryInset)*k/tieBays;
                    Line(x, secondaryInset, x, b - secondaryInset, "AT-REBAR-TIES");
                }
                var crossX = x0 + a + gap;
                Rect(crossX, 0, sectionWidth, b, "AT-CONCRETE");
                Rect(crossX + secondaryInset, secondaryInset, sectionWidth - 2*secondaryInset, b - 2*secondaryInset, "AT-REBAR-TIES");
                Label("SECTION", crossX, b + textHeight);
                foreach (var x in new[] {crossX + clear, crossX + sectionWidth - clear})
                    foreach (var y in new[] {clear, b-clear})
                        Track(space.AddCircle(Point(x,y), barSize/2), "AT-REBAR-MAIN");
                groups.Add(("LONG", barSize, 4, a - 2*clear));
                groups.Add(("TIE", secondarySize, tieBays + 1, 2*(sectionWidth + b - 4*secondaryInset)));
            }

            string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
            var headers = new[] { "Mark", "Dia.", "Qty", "Centerline", "Total" };
            var rows = groups.Select(g => new[] { g.Mark, Num(g.Diameter), g.Count.ToString(CultureInfo.InvariantCulture),
                Num(g.PathLength), Num(g.PathLength * g.Count) }).Prepend(headers).ToArray();
            Track(Table(space, Point(x0, -gap), rows, textHeight * 2, textHeight * 10), "AT-REBAR-TEXT");
            string groupName = "AT_" + Guid.NewGuid().ToString("N");
            group = doc.Groups.Add(groupName);
            group.AppendItems(CadSelection.DispatchArray(entities));
            File.WriteAllLines(csv, rows.Select(row => string.Join(",", row)), new UTF8Encoding(true));
            return CadSelection.Result(new { source_handle = (string)host.Handle, member, group = groupName,
                quantity = groups.Sum(g => g.Count), entity_count = entities.Count, csv, units = (short)doc.GetVariable("INSUNITS") });
        }
        catch
        {
            if (group != null) group.Delete();
            foreach (dynamic entity in entities.AsEnumerable().Reverse()) entity.Delete();
            throw;
        }
        finally { doc.EndUndoMark(); }
    }
}
