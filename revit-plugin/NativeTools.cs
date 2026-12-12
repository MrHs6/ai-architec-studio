using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ArchiTec.Revit;
public sealed partial class DesktopConnection
{
    private static Element Resolve(Document doc, string key) =>
        key == "project" ? doc.ProjectInformation : key == "active" ? doc.ActiveView :
        doc.GetElement(key) ?? throw new ArgumentException("Element is no longer in this document.");

    private static object InspectNative(Document doc, JsonElement args, string tool)
    {
        if (tool == "inspect_parameters")
        {
            var e = Resolve(doc, args.GetProperty("element_id").GetString()!);
            return new { element_id=e.UniqueId, parameters=e.Parameters.Cast<Parameter>().Select(p=>new {
                id=p.Id.ToString(), name=p.Definition.Name, storage=p.StorageType.ToString(), writable=!p.IsReadOnly,
                value=p.StorageType==StorageType.String?p.AsString():p.AsValueString(),
                reference=p.StorageType==StorageType.ElementId?doc.GetElement(p.AsElementId())?.UniqueId:null
            }).ToArray() };
        }
        var query=args.GetProperty("query").GetString()??"";
        bool Match(string? s)=>s?.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
        if(tool=="find_commands")return Enum.GetNames(typeof(PostableCommand)).Where(Match).OrderBy(n=>n).ToArray();
        if(!int.TryParse(args.GetProperty("offset").GetString(),out var offset)||offset<0)throw new ArgumentException("Invalid offset.");
        using var all=new FilteredElementCollector(doc);
        var page=all.WherePasses(new LogicalOrFilter(new ElementIsElementTypeFilter(),new ElementIsElementTypeFilter(true)))
            .Where(e=>Match(e.Name)||Match(e.Category?.Name)).Skip(offset).Take(101).ToArray();
        return new {elements=page.Take(100).Select(e=>new {id=e.UniqueId,name=e.Name,category=e.Category?.Name,kind=e.GetType().Name}), next_offset=page.Length>100?(int?)(offset+100):null};
    }
    private static object DynamoGraphs(string edition,string tool,JsonElement args, UIApplication? app=null)
    {
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Autodesk","RVT "+edition,"Dynamo","Samples","en-US");
        string Relative(string path)=>path.Substring(root.Length+1).Replace((char)92,'/');
        if(tool=="list_dynamo_graphs")
            return Directory.Exists(root)?Directory.GetFiles(root,"*.dyn",SearchOption.AllDirectories).Select(Relative).OrderBy(n=>n).ToArray():Array.Empty<string>();
        var graphName=args.GetProperty("graph").GetString()??"";
        var filename=Path.GetFullPath(Path.IsPathRooted(graphName)?graphName:Path.Combine(root,graphName));
        if(!Path.IsPathRooted(graphName) && !filename.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Supply an installed sample name or an absolute local .dyn file path.");
        if(filename.StartsWith(new string((char)92,2)) || !string.Equals(Path.GetExtension(filename),".dyn",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Supply a local .dyn file.");
        var fileInfo=new FileInfo(filename);
        if(!fileInfo.Exists || fileInfo.Length>32*1024*1024)throw new IOException("Graph is missing or larger than 32 MB.");
        if(tool=="run_dynamo_graph") return DynamoRunner.Run(app!, filename, root);
        if(tool is "prepare_dynamo_graph" or "run_dynamo_with_inputs")
        {
            var graph=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(filename))!.AsObject();
            Dictionary<string, string> overrides = tool == "prepare_dynamo_graph"
                ? new() { [Text(args, "input_id")] = args.GetProperty("value").GetString()! }
                : JsonSerializer.Deserialize<Dictionary<string, string>>(args.GetProperty("inputs").GetRawText())!;
            if (overrides.Count is < 1 or > 100)
                throw new ArgumentException("Supply 1 to 100 published Dynamo inputs.");
            foreach (var pair in overrides)
            {
                var id = Guid.Parse(pair.Key);
                bool Match(System.Text.Json.Nodes.JsonNode? item) =>
                    Guid.TryParse((string?)item?["Id"], out var itemId) && id == itemId;
                var input = graph["Inputs"]!.AsArray().SingleOrDefault(Match)
                    ?? throw new ArgumentException($"Published input {pair.Key} was not found.");
                var node = graph["Nodes"]!.AsArray().Single(Match)!;
                var value = pair.Value;
                var kind = ((string?)node["ConcreteType"])?.Split(',')[0];
                if (kind == "CoreNodeModels.Input.DoubleInput" &&
                    double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) &&
                    !double.IsInfinity(number) && !double.IsNaN(number))
                    node["InputValue"] = number;
                else if (kind == "CoreNodeModels.Input.StringInput")
                    node["InputValue"] = value;
                else if (kind == "CoreNodeModels.Input.BoolSelector" && bool.TryParse(value, out var flag))
                    node["InputValue"] = flag;
                else throw new ArgumentException($"Input {pair.Key} requires a compatible Number, String or Boolean value.");
                input["Value"] = value;
            }
            if(graph["View"]?["Dynamo"] is System.Text.Json.Nodes.JsonObject settings)settings["RunType"]="Manual";
            if (tool == "run_dynamo_with_inputs")
            {
                // Keep the source directory so relative file and graph references still resolve.
                var temp = Path.Combine(Path.GetDirectoryName(filename)!, "Studio-" + Guid.NewGuid().ToString("N") + ".dyn");
                try
                {
                    File.WriteAllText(temp, graph.ToJsonString());
                    var result = DynamoRunner.Run(app!, temp, root, filename, overrides);
                    return result;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            graph["Bindings"]=new System.Text.Json.Nodes.JsonArray();
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"AI Archi-Tec","Exports",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var file=Path.Combine(folder,Path.GetFileName(filename));
            File.WriteAllText(file,graph.ToJsonString());
            return new {path=file,updated_input=overrides.Keys.Single(),status="prepared",next="Use run_dynamo_graph to evaluate this copy inside Revit."};
        }
        using var graphDoc=JsonDocument.Parse(File.ReadAllText(filename));
        var data=graphDoc.RootElement;
        return new {graph=graphName,path=filename,inputs=data.TryGetProperty("Inputs",out var inputs)?inputs.Clone():(JsonElement?)null,
            nodes=data.GetProperty("Nodes").EnumerateArray().Select(n=>new {id=n.GetProperty("Id").GetString(),type=n.TryGetProperty("ConcreteType",out var concrete)?concrete.GetString():null}).ToArray(),
            connections=data.GetProperty("Connectors").GetArrayLength()};
    }

    private static object BuildFootprint(Document doc,JsonElement args,bool floor)
    {
        double Feet(double metres)=>UnitUtils.ConvertToInternalUnits(metres,UnitTypeId.Meters);
        var footprint=args.GetProperty("footprint");
        if(footprint.GetArrayLength()<3 || footprint.GetArrayLength()>256)throw new ArgumentException("Supply 3 to 256 footprint points.");
        var z=Feet(args.GetProperty("base_m").GetDouble());
        var height=floor?1:Feet(args.GetProperty("height_m").GetDouble());
        if(height<=0)throw new ArgumentException("Height must be positive.");
        var pts=footprint.EnumerateArray().Select(p=>p.GetArrayLength()==2?new XYZ(Feet(p[0].GetDouble()),Feet(p[1].GetDouble()),z):throw new ArgumentException("Each footprint point must contain X and Y.")).ToArray();
        var loop=new CurveLoop();
        for(int i=0;i<pts.Length;i++)loop.Append(Line.CreateBound(pts[i],pts[(i+1)%pts.Length]));
        if(floor)
        {
            var level=Resolve(doc,args.GetProperty("level_id").GetString()!) as Level??throw new ArgumentException("Choose a level.");
            var type=Floor.GetDefaultFloorType(doc,false);
            using var transaction=new Transaction(doc,"AI Archi-Tec · Floor");
            transaction.Start();
            var slab=Floor.Create(doc,new[]{loop},type,level.Id);
            var offset=slab.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM);
            if(offset==null||!offset.Set(z-level.Elevation))throw new InvalidOperationException("The floor offset could not be set.");
            if(transaction.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Floor creation failed.");
            return new {element_id=slab.UniqueId,level=level.Name,type=doc.GetElement(type).Name};
        }
        var solid=GeometryCreationUtilities.CreateExtrusionGeometry(new[]{loop},XYZ.BasisZ,height);
        using var tx=new Transaction(doc,"AI Archi-Tec · Extruded footprint");
        tx.Start();
        var shape=DirectShape.CreateElement(doc,new ElementId(BuiltInCategory.OST_GenericModel));
        shape.SetShape(new GeometryObject[]{solid});
        if(tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Extrusion did not commit.");
        return new {element_id=shape.UniqueId,category=shape.Category.Name,volume_m3=UnitUtils.ConvertFromInternalUnits(solid.Volume,UnitTypeId.CubicMeters)};
    }

    private static object RunNative(UIApplication app,Document doc,JsonElement args,string tool)
    {
        string Field(string k)=>args.GetProperty(k).GetString()??throw new ArgumentException(k);
        if(tool is "prepare_dynamo_graph" or "run_dynamo_graph" or "run_dynamo_with_inputs")return DynamoGraphs(app.Application.VersionNumber,tool,args,app);
        if (tool is "reinforce_selected_frame" or "reinforce_selected_slab")
            return ReinforceSelected(app.ActiveUIDocument, args, tool == "reinforce_selected_slab");
        if (tool == "export_reinforcement_drawings") return ReinforcementDrawings(app.ActiveUIDocument, args);
        if (tool is "create_duct_segment" or "create_pipe_segment" or "create_conduit_segment" or "create_cable_tray_segment")
            return CreateServiceSegment(doc, args, tool);
        if (tool is "create_concrete_slab" or "create_concrete_beam" or "create_concrete_column")
            return CreateConcreteMember(doc, args, tool);
        if (tool == "create_rebar_bar_type") return CreateRebarBarType(doc, args);
        if (tool == "add_selected_straight_rebar") return AddSelectedRebar(app.ActiveUIDocument, args);
        if (tool is "edit_selected_wall" or "edit_selected_opening" or "edit_selected_stair")
            return EditSelectedElement(app.ActiveUIDocument, args, tool);
        if (tool == "add_selected_stair_railings") return AddSelectedStairRailings(app.ActiveUIDocument, args);
        if (tool is "create_door_family" or "create_window_family") return CreateHostedFamily(app, args, tool == "create_door_family");
        if (tool == "create_switchback_stair") return CreateSwitchbackStair(doc, args);
        if (tool == "duplicate_wall_type") return DuplicateWallType(doc, args);
        if (tool == "focus_element") return FocusElement(app.ActiveUIDocument, args);
        if (tool == "load_family_rfa") return LoadFamily(doc, args);
        if (tool is "create_level" or "create_grid") return CreateDatum(doc, args, tool);
        if (tool == "revise_selected_family") return ReviseSelectedFamily(app.ActiveUIDocument, args);
        if (tool is "create_shape_family" or "create_parametric_family") return CreateParametricFamily(app, args);
        if (tool == "create_wall_section_sheet") return CreateWallSectionSheet(doc, args);
        if (tool == "place_hosted_opening") return PlaceHostedOpening(doc, args);
        if (tool == "create_straight_stair") return CreateStraightStair(doc, args);
        if (tool == "export_ifc") return ExportIfc(doc);
        if(tool is "extrude_footprint" or "create_floor")return BuildFootprint(doc,args,tool=="create_floor");
        if(tool=="activate_view"){
            var target=Resolve(doc,Field("view_id")) as View??throw new ArgumentException("Choose a view.");
            app.ActiveUIDocument.ActiveView=target;
            return new {active_view=app.ActiveUIDocument.ActiveView.UniqueId,name=target.Name};
        }
        if(tool=="open_command")
        {
            var name=Field("command");
            if(!Enum.GetNames(typeof(PostableCommand)).Contains(name))throw new ArgumentException("Choose a name from find_commands.");
            var id=RevitCommandId.LookupPostableCommandId((PostableCommand)Enum.Parse(typeof(PostableCommand),name));
            if(id==null||!app.CanPostCommand(id))throw new InvalidOperationException("Command cannot be posted in this context.");
            app.PostCommand(id);
            return new {command=name,status="queued",completion="Inspect the host after Revit processes the command."};
        }
        if(tool=="export_view")
        {
            var view=Resolve(doc,Field("view_id")) as View;
            if(view==null||view.IsTemplate||!view.CanBePrinted)throw new ArgumentException("Choose a printable view or sheet.");
            var format=Field("format").ToUpperInvariant();
            if(format!="PDF"&&format!="DWG")throw new ArgumentException("Choose PDF or DWG.");
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"AI Archi-Tec","Exports",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var ids=new List<ElementId>{view.Id};
            bool ok;
            if(format=="PDF"){using var options=new PDFExportOptions{Combine=true,FileName="View"};ok=doc.Export(folder,ids,options);}
            else {using var options=new DWGExportOptions();ok=doc.Export(folder,"View",ids,options);}
            var files=Directory.GetFiles(folder).Where(f=>new FileInfo(f).Length>0).ToArray();
            if(!ok||!files.Any(f=>string.Equals(Path.GetExtension(f),"."+format,StringComparison.OrdinalIgnoreCase)))throw new IOException("Revit did not produce the requested file.");
            return new {view=view.Name,format,files};
        }
        var element=Resolve(doc,Field("element_id"));
        var p=element.Parameters.Cast<Parameter>().SingleOrDefault(x=>x.Id.ToString()==Field("parameter_id"));
        if(p==null||p.IsReadOnly)throw new ArgumentException("Parameter missing or read-only.");
        var value=Field("value");
        using var tx=new Transaction(doc,"AI Archi-Tec · Set "+p.Definition.Name);
        tx.Start();
        bool changed=p.StorageType switch {
            StorageType.String=>p.Set(value),
            StorageType.Integer when int.TryParse(value,out int n)=>p.Set(n),
            StorageType.ElementId=>p.Set(Resolve(doc,value).Id),
            StorageType.Integer or StorageType.Double=>p.SetValueString(value),
            _=>false
        };
        if(!changed||tx.Commit()!=TransactionStatus.Committed)throw new InvalidOperationException("Parameter update did not commit.");
        return new {element_id=element.UniqueId,parameter=p.Definition.Name,value=p.StorageType==StorageType.String?p.AsString():p.AsValueString()};
    }
}
