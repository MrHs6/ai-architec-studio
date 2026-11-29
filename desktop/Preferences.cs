using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Studio;

internal static class Preferences
{
    static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AIArchiTec","Studio","Preferences");
    static string KeyFile=>Path.Combine(Folder,"openrouter.bin");
    static string ModelFile=>Path.Combine(Folder,"models.json");
    internal static string LoadKey(){
        try{return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(KeyFile),null,DataProtectionScope.CurrentUser));}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or CryptographicException){return "";}
    }
    static void Save(string path,byte[] bytes){
        Directory.CreateDirectory(Folder);
        var temp=path+Guid.NewGuid()+".tmp";
        try{File.WriteAllBytes(temp,bytes);File.Move(temp,path,true);}finally{File.Delete(temp);}
    }
    internal static void Remember(string key)=>Save(KeyFile,ProtectedData.Protect(Encoding.UTF8.GetBytes(key),null,DataProtectionScope.CurrentUser));
    internal static void Forget(){if(File.Exists(KeyFile))File.Delete(KeyFile);}
    internal sealed record Models(string Chat,string Build);
    internal static Models ReadModels(){
        try{return JsonSerializer.Deserialize<Models>(File.ReadAllBytes(ModelFile))??new("","");}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){return new("","");}
    }
    internal static void SaveModels(Models models)=>Save(ModelFile,JsonSerializer.SerializeToUtf8Bytes(models));
}
