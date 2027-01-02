#!/usr/bin/env python3
"""Convert Android-built bundles into Windows-compatible bundles using config."""

from __future__ import annotations

import argparse
import io
import json
import os
import shutil
import sys
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import BundleContainerCodec, ManifestParser, resolve_store_file  # noqa: E402

CORE_3D_PREFIXES = (
    "shader/",
    "live_pv/model/",
    "live_pv/timeline/",
    "live_pv/mv_data/",
    "area/",
    "area_sd/",
)

VISUAL_PREFIXES = CORE_3D_PREFIXES + (
    "live2d/model/",
    "live2d/motion/",
    "character/member/",
    "music/jacket/",
    "scenario/background/",
)

_WORKER_CFG: GameConfig | None = None
_WORKER_CODEC: BundleContainerCodec | None = None
_WORKER_UNITYPY = None


def _init_worker() -> tuple[GameConfig, BundleContainerCodec, object]:
    global _WORKER_CFG, _WORKER_CODEC, _WORKER_UNITYPY
    if _WORKER_CFG is None:
        import UnityPy

        cfg = load_game_config()
        UnityPy.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])
        _WORKER_CFG = cfg
        _WORKER_CODEC = BundleContainerCodec(cfg)
        _WORKER_UNITYPY = UnityPy
    return _WORKER_CFG, _WORKER_CODEC, _WORKER_UNITYPY


def _expand_dependencies(names: list[str], cfg: GameConfig) -> list[str]:
    manifest_raw = cfg.store_root / cfg.raw["formats"]["manifest"]["filename"]
    if not manifest_raw.is_file():
        return list(dict.fromkeys(names))
    info = ManifestParser(cfg).parse_bytes(manifest_raw.read_bytes(), source=manifest_raw)
    result: list[str] = []
    seen: set[str] = set()

    def visit(bname: str) -> None:
        if bname in seen:
            return
        seen.add(bname)
        el = info.bundles.get(bname)
        if el:
            for dep in el.dependencies:
                visit(dep)
        result.append(bname)

    for n in names:
        visit(n)
    return result


def bundles_by_prefixes(cfg: GameConfig, prefixes: tuple[str, ...]) -> list[str]:
    manifest_raw = cfg.store_root / cfg.raw["formats"]["manifest"]["filename"]
    if not manifest_raw.is_file():
        return []
    info = ManifestParser(cfg).parse_bytes(manifest_raw.read_bytes(), source=manifest_raw)
    picked: list[str] = []
    for name in sorted(info.bundles):
        if name.startswith(prefixes) and resolve_store_file(name, cfg).is_file():
            picked.append(name)
    return _expand_dependencies(picked, cfg)


def all_visual_bundles(cfg: GameConfig) -> list[str]:
    return bundles_by_prefixes(cfg, VISUAL_PREFIXES)


def core_3d_bundles(cfg: GameConfig) -> list[str]:
    return bundles_by_prefixes(cfg, CORE_3D_PREFIXES)


