"""Schema snapshot & binary format signal diffing for client update handling (`PLAN.md` §7)."""

from __future__ import annotations

import struct
from pathlib import Path
from typing import Any

import msgpack

from src.core.config import GameConfig

# Mapping of dump types / signal prefixes to format specs and parser implementations
TYPE_IMPACT_RULES: list[tuple[str, str, list[str]]] = [
    ("AssetBundleManager", "bundle_container", ["BundleContainerCodec", "PjskCrypto"]),
    ("Sekai.AssetBundleManager", "bundle_container", ["BundleContainerCodec", "PjskCrypto"]),
    ("Sekai.AssetBundleStream", "bundle_container", ["BundleContainerCodec", "PjskCrypto"]),
    ("Sekai.AssetBundleInfo", "manifest_assetbundleinfo", ["ManifestParser", "LazyCatalog"]),
    ("Sekai.AssetBundleElement", "manifest_assetbundleinfo", ["ManifestParser", "LazyCatalog"]),
    ("Sekai.AssetBundleNames", "manifest_assetbundleinfo", ["UnityAssetParser", "PjskPaths"]),
    ("Sekai.Sandbox.EditorAssetBundleNames", "manifest_assetbundleinfo", ["UnityAssetParser", "PjskPaths"]),
    ("Sekai.MasterDataManager", "master_data", ["MasterDataCodec", "PjskMaster"]),
    ("CP.FastAESCrypt", "master_data", ["MasterDataCodec"]),
    ("LiveEffect", "animations_and_timelines", ["UnityAssetParser", "LivePvPlayer"]),
    ("Sekai.SekaiAmbientLight", "animations_and_timelines", ["LivePvPlayer"]),
    ("Sekai.SekaiDirectionalLight", "animations_and_timelines", ["LivePvPlayer"]),
    ("Sekai.Core.SekaiCharacter", "models_and_skeletons", ["UnityAssetParser", "CharacterPlayer"]),
]

SIGNAL_IMPACT_RULES: list[tuple[str, str, list[str]]] = [
    ("container.", "bundle_container", ["BundleContainerCodec", "PjskCrypto", "PjskStore"]),
    ("unityfs.", "bundle_container", ["BundleContainerCodec", "UnityAssetParser"]),
    ("manifest.", "manifest_assetbundleinfo", ["ManifestParser", "LazyCatalog"]),
    ("master_data.", "master_data", ["MasterDataCodec"]),
]


