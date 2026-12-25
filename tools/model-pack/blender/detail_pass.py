"""Detailed version of one built-in look: the mod's own parts (from exporter/), softened, skinned with blended
joints, and painted into one texture with baked ambient occlusion. Writes a rigged GLB for glb_to_crew.py.

    python3 detail_pass.py <look json from exporter> <out.glb> [--tex 1024] [--preview out.png]

Stays in White Knuckle's style on purpose: same low-poly shapes and point-filtered pixel textures as the
built-in climber, with rounded edges, smooth elbows/knees/shoulders and soft contact shading on top.
"""
import json
import math
import os
import sys

import bpy
import bmesh
import numpy as np
from mathutils import Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import build_blend as bb  # noqa: E402

args = sys.argv[1:]
TEX = 1024
PREVIEW = None
PLAIN = "--plain" in args  # the built-in look as it is (for "before" renders with the same camera)
if PLAIN:
    args.remove("--plain")
ROUND = ("UpperArm", "Forearm", "Thigh", "Shin")  # parts rounded with one subdivision
if "--tex" in args:
    i = args.index("--tex"); TEX = int(args[i + 1]); del args[i:i + 2]
if "--preview" in args:
    i = args.index("--preview"); PREVIEW = args[i + 1]; del args[i:i + 2]
SRC, OUT = args

# Joints that get blended skin weights: child bone -> how far (m) the blend reaches on each side.
BLEND = {"Head": 0.05, "UpperArm.L": 0.07, "UpperArm.R": 0.07, "Forearm.L": 0.05, "Forearm.R": 0.05,
         "Hand.L": 0.03, "Hand.R": 0.03, "Thigh.L": 0.07, "Thigh.R": 0.07, "Shin.L": 0.06, "Shin.R": 0.06,
         "Foot.L": 0.035, "Foot.R": 0.035}

data = json.load(open(SRC))
bb.reset()
col, arm = bb.build_look(data)

# Keep what the game shows: the default headgear and open hands; drop the alternates.
parts = []
for ob in list(col.all_objects):
    if ob.type != 'MESH':
        continue
    if any(c != col for c in ob.users_collection):
        bpy.data.objects.remove(ob, do_unlink=True)
        continue
    parts.append(ob)

# 1. Soften: bevel the hard edges a little (scaled to each part), smooth shading with sharp creases kept.
for ob in ([] if PLAIN else parts):
    bpy.context.view_layer.objects.active = ob
    for o in bpy.context.selected_objects:
        o.select_set(False)
    ob.select_set(True)
    dims = sorted(ob.dimensions)
    width = max(0.002, min(0.009, dims[0] * 0.12, dims[1] * 0.08))
    bm = bmesh.new()
    bm.from_mesh(ob.data)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-5)
    bm.to_mesh(ob.data)
    bm.free()
    try:
        bpy.ops.mesh.customdata_custom_splitnormals_clear()
    except Exception:
        pass
    bev = ob.modifiers.new("Soften", 'BEVEL')
    bev.width = width
    bev.segments = 2
    bev.limit_method = 'ANGLE'
    bev.angle_limit = math.radians(35)
    bev.harden_normals = False
    bpy.ops.object.modifier_apply(modifier=bev.name)
    if ob["mod_part"].startswith(ROUND):
        # Rounder sleeves, trouser legs and torso: one smoothing step, holding the beveled edges' shape.
        sub = ob.modifiers.new("Round", 'SUBSURF')
        sub.levels = 1
        sub.render_levels = 1
        sub.uv_smooth = 'PRESERVE_BOUNDARIES'
        bpy.ops.object.modifier_apply(modifier=sub.name)
    ob.data.shade_smooth()
    # Smooth by angle: creases under 50 degrees shade soft, sharper ones (goggle rims, soles) stay crisp.
    try:
        bpy.ops.object.shade_smooth_by_angle(angle=math.radians(50))
    except Exception:
        pass

# 2. Skin: each part to its bone, then join into one mesh.
arm_bones = arm.data.bones
for ob in parts:
    bone = ob["mod_bone"]
    mw = ob.matrix_world.copy()
    ob.parent = None
    ob.matrix_world = mw
    bpy.context.view_layer.objects.active = ob
    for o in bpy.context.selected_objects:
        o.select_set(False)
    ob.select_set(True)
    bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
    g = ob.vertex_groups.new(name=bone)
    g.add(range(len(ob.data.vertices)), 1.0, 'REPLACE')
