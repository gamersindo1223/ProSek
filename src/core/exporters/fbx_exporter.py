"""Autodesk Kaydara Binary FBX (version 7400) exporter and verification re-importer."""

from __future__ import annotations

import math
import struct
import zlib
from pathlib import Path
from typing import Any

import numpy as np

from src.core.errors import AssetParseError
from src.core.unity_assets import ParsedAnimation, ParsedModel

FBX_MAGIC = b"Kaydara FBX Binary  \x00\x1a\x00"
FBX_VERSION = 7400
FBX_TICKS_PER_SECOND = 46186158000
NULL_RECORD_7400 = b"\x00" * 13  # 4+4+4+1 in 32-bit offset FBX 7400


def _quat_to_euler_deg_xyz(q: tuple[float, float, float, float]) -> tuple[float, float, float]:
    x, y, z, w = q
    sinr_cosp = 2.0 * (w * x + y * z)
    cosr_cosp = 1.0 - 2.0 * (x * x + y * y)
    rx = math.degrees(math.atan2(sinr_cosp, cosr_cosp))

    sinp = 2.0 * (w * y - z * x)
    ry = math.degrees(math.copysign(math.pi / 2.0, sinp) if abs(sinp) >= 1.0 else math.asin(sinp))

    siny_cosp = 2.0 * (w * z + x * y)
    cosy_cosp = 1.0 - 2.0 * (y * y + z * z)
    rz = math.degrees(math.atan2(siny_cosp, cosy_cosp))
    return (rx, ry, rz)


def _prop_i32(val: int) -> bytes:
    return b"I" + struct.pack("<i", int(val))


def _prop_i64(val: int) -> bytes:
    return b"L" + struct.pack("<q", int(val))


def _prop_f64(val: float) -> bytes:
    return b"D" + struct.pack("<d", float(val))


def _prop_str(val: str) -> bytes:
    enc = val.encode("utf-8")
    return b"S" + struct.pack("<I", len(enc)) + enc


def _prop_raw(val: bytes) -> bytes:
    return b"R" + struct.pack("<I", len(val)) + val


def _prop_array(type_code: bytes, arr: np.ndarray, *, compress: bool = True) -> bytes:
    raw = np.ascontiguousarray(arr).tobytes()
    count = int(arr.size)
    if compress and len(raw) >= 256:
        comp = zlib.compress(raw, level=6)
        return type_code + struct.pack("<III", count, 1, len(comp)) + comp
    return type_code + struct.pack("<III", count, 0, len(raw)) + raw


class _FbxNode:
    def __init__(self, name: str, props: list[bytes] | None = None, children: list[_FbxNode] | None = None) -> None:
        self.name = name
        self.props = props or []
        self.children = children or []

    def serialize(self, base_offset: int) -> bytes:
        name_bytes = self.name.encode("utf-8")
        prop_bytes = b"".join(self.props)
        header_size = 13 + len(name_bytes)
        cur_offset = base_offset + header_size + len(prop_bytes)

        child_blobs: list[bytes] = []
        for ch in self.children:
            cb = ch.serialize(cur_offset)
            child_blobs.append(cb)
            cur_offset += len(cb)

        if self.children or not self.props:
            child_blobs.append(NULL_RECORD_7400)
            cur_offset += len(NULL_RECORD_7400)

        end_offset = cur_offset
        header = struct.pack("<IIIb", end_offset, len(self.props), len(prop_bytes), len(name_bytes)) + name_bytes
        return header + prop_bytes + b"".join(child_blobs)


def _prop70_entry(pname: str, ptype1: str, ptype2: str, flags: str, *extra_props: bytes) -> _FbxNode:
    return _FbxNode("P", [_prop_str(pname), _prop_str(ptype1), _prop_str(ptype2), _prop_str(flags), *extra_props])


