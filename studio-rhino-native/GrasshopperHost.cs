using System.Runtime.CompilerServices;
using ArchiTec.Core;
using Rhino;
using Rhino.PlugIns;

namespace ArchiTec.RhinoPlugin;

internal interface IPreparedGrasshopper : IDisposable
{
    ExecutionReport Apply(RhinoDoc doc,CancellationToken cancellation);
}

// GH loads only on explicit activation; ordinary Rhino requests do not load it.
public static class GrasshopperHost
{
    public static object? ActiveDocument()
    {
        // Inspect an open editor without loading it during ordinary Rhino work.
        var plugin=PlugIn.IdFromName("Grasshopper");
        return plugin!=Guid.Empty && PlugIn.GetPlugInInfo(plugin)?.IsLoaded==true ? ReadActiveDocument() : null;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static object? ReadActiveDocument() => GrasshopperBridge.ActiveDocument();

    public static void EnsureLoaded()
    {
        var automation=RhinoApp.GetPlugInObject("Grasshopper")
            ?? throw new InvalidOperationException("Grasshopper could not load. Enable Grasshopper in this Rhino installation.");
        // Loading the plug-in alone does not create its canvas/editor or finish component discovery.
        // Use the official automation entry point before touching Instances.ComponentServer.
        var load=automation.GetType().GetMethod("LoadEditor",Type.EmptyTypes)
            ?? throw new InvalidOperationException("This Grasshopper installation has no editor automation interface.");
        load.Invoke(automation,null);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object Context(uint id) { EnsureLoaded(); return GrasshopperBridge.Context(id); }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object Search(string query,int limit,int offset=0,bool includeInstalled=false)
    { EnsureLoaded(); return GrasshopperBridge.Search(query,limit,offset,includeInstalled); }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object ReadOutput(ulong definitionId,Guid nodeId,int index,int offset)
    { EnsureLoaded(); return GrasshopperBridge.ReadOutput(definitionId,nodeId,index,offset); }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object Export(uint id,ulong definitionId,string path) { EnsureLoaded(); return GrasshopperBridge.Export(id,definitionId,path); }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object PlanningContext(uint id) { EnsureLoaded(); return new { state=GrasshopperBridge.Context(id), components=GrasshopperBridge.PlanningCatalog() }; }
    public static void Prepare(RhinoDoc doc,PreparedPlan plan) { EnsureLoaded(); PrepareLoaded(doc,plan); }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PrepareLoaded(RhinoDoc doc,PreparedPlan plan) => plan.Grasshopper = GrasshopperBridge.Prepare(doc,plan.Plan);
}
