using System.Drawing;
using ArchiTec.Core;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.FileIO;
using Rhino.Geometry;

namespace Studio.Native;

internal static class PresentationTools
{
    private static readonly string[] Names=["create_rhino_material","list_rhino_materials","create_rhino_sheet","export_rhino_sheets","render_rhino_image","get_rhino_render_status"];
    internal static bool Handles(string operation)=>Names.Contains(operation);
    internal static readonly object[] Tools=CreateTools();

    private static object[] CreateTools()
    {
        var str=new {type="string"};
        var uuid=new {type="string",format="uuid"};
        var ids=new {type="array",items=uuid,minItems=1,maxItems=100};
        var ratio=new {type="number",minimum=0,maximum=1};
        var number=new {type="number"};
        var integer=new {type="integer"};
        return [
            Tool(Names[0],"Create a named native PBR material and assign it to the exact inspected object IDs. Use RGB 0–255 and roughness, metallic and opacity 0–1.",new{document_id=integer,name=str,object_ids=ids,color=new{type="array",items=integer,minItems=3,maxItems=3},roughness=ratio,metallic=ratio,opacity=ratio}),
            Tool(Names[1],"Inspect Rhino material table entries including name, ID, PBR values and referenced material index.",new{document_id=integer}),
            Tool(Names[2],"Create an editable landscape A3 Rhino layout with a title block and 1–3 locked orthographic detail views framed on inspected object IDs. Specify the denominator of its physical 1:N scale. Returns the layout ID for PDF export.",new{document_id=integer,sheet_number=str,title=str,object_ids=ids,scale_denominator=number,views=new{type="array",items=new{type="string",@enum=new[]{"top","front","right"}},minItems=1,maxItems=3}}),
            Tool(Names[3],"Export existing Rhino layout IDs in the requested order into one PDF. Use layout IDs returned by sheet creation or get_context.",new{document_id=integer,request_id=uuid,sheet_ids=ids}),
            Tool(Names[4],"Queue a full render with the active Rhino renderer using the current model camera. Check get_rhino_render_status with the same request ID for completion and a PNG path. Rendering can take several minutes.",new{document_id=integer,request_id=uuid,width=integer,height=integer}),
            Tool(Names[5],"Read the status of an existing Rhino render by its request ID. Report a saved image only when status is completed.",new{request_id=uuid})
        ];
    }

    private static object Tool(string name,string description,object properties)=>new {name,description,inputSchema=new
        {type="object",properties,required=properties.GetType().GetProperties().Select(p=>p.Name).ToArray(),additionalProperties=false}};

    internal static object Run(string operation,RhinoDoc doc,JsonElement args,Func<Guid,string,string> output)
    {
        if(operation=="list_rhino_materials")return ListMaterials(doc);
        if(operation!="render_rhino_image"&&Command.InCommand())throw new InvalidOperationException("Finish the current Rhino command first.");
        return operation switch
        {
            "create_rhino_material"=>CreateMaterial(doc,args),
            "create_rhino_sheet"=>CreateSheet(doc,args),
            "export_rhino_sheets"=>ExportSheets(doc,args,output(args.GetProperty("request_id").GetGuid(),"pdf")),
            "render_rhino_image"=>RenderJobs.Queue(doc,args.GetProperty("request_id").GetGuid(),args.GetProperty("width").GetInt32(),args.GetProperty("height").GetInt32(),output),
            _=>throw new ArgumentException("Unsupported presentation operation.")
        };
    }

    internal static object ListSheets(RhinoDoc doc)=>doc.Views.GetPageViews().Select(page=>
        new {sheet_id=page.MainViewport.Id,name=page.PageName,width=page.PageWidth,height=page.PageHeight}).ToArray();

