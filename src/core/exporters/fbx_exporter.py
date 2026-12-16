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

# Autodesk FBX 7400 binary CRC-matched CreationTime / FileId / FootId triple + trailing magic
FBX_CREATION_TIME = "1970-01-01 10:00:00:000"
FBX_FILE_ID = b"\x28\xb3\x2a\xeb\xb6\x24\xcc\xc2\xbf\xc8\xb0\x2a\xa9\x2b\xfc\xf1"
FBX_FOOT_ID = b"\xfa\xbc\xab\x09\xd0\xc8\xd4\x66\xb1\x76\xfb\x83\x1c\xf7\x26\x7e"
FBX_FOOTER_MAGIC = b"\xf8\x5a\x8c\x6a\xde\xf5\xd9\x7e\xec\xe9\x0c\xe3\x75\x8f\x29\x0b"
_ALWAYS_SENTINEL_NODES = frozenset({"AnimationStack", "AnimationLayer"})

# Reflection matrix S = diag(-1, 1, 1, 1) for Unity left-handed -> FBX right-handed Y-up
_REFLECT_X = np.diag([-1.0, 1.0, 1.0, 1.0]).astype(np.float64)


def _reflect_quat_x(q: tuple[float, float, float, float]) -> tuple[float, float, float, float]:
    """Convert Unity left-handed quaternion `(x, y, z, w)` to right-handed (-X reflection)."""
    return (float(q[0]), -float(q[1]), -float(q[2]), float(q[3]))


def _quat_to_euler_deg_xyz(q: tuple[float, float, float, float]) -> tuple[float, float, float]:
    """Convert right-handed quaternion `(x, y, z, w)` to FBX extrinsic XYZ Euler degrees (`Rz * Ry * Rx`)."""
    x, y, z, w = q
    norm = math.sqrt(x * x + y * y + z * z + w * w)
    if norm > 1e-12:
        x, y, z, w = x / norm, y / norm, z / norm, w / norm
    else:
        return (0.0, 0.0, 0.0)

    sinp = 2.0 * (w * y - z * x)
    if abs(sinp) >= 0.999999:
        ry = math.degrees(math.copysign(math.pi / 2.0, sinp))
        rx = 0.0
        m01 = 2.0 * (x * y - w * z)
        m11 = 1.0 - 2.0 * (x * x + z * z)
        rz = math.degrees(math.atan2(-m01, m11))
        return (rx, ry, rz)

    sinr_cosp = 2.0 * (w * x + y * z)
    cosr_cosp = 1.0 - 2.0 * (x * x + y * y)
    rx = math.degrees(math.atan2(sinr_cosp, cosr_cosp))
    ry = math.degrees(math.asin(sinp))
    siny_cosp = 2.0 * (w * z + x * y)
    cosy_cosp = 1.0 - 2.0 * (y * y + z * z)
    rz = math.degrees(math.atan2(siny_cosp, cosy_cosp))
    return (rx, ry, rz)


def _unwrap_euler_series(eulers: np.ndarray) -> np.ndarray:
    """Keep consecutive `(K, 3)` Euler degree keyframes continuous across +/-180 deg seams."""
    out = eulers.astype(np.float64, copy=True)
    for k in range(1, len(out)):
        for axis in range(3):
            diff = out[k, axis] - out[k - 1, axis]
            while diff > 180.0:
                out[k, axis] -= 360.0
                diff -= 360.0
            while diff < -180.0:
                out[k, axis] += 360.0
                diff += 360.0
    return out


def _reflect_mat4_x(m: np.ndarray) -> np.ndarray:
    return _REFLECT_X @ m.astype(np.float64) @ _REFLECT_X


def _mat4_to_fbx_col_major(m: np.ndarray) -> np.ndarray:
    """Convert row-major `(4, 4)` matrix to FBX 16-element column-major float64 vector."""
    return np.ascontiguousarray(m.astype(np.float64).T.reshape(16))


def _trs_mat4_rh(
    pos: tuple[float, float, float],
    quat: tuple[float, float, float, float],
    scale: tuple[float, float, float],
) -> np.ndarray:
    x, y, z, w = quat
    norm = math.sqrt(x * x + y * y + z * z + w * w)
    if norm > 1e-12:
        x, y, z, w = x / norm, y / norm, z / norm, w / norm
    else:
        x, y, z, w = 0.0, 0.0, 0.0, 1.0
    xx, yy, zz = x * x, y * y, z * z
    xy, xz, yz = x * y, x * z, y * z
    wx, wy, wz = w * x, w * y, w * z
    sx, sy, sz = scale
    m = np.eye(4, dtype=np.float64)
    m[0, 0] = (1.0 - 2.0 * (yy + zz)) * sx
    m[0, 1] = 2.0 * (xy - wz) * sy
    m[0, 2] = 2.0 * (xz + wy) * sz
    m[1, 0] = 2.0 * (xy + wz) * sx
    m[1, 1] = (1.0 - 2.0 * (xx + zz)) * sy
    m[1, 2] = 2.0 * (yz - wx) * sz
    m[2, 0] = 2.0 * (xz - wy) * sx
    m[2, 1] = 2.0 * (yz + wx) * sy
    m[2, 2] = (1.0 - 2.0 * (xx + yy)) * sz
    m[0, 3], m[1, 3], m[2, 3] = pos[0], pos[1], pos[2]
    return m


def _decompose_mat4_trs(m: np.ndarray) -> tuple[tuple[float, float, float], tuple[float, float, float, float], tuple[float, float, float]]:
    pos = (float(m[0, 3]), float(m[1, 3]), float(m[2, 3]))
    c0, c1, c2 = m[:3, 0], m[:3, 1], m[:3, 2]
    sx = float(np.linalg.norm(c0))
    sy = float(np.linalg.norm(c1))
    sz = float(np.linalg.norm(c2))
    if float(np.dot(np.cross(c0, c1), c2)) < 0.0:
        sx = -sx
    sx = sx if abs(sx) > 1e-6 else 1.0
    sy = sy if abs(sy) > 1e-6 else 1.0
    sz = sz if abs(sz) > 1e-6 else 1.0
    r = np.column_stack([c0 / sx, c1 / sy, c2 / sz])
    tr = float(r[0, 0] + r[1, 1] + r[2, 2])
    if tr > 0.0:
        s = math.sqrt(tr + 1.0) * 2.0
        qw = 0.25 * s
        qx = (r[2, 1] - r[1, 2]) / s
        qy = (r[0, 2] - r[2, 0]) / s
        qz = (r[1, 0] - r[0, 1]) / s
    elif r[0, 0] > r[1, 1] and r[0, 0] > r[2, 2]:
        s = math.sqrt(max(1e-12, 1.0 + r[0, 0] - r[1, 1] - r[2, 2])) * 2.0
        qw = (r[2, 1] - r[1, 2]) / s
        qx = 0.25 * s
        qy = (r[0, 1] + r[1, 0]) / s
        qz = (r[0, 2] + r[2, 0]) / s
    elif r[1, 1] > r[2, 2]:
        s = math.sqrt(max(1e-12, 1.0 + r[1, 1] - r[0, 0] - r[2, 2])) * 2.0
        qw = (r[0, 2] - r[2, 0]) / s
        qx = (r[0, 1] + r[1, 0]) / s
        qy = 0.25 * s
        qz = (r[1, 2] + r[2, 1]) / s
    else:
        s = math.sqrt(max(1e-12, 1.0 + r[2, 2] - r[0, 0] - r[1, 1])) * 2.0
        qw = (r[1, 0] - r[0, 1]) / s
        qx = (r[0, 2] + r[2, 0]) / s
        qy = (r[1, 2] + r[2, 1]) / s
        qz = 0.25 * s
    return pos, (float(qx), float(qy), float(qz), float(qw)), (sx, sy, sz)


