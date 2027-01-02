#!/usr/bin/env python3
"""Join local 3D costume metadata to the viewer manifest; never open a model bundle."""
from __future__ import annotations

import argparse
import json
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def export_wardrobe(master_dir: Path, output_dir: Path) -> Path | None:
    master_dir, output_dir = Path(master_dir), Path(output_dir)
    tables = ('gameCharacters', 'costume3ds', 'costume3dModels', 'costume3dModelNotAvailablePatterns')
    files = [master_dir / (name + '.json') for name in tables]
    files += [output_dir / 'songs.json', output_dir / 'manifest_index.json']
    if not all(path.is_file() for path in files):
        return None
    characters, costumes, pages, excluded, songs, manifest = (
        json.loads(path.read_text(encoding='utf-8')) for path in files
    )
    units = {(row['gameCharacterId'], row['unit']): row['id'] for row in songs['characterUnits']}
    rigs = {row['id']: row['figure'] + ('_' + row['breastSize'] if row['figure'] == 'ladies' else '')
            for row in characters}
    by_id = {c['id']: c for c in costumes}
    available = {row['name'] for row in manifest['bundles'] if row.get('cached')}
    prefix = 'live_pv/model/characterv2/'
    denied = defaultdict(set)
    for row in excluded:
        denied[row['headCostume3dId'], row['unit']].add(row['hairCostume3dId'])
    models = [m for page in pages for m in (page if isinstance(page, list) else [page])
              if m.get('assetbundleName') and not m.get('colorAssetbundleName') and m['costume3dId'] in by_id]
    # A face prefab may include the head and hair. With no individually available
    # hair replacement, exclude accessories forbidden on the unit's default hair.
    defaults = {(by_id[m['costume3dId']]['characterId'], m['unit']): m['costume3dId'] for m in models
                if by_id[m['costume3dId']]['partType'] == 'hair' and m['assetbundleName'].endswith('/0000')}
    rows = defaultdict(set)
    for model in models:
        costume = by_id[model['costume3dId']]
        cid, unit = costume['characterId'], model['unit']
        owner = units.get((cid, unit))
        if not owner or cid not in rigs:
            continue
        part, spec = costume['partType'], model['assetbundleName']
        if part == 'body':
            spec += '/' + rigs[cid]
            if prefix + 'body/' + spec not in available:
                continue
        elif part == 'hair' or model.get('headCostume3dAssetbundleType') == 'head_and_hair':
            part = 'face'
            if prefix + 'face/' + spec not in available:
                continue
        elif part == 'head':
            if not any(base + 'head_optional/' + spec in available for base in (prefix, 'live_pv/model/character/')):
                continue
            if defaults.get((cid, unit)) in denied.get((costume['id'], unit), ()):
                continue
        else:
            continue
        rows[part, spec, costume['name']].add(owner)
    if not rows:
        return None
    data = {'version': 1, 'items': [dict(part=part, spec=spec, name=name, owners=sorted(ids))
                                    for (part, spec, name), ids in sorted(rows.items())]}
    path = output_dir / 'wardrobe.json'
    path.write_text(json.dumps(data, ensure_ascii=False, separators=(',', ':')), encoding='utf-8')
    return path


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--master-dir', type=Path, default=ROOT / 'catalog/master')
    parser.add_argument('--output-dir', type=Path, default=ROOT / 'viewer/ProSekViewer/Assets/StreamingAssets/prosek')
    args = parser.parse_args()
    result = export_wardrobe(args.master_dir, args.output_dir)
    print(f'Wrote {result}' if result else 'Skipped: missing local viewer or wardrobe metadata')
