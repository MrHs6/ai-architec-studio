using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Text.Json.Nodes;

namespace Studio;
public partial class StudioWindow
{
    readonly IReadOnlyList<HostInstall> installs=HostSetup.Detect();
    HostInstall? SelectedInstall=>HostSetup.Find(installs,AppName,VersionName);
    void BuildTiles()
    {
        HostTiles.Children.Clear();
        foreach(var app in installs.GroupBy(x=>x.Name).Select(g=>g.First()))
        {
            var tile=new Button{ToolTip=app.Name+" "+app.Edition,Padding=new Thickness(5),Width=36,Height=34,Tag=app.Name};
            AutomationProperties.SetName(tile,"Select "+app.Name+" "+app.Edition);
            var icon=app.Icon();
            tile.Content=icon!=null?new Image{Source=icon,Width=23,Height=23}:new TextBlock{Text=ApplicationCatalog.Find(app.Name)?.Mark??app.Name};
            tile.Click+=(_,_)=>{
                if(busy||voice.Recording)return;
                Host.SelectedItem=Host.Items.Cast<ListBoxItem>().First(i=>Equals(i.Tag,app.Name));
                if(Edition.Items.Contains(app.Edition))Edition.SelectedItem=app.Edition;
            };
            HostTiles.Children.Add(tile);
        }
        UpdateSetup();
    }
    void ToggleConnections(object s,RoutedEventArgs e)
    {
        ConnectPanel.Visibility=ConnectPanel.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        if(ConnectPanel.Visibility==Visibility.Visible)UpdateSetup();
    }
    void UpdateSetup()
    {
        if (SetupHint == null) return;
        try { RefreshSetup(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            InstallBridge.Visibility = LaunchHost.Visibility = Visibility.Collapsed;
            Step(BridgeStep,"Bridge",false);
            Step(AppStep,"App open",false);
            Step(HandshakeStep,"Verified",false);
            SetupHint.Text = "Could not read the installation. " + ex.Message;
        }
    }
    void RefreshSetup()
    {
        var install=SelectedInstall;
        foreach(Button tile in HostTiles.Children)tile.Background=Equals(tile.Tag,AppName)?ColorBrush("#463754"):Brushes.Transparent;
        var route=Connections.Route(Target);
        bool custom=route=="Connector required";
        bool unsupportedRevit=install is { Name: "Revit" } && !HostSetup.SupportsRevit(install);
        bool unsupportedRhino=install is { Name: "Rhino" } && !HostSetup.SupportsRhino(install);
        bool missing=install!=null && HostSetup.NeedsInstall(install);
        InstallBridge.Visibility=missing && !custom?Visibility.Visible:Visibility.Collapsed;
        InstallBridge.Content="Install bridge";
        LaunchHost.Visibility=install==null?Visibility.Collapsed:Visibility.Visible;
        LaunchHost.Content="Open "+install?.Name;
        bool running=ReadLocalDocument()!=null || install!=null && HostSetup.IsRunning(install);
        bool verified=verifiedDocument?.Target==LiveTarget && !Workspace.Combined(AppName);
        bool sessionScript = AppName is "Blender" or "FreeCAD" or "Maya";
        Step(BridgeStep,"Bridge",!missing && (verified || !sessionScript && !custom && !unsupportedRevit && !unsupportedRhino && install!=null));
        Step(AppStep,"App open",running);
        Step(HandshakeStep,"Verified",verified);
        SetupHint.Text=verified && !missing?"Connected · "+(verifiedDocument!.Document ?? LiveTarget):
            custom?"No native connector is available for this edition.":
            unsupportedRevit?"This package has no matching Revit bridge. Check an existing bridge or build one for this edition and runtime.":
            unsupportedRhino?"The Rhino bridge package for this edition is unavailable. Repair Studio using the official Windows installer.":
            missing?"Save your work. Install the bridge for "+install!.Name+" "+install.Edition+", then reopen the application.":
            AppName=="Both"?"Open a Rhino model and a Revit project, then check both connections.":
            AppName==Workspace.CadRhino?"Open a Rhino model and an AutoCAD drawing, then check both connections.":
            AppName=="Blender" && (install==null || running)?"In Blender’s Scripting tab, open StudioScene.py from Connector files and run it in the Text Editor. Then check the connection.":
            install==null?"No standard installation found. Open the application manually, then check the connection.":
            AppName is "Rhino" or "Grasshopper"?"Open a model with the selected Rhino edition, then check the connection.":
            AppName is "Blender" or "3ds Max" or "FreeCAD" or "Maya"?"Open the app from Studio to start its scene bridge, then check the connection.":
            "Open a document in "+install.Name+", then check the connection.";
    }
    static void Step(TextBlock label,string title,bool complete)
    {
        label.Text=(complete?"✓  ":"○  ")+title;
        label.Foreground=ColorBrush(complete?"#94D5B3":"#B6AFBF");
    }
    async void InstallBridgeClick(object s,RoutedEventArgs e)
    {
        if(Connections.Route(Target)=="Connector required")return;
        if(SelectedInstall is not {} host)return;
        await Run(async()=>
        {
            SetupHint.Text = $"Installing the bridge for {host.Name} {host.Edition}…";
            await HostSetup.Install(host);
            UpdateSetup();
            SetupHint.Text = HostSetup.IsRunning(host)
                ? $"Bridge installed. Save your work and restart {host.Name} {host.Edition}, then check the connection."
                : $"Bridge installed. Open {host.Name} {host.Edition} and a document, then check the connection.";
        }, message => SetupHint.Text = message);
    }
    void LaunchHostClick(object s,RoutedEventArgs e)
    {
        if (busy || voice.Recording || SelectedInstall is not {} host) return;
        try
        {
            if (host.Name is "Rhino" or "SketchUp" or "3ds Max" or "Blender" && HostSetup.IsRunning(host))
            {
                SetupHint.Text = host.Name == "Blender"
                    ? "Blender is open. Run StudioScene.py from Connector files in its Text Editor, or save and close Blender before launching it here."
                    : $"{host.Name} {host.Edition} is already open. Check the connection or restart after a bridge update.";
                return;
            }
            HostSetup.Launch(host);
            SetupHint.Text = "Opening "+host.Name+". When the document is ready, check the connection.";
        }
        catch (Exception ex) { SetupHint.Text = ex.Message; }
    }
    async void ProbeHostClick(object s,RoutedEventArgs e)
    {
        await Run(async()=>{
            UpdateSetup();SetupHint.Text="Checking "+Target+"…";
            foreach(var host in Workspace.Targets(Target))
            {
                var context=await studio.ReadDocument(host);
                JsonObject? details=null;
                if(AppName=="Grasshopper")
                {
                    var doc=context["document_id"];
                    var graph=await studio.Call(host,"get_grasshopper_context",new JsonObject{["document_id"]=doc?.DeepClone()});
                    if((bool?)graph["isError"]==true)throw new IOException(Wire.Describe(graph));
                    details=JsonNode.Parse(Wire.Describe(graph)) as JsonObject;
                }
                TrackDocument(ActiveDocumentSnapshot.Create(host,context,details));
            }
            Step(BridgeStep,"Bridge",true);Step(HandshakeStep,"Verified",true);Step(AppStep,"App open",true);
            SetupHint.Text="✓  "+Target+" responded at "+DateTime.Now.ToShortTimeString()+".";
        }, message =>
        {
            verifiedDocument = null;
            RefreshLiveHeader();
            UpdateSetup();
            SetupHint.Text = message;
        });
    }
    void ComposerMenu(object s,RoutedEventArgs e)
    {
        var options=new List<(string,Action)> {("Inspect document",()=>Inspect(s,e))};
        if(AppName=="Rhino"||Workspace.Combined(AppName))options.Add(("Capture viewport",()=>Viewport(s,e)));
        Menu((Button)s,options.ToArray());
    }
}
