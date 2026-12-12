using System.Text.Json.Nodes;

namespace Studio;

internal static class CadAdvanced
{
    private static readonly string[] SelectedEdits =
    [
        "set_selected_line_length", "set_selected_circle_radius", "set_selected_polyline_width",
        "set_selected_polyline_closed", "replace_selected_text", "set_selected_text_height",
        "set_selected_dimension_override", "set_selected_block_attribute", "set_selected_layer",
        "set_selected_color", "set_selected_linetype", "move_selected", "rotate_selected",
        "scale_selected", "copy_selected", "mirror_selected", "offset_selected", "array_selected_rectangular",
        "set_selected_polyline_vertex", "set_selected_table_cell", "hatch_selected_boundary"
    ];

    internal static bool Handles(string tool) =>
        tool is "inspect_active_selection" or "export_selected_objects" or "export_cad_group" or "export_cad_model_objects" ||
        SelectedEdits.Contains(tool) || CadDrafting.CreationTools.Contains(tool);

    internal static JsonNode Run(object document, string tool, JsonNode args)
    {
        dynamic doc = document;
        if (tool == "inspect_active_selection") return CadSelection.Inspect(doc);
        if (tool is not ("inspect_block_definition" or "list_cad_layouts" or "list_cad_xrefs" or "inspect_layer_styles") &&
            Convert.ToInt32(doc.GetVariable("CMDACTIVE")) != 0)
            throw new InvalidOperationException("Finish the current AutoCAD command before applying changes.");
        if (tool == "export_selected_objects") return CadSelection.Export(doc, args, true);
        if (tool == "export_cad_group") return CadSelection.Export(doc, args, false);
        if (tool == "export_cad_model_objects") return CadSelection.ExportModelObjects(doc, args);
        if (SelectedEdits.Contains(tool)) return CadSelection.Edit(doc, tool, args);
        return CadDrafting.Run(doc, tool, args);
    }