def _invert_mat4_safe(m: np.ndarray) -> np.ndarray:
    try:
        if abs(float(np.linalg.det(m))) < 1e-10:
            return np.eye(4, dtype=np.float64)
        return np.linalg.inv(m)
    except np.linalg.LinAlgError:
        return np.eye(4, dtype=np.float64)


def _prop_bool(val: bool) -> bytes:
    return b"C" + bytes([1 if val else 0])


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

        if self.children or not self.props or self.name in _ALWAYS_SENTINEL_NODES:
            child_blobs.append(NULL_RECORD_7400)
            cur_offset += len(NULL_RECORD_7400)

        end_offset = cur_offset
        header = struct.pack("<IIIB", end_offset, len(self.props), len(prop_bytes), len(name_bytes)) + name_bytes
        return header + prop_bytes + b"".join(child_blobs)


def _prop70_entry(pname: str, ptype1: str, ptype2: str, flags: str, *extra_props: bytes) -> _FbxNode:
    return _FbxNode("P", [_prop_str(pname), _prop_str(ptype1), _prop_str(ptype2), _prop_str(flags), *extra_props])


def _build_fbx_footer(current_offset: int, version: int = FBX_VERSION) -> bytes:
    out = bytearray()
    out.extend(FBX_FOOT_ID)
    out.extend(b"\x00" * 4)
    ofs = current_offset + len(out)
    pad = ((ofs + 15) & ~15) - ofs
    if pad == 0:
        pad = 16
    out.extend(b"\x00" * pad)
    out.extend(struct.pack("<I", version))
    out.extend(b"\x00" * 120)
    out.extend(FBX_FOOTER_MAGIC)
    return bytes(out)


def _build_definitions_node(objects_children: list[_FbxNode]) -> _FbxNode:
    counts: dict[str, int] = {}
    for obj in objects_children:
        counts[obj.name] = counts.get(obj.name, 0) + 1

    def_children: list[_FbxNode] = [
        _FbxNode("Version", [_prop_i32(100)]),
        _FbxNode("Count", [_prop_i32(len(objects_children) + 1)]),
        _FbxNode("ObjectType", [_prop_str("GlobalSettings")], [_FbxNode("Count", [_prop_i32(1)])]),
    ]
    template_names = {
        "Model": "FbxNode",
        "NodeAttribute": "FbxNull",
        "Geometry": "FbxMesh",
        "Material": "FbxSurfacePhong",
        "Texture": "FbxFileTexture",
        "Video": "FbxVideo",
        "Deformer": "FbxDeformer",
        "Pose": "FbxPose",
        "AnimationStack": "FbxAnimStack",
        "AnimationLayer": "FbxAnimLayer",
        "AnimationCurveNode": "FbxAnimCurveNode",
        "AnimationCurve": "FbxAnimCurve",
    }
    ordered_types = [
        "Model",
        "NodeAttribute",
        "Geometry",
        "Material",
        "Texture",
        "Video",
        "Deformer",
        "Pose",
        "AnimationStack",
        "AnimationLayer",
        "AnimationCurveNode",
        "AnimationCurve",
    ]
    for otype in ordered_types:
        cnt = counts.get(otype, 0)
        if cnt <= 0:
            continue
        ot_children = [_FbxNode("Count", [_prop_i32(cnt)])]
        tname = template_names.get(otype)
        if tname:
            ot_children.append(_FbxNode("PropertyTemplate", [_prop_str(tname)], [_FbxNode("Properties70")]))
        def_children.append(_FbxNode("ObjectType", [_prop_str(otype)], ot_children))
    return _FbxNode("Definitions", children=def_children)


