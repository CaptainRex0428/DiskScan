"""DiskScan isolated UE commandlet. Operates only on a disposable package copy."""
import os
import traceback
import unreal

folder = globals().get("job_dir",os.path.dirname(os.path.abspath(__file__)))
def output(name):
    return os.path.join(folder, name)

def write(name, data):
    with open(output(name), "w", encoding="utf-8") as file:
        file.write(str(data))

def export(asset, name):
    try:
        task = unreal.AssetExportTask()
        task.object = asset
        task.automated = True
        task.prompt = False
        task.replace_identical = True
        task.selected = False
        task.filename = output(name)
        if name.endswith(".fbx"):
            task.options = unreal.FbxExportOption()
        if unreal.Exporter.run_asset_export_task(task) and os.path.isfile(output(name)) and os.path.getsize(output(name)) > 0:
            return True
    except Exception as error:
        unreal.log_warning(str(error))
    if os.path.isfile(output(name)):
        os.remove(output(name))
    return False

def printable(value):
    if isinstance(value, unreal.Object):
        return value.get_path_name()
    if isinstance(value, unreal.LinearColor):
        return "RGBA  " + ",  ".join(format(c, ".6g") for c in (value.r, value.g, value.b, value.a))
    if isinstance(value, float):
        return format(value, ".7g")
    return str(value)

def describe(asset, package, kind):
    lines = [kind + "    " + asset.get_name()]
    if isinstance(asset, unreal.MaterialInterface):
        lib = unreal.MaterialEditingLibrary
        prefix = "get_material_default_" if isinstance(asset, unreal.Material) else "get_material_instance_"
        for key, label in [("scalar","标量"),("vector","向量"),("texture","纹理"),("static_switch","静态开关")]:
            try:
                names = getattr(lib, "get_"+key+"_parameter_names")(asset)
                get = getattr(lib, prefix+key+"_parameter_value")
                if names:
                    lines.extend(["", label+"参数"])
                for name in names:
                    lines.append("  "+str(name)+"    "+printable(get(asset,name)))
            except Exception as exc:
                unreal.log_warning(str(exc))
    try:
        registry = unreal.AssetRegistryHelpers.get_asset_registry()
        opts = unreal.AssetRegistryDependencyOptions()
        opts.set_editor_property("include_hard_package_references",True)
        opts.set_editor_property("include_soft_package_references",True)
        refs = registry.get_dependencies(package,opts)
        if refs:
            lines.extend(["","包引用"])
            lines.extend("  "+ref for ref in sorted(map(str,refs)))
    except Exception as exc:
        unreal.log_warning(str(exc))
    try:
        subsystem = unreal.get_editor_subsystem(unreal.EditorAssetSubsystem)
        tags = subsystem.get_tag_values(asset.get_path_name())
        if tags:
            lines.extend(["","资产标签"])
            for tag in sorted(tags,key=str):
                lines.append("  "+str(tag)+"    "+str(tags[tag]))
    except Exception as exc:
        unreal.log_warning(str(exc))
    if len(lines)>1:
        write("overview.txt","\n".join(lines))
        return True
    return False

def decode():
    with open(output("package.txt"),encoding="utf-8-sig") as file:
        package = file.read().strip()
    if "job_dir" in globals():
        registry = unreal.AssetRegistryHelpers.get_asset_registry()
        registry.scan_paths_synchronous([package.rsplit("/",1)[0]],True)
    asset = unreal.load_asset(package)
    if not asset:
        registry = unreal.AssetRegistryHelpers.get_asset_registry()
        registry.scan_paths_synchronous(["/Game"],True)
        for item in registry.get_assets_by_package_name(package):
            asset = item.get_asset()
            if asset:
                break
    if not asset:
        raise ValueError("引擎没有载入对象。请核对 UE 版本、依赖及是否为未烘焙的编辑器资产。")
    kind = asset.get_class().get_name()
    full = asset.get_path_name()
    summary = kind+"  ·  UE "+unreal.SystemLibrary.get_engine_version().split("-")[0]
    overview = describe(asset,package,kind)
    # Do not ask the text exporter to hex-encode texture or audio payloads.
    text = not isinstance(asset,(unreal.Texture,unreal.SoundWave)) and export(asset,"object.t3d")
    if not text:
        lines=[full,kind]
        for key in dir(asset):
            if key.startswith("_"):
                continue
            try:
                value=asset.get_editor_property(key)
                lines.append(key+" = "+printable(value))
            except Exception:
                pass
        if len(lines)>2:
            write("properties.txt","\n".join(lines))
            text=True
    visual=False
    if isinstance(asset,unreal.StaticMesh):
        visual=export(asset,"decoded.obj") or export(asset,"decoded.fbx")
    elif isinstance(asset,unreal.SkeletalMesh):
        visual=export(asset,"decoded.fbx")
    elif isinstance(asset,unreal.Texture):
        visual=any(export(asset,"decoded."+ext) for ext in ["png","exr","tga","bmp","hdr"])
    elif isinstance(asset,unreal.SoundWave):
        visual=export(asset,"decoded.wav")
    if not text and not visual and not overview:
        raise ValueError("已载入 "+kind+"，引擎未导出可读的几何、像素、音频或对象属性。")
    write("result.txt",summary)

try:
    decode()
except Exception as exc:
    write("failure.txt",str(exc))
    unreal.log_warning(traceback.format_exc())
