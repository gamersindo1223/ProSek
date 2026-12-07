#!/usr/bin/env python3
"""Software-rasterize a Live2D model straight from PurismCore's drawable data.

This is a ground-truth check for the Unity renderer: it reads the same vertices,
UVs, indices, opacities and render orders the viewer gets, and composites them
with the model's own texture. If this shows a full character and the player does
not, the bug is on the Unity side; if it shows the same thing, the data is wrong.

    live2d_raster.py live2d/model/21miku_normal --out out.png [--ids]
"""

from __future__ import annotations

import argparse
import ctypes
import hashlib
import io
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(HERE))

import pjsk_bundle  # noqa: E402

CORE_DLL = ROOT / "cache" / "purism" / "PurismCore.dll"
SIZE = 900


def md5(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def bundle_path(store: Path, name: str) -> Path:
    directory = name.rsplit("/", 1)[0] if "/" in name else ""
    return store / md5(directory)[:4] / md5(name)


def load_assets(store: Path, name: str):
    import UnityPy as U
    U.config.FALLBACK_UNITY_VERSION = "2022.3.62f2"
    env = U.load(io.BytesIO(pjsk_bundle.decrypt_bytes(bundle_path(store, name).read_bytes())))
    moc = None
    texture = None
    for obj in env.objects:
        if obj.type.name == "TextAsset":
            asset = obj.read()
            if asset.m_Name.endswith(".moc3"):
                # UnityPy decodes the blob as UTF-8 with surrogateescape, so this
                # round-trip is byte-exact.
                moc = asset.m_Script.encode("utf-8", "surrogateescape")
        elif obj.type.name == "Texture2D":
            asset = obj.read()
            if texture is None:
                texture = asset.image.convert("RGBA")
    return moc, texture


def bind(lib):
    lib.csmReviveMocInPlace.restype = ctypes.c_void_p
    lib.csmReviveMocInPlace.argtypes = [ctypes.c_void_p, ctypes.c_uint]
    lib.csmGetSizeofModel.restype = ctypes.c_uint
    lib.csmGetSizeofModel.argtypes = [ctypes.c_void_p]
    lib.csmInitializeModelInPlace.restype = ctypes.c_void_p
    lib.csmInitializeModelInPlace.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint]
    lib.csmUpdateModel.argtypes = [ctypes.c_void_p]
    lib.csmGetDrawableCount.restype = ctypes.c_int
    lib.csmGetDrawableCount.argtypes = [ctypes.c_void_p]
    for name in ("csmGetDrawableIds", "csmGetDrawableVertexCounts",
                 "csmGetDrawableVertexPositions", "csmGetDrawableVertexUvs",
                 "csmGetDrawableIndices", "csmGetDrawableIndexCounts",
                 "csmGetDrawableOpacities", "csmGetRenderOrders",
                 "csmGetDrawableBlendModes", "csmGetDrawableConstantFlags"):
        fn = getattr(lib, name)
        fn.restype = ctypes.c_void_p
        fn.argtypes = [ctypes.c_void_p]


