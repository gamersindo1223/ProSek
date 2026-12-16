"""Platform-independent Unity asset parsers (Models, Skeletons, Textures, Animations)."""

from __future__ import annotations

import io
import math
import struct
import zlib
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np

from src.core.config import GameConfig, load_game_config
from src.core.errors import AssetParseError
from src.game.pjsekai import BundleContainerCodec, resolve_store_file

# Unity VertexAttributeFormat -> (numpy dtype, byte width, normalize_mode)
VERTEX_FORMAT_SPEC: dict[int, tuple[str, int, str]] = {
    0: ("<f4", 4, "none"),     # Float32
    1: ("<f2", 2, "float32"),  # Float16
    2: ("u1", 1, "unorm8"),    # UNorm8
    3: ("i1", 1, "snorm8"),    # SNorm8
    4: ("<u2", 2, "unorm16"),  # UNorm16
    5: ("<i2", 2, "snorm16"),  # SNorm16
    6: ("u1", 1, "int"),       # UInt8
    7: ("i1", 1, "int"),       # SInt8
    8: ("<u2", 2, "int"),      # UInt16
    9: ("<i2", 2, "int"),      # SInt16
    10: ("<u4", 4, "int"),     # UInt32
    11: ("<i4", 4, "int"),     # SInt32
}

TEXTURE_FORMAT_NAMES: dict[int, str] = {
    1: "Alpha8",
    3: "RGB24",
    4: "RGBA32",
    5: "ARGB32",
    7: "RGB565",
    10: "DXT1",
    12: "DXT5",
    13: "RGBA4444",
    14: "BGRA32",
    25: "BC7",
    34: "ETC_RGB4",
    45: "ETC2_RGB",
    46: "ETC2_RGBA1",
    47: "ETC2_RGBA8",
    48: "ASTC_4x4",
    49: "ASTC_5x5",
    50: "ASTC_6x6",
    51: "ASTC_8x8",
    52: "ASTC_10x10",
    53: "ASTC_12x12",
    54: "ASTC_HDR_4x4",
}


def crc32_path(path: str) -> int:
    return zlib.crc32(path.encode("utf-8")) & 0xFFFFFFFF


def _trs_matrix(pos: tuple[float, float, float], rot: tuple[float, float, float, float], scale: tuple[float, float, float]) -> np.ndarray:
    x, y, z, w = rot
    xx, yy, zz = x * x, y * y, z * z
    xy, xz, yz = x * y, x * z, y * z
    wx, wy, wz = w * x, w * y, w * z
    sx, sy, sz = scale
    m = np.eye(4, dtype=np.float64)
    m[0, 0] = (1.0 - 2.0 * (yy + zz)) * sx
    m[0, 1] = (2.0 * (xy - wz)) * sy
    m[0, 2] = (2.0 * (xz + wy)) * sz
    m[0, 3] = pos[0]
    m[1, 0] = (2.0 * (xy + wz)) * sx
    m[1, 1] = (1.0 - 2.0 * (xx + zz)) * sy
    m[1, 2] = (2.0 * (yz - wx)) * sz
    m[1, 3] = pos[1]
    m[2, 0] = (2.0 * (xz - wy)) * sx
    m[2, 1] = (2.0 * (yz + wx)) * sy
    m[2, 2] = (1.0 - 2.0 * (xx + yy)) * sz
    m[2, 3] = pos[2]
    return m


def _bindpose_to_matrix(bp: dict[str, float]) -> np.ndarray:
    m = np.zeros((4, 4), dtype=np.float64)
    for r in range(4):
        for c in range(4):
            m[r, c] = float(bp.get(f"e{r}{c}", 1.0 if r == c else 0.0))
    return m


@dataclass
class TransformNode:
    index: int
    name: str
    parent_index: int  # -1 for root
    path: str
    path_crc32: int
    local_position: tuple[float, float, float]
    local_rotation: tuple[float, float, float, float]  # (x, y, z, w)
    local_scale: tuple[float, float, float]
    world_matrix: np.ndarray  # 4x4 float64


class ParsedTexture:
    name: str
    width: int
    height: int
    format_id: int
    format_name: str
    mip_count: int
    rgba_bytes: bytes
    _png_bytes: bytes | None = None

    def __init__(
        self,
        name: str,
        width: int,
        height: int,
        format_id: int,
        format_name: str,
        mip_count: int,
        rgba_bytes: bytes,
        png_bytes: bytes | None = None,
    ) -> None:
        self.name = name
        self.width = width
        self.height = height
        self.format_id = format_id
        self.format_name = format_name
        self.mip_count = mip_count
        self.rgba_bytes = rgba_bytes
        self._png_bytes = png_bytes

    @property
    def png_bytes(self) -> bytes:
        if self._png_bytes is None:
            from PIL import Image

            buf = io.BytesIO()
            Image.frombytes("RGBA", (self.width, self.height), self.rgba_bytes).save(
                buf, format="PNG", compress_level=1
            )
            self._png_bytes = buf.getvalue()
        return self._png_bytes


@dataclass
class ParsedMaterial:
    name: str
    shader_name: str
    base_color: tuple[float, float, float, float]
    albedo_texture: str | None
    alpha_mode: str  # OPAQUE, MASK, BLEND
    alpha_cutoff: float
    is_additive: bool
    shadow_texture: str | None = None
    value_texture: str | None = None
    face_shadow_texture: str | None = None
    eyelash_mask_texture: str | None = None
    use_face_sdf: bool = False
    is_eye: bool = False
    is_eye_highlight: bool = False
    default_skin_color: tuple[float, float, float] = (0.992, 0.961, 0.922)
    shadow1_skin_color: tuple[float, float, float] = (0.953, 0.808, 0.776)
    shadow2_skin_color: tuple[float, float, float] = (0.894, 0.678, 0.659)