def export_fbx(
    model: ParsedModel,
    out_path: Path,
    *,
    animations: list[ParsedAnimation] | None = None,
) -> dict[str, Any]:
    """Export `ParsedModel` (meshes, skeleton, skin weights, materials, textures) + `animations` to Binary FBX 7400."""
    next_id = 100000

    def alloc_id() -> int:
        nonlocal next_id
        nid = next_id
        next_id += 1
        return nid

    objects_children: list[_FbxNode] = []
    connections: list[_FbxNode] = []

    def connect_oo(child_id: int, parent_id: int) -> None:
        connections.append(_FbxNode("C", [_prop_str("OO"), _prop_i64(child_id), _prop_i64(parent_id)]))

    def connect_op(child_id: int, parent_id: int, prop_name: str) -> None:
        connections.append(_FbxNode("C", [_prop_str("OP"), _prop_i64(child_id), _prop_i64(parent_id), _prop_str(prop_name)]))

    # 1. Skeleton LimbNode Models
    node_fbx_ids: dict[int, int] = {}
    for n in model.nodes:
        nid = alloc_id()
        node_fbx_ids[n.index] = nid
        euler = _quat_to_euler_deg_xyz(n.local_rotation)
        p70 = _FbxNode(
            "Properties70",
            children=[
                _prop70_entry("Lcl Translation", "Lcl Translation", "", "A", _prop_f64(n.local_position[0]), _prop_f64(n.local_position[1]), _prop_f64(n.local_position[2])),
                _prop70_entry("Lcl Rotation", "Lcl Rotation", "", "A", _prop_f64(euler[0]), _prop_f64(euler[1]), _prop_f64(euler[2])),
                _prop70_entry("Lcl Scaling", "Lcl Scaling", "", "A", _prop_f64(n.local_scale[0]), _prop_f64(n.local_scale[1]), _prop_f64(n.local_scale[2])),
            ],
        )
        limb = _FbxNode(
            "Model",
            [_prop_i64(nid), _prop_str(f"{n.name}\x00\x01Model"), _prop_str("LimbNode")],
            [_FbxNode("Version", [_prop_i32(232)]), p70],
        )
        objects_children.append(limb)
        parent_fbx = node_fbx_ids.get(n.parent_index, 0) if n.parent_index >= 0 else 0
        connect_oo(nid, parent_fbx)

    # 2. Embedded PNG Videos + Textures + Materials
    tex_fbx_ids: dict[str, int] = {}
    for tname, ptex in sorted(model.textures.items()):
        vid_id = alloc_id()
        tex_id = alloc_id()
        tex_fbx_ids[tname] = tex_id
        rel_fn = f"{tname}.png"
        video_node = _FbxNode(
            "Video",
            [_prop_i64(vid_id), _prop_str(f"{tname}\x00\x01Video"), _prop_str("Clip")],
            [
                _FbxNode("Type", [_prop_str("Clip")]),
                _FbxNode("RelativeFilename", [_prop_str(rel_fn)]),
                _FbxNode("Content", [_prop_raw(ptex.png_bytes)]),
            ],
        )
        tex_node = _FbxNode(
            "Texture",
            [_prop_i64(tex_id), _prop_str(f"{tname}\x00\x01Texture"), _prop_str("")],
            [
                _FbxNode("Type", [_prop_str("TextureVideoClip")]),
                _FbxNode("Version", [_prop_i32(202)]),
                _FbxNode("RelativeFilename", [_prop_str(rel_fn)]),
            ],
        )
        objects_children.extend([video_node, tex_node])
        connect_oo(vid_id, tex_id)

    mat_fbx_ids: dict[str, int] = {}
    for mname, pmat in sorted(model.materials.items()):
        mid = alloc_id()
        mat_fbx_ids[mname] = mid
        r, g, b, a = pmat.base_color
        mat_node = _FbxNode(
            "Material",
            [_prop_i64(mid), _prop_str(f"{mname}\x00\x01Material"), _prop_str("")],
            [
                _FbxNode("Version", [_prop_i32(102)]),
                _FbxNode("ShadingModel", [_prop_str("lambert")]),
                _FbxNode(
                    "Properties70",
                    children=[
                        _prop70_entry("DiffuseColor", "Color", "", "A", _prop_f64(r), _prop_f64(g), _prop_f64(b)),
                        _prop70_entry("Opacity", "double", "Number", "", _prop_f64(a)),
                    ],
                ),
            ],
        )
        objects_children.append(mat_node)
        if pmat.albedo_texture and pmat.albedo_texture in tex_fbx_ids:
            connect_op(tex_fbx_ids[pmat.albedo_texture], mid, "DiffuseColor")

    # 3. Meshes + Skin Deformers + Clusters
    for sm in model.meshes:
        geom_id = alloc_id()
        mesh_model_id = alloc_id()

        verts_f64 = sm.positions.astype(np.float64).reshape(-1)
        tris = sm.indices.astype(np.int32).copy().reshape(-1, 3)
        # FBX negates (~idx) the final vertex index of each polygon
        tris[:, 2] = ~tris[:, 2]
        poly_idx = tris.reshape(-1)

        normals_f64 = sm.normals.astype(np.float64).reshape(-1)
        uv_f64 = sm.uv0.astype(np.float64).reshape(-1)
        uv_idx = sm.indices.astype(np.int32)

        geom_node = _FbxNode(
            "Geometry",
            [_prop_i64(geom_id), _prop_str(f"{sm.name}\x00\x01Geometry"), _prop_str("Mesh")],
            [
                _FbxNode("GeometryVersion", [_prop_i32(124)]),
                _FbxNode("Vertices", [_prop_array(b"d", verts_f64)]),
                _FbxNode("PolygonVertexIndex", [_prop_array(b"i", poly_idx)]),
                _FbxNode(
                    "LayerElementNormal",
                    [_prop_i32(0)],
                    [
                        _FbxNode("Version", [_prop_i32(101)]),
                        _FbxNode("MappingInformationType", [_prop_str("ByVertice")]),
                        _FbxNode("ReferenceInformationType", [_prop_str("Direct")]),
                        _FbxNode("Normals", [_prop_array(b"d", normals_f64)]),
                    ],
                ),
                _FbxNode(
                    "LayerElementUV",
                    [_prop_i32(0)],
                    [
                        _FbxNode("Version", [_prop_i32(101)]),
                        _FbxNode("MappingInformationType", [_prop_str("ByPolygonVertex")]),
                        _FbxNode("ReferenceInformationType", [_prop_str("IndexToDirect")]),
                        _FbxNode("UV", [_prop_array(b"d", uv_f64)]),
                        _FbxNode("UVIndex", [_prop_array(b"i", uv_idx)]),
                    ],
                ),
            ],
        )
        mesh_model_node = _FbxNode(
            "Model",
            [_prop_i64(mesh_model_id), _prop_str(f"{sm.name}\x00\x01Model"), _prop_str("Mesh")],
            [_FbxNode("Version", [_prop_i32(232)])],
        )
        objects_children.extend([geom_node, mesh_model_node])
        is_skinned = sm.joints is not None and sm.weights is not None and bool(sm.bone_node_indices)
        parent_mesh_fbx = (
            node_fbx_ids[sm.node_index]
            if (not is_skinned and sm.node_index is not None and sm.node_index in node_fbx_ids)
            else 0
        )
        connect_oo(mesh_model_id, parent_mesh_fbx)
        connect_oo(geom_id, mesh_model_id)
        if sm.material_name and sm.material_name in mat_fbx_ids:
            connect_oo(mat_fbx_ids[sm.material_name], mesh_model_id)

        if sm.joints is not None and sm.weights is not None and sm.bone_node_indices:
            skin_id = alloc_id()
            skin_node = _FbxNode(
                "Deformer",
                [_prop_i64(skin_id), _prop_str(f"{sm.name}_Skin\x00\x01Deformer"), _prop_str("Skin")],
                [_FbxNode("Version", [_prop_i32(101)])],
            )
            objects_children.append(skin_node)
            connect_oo(skin_id, geom_id)

            # Group vertex influences per bone index
            j_flat = sm.joints
            w_flat = sm.weights
            for b_slot, bone_node_idx in enumerate(sm.bone_node_indices):
                mask = (j_flat == b_slot) & (w_flat > 1e-6)
                v_indices, slot_cols = np.nonzero(mask)
                if len(v_indices) == 0:
                    continue
                v_weights = w_flat[v_indices, slot_cols].astype(np.float64)
                cluster_id = alloc_id()
                if sm.bindposes is not None and b_slot < len(sm.bindposes):
                    ibm = sm.bindposes[b_slot].astype(np.float64)
                    try:
                        link_m = np.linalg.inv(ibm).T.reshape(-1)
                    except np.linalg.LinAlgError:
                        link_m = np.eye(4, dtype=np.float64).reshape(-1)
                else:
                    link_m = np.eye(4, dtype=np.float64).reshape(-1)
                ident_m = np.eye(4, dtype=np.float64).reshape(-1)

                cluster_node = _FbxNode(
                    "Deformer",
                    [_prop_i64(cluster_id), _prop_str(f"Cluster_{b_slot}\x00\x01SubDeformer"), _prop_str("Cluster")],
                    [
                        _FbxNode("Version", [_prop_i32(100)]),
                        _FbxNode("Indexes", [_prop_array(b"i", v_indices.astype(np.int32))]),
                        _FbxNode("Weights", [_prop_array(b"d", v_weights)]),
                        _FbxNode("Transform", [_prop_array(b"d", ident_m, compress=False)]),
                        _FbxNode("TransformLink", [_prop_array(b"d", link_m, compress=False)]),
                    ],
                )
                objects_children.append(cluster_node)
                connect_oo(cluster_id, skin_id)
                if bone_node_idx in node_fbx_ids:
                    connect_oo(node_fbx_ids[bone_node_idx], cluster_id)

    # 4. Animations (`AnimationStack` -> `AnimationLayer` -> `AnimationCurveNode` -> `AnimationCurve`)
    crc_to_node_idx = {n.path_crc32: n.index for n in model.nodes}
    exported_anims = 0
    for clip in animations or []:
        stack_id = alloc_id()
        layer_id = alloc_id()
        stop_ticks = int(round(clip.duration * FBX_TICKS_PER_SECOND))
        stack_node = _FbxNode(
            "AnimationStack",
            [_prop_i64(stack_id), _prop_str(f"{clip.name}\x00\x01AnimStack"), _prop_str("")],
            [
                _FbxNode(
                    "Properties70",
                    children=[
                        _prop70_entry("LocalStop", "KTime", "Time", "", _prop_i64(stop_ticks)),
                        _prop70_entry("ReferenceStop", "KTime", "Time", "", _prop_i64(stop_ticks)),
                    ],
                )
            ],
        )
        layer_node = _FbxNode(
            "AnimationLayer",
            [_prop_i64(layer_id), _prop_str(f"{clip.name}_Layer\x00\x01AnimLayer"), _prop_str("")],
        )
        objects_children.extend([stack_node, layer_node])
        connect_oo(layer_id, stack_id)
        exported_anims += 1

        for tr in clip.tracks:
            target_idx = crc_to_node_idx.get(tr.path_crc32)
            if target_idx is None or target_idx not in node_fbx_ids or len(tr.times) == 0:
                continue
            target_fbx = node_fbx_ids[target_idx]
            if tr.attribute == 1:
                prop_label, tag, vals3 = "Lcl Translation", "T", tr.values[:, :3]
            elif tr.attribute == 3:
                prop_label, tag, vals3 = "Lcl Scaling", "S", tr.values[:, :3]
            elif tr.attribute == 4:
                prop_label, tag, vals3 = "Lcl Rotation", "R", tr.values[:, :3]
            elif tr.attribute == 2:
                eulers = np.array([_quat_to_euler_deg_xyz(tuple(q)) for q in tr.values], dtype=np.float32)
                prop_label, tag, vals3 = "Lcl Rotation", "R", eulers
            else:
                continue

            cnode_id = alloc_id()
            cnode = _FbxNode(
                "AnimationCurveNode",
                [_prop_i64(cnode_id), _prop_str(f"{tag}\x00\x01AnimCurveNode"), _prop_str("")],
                [
                    _FbxNode(
                        "Properties70",
                        children=[
                            _prop70_entry("d|X", "Number", "", "A", _prop_f64(float(vals3[0, 0]))),
                            _prop70_entry("d|Y", "Number", "", "A", _prop_f64(float(vals3[0, 1]))),
                            _prop70_entry("d|Z", "Number", "", "A", _prop_f64(float(vals3[0, 2]))),
                        ],
                    )
                ],
            )
            objects_children.append(cnode)
            connect_oo(cnode_id, layer_id)
            connect_op(cnode_id, target_fbx, prop_label)

            key_times = np.round(tr.times.astype(np.float64) * FBX_TICKS_PER_SECOND).astype(np.int64)
            for axis_i, axis_ch in enumerate(("d|X", "d|Y", "d|Z")):
                curve_id = alloc_id()
                key_vals = vals3[:, axis_i].astype(np.float32)
                curve_node = _FbxNode(
                    "AnimationCurve",
                    [_prop_i64(curve_id), _prop_str("\x00\x01AnimCurve"), _prop_str("")],
                    [
                        _FbxNode("Default", [_prop_f64(float(key_vals[0]))]),
                        _FbxNode("KeyVer", [_prop_i32(4008)]),
                        _FbxNode("KeyTime", [_prop_array(b"l", key_times)]),
                        _FbxNode("KeyValueFloat", [_prop_array(b"f", key_vals)]),
                    ],
                )
                objects_children.append(curve_node)
                connect_op(curve_id, cnode_id, axis_ch)

    top_nodes = [
        _FbxNode(
            "FBXHeaderExtension",
            children=[
                _FbxNode("FBXHeaderVersion", [_prop_i32(1003)]),
                _FbxNode("FBXVersion", [_prop_i32(FBX_VERSION)]),
                _FbxNode("Creator", [_prop_str("ProSekExporter/1.0")]),
            ],
        ),
        _FbxNode(
            "GlobalSettings",
            children=[
                _FbxNode("Version", [_prop_i32(1000)]),
                _FbxNode(
                    "Properties70",
                    children=[
                        _prop70_entry("UpAxis", "int", "Integer", "", _prop_i32(1)),
                        _prop70_entry("FrontAxis", "int", "Integer", "", _prop_i32(2)),
                        _prop70_entry("CoordAxis", "int", "Integer", "", _prop_i32(0)),
                        _prop70_entry("UnitScaleFactor", "double", "Number", "", _prop_f64(100.0)),
                    ],
                ),
            ],
        ),
        _FbxNode("Objects", children=objects_children),
        _FbxNode("Connections", children=connections),
    ]

    out = bytearray(FBX_MAGIC)
    out.extend(struct.pack("<I", FBX_VERSION))
    for tn in top_nodes:
        out.extend(tn.serialize(len(out)))
    out.extend(NULL_RECORD_7400)

    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(bytes(out))

    return {
        "path": str(out_path),
        "bytes": len(out),
        "vertex_count": model.total_vertices,
        "triangle_count": model.total_triangles,
        "bone_count": len(model.nodes),
        "texture_count": len(model.textures),
        "animation_count": exported_anims,
    }


