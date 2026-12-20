#!/usr/bin/env python3
"""Packs a rigged humanoid GLB (e.g. from Meshy's auto-rigger) into the mod's own model format (.crewmodel).

    python3 -I glb_to_crew.py in.glb out.crewmodel [--tex 256] [--name Climber]

The game has no glTF loader, so the mod reads this small format instead (Players/Avatar/PackedModel.cs):
everything is already in Unity's left-handed space, bones are renamed to fixed names the avatar code poses
(Hips, Spine, Neck, Head, UpperArm.L, ForeArm.L, Hand.L, UpperLeg.L, LowerLeg.L, Foot.L, and .R), and the
texture is shrunk to a small, point-filtered pixel texture like the game's own characters.

Format (all little-endian, the whole thing raw-deflated after the 8-byte header):
  "CRWM" int32 version(1) | deflate(
    str name, float boneHeightRatio,
    int32 boneCount, per bone: str name, int32 parent, 3f localPos, 4f localRot(xyzw), 3f localScale, 16f bindpose (column-major)
    int32 vertexCount, 3f pos[], 3f normal[], 2f uv[], 4B boneIndex[], 4f weight[]
    int32 indexCount, int32 index[]
    int32 texW, int32 texH, RGBA bytes (rows bottom-up, as Unity's SetPixels32 wants))
Strings are int32 byte length + UTF-8.
"""
import json
import re
import struct
import sys
import zlib
import io

import numpy as np
from PIL import Image

COMPONENT = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
COUNT = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}


def read_glb(path):
    data = open(path, "rb").read()
    magic, _version, _length = struct.unpack_from("<4sII", data, 0)
    if magic != b"glTF":
        raise SystemExit("not a GLB file")
    offset, doc, binary = 12, None, b""
    while offset < len(data):
        size, kind = struct.unpack_from("<I4s", data, offset)
        chunk = data[offset + 8: offset + 8 + size]
        if kind == b"JSON":
            doc = json.loads(chunk)
        elif kind == b"BIN\x00":
            binary = chunk
        offset += 8 + size
    return doc, binary


def accessor(doc, binary, index):
    acc = doc["accessors"][index]
    dtype = np.dtype(COMPONENT[acc["componentType"]])
    n = COUNT[acc["type"]]
    count = acc["count"]
    if "bufferView" not in acc:
        return np.zeros((count, n), dtype=np.float32)
    view = doc["bufferViews"][acc["bufferView"]]
    start = view.get("byteOffset", 0) + acc.get("byteOffset", 0)
    stride = view.get("byteStride", 0) or dtype.itemsize * n
    raw = np.frombuffer(binary, dtype=np.uint8, count=stride * (count - 1) + dtype.itemsize * n, offset=start)
    rows = np.lib.stride_tricks.as_strided(raw, shape=(count, dtype.itemsize * n), strides=(stride, 1))
    out = np.frombuffer(rows.copy().tobytes(), dtype=dtype).reshape(count, n)
    if acc.get("normalized") and dtype.kind in "ui":
        out = out.astype(np.float32) / np.iinfo(dtype).max
    if "sparse" in acc:
        raise SystemExit("sparse accessors are not supported")
    return out


def quat_to_mat(q):
    x, y, z, w = q
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def mat_to_quat(m):
    t = np.trace(m)
    if t > 0:
        s = np.sqrt(t + 1.0) * 2
        q = [(m[2, 1] - m[1, 2]) / s, (m[0, 2] - m[2, 0]) / s, (m[1, 0] - m[0, 1]) / s, 0.25 * s]
    elif m[0, 0] > m[1, 1] and m[0, 0] > m[2, 2]:
        s = np.sqrt(1.0 + m[0, 0] - m[1, 1] - m[2, 2]) * 2
        q = [0.25 * s, (m[0, 1] + m[1, 0]) / s, (m[0, 2] + m[2, 0]) / s, (m[2, 1] - m[1, 2]) / s]
    elif m[1, 1] > m[2, 2]:
        s = np.sqrt(1.0 + m[1, 1] - m[0, 0] - m[2, 2]) * 2
        q = [(m[0, 1] + m[1, 0]) / s, 0.25 * s, (m[1, 2] + m[2, 1]) / s, (m[0, 2] - m[2, 0]) / s]
    else:
        s = np.sqrt(1.0 + m[2, 2] - m[0, 0] - m[1, 1]) * 2
        q = [(m[0, 2] + m[2, 0]) / s, (m[1, 2] + m[2, 1]) / s, 0.25 * s, (m[1, 0] - m[0, 1]) / s]
    q = np.array(q)
    return q / np.linalg.norm(q)


