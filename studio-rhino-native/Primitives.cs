using ArchiTec.Core;
using Rhino.Geometry;

namespace ArchiTec.RhinoPlugin;

internal static class Primitives
{
    private static readonly Dictionary<string,string[]> Dimensions = new(StringComparer.Ordinal)
    {
        ["point"]=[], ["circle"]=["radius"], ["arc"]=["radius","angle_degrees"],
        ["ellipse"]=["radius","minor_radius"], ["rectangle"]=["width","height"],
        ["polygon"]=["radius","sides"], ["sphere"]=["radius"], ["cylinder"]=["radius","height"],
        ["cone"]=["radius","height"], ["torus"]=["radius","minor_radius"]
    };

    internal static void Validate(JsonElement parameters)
    {
        var kind=PlanValidator.Text(parameters,"kind");
        if(!Dimensions.TryGetValue(kind,out var dimensions))throw new ArgumentException("Choose a supported Rhino primitive.");
        PlanValidator.Point(parameters,"origin");
        if(parameters.TryGetProperty("normal",out _))PlanValidator.Point(parameters,"normal");
        foreach(var property in parameters.EnumerateObject())
            if(property.Name is not ("kind" or "origin" or "normal" or "layer" or "name") && !dimensions.Contains(property.Name))
                throw new ArgumentException($"'{property.Name}' is not a parameter for {kind}.");
        foreach(var dimension in dimensions)
            if(PlanValidator.Number(parameters,dimension)<=0)throw new ArgumentException($"'{dimension}' must be positive.");
        if(kind=="polygon")
        {
            double count=PlanValidator.Number(parameters,"sides");
            if(count!=Math.Truncate(count) || count is <3 or >256)throw new ArgumentException("Use 3–256 polygon sides.");
        }
        if(kind=="arc" && PlanValidator.Number(parameters,"angle_degrees")>=360)
            throw new ArgumentException("Arc sweep must be below 360 degrees. Use a circle for a full turn.");
        if(kind=="torus" && PlanValidator.Number(parameters,"minor_radius")>=PlanValidator.Number(parameters,"radius"))
            throw new ArgumentException("The tube radius must be smaller than the torus major radius.");
    }

    internal static GeometryBase Create(JsonElement parameters,double scale)
    {
        string kind=PlanValidator.Text(parameters,"kind");
        double n(string field)=>PlanValidator.Number(parameters,field);
        double d(string field)=>n(field)*scale;
        var xyz=PlanValidator.Point(parameters,"origin");
        var origin=new Point3d(xyz[0]*scale,xyz[1]*scale,xyz[2]*scale);
        var direction=Vector3d.ZAxis;
        if(parameters.TryGetProperty("normal",out _))
        {
            var vector=PlanValidator.Point(parameters,"normal");
            direction=new Vector3d(vector[0],vector[1],vector[2]);
            if(!direction.Unitize())throw new ArgumentException("The primitive normal cannot be zero.");
        }
        var plane=new Plane(origin,direction);
        GeometryBase? geometry=kind switch
        {
            "point"=>new Point(origin),
            "circle"=>new Circle(plane,d("radius")).ToNurbsCurve(),
            "arc"=>new Arc(new Circle(plane,d("radius")),n("angle_degrees")*Math.PI/180).ToNurbsCurve(),
            "ellipse"=>new Ellipse(plane,d("radius"),d("minor_radius")).ToNurbsCurve(),
            "rectangle"=>new Rectangle3d(plane,d("width"),d("height")).ToNurbsCurve(),
            "polygon"=>Polygon(plane,d("radius"),(int)n("sides")),
            "sphere"=>new Sphere(origin,d("radius")).ToBrep(),
            "cylinder"=>new Cylinder(new Circle(plane,d("radius")),d("height")).ToBrep(true,true),
            "cone"=>new Cone(plane,d("height"),d("radius")).ToBrep(true),
            "torus"=>new Torus(plane,d("radius"),d("minor_radius")).ToBrep(),
            _=>throw new ArgumentException("Unsupported primitive.")
        };
        return geometry ?? throw new InvalidOperationException("Rhino could not construct the primitive.");
    }

    private static PolylineCurve Polygon(Plane plane,double radius,int sides)
    {
        var points=Enumerable.Range(0,sides).Select(i=>
        {
            double angle=2*Math.PI*i/sides;
            return plane.PointAt(radius*Math.Cos(angle),radius*Math.Sin(angle));
        }).ToList();
        points.Add(points[0]);
        return new PolylineCurve(points);
    }
}
