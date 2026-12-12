using ArchiTec.Core;
using Rhino.Geometry;

namespace ArchiTec.RhinoPlugin;

internal static class SubDWorkflow
{
    internal static GeometryBase Create(string tool,JsonElement args,double scale,GeometryBase? source)
    {
        if(tool=="create_subd_box")
        {
            double Size(string key)=>PlanValidator.Number(args,key)*scale;
            var xyz=PlanValidator.Point(args,"origin");
            var plane=new Plane(new Point3d(xyz[0]*scale,xyz[1]*scale,xyz[2]*scale),Vector3d.ZAxis);
            var box=new Box(plane,new Interval(0,Size("width")),new Interval(0,Size("depth")),new Interval(0,Size("height")));
            var segments=args.GetProperty("segments").GetInt32();
            using var cage=Mesh.CreateFromBox(box,segments,segments,segments)
                ?? throw new InvalidOperationException("Rhino could not build the box control net.");
            return FromMesh(cage);
        }
        if(tool=="create_subd_from_mesh")
            return FromMesh(source as Mesh ?? throw new ArgumentException("Choose a mesh control net."));
        if(source is not SubD subd)throw new ArgumentException("Choose a Rhino SubD object.");
        if(tool=="create_subd_conversion")
        {
            GeometryBase? result=args.GetProperty("format").GetString()=="brep"?subd.ToBrep():Mesh.CreateFromSubD(subd,3);
            return result ?? throw new InvalidOperationException("Rhino could not convert the SubD surface.");
        }
        var levels=args.GetProperty("levels").GetInt32();
        if((long)subd.Faces.Count*(1L<<(2*levels))>100000)
            throw new ArgumentException("Subdivide a smaller control net or use fewer levels.");
        var copy=(SubD)subd.Duplicate();
        if(copy.Subdivide(levels))return copy;
        copy.Dispose();
        throw new InvalidOperationException("Rhino could not refine the SubD.");
    }

    private static SubD FromMesh(Mesh mesh)
    {
        if(mesh.Faces.Count>100000)throw new ArgumentException("Use a control net with at most 100,000 faces.");
        return SubD.CreateFromMesh(mesh) ?? throw new ArgumentException("Rhino could not make a SubD from this control net.");
    }
}
