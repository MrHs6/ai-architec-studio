using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Studio;

internal sealed record ArchivedChat(Guid Id,DateTimeOffset Updated,string Draft,JsonArray Messages);

internal sealed class ChatArchive
{
    internal const long MaxReferenceBytes=30*1024*1024;
    private readonly string root;
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);

    internal ChatArchive(string? accountId,string? baseDirectory=null)
    {
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountId??"local")));
        root=Path.Combine(baseDirectory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AIArchiTec","History"),key);
    }

    private string ChatPath(Guid id)=>Path.Combine(root,id.ToString("N")+".json");

    internal void Save(Guid id,string draft,JsonArray messages)
    {
        if(messages.Count<=1 && string.IsNullOrWhiteSpace(draft))return;
        Directory.CreateDirectory(root);
        var destination=ChatPath(id);
        var pending=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(pending,JsonSerializer.Serialize(new ArchivedChat(id,DateTimeOffset.UtcNow,draft,Compact(messages)),Options));
            File.Move(pending,destination,true);
        }
        finally { File.Delete(pending); }
    }

    internal IReadOnlyList<ArchivedChat> List()
    {
        if(!Directory.Exists(root))return [];
        return Directory.EnumerateFiles(root,"*.json").OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(TryRead).OfType<ArchivedChat>().ToArray();
    }

    private static ArchivedChat? TryRead(string file)
    {
        try
        {
            using var stream=File.OpenRead(file);
            var item=JsonSerializer.Deserialize<ArchivedChat>(stream,Options);
            return item is { Id: var id, Messages: not null } && id!=Guid.Empty?item:null;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){return null;}
    }

    internal static JsonArray Compact(JsonArray source)
    {
        var result=source.DeepClone().AsArray();
        foreach(var message in result.OfType<JsonObject>())
        {
            if((string?)message["role"]!="user" || message["content"] is not JsonArray parts)continue;
            message["content"]=new JsonArray(parts.OfType<JsonObject>()
                .Where(part=>(string?)part["type"]=="text").Select(part=>part.DeepClone()).ToArray());
        }
        return result;
    }

    internal static bool ValidReference(FileInfo file)=>file.Exists && file.Length<=MaxReferenceBytes;

    internal async Task<string> SaveReference(Guid conversation,string source)
    {
        var name=Path.GetFileName(source);
        if(string.IsNullOrEmpty(name))throw new IOException("Choose a reference file.");
        await using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,useAsync:true,bufferSize:81920);
        if(input.Length>MaxReferenceBytes)throw new IOException("Choose a reference file up to 30 MB.");
        var folder=Path.Combine(root,"References",conversation.ToString("N"),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,name);
        try
        {
            await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,useAsync:true,bufferSize:81920);
            await input.CopyToAsync(output);
        }
        catch{File.Delete(path);throw;}
        return path;
    }

    internal static string DisplayText(JsonNode message)
    {
        var text=message["content"] is JsonArray parts?string.Join("\n",parts.OfType<JsonObject>()
            .Where(p=>(string?)p["type"]=="text").Take(1).Select(p=>(string?)p["text"])):message["content"]?.ToString()??"";
        var reference=(string?)message["studio_reference"];
        return reference is null?text:text+(text.Length>0?"\n\n":"")+"Reference · "+reference;
    }
}
