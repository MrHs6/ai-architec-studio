using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArchiTec.Core;
using ArchiTec.RhinoPlugin;
using Rhino;
using Rhino.FileIO;
using Rhino.PlugIns;

[assembly: Guid("956592df-8071-47ac-9420-5e79e6bace8d")]
namespace Studio.Native;

public sealed class DesktopConnector : PlugIn
{
    readonly CancellationTokenSource lifetime=new();
    readonly McpOperationLedger receipts=new();
    readonly Dictionary<uint,List<Guid>> recent=new();
    readonly string statusPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AIArchiTec","HostContext","Rhino",Environment.ProcessId+".json");
    static readonly string ConnectorVersion=typeof(DesktopConnector).Assembly.GetName().Version!.ToString(3);
    long nextStatusUpdate;
    string? lastStatus;
    static readonly HashSet<string> Supported = ["get_context","get_objects","get_capabilities","execute_plan","get_plan_status","get_grasshopper_context","search_grasshopper_components","read_grasshopper_output","get_viewport_image","set_view","search_rhino_commands","open_rhino_command"];
    static readonly string[] ExportFormats = ["3dm","obj","stl","dwg","dxf","step","iges"];
    static object FileTool(string name,string description,string[] formats)=>new {
        name,description,inputSchema=new {type="object",properties=new {
            document_id=new {type="integer"},format=new {type="string", @enum=formats},
            request_id=new {type="string",format="uuid"}},required=new[]{"document_id","format","request_id"},additionalProperties=false}};
    static readonly object[] FileTools=[
        FileTool("export_document","Write a new file from the current document. Other formats require the exporter installed in Rhino. Use 3dm for a native copy. Report only verified output paths.",ExportFormats),
        FileTool("new_document","Create and open a new empty 3dm document when requested. Read its new context before modeling.",["3dm"]),
        new {name="export_grasshopper",description="Save a .gh copy of the active Grasshopper definition. Read context for its definition ID first. Return the file path.",
            inputSchema=new {type="object",properties=new {document_id=new {type="integer"},definition_id=new {type="integer"},request_id=new {type="string",format="uuid"}},
                required=new[]{"document_id","definition_id","request_id"},additionalProperties=false}}];
    public override PlugInLoadTime LoadTime=>PlugInLoadTime.AtStartup;
    protected override LoadReturnCode OnLoad(ref string errorMessage)
    {
        RhinoApp.Idle+=UpdateStatus;
        _=Task.Run(()=>Listen(lifetime.Token));
        return LoadReturnCode.Success;
    }
    protected override void OnShutdown()
    {
        RhinoApp.Idle-=UpdateStatus;
        lifetime.Cancel();
        try { File.Delete(statusPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.WriteLine(ex.Message); }
    }

    static string? DocumentName(RhinoDoc? doc) => doc is null ? null : string.IsNullOrWhiteSpace(doc.Name) ? "Untitled" : doc.Name;

    void UpdateStatus(object? sender, EventArgs e)
    {
        var now=Environment.TickCount64;
        if(now<nextStatusUpdate)return;
        nextStatusUpdate=now+500;
        try
        {
            var doc=RhinoDoc.ActiveDoc;
            var snapshot=JsonSerializer.Serialize(new {
                schema=1,pid=Environment.ProcessId,edition=RhinoApp.ExeVersion.ToString(),connectorVersion=ConnectorVersion,
                document_id=doc?.RuntimeSerialNumber,document=DocumentName(doc),file=doc?.Path,
                view=doc?.Views.ActiveView?.ActiveViewport.Name,graph=GrasshopperHost.ActiveDocument()
            });
            if(snapshot==lastStatus && File.Exists(statusPath))return;
            Directory.CreateDirectory(Path.GetDirectoryName(statusPath)!);
            var pending=statusPath+".tmp";
            File.WriteAllText(pending,snapshot);
            File.Move(pending,statusPath,true);
            lastStatus=snapshot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Studio can still request live context while the status file is unavailable.
            Trace.WriteLine("Studio native status: "+ex.Message);
        }
    }

    async Task Listen(CancellationToken stop)
    {
        string name="AIArchiTec.Studio.Rhino."+Environment.ProcessId;
        while(!stop.IsCancellationRequested){
            try{
                using var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(TimeSpan.FromSeconds(85));
                using var reader=new StreamReader(pipe,Encoding.UTF8,false,1024,true);
                using var writer=new StreamWriter(pipe,new UTF8Encoding(false),1024,true){AutoFlush=true};
                using var doc=JsonDocument.Parse(await reader.ReadLineAsync(deadline.Token)??"null");
                string operation=doc.RootElement.GetProperty("operation").GetString()??"";
                var args=doc.RootElement.GetProperty("args").Clone();
                object reply;
                try{
                    object result;
                    if(operation=="catalog")result=McpCatalog.Definitions.EnumerateArray().Where(t=>Supported.Contains(t.GetProperty("name").GetString()!)).Cast<object>().Concat(FileTools).Concat(RegisteredCommands.Tools).Concat(PresentationTools.Tools).ToArray();
                    else{
                        if(!Supported.Contains(operation) && !PresentationTools.Handles(operation) &&
                            operation is not ("export_document" or "new_document" or "export_grasshopper" or "inspect_cad_reference" or "import_autocad_plan"))
                            throw new ArgumentException("Unsupported native operation.");
                        var task=new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                        var token=deadline.Token;
                        if(operation=="get_rhino_render_status")
                            task.TrySetResult(RenderJobs.Status(args.GetProperty("request_id").GetGuid()));
                        else RhinoApp.InvokeOnUiThread((Action)(()=>{
                            try{token.ThrowIfCancellationRequested();task.TrySetResult(Dispatch(operation,args,token));}
                            catch(Exception ex){task.TrySetException(ex);}
                        }));
                        var native=await task.Task.WaitAsync(token);
                        result=native is McpImage image
                            ? new { content=new object[]{new {type="image",data=image.Data,mimeType=image.MimeType},new {type="text",text=JsonSerializer.Serialize(image.Metadata,Wire.Json)}},isError=false }
                            : new {content=new object[]{new {type="text",text=JsonSerializer.Serialize(native,Wire.Json)}}, isError=false};
                    }
                    reply=new {result};
                }catch(Exception ex){reply=new {error=ex.Message};}
                await writer.WriteLineAsync(JsonSerializer.Serialize(reply));
            }catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
            catch(Exception ex){Trace.WriteLine("Studio native connector: "+ex.GetType().Name);await Task.Delay(150);}
        }
    }
    object Dispatch(string op,JsonElement args,CancellationToken token)
    {
        if(op=="get_capabilities")return McpCatalog.Capabilities;
        if(op=="inspect_cad_reference")return CadReference.Inspect(args);
        if(op=="get_plan_status")return receipts.Get(args.GetProperty("request_id").GetString()!);
        var doc=RhinoDoc.ActiveDoc??throw new InvalidOperationException("Open a document in Rhino.");
        uint id=doc.RuntimeSerialNumber;
        if(!recent.TryGetValue(id,out var ids))recent[id]=ids=new List<Guid>();
        if(op=="get_context")
        {
            var context=JsonSerializer.SerializeToNode(ContextReader.Read(doc,ids),Wire.Json)!.AsObject();
            context["document_name"]=DocumentName(doc);
            context["file"]=doc.Path;
            context["view"]=doc.Views.ActiveView?.ActiveViewport.Name;
            context["edition"]=RhinoApp.ExeVersion.ToString();
            context["pid"]=Environment.ProcessId;
            context["graph"]=JsonSerializer.SerializeToNode(GrasshopperHost.ActiveDocument());
            context["sheets"]=JsonSerializer.SerializeToNode(PresentationTools.ListSheets(doc));
            return context;
        }
        if(args.GetProperty("document_id").GetUInt32()!=id)throw new InvalidOperationException("Active document changed. Inspect it again.");
        if(op=="import_autocad_plan")return CadReference.Transfer(doc,args,token);
        if(PresentationTools.Handles(op))return PresentationTools.Run(op,doc,args,ExportPath);
        switch(op){
            case "new_document":
            case "export_document":
            {
                var format=args.GetProperty("format").GetString();
                if(format is null || !ExportFormats.Contains(format) || (op=="new_document" && format!="3dm"))throw new ArgumentException("Unsupported file format.");
                var fileId=Guid.Parse(args.GetProperty("request_id").GetString()!);
                string path=ExportPath(fileId,format);
                if(op=="new_document"){
                    if(doc.Modified)throw new InvalidOperationException("Save changes in the active document before switching to a new model.");
                    using(var blank=RhinoDoc.CreateHeadless(null)){
                        if(!blank.Write3dmFile(path,new Rhino.FileIO.FileWriteOptions()))throw new IOException("Could not create the model.");
                    }
                    if(!RhinoDoc.OpenFile(path) || RhinoDoc.ActiveDoc is not {} opened || !string.Equals(opened.Path,path,StringComparison.OrdinalIgnoreCase))throw new IOException("Created "+path+" but Rhino could not open it.");
                    return new {path,document_id=opened.RuntimeSerialNumber};
                }
                using var writeOptions=new FileWriteOptions{SuppressDialogBoxes=true,SuppressAllInput=true,UpdateDocumentPath=false};
                bool saved=format switch
                {
                    "3dm"=>doc.Write3dmFile(path,writeOptions),
                    "step"=>FileStp.Write(path,doc,new FileStpWriteOptions()),
                    "iges"=>FileIgs.Write(path,doc,new FileIgsWriteOptions()),
                    "dwg" or "dxf"=>FileDwg.Write(path,doc,new FileDwgWriteOptions()),
                    "stl"=>FileStl.Write(path,doc,new FileStlWriteOptions()),
                    _=>FileObj.Write(path,doc,new FileObjWriteOptions(writeOptions){MeshParameters=Rhino.Geometry.MeshingParameters.Default})==WriteFileResult.Success
                };
                if(!saved || !File.Exists(path) || new FileInfo(path).Length==0)
                    throw new IOException("Rhino did not write the export. Check the installed exporter and the document geometry.");
                return new {path,document_id=id,bytes=new FileInfo(path).Length};
            }
            case "get_objects":return McpDocumentTools.Inspect(doc,args);
            case "get_viewport_image":return McpDocumentTools.Capture(doc);
            case "set_view":return McpDocumentTools.Frame(doc,args,ids);
            case "get_grasshopper_context":return GrasshopperHost.Context(id);
            case "read_grasshopper_output":return GrasshopperHost.ReadOutput(args.GetProperty("definition_id").GetUInt64(),args.GetProperty("node_id").GetGuid(),
                args.GetProperty("output").GetInt32(),args.TryGetProperty("offset",out var branchOffset)?branchOffset.GetInt32():0);
            case "export_grasshopper":
                return GrasshopperHost.Export(id,args.GetProperty("definition_id").GetUInt64(),
                    ExportPath(Guid.Parse(args.GetProperty("request_id").GetString()!),"gh"));
            case "search_rhino_commands":return RegisteredCommands.Search(args);
            case "open_rhino_command":return RegisteredCommands.Open(doc,args.GetProperty("command").GetString()??"");
            case "search_grasshopper_components":return GrasshopperHost.Search(args.GetProperty("query").GetString()!,args.TryGetProperty("limit",out var limit)?limit.GetInt32():20,
                args.TryGetProperty("offset",out var offset)?offset.GetInt32():0,args.TryGetProperty("include_installed",out var installed)&&installed.GetBoolean());
            case "execute_plan":
                var plan=Wire.Read<ActionPlan>(args.GetProperty("plan").GetRawText());
                string request=args.GetProperty("request_id").GetString()!;
                if(!receipts.Begin(request,id,plan,out var receipt))return receipt;
                try{
                    using var prepared=GeometryEngine.Prepare(doc,plan);
                    var report=GeometryEngine.ApplyCancellable(doc,prepared,token);
                    ids.Clear();ids.AddRange(report.Created.Concat(report.Modified).Distinct());
                    receipt=new {status="applied",request_id=request,document_id=id,report.Created,report.Modified,report.UndoSerial,report.Properties,report.Grasshopper};
                    receipts.Complete(request,receipt);return receipt;
                }catch(Exception ex){receipts.Complete(request,new {status="failed",message=ex.Message});throw;}
            default:throw new ArgumentException("Unsupported native operation.");
        }
    }

    static string ExportPath(Guid id,string format)
    {
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"AI Archi-Tec Studio","Exports");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,id.ToString("D")+"."+format);
        if(File.Exists(path))throw new IOException("This output already exists. Check "+path);
        return path;
    }
}
