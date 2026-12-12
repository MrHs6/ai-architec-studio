using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace Studio;
internal static class CadOperations
{
    // Commands are launched interactively; arguments are handled by AutoCAD's own UI.
    static readonly string[] Commands=("ARC ARRAY ATTDEF BEDIT BLOCK BOUNDARY BREAK CHAMFER CIRCLE COPY DIM DIMALIGNED DIMSTYLE DIST DIVIDE ELLIPSE EXPLODE EXTEND EXTRUDE FILLET HATCH HATCHEDIT ID INSERT INTERSECT JOIN LAYER LAYOUT LENGTHEN LINETYPE LIST LOFT MATCHPROP MEASUREGEOM MIRROR MLEADER MLEADERSTYLE MOVE MTEXT OFFSET OPTIONS 3DORBIT PAGESETUP PEDIT PLINE PLOT POINT POLYGON PRESSPULL PROPERTIES PURGE QSELECT RECTANG REGION REVOLVE ROTATE SCALE SECTIONPLANE SLICE SOLIDEDIT SPLINE STRETCH STYLE SUBTRACT SURFNETWORK SWEEP TABLE TEXT TRIM UCS UCSMAN UNION UNITS VIEW VIEWBASE VPORTS XLINE XREF ZOOM 3DALIGN 3DMOVE 3DROTATE ALIGN ANIPATH ATTEDIT ATTSYNC BATTORDER BCLOSE BREAKATPOINT CHANGE CHSPACE DATAEXTRACTION DATALINK DDCOLOR DIMBREAK DIMCONTINUE DIMDISASSOCIATE DIMEDIT DIMINSPECT DIMJOGLINE DIMLINEAR DIMORDINATE DIMOVERRIDE DIMREASSOCIATE DRAWORDER DRAWINGRECOVERY EDGESURF EXPORT EXTENDSURF FIND GROUP HIDE IMAGEATTACH ISOLATEOBJECTS LAYFRZ LAYISO LAYLCK LAYOFF LAYON LAYTHW LAYULK LAYUNISO LAYWALK MASSPROP MATCHCELL MERGE MODEL MVIEW NAVSWHEEL OVERKILL PDFATTACH PDFIMPORT PLAN POLYSOLID PROJECTGEOMETRY PROPERTIESCLOSE REFEDIT REVCLOUD ROTATE3D RULESURF SETBYLAYER SOLPROF SOLVIEW STRETCH SURFBLEND SURFEXTEND SURFFILLET SURFOFFSET SURFPATCH SURFTRIM TEXTEDIT UNGROUP UNISOLATEOBJECTS VIEWEDIT VISUALSTYLES VPCLIP WBLOCK WIPEOUT XCLIP").Split(' ');
    static readonly string[] Variables=("CLAYER CECOLOR CELTYPE CELTSCALE CELWEIGHT CANNOSCALE DIMSTYLE DIMSCALE DIMTXT DIMASZ LTSCALE PSLTSCALE MSLTSCALE INSUNITS LUNITS LUPREC AUNITS AUPREC OSMODE ORTHOMODE SNAPMODE GRIDMODE FILLMODE MIRRTEXT PLINEWID DYNMODE TEXTSIZE TILEMODE CTAB UCSNAME VIEWTWIST ANGBASE ANGDIR BLIPMODE CMLJUST CMLSCALE CMLSTYLE CONSTRAINTINFER DIMASSOC DIMDEC DIMDSEP DIMEXE DIMEXO DIMGAP DIMLUNIT DIMRND DIMSE1 DIMSE2 DIMTAD DIMTIH DIMTOH DIMTOL DIMZIN DYNINPUT GRIDDISPLAY GRIDMAJOR HPANG HPASSOC HPDLGMODE HPLAYER HPNAME HPSCALE LWDISPLAY MEASUREMENT OSNAPCOORD PICKADD PICKBOX PICKFIRST PLINEGEN POLARMODE POLARANG PDMODE PDSIZE SNAPANG SNAPSTYL SPLFRAME TEXTFILL TEXTJUST TRANSPARENCYDISPLAY").Split(' ');
    internal static void AddTools(JsonArray tools)
    {
        void Add(string name,string description,params string[] fields){
            var names=new[]{"document_id"}.Concat(fields).ToArray();
            var props=new JsonObject(); foreach(var field in names)props[field]=Wire.Node(new {type="string"});
            tools.Add(Wire.Node(new {name,description,inputSchema=new {type="object",properties=props,required=names,additionalProperties=false}}));
        }
        var coordinate=new {type="array",items=new {type="number"},minItems=2,maxItems=2};
        tools.Add(Wire.Node(new {name="create_polyline",description="Create a native planar polyline from WCS XY vertices in drawing units. Set elevation and closed for outlines or sections.",inputSchema=new {type="object",properties=new {document_id=new {type="string"},vertices=new {type="array",items=coordinate,minItems=2,maxItems=2000},elevation=new {type="number"},closed=new {type="boolean"}},required=new[]{"document_id","vertices","elevation","closed"},additionalProperties=false}}));
        var point3=new {type="array",items=new {type="number"},minItems=3,maxItems=3};
        void Place(string name,string description,object properties,string[] fields)=>
            tools.Add(Wire.Node(new {name,description,inputSchema=new {type="object",properties,required=fields,additionalProperties=false}}));
        var str=new {type="string"};var number=new {type="number"};
        Place("add_text","Place a single-line text annotation at a WCS point in model space.",new{document_id=str,position=point3,text=str,height=number},["document_id","position","text","height"]);
        Place("add_dimension","Create an aligned dimension in model space between two extension points, with the dimension line through position.",new{document_id=str,start=point3,end=point3,position=point3},["document_id","start","end","position"]);
        Place("create_box","Create a native 3D solid box centered at position in model space, using positive drawing-unit dimensions.",new{document_id=str,position=point3,length=number,width=number,height=number},["document_id","position","length","width","height"]);
        Place("insert_block","Insert an existing local block definition at a WCS point with a positive uniform scale and rotation in radians.",new{document_id=str,position=point3,block=str,scale=number,rotation=number},["document_id","position","block","scale","rotation"]);
        Add("set_entity_layer","Assign an entity by handle to an existing drawing layer.","handle","layer");
        Place("drawing_tools","List native AutoCAD command names, variables and layouts. Optionally filter commands by an English command name or substring.",
            new { document_id = str, query = str }, ["document_id"]);
        Add("open_drawing_tool","Start a native AutoCAD command listed by drawing_tools only when the user requests opening that command interactively. The user answers AutoCAD prompts. For automated editing and exporting use structured Studio tools and verify their receipts.","command");
        Add("inspect_entities","Inspect model space or the current pickfirst selection. Use model or selected and a zero-based offset. Returns handles, layer and bounding boxes.","scope","offset");
        Add("get_drawing_setting","Read a named design system variable listed by drawing_tools.","variable");
        Add("set_drawing_setting","Set a listed drawing variable with the host's current value type. Use a valid value in drawing units.","variable","value");
        Add("export_drawing","Export active layout to PDF, or model space objects to DWG or DXF. Returns a verified new file in Documents.","format");
    }
    internal static bool Handles(string tool)=>tool is "add_text" or "add_dimension" or "create_box" or "insert_block" or "create_polyline" or "set_entity_layer" or "drawing_tools" or "open_drawing_tool" or "inspect_entities" or "get_drawing_setting" or "set_drawing_setting" or "export_drawing";
    internal static JsonNode Run(object document,string tool,JsonNode args){
        dynamic doc=document;
        string Field(string key)=>(string?)args[key]??throw new ArgumentException(key);
        JsonNode Result(object data)=>Wire.Text(Wire.Node(data).ToJsonString());
        double Positive(string key){
            double value=(double)args[key]!;
            return double.IsFinite(value)&&value>0?value:throw new ArgumentException("Supply a positive "+key+".");
        }
        if(tool is "add_text" or "add_dimension" or "create_box" or "insert_block"){
            double[] position=WindowsAutomation.Point(args["position"]);
            dynamic entity;
            if(tool=="add_text")entity=doc.ModelSpace.AddText(Field("text"),position,Positive("height"));
            else if(tool=="create_box")entity=doc.ModelSpace.AddBox(position,Positive("length"),Positive("width"),Positive("height"));
            else if(tool=="add_dimension")entity=doc.ModelSpace.AddDimAligned(WindowsAutomation.Point(args["start"]),WindowsAutomation.Point(args["end"]),position);
            else{
                dynamic definition=doc.Blocks.Item(Field("block"));
                if((bool)definition.IsXRef||(bool)definition.IsLayout)throw new IOException("Choose a local block definition.");
                double scale=Positive("scale");
                entity=doc.ModelSpace.InsertBlock(position,(string)definition.Name,scale,scale,scale,(double)args["rotation"]!);
            }
            return Result(new {handle=(string)entity.Handle,kind=(string)entity.ObjectName});
        }
        if(tool=="create_polyline"){
            var vertices=args["vertices"]?.AsArray()??throw new ArgumentException("Supply XY vertices.");
            bool closed=(bool)args["closed"]!;
            if(vertices.Count<(closed?3:2)||vertices.Count>2000)throw new ArgumentException("Invalid vertex count.");
            var xy=new List<double>();
            foreach(var vertex in vertices){
                if(vertex is not JsonArray pair || pair.Count!=2)throw new ArgumentException("Supply XY pairs.");
                foreach(var n in pair){double v=(double)n!;if(!double.IsFinite(v))throw new ArgumentException("Invalid coordinate.");xy.Add(v);}
            }
            double elevation=(double)args["elevation"]!;
            dynamic poly=doc.ModelSpace.AddLightWeightPolyline(xy.ToArray());
            try{poly.Elevation=elevation;poly.Closed=closed;poly.Update();}
            catch{poly.Delete();throw;}
            return Result(new {handle=(string)poly.Handle,vertices=vertices.Count,elevation,closed});
        }
        if(tool=="set_entity_layer"){
            dynamic entity=doc.HandleToObject(Field("handle"));
            string layer=(string)doc.Layers.Item(Field("layer")).Name;
            entity.Layer=layer;
            return Result(new {handle=(string)entity.Handle,layer=(string)entity.Layer});
        }
        if(tool=="drawing_tools"){
            var layouts=new List<string>();foreach(dynamic l in doc.Layouts)layouts.Add((string)l.Name);
            var blocks=new List<string>();foreach(dynamic block in doc.Blocks)if(!(bool)block.IsLayout && !(bool)block.IsXRef && !((string)block.Name).StartsWith("*"))blocks.Add((string)block.Name);
            var available = Variables.Where(name => { try { return doc.GetVariable(name) != null; } catch (System.Runtime.InteropServices.COMException) { return false; } }).ToArray();
            string[] installed = CadMenuCommands.Read((object)doc.Application);
            var commands = Commands.Union(installed, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var query = ((string?)args["query"] ?? "").Trim();
            return Result(new {commands=commands.Where(name => name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray(),
                command_count=commands.Length, menu_commands=installed.Length, variables=available,layouts,blocks,active_layout=(string)doc.ActiveLayout.Name});
        }
        if(tool=="open_drawing_tool"){
            string command=Field("command").ToUpperInvariant();
            if(!Commands.Contains(command) && !CadMenuCommands.Read((object)doc.Application).Contains(command))
                throw new ArgumentException("Choose a listed CAD command.");
            if(Convert.ToInt32(doc.GetVariable("CMDACTIVE"))!=0)throw new IOException("Finish the current AutoCAD command first.");
            doc.PostCommand("_."+command+" ");
            return Result(new {command,status="queued",completion="Follow the AutoCAD command prompts."});
        }
        if(tool is "get_drawing_setting" or "set_drawing_setting"){
            var name=Field("variable").ToUpperInvariant();
            if(!Variables.Contains(name))throw new ArgumentException("Choose a listed drawing variable.");
            object current=doc.GetVariable(name);
            if(tool=="set_drawing_setting") doc.SetVariable(name,Convert.ChangeType(Field("value"),current.GetType(),CultureInfo.InvariantCulture));
            return Result(new {name,value=(object)doc.GetVariable(name)});
        }
        if(tool=="inspect_entities"){
            string scope=Field("scope");
            if(scope!="selected"&&scope!="model")throw new ArgumentException("Choose selected or model.");
            dynamic items=scope=="selected"?doc.PickfirstSelectionSet:doc.ModelSpace;
            int count=items.Count;
            if(!int.TryParse(Field("offset"),out var offset)||offset<0||offset>count)throw new ArgumentException("Invalid offset.");
            var rows=new List<object>();
            for(int i=offset;i<count&&rows.Count<100;i++){
                dynamic e=items.Item(i);object? min=null,max=null;
                try{e.GetBoundingBox(out min,out max);}catch(System.Runtime.InteropServices.COMException){}
                rows.Add(new {handle=(string)e.Handle,kind=(string)e.ObjectName,layer=(string)e.Layer,min,max});
            }
            return Result(new {count,entities=rows,next_offset=offset+rows.Count<count?(int?)(offset+rows.Count):null});
        }
        var format=Field("format").ToUpperInvariant();
        if(format!="PDF"&&format!="DWG"&&format!="DXF")throw new ArgumentException("Choose PDF, DXF or DWG.");
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"AI Archi-Tec","Exports",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"Drawing."+format.ToLowerInvariant());
        if(format=="PDF"){
            object background=doc.GetVariable("BACKGROUNDPLOT");
            string pc3=Path.Combine((string)doc.Application.Preferences.Files.PrinterConfigPath,"DWG To PDF.pc3");
            if(!File.Exists(pc3))throw new FileNotFoundException("DWG To PDF.pc3 is not installed.",pc3);
            try{doc.SetVariable("BACKGROUNDPLOT",(short)0);if(!(bool)doc.Plot.PlotToFile(file,pc3))throw new IOException("Plot cancelled or failed.");}
            finally{doc.SetVariable("BACKGROUNDPLOT",background);}
        }else{
            dynamic set=doc.SelectionSets.Add("ARCHITEC_"+Guid.NewGuid().ToString("N"));
            try{
                set.Select(5,Type.Missing,Type.Missing,new short[]{410},new object[]{"Model"});
                if((int)set.Count==0)throw new IOException("Model space is empty.");
                if(format=="DWG")doc.WBlock(file,set);
                else doc.Export(Path.Combine(folder,"Drawing"),"DXF",set);
            }finally{set.Delete();}
        }
        if (format == "PDF") CadPdfMetadata.Repair(file);
        var info=new FileInfo(file);
        if(!info.Exists||info.Length==0)throw new IOException("AutoCAD did not produce the requested file.");
        return Result(new {format,path=file,bytes=info.Length});
    }
}
