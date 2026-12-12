using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Studio;

internal static class Wire
{
    public static JsonNode Node(object value) => JsonSerializer.SerializeToNode(value)!;
    public static JsonNode Text(string value, bool error = false) => Node(new { content = new[] { new { type = "text", text = value } }, isError = error });
    public static string Describe(JsonNode result) => string.Join("\n", result["content"]!.AsArray().Where(i => (string?)i?["type"] == "text").Select(i => (string?)i!["text"]));
}

internal sealed class Connections : IDisposable
{
    private ArchicadHost archicad=new();
    private readonly ConcurrentDictionary<string,int> revitDocuments = new();
    private readonly ConcurrentDictionary<string,int> revitSessions = new();
    private static bool RhinoFamily(string h) => h.Split(" · ")[0] is "Rhino" or "Grasshopper";
    private static bool RevitFamily(string host) => host.Split(" · ")[0] == "Revit";
    public static string Route(string h) => RhinoFamily(h)?"Rhino bridge":RevitFamily(h) || Workspace.Combined(h)?"Studio bridge":SceneHost.Supports(h)?"Scene connector":h.Split(" · ")[0]=="Archicad"?"Archicad JSON":WindowsAutomation.Supports(h)?"Windows automation":"Connector required";
    public async Task<JsonArray> Tools(string host)
    {
        if(Route(host)=="Scene connector")return SceneHost.Tools(host);
        if(Route(host)=="Archicad JSON")return ArchicadHost.Tools();
        if(Route(host)=="Windows automation")return WindowsAutomation.Tools(host);
        if (RhinoFamily(host)) return (await RhinoNative.Request(host,"catalog",new JsonObject())).AsArray();
        if(!RevitFamily(host))throw new IOException("No native connector is available for this edition.");
        var tools = new JsonArray();
        void Add(string name, string description, params string[] fields)
        {
            var props = new JsonObject();
            foreach (var key in fields) props[key] = Wire.Node(new { type = key.EndsWith("_m") ? "number" : "string" });
            tools.Add(Wire.Node(new { name, description, inputSchema = new { type = "object", properties = props, required = fields, additionalProperties = false } }));
        }
        Add("get_context","Read the active Revit project, view and units, levels, category counts and selection measurements.");
        Add("create_model_line","Create a native horizontal model line on a level. Coordinates in metres.","document_id","request_id","level_id","x1_m","y1_m","x2_m","y2_m");
        Add("save_project","Save the active named Revit document in place when requested.","document_id","request_id");
        Add("inspect_wall","Inspect height and axis endpoints in metres.","document_id","wall_id");
        Add("create_wall","Create a straight native wall. Supply a fresh UUID request_id.","document_id","request_id","level_id","x1_m","y1_m","x2_m","y2_m","height_m");
        Add("set_wall_height","Edit the same unconnected wall. Supply a fresh UUID request_id.","document_id","request_id","wall_id","height_m");
        var status = await CallRevit(host,"get_status",new JsonObject());
        if ((bool?)status["isError"]==true) throw new IOException(Wire.Describe(status));
        var toolset = (int?)JsonNode.Parse(Wire.Describe(status))?["studio_toolset"] ?? 1;
        if (toolset < 2)
        {
            tools[0]!["description"]="Read project context. This host has an older Studio bridge with six tools. For Dynamo, parameters, solid modeling and export, close Revit, install the matching bridge from Studio Connections and reopen Revit.";
            return tools;
        }
        Add("find_commands","Search native Revit commands by English name, including Dynamo, DynamoPlayer, settings, sheets, architecture, structure and MEP. Empty query lists all names.","document_id","query");
        Add("open_command","Queue a command returned by find_commands. Interactive dialogs may need user input. A queued receipt is not a completed edit or graph execution.","document_id","request_id","command");
        Add("find_elements","Search elements or types by name or category. Supply a zero-based offset as a string. Returns stable element IDs for inspection or changes.","document_id","query","offset");
        Add("inspect_parameters","Read the parameters, current values, storage types and writable status on an element, type, view or project information.","document_id","element_id");
        Add("set_parameter","Change one writable parameter by parameter ID. Use the displayed project units for numeric values and an element unique ID for references.","document_id","request_id","element_id","parameter_id","value");
        Add("export_view","Export a printable view or sheet to PDF or DWG. Use active or the view unique ID. Returns actual output files.","document_id","request_id","view_id","format");
        Add("list_dynamo_graphs","List installed English Dynamo sample graphs for this Revit edition.","document_id");
        Add("inspect_dynamo_graph","Inspect the nodes, connections and published inputs of a local .dyn file using its absolute path or a listed sample name.","document_id","graph");
        Add("prepare_dynamo_graph","Write a new manual-run copy of a local .dyn file or listed sample, changing a published Number, String or Boolean input. Inspect the graph first. Returns the .dyn path for review in Dynamo Player.","document_id","request_id","graph","input_id","value");
        if (toolset >= 3) Add("run_dynamo_graph","Evaluate a local .dyn graph or installed sample in the active Revit project. Returns the evaluated node values report path. Use export_view afterwards for PDF or DWG. Reuse the same request_id when retrying.","document_id","request_id","graph");
        var footprint=Wire.Node(new {type="array",minItems=3,maxItems=256,items=new {type="array",minItems=2,maxItems=2,items=new {type="number"}}});
        tools.Add(Wire.Node(new {name="extrude_footprint",description="Create a solid Generic Model DirectShape from a closed polygon footprint in XY metres. Do not repeat the first point. Set base_m and positive height_m.",inputSchema=new {type="object",properties=new {document_id=new {type="string"},request_id=new {type="string"},footprint,base_m=new {type="number"},height_m=new {type="number"}},required=new[]{"document_id","request_id","footprint","base_m","height_m"},additionalProperties=false}}));
        Add("activate_view","Switch to a project view or sheet by its unique ID.","document_id","request_id","view_id");
        tools.Add(Wire.Node(new {name="create_floor",description="Create a native BIM floor using the default floor type and an XY polygon. Coordinates and base_m (absolute base elevation) are in metres.",inputSchema=new {type="object",properties=new {document_id=new {type="string"},request_id=new {type="string"},level_id=new {type="string"},footprint,base_m=new {type="number"}},required=new[]{"document_id","request_id","level_id","footprint","base_m"},additionalProperties=false}}));
        if (toolset >= 4)
        {
            void Workflow(string name, string description, object parameters) =>
                tools.Add(Wire.Node(new { name, description, inputSchema = new { type = "object",
                    properties = parameters, required = parameters.GetType().GetProperties().Select(p => p.Name),
                    additionalProperties = false } }));
            var str = new { type = "string" };
            var num = new { type = "number" };
            if (toolset >= 6)
            {
                if (toolset >= 7)
                {
                    Workflow("reinforce_selected_frame", "Create longitudinal bars and a closed rectangular stirrup set in the selected straight horizontal beam or vertical rectangular concrete column. Inspect selected reinforcement first. Supply specified cover, bar types, maximum spacing and count per face (including corners). Returns a batch for documentation.",
                        new { document_id = str, request_id = str, element_id = str, cover_m = num, primary_bar_type_id = str,
                            tie_bar_type_id = str, tie_spacing_m = num, bars_each_x_face = new { type = "integer" }, bars_each_y_face = new { type = "integer" } });
                    Workflow("reinforce_selected_slab", "Create two orthogonal straight rebar sets at each face of a selected rectangular concrete slab. Inspect the selected host first. Supply specified cover, two bar types and their maximum spacings in metres.",
                        new { document_id = str, request_id = str, element_id = str, cover_m = num, primary_bar_type_id = str,
                            secondary_bar_type_id = str, primary_spacing_m = num, secondary_spacing_m = num });
                    Workflow("export_reinforcement_drawings", "For the selected reinforcement host and its returned batch, make native 3D and section views, a filtered native bar schedule, two sheets, a combined PDF and a CSV. Use a loaded title block type and unused sheet number.",
                        new { document_id = str, request_id = str, element_id = str, batch = str, title_block_type_id = str,
                            sheet_name = str, sheet_number = str, scale = new { type = "integer" } });
                }
                var point = new { type = "array", minItems = 3, maxItems = 3, items = num };
                Add("list_mep_types", "List loaded segment and system types in mechanical, plumbing or electrical.", "document_id", "domain");
                Add("inspect_selected_reinforcement", "Read the actual selected reinforcement host and its hosted rebar IDs.", "document_id");
                Workflow("create_concrete_slab", "Create a rectangular structural slab with a real physical concrete material. Start is the corner and top elevation; coordinates and dimensions in metres.",
                    new { document_id = str, request_id = str, level_id = str, material_id = str, start = point, width_m = num, length_m = num, thickness_m = num });
                Workflow("create_concrete_beam", "Place a beam from a loaded concrete structural framing family along two XYZ points in metres. Verify that Revit accepts it as a reinforcement host.",
                    new { document_id = str, request_id = str, level_id = str, type_id = str, start = point, end = point });
                Workflow("create_concrete_column", "Place a vertical concrete structural column from a loaded family. Set its XYZ start in metres and the upper level.",
                    new { document_id = str, request_id = str, level_id = str, top_level_id = str, type_id = str, start = point });
                Workflow("create_rebar_bar_type", "Create a new named Revit bar type with the explicitly requested nominal and model diameter in metres.",
                    new { document_id = str, request_id = str, name = str, diameter_m = num });
                Workflow("add_selected_straight_rebar", "Add one native straight rebar to the selected concrete reinforcement host. Inspect selected reinforcement first. Provide a loaded bar type and explicit XYZ endpoints in metres inside the concrete.",
                    new { document_id = str, request_id = str, element_id = str, bar_type_id = str, start = point, end = point });
                Edit("create_duct_segment", "Create a native straight duct segment between XYZ points in metres using loaded duct and system types. Optional compatible cross-section sizes in metres.",
                    new { document_id = str, request_id = str, level_id = str, type_id = str, system_type_id = str, start = point, end = point, diameter_m = num, width_m = num, height_m = num },
                    "level_id", "type_id", "system_type_id", "start", "end");
                Edit("create_pipe_segment", "Create a native straight pipe segment between XYZ points in metres using loaded pipe and system types.",
                    new { document_id = str, request_id = str, level_id = str, type_id = str, system_type_id = str, start = point, end = point, diameter_m = num },
                    "level_id", "type_id", "system_type_id", "start", "end");
                Edit("create_conduit_segment", "Create a native straight electrical conduit segment with a loaded type. XYZ coordinates and diameter in metres.",
                    new { document_id = str, request_id = str, level_id = str, type_id = str, start = point, end = point, diameter_m = num },
                    "level_id", "type_id", "start", "end");
                Edit("create_cable_tray_segment", "Create a native straight electrical cable tray segment with a loaded type. XYZ coordinates and cross-section dimensions in metres.",
                    new { document_id = str, request_id = str, level_id = str, type_id = str, start = point, end = point, width_m = num, height_m = num },
                    "level_id", "type_id", "start", "end");
                Add("inspect_selected_family", "Inspect the editable loaded family behind the one selected instance, including types and parameter IDs, units, and current values.", "document_id");
                Workflow("revise_selected_family", "Revise an editable family behind the selected instance and export an RFA copy. Pass parameter IDs from inspect_selected_family and unit-aware string values. Pass a new type name to create a type, or an empty name to revise the selected type.",
                    new { document_id = str, request_id = str, element_id = str, name = str, new_type_name = str,
                        values = new { type = "object", additionalProperties = str } });
                Workflow("create_shape_family", "Create a rectangular parametric family RFA from the English metric Generic Model, Furniture or Casework template. Dimensions in metres.",
                    new { document_id = str, request_id = str, name = str,
                        category = new { type = "string", @enum = new[] { "Generic Model", "Furniture", "Casework" } },
                        width_m = num, depth_m = num, height_m = num });
                Add("inspect_live_selection", "Identify the one wall, door, window stair, concrete member or rebar currently selected in Revit. A run or landing identifies its parent stair. Always call this for requests about this or the selected element.", "document_id");
                void Edit(string name, string description, object parameters, params string[] required) =>
                    tools.Add(Wire.Node(new { name, description, inputSchema = new { type = "object",
                        properties = parameters, required = new[] { "document_id", "request_id" }.Concat(required),
                        additionalProperties = false } }));
                Edit("edit_selected_wall", "Modify only the wall returned by inspect_live_selection. Supply only the requested fields. Dimensions in metres. For layer changes inspect wall layers first; the wall gets its own duplicated type.",
                    new { document_id = str, request_id = str, element_id = str, length_m = num, height_m = num, base_offset_m = num,
                        layer_index = new { type = "integer" }, layer_thickness_m = num, mark = str, comments = str }, "element_id");
                Edit("edit_selected_opening", "Resize only the selected door or window from inspect_live_selection. Supply only the requested fields in metres. Type-level dimensions are changed on a private copy. Sill applies to windows.",
                    new { document_id = str, request_id = str, element_id = str, width_m = num, height_m = num,
                        sill_m = num, thickness_m = num, mark = str, comments = str }, "element_id");
                Edit("edit_selected_stair", "Edit only the selected stair identified by inspect_live_selection. Updates its run widths in metres where Revit permits, and optional mark or comments. Verify the returned run widths.",
                    new { document_id = str, request_id = str, element_id = str, width_m = num, mark = str, comments = str }, "element_id");
                Edit("export_selected_element", "Export a selected wall, opening, stair, concrete member or rebar. For an edit then export request, pass the edit_receipt returned by the edit. Revit can clear selection after a stair edit. JSON gives dimensions; PDF or DWG exports the isolated 3D view with a JSON report.",
                    new { document_id = str, request_id = str, element_id = str,
                        format = new { type = "string", @enum = new[] { "JSON", "PDF", "DWG" } }, edit_receipt = str }, "element_id", "format");
            }
            if (toolset >= 5)
            {
                Add("add_selected_stair_railings", "For requests such as add railings to this stair, use the actual current Revit selection. Select one stairs element, run or landing. Pass an empty railing type ID to use the project default. Returns hosted railing IDs and avoids duplicates.", "document_id", "request_id", "railing_type_id");
                var opening = new { document_id = str, request_id = str, name = str, width_m = num, height_m = num, thickness_m = num };
                Workflow("create_door_family", "Create a wall-hosted single solid leaf door RFA with adjustable Width, Height and Leaf Thickness. Uses the loaded Revit metric Door template. Dimensions in metres.", opening);
                Workflow("create_window_family", "Create a wall-hosted fixed glazing window RFA with adjustable Width, Height and Glazing Thickness. Uses the Revit metric Window template. Dimensions in metres.", opening);
                Workflow("create_switchback_stair", "Create a U-shaped stair with two straight runs, a rectangular landing, and railings of a loaded railing type. Use an empty railing type ID only when the user explicitly wants the stair without railings. Dimensions and insertion point in metres.",
                    new { document_id = str, request_id = str, base_level_id = str, top_level_id = str, x_m = num, y_m = num,
                        width_m = num, direction_degrees = num, landing_depth_m = num, railing_type_id = str });
                var inventory = new { document_id = str, offset = new { type = "integer" },
                    scope = new { type = "string", @enum = new[] { "instances", "types", "active_view" } } };
                foreach (var category in ArchiTec.RevitContracts.ProjectInventory.Categories.Keys)
                    Workflow("inventory_" + category, "Inventory " + category.Replace('_', ' ') +
                        " in this Revit project, by active view, instances or types. Use offset 0 first.", inventory);
            }
            Workflow("create_parametric_family", "Create and verify a rectangular Generic Model RFA with adjustable Width, Depth and Height and two family types. Dimensions in metres.",
                new { document_id = str, request_id = str, name = str, width_m = num, depth_m = num, height_m = num });
            Workflow("create_wall_section_sheet", "Cut a perpendicular section through a straight wall at its midpoint, create a titled sheet, place the view and export the sheet to PDF. Find the title-block type first. Scale is an integer denominator.",
                new { document_id = str, request_id = str, wall_id = str, title_block_type_id = str, sheet_name = str, sheet_number = str, scale = new { type = "integer" } });
            Workflow("place_hosted_opening", "Place a loaded door or window type on a wall from 0 to 1 along its location curve. Sill in metres above the wall base level; use zero for doors.",
                new { document_id = str, request_id = str, wall_id = str, type_id = str, along_wall = num, sill_m = num });
            Workflow("create_straight_stair", "Create a native straight single-run stair between two project levels. Start XY and width in metres. Direction is counterclockwise in degrees from positive X.",
                new { document_id = str, request_id = str, base_level_id = str, top_level_id = str, x_m = num, y_m = num, width_m = num, direction_degrees = num });
            Add("inspect_wall_layers", "Inspect a wall or wall type and return its layer indexes, thicknesses and materials.", "document_id", "wall_or_type_id");
            Workflow("duplicate_wall_type", "Duplicate a basic wall type and set the thickness of one inspected layer in metres. Pass a wall ID to apply the new type to that wall, or an empty string to leave it unassigned.",
                new { document_id = str, request_id = str, wall_or_type_id = str, new_name = str, layer_index = new { type = "integer" }, thickness_m = num, apply_to_wall_id = str });
            Add("list_project_views", "Find project views and sheets by name, including active and open view tabs.", "document_id", "query");
            Add("focus_element", "Zoom to and select a model element so Revit shows its properties.", "document_id", "request_id", "element_id");
            Add("load_family_rfa", "Load a local RFA in the current project and return its family and type IDs.", "document_id", "request_id", "rfa");
            Workflow("create_level", "Create a named level at an elevation in metres.", new { document_id = str, request_id = str, name = str, elevation_m = num });
            Workflow("create_grid", "Create a named straight grid along two XY points in metres.", new { document_id = str, request_id = str, name = str, x1_m = num, y1_m = num, x2_m = num, y2_m = num });
            Add("export_ifc", "Export the active Revit project to IFC and return the file path.", "document_id", "request_id");
            Workflow("run_dynamo_with_inputs", "Run a Dynamo graph with several published Number, String or Boolean input overrides. Inspect the graph first. Use input IDs from the graph and string values. Original graph stays intact.",
                new { document_id = str, request_id = str, graph = str, inputs = new { type = "object", additionalProperties = str } });
        }
        return tools;
    }

