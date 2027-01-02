"""Locate MV metadata in an existing store or on an explicitly selected Android device.

Read only the public bundle index and file lengths. Never read a bundle or the
master archive. Optionally join a matching, plain text master export to the local
catalog without changing the base catalog, asset manifest or any payloads.
"""
from __future__ import annotations

import argparse
import json
import math
import re
import time
from collections import defaultdict
from pathlib import Path, PurePosixPath

from generated.pjsekai_types import AssetBundleElement, MasterDataConstants
from src.core.config import load_game_config
from src.game.pjsekai import ManifestParser, resolve_store_relpath
from tools.export_viewer_data import load_table, validate_setup
from tools.sync_store import _adb, _adb_exe, device_paths


def positive(value):
    return type(value) is int and 0 < value <= 99_999_999


def keyed(rows, key):
    result = {}
    for row in rows:
        value = row[key]
        if not positive(value) or value in result:
            raise ValueError(f"Invalid or duplicate {key}: {value!r}")
        result[value] = row
    return result


def grouped(rows):
    result = defaultdict(list)
    for row in rows:
        result[row['musicId']].append(row)
    return result


def relative(entry):
    # The parser has checked these fields against the configured store addressing.
    if not all(re.fullmatch('[0-9a-f]+', part) for part in (entry.cacheDirectoryName, entry.cacheFileName)):
        raise ValueError('Unsafe cache address')
    return PurePosixPath(entry.cacheDirectoryName, entry.cacheFileName)


def related(templates, bundles, mid, setup=None):
    """Use the manifest's actual timeline kinds, not a fixed number of tracks."""
    prefix = templates['timeline'].format(music_id=mid, kind='')
    names = {templates['mv_data'].format(music_id=mid)}
    names.update(k for k in bundles if k.startswith(prefix))
    for key in ('stage_decoration', 'camera_decoration', 'mesh_flare_para_textures', 'stage_override_texture'):
        name = templates[key].format(id=mid)
        if name in bundles:
            names.add(name)
    if setup is not None:
        validate_setup(setup, mid)
        if setup.get('stageId') and not setup.get('skipBaseStageLoad') and not setup.get('inheritStage'):
            names.add(templates['stage'].format(stage_id=setup['stageId']))
        for key in ('stageDecorationIds', 'additionalStageDecorationIds'):
            names.update(templates['stage_decoration'].format(id=n) for n in setup.get(key, []) if n)
        if setup.get('hasCameraDecoration'):
            names.add(templates['camera_decoration'].format(id=mid))
        for child in setup.get('cutinInfo', {}).get('ChildIds', []):
            names.update(related(templates, bundles, child))
    return sorted(names)


def matches_size(size, entry, prefix):
    return entry.fileSize > 0 and size in (entry.fileSize, entry.fileSize + prefix)


def local_roots(cfg, manifest_path=None):
    """Return configured local stores, preserving primary-before-fallback order."""
    roots = []
    for root in ((manifest_path.parent if manifest_path is not None else None),
                 getattr(cfg, 'store_root', None), getattr(cfg, 'desktop_store_root', None)):
        if root is not None:
            root = Path(root).resolve()
            if root not in roots:
                roots.append(root)
    return roots


def local_file(cfg, entry, manifest_path=None):
    """Find a local raw/desktop file without reading its payload."""
    rel = relative(entry)
    for root in local_roots(cfg, manifest_path):
        path = root / Path(*rel.parts)
        if path.is_file():
            return path
    return None


def local_timelines(cfg, info, mid, manifest_path=None):
    fmt = cfg.raw['bundles']['templates']['timeline']
    for kind in ('camera', 'character'):
        entry = info.bundles.get(fmt.format(music_id=mid, kind=kind))
        if entry is None:
            return False
        path = local_file(cfg, entry, manifest_path)
        if path is None or not matches_size(path.stat().st_size, entry, cfg.raw['formats']['bundle_container']['prefix_size']):
            return False
    return True


