"""Run this connector from Blender's Text Editor or 3ds Max's Run Script."""
import builtins
import json
import math
import os
import time
import uuid
from itertools import islice
from pathlib import Path

try:
    import bpy
    host = "Blender"
    version = bpy.app.version_string
except ImportError:
    try:
        import FreeCAD as App
        import FreeCADGui as Gui
        import Mesh
        host = "FreeCAD"
        version = ".".join(App.Version()[:2])
    except ImportError:
        try:
            import maya.cmds as cmds
            import maya.api.OpenMaya as om
            host = "Maya"
            version = str(cmds.about(version=True)).split()[0]
        except ImportError:
            from pymxs import runtime as rt
            host = "3ds Max"
            version = str(int(rt.maxVersion()[0]) // 1000 + 1998)
    try:
        from PySide6.QtCore import QTimer
    except ImportError:
        try:
            from PySide2.QtCore import QTimer
        except ImportError:
            from PySide.QtCore import QTimer

studio_root = Path(os.environ["LOCALAPPDATA"]) / "AIArchiTec"
base = studio_root / "Sessions" / host / str(os.getpid())
base.mkdir(parents=True, exist_ok=True)
(base / "host.json").write_text(json.dumps(dict(pid=os.getpid(), version=version)), encoding="utf-8")
receipts = {}
active_document = None
document_token = None
last_status = None


def max_document():
    filename = str(rt.maxFileName)
    view = rt.viewport.getType()
    view_name = str(view).lstrip("#") if view else None
    if view_name and view_name.startswith("view_"):
        view_name = view_name[5:]
    if view_name == "persp_user":
        view_name = "perspective"
    elif view_name == "iso_user":
        view_name = "orthographic"
    return dict(document=filename or "Untitled", file=os.path.join(str(rt.maxFilePath), filename) if filename else "",
                view=view_name.replace("_", " ").capitalize() if view_name else None)


def max_analysis():
    selected_count = int(rt.selection.count)
    source = rt.selection if selected_count else rt.geometry
    source_count = int(source.count)
    samples = []
    world = rt.Matrix3(1)
    for node in islice(source, 24):
        bounds = None
        try:
            low, high = rt.nodeGetBoundingBox(node, world)
            dimensions = [float(getattr(high, axis) - getattr(low, axis)) for axis in ("x", "y", "z")]
            if all(math.isfinite(value) and value >= 0 for value in dimensions):
                bounds = dimensions
        except (RuntimeError, ValueError):
            pass
        samples.append(dict(name=str(node.name), type=str(rt.classOf(node)), bounds_xyz_system_units=bounds))
    return dict(scene_object_count=int(rt.objects.count), selection_count=selected_count,
                sample_scope="selection" if selected_count else "scene geometry",
                sample_truncated=source_count > len(samples), samples=samples)


def blender_document():
    scene = bpy.context.scene
    return dict(document=os.path.basename(bpy.data.filepath) or "Untitled", view=scene.name)


def publish_status():
    global last_status
    details = blender_document() if host == "Blender" else max_document()
    status = dict(schema=1, pid=os.getpid(), edition=version, **details)
    if status != last_status:
        folder = studio_root / "HostContext" / host
        folder.mkdir(parents=True, exist_ok=True)
        path = folder / (str(os.getpid()) + ".json")
        temp = path.with_suffix(".tmp")
        temp.write_text(json.dumps(status), encoding="utf-8")
        temp.replace(path)
        last_status = status


def execute(command, args):
    global active_document, document_token
    if host == "FreeCAD":
        scene = App.ActiveDocument
        if scene is None:
            raise ValueError("Open a FreeCAD document first.")
        if scene is not active_document:
            active_document, document_token = scene, str(uuid.uuid4())
        doc = document_token
        selected = [obj.Name for obj in Gui.Selection.getSelection()]
    elif host == "Maya":
        if document_token is None:
            document_token = str(uuid.uuid4())
        doc = document_token
        selected = cmds.ls(selection=True, long=True) or []
    elif host == "Blender":
        scene = bpy.context.scene
        # A file load may reuse a scene pointer. Never carry a write token across loads.
        doc = f"{os.getpid()}:{document_token}:{scene.as_pointer()}:{getattr(scene, 'session_uid', '')}"
        selected = [o.name for o in bpy.context.view_layer.objects if o.select_get()]
    else:
        doc = str(os.getpid()) + ":" + document_token + ":" + str(rt.maxFilePath) + str(rt.maxFileName)
        selected = [str(o.name) for o in islice(rt.selection, 100)]
    if command == "get_context":
        context = dict(document_id=doc, process_id=os.getpid(), host=host, version=version, selected=selected,
                       units="mm" if host == "FreeCAD" else "cm" if host == "Maya" else "native scene coordinates")
        if host == "Blender":
            context.update(blender_document())
            context.update(selection_count=len(selected), selected=selected[:100],
                           unit_system=scene.unit_settings.system, scale_length=scene.unit_settings.scale_length,
                           units="Blender units", scene_object_count=len(scene.objects))
        if host == "3ds Max":
            context.update(max_document())
            context.update(analysis=max_analysis(), system_unit=str(rt.units.SystemType),
                           system_unit_scale=float(rt.units.SystemScale))
        return context
    if args.get("document_id") != doc:
        raise ValueError("The active document changed. Inspect it again before editing or exporting.")
    if host == "3ds Max" and command in ("save_copy","export_obj","render_png"):
        key = (doc, str(uuid.UUID(args["request_id"])), command)
        if key in receipts:
            return receipts[key]
        folder = Path(os.environ["LOCALAPPDATA"]) / "AIArchiTec" / "Exports" / key[1]
        folder.mkdir(parents=True, exist_ok=True)
        path = folder / {"save_copy":"model.max","export_obj":"model.obj","render_png":"view.png"}[command]
        if path.exists():
            raise ValueError("Output already exists. Inspect the existing file.")
        if command == "save_copy":
            rt.saveMaxFile(str(path), useNewFile=False)
        elif command == "export_obj":
            rt.exportFile(str(path), rt.Name("noPrompt"), selectedOnly=False)
        else:
            bitmap = rt.render(outputfile=str(path), vfb=False)
            rt.close(bitmap)
        if not path.is_file() or path.stat().st_size == 0:
            raise ValueError("Host produced no output file")
        receipts[key] = dict(path=str(path), bytes=path.stat().st_size)
        return receipts[key]
    if command != "create_mesh":
        raise ValueError("Unsupported scene command.")
    token = (doc,str(uuid.UUID(args["request_id"])))
    if token in receipts:
        return receipts[token]
    verts, faces = args["vertices"], args["faces"]
    if not 3 <= len(verts) <= 20000 or not 1 <= len(faces) <= 30000:
        raise ValueError("Unsupported mesh size")
    if any(len(v)!=3 or any(not isinstance(x,(int,float)) or not abs(x)<1e9 for x in v) for v in verts):
        raise ValueError("Invalid vertex")
    if any(len(f)!=3 or len(set(f))!=3 or any(type(i)!=int or not 0<=i<len(verts) for i in f) for f in faces):
        raise ValueError("Invalid triangle")
    name = str(args["name"])[:120]
    if host == "FreeCAD":
        triangles = [[App.Vector(*verts[i]) for i in face] for face in faces]
        mesh = Mesh.Mesh(triangles)
        scene.openTransaction("Create Studio mesh")
        try:
            obj = scene.addObject("Mesh::Feature", "StudioMesh")
            obj.Label = name
            obj.Mesh = mesh
            scene.recompute()
            created = obj.Name
            scene.commitTransaction()
        except Exception:
            scene.abortTransaction()
            raise
    elif host == "Maya":
        mesh_fn = om.MFnMesh()
        old_selection = om.MGlobal.getActiveSelectionList()
        try:
            mesh_obj = mesh_fn.create([om.MPoint(*v) for v in verts], [3] * len(faces), [i for face in faces for i in face])
            # With no parent supplied MFnMesh returns the new transform.
            created = cmds.rename(om.MFnDagNode(mesh_obj).fullPathName(), name or "StudioMesh")
        finally:
            om.MGlobal.setActiveSelectionList(old_selection)
    elif host == "Blender":
        mesh = bpy.data.meshes.new(name)
        obj = None
        try:
            mesh.from_pydata(verts, [], faces)
            mesh.update()
            obj = bpy.data.objects.new(name, mesh)
            scene.collection.objects.link(obj)
        except Exception:
            if obj is not None:
                bpy.data.objects.remove(obj, do_unlink=True)
            bpy.data.meshes.remove(mesh)
            raise
    else:
        obj = rt.mesh(vertices=[rt.Point3(*v) for v in verts], faces=[rt.Point3(*(i+1 for i in f)) for f in faces])
        obj.name = name
        rt.update(obj)
    result = dict(created=created if host in ("FreeCAD", "Maya") else str(obj.name), triangles=len(faces), vertices=len(verts))
    receipts[token] = result
    return result

def process_requests():
    (base / "heartbeat").touch()
    if host in ("3ds Max", "Blender"):
        try:
            publish_status()
        except Exception:
            # Keep processing requests when the context strip cannot be updated.
            pass
    for request in islice(base.glob("*.req"), 4):
        # Claim before dispatch so a failed response write cannot replay a host operation.
        p = request.with_suffix(".working")
        try:
            request.rename(p)
        except OSError:
            continue
        out = p.with_suffix(".out")
        try:
            req = json.loads(p.read_text(encoding="utf-8-sig"))
            if req["expires"] < time.time(): raise ValueError("Expired")
            reply = execute(req["command"], req["args"])
        except Exception as exc:
            reply = dict(error=str(exc))
        temp = p.with_suffix(".pending")
        try:
            temp.write_text(json.dumps(reply), encoding="utf-8")
            temp.replace(out)
        finally:
            p.unlink(missing_ok=True)


def tick():
    try:
        process_requests()
    except Exception as exc:
        # Blender unregisters a timer if its callback raises.
        print("Studio connector:", exc)
    return 0.35

if host == "Blender":
    @bpy.app.handlers.persistent
    def blender_loaded(*_):
        global document_token, last_status
        document_token = str(uuid.uuid4())
        last_status = None
        receipts.clear()

    blender_loaded()
    # driver_namespace is reset on file load, while persistent timers survive.
    old = getattr(builtins, "_studio_blender_timer", None) or bpy.app.driver_namespace.get("architec_studio_timer")
    if old and bpy.app.timers.is_registered(old):
        bpy.app.timers.unregister(old)
    previous = getattr(builtins, "_studio_blender_loaded", None)
    if previous in bpy.app.handlers.load_post:
        bpy.app.handlers.load_post.remove(previous)
    bpy.app.handlers.load_post.append(blender_loaded)
    builtins._studio_blender_loaded = blender_loaded
    builtins._studio_blender_timer = tick
    bpy.app.timers.register(tick, persistent=True)
else:
    if host == "3ds Max":
        def max_scene_changed():
            global document_token
            document_token = str(uuid.uuid4())
            receipts.clear()
        max_scene_changed()
        builtins._architec_studio_max_scene_changed = max_scene_changed
        callback_id = rt.Name("ArchiTecStudioScene")
        rt.callbacks.removeScripts(id=callback_id)
        for event in ("filePostOpen", "systemPostNew", "systemPostReset"):
            rt.callbacks.addScript(rt.Name(event),
                                   'python.Execute "import builtins; builtins._architec_studio_max_scene_changed()"',
                                   id=callback_id)
    if host == "Maya":
        def scene_changed(*_):
            global document_token
            document_token = str(uuid.uuid4())
            receipts.clear()
        for callback in getattr(builtins, "_architec_scene_callbacks", []):
            om.MMessage.removeCallback(callback)
        builtins._architec_scene_callbacks = [om.MSceneMessage.addCallback(event, scene_changed) for event in
                                              (om.MSceneMessage.kAfterOpen, om.MSceneMessage.kAfterNew)]
    old = getattr(builtins, "_architec_timer", None)
    if old: old.stop()
    timer = QTimer()
    timer.timeout.connect(tick)
    timer.start(350)
    builtins._architec_timer = timer