def _read_fbx_props(buf: memoryview, pos: int, count: int, source: Path) -> tuple[list[Any], int]:
    props: list[Any] = []
    for _ in range(count):
        tcode = chr(buf[pos])
        pos += 1
        if tcode == "I":
            props.append(struct.unpack_from("<i", buf, pos)[0])
            pos += 4
        elif tcode == "L":
            props.append(struct.unpack_from("<q", buf, pos)[0])
            pos += 8
        elif tcode == "F":
            props.append(struct.unpack_from("<f", buf, pos)[0])
            pos += 4
        elif tcode == "D":
            props.append(struct.unpack_from("<d", buf, pos)[0])
            pos += 8
        elif tcode == "Y":
            props.append(struct.unpack_from("<h", buf, pos)[0])
            pos += 2
        elif tcode in ("C", "B"):
            props.append(int(buf[pos]))
            pos += 1
        elif tcode in ("S", "R"):
            slen = struct.unpack_from("<I", buf, pos)[0]
            pos += 4
            chunk = bytes(buf[pos : pos + slen])
            pos += slen
            props.append(chunk.decode("utf-8", "replace") if tcode == "S" else chunk)
        elif tcode in ("f", "d", "l", "i", "b"):
            arr_len, encoding, comp_len = struct.unpack_from("<III", buf, pos)
            pos += 12
            raw_slice = bytes(buf[pos : pos + comp_len])
            pos += comp_len
            if encoding == 1:
                raw_slice = zlib.decompress(raw_slice)
            dtype_map = {"f": "<f4", "d": "<f8", "l": "<i8", "i": "<i4", "b": "u1"}
            arr = np.frombuffer(raw_slice, dtype=dtype_map[tcode])
            if len(arr) != arr_len:
                raise AssetParseError("FBX.array_len", file=source, offset=pos, expected=arr_len, actual=len(arr))
            props.append(arr)
        else:
            raise AssetParseError("FBX.prop_type", file=source, offset=pos - 1, expected="known FBX type code", actual=tcode)
    return props, pos


