using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace Studio;
internal static class SceneHost
{
    static string ProcessName(string host)=>host=="3ds Max"?"3dsmax":host;

    internal static bool MatchesEdition(string? requested, string version)
    {
        if (requested is null or "Automatic") return true;
        var prefix = requested.EndsWith(".x", StringComparison.Ordinal) ? requested[..^2] : requested;
        return version == prefix || version.StartsWith(prefix + ".", StringComparison.Ordinal);
    }

    internal static bool Supports(string host)=>host.Split(" · ")[0] is "Blender" or "SketchUp" or "3ds Max" or "FreeCAD" or "Maya";
    internal static JsonArray Tools(string host)
    {
        var point=new{type="array",minItems=3,maxItems=3,items=new{type="number"}};
        var tools=new JsonArray(Wire.Node(new{name="get_context",description="Read scene, units, session and selection.",inputSchema=new{type="object",properties=new{},additionalProperties=false}}),
            Wire.Node(new{name="create_mesh",description="Create one editable mesh from indexed triangles in host units. Supply a stable UUID for retries.",inputSchema=new{type="object",properties=new{document_id=new{type="string"},request_id=new{type="string",format="uuid"},name=new{type="string"},vertices=new{type="array",items=point},faces=new{type="array",items=new{type="array",minItems=3,maxItems=3,items=new{type="integer"}}}},required=new[]{"document_id","request_id","name","vertices","faces"}}}));
        if(host.Split(" · ")[0] is "3ds Max" or "SketchUp"){
            foreach(var action in new[]{"save_copy","export_obj","render_png"}){
                tools.Add(Wire.Node(new{name=action,description=action=="render_png"?"Write a PNG of the active view (3ds Max renders; SketchUp captures viewport).":"Write a new project copy or OBJ file. Returns its absolute path.",inputSchema=new{type="object",properties=new{document_id=new{type="string"},request_id=new{type="string",format="uuid"}},required=new[]{"document_id","request_id"},additionalProperties=false}}));
            }
        }
        return tools;
    }
    internal static async Task<JsonNode> Call(string target,string command,JsonNode args,int? preferredProcessId=null)
    {
        if(!Tools(target).Any(tool=>(string?)tool!["name"]==command))throw new IOException("Unknown scene tool.");
        var parts=target.Split(" · ");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AIArchiTec","Sessions",parts[0]);
        var dirs=Directory.Exists(root)?Directory.GetDirectories(root):[];
        var live=new List<(int Pid,string Directory)>();
        foreach(var dir in dirs){
            try{
                var metaPath=Path.Combine(dir,"host.json");
                var meta=JsonNode.Parse(File.ReadAllText(metaPath)) as JsonObject;
                if(meta?["version"] is not JsonValue versionValue || meta["pid"] is not JsonValue pidValue || !pidValue.TryGetValue<int>(out int pid))continue;
                if(!int.TryParse(Path.GetFileName(dir),out int directoryPid) || directoryPid!=pid)continue;
                var version=versionValue.ToString();
                if(!MatchesEdition(parts.ElementAtOrDefault(1), version))continue;
                using var process=Process.GetProcessById(pid);
                if(!process.HasExited && process.ProcessName.Equals(ProcessName(parts[0]),StringComparison.OrdinalIgnoreCase) &&
                    File.GetLastWriteTimeUtc(metaPath)>=process.StartTime.ToUniversalTime().AddSeconds(-1) &&
                    (DateTime.UtcNow-File.GetLastWriteTimeUtc(Path.Combine(dir,"heartbeat"))).TotalSeconds<12)live.Add((pid,dir));
            }catch(Exception e) when(e is IOException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException or FormatException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){}
        }
        if (live.Count == 0) throw new IOException(parts[0] switch
        {
            "Blender" => "No matching Blender session. Open Blender from Studio or run StudioScene.py in the open file’s Text Editor, then check again.",
            "SketchUp" => "No matching SketchUp session. Install the bridge for the selected edition, restart SketchUp and check Extension Manager for a blocked plug-in.",
            "3ds Max" => "No matching 3ds Max session. Install the bridge for the selected edition and restart Max. Check the MAXScript Listener for startup errors.",
            _ => $"No active {parts[0]} bridge. Open the application from Studio, then open a model."
        });
        if(command!="get_context" && (parts[0] is "SketchUp" or "3ds Max" or "Blender") &&
            args["document_id"] is JsonValue doc && doc.TryGetValue<string>(out string? document) &&
            int.TryParse(document?.Split(':',2)[0],out int documentPid))
            preferredProcessId=documentPid;
        var selected=preferredProcessId is int requestedPid?live.Find(item=>item.Pid==requestedPid):default;
        if(preferredProcessId.HasValue && selected.Pid==0)throw new IOException("The original design session is unavailable. Inspect the active document again.");
        if(selected.Pid==0 && live.Count==1)selected=live[0];
        if(selected.Pid==0){
            var processes=Process.GetProcessesByName(ProcessName(parts[0]));
            try {
                int? frontmost=HostWindows.Frontmost(processes.Where(p=>live.Any(item=>item.Pid==p.Id)));
                selected=live.Find(item=>item.Pid==frontmost);
            }
            finally { foreach(var process in processes) process.Dispose(); }
        }
        if(selected.Pid==0)throw new IOException($"Multiple {parts[0]} sessions are connected. Select a version or keep one matching session open.");
        var path=Path.Combine(selected.Directory,Guid.NewGuid().ToString("N"));
        var request=Wire.Node(new{command,args,expires=DateTimeOffset.UtcNow.AddSeconds(20).ToUnixTimeSeconds()}).ToJsonString();
        if(System.Text.Encoding.UTF8.GetByteCount(request)>2_000_000)throw new IOException("Mesh request exceeds 2 MB.");
        try{
            await File.WriteAllTextAsync(path+".tmp",request);
            File.Move(path+".tmp",path+".req");
            for(int i=0;i<(command=="render_png"?1500:command=="get_context"?30:120);i++){
                if(File.Exists(path+".out")){
                    var result=JsonNode.Parse(await File.ReadAllTextAsync(path+".out")) as JsonObject
                        ?? throw new IOException("The connector returned an invalid scene response.");
                    if(result["error"] is JsonValue error) return Wire.Text(error.ToString(),true);
                    if(command=="get_context")result["process_id"]=selected.Pid;
                    return Wire.Text(result.ToJsonString());
                }
                await Task.Delay(200);
            }
            throw new IOException(command=="get_context"
                ?$"{parts[0]} opened a bridge but did not answer. Close any host dialogs or update the connector, then try again."
                :"Host timed out. Inspect the scene before retrying.");
        }finally{
            foreach(var ext in new[]{".tmp",".req",".out"})
                try{File.Delete(path+ext);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
