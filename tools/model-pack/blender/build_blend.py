"""Builds .blend files from the JSON the C# exporter writes (one per look) plus the rope.

Usage: python3 build_blend.py <json dir> <out dir>
Coordinates: the mod's design space is Unity's (x right, y up, z forward, left-handed). Blender gets
(-x, -z, y): Z up, the character faces -Y (Blender's front view), its right side on -X.
"""
import json, math, os, sys, glob
import bpy
from mathutils import Matrix, Vector

SELF_LIGHT = 0.55
GLOSS = {"Visor": 0.6, "Metal": 0.35}
CONV = Matrix(((-1, 0, 0, 0), (0, 0, -1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
CONV3 = CONV.to_3x3()


def cv(p):
    return CONV3 @ Vector(p)


def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    s = bpy.context.scene
    s.unit_settings.system = 'METRIC'
    s.unit_settings.scale_length = 1.0
    return s


def make_image(name, w, h, px):
    img = bpy.data.images.new(name, w, h, alpha=True)
    img.pixels.foreach_set([c / 255.0 for c in px])  # rows bottom-up, same as Unity
    img.pack()
    img.use_fake_user = False
    return img


def save_png(img, path):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    img.filepath_raw = path
    img.file_format = 'PNG'
    img.save()
    img.pack()


def make_material(name, img, emission_strength, gloss, emission_color=None):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    bsdf = nt.nodes.get("Principled BSDF")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    tex.interpolation = 'Closest'  # point filtered, like the game
    tex.location = (-400, 200)
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    bsdf.inputs["Roughness"].default_value = 1.0 - gloss
    if emission_color is not None:
        bsdf.inputs["Emission Color"].default_value = (*emission_color, 1)
    else:
        nt.links.new(tex.outputs["Color"], bsdf.inputs["Emission Color"])
    bsdf.inputs["Emission Strength"].default_value = emission_strength
    return m


def build_mesh(name, data, materials):
    v = data["v"]; n = data["n"]; uv = data["uv"]
    count = len(v) // 3
    # Weld the per-triangle vertices MeshKit makes, keeping the original per-corner normals and UVs.
    index, verts, remap = {}, [], []
    for i in range(count):
        p = cv(v[i * 3:i * 3 + 3])
        key = (round(p.x, 5), round(p.y, 5), round(p.z, 5))
        if key not in index:
            index[key] = len(verts)
            verts.append(p)
        remap.append(index[key])
    faces, face_mat, loops = [], [], []
    slot_names = list(data["sub"].keys())
    for si, slot in enumerate(slot_names):
        tri = data["sub"][slot]
        for t in range(0, len(tri), 3):
            a, b, c = tri[t], tri[t + 1], tri[t + 2]
            a, b, c = a, c, b  # the axis change mirrors, so flip the winding back
            f = (remap[a], remap[b], remap[c])
            if len(set(f)) < 3:
                continue
            faces.append(f)
            face_mat.append(si)
            loops.append((a, b, c))
    me = bpy.data.meshes.new(name)
    me.from_pydata([tuple(p) for p in verts], [], faces)
    for slot in slot_names:
        me.materials.append(materials[slot])
    me.polygons.foreach_set("material_index", face_mat)
    uvl = me.uv_layers.new(name="UVMap")
    normals = []
    li = 0
    for poly, orig in zip(me.polygons, loops):
        for k, oi in zip(poly.loop_indices, orig):
            uvl.data[k].uv = (uv[oi * 2], uv[oi * 2 + 1])
            normals.append(tuple(cv(n[oi * 3:oi * 3 + 3]).normalized()))
    me.normals_split_custom_set(normals)
    me.validate(clean_customdata=False)
    me.update()
    return me


def frame_matrix(f):
    r, u, fw, o = Vector(f["r"]), Vector(f["u"]), Vector(f["f"]), Vector(f["o"])
    m = Matrix(((r.x, u.x, fw.x, o.x), (r.y, u.y, fw.y, o.y), (r.z, u.z, fw.z, o.z), (0, 0, 0, 1)))
    return CONV @ m @ CONV.inverted()


def child_collection(parent, name):
    c = bpy.data.collections.new(name)
    parent.children.link(c)
    return c


def build_look(data, offset=Vector((0, 0, 0)), tex_dir=None, prefix=""):
    scene = bpy.context.scene
    look_name = data["name"]
    col = child_collection(scene.collection, look_name)
    size = data["texSize"]
    materials = {}
    for t in data["textures"]:
        img = make_image(f"{prefix}{t['slot']}", size, size, t["px"])
        if tex_dir:
            save_png(img, os.path.join(tex_dir, f"{t['slot']}.png"))
        lamp = t["slot"] == "Lamp"
        materials[t["slot"]] = make_material(f"{prefix}{t['slot']}", img,
                                             1.0 if lamp else SELF_LIGHT, GLOSS.get(t["slot"], 0.0),
                                             emission_color=tuple(c * 2.5 for c in t["base"]) if lamp else None)

    arm_data = bpy.data.armatures.new(f"{prefix}Rig")
    arm = bpy.data.objects.new(f"{prefix}Rig", arm_data)
    col.objects.link(arm)
    arm.location = offset
    arm.show_in_front = True
    arm_data.display_type = 'STICK'
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode='EDIT')
    eb = {}
    for b in data["bones"]:
        bone = arm_data.edit_bones.new(b["name"])
        bone.head = cv(b["head"])
        bone.tail = cv(b["tail"])
        bone.align_roll(cv(b["up"]))
        if b["parent"]:
            bone.parent = eb[b["parent"]]
        eb[b["name"]] = bone
    bpy.ops.object.mode_set(mode='OBJECT')

    groups = {}
    for p in data["parts"]:
        me = build_mesh(prefix + p["name"], p["mesh"], materials)
        ob = bpy.data.objects.new(prefix + p["name"], me)
        target = col
        if p["group"]:
            if p["group"] not in groups:
                groups[p["group"]] = child_collection(col, (prefix + p["group"]) if prefix else p["group"])
            target = groups[p["group"]]
        target.objects.link(ob)
        ob.parent = arm
        ob.parent_type = 'BONE'
        ob.parent_bone = p["bone"]
        bpy.context.view_layer.update()
        ob.matrix_world = Matrix.Translation(offset) @ frame_matrix(p["frame"])
        ob["mod_bone"] = p["bone"]
        ob["mod_part"] = p["name"]
    bpy.context.view_layer.update()
    for g in groups.values():
        g.hide_render = True
        lc = find_layer_collection(bpy.context.view_layer.layer_collection, g.name)
        if lc:
            lc.hide_viewport = True
    return col, arm


def find_layer_collection(lc, name):
    if lc.name == name:
        return lc
    for c in lc.children:
        r = find_layer_collection(c, name)
        if r:
            return r
    return None


def rope_mesh(name, points, mat, radius=0.017, sides=6, tex_meters=0.32):
    """Same tube TeamRope.BuildMesh makes: 6 sides, parallel-transported rings, UV u around, v along (0.32 m per repeat)."""
    verts, uvs_per_vert, faces = [], [], []
    normal = None
    v = 0.0
    ring = sides + 1
    for r, p in enumerate(points):
        tangent = (points[r + 1] - p) if r < len(points) - 1 else (p - points[r - 1])
        tangent.normalize()
        if normal is None:
            ref = Vector((0, 0, 1)) if abs(tangent.z) < 0.9 else Vector((1, 0, 0))
            normal = tangent.cross(ref).normalized()
        else:
            normal = (normal - tangent * normal.dot(tangent)).normalized()
        binormal = tangent.cross(normal)
        if r > 0:
            v += (p - points[r - 1]).length / tex_meters
        for s in range(ring):
            a = s / sides * math.tau
            nn = normal * math.cos(a) + binormal * math.sin(a)
            verts.append(p + nn * radius)
            uvs_per_vert.append((s / sides, v))
    for r in range(len(points) - 1):
        for s in range(sides):
            i0 = r * ring + s
            faces.append((i0, i0 + 1, i0 + ring + 1, i0 + ring))
    me = bpy.data.meshes.new(name)
    me.from_pydata([tuple(x) for x in verts], [], faces)
    me.materials.append(mat)
    uvl = me.uv_layers.new(name="UVMap")
    for poly in me.polygons:
        for k in poly.loop_indices:
            uvl.data[k].uv = uvs_per_vert[me.loops[k].vertex_index]
    me.shade_smooth()
    # Seam verts (s=0 and s=sides) share a position but not a UV, so the seam stays split.
    return me


def build_rope(rope_json):
    scene = reset()
    d = json.load(open(rope_json))
    img = make_image("Rope", d["w"], d["h"], d["px"])
    mat = make_material("Rope", img, 0.45, 0.05)
    col = child_collection(scene.collection, "Team rope")
    # A straight 1 m piece, and a 4 m span hanging between two points (how a strung rope looks in game).
    straight = [Vector((0, 0, z * 0.1)) for z in range(11)]
    ob = bpy.data.objects.new("Rope_Straight_1m", rope_mesh("Rope_Straight_1m", straight, mat))
    col.objects.link(ob)
    span = []
    n = 40
    for i in range(n + 1):
        t = i / n
        x = -2 + 4 * t
        span.append(Vector((x + 1.0, 0, 1.6 - 0.5 * (1 - (2 * t - 1) ** 2))))
    ob2 = bpy.data.objects.new("Rope_Hanging_Example", rope_mesh("Rope_Hanging_Example", span, mat))
    col.objects.link(ob2)
    ob2.location.x = 1.0
    return img


def add_readme_text(text):
    t = bpy.data.texts.new("README")
    t.write(text)


if __name__ == "__main__":
    src, out = sys.argv[-2], sys.argv[-1]
    os.makedirs(out, exist_ok=True)
    readme = open(os.path.join(os.path.dirname(__file__), "blend_readme.txt")).read() if os.path.exists(os.path.join(os.path.dirname(__file__), "blend_readme.txt")) else ""
    looks = sorted(glob.glob(os.path.join(src, "look*.json")))
    datas = [json.load(open(p)) for p in looks]
    for path, data in zip(looks, datas):
        reset()
        stem = os.path.splitext(os.path.basename(path))[0].split("_", 1)[1]
        build_look(data, tex_dir=os.path.join(out, "textures", stem))
        bpy.context.scene["mod_look_index"] = data["look"]
        bpy.context.scene["mod_look_name"] = data["name"]
        if readme:
            add_readme_text(readme)
        bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out, f"{stem}.blend"), compress=True)
        print("saved", stem)
    # Everyone side by side, 1 m apart.
    reset()
    for i, data in enumerate(datas):
        stem = os.path.splitext(os.path.basename(looks[i]))[0].split("_", 1)[1]
        build_look(data, offset=Vector(((i - (len(datas) - 1) / 2) * 1.0, 0, 0)), prefix=stem + "_")
    if readme:
        add_readme_text(readme)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out, "AllCharacters_Lineup.blend"), compress=True)
    print("saved lineup")
    img = build_rope(os.path.join(src, "rope.json"))
    save_png(img, os.path.join(out, "textures", "Rope", "Rope.png"))
    if readme:
        add_readme_text(readme)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out, "Rope.blend"), compress=True)
    print("saved rope")