    private static Guid[] Ids(JsonElement args,string field)
    {
        var ids=args.GetProperty(field).EnumerateArray().Select(v=>v.GetGuid()).ToArray();
        if(ids.Length is <1 or >100 || ids.Contains(Guid.Empty) || ids.Distinct().Count()!=ids.Length)
            throw new ArgumentException("Supply 1–100 distinct IDs.");
        return ids;
    }

    private static object ListMaterials(RhinoDoc doc)=>new {materials=doc.Materials.Where(m=>!m.IsDeleted).Take(200).Select(DescribeMaterial).ToArray()};

    private static object DescribeMaterial(Material material)
    {
        var pbr=material.IsPhysicallyBased?material.PhysicallyBased:null;
        var color=pbr?.BaseColor;
        return new {id=material.Id,index=material.Index,name=material.Name,pbr=material.IsPhysicallyBased,
            base_color=color is {} c?new[]{c.R,c.G,c.B}:null,roughness=pbr?.Roughness,metallic=pbr?.Metallic,opacity=pbr?.Opacity};
    }

    private static object CreateMaterial(RhinoDoc doc,JsonElement args)
    {
        var name=ReadLabel(args,"name",80);
        if(doc.Materials.Any(m=>!m.IsDeleted && string.Equals(m.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Choose a material name that is unused in this document.");
        var ids=Ids(args,"object_ids");
        var targets=ids.Select(id=>doc.Objects.FindId(id)??throw new ArgumentException("A material target no longer exists.")).ToArray();
        foreach(var obj in targets)
            if(obj.IsReference || obj.IsLocked || obj.IsDeleted || doc.Layers[obj.Attributes.LayerIndex].IsLocked || obj.Attributes.Space!=ActiveSpace.ModelSpace)
                throw new ArgumentException("Material targets must be editable model-space objects.");
        var rgb=args.GetProperty("color").EnumerateArray().Select(c=>c.GetInt32()).ToArray();
        if(rgb.Length!=3 || rgb.Any(c=>c is <0 or >255))throw new ArgumentException("Supply three RGB channels from 0 to 255.");
        double Ratio(string key)
        {
            double value=PlanValidator.Number(args,key);
            return value is >=0 and <=1?value:throw new ArgumentException($"{key} must be between 0 and 1.");
        }
        using var material=new Material{Name=name,DiffuseColor=Color.FromArgb(rgb[0],rgb[1],rgb[2])};
        material.ToPhysicallyBased();
        var pbr=material.PhysicallyBased;
        pbr.BaseColor=new Color4f(material.DiffuseColor);
        pbr.Roughness=Ratio("roughness");pbr.Metallic=Ratio("metallic");pbr.Opacity=Ratio("opacity");
        var serial=BeginUndo(doc,"Assign PBR material");
        var original=targets.Select(obj=>obj.Attributes.Duplicate()).ToArray();
        int index=-1,changed=0;
        try
        {
            index=doc.Materials.Add(material);
            if(index<0)throw new InvalidOperationException("Rhino could not store the material.");
            foreach(var obj in targets)
            {
                using var attrs=obj.Attributes.Duplicate();
                attrs.MaterialSource=ObjectMaterialSource.MaterialFromObject;
                attrs.MaterialIndex=index;
                if(!doc.Objects.ModifyAttributes(obj.Id,attrs,true))
                    throw new InvalidOperationException("Rhino could not assign the material.");
                changed++;
            }
            doc.Views.Redraw();
            return new {material=DescribeMaterial(doc.Materials[index]),object_ids=ids,undo_serial=serial};
        }
        catch
        {
            for(int i=0;i<changed;i++)doc.Objects.ModifyAttributes(ids[i],original[i],true);
            if(index>=0)doc.Materials.DeleteAt(index);
            throw;
        }
        finally
        {
            foreach(var attrs in original)attrs.Dispose();
            doc.EndUndoRecord(serial);
        }
    }

    private static object CreateSheet(RhinoDoc doc,JsonElement args)
    {
        var number=ReadLabel(args,"sheet_number",20);
        var title=ReadLabel(args,"title",70);
        var name=number+" - "+title;
        if(doc.Views.GetPageViews().Any(v=>v.PageName.StartsWith(number+" - ",StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("This sheet number is already in use.");
        var denominator=PlanValidator.Number(args,"scale_denominator");
        if(denominator<0.1 || denominator>100000)throw new ArgumentException("Use a scale denominator between 0.1 and 100000.");
        var views=args.GetProperty("views").EnumerateArray().Select(v=>v.GetString() switch
        {
            "top"=>DefinedViewportProjection.Top,"front"=>DefinedViewportProjection.Front,"right"=>DefinedViewportProjection.Right,
            _=>throw new ArgumentException("Choose top, front or right.")
        }).ToArray();
        if(views.Length is <1 or >3 || views.Distinct().Count()!=views.Length)throw new ArgumentException("Choose 1–3 distinct projections.");
        if(doc.PageUnitSystem is UnitSystem.None or UnitSystem.Unset or UnitSystem.CustomUnits ||
           doc.ModelUnitSystem is UnitSystem.None or UnitSystem.Unset or UnitSystem.CustomUnits)
            throw new ArgumentException("Set standard document and layout units before creating the sheet.");
        var bounds=BoundingBox.Empty;
        foreach(var id in Ids(args,"object_ids"))
        {
            var obj=doc.Objects.FindId(id)??throw new ArgumentException("A sheet target no longer exists.");
            if(obj.Attributes.Space!=ActiveSpace.ModelSpace || obj.IsHidden || !doc.Layers[obj.Attributes.LayerIndex].IsVisible)
                throw new ArgumentException("Sheet framing requires visible model geometry.");
            bounds.Union(obj.Geometry.GetBoundingBox(true));
        }
        if(!bounds.IsValid || bounds.Diagonal.Length<=doc.ModelAbsoluteTolerance)throw new ArgumentException("Sheet targets have no measurable extent.");
        const double inset=12,bottom=44,top=285,gutter=8;
        const double width=420,height=297;
        double detailWidth=(width-2*inset-gutter*(views.Length-1))/views.Length;
        var paperScale=RhinoMath.UnitScale(UnitSystem.Millimeters,doc.PageUnitSystem);
        var paperMm=RhinoMath.UnitScale(doc.ModelUnitSystem,UnitSystem.Millimeters)/denominator;
        foreach(var view in views)
        {
            var span=bounds.Diagonal;
            double horizontal=view==DefinedViewportProjection.Right?span.Y:span.X;
            double vertical=view==DefinedViewportProjection.Top?span.Y:span.Z;
            if(horizontal*paperMm>detailWidth*0.98 || vertical*paperMm>(top-bottom)*0.98)
                throw new ArgumentException("The selected geometry will not fit at this scale. Use a larger denominator or fewer views.");
        }
        var previous=doc.Views.ActiveView;
        var serial=BeginUndo(doc,"Create A3 sheet");
        RhinoPageView? page=null;
        var annotationIds=new List<Guid>();
        try
        {
            page=doc.Views.AddPageView(name,width*paperScale,height*paperScale)
                ?? throw new InvalidOperationException("Rhino could not create the layout.");
            using var attrs=new ObjectAttributes{Space=ActiveSpace.PageSpace,ViewportId=page.MainViewport.Id};
            Point3d P(double x,double y)=>new(x*paperScale,y*paperScale,0);
            void Keep(Guid id)
            {
                if(id==Guid.Empty)throw new InvalidOperationException("Rhino could not add sheet graphics.");
                annotationIds.Add(id);
            }
            void AddText(string text,double x,double y,double size)
            {
                using var annotation=new TextEntity{Plane=new Plane(P(x,y),Vector3d.ZAxis),PlainText=text,TextHeight=size*paperScale};
                Keep(doc.Objects.AddText(annotation,attrs));
            }
            Keep(doc.Objects.AddPolyline([P(inset,inset),P(width-inset,inset),P(width-inset,top),P(inset,top),P(inset,inset)],attrs));
            Keep(doc.Objects.AddLine(P(inset,32),P(width-inset,32),attrs));
            Keep(doc.Objects.AddLine(P(334,inset),P(334,32),attrs));
            AddText(title,17,19,4);
            AddText($"{number}   |   1:{denominator:0.##}",339,19,4);
            var details=new List<object>();
            for(int i=0;i<views.Length;i++)
            {
                double left=inset+i*(detailWidth+gutter);
                var projection=views[i];
                var detail=page.AddDetailView(projection.ToString(),new Point2d(left*paperScale,bottom*paperScale),
                    new Point2d((left+detailWidth)*paperScale,top*paperScale),projection)
                    ?? throw new InvalidOperationException("Rhino could not create a detail viewport.");
                page.SetActiveDetail(detail.Id);
                if(!detail.Viewport.ZoomBoundingBox(bounds) || !detail.CommitViewportChanges())
                    throw new InvalidOperationException("Rhino could not frame the detail.");
                var fresh=doc.Objects.FindId(detail.Id) as DetailViewObject??detail;
                if(!fresh.DetailGeometry.SetScale(denominator,UnitSystem.Millimeters,1,UnitSystem.Millimeters))
                    throw new InvalidOperationException("Rhino did not accept the requested detail scale.");
                fresh.DetailGeometry.IsProjectionLocked=true;
                if(!fresh.CommitChanges())throw new InvalidOperationException("Rhino could not lock the detail.");
                details.Add(new {id=fresh.Id,view=projection.ToString()});
                AddText(projection.ToString(),left+3,38,2.4);
            }
            page.SetPageAsActive();
            page.Redraw();
            return new {sheet_id=page.MainViewport.Id,name,width_mm=width,height_mm=height,scale_denominator=denominator,details,undo_serial=serial};
        }
        catch
        {
            foreach(var id in annotationIds)doc.Objects.Delete(id,true);
            page?.Close();
            throw;
        }
        finally
        {
            doc.EndUndoRecord(serial);
            if(previous is not null)doc.Views.ActiveView=previous;
        }
    }

    private static object ExportSheets(RhinoDoc doc,JsonElement args,string path)
    {
        var ids=Ids(args,"sheet_ids");
        if(ids.Length>20)throw new ArgumentException("Export at most 20 layouts per PDF.");
        var pages=doc.Views.GetPageViews().ToDictionary(v=>v.MainViewport.Id);
        if(ids.Any(id=>!pages.ContainsKey(id)))throw new ArgumentException("One or more requested layouts are no longer available.");
        var pdf=FilePdf.Create();
        foreach(var id in ids)
        {
            using var settings=new ViewCaptureSettings(pages[id],150);
            if(pdf.AddPage(settings)<0)throw new IOException("Rhino could not capture one of the selected layouts.");
        }
        pdf.Write(path);
        return new {path,pages=ids.Length,sheet_ids=ids,bytes=FileSize(path)};
    }

    private static string ReadLabel(JsonElement args,string field,int max)
    {
        var value=PlanValidator.Text(args,field).Trim();
        return value.Length is >0 && value.Length<=max && !value.Any(char.IsControl)?value:
            throw new ArgumentException($"Supply a short printable {field}.");
    }

    private static uint BeginUndo(RhinoDoc doc,string name)
    {
        if(doc.CurrentUndoRecordSerialNumber!=0)throw new InvalidOperationException("Finish the current Rhino operation first.");
        var serial=doc.BeginUndoRecord("AI Archi-Tec: "+name);
        return serial!=0?serial:throw new InvalidOperationException("Rhino Undo is unavailable.");
    }

    private static long FileSize(string path)
    {
        var info=new FileInfo(path);
        return info.Exists && info.Length>0?info.Length:throw new IOException("Rhino did not write the requested file.");
    }
}
