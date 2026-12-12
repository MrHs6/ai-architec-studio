using ArchiTec.Core;
using Rhino;
using Rhino.DocObjects;
using Rhino.FileIO;
using Rhino.Geometry;
using Environment=System.Environment;

namespace Studio.Native;

internal static class CadReference
{
    private static string LocalFile(JsonElement args,string root)
    {
        var path=Path.GetFullPath(args.GetProperty("path").GetString()??"");
        if(!path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
           Path.GetExtension(path).ToLowerInvariant() is not (".dwg" or ".dxf") || !File.Exists(path))
            throw new ArgumentException("Choose a CAD file from the Studio reference or transfer folder.");
        return path;
    }

    internal static object Inspect(JsonElement args)
    {
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AIArchiTec","History");
        var path=LocalFile(args,folder);
        using var scratch=RhinoDoc.CreateHeadless(null);
        if(!FileDwg.Read(path,scratch,new FileDwgReadOptions()))
            throw new IOException("Rhino could not read this DWG or DXF reference.");
        var entries=scratch.Objects.GetObjectList(ObjectType.AnyObject).Where(o=>!o.IsDeleted).ToArray();
        return new {file=Path.GetFileName(path),units=scratch.ModelUnitSystem.ToString(),object_count=entries.Length,
            types=entries.GroupBy(o=>o.ObjectType.ToString()).Select(g=>new {type=g.Key,count=g.Count()}).ToArray(),
            layers=entries.GroupBy(o=>scratch.Layers[o.Attributes.LayerIndex].FullPath)
                .OrderByDescending(g=>g.Count()).Take(80).Select(g=>new {name=g.Key,count=g.Count()}).ToArray()};
    }

    internal static object Transfer(RhinoDoc doc,JsonElement args,CancellationToken cancel)
    {
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"AI Archi-Tec","Exports");
        var path=LocalFile(args,folder);
        if(!Enum.TryParse<UnitSystem>(args.GetProperty("source_unit").GetString(),out var unit) ||
           unit is not (UnitSystem.Millimeters or UnitSystem.Centimeters or UnitSystem.Meters or UnitSystem.Inches or UnitSystem.Feet))
            throw new ArgumentException("Choose known units for the AutoCAD drawing.");
        if(doc.ModelUnitSystem is UnitSystem.None or UnitSystem.Unset or UnitSystem.CustomUnits)
            throw new ArgumentException("Set standard Rhino model units first.");
        using var scratch=RhinoDoc.CreateHeadless(null);
        scratch.ModelUnitSystem=unit;
        if(!FileDwg.Read(path,scratch,new FileDwgReadOptions()))throw new IOException("Rhino could not read the exported plan.");
        var curves=scratch.Objects.GetObjectList(ObjectType.Curve).Where(o=>!o.IsDeleted&&o.Geometry is Curve).Take(10001).ToArray();
        if(curves.Length is <1 or >10000)throw new IOException("The exported plan must contain 1–10,000 Rhino-readable curves.");
        if(doc.CurrentUndoRecordSerialNumber!=0)throw new InvalidOperationException("Finish the current Rhino operation first.");
        var serial=doc.BeginUndoRecord("AI Archi-Tec: Import AutoCAD plan");
        if(serial==0)throw new InvalidOperationException("Rhino Undo is unavailable.");
        var created=new List<Guid>();
        int createdLayer=-1;
        try
        {
            const string layerName="AutoCAD Plan";
            var layer=doc.Layers.FindName(layerName);
            if(layer is null)
            {
                createdLayer=doc.Layers.Add(new Layer{Name=layerName});
                if(createdLayer<0)throw new InvalidOperationException("Rhino could not add the plan layer.");
                layer=doc.Layers[createdLayer];
            }
            if(layer.IsLocked || !layer.IsVisible)throw new InvalidOperationException("The AutoCAD Plan layer is hidden or locked.");
            double scale=RhinoMath.UnitScale(scratch.ModelUnitSystem,doc.ModelUnitSystem);
            foreach(var entry in curves)
            {
                cancel.ThrowIfCancellationRequested();
                using var curve=((Curve)entry.Geometry).DuplicateCurve();
                if(!curve.IsValid || scale!=1&&!curve.Transform(Transform.Scale(Point3d.Origin,scale)))
                    throw new ArgumentException("The exported plan contains invalid curves.");
                using var attributes=new ObjectAttributes{LayerIndex=layer.Index,Name="AutoCAD plan curve"};
                attributes.SetUserString("AutoCAD.SourceLayer",scratch.Layers[entry.Attributes.LayerIndex].FullPath);
                var id=doc.Objects.AddCurve(curve,attributes);
                if(id==Guid.Empty)throw new InvalidOperationException("Rhino could not add a plan curve.");
                created.Add(id);
            }
            doc.Views.Redraw();
            return new {status="applied",document_id=doc.RuntimeSerialNumber,created,curve_count=created.Count,
                closed_curves=created.Count(id=>doc.Objects.FindId(id)?.Geometry is Curve {IsClosed:true}),
                source_units=unit.ToString(),target_units=doc.ModelUnitSystem.ToString(),layer=layerName,undo_serial=serial};
        }
        catch
        {
            foreach(var id in created)doc.Objects.Delete(id,true);
            if(createdLayer>=0)doc.Layers.Delete(createdLayer,true);
            throw;
        }
        finally{doc.EndUndoRecord(serial);}
    }
}