def merge_local_index(cfg, info, manifest_path=None):
    """Merge an additive local logical index into a parsed manifest.

    The sidecar contains only names, advertised sizes and dependency names.  It
    is accepted only for the same manifest version, only when its actual file
    exists at the configured hashed path with the expected container size, and
    only in dependency-first order.  The base manifest always wins duplicates.
    """
    candidates = []
    for root in local_roots(cfg, manifest_path):
        candidate = root / 'prosek' / 'mv_local_index.json'
        if candidate.is_file() and candidate not in candidates:
            candidates.append(candidate)
    if not candidates:
        return 0, 0
    path = None
    doc = None
    rejected = []
    for candidate in candidates:
        try:
            current = json.loads(candidate.read_text(encoding='utf8'))
        except (OSError, ValueError) as exc:
            rejected.append(f'{candidate}: {exc}')
            continue
        if isinstance(current, dict) and current.get('baseVersion') == info.version and isinstance(current.get('bundles'), list):
            path, doc = candidate, current
            break
        rejected.append(f'{candidate}: incompatible baseVersion')
    if path is None:
        raise ValueError('No compatible local MV index: ' + '; '.join(rejected))
    assert doc is not None
    if len(doc['bundles']) > 4096:
        raise ValueError(f'Local MV index is too large: {path}')
    accepted = set(info.bundles)
    additions = 0
    edges = 0
    prefix = cfg.raw['formats']['bundle_container']['prefix_size']
    for row in doc['bundles']:
        if not isinstance(row, dict):
            continue
        name = row.get('name')
        size = row.get('size')
        deps = row.get('deps') or []
        if (not isinstance(name, str) or not re.fullmatch(
                r'(?:live_pv/(?:mv_data/[0-9]{4,8}|timeline/[0-9]{4,8}/(?:camera|character|cutin|effect|light|penlight|stage)|model/(?:stage|stage_decoration|stage_override_texture|camera_decoration|mesh_flare_para/textures|height_fog|music_item|penlight)/[0-9]{4,8})|streaming_live/model/stage_object/[a-z0-9_]+)', name)
                or not isinstance(size, int) or size <= 0 or not isinstance(deps, list)
                or len(name) > 160 or len(deps) > 256 or name in accepted):
            continue
        if not all(isinstance(dep, str) and dep in accepted for dep in deps):
            continue
        directory, filename = resolve_store_relpath(name, cfg)
        entry = AssetBundleElement(bundleName=name, cacheDirectoryName=directory,
                                   cacheFileName=filename, fileSize=size,
                                   dependencies=list(deps))
        path_on_disk = local_file(cfg, entry, manifest_path)
        if path_on_disk is None or not matches_size(path_on_disk.stat().st_size, entry, prefix):
            continue
        info.bundles[name] = entry
        accepted.add(name)
        additions += 1
        edges += len(deps)
    return additions, edges


def song_supplement(cfg, info, folder, catalog, now_ms, manifest_path=None):
    """Only add published, independently identified 3D rows for locally present track pairs."""
    versions = json.loads((folder / 'versions.json').read_text(encoding='utf8'))
    if versions.get('assetVersion') != info.version or not versions.get('dataVersion'):
        raise ValueError('Table export does not match the asset manifest')
    tables = {key: load_table(folder, key) for key in ('musics', 'musicArtists', 'musicVideoCharacters', 'musicCategories', 'musicVocals')}
    if not all(isinstance(v, list) and v for v in tables.values()):
        raise ValueError('Incomplete master export')
    base = keyed(catalog['songs'], 'id')
    music = keyed(tables['musics'], 'id')
    artists = keyed(tables['musicArtists'], 'id')
    videos = grouped(tables['musicVideoCharacters'])
    vocals = grouped(tables['musicVocals'])
    mv = {r['musicId'] for r in tables['musicCategories'] if r['musicCategoryName'] == 'mv'}
    tmpl = cfg.raw['bundles']['templates']
    songs = []
    for mid in sorted(mv.difference(base)):
        row = music.get(mid)
        if not row or not 0 < row.get('publishedAt', 0) <= now_ms or not local_timelines(cfg, info, mid, manifest_path):
            continue
        jacket = row['assetbundleName']
        if tmpl['jacket'].format(assetbundle_name=jacket) not in info.bundles:
            raise ValueError(f'Jacket missing from source manifest for {mid}')
        slots = keyed(videos[mid], 'seq')
        cast = [slots[i]['gameCharacterUnitId'] for i in sorted(slots)]
        voices = sorted(keyed(vocals[mid], 'id').values(), key=lambda v: v['seq'])
        artist = artists[row['creatorArtistId']]['name']
        if (not cast or len(cast) > 128 or not all(map(positive, cast)) or not voices or not artist or not row['title']
                or not positive(row['releaseConditionId']) or not math.isfinite(row['fillerSec']) or row['fillerSec'] <= 0):
            raise ValueError(f'Incomplete song metadata for {mid}')
        if not any(tmpl['music_short'].format(assetbundle_name=v['assetbundleName']) in info.bundles for v in voices):
            raise ValueError(f'No matching vocal metadata for {mid}')
        songs.append(dict(id=mid, title=row['title'], artist=artist, pronunciation=row['pronunciation'],
                          releaseConditionId=row['releaseConditionId'], fillerSec=row['fillerSec'], jacket=jacket,
                          mvCharacters=cast, vocals=[dict(id=v['id'], type=v['musicVocalType'],
                                                        assetbundleName=v['assetbundleName']) for v in voices]))
    return dict(version=1, baseSource=catalog['source'], assetVersion=info.version,
                dataVersion=versions['dataVersion'], songs=songs)


