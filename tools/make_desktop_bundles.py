#!/usr/bin/env python3
"""Convert Android-built Project Sekai bundles into Windows-loadable ones.

The game's bundles are stamped for BuildTarget.Android (13) and their textures
are ASTC/ETC2, neither of which a Windows Unity player accepts. This tool
decrypts a bundle, rewrites the serialized files for StandaloneWindows64 (19),
transcodes every mobile-only texture to RGBA32, then re-applies the game's
container obfuscation so the viewer's PjskBundleLoader can still read it.

The result is written to `cache/desktop/data/<md5(dir)[:4]>/<md5(name)>`, a
drop-in replacement store. Point the desktop player at it with PROSEK_STORE.

    make_desktop_bundles.py --song 0001        # one playable song
    make_desktop_bundles.py --bundle live/2dmode/original_mv/0018
    make_desktop_bundles.py --song 0001 --no-textures   # platform patch only
"""

from __future__ import annotations

import argparse
import io
import json
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(HERE))

import pjsk_bundle  # noqa: E402

SOURCE = ROOT / "cache" / "data"
DEFAULT_OUT = ROOT / "cache" / "desktop" / "data"
WINDOWS_PLATFORM = 19

# TextureFormat values Unity cannot create on D3D11.
MOBILE_FORMATS = {
    25, 26, 27, 28,                 # PVRTC
    29, 36, 37, 38,                 # ETC / ETC2
    39, 40, 41, 42, 43, 44,         # ASTC
    47, 48,                         # ETC2_RGBA8, ASTC_RGB_4x4
    50, 51, 52, 53, 54, 55,         # ASTC variants
}
RGBA32 = 4


def unitypy():
    import UnityPy as u
    u.config.FALLBACK_UNITY_VERSION = "2022.3.62f2"
    return u


def md5_hex(text: str) -> str:
    import hashlib
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def source_path(name: str) -> Path:
    return SOURCE / md5_hex(name.rsplit("/", 1)[0] if "/" in name else "")[:4] / md5_hex(name)


def out_path(name: str, out: Path) -> Path:
    return out / md5_hex(name.rsplit("/", 1)[0] if "/" in name else "")[:4] / md5_hex(name)


def song_bundles(music_id: str) -> list[str]:
    """The bundle set needed to play one song's 3D MV, without its audio Ogg."""
    padded = f"{int(music_id):04d}"
    names = [
        f"live_pv/model/stage/0001",  # replaced by the song's stageBundle below
        f"live_pv/timeline/{padded}/camera",
        f"live_pv/timeline/{padded}/character",
        f"live_pv/timeline/{padded}/effect",
        f"live_pv/timeline/{padded}/light",
        f"live_pv/timeline/{padded}/stage",
        f"live_pv/mv_data/{padded}",
    ]
    mv_path = ROOT / "catalog" / "mv_data" / f"{padded}.json"
    if mv_path.exists():
        data = json.loads(mv_path.read_text(encoding="utf-8"))
        names[0] = f"live_pv/model/stage/{int(data.get('stageId', 1)):04d}"
        names.append(f"live_pv/model/penlight/{(data.get('penlightId') or 1):04d}")
    songs = json.loads((ROOT / "viewer" / "ProSekViewer" / "Assets" / "StreamingAssets"
                        / "prosek" / "songs.json").read_text(encoding="utf-8"))
    for song in songs.get("songs", []):
        if song.get("id") == int(music_id):
            # songs.json already carries the resolved stage, so a song whose
            # mv_data bundle was never downloaded still gets the right model.
            if song.get("stageBundle"):
                names[0] = song["stageBundle"]
            if song.get("jacketBundle"):
                names.append(song["jacketBundle"])
            # The dancers live outside the song's timeline directory, so without
            # these the converted song renders an empty stage with a moving camera.
            for character in song.get("mvCharacters") or []:
                for variant in ("ladies_s", "ladies_m", "men_s", "men_m"):
                    names.append(
                        f"live_pv/model/characterv2/body/{character}/0001/{variant}")
                names.append(f"live_pv/model/characterv2/face/{character}/0001")
            names.append("live_pv/model/characterv2/face/common")
            break
    manifest = json.loads((ROOT / "catalog" / "bundle_manifest.json").read_text(encoding="utf-8"))
    bundles = manifest.get("bundles", {})
    for key in bundles:
        if key.startswith("shader/"):
            names.append(key)
    return list(dict.fromkeys(names))


def convert(name: str, out: Path, textures: bool) -> tuple[str, int, int]:
    path = source_path(name)
    if not path.exists():
        return f"MISSING {name}", 0, 0
    U = unitypy()
    env = U.load(io.BytesIO(pjsk_bundle.decrypt_bytes(path.read_bytes())))

    files = 0
    for f in env.file.files.values():
        if hasattr(f, "target_platform"):
            # UnityPy keeps the parsed enum and the serialized int separately,
            # and it is the int that BundleFile.save() writes back.
            f.target_platform = WINDOWS_PLATFORM
            if hasattr(f, "_m_target_platform"):
                f._m_target_platform = WINDOWS_PLATFORM
            if hasattr(f, "mark_changed"):
                f.mark_changed()
            files += 1

    changed = 0
    if textures:
        for obj in env.objects:
            if obj.type.name != "Texture2D":
                continue
            tex = obj.read()
            if tex.m_TextureFormat in MOBILE_FORMATS:
                image = tex.image.convert("RGBA")
                tex.set_image(image, target_format=RGBA32)
                # read() returns a detached Python object. save_typetree
                # serializes it back into the ObjectReader and marks the file
                # changed; without it BundleFile.save() writes the old ASTC data.
                obj.save_typetree(tex)
                changed += 1

    # Environment.save() writes loose files into a directory; BundleFile.save()
    # is the one that returns a complete UnityFS bundle.
    payload = env.file.save(packer="none")
    dest = out_path(name, out)
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_bytes(pjsk_bundle.encrypt_bytes(payload))
    return f"OK {name} platform={files} textures={changed}", files, changed


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--bundle", action="append", default=[], help="bundle name (repeatable)")
    ap.add_argument("--song", action="append", default=[],
                    help="add the bundle set for one 3D MV song (repeatable)")
    ap.add_argument("--out", type=Path, default=DEFAULT_OUT)
    ap.add_argument("--no-textures", action="store_true", help="only patch the target platform")
    args = ap.parse_args(argv)

    names = list(args.bundle)
    for song in args.song:
        names.extend(song_bundles(song))
    names = list(dict.fromkeys(names))
    # Character bundles are offered as a candidate list (the store holds one body
    # variant per character, not four), so drop the ones this store never got
    # instead of printing a MISSING line for each.
    names = [n for n in names
             if not n.startswith("live_pv/model/characterv2/") or source_path(n).exists()]
    if not names:
        ap.error("give --bundle or --song")

    total_files = total_tex = 0
    for name in names:
        line, files, tex = convert(name, args.out, not args.no_textures)
        total_files += files
        total_tex += tex
        print(line, flush=True)
    print(f"converted {len(names)} bundle(s), {total_files} serialized files, {total_tex} textures")
    print(f"store: {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