for o in bpy.context.selected_objects:
    o.select_set(False)
for ob in parts:
    ob.select_set(True)
bpy.context.view_layer.objects.active = parts[0]
bpy.ops.object.join()
body = bpy.context.view_layer.objects.active
body.name = data["name"].replace(" ", "")

# Blend weights across joints so elbows, knees and shoulders bend instead of splitting.
me = body.data
group_of = {g.index: g.name for g in body.vertex_groups}
index_of = {g.name: g.index for g in body.vertex_groups}
for name, reach in ({} if PLAIN else BLEND).items():
    if name not in arm_bones or arm_bones[name].parent is None:
        continue
    b = arm_bones[name]
    parent = b.parent.name
    while parent not in index_of and arm_bones[parent].parent is not None:
        parent = arm_bones[parent].parent.name
    if parent not in index_of or name not in index_of:
        continue
    head = arm.matrix_world @ b.head_local
    axis = ((arm.matrix_world @ b.tail_local) - head).normalized()
    gi, pi = index_of[name], index_of[parent]
    child_g, parent_g = body.vertex_groups[name], body.vertex_groups[parent]
    for v in me.vertices:
        groups = {group_of[x.group]: x.weight for x in v.groups}
        if len(groups) != 1:
            continue
        owner = next(iter(groups))
        if owner not in (name, parent):
            continue
        d = (v.co - head)
        along = d.dot(axis)
        if abs(along) > reach or (d - axis * along).length > reach * 3.0:
            continue
        # 0.5 at the joint, fading to the owner's own bone over `reach`.
        t = 0.5 + 0.5 * min(1.0, abs(along) / reach)
        if owner == name and along >= 0:
            child_g.add([v.index], t, 'REPLACE'); parent_g.add([v.index], 1 - t, 'REPLACE')
        elif owner == parent and along < 0:
            parent_g.add([v.index], t, 'REPLACE'); child_g.add([v.index], 1 - t, 'REPLACE')
mod = body.modifiers.new("Rig", 'ARMATURE')
mod.object = arm
body.parent = arm

# 3. One texture: unwrap into an atlas, bake the pixel colors and ambient occlusion, multiply.
src_uv = me.uv_layers[0]
src_uv.name = "UVMap"
atlas_uv = me.uv_layers.new(name="Atlas")
me.uv_layers.active = atlas_uv
for o in bpy.context.selected_objects:
    o.select_set(False)
body.select_set(True)
bpy.context.view_layer.objects.active = body
bpy.ops.object.mode_set(mode='EDIT')
bpy.ops.mesh.select_all(action='SELECT')
bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=0.004, area_weight=0.0, correct_aspect=True, scale_to_bounds=False)
bpy.ops.uv.pack_islands(margin=0.003)
bpy.ops.object.mode_set(mode='OBJECT')

color_img = bpy.data.images.new("bake_color", TEX, TEX, alpha=False)
ao_img = bpy.data.images.new("bake_ao", TEX, TEX, alpha=False)
for m in me.materials:
    nt = m.node_tree
    for n in nt.nodes:
        if n.type == 'TEX_IMAGE' and n.image not in (color_img, ao_img):
            uvn = nt.nodes.new("ShaderNodeUVMap")
            uvn.uv_map = "UVMap"
            nt.links.new(uvn.outputs["UV"], n.inputs["Vector"])
    target = nt.nodes.new("ShaderNodeTexImage")
    target.name = "BakeTarget"
    target.interpolation = 'Closest'
    nt.nodes.active = target

scene = bpy.context.scene
scene.render.engine = 'CYCLES'
scene.cycles.device = 'CPU'
scene.cycles.samples = 48
scene.render.bake.margin = 4


def bake(kind, img, **kw):
    for m in me.materials:
        m.node_tree.nodes["BakeTarget"].image = img
        m.node_tree.nodes.active = m.node_tree.nodes["BakeTarget"]
    bpy.ops.object.bake(type=kind, **kw)


bake('DIFFUSE', color_img, pass_filter={'COLOR'})
# Edge wear: convex edges catch a little light (rubbed cloth, scuffed plastic), from the mesh's pointiness.
edge_img = bpy.data.images.new("bake_edge", TEX, TEX, alpha=False)
for m in me.materials:
    nt = m.node_tree
    out_node = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    ramp = nt.nodes.new("ShaderNodeValToRGB")
    ramp.color_ramp.elements[0].position = 0.5
    ramp.color_ramp.elements[1].position = 0.56
    em = nt.nodes.new("ShaderNodeEmission")
    nt.links.new(geo.outputs["Pointiness"], ramp.inputs["Fac"])
    nt.links.new(ramp.outputs["Color"], em.inputs["Color"])
    m["surface_link"] = out_node.inputs["Surface"].links[0].from_node.name
    nt.links.new(em.outputs["Emission"], out_node.inputs["Surface"])