def model_data(lib, moc: bytes):
    buf = ctypes.create_string_buffer(len(moc) + 65536)
    ctypes.memmove(buf, moc, len(moc))
    moc_ptr = lib.csmReviveMocInPlace(ctypes.addressof(buf), len(moc))
    if not moc_ptr:
        raise SystemExit("csmReviveMocInPlace failed")
    size = lib.csmGetSizeofModel(moc_ptr)
    model_buf = ctypes.create_string_buffer(size + 65536)
    model = lib.csmInitializeModelInPlace(moc_ptr, ctypes.addressof(model_buf), size)
    if not model:
        raise SystemExit("csmInitializeModelInPlace failed")
    lib.csmUpdateModel(model)

    count = lib.csmGetDrawableCount(model)
    vcounts = ctypes.cast(lib.csmGetDrawableVertexCounts(model), ctypes.POINTER(ctypes.c_int))
    icounts = ctypes.cast(lib.csmGetDrawableIndexCounts(model), ctypes.POINTER(ctypes.c_int))
    opacities = ctypes.cast(lib.csmGetDrawableOpacities(model), ctypes.POINTER(ctypes.c_float))
    orders = ctypes.cast(lib.csmGetRenderOrders(model), ctypes.POINTER(ctypes.c_int))
    blends = ctypes.cast(lib.csmGetDrawableBlendModes(model), ctypes.POINTER(ctypes.c_int))
    flags = ctypes.cast(lib.csmGetDrawableConstantFlags(model), ctypes.POINTER(ctypes.c_ubyte))
    positions = ctypes.cast(lib.csmGetDrawableVertexPositions(model),
                            ctypes.POINTER(ctypes.POINTER(ctypes.c_float)))
    uvs = ctypes.cast(lib.csmGetDrawableVertexUvs(model),
                      ctypes.POINTER(ctypes.POINTER(ctypes.c_float)))
    indices = ctypes.cast(lib.csmGetDrawableIndices(model),
                          ctypes.POINTER(ctypes.POINTER(ctypes.c_ushort)))
    ids = ctypes.cast(lib.csmGetDrawableIds(model), ctypes.POINTER(ctypes.c_char_p))

    drawables = []
    for i in range(count):
        v = vcounts[i]
        drawables.append(dict(
            index=i,
            id=ids[i].decode(),
            positions=[(positions[i][k * 2], positions[i][k * 2 + 1]) for k in range(v)],
            uvs=[(uvs[i][k * 2], uvs[i][k * 2 + 1]) for k in range(v)],
            indices=[indices[i][k] for k in range(icounts[i])],
            opacity=opacities[i],
            order=orders[i],
            blend=blends[i],
            flags=flags[i],
        ))
    return drawables


def rasterize(drawables, texture, path: Path, id_colors: bool, textured: bool = False) -> None:
    from PIL import Image, ImageDraw

    min_x = min((x for d in drawables for x, _ in d["positions"]), default=-1)
    max_x = max((x for d in drawables for x, _ in d["positions"]), default=1)
    min_y = min((y for d in drawables for _, y in d["positions"]), default=-1)
    max_y = max((y for d in drawables for _, y in d["positions"]), default=1)
    span = max(max_x - min_x, max_y - min_y)
    pad = span * 0.05
    min_x, max_x = min_x - pad, max_x + pad
    min_y, max_y = min_y - pad, max_y + pad

    width = SIZE
    height = max(1, int(SIZE * (max_y - min_y) / (max_x - min_x)))
    scale = width / (max_x - min_x)

    def to_px(x: float, y: float) -> tuple[float, float]:
        return (x - min_x) * scale, height - (y - min_y) * scale

    if textured:
        rasterize_textured(drawables, texture, path, (width, height), to_px)
        return

    canvas = Image.new("RGBA", (width, height), (20, 23, 31, 255))
    draw = ImageDraw.Draw(canvas)

    for drawable in sorted(drawables, key=lambda d: d["order"]):
        if drawable["opacity"] <= 0 or not drawable["indices"]:
            continue
        color = ((drawable["index"] * 97) % 200 + 40, (drawable["index"] * 53) % 200 + 40,
                 (drawable["index"] * 29) % 200 + 40, 255)
        if id_colors:
            polygons = []
            for t in range(0, len(drawable["indices"]) - 2, 3):
                tri = drawable["indices"][t:t + 3]
                polygons.append([to_px(*drawable["positions"][v]) for v in tri])
            for poly in polygons:
                draw.polygon(poly, fill=color)
            continue
        # Flat white silhouette, which is what makes a missing drawable obvious.
        for t in range(0, len(drawable["indices"]) - 2, 3):
            tri = drawable["indices"][t:t + 3]
            draw.polygon([to_px(*drawable["positions"][v]) for v in tri], fill=(235, 235, 235, 255))

    canvas.convert("RGB").save(path)
    print(f"wrote {path} {canvas.size} from {len(drawables)} drawables")