def write_supplement(path, doc):
    if not doc['songs']:
        return
    if path.exists():
        if json.loads(path.read_bytes()) == doc:
            return
        raise FileExistsError(f'Review the existing supplement before replacing it: {path}')
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open('x', encoding='utf8') as stream:
        json.dump(doc, stream, ensure_ascii=False, indent=2, allow_nan=False)
        stream.write('\n')


def main():
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument('ids', nargs='*', type=int, help='Song or child setup IDs to locate')
    source = ap.add_mutually_exclusive_group()
    source.add_argument('--serial', help='Read the public index of this connected device')
    source.add_argument('--manifest', type=Path, help='Existing local index in a data directory')
    ap.add_argument('--adb', default=_adb_exe(cfg))
    ap.add_argument('--tables', type=Path, help='Plain master JSON directory for a metadata-only preview')
    ap.add_argument('--write-songs', action='store_true', help='Create a new local song supplement, never replace one')
    args = ap.parse_args()
    if any(not positive(i) for i in args.ids) or args.write_songs and not args.tables:
        ap.error('Provide positive IDs and --tables with --write-songs')
    filename = cfg.raw['formats']['manifest']['filename']
    if args.serial:
        store, master = device_paths(cfg)
        def device(*cmd):
            result = _adb(args.serial, *map(str, cmd), adb_bin=args.adb, timeout=35)
            result.check_returncode()
            return result.stdout
        path = store / filename
        raw = device('exec-out', 'cat', path)
        archive = master / MasterDataConstants.temp
        print('Master archive (stat only):', archive, int(device('shell', 'stat', '-c', '%s', archive)))
    else:
        path = args.manifest or cfg.store_root / filename
        store = path.parent
        raw = path.read_bytes()
    info = ManifestParser(cfg).parse_bytes(raw, source=path)
    local_added, local_edges = (merge_local_index(cfg, info, path) if not args.serial else (0, 0))
    if local_added:
        print('Local logical index:', local_added, 'additions,', local_edges, 'dependency links')
    catalog = json.loads(cfg.resolve_path(cfg.raw['paths']['viewer_data_json']).read_bytes())
    base = keyed(catalog['songs'], 'id')
    print('Bundle index:', path, 'assetVersion:', info.version, 'entries:', len(info.bundles))
    tmpl = cfg.raw['bundles']['templates']
    conditions = grouped(load_table(cfg.master_dir, 'another3dmvCutIns'))
    names = set()
    for mid in args.ids:
        file = cfg.resolve_path(cfg.raw['paths']['mv_data_dir']) / f'{mid:04d}.json'
        doc = json.loads(file.read_bytes()) if file.is_file() else None
        matched = related(tmpl, info.bundles, mid, doc)
        names.update(matched)
        prefix = tmpl['timeline'].format(music_id=mid, kind='')
        print(f'{mid:04d}:', base.get(mid, {}).get('title', 'no base song row'),
              'setup JSON:', file if doc else 'absent', 'timeline kinds:',
              [name[len(prefix):] for name in matched if name.startswith(prefix)] or 'none',
              'cut-in master slots:', [(r['cutInNo'], r['cardId']) for r in conditions[mid]])
    locations = {n: store / relative(info.bundles[n]) for n in sorted(names) if n in info.bundles}
    sizes = {}
    if args.serial:
        files = list(locations.values())
        for start in range(0, len(files), 32):
            out = device('shell', 'stat', '-c', '%s:%n', *files[start:start+32])
            for line in out.decode().splitlines():
                size, _, name = line.partition(':')
                if size.isdecimal():
                    sizes[name] = int(size)
    else:
        sizes = {str(p): p.stat().st_size for p in locations.values() if p.is_file()}
    for name in sorted(names):
        if name not in locations:
            print(name, 'NOT INDEXED')
            continue
        entry = info.bundles[name]
        p = locations[name]
        size = sizes.get(str(p))
        status = 'OK' if matches_size(size, entry, cfg.raw['formats']['bundle_container']['prefix_size']) else 'MISSING' if size is None else 'MISMATCH'
        rel = relative(entry)
        local = [tag for tag, directory in [('raw', cfg.store_root), ('desktop', cfg.desktop_store_root)] if (directory / rel).is_file()]
        print(name, '=>', rel, 'stored:', size, 'declared:', entry.fileSize, status, 'local:', ','.join(local) or 'absent', 'deps:', len(entry.dependencies))
    if args.tables:
        doc = song_supplement(cfg, info, args.tables, catalog, int(time.time() * 1000), path)
        print('Matching new songs:', [(s['id'], s['title']) for s in doc['songs']])
        if args.write_songs and doc['songs']:
            dest = cfg.store_root / 'prosek' / 'mv_local_songs.json'
            write_supplement(dest, doc)
            print('Verified song supplement:', dest)


if __name__ == '__main__':
    main()