    internal static void AddTools(JsonArray tools)
    {
        var str = new { type = "string" };
        var num = new { type = "number" };
        var point = new { type = "array", minItems = 3, maxItems = 3, items = num };
        var xy = new { type = "array", minItems = 2, maxItems = 2, items = num };
        var flag = new { type = "boolean" };
        var format = new { type = "string", @enum = new[] { "PDF", "DWG", "DXF" } };

        void Add(string name, string description, object parameters, params string[] optional)
        {
            var props = Wire.Node(parameters).AsObject();
            props["document_id"] = Wire.Node(str);
            tools.Add(Wire.Node(new { name, description, inputSchema = new { type = "object", properties = props,
                required = props.Select(p => p.Key).Except(optional).ToArray(), additionalProperties = false } }));
        }
        void Edit(string name, string action, object parameters)
        {
            var props = Wire.Node(parameters).AsObject();
            props["handle"] = Wire.Node(str);
            Add(name, action + " Acts only on the current single selection identified by inspect_active_selection.", props);
        }

        Add("inspect_active_selection", "Identify exactly what is selected in AutoCAD and read handles, geometry, dimensions, and block attributes where available. Always use for requests about this or the selected object.", new JsonObject());
        Edit("set_selected_line_length", "Change a line's length in drawing units, retaining the start and direction.", new { length = num });
        Edit("set_selected_circle_radius", "Set a circle or arc radius in drawing units.", new { radius = num });
        Edit("set_selected_polyline_width", "Set the lightweight polyline's constant width.", new { width = num });
        Edit("set_selected_polyline_closed", "Open or close a lightweight polyline.", new { closed = flag });
        Edit("replace_selected_text", "Replace text in TEXT or MTEXT.", new { text = str });
        Edit("set_selected_text_height", "Set the selected text height in drawing units.", new { height = num });
        Edit("set_selected_dimension_override", "Set dimension display text. An empty string restores its measured text.", new { text = str });
        Edit("set_selected_block_attribute", "Change one attribute value on one block reference.", new { tag = str, text = str });
        Edit("set_selected_layer", "Assign an existing layer.", new { layer = str });
        Edit("set_selected_color", "Set the AutoCAD color index from 0 to 256.", new { color = num });
        Edit("set_selected_linetype", "Set a loaded linetype, ByLayer or ByBlock.", new { linetype = str });
        Edit("move_selected", "Move the selected object from one WCS point to another.", new { start = point, end = point });
        Edit("rotate_selected", "Rotate about a WCS base point by degrees.", new { @base = point, angle_degrees = num });
        Edit("scale_selected", "Uniformly scale from a WCS base point.", new { @base = point, factor = num });
        Edit("copy_selected", "Copy and move the copy between WCS points.", new { start = point, end = point });
        Edit("mirror_selected", "Make a mirrored copy about a WCS line.", new { start = point, end = point });
        Edit("offset_selected", "Offset the selected supported curve by a signed distance.", new { distance = num });
        Edit("array_selected_rectangular", "Create a native rectangular array of copied entities.", new { rows = num, columns = num, row_spacing = num, column_spacing = num });
        Edit("set_selected_polyline_vertex", "Move a lightweight polyline's zero-based vertex using WCS XY coordinates for a standard XY polyline.", new { vertex = num, x = num, y = num });
        Edit("set_selected_table_cell", "Change a cell in a native AutoCAD table using zero-based row and column.", new { row = num, column = num, text = str });
        Edit("hatch_selected_boundary", "Create a native hatch in a closed selected model-space circle or polyline using a predefined pattern.", new { pattern = str, scale = num });
        Add("export_selected_objects", "Export only the current selection to DWG, DXF or isolated PDF. Pass the exact handles from inspect_active_selection.", new { handles = new { type = "array", items = str, minItems = 1, maxItems = 500 }, format });
        Add("export_cad_group", "Export an AutoCAD detail and table using the group name returned by Studio.", new { group = str, format });
        Add("export_cad_model_objects", "Write a DWG, DXF or isolated PDF of model-space objects identified by exact handles returned by a Studio creation or inspection tool. Use this to export newly created geometry without changing the current selection.", new { handles = new { type = "array", items = str, minItems = 1, maxItems = 500 }, format });

        Add("create_circle", "Create a native circle in drawing units.", new { center = point, radius = num });
        Add("create_arc", "Create a circular arc with start and end angles in degrees.", new { center = point, radius = num, start_degrees = num, end_degrees = num });
        Add("create_ellipse", "Create an ellipse with a major-axis vector and minor-to-major ratio.", new { center = point, major_axis = point, ratio = num });
        Add("create_rectangle", "Create a closed XY rectangle from the lower-left point.", new { position = point, width = num, height = num });
        Add("create_polygon", "Create a regular polygon from a center point, side count and circumradius.", new { position = point, sides = num, radius = num, angle_degrees = num });
        Add("create_cylinder", "Make a native cylinder solid.", new { position = point, radius = num, height = num });
        Add("create_sphere", "Make a native sphere solid.", new { position = point, radius = num });
        Add("add_mtext", "Place multiline text in model space.", new { position = point, width = num, text = str });
        Add("add_point", "Place a point in WCS coordinates.", new { position = point });
        Add("add_rotated_dimension", "Add a native dimension at a specified angle in degrees.", new { start = point, end = point, position = point, angle_degrees = num });
        Add("add_radial_dimension", "Dimension a radius between a center and chord point.", new { center = point, chord = point, leader_length = num });
        Add("add_diameter_dimension", "Add a diameter dimension using two opposite chord points.", new { first = point, second = point, leader_length = num });
        Add("add_angular_dimension", "Dimension the angle between two rays meeting at a vertex.", new { vertex = point, first = point, second = point, position = point });
        Add("create_block_with_attribute", "Create a reusable rectangular block definition with an editable attribute and default text.", new { name = str, width = num, height = num, tag = str, text = str, text_height = num });
        Add("create_architectural_block", "Generate a reusable 2D plan symbol for a door, window or straight stair from supplied dimensions. For a stair, supply the tread count. Width and depth are in drawing units.",
            new { name = str, kind = new { type = "string", @enum = new[] { "door", "window", "straight_stair" } },
                width = num, depth = num, treads = num }, "treads");
        Add("inspect_block_definition", "Read a local block definition and its default attribute values.", new { name = str });
        Add("edit_block_definition_attribute", "Change the default of one named block attribute for future insertions.", new { name = str, tag = str, text = str });
        Add("list_cad_layouts", "List layout tabs and the active layout.", new JsonObject());
        Add("list_cad_xrefs", "List external DWG reference definitions already attached to this drawing.", new JsonObject());
        Add("attach_cad_xref", "Attach or overlay a user-specified local DWG as an external reference in model space. Use the actual absolute file path, a reference name, WCS position, uniform scale, and rotation in degrees.", new { path = str, name = str, position = point, scale = num, rotation_degrees = num, overlay = flag });
        Add("create_cad_layout", "Create and activate a paper-space layout.", new { name = str });
        Add("activate_cad_layout", "Switch to an existing layout or Model tab.", new { name = str });
        Add("inspect_layer_styles", "List layers with color, linetype, freeze, visibility and lock status.", new JsonObject());
        Add("set_layer_visibility", "Turn a drawing layer on or off.", new { layer = str, enabled = flag });
        Add("set_layer_lock", "Lock or unlock a drawing layer.", new { layer = str, enabled = flag });
        Add("create_cad_table", "Create a native rectangular AutoCAD table from string cells.", new { position = point, row_height = num, column_width = num,
            rows = new { type = "array", items = new { type = "array", items = str } } });
        Add("create_service_run_2d", "Draft a 2D service route in drawing units on its discipline layer, with the given polyline width.",
            new { service = new { type = "string", @enum = new[] { "DUCT", "PIPE", "CONDUIT", "CABLE-TRAY" } }, width = num, vertices = new { type = "array", items = xy } });
        Add("create_rebar_detail", "Draft a schematic 2D reinforcement detail and native schedule beside one selected four-corner rectangular polyline. For beam/column, the first edge is the long axis in elevation and section_width is required. Slabs get two orthogonal drawings for top and bottom; section_width is ignored. Use explicit specified dimensions in drawing units; output is geometric centerline lengths. Returns a group for isolated export and a CSV.",
            new { handle = str, member = new { type = "string", @enum = new[] { "beam", "column", "slab" } },
                cover = num, main_diameter = num, secondary_diameter = num, spacing = num, section_width = num, text_height = num },
            "section_width");
    }
}
