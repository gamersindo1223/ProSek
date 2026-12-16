"""Spec-compliant Binary glTF 2.0 (`.glb`) exporter and verification re-importer."""

from __future__ import annotations

import json
import math
import struct
from pathlib import Path
from typing import Any

import numpy as np

from src.core.errors import AssetParseError
from src.core.unity_assets import ParsedAnimation, ParsedModel

GLTF_MAGIC = 0x46546C67  # b"glTF"
GLTF_VERSION = 2
CHUNK_JSON = 0x4E4F534A  # b"JSON"
CHUNK_BIN = 0x004E4942   # b"BIN\x00"

COMPONENT_UNSIGNED_SHORT = 5123
COMPONENT_UNSIGNED_INT = 5125
COMPONENT_FLOAT = 5126

TARGET_ARRAY_BUFFER = 34962
TARGET_ELEMENT_ARRAY_BUFFER = 34963


def _euler_deg_to_quat(euler_deg: np.ndarray) -> np.ndarray:
    """Convert `(K, 3)` Euler angles in degrees (XYZ) to `(K, 4)` quaternions `(x, y, z, w)`."""
    rad = np.deg2rad(euler_deg.astype(np.float64)) * 0.5
    cx, cy, cz = np.cos(rad[:, 0]), np.cos(rad[:, 1]), np.cos(rad[:, 2])
    sx, sy, sz = np.sin(rad[:, 0]), np.sin(rad[:, 1]), np.sin(rad[:, 2])
    qx = sx * cy * cz + cx * sy * sz
    qy = cx * sy * cz - sx * cy * sz
    qz = cx * cy * sz + sx * sy * cz
    qw = cx * cy * cz - sx * sy * sz
    q = np.stack([qx, qy, qz, qw], axis=1).astype(np.float32)
    norms = np.linalg.norm(q, axis=1, keepdims=True)
    return np.where(norms > 1e-8, q / np.maximum(norms, 1e-8), np.array([[0.0, 0.0, 0.0, 1.0]], dtype=np.float32))


