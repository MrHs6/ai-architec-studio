"""Simulate the 3ds Max API surface. This does not start Autodesk software."""
import builtins
import json
import os
from pathlib import Path
import runpy
import sys
import tempfile
import time
from types import SimpleNamespace as Stub
import uuid

class List(list):
    @property
    def count(self):
        return len(self)

events = []
rt = Stub(maxVersion=lambda: [27000], maxFileName="صحنه.max", maxFilePath="C:/Test/",
          viewport=Stub(getType=lambda: "#view_persp_user"), units=Stub(SystemType="Meters", SystemScale=1),
          callbacks=Stub(removeScripts=lambda **kw: None, addScript=lambda event,*a,**kw: events.append(event)),
          Name=str, selection=List(), geometry=List(), objects=List(), Matrix3=int,
          Point3=lambda *xyz: xyz, update=lambda obj: rt.objects.append(obj), mesh=lambda **kw: Stub(**kw))
sys.modules["pymxs"] = Stub(runtime=rt)
sys.modules["PySide6.QtCore"] = Stub(QTimer=lambda: Stub(timeout=Stub(connect=lambda fn: None), start=lambda ms: None))
with tempfile.TemporaryDirectory() as root:
    os.environ["LOCALAPPDATA"] = root
    bridge = runpy.run_path(str(Path(__file__).resolve().parents[1] / "desktop/Connectors/StudioScene.py"))
    session = Path(root) / "AIArchiTec/Sessions/3ds Max" / str(os.getpid())
    def send(command="get_context", **args):
        path = session / (uuid.uuid4().hex + ".req")
        path.write_text(json.dumps(dict(command=command, args=args, expires=time.time()+20)))
        bridge["tick"]()
        return json.loads(path.with_suffix(".out").read_text())
    context = send()
    assert context["document"] == rt.maxFileName and context["version"] == "2025"
    assert context["view"] == "Perspective" and len(events) == 3
    args = dict(document_id=context["document_id"], request_id=str(uuid.uuid4()), name="roof",
                vertices=[[0,0,0],[1,0,0],[1,1,1]], faces=[[0,1,2]])
    assert send("create_mesh", **args)["created"] == "roof"
    assert send("create_mesh", **args)["created"] == "roof"
    assert len(rt.objects) == 1 and rt.objects[0].faces == [(1,2,3)]
    builtins._architec_studio_max_scene_changed()
    assert "error" in send("create_mesh", **args)
    assert "error" in send("save_copy", document_id=send()["document_id"], request_id="invalid")
    print("PASS 3ds Max fixture: edition, scene change, mesh indices, retries and invalid export")