@dataclass
class ParsedBlendShape:
    name: str
    full_weight: float
    indices: np.ndarray          # (K,) int32 sparse vertex indices
    delta_positions: np.ndarray  # (K, 3) float32 Unity LH local deltas
    delta_normals: np.ndarray    # (K, 3) float32 Unity LH normal deltas


@dataclass
class SubMeshPart:
    indices: np.ndarray          # (I,) uint32
    material_name: str | None = None


@dataclass
class ParsedSubMesh:
    name: str
    positions: np.ndarray      # (V, 3) float32
    normals: np.ndarray        # (V, 3) float32
    uv0: np.ndarray            # (V, 2) float32
    indices: np.ndarray        # (I,) uint32 (triangles, len % 3 == 0)
    joints: np.ndarray | None  # (V, 4) uint16 indices into skeleton_nodes
    weights: np.ndarray | None # (V, 4) float32 normalized weights
    bindposes: np.ndarray | None  # (B, 4, 4) float32 inverse bind matrices
    bone_node_indices: list[int] = field(default_factory=list)
    material_name: str | None = None
    node_index: int | None = None
    uv1: np.ndarray | None = None  # (V, 2) float32 (Face SDF UV channel)
    blendshapes: list[ParsedBlendShape] = field(default_factory=list)
    submeshes: list[SubMeshPart] = field(default_factory=list)