def diff_schema_snapshots(old_snap: dict[str, Any], new_snap: dict[str, Any]) -> dict[str, Any]:
    """Compute structural diff between two `schema_snapshot.json` documents."""
    old_types: dict[str, dict[str, Any]] = old_snap.get("target_types", {})
    new_types: dict[str, dict[str, Any]] = new_snap.get("target_types", {})

    old_names = set(old_types)
    new_names = set(new_types)
    added_types = sorted(new_names - old_names)
    removed_types = sorted(old_names - new_names)

    type_diffs: dict[str, dict[str, Any]] = {}
    totals = {
        "added_types": len(added_types),
        "removed_types": len(removed_types),
        "added_fields": 0,
        "removed_fields": 0,
        "renamed_fields": 0,
        "retyped_fields": 0,
        "offset_changed_fields": 0,
        "key_changed_fields": 0,
        "enum_changes": 0,
        "constant_changes": 0,
    }

    for tname in sorted(old_names & new_names):
        ot = old_types[tname]
        nt = new_types[tname]
        tdiff: dict[str, Any] = {}

        if ot.get("kind") != nt.get("kind"):
            tdiff["kind_changed"] = {"old": ot.get("kind"), "new": nt.get("kind")}

        # 1. Fields diff (added, removed, renamed, retyped, offset changed, msgpack key changed)
        old_fields = {str(f["name"]): f for f in ot.get("fields", ())}
        new_fields = {str(f["name"]): f for f in nt.get("fields", ())}
        common_fnames = sorted(set(old_fields) & set(new_fields))

        retyped: list[dict[str, Any]] = []
        offset_changed: list[dict[str, Any]] = []
        key_changed: list[dict[str, Any]] = []
        for fname in common_fnames:
            of = old_fields[fname]
            nf = new_fields[fname]
            if of.get("type") != nf.get("type"):
                retyped.append(
                    {
                        "field": fname,
                        "old_type": of.get("type"),
                        "new_type": nf.get("type"),
                        "old_offset": of.get("offset"),
                        "new_offset": nf.get("offset"),
                    }
                )
            if of.get("offset") != nf.get("offset"):
                offset_changed.append(
                    {
                        "field": fname,
                        "type": nf.get("type"),
                        "old_offset": of.get("offset"),
                        "new_offset": nf.get("offset"),
                    }
                )
            if of.get("msgpack_key") != nf.get("msgpack_key"):
                key_changed.append(
                    {
                        "field": fname,
                        "old_key": of.get("msgpack_key"),
                        "new_key": nf.get("msgpack_key"),
                    }
                )

        only_old = {k: old_fields[k] for k in sorted(set(old_fields) - set(new_fields))}
        only_new = {k: new_fields[k] for k in sorted(set(new_fields) - set(old_fields))}

        # Pair removed+added fields sharing identical non-null (offset, type, is_static) as renames
        renamed: list[dict[str, Any]] = []
        matched_new: set[str] = set()
        matched_old: set[str] = set()
        for oname, of in only_old.items():
            o_off = of.get("offset")
            if not o_off:
                continue
            for nname, nf in only_new.items():
                if nname in matched_new:
                    continue
                if (
                    nf.get("offset") == o_off
                    and nf.get("type") == of.get("type")
                    and bool(nf.get("is_static")) == bool(of.get("is_static"))
                ):
                    renamed.append(
                        {
                            "old_name": oname,
                            "new_name": nname,
                            "type": nf.get("type"),
                            "offset": o_off,
                        }
                    )
                    matched_old.add(oname)
                    matched_new.add(nname)
                    break

        added_f = [only_new[k] for k in sorted(only_new) if k not in matched_new]
        removed_f = [only_old[k] for k in sorted(only_old) if k not in matched_old]

        if added_f:
            tdiff["added_fields"] = added_f
            totals["added_fields"] += len(added_f)
        if removed_f:
            tdiff["removed_fields"] = removed_f
            totals["removed_fields"] += len(removed_f)
        if renamed:
            tdiff["renamed_fields"] = renamed
            totals["renamed_fields"] += len(renamed)
        if retyped:
            tdiff["retyped_fields"] = retyped
            totals["retyped_fields"] += len(retyped)
        if offset_changed:
            tdiff["offset_changed_fields"] = offset_changed
            totals["offset_changed_fields"] += len(offset_changed)
        if key_changed:
            tdiff["msgpack_key_changed_fields"] = key_changed
            totals["key_changed_fields"] += len(key_changed)

        # 2. Enum members diff
        old_enums = {str(e["name"]): e["value"] for e in ot.get("enum_members", ())}
        new_enums = {str(e["name"]): e["value"] for e in nt.get("enum_members", ())}
        enum_added = {k: new_enums[k] for k in sorted(set(new_enums) - set(old_enums))}
        enum_removed = {k: old_enums[k] for k in sorted(set(old_enums) - set(new_enums))}
        enum_changed = {
            k: {"old": old_enums[k], "new": new_enums[k]}
            for k in sorted(set(old_enums) & set(new_enums))
            if old_enums[k] != new_enums[k]
        }
        if enum_added or enum_removed or enum_changed:
            tdiff["enum_changes"] = {
                "added": enum_added,
                "removed": enum_removed,
                "changed": enum_changed,
            }
            totals["enum_changes"] += len(enum_added) + len(enum_removed) + len(enum_changed)

        # 3. Constants diff
        old_consts = {str(c["name"]): c["value"] for c in ot.get("constants", ())}
        new_consts = {str(c["name"]): c["value"] for c in nt.get("constants", ())}
        const_added = {k: new_consts[k] for k in sorted(set(new_consts) - set(old_consts))}
        const_removed = {k: old_consts[k] for k in sorted(set(old_consts) - set(new_consts))}
        const_changed = {
            k: {"old": old_consts[k], "new": new_consts[k]}
            for k in sorted(set(old_consts) & set(new_consts))
            if old_consts[k] != new_consts[k]
        }
        if const_added or const_removed or const_changed:
            tdiff["constant_changes"] = {
                "added": const_added,
                "removed": const_removed,
                "changed": const_changed,
            }
            totals["constant_changes"] += len(const_added) + len(const_removed) + len(const_changed)

        if tdiff:
            type_diffs[tname] = tdiff

    has_changes = bool(added_types or removed_types or type_diffs)
    return {
        "old_version": old_snap.get("pinned_version"),
        "new_version": new_snap.get("pinned_version"),
        "old_dump_sha256": old_snap.get("source_dump_sha256"),
        "new_dump_sha256": new_snap.get("source_dump_sha256"),
        "has_changes": has_changes,
        "totals": totals,
        "added_types": added_types,
        "removed_types": removed_types,
        "modified_types": type_diffs,
    }