    public async Task<JsonNode> Call(string host, string name, JsonNode args)
    {
        if(Route(host)=="Scene connector")return await SceneHost.Call(host,name,args);
        if(Route(host)=="Archicad JSON")return await archicad.Call(host,name,args);
        if(Route(host)=="Windows automation")return WindowsAutomation.Call(host,name,args);
        if(RhinoFamily(host))return await RhinoNative.Request(host,name,args);
        if(!RevitFamily(host))throw new IOException("No native connector is available for this edition.");
        return await CallRevit(host,name,args);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window,out int processId);
    [DllImport("user32.dll")]
    private static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window,uint command);

    private static Process? FrontmostRevit(Process[] sessions)
    {
        GetWindowThreadProcessId(GetForegroundWindow(),out var foreground);
        var active = sessions.FirstOrDefault(process => process.Id == foreground);
        if (active != null || sessions.Length < 2) return active;
        var handles = new Dictionary<IntPtr,Process>();
        foreach (var process in sessions) {
            try {
                var handle = process.MainWindowHandle;
                if (handle != IntPtr.Zero) handles[handle] = process;
            }catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        var visited = new HashSet<IntPtr>();
        const uint nextWindow = 2;
        for (var window = GetTopWindow(IntPtr.Zero); window != IntPtr.Zero && visited.Add(window); window = GetWindow(window,nextWindow))
            if (handles.TryGetValue(window,out var process)) return process;
        return null;
    }

    private static string? RevitVersion(Process process)
    {
        try {
            var file = process.MainModule?.FileName;
            if (file == null) return null;
            var apiMajor = FileVersionInfo.GetVersionInfo(file).FileMajorPart;
            return apiMajor >= 20 && apiMajor < 100 ? (2000 + apiMajor).ToString() : null;
        }catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException){return null;}
    }

    private async Task<JsonNode> CallRevit(string host,string name,JsonNode args)
    {
        var target = host.Split(" · ",2);
        var version = target.Length == 2 && target[1] != "Automatic" ? target[1] : null;
        var readContext = name is "get_context" or "get_status";
        var processes = Process.GetProcessesByName("Revit");
        try
        {
            var sessions = processes.Where(process => version == null || RevitVersion(process) == version).ToArray();
            if (sessions.Length == 0) throw new IOException($"Open {host} with a Studio bridge and a project view.");
            var document = (string?)args["document_id"];
            if (document != null && revitDocuments.TryGetValue(document,out int owner)) {
                if (!sessions.Any(process => process.Id == owner)) throw new IOException("The Revit session for this document has closed. Refresh the project context.");
                return await SendRevit(owner,name,args);
            }
            revitSessions.TryGetValue(host,out var previous);
            var preferred = FrontmostRevit(sessions) ?? sessions.FirstOrDefault(process => process.Id == previous);
            if (preferred != null || sessions.Length == 1) {
                var pid = (preferred ?? sessions[0]).Id;
                var result = await SendRevit(pid,name,args);
                RememberRevit(host,pid,result);
                return result;
            }
            if (!readContext) throw new IOException("Select the Revit project and refresh its context before sending this operation.");

            var replies = await Task.WhenAll(sessions.Select(async process => {
                try { return (Pid:process.Id, Result:await SendRevit(process.Id,name,args)); }
                catch (IOException) { return (Pid:process.Id, Result:(JsonNode?)null); }
            }));
            var ready = replies.Where(reply => reply.Result != null && (bool?)reply.Result["isError"] != true).ToArray();
            if (ready.Length > 1) throw new IOException("Several Revit projects are connected. Bring the intended Revit window forward or select its edition.");
            if (ready.Length == 0) return replies.FirstOrDefault(reply => reply.Result != null).Result
                ?? throw new IOException($"No active Studio bridge responded in {host}. Install the bridge for its runtime and reopen Revit.");
            RememberRevit(host,ready[0].Pid,ready[0].Result!);
            return ready[0].Result!;
        }
        finally { foreach (var p in processes) p.Dispose(); }
    }

    private void RememberRevit(string host,int process,JsonNode reply)
    {
        if ((bool?)reply["isError"] == true) return;
        if (JsonNode.Parse(Wire.Describe(reply)) is JsonObject obj && (string?)obj["document_id"] is { Length: >0 } document)
        {
            revitSessions[host] = process;
            revitDocuments[document] = process;
        }
    }

    private static async Task<JsonNode> SendRevit(int process,string name,JsonNode args)
    {
        using var pipe = new NamedPipeClientStream(".", "AIArchiTec.Revit." + process, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(2500); }
        catch (TimeoutException ex) { throw new IOException("The Revit bridge did not accept the connection. Check its installation and reopen Revit.",ex); }
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { name, arguments = args }));
        var timeout = name is "get_status" or "get_context" ? TimeSpan.FromSeconds(8) : name is "run_dynamo_graph" or "run_dynamo_with_inputs" ? TimeSpan.FromMinutes(11) : TimeSpan.FromSeconds(45);
        string reply;
        try { reply = await reader.ReadLineAsync().WaitAsync(timeout) ?? throw new IOException("Revit did not return a receipt."); }
        catch (TimeoutException ex) { throw new IOException("Revit did not answer in time. Finish its active command and check the connection again.",ex); }
        var result = JsonNode.Parse(reply);
        return (string?)result?["error"] is { } error ? Wire.Text(error,true) : Wire.Text(reply);
    }

    public void Dispose()
    {
        archicad.Dispose();archicad=new();
        revitDocuments.Clear();
        revitSessions.Clear();
    }
}
