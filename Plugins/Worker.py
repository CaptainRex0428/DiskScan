"""Process one job at a time on the engine's main thread."""
import os
import runpy
import time
import traceback
import uuid

root = os.path.dirname(os.path.abspath(__file__))
adapter = os.path.join(root, "Blender.py")
if not os.path.isfile(adapter):
    adapter = os.path.join(root, "Unreal.py")
pending = os.path.join(root, "pending")
last_use = time.monotonic()

with open(os.path.join(root, "ready"), "wb"):
    pass
# Only execute the embedded adapter. The request is an opaque job ID, never code.
while time.monotonic() - last_use < 240:
    if not os.path.isfile(pending):
        time.sleep(0.012 if time.monotonic() - last_use < 5 else 0.04)
        continue
    with open(pending, encoding="ascii") as request:
        key = uuid.UUID(hex=request.read()).hex
    os.remove(pending)
    path = os.path.join(os.path.dirname(root), key)
    try:
        runpy.run_path(adapter, init_globals={"job_dir": path})
    except Exception as error:
        traceback.print_exc()
        with open(os.path.join(path, "failure.txt"), "w", encoding="utf-8") as failure:
            failure.write(str(error))
    marker = os.path.join(path, "complete")
    with open(marker + ".tmp", "wb"):
        pass
    os.replace(marker + ".tmp",marker)
    last_use = time.monotonic()