def song_bundles(music_id: str, cfg: GameConfig) -> list[str]:
    mid = int(music_id)
    tmpl = cfg.raw["bundles"]["templates"]
    default_stage = tmpl["stage"].format(stage_id=1)
    names = [
        default_stage,
        tmpl["timeline"].format(music_id=mid, kind="camera"),
        tmpl["timeline"].format(music_id=mid, kind="character"),
        tmpl["timeline"].format(music_id=mid, kind="effect"),
        tmpl["timeline"].format(music_id=mid, kind="light"),
        tmpl["timeline"].format(music_id=mid, kind="stage"),
        tmpl["mv_data"].format(music_id=mid),
        tmpl["stage_decoration"].format(id=mid),
        tmpl["camera_decoration"].format(id=mid),
    ]
    mv_path = cfg.resolve_path(cfg.raw["paths"]["mv_data_dir"]) / f"{mid:04d}.json"
    if mv_path.is_file():
        data = json.loads(mv_path.read_text(encoding="utf-8"))
        if int(data.get("stageId") or 0) > 0:
            names[0] = tmpl["stage"].format(stage_id=int(data["stageId"]))
        if int(data.get("penlightId") or 0) > 0:
            names.append(tmpl["penlight"].format(id=int(data["penlightId"])))

    songs_path = cfg.resolve_path(cfg.raw["paths"]["viewer_data_json"])
    if songs_path.is_file():
        songs_doc = json.loads(songs_path.read_text(encoding="utf-8"))
        cids = [int(x) for x in cfg.raw["bundles"].get("default_costume_ids", [cfg.raw["bundles"]["default_costume_id"]])]
        unit_to_base = {
            int(u["id"]): int(u["gameCharacterId"])
            for u in songs_doc.get("characterUnits", [])
        }
        for song in songs_doc.get("songs", []):
            if song.get("id") == mid:
                if song.get("stageBundle"):
                    names[0] = song["stageBundle"]
                if song.get("jacketBundle"):
                    names.append(song["jacketBundle"])
                for character in song.get("mvCharacters") or []:
                    cand_ids = [int(character)]
                    base_id = unit_to_base.get(int(character))
                    if base_id and base_id not in cand_ids:
                        cand_ids.append(base_id)
                    for char_id in cand_ids:
                        for cid in cids:
                            for variant in cfg.raw["bundles"]["body_variants"]:
                                cand = tmpl["character_body_v2"].format(
                                    character_id=char_id, costume_id=cid, variant=variant
                                )
                                if resolve_store_file(cand, cfg).is_file():
                                    names.append(cand)
                            fcand = tmpl["character_face_v2"].format(character_id=char_id, face_name=f"{cid:04d}")
                            if resolve_store_file(fcand, cfg).is_file():
                                names.append(fcand)
                names.append(tmpl["character_face_common"])
                break

    names.extend(cfg.raw["bundles"]["shader_preload"])
    return _expand_dependencies(names, cfg)


def desktop_texture(texture, mobile_formats: set[int], rgba32: int) -> bool:
    """Transcode a Texture2D only if its source encoding is targeted by this profile."""
    if int(texture.m_TextureFormat) not in mobile_formats:
        return False
    image = texture.image.convert('RGBA')
    texture.set_image(image, target_format=rgba32)
    if int(texture.m_TextureFormat) != rgba32 or len(texture.image_data) != image.width * image.height * 4:
        raise ValueError('Invalid RGBA32 texture conversion')
    return True


def convert_bundle(
    name: str,
    out_root: Path,
    cfg: GameConfig | None = None,
    *,
    transcode_textures: bool = True,
    skip_existing: bool = False,
) -> tuple[str, int, int]:
    if cfg is None:
        cfg, codec, UnityPy = _init_worker()
    else:
        import UnityPy

        UnityPy.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])
        codec = BundleContainerCodec(cfg)

    src = resolve_store_file(name, cfg)
    if not src.is_file():
        return f"MISSING {name}", 0, 0

    dest = resolve_store_file(name, cfg, store_root=out_root)
    if src.resolve() == dest.resolve():
        return f"ERROR {name}: output must be separate from the source store", 0, 0
    # A newer texture profile invalidates old desktop derivatives even if the input hasn't changed.
    modified = src.stat().st_mtime_ns
    if transcode_textures:
        modified = max(modified, cfg.config_path.stat().st_mtime_ns)
    if skip_existing and dest.is_file() and dest.stat().st_size > 16 and dest.stat().st_mtime_ns >= modified:
        return f"SKIP {name}", 0, 0

    win_platform = int(cfg.raw["formats"]["unity_platforms"]["standalone_windows64"])
    mobile_formats = {int(x) for x in cfg.raw["formats"]["textures"]["mobile_compressed_format_ids"]}
    rgba32_fmt = int(cfg.raw["formats"]["textures"]["rgba32_format_id"])

    try:
        env = UnityPy.load(io.BytesIO(codec.decrypt_bytes(src.read_bytes(), source=src)))
        files = 0
        for f in env.file.files.values():
            if hasattr(f, "target_platform"):
                f.target_platform = win_platform
                if hasattr(f, "_m_target_platform"):
                    f._m_target_platform = win_platform
                if hasattr(f, "mark_changed"):
                    f.mark_changed()
                files += 1

        changed = 0
        if transcode_textures:
            for obj in env.objects:
                if obj.type.name != "Texture2D":
                    continue
                tex = obj.read()
                if desktop_texture(tex, mobile_formats, rgba32_fmt):
                    obj.save_typetree(tex)
                    changed += 1

        dest.parent.mkdir(parents=True, exist_ok=True)
        if files == 0 and changed == 0:
            shutil.copy2(src, dest)
            return f"COPY {name}", 0, 0

        payload = env.file.save(packer="lz4")
        dest.write_bytes(codec.encrypt_bytes(payload, obfuscate=True))
        return f"OK {name} platform={files} textures={changed}", files, changed
    except Exception as exc:
        return f"ERROR {name}: {type(exc).__name__}: {exc}", 0, 0


