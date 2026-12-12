using System.Collections.Concurrent;
using System.Drawing;
using Rhino;
using Rhino.Commands;
using Rhino.Display;

namespace Studio.Native;

internal static class RenderJobs
{
    private sealed record Job(Guid Id,uint Document,Guid Viewport,int Width,int Height,string Path,string Status,string? Error=null,long? Bytes=null);
    private static readonly ConcurrentDictionary<Guid,Job> Jobs=new();
    private static Guid pending;

    internal static object Status(Guid request)
    {
        if(!Jobs.TryGetValue(request,out var job))return new {request_id=request,status="unknown"};
        return new {request_id=job.Id,document_id=job.Document,pid=Environment.ProcessId,width=job.Width,height=job.Height,status=job.Status,
            path=job.Status=="completed"?job.Path:null,bytes=job.Bytes,error=job.Error,mode="rhino_renderer"};
    }

    internal static object Queue(RhinoDoc doc,Guid id,int width,int height,Func<Guid,string,string> output)
    {
        if(id==Guid.Empty || width is <128 or >3840 || height is <128 or >2160)
            throw new ArgumentException("Supply a request UUID and an image between 128×128 and 3840×2160 pixels.");
        if(Jobs.TryGetValue(id,out var prior))
        {
            if(prior.Document!=doc.RuntimeSerialNumber || prior.Width!=width || prior.Height!=height)
                throw new ArgumentException("This request ID belongs to another render.");
            return Status(id);
        }
        if(doc.Views.ActiveView is not {} view || view is RhinoPageView)
            throw new InvalidOperationException("Activate the model viewport you want to render.");
        if(Command.InCommand() || pending!=Guid.Empty)
            throw new InvalidOperationException("Finish the current Rhino operation before rendering.");
        var job=new Job(id,doc.RuntimeSerialNumber,view.ActiveViewport.Id,width,height,output(id,"png"),"queued");
        Jobs[id]=job;
        pending=id;
        if(!RhinoApp.RunScript(doc.RuntimeSerialNumber,"_ArchiTecProductionRender ",false))
        {
            Jobs[id]=job with {Status="failed",Error="Rhino did not accept the render command."};
            pending=Guid.Empty;
        }
        return Status(id);
    }

    internal static Result Execute(RhinoDoc doc)
    {
        var id=pending;
        if(!Jobs.TryGetValue(id,out var job))return Result.Nothing;
        Jobs[id]=job with {Status="rendering"};
        var settings=doc.RenderSettings;
        bool viewportSize=settings.UseViewportSize;
        var originalSize=settings.ImageSize;
        try
        {
            if(doc.RuntimeSerialNumber!=job.Document || doc.Views.ActiveView?.ActiveViewport.Id!=job.Viewport)
                throw new InvalidOperationException("The active model viewport changed before the render started.");
            settings.UseViewportSize=false;
            settings.ImageSize=new Size(job.Width,job.Height);
            doc.RenderSettings=settings;
            if(!RhinoApp.RunScript("_-Render",false) || Command.LastCommandResult!=Result.Success)
                throw new InvalidOperationException("The active Rhino renderer did not complete successfully.");
            if(!RhinoApp.RunScript("_-SaveRenderWindowAs "+'"'+job.Path+'"',false))
                throw new IOException("Rhino did not accept the render export.");
            var file=new FileInfo(job.Path);
            if(!file.Exists || file.Length==0)throw new IOException("Rhino did not write the render PNG.");
            using var image=Image.FromFile(job.Path);
            if(image.Width!=job.Width || image.Height!=job.Height)
                throw new IOException("The renderer did not honor the requested image dimensions.");
            Jobs[id]=job with {Status="completed",Bytes=file.Length};
            return Result.Success;
        }
        catch(Exception ex)
        {
            Jobs[id]=job with {Status="failed",Error=ex.Message};
            return Result.Failure;
        }
        finally
        {
            try
            {
                settings.UseViewportSize=viewportSize;
                settings.ImageSize=originalSize;
                doc.RenderSettings=settings;
            }
            finally {pending=Guid.Empty;}
        }
    }
}

[System.Runtime.InteropServices.Guid("9ce3935d-4ed8-4bc8-9e18-b6fa451bf901")]
[CommandStyle(Style.ScriptRunner | Style.Hidden)]
public sealed class StudioRenderCommand : Command
{
    public override string EnglishName=>"ArchiTecProductionRender";
    protected override Result RunCommand(RhinoDoc doc,RunMode mode)=>RenderJobs.Execute(doc);
}