def export_glb(
    model: ParsedModel,
    out_path: Path,
    *,
    animations: list[ParsedAnimation] | None = None,
    shadow_off: bool = False,
) -> dict[str, Any]:
    """Export `ParsedModel` (meshes, skeleton, skin weights, blendshapes, materials, textures) + `animations` to `.glb`."""
    bin_blob = bytearray()
    buffer_views: list[dict[str, Any]] = []
    accessors: list[dict[str, Any]] = []

    def add_buffer_view(raw: bytes, target: int | None = None) -> int:
        # 4-byte align start
        while len(bin_blob) % 4 != 0:
            bin_blob.append(0)
        offset = len(bin_blob)
        bin_blob.extend(raw)
        bv: dict[str, Any] = {"buffer": 0, "byteOffset": offset, "byteLength": len(raw)}
        if target is not None:
            bv["target"] = target
        idx = len(buffer_views)
        buffer_views.append(bv)
        return idx

    def add_accessor(
        arr: np.ndarray,
        component_type: int,
        acc_type: str,
        *,
        target: int | None = None,
        with_minmax: bool = False,
    ) -> int:
        contig = np.ascontiguousarray(arr)
        bv_idx = add_buffer_view(contig.tobytes(), target=target)
        acc: dict[str, Any] = {
            "bufferView": bv_idx,
            "byteOffset": 0,
            "componentType": component_type,
            "count": int(contig.shape[0]),
            "type": acc_type,
        }
        if with_minmax and contig.size > 0:
            if contig.ndim == 1:
                acc["min"] = [float(contig.min())]
                acc["max"] = [float(contig.max())]
            else:
                acc["min"] = [float(v) for v in contig.min(axis=0)]
                acc["max"] = [float(v) for v in contig.max(axis=0)]
        idx = len(accessors)
        accessors.append(acc)
        return idx

    # 1. Build skeleton node hierarchy
    nodes_json: list[dict[str, Any]] = []
    children_map: dict[int, list[int]] = {}
    for n in model.nodes:
        if n.parent_index >= 0:
            children_map.setdefault(n.parent_index, []).append(n.index)

    for n in model.nodes:
        nd: dict[str, Any] = {
            "name": n.name,
            "translation": [float(v) for v in n.local_position],
            "rotation": [float(v) for v in n.local_rotation],
            "scale": [float(v) for v in n.local_scale],
        }
        if n.index in children_map:
            nd["children"] = children_map[n.index]
        nodes_json.append(nd)

    root_node_indices = [n.index for n in model.nodes if n.parent_index < 0]
    if not nodes_json:
        nodes_json.append({"name": model.name})
        root_node_indices = [0]

    # 2. Embed PNG textures & PBR materials
    images_json: list[dict[str, Any]] = []
    textures_json: list[dict[str, Any]] = []
    tex_index_by_name: dict[str, int] = {}
    for tname, ptex in sorted(model.textures.items()):
        bv_idx = add_buffer_view(ptex.png_bytes)
        img_idx = len(images_json)
        images_json.append({"name": tname, "bufferView": bv_idx, "mimeType": "image/png"})
        tex_idx = len(textures_json)
        textures_json.append({"source": img_idx, "name": tname})
        tex_index_by_name[tname] = tex_idx

    materials_json: list[dict[str, Any]] = []
    mat_index_by_name: dict[str, int] = {}
    for mname, pmat in sorted(model.materials.items()):
        pbr: dict[str, Any] = {
            "baseColorFactor": [float(c) for c in pmat.base_color],
            "metallicFactor": 0.0,
            "roughnessFactor": 0.9,
        }
        if pmat.albedo_texture and pmat.albedo_texture in tex_index_by_name:
            pbr["baseColorTexture"] = {"index": tex_index_by_name[pmat.albedo_texture]}
        sekai_maps: dict[str, int] = {}
        if pmat.shadow_texture and pmat.shadow_texture in tex_index_by_name:
            sekai_maps["shadowTex"] = tex_index_by_name[pmat.shadow_texture]
        if pmat.value_texture and pmat.value_texture in tex_index_by_name:
            sekai_maps["valueTex"] = tex_index_by_name[pmat.value_texture]
        if pmat.face_shadow_texture and pmat.face_shadow_texture in tex_index_by_name:
            sekai_maps["faceShadowTex"] = tex_index_by_name[pmat.face_shadow_texture]
        if pmat.eyelash_mask_texture and pmat.eyelash_mask_texture in tex_index_by_name:
            sekai_maps["eyelashMaskTex"] = tex_index_by_name[pmat.eyelash_mask_texture]
        m_entry: dict[str, Any] = {
            "name": mname,
            "pbrMetallicRoughness": pbr,
            "alphaMode": pmat.alpha_mode,
            "doubleSided": True,
            "extras": {
                "sekaiMaps": sekai_maps,
                "useFaceSdf": bool(pmat.use_face_sdf),
                "isEye": bool(pmat.is_eye),
                "isEyeHighlight": bool(pmat.is_eye_highlight),
                "shadowOff": bool(shadow_off),
                "skinColors": {
                    "default": list(pmat.default_skin_color),
                    "shadow1": list(pmat.shadow1_skin_color),
                    "shadow2": list(pmat.shadow2_skin_color),
                },
            },
        }
        if pmat.alpha_mode == "MASK":
            m_entry["alphaCutoff"] = float(pmat.alpha_cutoff)
        if shadow_off:
            m_entry["extensions"] = {"KHR_materials_unlit": {}}
        mat_idx = len(materials_json)
        materials_json.append(m_entry)
        mat_index_by_name[mname] = mat_idx

    # 3. Build meshes, morph targets & skins
    meshes_json: list[dict[str, Any]] = []
    skins_json: list[dict[str, Any]] = []
    total_blendshapes = 0
    for sm in model.meshes:
        vcount = int(sm.positions.shape[0])
        pos_arr = sm.positions.astype(np.float32)
        nrm_arr = sm.normals.astype(np.float32)
        # Flip V from Unity bottom-left to glTF top-left
        uv_arr = np.column_stack([sm.uv0[:, 0], 1.0 - sm.uv0[:, 1]]).astype(np.float32)

        attrs: dict[str, int] = {
            "POSITION": add_accessor(pos_arr, COMPONENT_FLOAT, "VEC3", target=TARGET_ARRAY_BUFFER, with_minmax=True),
            "NORMAL": add_accessor(nrm_arr, COMPONENT_FLOAT, "VEC3", target=TARGET_ARRAY_BUFFER),
            "TEXCOORD_0": add_accessor(uv_arr, COMPONENT_FLOAT, "VEC2", target=TARGET_ARRAY_BUFFER),
        }
        if sm.uv1 is not None and len(sm.uv1) == vcount:
            uv1_arr = np.column_stack([sm.uv1[:, 0], 1.0 - sm.uv1[:, 1]]).astype(np.float32)
            attrs["TEXCOORD_1"] = add_accessor(uv1_arr, COMPONENT_FLOAT, "VEC2", target=TARGET_ARRAY_BUFFER)

        skin_idx: int | None = None
        if sm.joints is not None and sm.weights is not None and sm.bone_node_indices:
            attrs["JOINTS_0"] = add_accessor(
                sm.joints.astype(np.uint16), COMPONENT_UNSIGNED_SHORT, "VEC4", target=TARGET_ARRAY_BUFFER
            )
            attrs["WEIGHTS_0"] = add_accessor(
                sm.weights.astype(np.float32), COMPONENT_FLOAT, "VEC4", target=TARGET_ARRAY_BUFFER
            )
            bcount = len(sm.bone_node_indices)
            if sm.bindposes is not None and len(sm.bindposes) == bcount:
                # glTF stores column-major MAT4 -> transpose row-major (B, 4, 4) before flatten
                ibm_col = np.transpose(sm.bindposes.astype(np.float32), (0, 2, 1)).reshape(bcount, 16)
            else:
                ibm_col = np.tile(np.eye(4, dtype=np.float32).reshape(1, 16), (bcount, 1))
            ibm_acc = add_accessor(ibm_col, COMPONENT_FLOAT, "MAT4")
            skin_idx = len(skins_json)
            skins_json.append(
                {
                    "name": f"{sm.name}_skin",
                    "joints": list(sm.bone_node_indices),
                    "inverseBindMatrices": ibm_acc,
                }
            )

        targets_list: list[dict[str, int]] = []
        target_names: list[str] = []
        if sm.blendshapes:
            for bs in sm.blendshapes:
                total_blendshapes += 1
                dp_dense = np.zeros((vcount, 3), dtype=np.float32)
                dn_dense = np.zeros((vcount, 3), dtype=np.float32)
                if len(bs.indices) > 0:
                    dp_dense[bs.indices] = bs.delta_positions.astype(np.float32)
                    dn_dense[bs.indices] = bs.delta_normals.astype(np.float32)
                dp_acc = add_accessor(dp_dense, COMPONENT_FLOAT, "VEC3", target=TARGET_ARRAY_BUFFER, with_minmax=True)
                dn_acc = add_accessor(dn_dense, COMPONENT_FLOAT, "VEC3", target=TARGET_ARRAY_BUFFER)
                targets_list.append({"POSITION": dp_acc, "NORMAL": dn_acc})
                target_names.append(bs.name)

        sub_parts = sm.submeshes if sm.submeshes else []
        prims: list[dict[str, Any]] = []
        if sub_parts:
            for sp in sub_parts:
                prim: dict[str, Any] = {
                    "attributes": dict(attrs),
                    "indices": add_accessor(sp.indices.astype(np.uint32), COMPONENT_UNSIGNED_INT, "SCALAR", target=TARGET_ELEMENT_ARRAY_BUFFER),
                }
                if sp.material_name and sp.material_name in mat_index_by_name:
                    prim["material"] = mat_index_by_name[sp.material_name]
                if targets_list:
                    prim["targets"] = targets_list
                prims.append(prim)
        else:
            prim = {
                "attributes": attrs,
                "indices": add_accessor(sm.indices.astype(np.uint32), COMPONENT_UNSIGNED_INT, "SCALAR", target=TARGET_ELEMENT_ARRAY_BUFFER),
            }
            if sm.material_name and sm.material_name in mat_index_by_name:
                prim["material"] = mat_index_by_name[sm.material_name]
            if targets_list:
                prim["targets"] = targets_list
            prims.append(prim)

        mesh_entry: dict[str, Any] = {"name": sm.name, "primitives": prims}
        if targets_list:
            mesh_entry["weights"] = [0.0] * len(targets_list)
            mesh_entry["extras"] = {"targetNames": target_names}

        mesh_idx = len(meshes_json)
        meshes_json.append(mesh_entry)

        mesh_node_idx = len(nodes_json)
        mesh_node: dict[str, Any] = {"name": f"{sm.name}_node", "mesh": mesh_idx}
        if skin_idx is not None:
            mesh_node["skin"] = skin_idx
        nodes_json.append(mesh_node)
        if skin_idx is None and sm.node_index is not None and 0 <= sm.node_index < len(model.nodes):
            nodes_json[sm.node_index].setdefault("children", []).append(mesh_node_idx)
        else:
            root_node_indices.append(mesh_node_idx)

    # 4. Build animations mapped by CRC32 transform path hash
    crc_to_node_idx = {n.path_crc32: n.index for n in model.nodes}
    animations_json: list[dict[str, Any]] = []
    for clip in animations or []:
        samplers: list[dict[str, Any]] = []
        channels: list[dict[str, Any]] = []
        for tr in clip.tracks:
            target_node = crc_to_node_idx.get(tr.path_crc32)
            if target_node is None or len(tr.times) == 0:
                continue
            if tr.attribute == 1:
                gl_path, acc_t, vals = "translation", "VEC3", tr.values.astype(np.float32)
            elif tr.attribute == 2:
                gl_path, acc_t, vals = "rotation", "VEC4", tr.values.astype(np.float32)
            elif tr.attribute == 3:
                gl_path, acc_t, vals = "scale", "VEC3", tr.values.astype(np.float32)
            elif tr.attribute == 4:
                gl_path, acc_t, vals = "rotation", "VEC4", _euler_deg_to_quat(tr.values)
            else:
                continue

            t_acc = add_accessor(tr.times.astype(np.float32), COMPONENT_FLOAT, "SCALAR", with_minmax=True)
            v_acc = add_accessor(vals, COMPONENT_FLOAT, acc_t)
            samp_idx = len(samplers)
            samplers.append({"input": t_acc, "output": v_acc, "interpolation": "LINEAR"})
            channels.append({"sampler": samp_idx, "target": {"node": target_node, "path": gl_path}})

        # Ensure animation duration survives even when tracks target an external rig
        if not channels and clip.duration > 0.0:
            t_arr = np.array([0.0, float(clip.duration)], dtype=np.float32)
            n0 = model.nodes[0] if model.nodes else None
            base_pos = list(n0.local_position) if n0 else [0.0, 0.0, 0.0]
            v_arr = np.array([base_pos, base_pos], dtype=np.float32)
            t_acc = add_accessor(t_arr, COMPONENT_FLOAT, "SCALAR", with_minmax=True)
            v_acc = add_accessor(v_arr, COMPONENT_FLOAT, "VEC3")
            samplers.append({"input": t_acc, "output": v_acc, "interpolation": "LINEAR"})
            channels.append({"sampler": 0, "target": {"node": 0, "path": "translation"}})

        if channels:
            animations_json.append({"name": clip.name, "samplers": samplers, "channels": channels})

    while len(bin_blob) % 4 != 0:
        bin_blob.append(0)

    gltf_doc: dict[str, Any] = {
        "asset": {"version": "2.0", "generator": "ProSekExporter/1.1"},
        "scene": 0,
        "scenes": [{"name": model.name, "nodes": root_node_indices}],
        "nodes": nodes_json,
        "meshes": meshes_json,
        "buffers": [{"byteLength": len(bin_blob)}],
        "bufferViews": buffer_views,
        "accessors": accessors,
    }
    if shadow_off:
        gltf_doc["extensionsUsed"] = ["KHR_materials_unlit"]
    if skins_json:
        gltf_doc["skins"] = skins_json
    if materials_json:
        gltf_doc["materials"] = materials_json
    if textures_json:
        gltf_doc["textures"] = textures_json
    if images_json:
        gltf_doc["images"] = images_json
    if animations_json:
        gltf_doc["animations"] = animations_json

    json_bytes = bytearray(json.dumps(gltf_doc, separators=(",", ":"), ensure_ascii=False).encode("utf-8"))
    while len(json_bytes) % 4 != 0:
        json_bytes.append(0x20)

    total_length = 12 + 8 + len(json_bytes) + 8 + len(bin_blob)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    with out_path.open("wb") as fh:
        fh.write(struct.pack("<III", GLTF_MAGIC, GLTF_VERSION, total_length))
        fh.write(struct.pack("<II", len(json_bytes), CHUNK_JSON))
        fh.write(json_bytes)
        fh.write(struct.pack("<II", len(bin_blob), CHUNK_BIN))
        fh.write(bin_blob)

    return {
        "path": str(out_path),
        "bytes": total_length,
        "vertex_count": model.total_vertices,
        "triangle_count": model.total_triangles,
        "skeleton_node_count": len(model.nodes),
        "texture_count": len(images_json),
        "blendshape_count": total_blendshapes,
        "animation_count": len(animations_json),
        "shadow_off": shadow_off,
    }