def _read_cstring(buf: bytes, pos: int) -> tuple[str, int]:
    end = buf.find(b"\x00", pos)
    if end < 0:
        return "", len(buf)
    return buf[pos:end].decode("ascii", errors="backslashreplace"), end + 1


def extract_format_signals(
    cfg: GameConfig,
    *,
    schema_snap: dict[str, Any],
    manifest_path: Path | None = None,
    sample_bundle_path: Path | None = None,
) -> dict[str, Any]:
    """Extract empirical binary & dump format signals for comparison across game versions."""
    signals: dict[str, Any] = {}
    ttypes = schema_snap.get("target_types", {})

    # 1. Container signals from dump constants
    ab_mgr = ttypes.get("Sekai.AssetBundleManager") or ttypes.get("AssetBundleManager") or {}
    ab_consts = {str(c["name"]): c["value"] for c in ab_mgr.get("constants", ())}
    for cname in ("CRYPT_HEADER_SIZE", "CRYPT_INVERSE_BIT_ON", "CRYPT_INVERSE_BIT_OFF", "CRYPT_BUFFER_SIZE"):
        if cname in ab_consts:
            signals[f"container.{cname}"] = ab_consts[cname]

    master_mgr = ttypes.get("Sekai.MasterDataManager", {})
    m_consts = {str(c["name"]): c["value"] for c in master_mgr.get("constants", ())}
    for cname in ("temp", "VERSION_DATA_NAME", "snippetPath"):
        if cname in m_consts:
            signals[f"master_data.{cname}"] = m_consts[cname]

    # 2. Manifest signals from AssetBundleInfo MessagePack
    if manifest_path is not None and manifest_path.is_file():
        raw_m = manifest_path.read_bytes()
        doc = msgpack.unpackb(raw_m, raw=False, strict_map_key=False)
        if isinstance(doc, dict):
            signals["manifest.top_keys"] = sorted(str(k) for k in doc.keys())
            bmap = doc.get("bundles")
            if isinstance(bmap, dict) and bmap:
                first_elem = next(iter(bmap.values()))
                if isinstance(first_elem, dict):
                    signals["manifest.element_keys"] = sorted(str(k) for k in first_elem.keys())
                elif isinstance(first_elem, (list, tuple)):
                    signals["manifest.element_arity"] = len(first_elem)

    # 3. Sample bundle binary container + inner UnityFS header signals
    if sample_bundle_path is not None and sample_bundle_path.is_file():
        raw_b = sample_bundle_path.read_bytes()[:512]
        bc = cfg.raw["formats"]["bundle_container"]
        hdr_sz = int(ab_consts.get("CRYPT_HEADER_SIZE", bc["prefix_size"]))
        prot_sz = int(ab_consts.get("CRYPT_BUFFER_SIZE", bc["protected_bytes"]))
        inv_on = int(ab_consts.get("CRYPT_INVERSE_BIT_ON", bc["header_value_le"]))
        grp_sz = int(bc["xor_group_size"])
        grp_act = int(bc["xor_group_active"])
        mask = int(bc["xor_mask"])

        if len(raw_b) > hdr_sz + 32:
            flags_le = struct.unpack_from("<I", raw_b, 0)[0]
            signals["container.sample_header_flags_hex"] = f"0x{flags_le:08X}"
            inner = bytearray(raw_b[hdr_sz:])
            if flags_le == inv_on:
                for idx in range(min(prot_sz, len(inner))):
                    if (idx % grp_sz) < grp_act:
                        inner[idx] ^= mask
            inner_bytes = bytes(inner)
            magic_str, pos = _read_cstring(inner_bytes, 0)
            signals["unityfs.magic"] = magic_str
            if magic_str == "UnityFS" and pos + 20 <= len(inner_bytes):
                fmt_ver = struct.unpack_from(">I", inner_bytes, pos)[0]
                pos += 4
                u_player, pos = _read_cstring(inner_bytes, pos)
                u_rev, pos = _read_cstring(inner_bytes, pos)
                signals["unityfs.format_version"] = fmt_ver
                signals["unityfs.player_version"] = u_player
                signals["unityfs.engine_revision"] = u_rev
                if pos + 16 <= len(inner_bytes):
                    archive_flags = struct.unpack_from(">I", inner_bytes, pos + 16)[0]
                    signals["unityfs.compression_mode"] = archive_flags & 0x3F

    return signals


