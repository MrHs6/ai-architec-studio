using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
#if NETFRAMEWORK
using System.Security.AccessControl;
using System.Security.Principal;
#endif
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace ArchiTec.Revit;

public sealed partial class DesktopConnection : IExternalApplication, IExternalEventHandler
{
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<string, Session> sessions = new(StringComparer.OrdinalIgnoreCase);
    private static string DocumentKey(Document doc) => doc.CreationGUID + "|" + (doc.PathName.Length == 0 ? doc.Title : doc.PathName);
    private sealed class Session
    {
        public readonly string Id = Guid.NewGuid().ToString();
        public readonly Dictionary<Guid, (string Payload, object Receipt)> Completed = new();
    }
    private sealed class Request(JsonElement body)
    {
        public readonly JsonElement Body = body;
        public readonly TaskCompletionSource<string> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private static readonly int ProcessId = GetProcessId();
    private static readonly string ContextPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AIArchiTec", "HostContext", "Revit", ProcessId + ".json");
    private string? lastContext;
    private ExternalEvent signal = null!;
    private Request? pending;

    private static int GetProcessId()
    {
        using var process = Process.GetCurrentProcess();
        return process.Id;
    }

    private static NamedPipeServerStream OpenPipe()
    {
        var name = "AIArchiTec.Revit." + ProcessId;
#if NETFRAMEWORK
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, security);
#else
        return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
#endif
    }

    public Result OnStartup(UIControlledApplication application)
    {
        StudioCommand.Register(application);
        signal = ExternalEvent.Create(this);
        application.ControlledApplication.DocumentClosing += ForgetDocument;
        application.Idling += PublishActiveContext;
        _ = Task.Run(Listen);
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        application.ControlledApplication.DocumentClosing -= ForgetDocument;
        application.Idling -= PublishActiveContext;
        stop.Cancel();
        signal.Dispose();
        WriteContext(null);
        return Result.Succeeded;
    }

    public string GetName() => "AI Archi-Tec Desktop";
    private void ForgetDocument(object? sender, Autodesk.Revit.DB.Events.DocumentClosingEventArgs args) =>
        sessions.Remove(DocumentKey(args.Document));

    private void PublishActiveContext(object? sender, IdlingEventArgs args)
    {
        if (sender is not UIApplication app) return;
        var ui = app.ActiveUIDocument;
        var view = ui?.ActiveView;
        var payload = view == null ? null : JsonSerializer.Serialize(new
        {
            schema = 1,
            pid = ProcessId,
            edition = app.Application.VersionNumber,
            document = ui!.Document.Title,
            file = ui.Document.PathName,
            view = view.Name
        });
        if (payload != lastContext || (payload == null && File.Exists(ContextPath))) WriteContext(payload);
    }