def read_glb_summary(glb_path: Path) -> dict[str, Any]:
    """Re-import a `.glb` file and validate binary chunks, vertices, skin joints, textures, and animations."""
    raw = glb_path.read_bytes()
    if len(raw) < 28:
        raise AssetParseError("GLB.size", file=glb_path, offset=0, expected=">=28", actual=len(raw))
    magic, version, total_len = struct.unpack_from("<III", raw, 0)
    if magic != GLTF_MAGIC or version != GLTF_VERSION or total_len != len(raw):
        raise AssetParseError(
            "GLB.header",
            file=glb_path,
            offset=0,
            expected=(GLTF_MAGIC, GLTF_VERSION, len(raw)),
            actual=(magic, version, total_len),
        )

    json_len, json_type = struct.unpack_from("<II", raw, 12)
    if json_type != CHUNK_JSON or 20 + json_len > len(raw):
        raise AssetParseError("GLB.json_chunk", file=glb_path, offset=12, expected=CHUNK_JSON, actual=json_type)
    doc = json.loads(raw[20 : 20 + json_len].decode("utf-8"))

    bin_off = 20 + json_len
    bin_len, bin_type = struct.unpack_from("<II", raw, bin_off)
    if bin_type != CHUNK_BIN or bin_off + 8 + bin_len != len(raw):
        raise AssetParseError("GLB.bin_chunk", file=glb_path, offset=bin_off, expected=CHUNK_BIN, actual=bin_type)
    bin_data = memoryview(raw)[bin_off + 8 : bin_off + 8 + bin_len]

    bvs = doc.get("bufferViews") or []
    accs = doc.get("accessors") or []

    # Validate every bufferView fits in BIN
    for idx, bv in enumerate(bvs):
        boff = int(bv["byteOffset"])
        blen = int(bv["byteLength"])
        if boff < 0 or blen < 0 or boff + blen > len(bin_data):
            raise AssetParseError(f"GLB.bufferView[{idx}]", file=glb_path, offset=boff, expected=f"<={len(bin_data)}", actual=boff + blen)

    total_verts = 0
    total_tris = 0
    blendshape_names: list[str] = []
    has_uv1 = False
    for mesh in doc.get("meshes") or []:
        seen_pos_accs: set[int] = set()
        prims = mesh.get("primitives") or []
        t_names = list((mesh.get("extras") or {}).get("targetNames") or [])
        if t_names:
            blendshape_names.extend(str(n) for n in t_names)
        elif prims and prims[0].get("targets"):
            blendshape_names.extend(f"target_{i}" for i in range(len(prims[0]["targets"])))
        for prim in prims:
            pos_idx = int(prim["attributes"]["POSITION"])
            pos_acc = accs[pos_idx]
            idx_acc = accs[int(prim["indices"])]
            if pos_idx not in seen_pos_accs:
                seen_pos_accs.add(pos_idx)
                total_verts += int(pos_acc["count"])
            total_tris += int(idx_acc["count"]) // 3
            if "TEXCOORD_1" in prim["attributes"]:
                has_uv1 = True
            if "WEIGHTS_0" in prim["attributes"]:
                w_acc = accs[int(prim["attributes"]["WEIGHTS_0"])]
                w_bv = bvs[int(w_acc["bufferView"])]
                w_arr = np.frombuffer(
                    bin_data[w_bv["byteOffset"] : w_bv["byteOffset"] + w_bv["byteLength"]],
                    dtype="<f4",
                ).reshape(int(w_acc["count"]), 4)
                if not np.all(np.isfinite(w_arr)):
                    raise AssetParseError("GLB.skin_weights_nan", file=glb_path, expected="finite", actual="NaN/Inf")

    # Skeleton nodes are nodes without a `"mesh"` key
    skeleton_nodes = [n for n in (doc.get("nodes") or []) if "mesh" not in n]
    unique_skin_joints: set[int] = set()
    for sk in doc.get("skins") or []:
        unique_skin_joints.update(int(j) for j in sk.get("joints") or [])

    anim_summaries = []
    for anim in doc.get("animations") or []:
        max_t = 0.0
        for samp in anim.get("samplers") or []:
            in_acc = accs[int(samp["input"])]
            in_bv = bvs[int(in_acc["bufferView"])]
            t_arr = np.frombuffer(
                bin_data[in_bv["byteOffset"] : in_bv["byteOffset"] + in_bv["byteLength"]],
                dtype="<f4",
            )
            if len(t_arr) > 0:
                curr_max = float(t_arr.max())
                if math.isfinite(curr_max):
                    max_t = max(max_t, curr_max)
        anim_summaries.append({"name": anim.get("name", ""), "duration": round(max_t, 4), "channels": len(anim.get("channels") or [])})

    return {
        "vertex_count": total_verts,
        "triangle_count": total_tris,
        "skeleton_node_count": len(skeleton_nodes),
        "unique_joint_count": len(unique_skin_joints),
        "material_count": len(doc.get("materials") or []),
        "texture_count": len(doc.get("images") or []),
        "blendshape_count": len(blendshape_names),
        "blendshape_names": blendshape_names,
        "has_uv1": has_uv1,
        "animations": anim_summaries,
    }