@dataclass
class ParsedModel:
    name: str
    nodes: list[TransformNode]
    meshes: list[ParsedSubMesh]
    materials: dict[str, ParsedMaterial]
    textures: dict[str, ParsedTexture]
    worst_bind_delta_m: float = 0.0

    @property
    def total_vertices(self) -> int:
        return sum(int(m.positions.shape[0]) for m in self.meshes)

    @property
    def total_triangles(self) -> int:
        return sum(int(m.indices.shape[0] // 3) for m in self.meshes)


@dataclass
class TransformTrack:
    path_crc32: int
    attribute: int  # 1=pos(3), 2=rot_quat(4), 3=scale(3), 4=euler(3)
    times: np.ndarray   # (K,) float32
    values: np.ndarray  # (K, D) float32


@dataclass
class ParsedAnimation:
    name: str
    duration: float
    sample_rate: float
    is_looping: bool
    binding_count: int
    tracks: list[TransformTrack]


class UnityAssetParser:
    """Loads decrypted UnityFS bundles and extracts Models, Textures, and Animations."""

    def __init__(self, cfg: GameConfig | None = None) -> None:
        self.cfg = cfg or load_game_config()
        self.codec = BundleContainerCodec(self.cfg)

    def _load_env(self, raw_or_path: bytes | Path, *, source: str | Path = "<bundle>"):
        import UnityPy

        UnityPy.config.FALLBACK_UNITY_VERSION = str(self.cfg.raw["game"]["unity_version"])
        if isinstance(raw_or_path, Path):
            source = raw_or_path
            buf = io.BytesIO()
            self.codec.stream_decrypt_file(raw_or_path, buf)
            payload = buf.getvalue()
        else:
            payload = self.codec.decrypt_bytes(raw_or_path, source=source)
        self.codec.parse_unityfs_header(payload, source=source)
        return UnityPy.load(io.BytesIO(payload))

    def parse_textures(self, bundle_or_path: str | Path) -> list[ParsedTexture]:
        path = bundle_or_path if isinstance(bundle_or_path, Path) else resolve_store_file(bundle_or_path, self.cfg)
        env = self._load_env(path, source=path)
        return list(self._extract_textures_from_env(env, source=path).values())

    def _extract_textures_with_pids(self, env: Any, *, source: str | Path) -> tuple[dict[str, ParsedTexture], dict[int, str]]:
        out: dict[str, ParsedTexture] = {}
        pid_map: dict[int, str] = {}
        for obj in env.objects:
            if obj.type.name != "Texture2D":
                continue
            tex = obj.read()
            w = int(tex.m_Width)
            h = int(tex.m_Height)
            if w <= 0 or h <= 0:
                raise AssetParseError("Texture2D.dimensions", file=source, expected=">0x0", actual=(w, h))
            fmt_id = int(tex.m_TextureFormat)
            mips = int(getattr(tex, "m_MipCount", 1) or 1)
            img = tex.image.convert("RGBA")
            rgba = img.tobytes()
            if len(rgba) != w * h * 4:
                raise AssetParseError("Texture2D.rgba_len", file=source, expected=w * h * 4, actual=len(rgba))
            name = str(tex.m_Name or f"tex_{obj.path_id}")
            pid_map[obj.path_id] = name
            out[name] = ParsedTexture(
                name=name,
                width=w,
                height=h,
                format_id=fmt_id,
                format_name=TEXTURE_FORMAT_NAMES.get(fmt_id, f"Format_{fmt_id}"),
                mip_count=mips,
                rgba_bytes=rgba,
                png_bytes=None,
            )
        return out, pid_map

    def _extract_textures_from_env(self, env: Any, *, source: str | Path) -> dict[str, ParsedTexture]:
        textures, _ = self._extract_textures_with_pids(env, source=source)
        return textures

    @staticmethod
    def _unpack_mesh_vertex_data(mesh_tt: dict[str, Any], env: Any, *, source: str | Path) -> dict[int, np.ndarray]:
        vd = mesh_tt["m_VertexData"]
        vcount = int(vd["m_VertexCount"])
        if vcount <= 0:
            raise AssetParseError("Mesh.vertex_count", file=source, expected=">0", actual=vcount)
        channels = vd["m_Channels"]
        raw_data = vd.get("m_DataSize") or b""
        if isinstance(raw_data, list):
            raw_data = bytes(raw_data)
        if not raw_data:
            sdata = mesh_tt.get("m_StreamData") or {}
            spath = str(sdata.get("path", "")).rsplit("/", 1)[-1]
            off = int(sdata.get("offset", 0))
            sz = int(sdata.get("size", 0))
            if spath and sz > 0:
                for fname, fobj in env.file.files.items():
                    if fname.endswith(spath):
                        if hasattr(fobj, "view"):
                            raw_data = bytes(fobj.view[off : off + sz])
                        elif hasattr(fobj, "read_bytes") and hasattr(fobj, "Position"):
                            fobj.Position = off
                            raw_data = bytes(fobj.read_bytes(sz))
                        elif hasattr(fobj, "stream"):
                            fobj.stream.seek(off)
                            raw_data = fobj.stream.read(sz)
                        break
        if not raw_data:
            raise AssetParseError("Mesh.vertex_buffer", file=source, expected="non-empty vertex data", actual=0)

        # Compute stream strides and offsets (Unity 16-byte aligns streams)
        stream_strides: dict[int, int] = {}
        for ch in channels:
            dim = int(ch["dimension"]) & 0xF
            if dim == 0:
                continue
            s_idx = int(ch["stream"])
            _, width, _ = VERTEX_FORMAT_SPEC[int(ch["format"])]
            end_byte = int(ch["offset"]) + dim * width
            stream_strides[s_idx] = max(stream_strides.get(s_idx, 0), end_byte)

        stream_offsets: dict[int, int] = {}
        cursor = 0
        for s_idx in sorted(stream_strides):
            stream_offsets[s_idx] = cursor
            byte_len = vcount * stream_strides[s_idx]
            cursor += (byte_len + 15) & ~15

        arrays: dict[int, np.ndarray] = {}
        mv = memoryview(raw_data)
        for ch_idx, ch in enumerate(channels):
            dim = int(ch["dimension"]) & 0xF
            if dim == 0:
                continue
            s_idx = int(ch["stream"])
            stride = stream_strides[s_idx]
            s_base = stream_offsets[s_idx]
            c_off = int(ch["offset"])
            dtype_str, width, norm_mode = VERTEX_FORMAT_SPEC[int(ch["format"])]
            s_end = s_base + vcount * stride
            if s_end > len(mv):
                raise AssetParseError("Mesh.stream_bounds", file=source, offset=s_base, expected=f"<={len(mv)}", actual=s_end)
            stream_view = np.frombuffer(mv[s_base:s_end], dtype=np.uint8).reshape(vcount, stride)
            comp_bytes = np.ascontiguousarray(stream_view[:, c_off : c_off + dim * width])
            arr = comp_bytes.view(np.dtype(dtype_str)).reshape(vcount, dim)
            if norm_mode == "float32":
                arr = arr.astype(np.float32)
            elif norm_mode == "unorm8":
                arr = arr.astype(np.float32) / 255.0
            elif norm_mode == "snorm8":
                arr = np.maximum(arr.astype(np.float32) / 127.0, -1.0)
            elif norm_mode == "unorm16":
                arr = arr.astype(np.float32) / 65535.0
            elif norm_mode == "snorm16":
                arr = np.maximum(arr.astype(np.float32) / 32767.0, -1.0)
            arrays[ch_idx] = arr
        return arrays

    def _extract_scene_from_env(self, env: Any, *, source: str | Path, is_character: bool = False) -> ParsedModel:
        by_pid = {obj.path_id: obj for obj in env.objects}
        textures, tex_by_pid = self._extract_textures_with_pids(env, source=source)

        # Parse Materials using config shader rules
        sh_cfg = self.cfg.raw["shaders"]
        materials: dict[str, ParsedMaterial] = {}
        mat_by_pid: dict[int, str] = {}
        for obj in env.objects:
            if obj.type.name != "Material":
                continue
            tt = obj.read_typetree()
            mname = str(tt.get("m_Name") or f"mat_{obj.path_id}")
            mat_by_pid[obj.path_id] = mname
            props = tt.get("m_SavedProperties") or {}
            tex_envs = dict(props.get("m_TexEnvs") or [])
            floats = dict(props.get("m_Floats") or [])
            colors = dict(props.get("m_Colors") or [])

            def _find_tex(prop_names: list[str] | tuple[str, ...]) -> str | None:
                for tprop in prop_names:
                    tinfo = tex_envs.get(tprop)
                    if tinfo and tinfo.get("m_Texture", {}).get("m_PathID"):
                        tname = tex_by_pid.get(int(tinfo["m_Texture"]["m_PathID"]))
                        if tname:
                            return tname
                return None

            albedo_name = _find_tex(sh_cfg["albedo_properties"])
            shadow_name = _find_tex(sh_cfg.get("shadow_properties", ["_ShadowTex", "_1st_ShadeMap"]))
            value_name = _find_tex(sh_cfg.get("value_properties", ["_ValueTex", "_MaskTex"]))
            face_sdf_name = _find_tex(["_FaceShadowTex"])
            eyelash_mask_name = _find_tex(["_EyelashMaskTex"])

            def _color3(key: str, default: tuple[float, float, float]) -> tuple[float, float, float]:
                cd = colors.get(key)
                if cd:
                    return (float(cd.get("r", default[0])), float(cd.get("g", default[1])), float(cd.get("b", default[2])))
                return default

            cdict = colors.get("_Color") or {"r": 1.0, "g": 1.0, "b": 1.0, "a": 1.0}
            bcol = (float(cdict["r"]), float(cdict["g"]), float(cdict["b"]), float(cdict["a"]))
            src_blend = float(floats.get("_SrcBlend", 1.0))
            dst_blend = float(floats.get("_DstBlend", 0.0))
            zwrite = float(floats.get("_ZWrite", 1.0))
            is_add = any(tok.lower() in mname.lower() for tok in sh_cfg["additive_tokens"]) or (
                not is_character and zwrite < 0.5 and 0.5 < src_blend < 1.5 and dst_blend == 1.0
            )
            is_trans = (not is_add) and (
                any(tok.lower() in mname.lower() for tok in sh_cfg.get("transparent_tokens", []))
                or (not is_character and zwrite < 0.5 and 4.5 < src_blend < 5.5 and 9.5 < dst_blend < 10.5)
                or (not is_character and zwrite < 0.5 and 0.5 < src_blend < 1.5 and 9.5 < dst_blend < 10.5 and bcol[3] < 0.99)
            )
            if not is_add and not is_trans and not is_character and zwrite < 0.5 and 0.5 < src_blend < 1.5 and 9.5 < dst_blend < 10.5:
                is_add = True
            is_eye_hl = is_character and "_ehl_" in mname.lower()
            is_eye = is_character and (not is_eye_hl) and "_eye_" in mname.lower()
            if is_eye_hl and albedo_name and albedo_name in textures:
                ptex = textures[albedo_name]
                rgba = np.frombuffer(ptex.rgba_bytes, dtype=np.uint8).reshape(-1, 4).copy()
                rgba[:, 3] = rgba[:, 0]
                ptex.rgba_bytes = rgba.tobytes()
                ptex._png_bytes = None
            is_cutout = is_character and (is_eye_hl or any(tok.lower() in mname.lower() for tok in sh_cfg["face_overlay_tokens"]))
            alpha_mode = "MASK" if is_eye_hl else ("BLEND" if (is_add or is_trans) else ("MASK" if is_cutout else "OPAQUE"))
            alpha_cutoff = (
                float(floats.get("_Threshold", 0.5))
                if is_eye_hl
                else float(floats.get("_Cutoff", 0.5 if is_cutout else 0.01))
            )
            sub_shader = (
                sh_cfg["substitutes"]["additive"]
                if is_add
                else (sh_cfg["substitutes"].get("transparent", sh_cfg["substitutes"]["opaque"]) if is_trans else sh_cfg["substitutes"]["opaque"])
            )
            materials[mname] = ParsedMaterial(
                name=mname,
                shader_name=sub_shader,
                base_color=bcol,
                albedo_texture=albedo_name,
                alpha_mode=alpha_mode,
                alpha_cutoff=alpha_cutoff,
                is_additive=is_add,
                shadow_texture=shadow_name,
                value_texture=value_name,
                face_shadow_texture=face_sdf_name,
                eyelash_mask_texture=eyelash_mask_name,
                use_face_sdf=bool(face_sdf_name),
                is_eye=is_eye,
                is_eye_highlight=is_eye_hl,
                default_skin_color=_color3("_DefaultSkinColor", (0.992, 0.961, 0.922)),
                shadow1_skin_color=_color3("_Shadow1SkinColor", (0.953, 0.808, 0.776)),
                shadow2_skin_color=_color3("_Shadow2SkinColor", (0.894, 0.678, 0.659)),
            )

        # Parse Transform / GameObject hierarchy
        go_names: dict[int, str] = {}
        for obj in env.objects:
            if obj.type.name == "GameObject":
                tt = obj.read_typetree()
                go_names[obj.path_id] = str(tt.get("m_Name") or "")

        tr_trees: dict[int, dict[str, Any]] = {}
        for obj in env.objects:
            if obj.type.name == "Transform":
                tr_trees[obj.path_id] = obj.read_typetree()

        roots = sorted(pid for pid, tt in tr_trees.items() if int((tt.get("m_Father") or {}).get("m_PathID", 0)) == 0)
        if is_character and len(roots) > 1:
            preferred = [
                pid for pid in roots
                if not go_names.get(int((tr_trees[pid].get("m_GameObject") or {}).get("m_PathID", 0)), "").lower().startswith(("mdl_", "sit_"))
            ]
            if preferred:
                roots = preferred
        nodes: list[TransformNode] = []
        tr_pid_to_idx: dict[int, int] = {}
        go_pid_to_tr_idx: dict[int, int] = {}

        def visit_tr(pid: int, parent_idx: int, parent_path: str, parent_world: np.ndarray) -> None:
            tt = tr_trees[pid]
            go_pid = int((tt.get("m_GameObject") or {}).get("m_PathID", 0))
            name = go_names.get(go_pid, f"node_{pid}")
            rel_path = name if parent_idx < 0 else (f"{parent_path}/{name}" if parent_path else name)
            # Root GameObject path for generic bindings is "" while children start with child name
            anim_path = "" if parent_idx < 0 else (name if parent_path == "" else f"{parent_path}/{name}")
            lp = tt["m_LocalPosition"]
            lr = tt["m_LocalRotation"]
            ls = tt["m_LocalScale"]
            pos = (float(lp["x"]), float(lp["y"]), float(lp["z"]))
            rot = (float(lr["x"]), float(lr["y"]), float(lr["z"]), float(lr["w"]))
            scl = (float(ls["x"]), float(ls["y"]), float(ls["z"]))
            local_m = _trs_matrix(pos, rot, scl)
            world_m = parent_world @ local_m
            idx = len(nodes)
            tr_pid_to_idx[pid] = idx
            if go_pid != 0:
                go_pid_to_tr_idx[go_pid] = idx
            nodes.append(
                TransformNode(
                    index=idx,
                    name=name,
                    parent_index=parent_idx,
                    path=anim_path,
                    path_crc32=crc32_path(anim_path),
                    local_position=pos,
                    local_rotation=rot,
                    local_scale=scl,
                    world_matrix=world_m,
                )
            )
            for ch in tt.get("m_Children") or []:
                ch_pid = int(ch.get("m_PathID", 0))
                if ch_pid in tr_trees:
                    visit_tr(ch_pid, idx, anim_path, world_m)

        for r_pid in roots:
            visit_tr(r_pid, -1, "", np.eye(4, dtype=np.float64))

        # Parse SkinnedMeshRenderers & MeshRenderers
        parsed_meshes: list[ParsedSubMesh] = []
        for obj in env.objects:
            if obj.type.name not in ("SkinnedMeshRenderer", "MeshRenderer"):
                continue
            rtt = obj.read_typetree()
            go_pid = int((rtt.get("m_GameObject") or {}).get("m_PathID", 0))
            if is_character and go_pid not in go_pid_to_tr_idx:
                continue
            rname = go_names.get(go_pid, f"renderer_{obj.path_id}")
            if "lookat_axis" in rname.lower():
                continue

            mesh_pid = int((rtt.get("m_Mesh") or {}).get("m_PathID", 0))
            if obj.type.name == "MeshRenderer" and mesh_pid == 0:
                # Locate sibling MeshFilter on same GameObject
                for mf_obj in env.objects:
                    if mf_obj.type.name == "MeshFilter":
                        mftt = mf_obj.read_typetree()
                        if int((mftt.get("m_GameObject") or {}).get("m_PathID", 0)) == go_pid:
                            mesh_pid = int((mftt.get("m_Mesh") or {}).get("m_PathID", 0))
                            break
            if mesh_pid == 0 or mesh_pid not in by_pid:
                continue

            mtt = by_pid[mesh_pid].read_typetree()
            if int(mtt["m_VertexData"]["m_VertexCount"]) == 0:
                continue
            ch_arrays = self._unpack_mesh_vertex_data(mtt, env, source=source)
            positions = ch_arrays[0].astype(np.float32)
            vcount = positions.shape[0]
            normals = ch_arrays.get(1, np.zeros((vcount, 3), dtype=np.float32)).astype(np.float32)
            uv0 = ch_arrays.get(4, np.zeros((vcount, 2), dtype=np.float32))[:, :2].astype(np.float32)
            uv1_raw = ch_arrays.get(5)
            uv1 = uv1_raw[:, :2].astype(np.float32) if uv1_raw is not None else None
            weights = ch_arrays.get(12)
            joints = ch_arrays.get(13)

            # Unpack m_Shapes blendshapes (e.g. 59 facial expressions on Sekai Face mesh)
            blendshapes: list[ParsedBlendShape] = []
            m_shapes = mtt.get("m_Shapes") or {}
            sh_channels = m_shapes.get("channels") or []
            sh_frames = m_shapes.get("shapes") or []
            sh_verts = m_shapes.get("vertices") or []
            sh_full_weights = m_shapes.get("fullWeights") or []
            for ch_idx, ch in enumerate(sh_channels):
                ch_name = str(ch.get("name") or f"Shape_{ch_idx}")
                f_idx = int(ch.get("frameIndex", ch_idx))
                f_cnt = int(ch.get("frameCount", 1))
                last_f = f_idx + max(0, f_cnt - 1)
                full_w = float(sh_full_weights[last_f]) if last_f < len(sh_full_weights) else 100.0
                if full_w <= 0.0:
                    full_w = 100.0
                if last_f < len(sh_frames):
                    fr = sh_frames[last_f]
                    fv = int(fr.get("firstVertex", 0))
                    vc = int(fr.get("vertexCount", 0))
                    has_nrm = bool(fr.get("hasNormals", True))
                    sl = sh_verts[fv : fv + vc]
                    if sl:
                        s_idx = np.empty(len(sl), dtype=np.int32)
                        s_dp = np.empty((len(sl), 3), dtype=np.float32)
                        s_dn = np.zeros((len(sl), 3), dtype=np.float32)
                        for k, sv in enumerate(sl):
                            s_idx[k] = int(sv["index"])
                            vv = sv["vertex"]
                            s_dp[k, 0] = float(vv["x"])
                            s_dp[k, 1] = float(vv["y"])
                            s_dp[k, 2] = float(vv["z"])
                            if has_nrm and "normal" in sv:
                                nn = sv["normal"]
                                s_dn[k, 0] = float(nn["x"])
                                s_dn[k, 1] = float(nn["y"])
                                s_dn[k, 2] = float(nn["z"])
                        valid = (s_idx >= 0) & (s_idx < vcount)
                        blendshapes.append(
                            ParsedBlendShape(
                                name=ch_name,
                                full_weight=full_w,
                                indices=s_idx[valid],
                                delta_positions=s_dp[valid],
                                delta_normals=s_dn[valid],
                            )
                        )
                        continue
                blendshapes.append(
                    ParsedBlendShape(
                        name=ch_name,
                        full_weight=full_w,
                        indices=np.zeros(0, dtype=np.int32),
                        delta_positions=np.zeros((0, 3), dtype=np.float32),
                        delta_normals=np.zeros((0, 3), dtype=np.float32),
                    )
                )

            bone_node_indices: list[int] = []
            bindposes: np.ndarray | None = None
            if obj.type.name == "SkinnedMeshRenderer":
                raw_bones = rtt.get("m_Bones") or []
                bone_node_indices = [tr_pid_to_idx.get(int(b.get("m_PathID", 0)), 0) for b in raw_bones]
                raw_bp = mtt.get("m_BindPose") or []
                if raw_bp:
                    bindposes = np.stack([_bindpose_to_matrix(bp) for bp in raw_bp], axis=0).astype(np.float32)

            if weights is not None and joints is not None:
                weights = weights.astype(np.float32)
                if weights.shape[1] < 4:
                    pad_w = np.zeros((vcount, 4), dtype=np.float32)
                    pad_w[:, : weights.shape[1]] = weights
                    weights = pad_w
                else:
                    weights = weights[:, :4]
                if joints.shape[1] < 4:
                    pad_j = np.zeros((vcount, 4), dtype=np.int32)
                    pad_j[:, : joints.shape[1]] = joints
                    joints = pad_j
                else:
                    joints = joints[:, :4]
                wsum = weights.sum(axis=1, keepdims=True)
                weights = np.where(wsum > 1e-8, weights / np.maximum(wsum, 1e-8), np.array([[1.0, 0.0, 0.0, 0.0]], dtype=np.float32))
                joints = np.clip(joints, 0, max(len(bone_node_indices) - 1, 0)).astype(np.uint16)
            else:
                weights = None
                joints = None

            idx_fmt = int(mtt.get("m_IndexFormat", 0))  # 0 = uint16, 1 = uint32
            idx_raw = bytes(mtt.get("m_IndexBuffer") or b"")
            idx_dtype = np.dtype("<u4" if idx_fmt == 1 else "<u2")
            idx_width = 4 if idx_fmt == 1 else 2
            full_indices = np.frombuffer(idx_raw, dtype=idx_dtype).astype(np.uint32)

            mat_list = rtt.get("m_Materials") or []
            submeshes = mtt.get("m_SubMeshes") or []
            if blendshapes:
                parts: list[SubMeshPart] = []
                for sm_i, sm in enumerate(submeshes):
                    if int(sm.get("topology", 0)) != 0:
                        continue
                    first_idx = int(sm["firstByte"]) // idx_width
                    icount = int(sm["indexCount"])
                    if icount <= 0:
                        continue
                    base_vertex = int(sm.get("baseVertex", 0))
                    tri_idx = (full_indices[first_idx : first_idx + icount] + base_vertex).astype(np.uint32)
                    mat_name = None
                    if sm_i < len(mat_list):
                        mpid = int(mat_list[sm_i].get("m_PathID", 0))
                        mat_name = mat_by_pid.get(mpid)
                    parts.append(SubMeshPart(indices=tri_idx, material_name=mat_name))
                if parts:
                    all_tris = np.concatenate([p.indices for p in parts])
                    parsed_meshes.append(
                        ParsedSubMesh(
                            name=rname,
                            positions=positions,
                            normals=normals,
                            uv0=uv0,
                            uv1=uv1,
                            indices=all_tris,
                            joints=joints,
                            weights=weights,
                            bindposes=bindposes,
                            bone_node_indices=list(bone_node_indices),
                            material_name=parts[0].material_name,
                            node_index=go_pid_to_tr_idx.get(go_pid),
                            blendshapes=blendshapes,
                            submeshes=parts,
                        )
                    )
                continue

            for sm_i, sm in enumerate(submeshes):
                if int(sm.get("topology", 0)) != 0:
                    continue
                first_idx = int(sm["firstByte"]) // idx_width
                icount = int(sm["indexCount"])
                if icount <= 0:
                    continue
                base_vertex = int(sm.get("baseVertex", 0))
                tri_idx = (full_indices[first_idx : first_idx + icount] + base_vertex).astype(np.uint32)
                mat_name = None
                if sm_i < len(mat_list):
                    mpid = int(mat_list[sm_i].get("m_PathID", 0))
                    mat_name = mat_by_pid.get(mpid)
                parsed_meshes.append(
                    ParsedSubMesh(
                        name=f"{rname}_sub{sm_i}" if len(submeshes) > 1 else rname,
                        positions=positions,
                        normals=normals,
                        uv0=uv0,
                        uv1=uv1,
                        indices=tri_idx,
                        joints=joints,
                        weights=weights,
                        bindposes=bindposes,
                        bone_node_indices=list(bone_node_indices),
                        material_name=mat_name,
                        node_index=go_pid_to_tr_idx.get(go_pid),
                    )
                )

        model_name = nodes[0].name if nodes else Path(str(source)).stem
        return ParsedModel(
            name=model_name,
            nodes=nodes,
            meshes=parsed_meshes,
            materials=materials,
            textures=textures,
        )

    def parse_model_bundle(self, bundle_or_path: str | Path, *, is_character: bool = False) -> ParsedModel:
        path = bundle_or_path if isinstance(bundle_or_path, Path) else resolve_store_file(bundle_or_path, self.cfg)
        env = self._load_env(path, source=path)
        model = self._extract_scene_from_env(env, source=path, is_character=is_character)
        if not model.meshes:
            raise AssetParseError("Model.meshes", file=path, expected=">=1 mesh", actual=0)
        return model

    def load_merged_character_model(self, character_id: int, costume_id: int | None = None) -> ParsedModel:
        """Load character body + face bundles and perform config-driven skeleton merge."""
        costume_ids = (
            [costume_id]
            if costume_id is not None
            else [int(c) for c in self.cfg.raw["bundles"].get("default_costume_ids", [self.cfg.raw["bundles"]["default_costume_id"]])]
        )
        tmpl = self.cfg.raw["bundles"]["templates"]
        body_path: Path | None = None
        matched_cid = costume_ids[0]
        for cid in costume_ids:
            for variant in self.cfg.raw["bundles"]["body_variants"]:
                bname = tmpl["character_body_v2"].format(character_id=character_id, costume_id=cid, variant=variant)
                bpath = resolve_store_file(bname, self.cfg)
                if bpath.is_file():
                    body_path = bpath
                    matched_cid = cid
                    break
            if body_path is not None:
                break
        if body_path is None:
            raise FileNotFoundError(f"No character body bundle found in store for character_id={character_id}")

        face_candidates = [tmpl["character_face_v2"].format(character_id=character_id, face_name=f"{matched_cid:04d}")]
        for cid in costume_ids:
            if cid != matched_cid:
                face_candidates.append(tmpl["character_face_v2"].format(character_id=character_id, face_name=f"{cid:04d}"))
        face_candidates.append(tmpl["character_face_common"])
        face_model: ParsedModel | None = None
        for fb in face_candidates:
            fpath = resolve_store_file(fb, self.cfg)
            if fpath.is_file():
                try:
                    face_model = self.parse_model_bundle(fpath, is_character=True)
                    break
                except AssetParseError:
                    continue
        body_model = self.parse_model_bundle(body_path, is_character=True)
        if face_model is None:
            return body_model

        skel_cfg = self.cfg.raw["skeleton"]
        head_name = str(skel_cfg["head_bone"])
        hair_prefixes = tuple(skel_cfg["hair_bone_prefixes"])
        hair_substrings = tuple(skel_cfg["hair_bone_substrings"])

        body_by_name = {n.name: n for n in body_model.nodes}
        face_by_name = {n.name: n for n in face_model.nodes}
        body_head = body_by_name.get(head_name)
        face_head = face_by_name.get(head_name)

        # Slide face world space by (bodyHead.world - faceHead.world)
        delta = np.zeros(3, dtype=np.float64)
        if body_head is not None and face_head is not None:
            delta = body_head.world_matrix[:3, 3] - face_head.world_matrix[:3, 3]

        # Append face-only hair/accessory subtrees under body_head
        face_idx_to_merged: dict[int, int] = {}
        for fn in face_model.nodes:
            if fn.name in body_by_name:
                face_idx_to_merged[fn.index] = body_by_name[fn.name].index

        children_of_face: dict[int, list[TransformNode]] = {}
        for fn in face_model.nodes:
            children_of_face.setdefault(fn.parent_index, []).append(fn)

        def copy_face_subtree(fn: TransformNode, new_parent_idx: int) -> None:
            parent_node = body_model.nodes[new_parent_idx]
            new_idx = len(body_model.nodes)
            anim_path = f"{parent_node.path}/{fn.name}" if parent_node.path else fn.name
            local_m = _trs_matrix(fn.local_position, fn.local_rotation, fn.local_scale)
            world_m = parent_node.world_matrix @ local_m
            merged_node = TransformNode(
                index=new_idx,
                name=fn.name,
                parent_index=new_parent_idx,
                path=anim_path,
                path_crc32=crc32_path(anim_path),
                local_position=fn.local_position,
                local_rotation=fn.local_rotation,
                local_scale=fn.local_scale,
                world_matrix=world_m,
            )
            body_model.nodes.append(merged_node)
            body_by_name[fn.name] = merged_node
            face_idx_to_merged[fn.index] = new_idx
            for ch in children_of_face.get(fn.index, []):
                copy_face_subtree(ch, new_idx)

        if body_head is not None and face_head is not None:
            for ch in children_of_face.get(face_head.index, []):
                if ch.name.startswith(hair_prefixes) or any(sub in ch.name for sub in hair_substrings):
                    if ch.name not in body_by_name:
                        copy_face_subtree(ch, body_head.index)

        # Rebind face meshes onto merged skeleton & measure bind-pose accuracy
        worst_delta = 0.0
        for fm in face_model.meshes:
            remapped_bones: list[int] = []
            new_bindposes: list[np.ndarray] = []
            for b_i, old_node_idx in enumerate(fm.bone_node_indices):
                old_node = face_model.nodes[old_node_idx]
                expected_world_pos = old_node.world_matrix[:3, 3] + delta
                target_idx = face_idx_to_merged.get(old_node_idx)
                if target_idx is None:
                    target_idx = body_head.index if body_head is not None else 0
                target_node = body_model.nodes[target_idx]
                err = float(np.linalg.norm(target_node.world_matrix[:3, 3] - expected_world_pos))
                if old_node.name in face_by_name and target_node.name == old_node.name:
                    worst_delta = max(worst_delta, err)
                remapped_bones.append(target_idx)
                if fm.bindposes is not None and b_i < len(fm.bindposes):
                    # Translate inverse bind matrix to account for face->body root slide
                    # Since vertices stay in face mesh local space and world bone moved by +delta,
                    # shifting inverse-bind by (-delta) in world space: bp_new = bp_old @ T(-delta)
                    t_neg = np.eye(4, dtype=np.float64)
                    t_neg[:3, 3] = -delta
                    new_bindposes.append((fm.bindposes[b_i].astype(np.float64) @ t_neg).astype(np.float32))
            fm.bone_node_indices = remapped_bones
            if fm.node_index is not None:
                fm.node_index = face_idx_to_merged.get(fm.node_index)
            if new_bindposes:
                fm.bindposes = np.stack(new_bindposes, axis=0)
            body_model.meshes.append(fm)

        body_model.materials.update(face_model.materials)
        body_model.textures.update(face_model.textures)
        body_model.worst_bind_delta_m = round(worst_delta, 6)
        return body_model

    def parse_animations(self, bundle_or_path: str | Path) -> list[ParsedAnimation]:
        path = bundle_or_path if isinstance(bundle_or_path, Path) else resolve_store_file(bundle_or_path, self.cfg)
        env = self._load_env(path, source=path)
        clips: list[ParsedAnimation] = []
        for obj in env.objects:
            if obj.type.name != "AnimationClip":
                continue
            tt = obj.read_typetree()
            mc = tt.get("m_MuscleClip") or {}
            stop_time = float(mc.get("m_StopTime", 0.0))
            start_time = float(mc.get("m_StartTime", 0.0))
            duration = max(0.0, stop_time - start_time)
            rate = float(tt.get("m_SampleRate", 60.0))
            cbc = tt.get("m_ClipBindingConstant") or {}
            gbindings = cbc.get("genericBindings") or []
            tracks = self._unpack_clip_tracks(mc, gbindings, duration)
            clips.append(
                ParsedAnimation(
                    name=str(tt.get("m_Name") or f"clip_{obj.path_id}"),
                    duration=round(duration, 6),
                    sample_rate=rate,
                    is_looping=bool(mc.get("m_LoopTime", False)),
                    binding_count=len(gbindings),
                    tracks=tracks,
                )
            )
        if not clips:
            raise AssetParseError("AnimationClip.empty", file=path, expected=">=1 AnimationClip", actual=0)
        return clips

    @staticmethod
    def _unpack_clip_tracks(mc: dict[str, Any], gbindings: list[dict[str, Any]], duration: float) -> list[TransformTrack]:
        clip_data = (mc.get("m_Clip") or {}).get("data")
        if not clip_data or not gbindings:
            return []

        sc = clip_data.get("m_StreamedClip") or {}
        dc = clip_data.get("m_DenseClip") or {}
        cc = clip_data.get("m_ConstantClip") or {}

        s_count = int(sc.get("curveCount", 0))
        d_count = int(dc.get("m_CurveCount", 0))
        const_vals: list[float] = [float(v) for v in (cc.get("data") or [])]

        # 1. Decode StreamedClip curves -> {curve_idx: (times_list, vals_list)}
        streamed_curves: dict[int, tuple[list[float], list[float]]] = {}
        s_words = sc.get("data") or []
        if s_words and s_count > 0:
            raw_bytes = struct.pack(f"<{len(s_words)}I", *s_words)
            pos = 0
            limit = len(raw_bytes)
            while pos + 8 <= limit:
                frame_t = struct.unpack_from("<f", raw_bytes, pos)[0]
                key_cnt = struct.unpack_from("<I", raw_bytes, pos + 4)[0]
                pos += 8
                if pos + key_cnt * 20 > limit:
                    break
                clamped_t = 0.0 if (not math.isfinite(frame_t) or frame_t < 0.0) else frame_t
                for _ in range(key_cnt):
                    c_idx = struct.unpack_from("<I", raw_bytes, pos)[0]
                    val = struct.unpack_from("<f", raw_bytes, pos + 16)[0]
                    pos += 20
                    ts, vs = streamed_curves.setdefault(c_idx, ([], []))
                    if ts and abs(ts[-1] - clamped_t) < 1e-6:
                        vs[-1] = val
                    else:
                        ts.append(clamped_t)
                        vs.append(val)

        # 2. Decode DenseClip sample matrix (frame_count, d_count)
        d_frames = int(dc.get("m_FrameCount", 0))
        d_rate = float(dc.get("m_SampleRate", 60.0)) or 60.0
        d_begin = float(dc.get("m_BeginTime", 0.0))
        d_samples_raw = dc.get("m_SampleArray") or []
        dense_matrix: np.ndarray | None = None
        dense_times: np.ndarray | None = None
        if d_frames > 0 and d_count > 0 and len(d_samples_raw) >= d_frames * d_count:
            dense_matrix = np.asarray(d_samples_raw[: d_frames * d_count], dtype=np.float32).reshape(d_frames, d_count)
            dense_times = (d_begin + np.arange(d_frames, dtype=np.float32) / d_rate).astype(np.float32)

        def eval_scalar_curve(c_idx: int) -> tuple[np.ndarray, np.ndarray]:
            if c_idx < s_count:
                ts, vs = streamed_curves.get(c_idx, ([0.0], [0.0]))
                return np.asarray(ts, dtype=np.float32), np.asarray(vs, dtype=np.float32)
            d_idx = c_idx - s_count
            if d_idx < d_count and dense_matrix is not None and dense_times is not None:
                return dense_times, dense_matrix[:, d_idx]
            k_idx = c_idx - s_count - d_count
            cval = const_vals[k_idx] if 0 <= k_idx < len(const_vals) else 0.0
            end_t = max(duration, 0.016667)
            return np.array([0.0, end_t], dtype=np.float32), np.array([cval, cval], dtype=np.float32)

        tracks: list[TransformTrack] = []
        curve_cursor = 0
        for gb in gbindings:
            type_id = int(gb.get("typeID", 0))
            attr = int(gb.get("attribute", 0))
            path_hash = int(gb.get("path", 0))
            if type_id == 4 and attr in (1, 2, 3, 4):
                dim = 4 if attr == 2 else 3
                comp_curves = [eval_scalar_curve(curve_cursor + k) for k in range(dim)]
                curve_cursor += dim
                # Unify onto sorted union of keyframe timestamps
                if all(len(comp_curves[k][0]) == len(comp_curves[0][0]) and np.allclose(comp_curves[k][0], comp_curves[0][0]) for k in range(1, dim)):
                    unified_t = comp_curves[0][0]
                    vals = np.stack([comp_curves[k][1] for k in range(dim)], axis=1)
                else:
                    unified_t = np.unique(np.concatenate([c[0] for c in comp_curves]))
                    vals = np.stack([np.interp(unified_t, c[0], c[1]).astype(np.float32) for c in comp_curves], axis=1)
                if attr == 2:
                    norms = np.linalg.norm(vals, axis=1, keepdims=True)
                    vals = np.where(norms > 1e-8, vals / np.maximum(norms, 1e-8), np.array([[0.0, 0.0, 0.0, 1.0]], dtype=np.float32))
                tracks.append(TransformTrack(path_crc32=path_hash, attribute=attr, times=unified_t, values=vals))
            else:
                curve_cursor += 1
        return tracks
