"""Export every downloaded `live_pv/mv_data/{id}` bundle to JSON.

The MV data bundle holds one MonoBehaviour describing the whole MV: the stage it
performs on, the characters and their costume overrides, the camera behaviour and
the post-effect switches. Unity cannot deserialize that MonoBehaviour at runtime
because its script lives in the game assembly, so the data is lifted out here and
shipped to the viewer as JSON instead.

Usage:
    python tools/export_mv_data.py            # export everything on disk
    python tools/export_mv_data.py --id 1     # one song
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import pjsk_inspect as inspect  # noqa: E402

STORE = Path("cache/data")
OUT = Path("catalog/mv_data")


def mv_bundle_ids():
    """Song ids whose mv_data bundle is present in the local store."""
    doc = json.load(open("catalog/bundle_manifest.json", encoding="utf-8"))
    ids = []
    for name in doc["bundles"]:
        if name.startswith("live_pv/mv_data/"):
            tail = name[len("live_pv/mv_data/"):]
            if tail.isdigit():
                ids.append(int(tail))
    return sorted(ids)


def read_mv(bundle_name):
    """Pull the first MonoBehaviour out of an mv_data bundle."""
    _path, env = inspect.load(bundle_name, STORE)
    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        tree = obj.read_typetree()
        if "characterInfos" in tree:
            return tree
    return None


def simplify(tree):
    """Keep the fields the viewer uses, drop Unity's serialization noise."""
    characters = []
    for info in tree.get("characterInfos") or []:
        characters.append({
            "id": info.get("id"),
            "headOptional": info.get("headOptional") or "",
            "face": info.get("face") or "",
            "body": info.get("body") or "",
            "colorVariation": info.get("colorVariation") or "",
            "prefabType": info.get("prefabType", 0),
            "isHeelOffset": info.get("isHeelOffset", 0),
            "defaultHeelOffset": info.get("defaultHeelOffset", 0.0),
        })

    stage = tree.get("stageInfo") or {}
    camera = tree.get("cameraInfo") or {}
    return {
        "id": tree.get("id"),
        "name": tree.get("name"),
        "characters": characters,
        "stageId": stage.get("id", 0),
        "penlightId": (stage.get("penlightInfo") or {}).get("id", 0),
        "enableLensFlare": bool(stage.get("enableLensFlare", 0)),
        "enableHeightFog": bool(stage.get("enableHeightFog", 0)),
        "enablePlanarReflection": bool(stage.get("enablePlanarReflection", 0)),
        "useSubCamera": bool(camera.get("useSubCamera", 0)),
        "subCameraWidth": camera.get("subCameraCustomWidth", 0),
        "subCameraHeight": camera.get("subCameraCustomHeight", 0),
    }


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--id", type=int, default=None, help="export a single song id")
    args = ap.parse_args()

    OUT.mkdir(parents=True, exist_ok=True)
    ids = [args.id] if args.id is not None else mv_bundle_ids()
    if not ids:
        print("no mv_data bundles in the store")
        return 1

    written = 0
    for song_id in ids:
        bundle = "live_pv/mv_data/%04d" % song_id
        try:
            tree = read_mv(bundle)
        except FileNotFoundError:
            print("  %s: not on disk" % bundle)
            continue
        except Exception as exc:  # a single bad bundle must not stop the export
            print("  %s: %s" % (bundle, exc))
            continue
        if tree is None:
            print("  %s: no mv MonoBehaviour" % bundle)
            continue

        data = simplify(tree)
        target = OUT / ("%04d.json" % song_id)
        with open(target, "w", encoding="utf-8") as handle:
            json.dump(data, handle, ensure_ascii=False, indent=1)
        written += 1
        print("  %s: stage %d, %d character(s) -> %s"
              % (bundle, data["stageId"], len(data["characters"]), target.name))

    print("wrote %d mv data file(s)" % written)
    return 0


if __name__ == "__main__":
    sys.exit(main())