def local_matrix(node):
    if "matrix" in node:
        return np.array(node["matrix"], dtype=np.float64).reshape(4, 4).T
    m = np.eye(4)
    m[:3, :3] = quat_to_mat(node.get("rotation", [0, 0, 0, 1])) * np.array(node.get("scale", [1, 1, 1]))
    m[:3, 3] = node.get("translation", [0, 0, 0])
    return m


FLIP = np.diag([-1.0, 1.0, 1.0, 1.0])  # glTF (right-handed) <-> Unity (left-handed): mirror x


def to_unity(m):
    return FLIP @ m @ FLIP


def decompose(m):
    pos = m[:3, 3].copy()
    basis = m[:3, :3]
    scale = np.linalg.norm(basis, axis=0)
    rot = basis / np.where(scale == 0, 1, scale)
    if np.linalg.det(rot) < 0:
        scale[0] = -scale[0]
        rot[:, 0] = -rot[:, 0]
    return pos, mat_to_quat(rot), scale


# --- Bone naming -------------------------------------------------------------------------------------------

PARTS = {
    "Hips": ["hips", "pelvis", "hip"],
    "Spine": ["spine", "spine0", "spine00", "spine1", "spine01"],
    "Neck": ["neck", "neck1", "neck01"],
    "Head": ["head"],
    "UpperArm": ["arm", "upperarm", "uparm"],
    "ForeArm": ["forearm", "lowerarm", "elbow"],
    "Hand": ["hand", "wrist"],
    "UpperLeg": ["upleg", "upperleg", "thigh"],
    "LowerLeg": ["leg", "lowerleg", "calf", "shin", "knee"],
    "Foot": ["foot", "ankle"],
}
SIDED = {"UpperArm", "ForeArm", "Hand", "UpperLeg", "LowerLeg", "Foot"}


def split_side(name):
    """'mixamorig:LeftForeArm' -> ('L', 'forearm'); 'thigh_r' -> ('R', 'thigh'); 'Spine02' -> (None, 'spine02')."""
    n = name.split(":")[-1].split("|")[-1]
    low = re.sub(r"[^a-z0-9]", "", n.lower())
    for side, word in (("L", "left"), ("R", "right")):
        if low.startswith(word):
            return side, low[len(word):]
        if low.endswith(word):
            return side, low[:-len(word)]
    m = re.match(r"^(.*?)[\._\- ]([lr])$", n.lower()) or re.match(r"^([lr])[\._\- ](.*)$", n.lower())
    if m:
        a, b = m.groups()
        side, base = (b, a) if len(b) == 1 else (a, b)
        return side.upper(), re.sub(r"[^a-z0-9]", "", base)
    return None, low


def canonical_names(names):
    out = {}
    taken = set()
    for i, name in enumerate(names):
        side, base = split_side(name)
        for part, words in PARTS.items():
            if base in words and ((part in SIDED) == (side is not None)):
                key = part + ("." + side if side else "")
                if key not in taken:
                    out[i] = key
                    taken.add(key)
                break
    need = ["Hips", "UpperArm.L", "ForeArm.L", "Hand.L", "UpperArm.R", "ForeArm.R", "Hand.R",
            "UpperLeg.L", "LowerLeg.L", "Foot.L", "UpperLeg.R", "LowerLeg.R", "Foot.R"]
    missing = [k for k in need if k not in taken]
    if missing:
        raise SystemExit("couldn't find bones " + ", ".join(missing) + " among: " + ", ".join(names))
    return out


# --- Main --------------------------------------------------------------------------------------------------