def _worker_job(job: tuple[str, str, bool, bool]) -> tuple[str, int, int]:
    name, out_root, transcode_textures, skip_existing = job
    return convert_bundle(
        name,
        Path(out_root),
        cfg=None,
        transcode_textures=transcode_textures,
        skip_existing=skip_existing,
    )


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--bundle", action="append", default=[], help="bundle name (repeatable)")
    ap.add_argument("--song", action="append", default=[], help="3D MV song id (repeatable)")
    ap.add_argument("--core-3d", action="store_true", help="convert all cached shaders, 3D models, stages, characters, timelines, mv_data, and areas")
    ap.add_argument("--all-visual", action="store_true", help="convert all cached visual/model/stage/live2d/card/area bundles")
    ap.add_argument("--out", type=Path, default=cfg.desktop_store_root)
    ap.add_argument("--no-textures", action="store_true")
    ap.add_argument("--skip-existing", action="store_true")
    ap.add_argument("--workers", type=int, default=1)
    args = ap.parse_args(argv)

    names = list(args.bundle)
    for song in args.song:
        names.extend(song_bundles(song, cfg))
    if args.core_3d:
        names.extend(core_3d_bundles(cfg))
    if args.all_visual:
        names.extend(all_visual_bundles(cfg))
    names = list(dict.fromkeys(names))
    if not names:
        ap.error("pass --bundle, --song, --core-3d, or --all-visual")

    skip = args.skip_existing or args.all_visual or args.core_3d
    transcode = not args.no_textures
    workers = max(1, min(args.workers, os.cpu_count() or 4))

    total_files = total_tex = ok_cnt = skip_cnt = err_cnt = miss_cnt = 0
    if workers == 1 or len(names) <= 4:
        for name in names:
            line, files, tex = convert_bundle(name, args.out, cfg, transcode_textures=transcode, skip_existing=skip)
            total_files += files
            total_tex += tex
            if line.startswith("SKIP "):
                skip_cnt += 1
            elif line.startswith("ERROR "):
                err_cnt += 1
                print(line, file=sys.stderr, flush=True)
            elif line.startswith("MISSING "):
                miss_cnt += 1
            else:
                ok_cnt += 1
                if not args.all_visual:
                    print(line, flush=True)
    else:
        jobs = [(n, str(args.out), transcode, skip) for n in names]
        with ProcessPoolExecutor(max_workers=workers) as pool:
            futs = [pool.submit(_worker_job, j) for j in jobs]
            for idx, fut in enumerate(as_completed(futs), 1):
                line, files, tex = fut.result()
                total_files += files
                total_tex += tex
                if line.startswith("SKIP "):
                    skip_cnt += 1
                elif line.startswith("ERROR "):
                    err_cnt += 1
                    print(line, file=sys.stderr, flush=True)
                elif line.startswith("MISSING "):
                    miss_cnt += 1
                else:
                    ok_cnt += 1
                if idx % 200 == 0 or idx == len(names):
                    print(
                        f"  [{idx}/{len(names)}] ok={ok_cnt} skip={skip_cnt} miss={miss_cnt} err={err_cnt} tex={total_tex}",
                        flush=True,
                    )

    print(
        f"converted {len(names)} bundle(s): ok={ok_cnt} skip={skip_cnt} miss={miss_cnt} err={err_cnt}, "
        f"{total_files} serialized files, {total_tex} textures -> {args.out}",
        flush=True,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
