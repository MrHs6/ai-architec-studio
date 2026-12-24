"""blender --background --factory-startup --python-exit-code 1 --python desktop-tests/BlenderSmoke.py"""
import builtins
import json
import os
from pathlib import Path
import runpy
import tempfile
import time
import uuid
import bpy

script = Path(__file__).resolve().parents[1] / "desktop/Connectors/StudioScene.py"
with tempfile.TemporaryDirectory() as root:
    os.environ["LOCALAPPDATA"] = root
    runpy.run_path(str(script))
    timer = builtins._studio_blender_timer
    assert bpy.app.timers.is_registered(timer)
    home = Path(root) / "AIArchiTec"
    session = home / "Sessions/Blender" / str(os.getpid())

    def request(command="get_context", expires=30, **args):
        path = session / (uuid.uuid4().hex + ".req")
        path.write_text(json.dumps(dict(command=command, args=args, expires=time.time()+expires)))
        assert builtins._studio_blender_timer() == 0.35
        assert not path.exists()
        return json.loads(path.with_suffix(".out").read_text())

    bpy.context.scene.unit_settings.system = "METRIC"
    bpy.context.scene.unit_settings.scale_length = 0.01
    bpy.ops.object.select_all(action="DESELECT")
    bpy.data.objects["Cube"].select_set(True)
    ctx = request()
    assert ctx["selected"] == ["Cube"] and abs(ctx["scale_length"]-0.01) < 1e-6
    assert "error" in request(expires=-2)
    args = dict(document_id=ctx["document_id"], request_id=str(uuid.uuid4()), name="Roof",
                vertices=[[0,0,0],[1,0,0],[0,1,1]], faces=[[0,1,2]])
    result = request("create_mesh", **args)
    assert result["created"] == "Roof" and result == request("create_mesh", **args)
    assert len(bpy.context.scene.objects) == 4 and len(bpy.data.objects["Roof"].data.polygons) == 1
    file = str(Path(root) / "آزمون.blend")
    bpy.ops.wm.save_as_mainfile(filepath=file)
    bpy.ops.wm.open_mainfile(filepath=file)
    assert bpy.app.timers.is_registered(timer)
    ctx = request()
    assert ctx["document"] == Path(file).name
    assert "error" in request("create_mesh", **args)
    assert json.loads((home / "HostContext/Blender" / f"{os.getpid()}.json").read_text())["document"] == ctx["document"]
    runpy.run_path(str(script))
    assert not bpy.app.timers.is_registered(timer)
    assert request()["document"] == ctx["document"]
    print("PASS Blender IPC, selection, units, mesh, retry, file reload and timer replacement")