    private void WriteContext(string? value)
    {
        try
        {
            if (value == null) File.Delete(ContextPath);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ContextPath)!);
                var temp = ContextPath + ".tmp";
                try
                {
                    File.WriteAllText(temp,value);
                    if (File.Exists(ContextPath)) File.Replace(temp,ContextPath,null);
                    else File.Move(temp,ContextPath);
                }
                finally { File.Delete(temp); }
            }
            lastContext = value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task Listen()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = OpenPipe();
                using var closeOnStop = stop.Token.Register(pipe.Dispose);
                await pipe.WaitForConnectionAsync();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
                using var closeOnTimeout = timeout.Token.Register(pipe.Dispose);
                var line = await reader.ReadLineAsync();
                if (line == null || line.Length > 65536) continue;
                var request = new Request(JsonSerializer.Deserialize<JsonElement>(line));
                if (request.Body.ValueKind != JsonValueKind.Object || !request.Body.TryGetProperty("name",out var tool) ||
                    tool.ValueKind != JsonValueKind.String) continue;
                if (tool.GetString() is "run_dynamo_graph" or "run_dynamo_with_inputs") timeout.CancelAfter(TimeSpan.FromMinutes(10));
                if (tool.GetString() is "get_status" or "get_context")
                    timeout.CancelAfter(TimeSpan.FromSeconds(7));
                using var cancelReply = timeout.Token.Register(() => request.Reply.TrySetCanceled());
                Interlocked.Exchange(ref pending, request);
                try
                {
                    var state = signal.Raise();
                    if (state is ExternalEventRequest.Accepted or ExternalEventRequest.Pending)
                        await writer.WriteLineAsync(await request.Reply.Task);
                    else
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new { error = "Revit is busy. Finish the active command and check the connection again.", code = "host_busy" }));
                }
                finally { Interlocked.CompareExchange(ref pending, null, request); }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or JsonException or UnauthorizedAccessException)
            {
                if (!stop.IsCancellationRequested) await Task.Delay(100);
            }
        }
    }

    public void Execute(UIApplication app)
    {
        var request = Interlocked.Exchange(ref pending, null);
        if (request == null || request.Reply.Task.IsCanceled) return;
        try { request.Reply.TrySetResult(JsonSerializer.Serialize(Run(app, request.Body))); }
        catch (Exception ex) { request.Reply.TrySetResult(JsonSerializer.Serialize(new { error = ex.Message })); }
    }

    private object Run(UIApplication app, JsonElement body)
    {
        var tool = body.GetProperty("name").GetString();
        var ui = app.ActiveUIDocument;
        if (ui == null || ui.ActiveView == null)
            return new { error = "Switch to a project view in this Revit window and check the connection again.", code = "document_unavailable" };
        var doc = ui.Document;
        var documentKey = DocumentKey(doc);
        if (!sessions.TryGetValue(documentKey, out var session)) sessions.Add(documentKey, session = new Session());
        if (tool == "get_status")
            return new { document_id = session.Id, document = doc.Title, view = ui.ActiveView.Name,
                version = app.Application.VersionNumber, process_id = ProcessId, studio_toolset = 7 };
        if (tool == "get_context") return InspectProject(app, ui, session);
        var args = body.GetProperty("arguments");
        if (args.GetProperty("document_id").GetString() != session.Id) throw new InvalidOperationException("Active document changed. Refresh context.");
        if(tool=="list_dynamo_graphs" || tool=="inspect_dynamo_graph")
            return DynamoGraphs(app.Application.VersionNumber,tool,args);
        if (tool == "list_project_views") return ListProjectViews(ui, args);
        if (tool == "inspect_wall_layers") return InspectWallLayers(doc, ResolveWallType(doc, Text(args, "wall_or_type_id")));
        if (tool != null && tool.StartsWith("inventory_", StringComparison.Ordinal) &&
            ArchiTec.RevitContracts.ProjectInventory.Categories.TryGetValue(tool.Substring(10), out var category))
            return Inventory(doc, tool.Substring(10), category, args);
        if (tool == "inspect_live_selection") return SelectedDetails(SelectedTarget(ui, args));
        if (tool == "list_mep_types") return ServiceTypes(doc, args);
        if (tool == "inspect_selected_reinforcement") return InspectReinforcement(ui);
        if (tool == "inspect_selected_family") return InspectSelectedFamily(ui, args);
        Wall wall;
        if (tool == "inspect_wall") return WallInfo((Wall)doc.GetElement(args.GetProperty("wall_id").GetString()));
        if (tool == "find_commands" || tool == "find_elements" || tool == "inspect_parameters")
            return InspectNative(doc, args, tool);
        if (tool is not ("reinforce_selected_frame" or "reinforce_selected_slab" or "export_reinforcement_drawings" or "create_duct_segment" or "create_pipe_segment" or "create_conduit_segment" or "create_cable_tray_segment" or "create_concrete_slab" or "create_concrete_beam" or "create_concrete_column" or "add_selected_straight_rebar" or "create_rebar_bar_type" or "create_shape_family" or "revise_selected_family" or "edit_selected_wall" or "edit_selected_opening" or "edit_selected_stair" or "export_selected_element" or "add_selected_stair_railings" or "create_door_family" or "create_window_family" or "create_switchback_stair" or "duplicate_wall_type" or "focus_element" or "load_family_rfa" or "create_level" or "create_grid" or "create_parametric_family" or "create_wall_section_sheet" or "place_hosted_opening" or "run_dynamo_with_inputs" or "create_straight_stair" or "export_ifc") && tool != "run_dynamo_graph" && tool != "activate_view" && tool != "create_floor" && tool != "prepare_dynamo_graph" && tool != "extrude_footprint" && tool != "open_command" && tool != "export_view" && tool != "set_parameter" && tool != "create_wall" && tool != "set_wall_height" && tool != "create_model_line" && tool != "save_project") throw new ArgumentException("Unknown operation.");
        var key = args.GetProperty("request_id").GetGuid();
        var payload = body.GetRawText();
        if (session.Completed.TryGetValue(key, out var previous))
            return previous.Payload == payload ? previous.Receipt : throw new ArgumentException("Request ID already used.");
        if (tool is "reinforce_selected_frame" or "reinforce_selected_slab" or "export_reinforcement_drawings" or "create_duct_segment" or "create_pipe_segment" or "create_conduit_segment" or "create_cable_tray_segment" or "create_concrete_slab" or "create_concrete_beam" or "create_concrete_column" or "add_selected_straight_rebar" or "create_rebar_bar_type" or "create_shape_family" or "revise_selected_family" or "edit_selected_wall" or "edit_selected_opening" or "edit_selected_stair" or "export_selected_element" or "add_selected_stair_railings" or "create_door_family" or "create_window_family" or "create_switchback_stair" or "duplicate_wall_type" or "focus_element" or "load_family_rfa" or "create_level" or "create_grid" or "create_parametric_family" or "create_wall_section_sheet" or "place_hosted_opening" or "run_dynamo_with_inputs" or "create_straight_stair" or "export_ifc" or "run_dynamo_graph" or "activate_view" or "create_floor" or "prepare_dynamo_graph" or "extrude_footprint" or "open_command" or "export_view" or "set_parameter")
        {
            object result;
            try
            {
                if (tool == "export_selected_element")
                {
                    Element? edited = null;
                    if (args.TryGetProperty("edit_receipt", out var receipt))
                    {
                        if (!session.Completed.TryGetValue(receipt.GetGuid(), out var completed))
                            throw new ArgumentException("The selected edit receipt is not available in this document session.");
                        using var previousEdit = JsonDocument.Parse(completed.Payload);
                        var edit = previousEdit.RootElement;
                        if (edit.GetProperty("name").GetString() is not ("edit_selected_wall" or "edit_selected_opening" or "edit_selected_stair") ||
                            Text(edit.GetProperty("arguments"), "element_id") != Text(args, "element_id"))
                            throw new ArgumentException("The edit receipt belongs to a different element.");
                        edited = Resolve(doc, Text(args, "element_id"));
                    }
                    result = ExportSelectedElement(ui, args, edited);
                }
                else result = RunNative(app, doc, args, tool);
            }
            catch (Exception ex) when (tool is "run_dynamo_graph" or "run_dynamo_with_inputs") { result = new { error = ex.GetBaseException().Message }; }
            session.Completed.Add(key, (payload, result));
            return result;
        }
        double Feet(string field) => UnitUtils.ConvertToInternalUnits(args.GetProperty(field).GetDouble(), UnitTypeId.Meters);
        if(tool=="save_project"){
            if(string.IsNullOrEmpty(doc.PathName) || doc.IsReadOnly || doc.IsWorkshared)throw new InvalidOperationException("Choose a named writable local project.");
            doc.Save();
            var saved=new {path=doc.PathName};session.Completed.Add(key,(payload,saved));return saved;
        }
        if(tool=="create_model_line"){
            var level=doc.GetElement(args.GetProperty("level_id").GetString()) as Level ?? throw new ArgumentException("Level not found.");
            var start=new XYZ(Feet("x1_m"),Feet("y1_m"),level.Elevation);
            var end=new XYZ(Feet("x2_m"),Feet("y2_m"),level.Elevation);
            using var lineTx=new Transaction(doc,"AI Archi-Tec · Model line");lineTx.Start();
            var plane=SketchPlane.Create(doc,Plane.CreateByNormalAndOrigin(XYZ.BasisZ,start));
            var curve=doc.Create.NewModelCurve(Line.CreateBound(start,end),plane);
            var receipt=new {element_id=curve.UniqueId};
            if(lineTx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Line transaction failed.");
            session.Completed.Add(key,(payload,receipt));return receipt;
        }
        var height = Feet("height_m");
        if (height <= 0 || height > 10000) throw new ArgumentOutOfRangeException("height_m");
        using var tx = new Transaction(doc, "AI Archi-Tec · Wall");
        tx.Start();
        if (tool == "create_wall")
        {
            var level = (Level)doc.GetElement(args.GetProperty("level_id").GetString());
            var line = Line.CreateBound(new XYZ(Feet("x1_m"), Feet("y1_m"), level.Elevation), new XYZ(Feet("x2_m"), Feet("y2_m"), level.Elevation));
            var type = doc.GetDefaultElementTypeId(ElementTypeGroup.WallType);
            wall = Wall.Create(doc, line, type, level.Id, height, 0, false, false);
        }
        else
        {
            wall = (Wall)doc.GetElement(args.GetProperty("wall_id").GetString());
            var p = wall.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM);
            if (p == null || p.IsReadOnly || !p.Set(height)) throw new ArgumentException("Wall height is constrained.");
        }
        doc.Regenerate();
        var info = WallInfo(wall);
        if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Wall transaction did not commit.");
        session.Completed.Add(key, (payload, info));
        return info;
    }

    private static object InspectProject(UIApplication app, UIDocument ui, Session session)
    {
        const int inspectionLimit = 10000;
        const int selectionLimit = 50;
        var doc = ui.Document;
        using var levels = new FilteredElementCollector(doc);
        using var model = new FilteredElementCollector(doc);
        var categories = model.WhereElementIsNotElementType().WhereElementIsViewIndependent()
            .Select(element => element.Category)
            .Where(category => category?.CategoryType == CategoryType.Model)
            .Take(inspectionLimit + 1).Select(category => category!.Name).ToArray();
        var selection = ui.Selection.GetElementIds();
        var frequentCategories = categories.Take(inspectionLimit).GroupBy(name => name).Select(group => new { name = group.Key, count = group.Count() })
            .OrderByDescending(entry => entry.count).ThenBy(entry => entry.name).Take(20).ToArray();
        return new
        {
            document_id = session.Id,
            document = doc.Title,
            path = doc.PathName,
            view = ui.ActiveView.Name,
            view_type = ui.ActiveView.ViewType.ToString(),
            version = app.Application.VersionNumber,
            process_id = ProcessId,
            model_units = doc.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId().TypeId,
            levels = levels.OfClass(typeof(Level)).Cast<Level>().Take(100)
                .Select(level => new { id = level.UniqueId, name = level.Name, elevation_m = UnitUtils.ConvertFromInternalUnits(level.Elevation, UnitTypeId.Meters) }).ToArray(),
            inspected_model_elements = Math.Min(inspectionLimit, categories.Length),
            model_scan_limited = categories.Length > inspectionLimit,
            frequent_model_categories = frequentCategories,
            selection_count = selection.Count,
            selected = selection.Take(selectionLimit).Select(doc.GetElement).OfType<Element>().Select(InspectElement).ToArray()
        };
    }

    private static object InspectElement(Element element)
    {
        var box = element.get_BoundingBox(null);
        double? Quantity(BuiltInParameter key, ForgeTypeId unit)
        {
            var parameter = element.get_Parameter(key);
            return parameter?.StorageType == StorageType.Double && parameter.HasValue
                ? UnitUtils.ConvertFromInternalUnits(parameter.AsDouble(), unit) : (double?)null;
        }
        double Metres(double value) => UnitUtils.ConvertFromInternalUnits(value, UnitTypeId.Meters);
        var size = box == null ? null : box.Max - box.Min;
        return new
        {
            id = element.UniqueId,
            category = element.Category?.Name,
            name = element.Name,
            bounds_m = size == null ? null : new[] { Metres(size.X), Metres(size.Y), Metres(size.Z) },
            computed_area_m2 = Quantity(BuiltInParameter.HOST_AREA_COMPUTED, UnitTypeId.SquareMeters),
            computed_volume_m3 = Quantity(BuiltInParameter.HOST_VOLUME_COMPUTED, UnitTypeId.CubicMeters)
        };
    }

    private static object WallInfo(Wall wall)
    {
        if (wall == null) throw new ArgumentException("Wall does not exist.");
        var curve = ((LocationCurve)wall.Location).Curve;
        double M(double x) => UnitUtils.ConvertFromInternalUnits(x, UnitTypeId.Meters);
        double[] Point(XYZ p) => new[] { M(p.X), M(p.Y), M(p.Z) };
        return new { wall_id = wall.UniqueId, type = wall.Name, height_m = M(wall.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM).AsDouble()),
            straight = curve is Line, start_m = Point(curve.GetEndPoint(0)), end_m = Point(curve.GetEndPoint(1)) };
    }
}