def export_fbx(
    model: ParsedModel,
    out_path: Path,
    *,
    animations: list[ParsedAnimation] | None = None,
    shadow_off: bool = False,
) -> dict[str, Any]:
    """Export `ParsedModel` (meshes, skeleton, skin weights, blendshapes, materials, textures) + `animations` to Binary FBX 7400."""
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

    has_any_skinned = any(
        sm.joints is not None and sm.weights is not None and bool(sm.bone_node_indices)
        for sm in model.meshes
    )
    bone_node_set: set[int] = set()
    for sm in model.meshes:
        if sm.joints is not None and sm.weights is not None and sm.bone_node_indices:
            bone_node_set.update(sm.bone_node_indices)

    node_by_idx = {n.index: n for n in model.nodes}
    node_depth: dict[int, int] = {}
    is_limb_map: dict[int, bool] = {}
    base_local_rh: dict[int, np.ndarray] = {}
    base_world_rh: dict[int, np.ndarray] = {}
    for n in model.nodes:
        p_idx = n.parent_index if n.parent_index in node_by_idx else -1
        node_depth[n.index] = (node_depth[p_idx] + 1) if p_idx >= 0 else 0
        is_limb_map[n.index] = has_any_skinned and (n.index in bone_node_set or (p_idx >= 0 and is_limb_map.get(p_idx, False)))
        lp_rh = (-float(n.local_position[0]), float(n.local_position[1]), float(n.local_position[2]))
        lr_rh = _reflect_quat_x(n.local_rotation)
        ls_rh = (float(n.local_scale[0]), float(n.local_scale[1]), float(n.local_scale[2]))
        local_m = _trs_mat4_rh(lp_rh, lr_rh, ls_rh)
        base_local_rh[n.index] = local_m
        base_world_rh[n.index] = (base_world_rh[p_idx] @ local_m) if p_idx >= 0 else local_m

    # Compute unified world-space mesh alignment & canonical bone bind transforms across all skinned meshes
    mesh_align_map: dict[int, np.ndarray] = {}
    mesh_cluster_link_map: dict[int, list[np.ndarray]] = {}
    mesh_cluster_xform_map: dict[int, list[np.ndarray]] = {}
    canonical_bone_world: dict[int, np.ndarray] = {}

    skinned_order: list[tuple[int, int]] = []
    for sm_i, sm in enumerate(model.meshes):
        if sm.joints is None or sm.weights is None or not sm.bone_node_indices:
            continue
        min_d = min((node_depth.get(ni, 10**9) for ni in sm.bone_node_indices), default=10**9)
        skinned_order.append((min_d, sm_i))
    skinned_order.sort()

    for _, sm_i in skinned_order:
        sm = model.meshes[sm_i]
        b_count = len(sm.bone_node_indices)
        ibm_rh_list: list[np.ndarray] = []
        inv_ibm_rh_list: list[np.ndarray] = []
        has_nontrivial_bp = False
        for bi in range(b_count):
            if sm.bindposes is not None and bi < len(sm.bindposes):
                ibm_rh = _reflect_mat4_x(sm.bindposes[bi])
                if abs(float(np.linalg.det(ibm_rh))) < 1e-10:
                    ibm_rh = np.eye(4, dtype=np.float64)
                elif not np.allclose(ibm_rh, np.eye(4), atol=1e-5):
                    has_nontrivial_bp = True
            else:
                ibm_rh = np.eye(4, dtype=np.float64)
            ibm_rh_list.append(ibm_rh)
            inv_ibm_rh_list.append(_invert_mat4_safe(ibm_rh))

        shared_slot = -1
        shared_depth = 10**9
        root_bone_slot = 0
        root_bone_depth = 10**9
        for bi, ni in enumerate(sm.bone_node_indices):
            d = node_depth.get(ni, 10**9)
            if d < root_bone_depth:
                root_bone_depth = d
                root_bone_slot = bi
            if ni in canonical_bone_world and d < shared_depth:
                shared_depth = d
                shared_slot = bi

        if shared_slot >= 0 and has_nontrivial_bp:
            shared_ni = sm.bone_node_indices[shared_slot]
            m_mesh = canonical_bone_world[shared_ni] @ ibm_rh_list[shared_slot]
        elif has_nontrivial_bp:
            root_ni = sm.bone_node_indices[root_bone_slot]
            root_node = node_by_idx.get(root_ni)
            p_idx = root_node.parent_index if (root_node is not None and root_node.parent_index in base_world_rh) else -1
            m_mesh = base_world_rh[p_idx] if p_idx >= 0 else np.eye(4, dtype=np.float64)
        else:
            m_mesh = np.eye(4, dtype=np.float64)

        mesh_align_map[sm_i] = m_mesh
        links: list[np.ndarray] = []
        xforms: list[np.ndarray] = []
        for bi, ni in enumerate(sm.bone_node_indices):
            link_m = m_mesh @ inv_ibm_rh_list[bi]
            links.append(link_m)
            xforms.append(_invert_mat4_safe(link_m))
            if has_nontrivial_bp and ni not in canonical_bone_world:
                canonical_bone_world[ni] = link_m
        mesh_cluster_link_map[sm_i] = links
        mesh_cluster_xform_map[sm_i] = xforms

    final_world_rh: dict[int, np.ndarray] = {}
    for n in model.nodes:
        if n.index in canonical_bone_world:
            final_world_rh[n.index] = canonical_bone_world[n.index]
        else:
            p_idx = n.parent_index if n.parent_index in final_world_rh else -1
            final_world_rh[n.index] = (final_world_rh[p_idx] @ base_local_rh[n.index]) if p_idx >= 0 else base_local_rh[n.index]

    # 1. Hierarchy / Skeleton Models + NodeAttributes
    node_fbx_ids: dict[int, int] = {}
    used_model_names: set[str] = set()
    for n in model.nodes:
        nid = alloc_id()
        attr_id = alloc_id()
        node_fbx_ids[n.index] = nid

        p_idx = n.parent_index if n.parent_index in final_world_rh else -1
        local_final = (_invert_mat4_safe(final_world_rh[p_idx]) @ final_world_rh[n.index]) if p_idx >= 0 else final_world_rh[n.index]
        lp_rh, lr_rh, ls_rh = _decompose_mat4_trs(local_final)
        euler = _quat_to_euler_deg_xyz(lr_rh)

        is_limb = is_limb_map[n.index]
        model_subtype = "LimbNode" if is_limb else "Null"
        type_flag = "Skeleton" if is_limb else "Null"
        m_name = n.name
        if m_name in used_model_names and not is_limb:
            sfx = 1
            while f"{n.name}_{sfx}" in used_model_names:
                sfx += 1
            m_name = f"{n.name}_{sfx}"
        used_model_names.add(m_name)

        attr_children: list[_FbxNode] = [_FbxNode("TypeFlags", [_prop_str(type_flag)])]
        if is_limb:
            attr_children.append(
                _FbxNode("Properties70", children=[_prop70_entry("Size", "double", "Number", "", _prop_f64(1.0))])
            )
        attr_node = _FbxNode(
            "NodeAttribute",
            [_prop_i64(attr_id), _prop_str(f"{m_name}\x00\x01NodeAttribute"), _prop_str(model_subtype)],
            attr_children,
        )
        p70 = _FbxNode(
            "Properties70",
            children=[
                _prop70_entry("Lcl Translation", "Lcl Translation", "", "A", _prop_f64(lp_rh[0]), _prop_f64(lp_rh[1]), _prop_f64(lp_rh[2])),
                _prop70_entry("Lcl Rotation", "Lcl Rotation", "", "A", _prop_f64(euler[0]), _prop_f64(euler[1]), _prop_f64(euler[2])),
                _prop70_entry("Lcl Scaling", "Lcl Scaling", "", "A", _prop_f64(ls_rh[0]), _prop_f64(ls_rh[1]), _prop_f64(ls_rh[2])),
                _prop70_entry("RotationOrder", "enum", "", "", _prop_i32(0)),
                _prop70_entry("InheritType", "enum", "", "", _prop_i32(1)),
                _prop70_entry("DefaultAttributeIndex", "int", "Integer", "", _prop_i32(0)),
            ],
        )
        limb = _FbxNode(
            "Model",
            [_prop_i64(nid), _prop_str(f"{m_name}\x00\x01Model"), _prop_str(model_subtype)],
            [
                _FbxNode("Version", [_prop_i32(232)]),
                p70,
                _FbxNode("MultiLayer", [_prop_i32(0)]),
                _FbxNode("MultiTake", [_prop_i32(0)]),
                _FbxNode("Shading", [_prop_bool(True)]),
                _FbxNode("Culling", [_prop_str("CullingOff")]),
            ],
        )
        objects_children.extend([attr_node, limb])
        connect_oo(attr_id, nid)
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
                _FbxNode("Properties70", children=[_prop70_entry("Path", "KString", "XRefUrl", "", _prop_str(rel_fn))]),
                _FbxNode("UseMipMap", [_prop_i32(0)]),
                _FbxNode("Filename", [_prop_str(rel_fn)]),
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
                _FbxNode("TextureName", [_prop_str(f"{tname}\x00\x01Texture")]),
                _FbxNode(
                    "Properties70",
                    children=[
                        _prop70_entry("CurrentTextureBlendMode", "enum", "", "", _prop_i32(0)),
                        _prop70_entry("UVSet", "KString", "", "", _prop_str("UVMap")),
                        _prop70_entry("UseMaterial", "bool", "", "", _prop_i32(1)),
                        _prop70_entry("WrapModeU", "enum", "", "", _prop_i32(0)),
                        _prop70_entry("WrapModeV", "enum", "", "", _prop_i32(0)),
                    ],
                ),
                _FbxNode("Media", [_prop_str(f"{tname}\x00\x01Video")]),
                _FbxNode("FileName", [_prop_str(rel_fn)]),
                _FbxNode("RelativeFilename", [_prop_str(rel_fn)]),
                _FbxNode("ModelUVTranslation", [_prop_f64(0.0), _prop_f64(0.0)]),
                _FbxNode("ModelUVScaling", [_prop_f64(1.0), _prop_f64(1.0)]),
                _FbxNode("Texture_Alpha_Source", [_prop_str("None")]),
                _FbxNode("Cropping", [_prop_i32(0), _prop_i32(0), _prop_i32(0), _prop_i32(0)]),
            ],
        )
        objects_children.extend([video_node, tex_node])
        connect_oo(vid_id, tex_id)

    mat_fbx_ids: dict[str, int] = {}
    for mname, pmat in sorted(model.materials.items()):
        mid = alloc_id()
        mat_fbx_ids[mname] = mid
        r, g, b, a = (float(c) for c in pmat.base_color)
        transp = max(0.0, min(1.0, 1.0 - a))
        mat_p70_children: list[_FbxNode] = [
            _prop70_entry("ShadingModel", "KString", "", "", _prop_str("phong")),
            _prop70_entry("DiffuseColor", "Color", "", "A", _prop_f64(r), _prop_f64(g), _prop_f64(b)),
            _prop70_entry("DiffuseFactor", "Number", "", "A", _prop_f64(0.0 if shadow_off else 1.0)),
            _prop70_entry("AmbientColor", "Color", "", "A", _prop_f64(0.0), _prop_f64(0.0), _prop_f64(0.0)),
            _prop70_entry("AmbientFactor", "Number", "", "A", _prop_f64(0.0)),
            _prop70_entry("SpecularColor", "Color", "", "A", _prop_f64(0.0), _prop_f64(0.0), _prop_f64(0.0)),
            _prop70_entry("SpecularFactor", "Number", "", "A", _prop_f64(0.0)),
            _prop70_entry("Shininess", "Number", "", "A", _prop_f64(2.0)),
            _prop70_entry("ShininessExponent", "Number", "", "A", _prop_f64(2.0)),
            _prop70_entry(
                "EmissiveColor",
                "Color",
                "",
                "A",
                _prop_f64(r if shadow_off else 0.0),
                _prop_f64(g if shadow_off else 0.0),
                _prop_f64(b if shadow_off else 0.0),
            ),
            _prop70_entry("EmissiveFactor", "Number", "", "A", _prop_f64(1.0 if shadow_off else 0.0)),
            _prop70_entry("TransparentColor", "Color", "", "A", _prop_f64(transp), _prop_f64(transp), _prop_f64(transp)),
            _prop70_entry("TransparencyFactor", "Number", "", "A", _prop_f64(transp)),
            _prop70_entry("Opacity", "Number", "", "A", _prop_f64(a)),
        ]
        if pmat.shadow_texture and pmat.shadow_texture in tex_fbx_ids:
            mat_p70_children.append(_prop70_entry("SekaiShadowTex", "KString", "", "", _prop_str(f"{pmat.shadow_texture}.png")))
        if pmat.value_texture and pmat.value_texture in tex_fbx_ids:
            mat_p70_children.append(_prop70_entry("SekaiValueTex", "KString", "", "", _prop_str(f"{pmat.value_texture}.png")))
        if pmat.face_shadow_texture and pmat.face_shadow_texture in tex_fbx_ids:
            mat_p70_children.append(_prop70_entry("SekaiFaceShadowTex", "KString", "", "", _prop_str(f"{pmat.face_shadow_texture}.png")))
        if pmat.eyelash_mask_texture and pmat.eyelash_mask_texture in tex_fbx_ids:
            mat_p70_children.append(_prop70_entry("SekaiEyelashMaskTex", "KString", "", "", _prop_str(f"{pmat.eyelash_mask_texture}.png")))
        mat_p70_children.extend(
            [
                _prop70_entry("SekaiUseFaceSDF", "bool", "", "", _prop_i32(1 if pmat.use_face_sdf else 0)),
                _prop70_entry("SekaiIsEye", "bool", "", "", _prop_i32(1 if pmat.is_eye else 0)),
                _prop70_entry("SekaiIsEyeHighlight", "bool", "", "", _prop_i32(1 if pmat.is_eye_highlight else 0)),
                _prop70_entry("SekaiAlphaMode", "KString", "", "", _prop_str(pmat.alpha_mode)),
                _prop70_entry("SekaiAlphaCutoff", "Number", "", "", _prop_f64(pmat.alpha_cutoff)),
                _prop70_entry("SekaiShadowOff", "bool", "", "", _prop_i32(1 if shadow_off else 0)),
                _prop70_entry(
                    "SekaiDefaultSkinColor",
                    "Color",
                    "",
                    "",
                    _prop_f64(pmat.default_skin_color[0]),
                    _prop_f64(pmat.default_skin_color[1]),
                    _prop_f64(pmat.default_skin_color[2]),
                ),
                _prop70_entry(
                    "SekaiShadow1SkinColor",
                    "Color",
                    "",
                    "",
                    _prop_f64(pmat.shadow1_skin_color[0]),
                    _prop_f64(pmat.shadow1_skin_color[1]),
                    _prop_f64(pmat.shadow1_skin_color[2]),
                ),
                _prop70_entry(
                    "SekaiShadow2SkinColor",
                    "Color",
                    "",
                    "",
                    _prop_f64(pmat.shadow2_skin_color[0]),
                    _prop_f64(pmat.shadow2_skin_color[1]),
                    _prop_f64(pmat.shadow2_skin_color[2]),
                ),
            ]
        )
        mat_node = _FbxNode(
            "Material",
            [_prop_i64(mid), _prop_str(f"{mname}\x00\x01Material"), _prop_str("")],
            [
                _FbxNode("Version", [_prop_i32(102)]),
                _FbxNode("ShadingModel", [_prop_str("phong")]),
                _FbxNode("MultiLayer", [_prop_i32(0)]),
                _FbxNode("Properties70", children=mat_p70_children),
            ],
        )
        objects_children.append(mat_node)
        if pmat.albedo_texture and pmat.albedo_texture in tex_fbx_ids:
            connect_op(tex_fbx_ids[pmat.albedo_texture], mid, "DiffuseColor")
            if shadow_off:
                connect_op(tex_fbx_ids[pmat.albedo_texture], mid, "EmissiveColor")
            if pmat.is_eye_highlight or "_ehl_" in mname.lower():
                connect_op(tex_fbx_ids[pmat.albedo_texture], mid, "TransparencyFactor")
        if pmat.shadow_texture and pmat.shadow_texture in tex_fbx_ids:
            connect_op(tex_fbx_ids[pmat.shadow_texture], mid, "SekaiShadowTex")
        if pmat.value_texture and pmat.value_texture in tex_fbx_ids:
            connect_op(tex_fbx_ids[pmat.value_texture], mid, "SekaiValueTex")
        if pmat.face_shadow_texture and pmat.face_shadow_texture in tex_fbx_ids:
            connect_op(tex_fbx_ids[pmat.face_shadow_texture], mid, "SekaiFaceShadowTex")
        if pmat.eyelash_mask_texture and pmat.eyelash_mask_texture in tex_fbx_ids:
            connect_op(tex_fbx_ids[pmat.eyelash_mask_texture], mid, "SekaiEyelashMaskTex")

    # 3. Meshes + Skin Deformers + Clusters + BlendShapes (converted to right-handed Y-up CCW)
    bindpose_nodes: dict[int, np.ndarray] = {}
    total_blendshapes = 0
    for sm_i, sm in enumerate(model.meshes):
        geom_id = alloc_id()
        mesh_model_id = alloc_id()
        is_skinned = sm.joints is not None and sm.weights is not None and bool(sm.bone_node_indices)

        verts_rh = sm.positions.astype(np.float64).copy()
        verts_rh[:, 0] = -verts_rh[:, 0]
        norms_rh = sm.normals.astype(np.float64).copy()
        norms_rh[:, 0] = -norms_rh[:, 0]

        align_m: np.ndarray | None = None
        nrm_m: np.ndarray | None = None
        if is_skinned and sm_i in mesh_align_map:
            align_m = mesh_align_map[sm_i]
            verts_rh = verts_rh @ align_m[:3, :3].T + align_m[:3, 3]
            nrm_m = _invert_mat4_safe(align_m)[:3, :3].T
            norms_rh = norms_rh @ nrm_m.T
            n_lens = np.linalg.norm(norms_rh, axis=1, keepdims=True)
            norms_rh = np.where(n_lens > 1e-12, norms_rh / np.maximum(n_lens, 1e-12), norms_rh)

        verts_f64 = verts_rh.reshape(-1)
        normals_f64 = norms_rh.reshape(-1)

        # Build triangle indices & per-polygon material slot mapping
        use_multi_mat = len(sm.submeshes) > 1
        if use_multi_mat:
            tri_chunks = []
            mat_chunks = []
            mat_names_ordered: list[str | None] = []
            for sp_i, sp in enumerate(sm.submeshes):
                t_arr = sp.indices.astype(np.int32).reshape(-1, 3)[:, [0, 2, 1]].copy()
                tri_chunks.append(t_arr)
                mat_chunks.append(np.full(len(t_arr), sp_i, dtype=np.int32))
                mat_names_ordered.append(sp.material_name)
            tris = np.concatenate(tri_chunks, axis=0)
            mat_indices_arr = np.concatenate(mat_chunks, axis=0)
        else:
            tris = sm.indices.astype(np.int32).reshape(-1, 3)[:, [0, 2, 1]].copy()
            mat_indices_arr = None
            mat_names_ordered = [sm.submeshes[0].material_name if sm.submeshes else sm.material_name]

        uv_idx = tris.reshape(-1).copy()
        tris[:, 2] = ~tris[:, 2]
        poly_idx = tris.reshape(-1)

        uv_f64 = sm.uv0.astype(np.float64).reshape(-1)
        has_uv1 = sm.uv1 is not None and len(sm.uv1) == len(sm.positions)

        geom_children: list[_FbxNode] = [
            _FbxNode("GeometryVersion", [_prop_i32(124)]),
            _FbxNode("Vertices", [_prop_array(b"d", verts_f64)]),
            _FbxNode("PolygonVertexIndex", [_prop_array(b"i", poly_idx)]),
            _FbxNode(
                "LayerElementNormal",
                [_prop_i32(0)],
                [
                    _FbxNode("Version", [_prop_i32(101)]),
                    _FbxNode("Name", [_prop_str("")]),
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
                    _FbxNode("Name", [_prop_str("UVMap")]),
                    _FbxNode("MappingInformationType", [_prop_str("ByPolygonVertex")]),
                    _FbxNode("ReferenceInformationType", [_prop_str("IndexToDirect")]),
                    _FbxNode("UV", [_prop_array(b"d", uv_f64)]),
                    _FbxNode("UVIndex", [_prop_array(b"i", uv_idx)]),
                ],
            ),
        ]
        if has_uv1:
            uv1_f64 = sm.uv1.astype(np.float64).reshape(-1)
            geom_children.append(
                _FbxNode(
                    "LayerElementUV",
                    [_prop_i32(1)],
                    [
                        _FbxNode("Version", [_prop_i32(101)]),
                        _FbxNode("Name", [_prop_str("UVMap_SDF")]),
                        _FbxNode("MappingInformationType", [_prop_str("ByPolygonVertex")]),
                        _FbxNode("ReferenceInformationType", [_prop_str("IndexToDirect")]),
                        _FbxNode("UV", [_prop_array(b"d", uv1_f64)]),
                        _FbxNode("UVIndex", [_prop_array(b"i", uv_idx)]),
                    ],
                )
            )
        if mat_indices_arr is not None:
            geom_children.append(
                _FbxNode(
                    "LayerElementMaterial",
                    [_prop_i32(0)],
                    [
                        _FbxNode("Version", [_prop_i32(101)]),
                        _FbxNode("Name", [_prop_str("")]),
                        _FbxNode("MappingInformationType", [_prop_str("ByPolygon")]),
                        _FbxNode("ReferenceInformationType", [_prop_str("IndexToDirect")]),
                        _FbxNode("Materials", [_prop_array(b"i", mat_indices_arr)]),
                    ],
                )
            )
        else:
            geom_children.append(
                _FbxNode(
                    "LayerElementMaterial",
                    [_prop_i32(0)],
                    [
                        _FbxNode("Version", [_prop_i32(101)]),
                        _FbxNode("Name", [_prop_str("")]),
                        _FbxNode("MappingInformationType", [_prop_str("AllSame")]),
                        _FbxNode("ReferenceInformationType", [_prop_str("IndexToDirect")]),
                        _FbxNode("Materials", [_prop_array(b"i", np.array([0], dtype=np.int32), compress=False)]),
                    ],
                )
            )
        geom_children.append(
            _FbxNode(
                "Layer",
                [_prop_i32(0)],
                [
                    _FbxNode("Version", [_prop_i32(100)]),
                    _FbxNode("LayerElement", children=[_FbxNode("Type", [_prop_str("LayerElementNormal")]), _FbxNode("TypedIndex", [_prop_i32(0)])]),
                    _FbxNode("LayerElement", children=[_FbxNode("Type", [_prop_str("LayerElementUV")]), _FbxNode("TypedIndex", [_prop_i32(0)])]),
                    _FbxNode("LayerElement", children=[_FbxNode("Type", [_prop_str("LayerElementMaterial")]), _FbxNode("TypedIndex", [_prop_i32(0)])]),
                ],
            )
        )
        if has_uv1:
            geom_children.append(
                _FbxNode(
                    "Layer",
                    [_prop_i32(1)],
                    [
                        _FbxNode("Version", [_prop_i32(100)]),
                        _FbxNode("LayerElement", children=[_FbxNode("Type", [_prop_str("LayerElementUV")]), _FbxNode("TypedIndex", [_prop_i32(1)])]),
                    ],
                )
            )

        geom_node = _FbxNode(
            "Geometry",
            [_prop_i64(geom_id), _prop_str(f"{sm.name}\x00\x01Geometry"), _prop_str("Mesh")],
            geom_children,
        )
        mesh_p70 = _FbxNode(
            "Properties70",
            children=[
                _prop70_entry("Lcl Translation", "Lcl Translation", "", "A", _prop_f64(0.0), _prop_f64(0.0), _prop_f64(0.0)),
                _prop70_entry("Lcl Rotation", "Lcl Rotation", "", "A", _prop_f64(0.0), _prop_f64(0.0), _prop_f64(0.0)),
                _prop70_entry("Lcl Scaling", "Lcl Scaling", "", "A", _prop_f64(1.0), _prop_f64(1.0), _prop_f64(1.0)),
                _prop70_entry("DefaultAttributeIndex", "int", "Integer", "", _prop_i32(0)),
                _prop70_entry("InheritType", "enum", "", "", _prop_i32(1)),
            ],
        )
        mesh_mname = sm.name
        if mesh_mname in used_model_names:
            sfx = 1
            while f"{sm.name}_mesh{sfx}" in used_model_names:
                sfx += 1
            mesh_mname = f"{sm.name}_mesh{sfx}"
        used_model_names.add(mesh_mname)
        mesh_model_node = _FbxNode(
            "Model",
            [_prop_i64(mesh_model_id), _prop_str(f"{mesh_mname}\x00\x01Model"), _prop_str("Mesh")],
            [
                _FbxNode("Version", [_prop_i32(232)]),
                mesh_p70,
                _FbxNode("MultiLayer", [_prop_i32(0)]),
                _FbxNode("MultiTake", [_prop_i32(0)]),
                _FbxNode("Shading", [_prop_bool(True)]),
                _FbxNode("Culling", [_prop_str("CullingOff")]),
            ],
        )
        objects_children.extend([geom_node, mesh_model_node])
        parent_mesh_fbx = (
            node_fbx_ids[sm.node_index]
            if (not is_skinned and sm.node_index is not None and sm.node_index in node_fbx_ids)
            else 0
        )
        connect_oo(mesh_model_id, parent_mesh_fbx)
        connect_oo(geom_id, mesh_model_id)
        for mname_slot in mat_names_ordered:
            if mname_slot and mname_slot in mat_fbx_ids:
                connect_oo(mat_fbx_ids[mname_slot], mesh_model_id)

        if sm.blendshapes:
            bs_id = alloc_id()
            bs_node = _FbxNode(
                "Deformer",
                [_prop_i64(bs_id), _prop_str(f"{sm.name}_BlendShape\x00\x01Deformer"), _prop_str("BlendShape")],
                [_FbxNode("Version", [_prop_i32(100)])],
            )
            objects_children.append(bs_node)
            connect_oo(bs_id, geom_id)

            for bs in sm.blendshapes:
                total_blendshapes += 1
                chan_id = alloc_id()
                shape_geom_id = alloc_id()
                full_w = float(bs.full_weight) if bs.full_weight > 0.0 else 100.0
                chan_node = _FbxNode(
                    "Deformer",
                    [_prop_i64(chan_id), _prop_str(f"{bs.name}\x00\x01SubDeformer"), _prop_str("BlendShapeChannel")],
                    [
                        _FbxNode("Version", [_prop_i32(100)]),
                        _FbxNode("DeformPercent", [_prop_f64(0.0)]),
                        _FbxNode("FullWeights", [_prop_array(b"d", np.array([full_w], dtype=np.float64), compress=False)]),
                        _FbxNode(
                            "Properties70",
                            children=[_prop70_entry("DeformPercent", "Number", "", "A", _prop_f64(0.0))],
                        ),
                    ],
                )

                dp_rh = bs.delta_positions.astype(np.float64).copy()
                dn_rh = bs.delta_normals.astype(np.float64).copy()
                if len(dp_rh) > 0:
                    dp_rh[:, 0] = -dp_rh[:, 0]
                    dn_rh[:, 0] = -dn_rh[:, 0]
                    if align_m is not None:
                        dp_rh = dp_rh @ align_m[:3, :3].T
                    if nrm_m is not None:
                        dn_rh = dn_rh @ nrm_m.T

                shape_geom_node = _FbxNode(
                    "Geometry",
                    [_prop_i64(shape_geom_id), _prop_str(f"{bs.name}\x00\x01Geometry"), _prop_str("Shape")],
                    [
                        _FbxNode("Version", [_prop_i32(100)]),
                        _FbxNode("Indexes", [_prop_array(b"i", bs.indices.astype(np.int32))]),
                        _FbxNode("Vertices", [_prop_array(b"d", dp_rh.reshape(-1))]),
                        _FbxNode("Normals", [_prop_array(b"d", dn_rh.reshape(-1))]),
                    ],
                )
                objects_children.extend([chan_node, shape_geom_node])
                connect_oo(chan_id, bs_id)
                connect_oo(shape_geom_id, chan_id)

        if is_skinned:
            bindpose_nodes[mesh_model_id] = np.eye(4, dtype=np.float64)
            skin_id = alloc_id()
            skin_node = _FbxNode(
                "Deformer",
                [_prop_i64(skin_id), _prop_str(f"{sm.name}_Skin\x00\x01Deformer"), _prop_str("Skin")],
                [
                    _FbxNode("Version", [_prop_i32(101)]),
                    _FbxNode("Link_DeformAcuracy", [_prop_f64(50.0)]),
                ],
            )
            objects_children.append(skin_node)
            connect_oo(skin_id, geom_id)

            j_flat = sm.joints
            w_flat = sm.weights
            links = mesh_cluster_link_map[sm_i]
            xforms = mesh_cluster_xform_map[sm_i]
            for b_slot, bone_node_idx in enumerate(sm.bone_node_indices):
                mask = (j_flat == b_slot) & (w_flat > 1e-6)
                v_indices, slot_cols = np.nonzero(mask)
                if len(v_indices) == 0:
                    continue
                v_weights_raw = w_flat[v_indices, slot_cols].astype(np.float64)
                uniq_v, inv_idx = np.unique(v_indices.astype(np.int32), return_inverse=True)
                uniq_w = np.zeros(len(uniq_v), dtype=np.float64)
                np.add.at(uniq_w, inv_idx, v_weights_raw)

                cluster_id = alloc_id()
                link_mat = links[b_slot]
                xform_mat = xforms[b_slot]

                cluster_node = _FbxNode(
                    "Deformer",
                    [_prop_i64(cluster_id), _prop_str(f"Cluster_{b_slot}\x00\x01SubDeformer"), _prop_str("Cluster")],
                    [
                        _FbxNode("Version", [_prop_i32(100)]),
                        _FbxNode("UserData", [_prop_str(""), _prop_str("")]),
                        _FbxNode("Indexes", [_prop_array(b"i", uniq_v)]),
                        _FbxNode("Weights", [_prop_array(b"d", uniq_w)]),
                        _FbxNode("Transform", [_prop_array(b"d", _mat4_to_fbx_col_major(xform_mat), compress=False)]),
                        _FbxNode("TransformLink", [_prop_array(b"d", _mat4_to_fbx_col_major(link_mat), compress=False)]),
                        _FbxNode("Mode", [_prop_str("TotalOne")]),
                    ],
                )
                objects_children.append(cluster_node)
                connect_oo(cluster_id, skin_id)
                if bone_node_idx in node_fbx_ids:
                    bone_fbx_id = node_fbx_ids[bone_node_idx]
                    connect_oo(bone_fbx_id, cluster_id)
                    bindpose_nodes.setdefault(bone_fbx_id, final_world_rh.get(bone_node_idx, link_mat))

    if bindpose_nodes:
        for n in model.nodes:
            nid = node_fbx_ids[n.index]
            if nid not in bindpose_nodes:
                bindpose_nodes[nid] = final_world_rh.get(n.index, np.eye(4, dtype=np.float64))
        pose_id = alloc_id()
        pose_children: list[_FbxNode] = [
            _FbxNode("Type", [_prop_str("BindPose")]),
            _FbxNode("Version", [_prop_i32(100)]),
            _FbxNode("NbPoseNodes", [_prop_i32(len(bindpose_nodes))]),
        ]
        for p_node_id, p_mat in bindpose_nodes.items():
            pose_children.append(
                _FbxNode(
                    "PoseNode",
                    children=[
                        _FbxNode("Node", [_prop_i64(p_node_id)]),
                        _FbxNode("Matrix", [_prop_array(b"d", _mat4_to_fbx_col_major(p_mat), compress=False)]),
                    ],
                )
            )
        objects_children.append(
            _FbxNode("Pose", [_prop_i64(pose_id), _prop_str("BindPose\x00\x01Pose"), _prop_str("BindPose")], pose_children)
        )

    # 4. Animations (`AnimationStack` -> `AnimationLayer` -> `AnimationCurveNode` -> `AnimationCurve`)
    crc_to_node_idx = {n.path_crc32: n.index for n in model.nodes}
    exported_anims = 0
    anim_takes: list[tuple[str, int]] = []
    max_stop_ticks = 0
    keyattr_flags = np.array([(1 << 2) | (1 << 8) | (1 << 13) | (1 << 14)], dtype=np.int32)
    keyattr_data = np.array([0.0, 0.0, 0.0, 0.0], dtype=np.float32)

    for clip in animations or []:
        stack_id = alloc_id()
        layer_id = alloc_id()
        stop_ticks = int(round(clip.duration * FBX_TICKS_PER_SECOND))
        max_stop_ticks = max(max_stop_ticks, stop_ticks)
        stack_node = _FbxNode(
            "AnimationStack",
            [_prop_i64(stack_id), _prop_str(f"{clip.name}\x00\x01AnimStack"), _prop_str("")],
            [
                _FbxNode(
                    "Properties70",
                    children=[
                        _prop70_entry("LocalStart", "KTime", "Time", "", _prop_i64(0)),
                        _prop70_entry("LocalStop", "KTime", "Time", "", _prop_i64(stop_ticks)),
                        _prop70_entry("ReferenceStart", "KTime", "Time", "", _prop_i64(0)),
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
        anim_takes.append((clip.name, stop_ticks))

        for tr in clip.tracks:
            target_idx = crc_to_node_idx.get(tr.path_crc32)
            if target_idx is None or target_idx not in node_fbx_ids or len(tr.times) == 0:
                continue
            target_fbx = node_fbx_ids[target_idx]
            if tr.attribute == 1:
                vals3 = tr.values[:, :3].astype(np.float64).copy()
                vals3[:, 0] = -vals3[:, 0]
                prop_label, tag = "Lcl Translation", "T"
            elif tr.attribute == 3:
                vals3 = tr.values[:, :3].astype(np.float64)
                prop_label, tag = "Lcl Scaling", "S"
            elif tr.attribute == 4:
                vals3 = tr.values[:, :3].astype(np.float64).copy()
                vals3[:, 1] = -vals3[:, 1]
                vals3[:, 2] = -vals3[:, 2]
                vals3 = _unwrap_euler_series(vals3)
                prop_label, tag = "Lcl Rotation", "R"
            elif tr.attribute == 2:
                eulers = np.array(
                    [_quat_to_euler_deg_xyz(_reflect_quat_x(tuple(q))) for q in tr.values],
                    dtype=np.float64,
                )
                vals3 = _unwrap_euler_series(eulers)
                prop_label, tag = "Lcl Rotation", "R"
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
            key_ref_cnt = np.array([len(key_times)], dtype=np.int32)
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
                        _FbxNode("KeyAttrFlags", [_prop_array(b"i", keyattr_flags, compress=False)]),
                        _FbxNode("KeyAttrDataFloat", [_prop_array(b"f", keyattr_data, compress=False)]),
                        _FbxNode("KeyAttrRefCount", [_prop_array(b"i", key_ref_cnt, compress=False)]),
                    ],
                )
                objects_children.append(curve_node)
                connect_op(curve_id, cnode_id, axis_ch)

    active_anim_name = anim_takes[0][0] if anim_takes else ""
    time_span_stop = max_stop_ticks if max_stop_ticks > 0 else FBX_TICKS_PER_SECOND

    scene_info = _FbxNode(
        "SceneInfo",
        [_prop_str("GlobalInfo\x00\x01SceneInfo"), _prop_str("UserData")],
        [
            _FbxNode("Type", [_prop_str("UserData")]),
            _FbxNode("Version", [_prop_i32(100)]),
            _FbxNode(
                "MetaData",
                children=[
                    _FbxNode("Version", [_prop_i32(100)]),
                    _FbxNode("Title", [_prop_str(model.name)]),
                    _FbxNode("Subject", [_prop_str("")]),
                    _FbxNode("Author", [_prop_str("")]),
                    _FbxNode("Keywords", [_prop_str("")]),
                    _FbxNode("Revision", [_prop_str("")]),
                    _FbxNode("Comment", [_prop_str("")]),
                ],
            ),
            _FbxNode(
                "Properties70",
                children=[
                    _prop70_entry("DocumentUrl", "KString", "Url", "", _prop_str(f"/{out_path.name}")),
                    _prop70_entry("SrcDocumentUrl", "KString", "Url", "", _prop_str(f"/{out_path.name}")),
                    _prop70_entry("Original", "Compound", "", ""),
                    _prop70_entry("Original|ApplicationVendor", "KString", "", "", _prop_str("ProSek")),
                    _prop70_entry("Original|ApplicationName", "KString", "", "", _prop_str("ProSekExporter")),
                    _prop70_entry("Original|ApplicationVersion", "KString", "", "", _prop_str("2.0")),
                    _prop70_entry("LastSaved", "Compound", "", ""),
                    _prop70_entry("LastSaved|ApplicationVendor", "KString", "", "", _prop_str("ProSek")),
                    _prop70_entry("LastSaved|ApplicationName", "KString", "", "", _prop_str("ProSekExporter")),
                    _prop70_entry("LastSaved|ApplicationVersion", "KString", "", "", _prop_str("2.0")),
                ],
            ),
        ],
    )

    takes_children: list[_FbxNode] = [_FbxNode("Current", [_prop_str(active_anim_name)])]
    for t_name, t_stop in anim_takes:
        takes_children.append(
            _FbxNode(
                "Take",
                [_prop_str(t_name)],
                [
                    _FbxNode("FileName", [_prop_str(f"{t_name}.tak")]),
                    _FbxNode("LocalTime", [_prop_i64(0), _prop_i64(t_stop)]),
                    _FbxNode("ReferenceTime", [_prop_i64(0), _prop_i64(t_stop)]),
                ],
            )
        )

    top_nodes = [
        _FbxNode(
            "FBXHeaderExtension",
            children=[
                _FbxNode("FBXHeaderVersion", [_prop_i32(1003)]),
                _FbxNode("FBXVersion", [_prop_i32(FBX_VERSION)]),
                _FbxNode("EncryptionType", [_prop_i32(0)]),
                _FbxNode(
                    "CreationTimeStamp",
                    children=[
                        _FbxNode("Version", [_prop_i32(1000)]),
                        _FbxNode("Year", [_prop_i32(1970)]),
                        _FbxNode("Month", [_prop_i32(1)]),
                        _FbxNode("Day", [_prop_i32(1)]),
                        _FbxNode("Hour", [_prop_i32(10)]),
                        _FbxNode("Minute", [_prop_i32(0)]),
                        _FbxNode("Second", [_prop_i32(0)]),
                        _FbxNode("Millisecond", [_prop_i32(0)]),
                    ],
                ),
                _FbxNode("Creator", [_prop_str("ProSekExporter/2.0")]),
                scene_info,
            ],
        ),
        _FbxNode("FileId", [_prop_raw(FBX_FILE_ID)]),
        _FbxNode("CreationTime", [_prop_str(FBX_CREATION_TIME)]),
        _FbxNode("Creator", [_prop_str("ProSekExporter/2.0")]),
        _FbxNode(
            "GlobalSettings",
            children=[
                _FbxNode("Version", [_prop_i32(1000)]),
                _FbxNode(
                    "Properties70",
                    children=[
                        _prop70_entry("UpAxis", "int", "Integer", "", _prop_i32(1)),
                        _prop70_entry("UpAxisSign", "int", "Integer", "", _prop_i32(1)),
                        _prop70_entry("FrontAxis", "int", "Integer", "", _prop_i32(2)),
                        _prop70_entry("FrontAxisSign", "int", "Integer", "", _prop_i32(1)),
                        _prop70_entry("CoordAxis", "int", "Integer", "", _prop_i32(0)),
                        _prop70_entry("CoordAxisSign", "int", "Integer", "", _prop_i32(1)),
                        _prop70_entry("OriginalUpAxis", "int", "Integer", "", _prop_i32(1)),
                        _prop70_entry("OriginalUpAxisSign", "int", "Integer", "", _prop_i32(1)),
                        _prop70_entry("UnitScaleFactor", "double", "Number", "", _prop_f64(100.0)),
                        _prop70_entry("OriginalUnitScaleFactor", "double", "Number", "", _prop_f64(100.0)),
                        _prop70_entry("AmbientColor", "ColorRGB", "Color", "", _prop_f64(0.0), _prop_f64(0.0), _prop_f64(0.0)),
                        _prop70_entry("DefaultCamera", "KString", "", "", _prop_str("Producer Perspective")),
                        _prop70_entry("TimeMode", "enum", "", "", _prop_i32(6)),
                        _prop70_entry("TimeSpanStart", "KTime", "Time", "", _prop_i64(0)),
                        _prop70_entry("TimeSpanStop", "KTime", "Time", "", _prop_i64(time_span_stop)),
                        _prop70_entry("CustomFrameRate", "double", "Number", "", _prop_f64(30.0)),
                    ],
                ),
            ],
        ),
        _FbxNode(
            "Documents",
            children=[
                _FbxNode("Count", [_prop_i32(1)]),
                _FbxNode(
                    "Document",
                    [_prop_i64(1000000000), _prop_str(model.name), _prop_str("Scene")],
                    [
                        _FbxNode(
                            "Properties70",
                            children=[
                                _prop70_entry("SourceObject", "object", "", ""),
                                _prop70_entry("ActiveAnimStackName", "KString", "", "", _prop_str(active_anim_name)),
                            ],
                        ),
                        _FbxNode("RootNode", [_prop_i64(0)]),
                    ],
                ),
            ],
        ),
        _FbxNode("References"),
        _build_definitions_node(objects_children),
        _FbxNode("Objects", children=objects_children),
        _FbxNode("Connections", children=connections),
        _FbxNode("Takes", children=takes_children),
    ]

    out = bytearray(FBX_MAGIC)
    out.extend(struct.pack("<I", FBX_VERSION))
    for tn in top_nodes:
        out.extend(tn.serialize(len(out)))
    out.extend(NULL_RECORD_7400)
    out.extend(_build_fbx_footer(len(out), FBX_VERSION))

    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_bytes(bytes(out))

    return {
        "path": str(out_path),
        "bytes": len(out),
        "vertex_count": model.total_vertices,
        "triangle_count": model.total_triangles,
        "bone_count": len(model.nodes),
        "texture_count": len(model.textures),
        "blendshape_count": total_blendshapes,
        "animation_count": exported_anims,
        "shadow_off": shadow_off,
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
        end_off, num_props, prop_bytes_len, name_len = struct.unpack_from("<IIIB", buf, pos)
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
    top_names = {n[0] for n in top}
    objects_node = next((n for n in top if n[0] == "Objects"), None)
    if objects_node is None:
        raise AssetParseError("FBX.Objects", file=fbx_path, offset=27, expected="Objects section", actual=[n[0] for n in top])

    total_verts = 0
    total_tris = 0
    limb_count = 0
    cluster_count = 0
    blendshape_names: list[str] = []
    shape_geom_count = 0
    max_uv_layers = 0
    texture_count = 0
    texture_with_filename_count = 0
    geom_with_layer_count = 0
    geom_count = 0
    pose_count = 0
    animations: list[dict[str, Any]] = []
    max_curve_time_sec = 0.0

    for name, props, children in objects_node[2]:
        if name == "Geometry" and len(props) >= 3 and props[2] == "Mesh":
            geom_count += 1
            has_layer = False
            uv_layers = 0
            for cname, cprops, _ in children:
                if cname == "Vertices" and cprops:
                    total_verts += int(len(cprops[0]) // 3)
                elif cname == "PolygonVertexIndex" and cprops:
                    total_tris += int(np.sum(cprops[0] < 0))
                elif cname == "LayerElementUV":
                    uv_layers += 1
                elif cname == "Layer":
                    has_layer = True
            max_uv_layers = max(max_uv_layers, uv_layers)
            if has_layer:
                geom_with_layer_count += 1
        elif name == "Geometry" and len(props) >= 3 and props[2] == "Shape":
            shape_geom_count += 1
        elif name == "Model" and len(props) >= 3 and props[2] in ("LimbNode", "Null"):
            limb_count += 1
        elif name == "Deformer" and len(props) >= 3 and props[2] == "Cluster":
            cluster_count += 1
        elif name == "Deformer" and len(props) >= 3 and props[2] == "BlendShapeChannel":
            bs_name = str(props[1]).split("\x00", 1)[0] if len(props) >= 2 else ""
            blendshape_names.append(bs_name)
        elif name == "Video":
            texture_count += 1
        elif name == "Texture":
            if any(cname == "FileName" and cprops and cprops[0] for cname, cprops, _ in children):
                texture_with_filename_count += 1
        elif name == "Pose" and len(props) >= 3 and props[2] == "BindPose":
            pose_count += 1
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

    lightmap_link_count = 0
    conn_node = next((n for n in top if n[0] == "Connections"), None)
    if conn_node is not None:
        for cname, cprops, _ in conn_node[2]:
            if cname == "C" and len(cprops) >= 4 and cprops[0] == "OP":
                rel = str(cprops[3])
                if rel in ("SekaiShadowTex", "SekaiValueTex", "SekaiFaceShadowTex", "SekaiEyelashMaskTex"):
                    lightmap_link_count += 1

    if animations and max_curve_time_sec > 0.0:
        for a in animations:
            if a["duration"] == 0.0:
                a["duration"] = round(max_curve_time_sec, 4)

    return {
        "vertex_count": total_verts,
        "triangle_count": total_tris,
        "bone_count": limb_count,
        "cluster_count": cluster_count,
        "blendshape_count": len(blendshape_names),
        "blendshape_names": blendshape_names,
        "shape_geom_count": shape_geom_count,
        "max_uv_layers": max_uv_layers,
        "lightmap_link_count": lightmap_link_count,
        "texture_count": texture_count,
        "texture_with_filename_count": texture_with_filename_count,
        "geom_count": geom_count,
        "geom_with_layer_count": geom_with_layer_count,
        "pose_count": pose_count,
        "has_global_settings": "GlobalSettings" in top_names,
        "has_definitions": "Definitions" in top_names,
        "has_documents": "Documents" in top_names,
        "has_footer": raw.endswith(FBX_FOOTER_MAGIC),
        "animations": animations,
    }