def main():
    args = sys.argv[1:]
    tex_size, name = 256, None
    if "--tex" in args:
        i = args.index("--tex"); tex_size = int(args[i + 1]); del args[i:i + 2]
    if "--name" in args:
        i = args.index("--name"); name = args[i + 1]; del args[i:i + 2]
    src, dst = args
    doc, binary = read_glb(src)
    nodes = doc["nodes"]
    parent = {}
    for i, n in enumerate(nodes):
        for c in n.get("children", []):
            parent[c] = i
    world = {}

    def world_of(i):
        if i not in world:
            m = local_matrix(nodes[i])
            world[i] = world_of(parent[i]) @ m if i in parent else m
        return world[i]

    skinned = [i for i, n in enumerate(nodes) if "mesh" in n and "skin" in n]
    if not skinned:
        raise SystemExit("no skinned mesh: rig the model first")
    skin_index = nodes[skinned[0]]["skin"]
    skin = doc["skins"][skin_index]
    joints = skin["joints"]
    ibm = accessor(doc, binary, skin["inverseBindMatrices"]).reshape(-1, 4, 4).transpose(0, 2, 1).astype(np.float64) \
        if "inverseBindMatrices" in skin else np.array([np.eye(4)] * len(joints))
    joint_names = [nodes[j].get("name", "bone%d" % k) for k, j in enumerate(joints)]
    renamed = canonical_names(joint_names)

    # Bones: each joint's parent is its nearest joint ancestor; rest pose relative to that parent.
    index_of = {j: k for k, j in enumerate(joints)}
    bones = []
    for k, j in enumerate(joints):
        p = parent.get(j)
        while p is not None and p not in index_of:
            p = parent.get(p)
        pk = index_of[p] if p is not None else -1
        local = np.linalg.inv(world_of(p)) @ world_of(j) if p is not None else world_of(j)
        pos, rot, scale = decompose(to_unity(local))
        bones.append((renamed.get(k, "b%d_" % k + joint_names[k]), pk, pos, rot, scale, to_unity(np.linalg.inv(world_of(j)))))
    rest = np.array([world_of(j) @ ibm[k] for k, j in enumerate(joints)])  # bind-space -> world, per joint

    # Mesh: every primitive of every node that uses this skin, merged.
    pos_l, nrm_l, uv_l, bi_l, bw_l, idx_l, base = [], [], [], [], [], [], 0
    material_index = None
    for ni in skinned:
        # A mesh on another skin is kept when that skin's joints are all ours (just listed differently).
        other = doc["skins"][nodes[ni]["skin"]]["joints"]
        if any(j not in index_of for j in other):
            print("skipping mesh on an unrelated skin:", nodes[ni].get("name"))
            continue
        remap = np.array([index_of[j] for j in other], dtype=np.int64)
        for prim in doc["meshes"][nodes[ni]["mesh"]]["primitives"]:
            if prim.get("mode", 4) != 4:
                continue
            a = prim["attributes"]
            p = accessor(doc, binary, a["POSITION"]).astype(np.float32)
            count = len(p)
            nr = accessor(doc, binary, a["NORMAL"]).astype(np.float32) if "NORMAL" in a else np.zeros((count, 3), np.float32)
            uv = accessor(doc, binary, a["TEXCOORD_0"]).astype(np.float32) if "TEXCOORD_0" in a else np.zeros((count, 2), np.float32)
            bi = remap[accessor(doc, binary, a["JOINTS_0"]).astype(np.int64)]
            bw = accessor(doc, binary, a["WEIGHTS_0"]).astype(np.float32)
            idx = accessor(doc, binary, prim["indices"]).reshape(-1).astype(np.int64) if "indices" in prim else np.arange(count)
            if material_index is None:
                material_index = prim.get("material")
            # Bake the rest pose: glTF skins vertices as sum(weight * jointWorld * inverseBind * v) and ignores
            # the mesh node's own transform, so do exactly that once; the bind poses are then just the inverse
            # joint worlds (below), whatever space the exporter bound the mesh in.
            s0 = bw.sum(axis=1, keepdims=True)
            wn = bw / np.where(s0 == 0, 1, s0)
            skin_m = np.einsum("nk,nkij->nij", wn, rest[bi])
            p = np.einsum("nij,nj->ni", skin_m, np.c_[p, np.ones(count)])[:, :3].astype(np.float32)
            nr = np.einsum("nij,nj->ni", np.linalg.inv(skin_m[:, :3, :3]).transpose(0, 2, 1), nr)
            nr = (nr / np.maximum(np.linalg.norm(nr, axis=1, keepdims=True), 1e-9)).astype(np.float32)
            p[:, 0] *= -1
            nr[:, 0] *= -1
            uv[:, 1] = 1 - uv[:, 1]
            tri = idx.reshape(-1, 3)[:, [0, 2, 1]].reshape(-1)  # mirrored, so flip the winding
            # Keep the 4 biggest weights (glTF already has 4), normalized.
            s = bw.sum(axis=1, keepdims=True)
            bw = bw / np.where(s == 0, 1, s)
            pos_l.append(p); nrm_l.append(nr); uv_l.append(uv); bi_l.append(bi); bw_l.append(bw); idx_l.append(tri + base)
            base += count
    pos = np.concatenate(pos_l); nrm = np.concatenate(nrm_l); uv = np.concatenate(uv_l)
    bi = np.concatenate(bi_l); bw = np.concatenate(bw_l); idx = np.concatenate(idx_l)
    if bi.max() > 255:
        raise SystemExit("more than 256 bones")

    # Height ratio: how much of the mesh's height the bones span (the avatar code sizes models by bones).
    bone_y = [to_unity(world_of(j))[1, 3] for j in joints]
    ratio = (max(bone_y) - min(bone_y)) / max(1e-6, float(pos[:, 1].max() - pos[:, 1].min()))

    # Texture: the material's base color, shrunk to a small pixel texture.
    img = Image.new("RGBA", (4, 4), (200, 200, 200, 255))
    if material_index is not None:
        mat = doc["materials"][material_index].get("pbrMetallicRoughness", {})
        factor = mat.get("baseColorFactor", [1, 1, 1, 1])
        if "baseColorTexture" in mat:
            image = doc["images"][doc["textures"][mat["baseColorTexture"]["index"]]["source"]]
            view = doc["bufferViews"][image["bufferView"]]
            blob = binary[view.get("byteOffset", 0): view.get("byteOffset", 0) + view["byteLength"]]
            img = Image.open(io.BytesIO(blob)).convert("RGBA")
        if factor != [1, 1, 1, 1]:
            arr = np.asarray(img).astype(np.float32) * np.array(factor)
            img = Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8))
    if max(img.size) > tex_size:
        img = img.resize((tex_size, tex_size), Image.BOX)
    tex = np.asarray(img.transpose(Image.FLIP_TOP_BOTTOM).convert("RGBA"), dtype=np.uint8)

    out = io.BytesIO()

    def s(text):
        b = text.encode("utf-8"); out.write(struct.pack("<i", len(b))); out.write(b)

    s(name or src.rsplit("/", 1)[-1].rsplit(".", 1)[0])
    out.write(struct.pack("<f", ratio))
    out.write(struct.pack("<i", len(bones)))
    for bname, pk, bpos, brot, bscale, bind in bones:
        s(bname)
        out.write(struct.pack("<i", pk))
        out.write(struct.pack("<3f", *bpos)); out.write(struct.pack("<4f", *brot)); out.write(struct.pack("<3f", *bscale))
        out.write(struct.pack("<16f", *bind.T.reshape(-1)))  # column-major, like Unity's Matrix4x4 indexer
    out.write(struct.pack("<i", len(pos)))
    for arr in (pos, nrm, uv):
        out.write(arr.astype("<f4").tobytes())
    out.write(bi.astype(np.uint8).tobytes())
    out.write(bw.astype("<f4").tobytes())
    out.write(struct.pack("<i", len(idx)))
    out.write(idx.astype("<i4").tobytes())
    out.write(struct.pack("<ii", tex.shape[1], tex.shape[0]))
    out.write(tex.tobytes())

    packer = zlib.compressobj(9, zlib.DEFLATED, -15)
    body = packer.compress(out.getvalue()) + packer.flush()
    with open(dst, "wb") as f:
        f.write(b"CRWM" + struct.pack("<i", 1) + body)
    print("%s: %d bones, %d vertices, %d triangles, texture %dx%d, %.0f KB" % (
        dst, len(bones), len(pos), len(idx) // 3, tex.shape[1], tex.shape[0], (len(body) + 8) / 1024))
    print("bones:", ", ".join(sorted(v for v in renamed.values())))


if __name__ == "__main__":
    main()
