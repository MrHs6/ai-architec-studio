using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Studio;
internal static class RhinoNative
{
    static readonly string StatusFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AIArchiTec", "HostContext", "Rhino");

    sealed record Session(int ProcessId, string? Edition, JsonObject? Status);

    static Session FindSession(string target, string operation, int? processId)
    {
        var requested = target.Split(" · ").ElementAtOrDefault(1);
        var sessions = new List<Session>();
        foreach (var process in Process.GetProcessesByName("Rhino"))
        {
            using (process)
            {
                try
                {
                    JsonObject? status = null;
                    try { status = ReadStatus(process.Id, process.StartTime.ToUniversalTime()); }
                    catch (Win32Exception) { }
                    string? edition = (string?)status?["edition"];
                    try
                    {
                        if (process.MainModule?.FileVersionInfo is { FileMajorPart: > 0 } version)
                            edition = version.FileMajorPart.ToString();
                    }
                    catch (Win32Exception) { }
                    if (requested is null or "Automatic" || requested == edition)
                        sessions.Add(new Session(process.Id, edition, status));
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
        }
        if (processId.HasValue)
            return sessions.FirstOrDefault(session => session.ProcessId == processId)
                ?? throw new IOException("The inspected Rhino session is unavailable.");
        if (sessions.Count == 0)
            throw new IOException("Rhino is not running for the selected edition. Open a document, then check again.");
        if (sessions.Count == 1) return sessions[0];

        // Document IDs are local to each Rhino process. Only pick the foreground window for independent reads.
        if (operation is "catalog" or "get_context" or "get_capabilities" or "inspect_cad_reference")
        {
            var processes = Process.GetProcessesByName("Rhino");
            try
            {
                var frontmost = HostWindows.Frontmost(processes.Where(p => sessions.Any(s => s.ProcessId == p.Id)));
                if (sessions.FirstOrDefault(session => session.ProcessId == frontmost) is { } active) return active;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        throw new IOException("Multiple matching Rhino sessions are running. Select an edition or close the extra session.");
    }

    static JsonObject? ReadStatus(int processId, DateTime processStart)
    {
        var path = Path.Combine(StatusFolder, processId + ".json");
        try
        {
            if (File.GetLastWriteTimeUtc(path) < processStart) return null;
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= 16384 && JsonNode.Parse(stream) is JsonObject status &&
                (int?)status["schema"] == 1 && (int?)status["pid"] == processId)
                return status;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { }
        return null;
    }

    static void AddDocumentMetadata(JsonNode result, Session session)
    {
        if (result["content"] is not JsonArray content ||
            content.FirstOrDefault(item => (string?)item?["type"] == "text") is not JsonObject text ||
            JsonNode.Parse((string?)text["text"] ?? "null") is not JsonObject document) return;
        document["pid"] = session.ProcessId;
        document["edition"] ??= session.Edition;
        document["document"] ??= document["document_name"]?.DeepClone();

        if (session.Status is { } status &&
            (document["document"] is null || string.Equals((string?)document["document"], (string?)status["document"], StringComparison.OrdinalIgnoreCase)) &&
            (status["document_id"] is null || JsonNode.DeepEquals(status["document_id"], document["document_id"])))
        {
            foreach (var key in new[] { "document", "file", "view", "graph", "connectorVersion" })
                document[key] ??= status[key]?.DeepClone();
        }
        text["text"] = document.ToJsonString();
    }

    internal static async Task<JsonNode> WaitForRender(string target,JsonNode response,CancellationToken cancellation)
    {
        if((bool?)response["isError"]==true)return response;
        var state=JsonNode.Parse(Wire.Describe(response))!;
        int? pid=(int?)state["pid"];
        var request=new JsonObject{["request_id"]=state["request_id"]?.DeepClone()};
        var deadline=Stopwatch.StartNew();
        while((string?)state["status"] is ("queued" or "rendering") && deadline.Elapsed<TimeSpan.FromMinutes(2))
        {
            await Task.Delay(TimeSpan.FromSeconds(2),cancellation);
            response=await Request(target,"get_rhino_render_status",request,pid).WaitAsync(cancellation);
            state=JsonNode.Parse(Wire.Describe(response))!;
        }
        return (string?)state["status"]=="failed"?Wire.Text(state.ToJsonString(),true):response;
    }

    internal static async Task<JsonNode> Request(string target,string operation,JsonNode args,int? processId=null)
    {
        var session = FindSession(target, operation, processId);
        using var pipe=new NamedPipeClientStream(".","AIArchiTec.Studio.Rhino."+session.ProcessId,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(3000); }
        catch (TimeoutException ex)
        {
            throw new IOException("The Studio bridge did not respond. Install the bridge for this Rhino edition and restart Rhino. Open both apps with the same Windows account and standard permissions.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("Windows denied the local Rhino connection. Open Studio and Rhino with the same Windows account and standard permissions.", ex);
        }
        using var writer=new StreamWriter(pipe,new UTF8Encoding(false),1024,true){AutoFlush=true};
        using var reader=new StreamReader(pipe,Encoding.UTF8,false,1024,true);
        await writer.WriteLineAsync(Wire.Node(new {operation,args}).ToJsonString());
        var timeout = operation is "catalog" or "get_context" or "get_capabilities" or "get_grasshopper_context"
            ? TimeSpan.FromSeconds(12) : TimeSpan.FromSeconds(90);
        string? response;
        try { response = await reader.ReadLineAsync().WaitAsync(timeout); }
        catch (TimeoutException ex) when (timeout.TotalSeconds == 12)
        {
            throw new IOException("Rhino has not finished responding. Close any startup or license dialog, open a document, and check the connection again.", ex);
        }
        var result=JsonNode.Parse(response??"null");
        if(result==null)throw new IOException("Rhino closed before returning a result.");
        if(result["error"]!=null)throw new IOException(result["error"]!.ToString());
        var payload = result["result"]??throw new IOException("Rhino returned an incomplete result.");
        if (operation == "get_context" && (bool?)payload["isError"] != true) AddDocumentMetadata(payload, session);
        return payload;
    }
}
