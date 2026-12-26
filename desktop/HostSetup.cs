using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Studio;

internal sealed record HostInstall(string Name,string Edition,string Exe)
{
    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint ExtractIconEx(string file,int index,out IntPtr large,IntPtr small,uint count);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);
    internal static ImageSource? StudioBrand(string name) =>
        name is "AutoCAD" or "Revit" or "3ds Max"
            ? new BitmapImage(new Uri("pack://application:,,,/ArchiTecStudio;component/Assets/logo.png"))
            : null;
    internal ImageSource? Icon()
    {
        if (StudioBrand(Name) is {} brand) return brand;
        if(ExtractIconEx(Exe,0,out var icon,IntPtr.Zero,1)!=1 || icon==IntPtr.Zero)return null;
        try {
            var image=Imaging.CreateBitmapSourceFromHIcon(icon,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(32,32));
            image.Freeze();return image;
        }finally{DestroyIcon(icon);}
    }
}

internal static class HostSetup
{
    static readonly string Programs=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static readonly string Roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Payload=Path.Combine(AppContext.BaseDirectory,"Bridges");
    static readonly string Scripts=Path.Combine(AppContext.BaseDirectory,"Connectors");

    internal static IReadOnlyList<HostInstall> Detect()
    {
        var found=new List<HostInstall>();
        void Scan(string name,string vendor,string pattern,string exe)
        {
            var root=Path.Combine(Programs,vendor);
            if(!Directory.Exists(root))return;
            foreach(var folder in Directory.EnumerateDirectories(root,pattern,new EnumerationOptions { IgnoreInaccessible=true }))
            {
                var path=Path.Combine(folder,exe);
                if(!File.Exists(path))continue;
                var match=Regex.Match(Path.GetFileName(folder),name=="3ds Max"?@"^3ds Max (\d{4})":@"(\d+(\.\d+)?)",RegexOptions.IgnoreCase);
                if (!match.Success) continue;
                var edition=match.Groups[1].Value;
                found.Add(new(name,edition,path));
            }
        }
        Scan("FreeCAD","","FreeCAD *","bin/FreeCAD.exe");
        Scan("Maya","Autodesk","Maya*","bin/maya.exe");
        Scan("Rhino","","Rhino *","System/Rhino.exe");
        Scan("Revit","Autodesk","Revit *","Revit.exe");
        try { ReadRevitRegistry(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { Trace.WriteLine(ex.Message); }
        void ReadRevitRegistry()
        {
            using (var revit=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Autodesk\Revit")){
                foreach(var edition in revit?.GetSubKeyNames().Where(name=>Regex.IsMatch(name,@"^\d{4}$")) ?? Enumerable.Empty<string>()){
                    using var year=revit!.OpenSubKey(edition);
                    foreach(var name in year?.GetSubKeyNames().Where(name=>name.StartsWith("REVIT-",StringComparison.OrdinalIgnoreCase)) ?? Enumerable.Empty<string>()){
                        using var product=year!.OpenSubKey(name);
                        if(product?.GetValue("InstallationLocation") is not string directory)continue;
                        var exe=Path.Combine(directory,"Revit.exe");
                        if(File.Exists(exe) && !found.Any(host=>host.Exe.Equals(exe,StringComparison.OrdinalIgnoreCase)))found.Add(new("Revit",edition,exe));
                    }
                }
            }
        }
        Scan("AutoCAD","Autodesk","AutoCAD *","acad.exe");
        Scan("3ds Max","Autodesk","3ds Max *","3dsmax.exe");
        Scan("Blender","Blender Foundation","Blender *","blender.exe");
        Scan("SketchUp","SketchUp","SketchUp *","SketchUp.exe");
        Scan("Archicad","GRAPHISOFT","Archicad *","Archicad.exe");
        Scan("Photoshop","Adobe","Adobe Photoshop *","Photoshop.exe");
        Scan("InDesign","Adobe","Adobe InDesign *","InDesign.exe");
        Scan("Illustrator","Adobe","Adobe Illustrator *","Support Files/Contents/Windows/Illustrator.exe");
        return found.OrderByDescending(x=>Version.TryParse(x.Edition.Contains('.')?x.Edition:x.Edition+".0",out var v)?v:new Version()).ToArray();
    }

    internal static HostInstall? Find(IEnumerable<HostInstall> installs,string name,string edition)=>
        installs.FirstOrDefault(x=>x.Name==(name=="Grasshopper"?"Rhino":name) &&
            (edition=="Automatic" || x.Edition==edition || edition.EndsWith(".x") && x.Edition.StartsWith(edition[..^1],StringComparison.Ordinal)));

    static string? RhinoPackage(HostInstall host)
    {
        var bundle=Path.Combine(Payload,"Rhino"+host.Edition);
        if (!Directory.Exists(bundle)) return null;
        var packages = Directory.EnumerateFiles(bundle, $"architec-studio-native-*-rh{host.Edition}*-win.yak").Take(2).ToArray();
        return packages.Length == 1 ? packages[0] : null;
    }

    internal static bool SupportsRhino(HostInstall host) => RhinoPackage(host) != null;

    static bool NeedsRhinoInstall(HostInstall host,string package)
    {
        var name=Regex.Match(Path.GetFileName(package),@"^architec-studio-native-(\d+\.\d+\.\d+)-rh");
        if(!Version.TryParse(name.Groups[1].Value,out var bundled))return true;
        var folder=Path.Combine(Roaming,"McNeel","Rhinoceros","packages",host.Edition+".0","architec-studio-native");
        return !HasRhinoRegistration(folder, bundled);
    }

    internal static bool HasRhinoRegistration(string folder, Version minimum)
    {
        var manifest = Path.Combine(folder, "manifest.txt");
        try
        {
            return File.ReadLines(manifest).Select(line => line.Trim()).Any(version =>
                Version.TryParse(version, out var installed) && installed >= minimum &&
                File.Exists(Path.Combine(folder, version, "ArchiTecStudioNative.rhp")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static async Task InstallRhino(HostInstall host)
    {
        var package=RhinoPackage(host)??throw new InvalidOperationException("This Studio build has no native package for this Rhino edition.");
        if(!NeedsRhinoInstall(host,package))return;
        var yak=Path.Combine(Path.GetDirectoryName(host.Exe)!,"Yak.exe");
        if(!File.Exists(yak))throw new InvalidOperationException("Rhino's Package Manager executable is missing from this installation.");
        var start=new ProcessStartInfo(yak) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        start.ArgumentList.Add("install");
        start.ArgumentList.Add(package);
        using var process=Process.Start(start)??throw new IOException("Could not start Rhino's Package Manager.");
        var output=process.StandardOutput.ReadToEndAsync();
        var errors=process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            throw new IOException("Rhino Package Manager is still busy. Check it before retrying the installation.");
        }
        var details=((await output)+"\n"+(await errors)).Trim();
        if (process.ExitCode != 0 || NeedsRhinoInstall(host, package))
        {
            Trace.WriteLine(details);
            throw new IOException($"Rhino {host.Edition}'s Package Manager could not register the Studio bridge for this Windows account. Close Rhino and try Install bridge again.");
        }
    }
    static string RevitFolder(HostInstall host)=>Path.Combine(Roaming,"Autodesk","Revit","Addins",host.Edition);
    static string? RevitBundle(HostInstall host)
    {
        if(!int.TryParse(host.Edition,out var year) || year<2022)return null;
        var framework=year<2025?"net48":year<2027?"net8.0-windows":"net10.0-windows";
        var config=Path.Combine(Path.GetDirectoryName(host.Exe)!,"RevitAPI.runtimeconfig.json");
        if(File.Exists(config)){
            try {
                var options=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(config))?["runtimeOptions"];
                if((string?)options?["tfm"] is { Length: >0 } tfm && Regex.IsMatch(tfm,@"^net\d+\.\d+$"))framework=tfm+"-windows";
            }catch(Exception ex) when(ex is System.Text.Json.JsonException or InvalidOperationException or IOException or UnauthorizedAccessException){return null;}
        }
        var folder=Path.Combine(Payload,"Revit"+host.Edition,framework);
        return File.Exists(Path.Combine(folder,"ArchiTec.Revit.dll"))?folder:null;
    }
    static string RevitManifest(HostInstall host)=>"Studio.Revit"+host.Edition+".addin";
    internal static bool SupportsRevit(HostInstall host)=>RevitBundle(host)!=null;
    static string SketchFile(HostInstall host)=>Path.Combine(Roaming,"SketchUp","SketchUp "+host.Edition,"SketchUp","Plugins","architec_studio.rb");
    static readonly (string Source,string Target)[] MaxBridgeFiles=
        [("StudioScene.py","ArchiTecStudio/StudioScene.py"),("StudioStart.ms","startup/ArchiTecStudio.ms")];

    static IReadOnlyList<string> MaxScriptFolders(HostInstall host)
    {
        var profiles=Path.Combine(Local,"Autodesk","3dsMax",host.Edition+" - 64bit");
        var folders=Directory.Exists(profiles)
            ?Directory.EnumerateDirectories(profiles)
                .Where(path=>Regex.IsMatch(Path.GetFileName(path),@"^[A-Z]{3}$") && Directory.Exists(Path.Combine(path,"scripts")))
                .Select(path=>Path.Combine(path,"scripts")).ToArray()
            :[];
        return folders.Length>0?folders:[Path.Combine(profiles,"ENU","scripts")];
    }

    static bool NeedsScript(string file,string target)
    {
        var bundled=Path.Combine(Scripts,file);
        if (!File.Exists(bundled)) throw new IOException($"Missing {file}. Repair Studio using the official MSI.");
        return !File.Exists(target) || new FileInfo(bundled).Length != new FileInfo(target).Length ||
            !File.ReadAllBytes(bundled).SequenceEqual(File.ReadAllBytes(target));
    }
    internal static bool NeedsInstall(HostInstall host)
    {
        if(host.Name=="Rhino"){
            var package=RhinoPackage(host);
            return package!=null && NeedsRhinoInstall(host,package);
        }
        if(host.Name=="Revit"){
            var bundle=RevitBundle(host);
            if(bundle==null)return false;
            // Marketplace installs the bridge and its manifest together.
            if(File.Exists(Path.Combine(bundle,"Studio.addin"))) return false;
            var target=Path.Combine(RevitFolder(host),"ArchiTecStudio");
            var manifest = Path.Combine(RevitFolder(host),RevitManifest(host));
            return !File.Exists(manifest) ||
                !File.ReadAllBytes(Path.Combine(Payload,"Studio.Revit2025.addin")).SequenceEqual(File.ReadAllBytes(manifest)) ||
                Directory.EnumerateFiles(bundle,"*.dll").Any(file=>{
                    var installed=Path.Combine(target,Path.GetFileName(file));
                    return !File.Exists(installed) || !File.ReadAllBytes(file).SequenceEqual(File.ReadAllBytes(installed));
                });
        }
        if(host.Name=="3ds Max")return MaxScriptFolders(host).Any(folder=>MaxBridgeFiles.Any(file=>NeedsScript(file.Source,Path.Combine(folder,file.Target))));
        return host.Name=="SketchUp" && NeedsScript("architec_studio.rb",SketchFile(host));
    }

    static void InstallFile(string source,string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.Copy(source,temp);File.Move(temp,target,true);}finally{File.Delete(temp);}
    }

    internal static Task Install(HostInstall host)
    {
        if (host.Name is "Revit" or "SketchUp" or "3ds Max" && IsRunning(host))
            throw new IOException($"Save your work and close {host.Name} {host.Edition} before installing its bridge.");
        if(host.Name=="Revit"){
            var bundle=RevitBundle(host)??throw new InvalidOperationException("This Studio build has no bridge package for the installed Revit runtime.");
            if (File.Exists(Path.Combine(bundle,"Studio.addin"))) return Task.CompletedTask;
            var folder=RevitFolder(host);
            foreach(var file in Directory.EnumerateFiles(bundle,"*.dll"))
                InstallFile(file,Path.Combine(folder,"ArchiTecStudio",Path.GetFileName(file)));
            InstallFile(Path.Combine(Payload,"Studio.Revit2025.addin"),Path.Combine(folder,RevitManifest(host)));
        }else if(host.Name=="SketchUp"){
            InstallFile(Path.Combine(Scripts,"architec_studio.rb"),SketchFile(host));
        }else if(host.Name=="3ds Max"){
            foreach(var folder in MaxScriptFolders(host))
                foreach(var file in MaxBridgeFiles)InstallFile(Path.Combine(Scripts,file.Source),Path.Combine(folder,file.Target));
        }else if(host.Name=="Rhino"){
            return InstallRhino(host);
        }
        return Task.CompletedTask;
    }

    internal static bool IsRunning(HostInstall host)
    {
        var executable = Path.GetFullPath(host.Exe);
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        try
        {
            return processes.Any(process =>
            {
                try { return string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
            });
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal static void Launch(HostInstall host)
    {
        var info=new ProcessStartInfo(host.Exe){UseShellExecute=false};
        if (host.Name is "Maya" or "Blender" or "FreeCAD" &&
            !File.Exists(Path.Combine(Scripts,host.Name=="FreeCAD" ? "StudioScene.FCMacro" : "StudioScene.py")))
            throw new IOException("The scene connector is missing. Repair Studio using the official MSI.");
        if(host.Name=="Maya"){
            var script=Path.Combine(Scripts,"StudioScene.py").Replace('\\','/');
            string python="import runpy; runpy.run_path("+System.Text.Json.JsonSerializer.Serialize(script)+")";
            info.ArgumentList.Add("-command");
            info.ArgumentList.Add("python(\""+python.Replace("\\","\\\\").Replace("\"","\\\"")+"\")");
        }
        if(host.Name=="FreeCAD")info.ArgumentList.Add(Path.Combine(Scripts,"StudioScene.FCMacro"));
        if(host.Name=="Blender"){info.ArgumentList.Add("--python");info.ArgumentList.Add(Path.Combine(Scripts,"StudioScene.py"));}
        using var process=Process.Start(info);
    }
}