bake('EMIT', edge_img)
# Up-facing amount (normal z), for the baked top light.
up_img = bpy.data.images.new("bake_up", TEX, TEX, alpha=False)
for m in me.materials:
    nt = m.node_tree
    em = next(n for n in nt.nodes if n.type == 'EMISSION')
    geo = next(n for n in nt.nodes if n.type == 'NEW_GEOMETRY')
    sep = nt.nodes.new("ShaderNodeSeparateXYZ")
    mapr = nt.nodes.new("ShaderNodeMapRange")
    mapr.inputs["From Min"].default_value = -1.0
    nt.links.new(geo.outputs["Normal"], sep.inputs[0])
    nt.links.new(sep.outputs["Z"], mapr.inputs["Value"])
    nt.links.new(mapr.outputs["Result"], em.inputs["Color"])
    out_node = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    nt.links.new(em.outputs["Emission"], out_node.inputs["Surface"])
bake('EMIT', up_img)
for m in me.materials:
    nt = m.node_tree
    out_node = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    nt.links.new(nt.nodes[m["surface_link"]].outputs[0], out_node.inputs["Surface"])
for m in me.materials:
    nt = m.node_tree
    out_node = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL')
    nt.links.new(nt.nodes[m["surface_link"]].outputs[0], out_node.inputs["Surface"])
# AO from the whole posed body (pack and arms shade the torso, the helmet shades the face).
scene.world = bpy.data.worlds.new("w") if scene.world is None else scene.world
scene.cycles.samples = 64
bake('AO', ao_img)

w = h = TEX
col_px = np.array(color_img.pixels[:], dtype=np.float32).reshape(h, w, 4)
ao_px = np.array(ao_img.pixels[:], dtype=np.float32).reshape(h, w, 4)
ao = ao_px[..., :1]
# Soft contact shading only: open surfaces keep their colors, creases darken (like the game's baked props).
shade = 0.42 + 0.58 * np.clip(ao, 0, 1) ** 0.8
# A soft light from above baked in too: in game the model is mostly self-lit, so this is what gives it form.
up_img_px = np.array(up_img.pixels[:], dtype=np.float32).reshape(TEX, TEX, 4)[..., :1]
shade = shade * (0.78 + 0.3 * up_img_px)
edge = np.array(edge_img.pixels[:], dtype=np.float32).reshape(h, w, 4)[..., :1]
if PLAIN:
    shade = np.ones_like(shade)
    edge = np.zeros_like(edge)
out = col_px.copy()
out[..., :3] = np.clip(col_px[..., :3] * shade * (1 + 0.28 * edge), 0, 1)
out[..., 3] = 1.0
final = bpy.data.images.new("Atlas", w, h, alpha=False)
final.pixels.foreach_set(out.ravel())
final.pack()

# 4. One material on the atlas, old UVs and materials gone.
mat = bpy.data.materials.new("Body")
mat.use_nodes = True
bsdf = mat.node_tree.nodes.get("Principled BSDF")
tex = mat.node_tree.nodes.new("ShaderNodeTexImage")
tex.image = final
tex.interpolation = 'Closest'
mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
bsdf.inputs["Roughness"].default_value = 1.0
me.materials.clear()
me.materials.append(mat)
# The atlas UVs go out as the first layer. (Removing a UV layer here crashes Blender 5.3, so overwrite it.)
uv = np.empty(len(me.loops) * 2, dtype=np.float32)
me.uv_layers["Atlas"].data.foreach_get("uv", uv)
me.uv_layers["UVMap"].data.foreach_set("uv", uv)

if PREVIEW:
    bb.save_png(final, os.path.abspath(PREVIEW))

for o in bpy.context.selected_objects:
    o.select_set(False)
body.select_set(True)
arm.select_set(True)
bpy.ops.export_scene.gltf(filepath=os.path.abspath(OUT), export_format='GLB', use_selection=True,
                          export_skins=True, export_animations=False, export_apply=False,
                          export_yup=True, export_texcoords=True, export_normals=True)
print("wrote", OUT, "faces", len(me.polygons))
