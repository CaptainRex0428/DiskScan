"""DiskScan Blender adapter. Evaluated geometry only, no changes saved to the input."""
import array
import os
import struct
import sys
import bpy

if "job_dir" in globals():
    destination = job_dir
    with open(os.path.join(destination,"source.txt"),encoding="utf-8-sig") as request:
        source = request.read()
else:
    source, destination = sys.argv[sys.argv.index("--") + 1:]
bpy.ops.wm.open_mainfile(filepath=source, use_scripts=False, load_ui=False)
if bpy.data.libraries or bpy.data.cache_files:
    with open(os.path.join(destination,"linked"),"wb"):
        pass
deps = bpy.context.evaluated_depsgraph_get()
objects = verts = faces = 0
with open(os.path.join(destination, "scene.mesh"), "wb") as stream:
    stream.write(b"DSG1")
    for inst in deps.object_instances:
        obj = inst.object
        if not inst.show_self or obj.type not in {"MESH","SURFACE","FONT","CURVE","META"}:
            continue
        if obj.hide_viewport or (not inst.is_instance and obj.original.hide_get()):
            continue
        try:
            mesh = obj.to_mesh()
            if mesh is None:
                continue
            mesh.transform(inst.matrix_world)
            if inst.matrix_world.to_3x3().determinant() < 0:
                mesh.flip_normals()
            mesh.calc_loop_triangles()
            nv, nt = len(mesh.vertices), len(mesh.loop_triangles)
            if not nv or not nt:
                continue
            positions = array.array("f", [0.0]) * (3*nv)
            mesh.vertices.foreach_get("co", positions)
            indices = array.array("i", [0]) * (3*nt)
            mesh.loop_triangles.foreach_get("vertices", indices)
            stream.write(struct.pack("<II",nv,nt))
            positions.tofile(stream)
            indices.tofile(stream)
            objects += 1
            verts += nv
            faces += nt
        finally:
            obj.to_mesh_clear()
if faces == 0:
    raise ValueError("No visible mesh geometry in this scene")
with open(os.path.join(destination,"result.txt"),"w",encoding="utf-8") as report:
    report.write("Blender "+bpy.app.version_string+"  ·  "+str(objects)+" 个对象  ·  第 "+str(bpy.context.scene.frame_current)+" 帧")
