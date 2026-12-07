#!/usr/bin/env python3
"""Convert Android-built bundles into Windows-compatible bundles using config."""

from __future__ import annotations

import argparse
import io
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import BundleContainerCodec, resolve_store_file  # noqa: E402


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
    ]
    mv_path = cfg.resolve_path(cfg.raw["paths"]["mv_data_dir"]) / f"{mid:04d}.json"
    if mv_path.is_file():
        data = json.loads(mv_path.read_text(encoding="utf-8"))
        names[0] = tmpl["stage"].format(stage_id=int(data.get("stageId", 1)))
        names.append(tmpl["penlight"].format(id=int(data.get("penlightId") or 1)))

    songs_path = cfg.resolve_path(cfg.raw["paths"]["viewer_data_json"])
    if songs_path.is_file():
        songs_doc = json.loads(songs_path.read_text(encoding="utf-8"))
        cid = int(cfg.raw["bundles"]["default_costume_id"])
        for song in songs_doc.get("songs", []):
            if song.get("id") == mid:
                if song.get("stageBundle"):
                    names[0] = song["stageBundle"]
                if song.get("jacketBundle"):
                    names.append(song["jacketBundle"])
                for character in song.get("mvCharacters") or []:
                    for variant in cfg.raw["bundles"]["body_variants"]:
                        cand = tmpl["character_body_v2"].format(
                            character_id=character, costume_id=cid, variant=variant
                        )
                        if resolve_store_file(cand, cfg).is_file():
                            names.append(cand)
                    names.append(tmpl["character_face_v2"].format(character_id=character, face_name=f"{cid:04d}"))
                names.append(tmpl["character_face_common"])
                break

    names.extend(cfg.raw["bundles"]["shader_preload"])
    return list(dict.fromkeys(names))


def convert_bundle(name: str, out_root: Path, cfg: GameConfig, *, transcode_textures: bool = True) -> tuple[str, int, int]:
    import UnityPy

    UnityPy.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])
    src = resolve_store_file(name, cfg)
    if not src.is_file():
        return f"MISSING {name}", 0, 0

    codec = BundleContainerCodec(cfg)
    win_platform = int(cfg.raw["formats"]["unity_platforms"]["standalone_windows64"])
    mobile_formats = {int(x) for x in cfg.raw["formats"]["textures"]["mobile_compressed_format_ids"]}
    rgba32_fmt = int(cfg.raw["formats"]["textures"]["rgba32_format_id"])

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
            if int(tex.m_TextureFormat) in mobile_formats:
                image = tex.image.convert("RGBA")
                tex.set_image(image, target_format=rgba32_fmt)
                obj.save_typetree(tex)
                changed += 1

    payload = env.file.save(packer="none")
    dest = resolve_store_file(name, cfg, store_root=out_root)
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_bytes(codec.encrypt_bytes(payload, obfuscate=True))
    return f"OK {name} platform={files} textures={changed}", files, changed


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--bundle", action="append", default=[], help="bundle name (repeatable)")
    ap.add_argument("--song", action="append", default=[], help="3D MV song id (repeatable)")
    ap.add_argument("--out", type=Path, default=cfg.desktop_store_root)
    ap.add_argument("--no-textures", action="store_true")
    args = ap.parse_args(argv)

    names = list(args.bundle)
    for song in args.song:
        names.extend(song_bundles(song, cfg))
    names = list(dict.fromkeys(names))
    if not names:
        ap.error("pass --bundle or --song")

    total_files = total_tex = 0
    for name in names:
        line, files, tex = convert_bundle(name, args.out, cfg, transcode_textures=not args.no_textures)
        total_files += files
        total_tex += tex
        print(line, flush=True)
    print(f"converted {len(names)} bundle(s), {total_files} serialized files, {total_tex} textures -> {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