def diff_format_signals(old_signals: dict[str, Any], new_signals: dict[str, Any]) -> list[dict[str, Any]]:
    """Compare baseline and candidate format signal dictionaries."""
    diffs: list[dict[str, Any]] = []
    all_keys = sorted(set(old_signals) | set(new_signals))
    for key in all_keys:
        if key not in old_signals:
            diffs.append({"signal": key, "old": None, "new": new_signals[key], "breaking": False})
        elif key not in new_signals:
            diffs.append({"signal": key, "old": old_signals[key], "new": None, "breaking": True})
        elif old_signals[key] != new_signals[key]:
            # Container/UnityFS/Manifest structural key changes are breaking for existing parsers
            is_breaking = key.startswith(("container.", "unityfs.", "manifest.top_keys", "manifest.element_"))
            diffs.append({"signal": key, "old": old_signals[key], "new": new_signals[key], "breaking": is_breaking})
    return diffs


def map_impacted_formats_and_parsers(
    schema_diff: dict[str, Any],
    signal_diffs: list[dict[str, Any]],
) -> dict[str, Any]:
    """Identify which documented formats (`docs/formats/*.md`) and parser classes are affected."""
    formats: set[str] = set()
    parsers: set[str] = set()
    breaking_reasons: list[str] = []

    touched_types = (
        set(schema_diff.get("added_types", ()))
        | set(schema_diff.get("removed_types", ()))
        | set(schema_diff.get("modified_types", {}).keys())
    )

    for tname in sorted(touched_types):
        for prefix, fmt, cls_list in TYPE_IMPACT_RULES:
            if tname == prefix or tname.startswith(prefix):
                formats.add(fmt)
                parsers.update(cls_list)

        td = schema_diff.get("modified_types", {}).get(tname, {})
        if tname in schema_diff.get("removed_types", ()):
            breaking_reasons.append(f"Removed target type `{tname}`")
        if td.get("removed_fields"):
            breaking_reasons.append(f"Removed field(s) on `{tname}`")
        if td.get("renamed_fields"):
            breaking_reasons.append(f"Renamed field(s) on `{tname}`")
        if td.get("retyped_fields"):
            breaking_reasons.append(f"Retyped field(s) on `{tname}`")
        if td.get("msgpack_key_changed_fields"):
            breaking_reasons.append(f"Changed MessagePack `[Key]` index on `{tname}`")
        if td.get("constant_changes", {}).get("changed") or td.get("constant_changes", {}).get("removed"):
            breaking_reasons.append(f"Changed/removed protocol constant on `{tname}`")

    for sdiff in signal_diffs:
        sig = str(sdiff["signal"])
        for prefix, fmt, cls_list in SIGNAL_IMPACT_RULES:
            if sig.startswith(prefix):
                formats.add(fmt)
                parsers.update(cls_list)
        if sdiff.get("breaking"):
            breaking_reasons.append(f"Breaking format signal `{sig}`: `{sdiff['old']}` -> `{sdiff['new']}`")

    severity = "breaking" if breaking_reasons else ("compatible" if (formats or parsers or schema_diff.get("has_changes")) else "none")
    return {
        "severity": severity,
        "has_breaking_changes": bool(breaking_reasons),
        "impacted_formats": sorted(formats),
        "impacted_parsers": sorted(parsers),
        "breaking_reasons": breaking_reasons,
    }