def _parse_fbx_nodes(buf: memoryview, start: int, limit: int, source: Path) -> list[tuple[str, list[Any], list[Any]]]:
    nodes = []
    pos = start
    while pos + 13 <= limit:
        end_off, num_props, prop_bytes_len, name_len = struct.unpack_from("<IIIb", buf, pos)
        if end_off == 0 and num_props == 0 and prop_bytes_len == 0 and name_len == 0:
            break
        if end_off > limit or end_off <= pos:
            raise AssetParseError("FBX.node_end_offset", file=source, offset=pos, expected=f"({pos}..{limit}]", actual=end_off)
        name = bytes(buf[pos + 13 : pos + 13 + name_len]).decode("utf-8", "replace")
        p_start = pos + 13 + name_len
        props, after_props = _read_fbx_props(buf, p_start, num_props, source)
        if after_props != p_start + prop_bytes_len:
            raise AssetParseError("FBX.prop_list_len", file=source, offset=p_start, expected=p_start + prop_bytes_len, actual=after_props)
        children = _parse_fbx_nodes(buf, after_props, end_off, source) if after_props < end_off else []
        nodes.append((name, props, children))
        pos = end_off
    return nodes


def read_fbx_summary(fbx_path: Path) -> dict[str, Any]:
    """Re-import a Binary FBX 7400 file and extract vertex counts, bone counts, skin clusters, textures, and animations."""
    raw = fbx_path.read_bytes()
    if len(raw) < 27 or raw[:23] != FBX_MAGIC:
        raise AssetParseError("FBX.magic", file=fbx_path, offset=0, expected=FBX_MAGIC, actual=raw[:23])
    version = struct.unpack_from("<I", raw, 23)[0]
    if version < 7100 or version >= 7500:
        raise AssetParseError("FBX.version", file=fbx_path, offset=23, expected="7100..7499", actual=version)

    top = _parse_fbx_nodes(memoryview(raw), 27, len(raw), fbx_path)
    objects_node = next((n for n in top if n[0] == "Objects"), None)
    if objects_node is None:
        raise AssetParseError("FBX.Objects", file=fbx_path, offset=27, expected="Objects section", actual=[n[0] for n in top])

    total_verts = 0
    total_tris = 0
    limb_count = 0
    cluster_count = 0
    texture_count = 0
    animations: list[dict[str, Any]] = []
    max_curve_time_sec = 0.0

    for name, props, children in objects_node[2]:
        if name == "Geometry" and len(props) >= 3 and props[2] == "Mesh":
            for cname, cprops, _ in children:
                if cname == "Vertices" and cprops:
                    total_verts += int(len(cprops[0]) // 3)
                elif cname == "PolygonVertexIndex" and cprops:
                    # Count negative indices (one per polygon/triangle)
                    total_tris += int(np.sum(cprops[0] < 0))
        elif name == "Model" and len(props) >= 3 and props[2] == "LimbNode":
            limb_count += 1
        elif name == "Deformer" and len(props) >= 3 and props[2] == "Cluster":
            cluster_count += 1
        elif name == "Video":
            texture_count += 1
        elif name == "AnimationCurve":
            for cname, cprops, _ in children:
                if cname == "KeyTime" and cprops and len(cprops[0]) > 0:
                    max_curve_time_sec = max(max_curve_time_sec, float(cprops[0].max()) / FBX_TICKS_PER_SECOND)
        elif name == "AnimationStack":
            stack_name = str(props[1]).split("\x00", 1)[0] if len(props) >= 2 else ""
            stop_sec = 0.0
            for cname, _, cchildren in children:
                if cname == "Properties70":
                    for pname, pprops, _ in cchildren:
                        if pname == "P" and len(pprops) >= 5 and pprops[0] == "LocalStop":
                            stop_sec = float(pprops[4]) / FBX_TICKS_PER_SECOND
            animations.append({"name": stack_name, "duration": round(stop_sec, 4)})

    if animations and max_curve_time_sec > 0.0:
        for a in animations:
            if a["duration"] == 0.0:
                a["duration"] = round(max_curve_time_sec, 4)

    return {
        "vertex_count": total_verts,
        "triangle_count": total_tris,
        "bone_count": limb_count,
        "cluster_count": cluster_count,
        "texture_count": texture_count,
        "animations": animations,
    }