def rasterize_textured(drawables, texture, path: Path, size, to_px) -> None:
    """Composite the model with its own texture, back to front.

    Straight alpha-over with nearest-neighbour sampling: enough to tell whether
    the UVs address the right part of the atlas, which is the question this
    reference exists to answer.
    """
    import numpy as np
    from PIL import Image

    width, height = size
    tex = np.asarray(texture, dtype=np.float32) / 255.0
    tex_h, tex_w = tex.shape[:2]

    canvas = np.zeros((height, width, 4), dtype=np.float32)
    canvas[..., 3] = 1.0
    canvas[..., 0:3] = np.array([20, 23, 31], dtype=np.float32) / 255.0

    for drawable in sorted(drawables, key=lambda d: d["order"]):
        if drawable["opacity"] <= 0 or not drawable["indices"]:
            continue
        alpha = drawable["opacity"]
        px = [to_px(*p) for p in drawable["positions"]]
        uvs = drawable["uvs"]
        for t in range(0, len(drawable["indices"]) - 2, 3):
            i0, i1, i2 = drawable["indices"][t:t + 3]
            x0, y0 = px[i0]
            x1, y1 = px[i1]
            x2, y2 = px[i2]
            min_px = max(0, int(min(x0, x1, x2)))
            max_px = min(width - 1, int(max(x0, x1, x2)) + 1)
            min_py = max(0, int(min(y0, y1, y2)))
            max_py = min(height - 1, int(max(y0, y1, y2)) + 1)
            if min_px > max_px or min_py > max_py:
                continue

            det = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0)
            if abs(det) < 1e-9:
                continue
            xs = np.arange(min_px, max_px + 1) + 0.5
            ys = np.arange(min_py, max_py + 1) + 0.5
            gx, gy = np.meshgrid(xs, ys)
            w1 = ((gx - x0) * (y2 - y0) - (x2 - x0) * (gy - y0)) / det
            w2 = ((x1 - x0) * (gy - y0) - (gx - x0) * (y1 - y0)) / det
            w0 = 1.0 - w1 - w2
            inside = (w0 >= 0) & (w1 >= 0) & (w2 >= 0)
            if not inside.any():
                continue

            u = w0 * uvs[i0][0] + w1 * uvs[i1][0] + w2 * uvs[i2][0]
            v = w0 * uvs[i0][1] + w1 * uvs[i1][1] + w2 * uvs[i2][1]
            # Cubism's v origin is the bottom of the image, PIL's is the top.
            tx = np.clip((u * tex_w).astype(np.int32), 0, tex_w - 1)
            ty = np.clip(((1.0 - v) * tex_h).astype(np.int32), 0, tex_h - 1)
            src = tex[ty, tx]
            src = src * np.array([1.0, 1.0, 1.0, alpha], dtype=np.float32)

            region = canvas[min_py:max_py + 1, min_px:max_px + 1]
            mask = inside[..., None]
            out = src[..., 0:3] * src[..., 3:4] + region[..., 0:3] * (1.0 - src[..., 3:4])
            region[..., 0:3] = np.where(mask, out, region[..., 0:3])
            region[..., 3:4] = np.where(mask, 1.0, region[..., 3:4])

    Image.fromarray((np.clip(canvas, 0, 1) * 255).astype(np.uint8)).convert("RGB").save(path)
    print(f"wrote {path} {width}x{height} textured from {len(drawables)} drawables")


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("bundle")
    ap.add_argument("--store", type=Path, default=ROOT / "cache" / "data")
    ap.add_argument("--out", type=Path, default=ROOT / "cache" / "meta" / "live2d_raster.png")
    ap.add_argument("--ids", action="store_true", help="paint each drawable a distinct colour")
    ap.add_argument("--textured", action="store_true", help="sample the model texture")
    args = ap.parse_args(argv)

    moc, texture = load_assets(args.store, args.bundle)
    if moc is None:
        raise SystemExit(f"no moc3 in {args.bundle}")
    lib = ctypes.CDLL(str(CORE_DLL))
    bind(lib)
    drawables = model_data(lib, moc)
    rasterize(drawables, texture, args.out, args.ids, args.textured)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
