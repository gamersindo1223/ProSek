#!/usr/bin/env python3
"""Client update detection, isolated staging pipeline, schema/signal diff, and report generator (`PLAN.md` §7).

Usage:
    python tools/re/update_check.py --game pjsekai --simulate-bump --candidate-version 7.2.0-sim
    python tools/re/update_check.py --game pjsekai --candidate-version 7.2.0 --candidate-dump path/to/dump.cs
"""

from __future__ import annotations

import argparse
import copy
import datetime as dt
import io
import json
import struct
import sys
import unittest
from pathlib import Path
from typing import Any

import msgpack

REPO_ROOT = Path(__file__).resolve().parents[2]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.core.errors import AssetParseError  # noqa: E402
from src.core.schema_diff import (  # noqa: E402
    diff_format_signals,
    diff_schema_snapshots,
    extract_format_signals,
    map_impacted_formats_and_parsers,
)
from src.game.pjsekai import BundleContainerCodec, ManifestParser, resolve_store_file  # noqa: E402
from tests.fixtures import make_synthetic_unityfs_payload  # noqa: E402
from tools.re.dump_parser import sha256_file  # noqa: E402
from tools.re.run import run_pipeline  # noqa: E402


def _format_cs_literal(val: Any) -> str:
    if isinstance(val, bool):
        return "true" if val else "false"
    if isinstance(val, str):
        escaped = val.replace("\\", "\\\\").replace('"', '\\"')
        return f'"{escaped}"'
    return str(val)


def render_dump_cs_from_snapshot(snapshot: dict[str, Any]) -> str:
    """Render an Il2CppDumper-compatible `dump.cs` from a `schema_snapshot.json` dict."""
    lines: list[str] = []
    target_types: dict[str, dict[str, Any]] = snapshot.get("target_types", {})
    for idx_fallback, full_name in enumerate(sorted(target_types), start=1000):
        tinfo = target_types[full_name]
        if "." in full_name:
            ns, short_name = full_name.rsplit(".", 1)
        else:
            ns, short_name = "", full_name
        kind = str(tinfo.get("kind") or "class")
        bases = ", ".join(tinfo.get("base_types") or ())
        base_clause = f" : {bases}" if bases else ""
        tdef_idx = int(tinfo.get("type_def_index", idx_fallback))

        lines.append(f"// Namespace: {ns}")
        lines.append(f"public {kind} {short_name}{base_clause} // TypeDefIndex: {tdef_idx}")
        lines.append("{")

        if kind == "enum":
            lines.append("\t// Fields")
            lines.append("\tpublic int value__; // 0x0")
            for em in tinfo.get("enum_members", ()):
                lines.append(f"\tpublic const {short_name} {em['name']} = {_format_cs_literal(em['value'])};")
        else:
            consts = tinfo.get("constants", ())
            fields = tinfo.get("fields", ())
            if consts or fields:
                lines.append("\t// Fields")
            for c in consts:
                vis = str(c.get("visibility") or "public")
                ctype = str(c.get("type") or "int")
                lines.append(f"\t{vis} const {ctype} {c['name']} = {_format_cs_literal(c['value'])};")
            for f in fields:
                if f.get("msgpack_key") is not None:
                    lines.append(f"\t[Key({_format_cs_literal(f['msgpack_key'])})]")
                static_kw = "static " if f.get("is_static") else ""
                off = str(f.get("offset") or "0x10")
                lines.append(f"\tpublic {static_kw}{f['type']} {f['name']}; // {off}")

            methods = tinfo.get("methods", ())
            if methods:
                lines.append("")
                lines.append("\t// Methods")
                for m in methods:
                    rva = m.get("rva") or "-1"
                    lines.append(f"\t// RVA: {rva} Offset: {rva} VA: {rva}")
                    params = str(m.get("params") or "")
                    ret = str(m.get("return_type") or "void")
                    lines.append(f"\tpublic {ret} {m['name']}({params}) {{ }}")

        lines.append("}")
        lines.append("")
    return "\n".join(lines)


def build_simulated_bump_staging(
    cfg: GameConfig,
    baseline_snap: dict[str, Any],
    staging_dir: Path,
    *,
    target_version: str = "7.2.0-sim",
    target_data_version: str = "7.2.0.105",
) -> dict[str, Path]:
    """Construct an isolated simulated client update fixture inside `staging_dir`."""
    staging_dir.mkdir(parents=True, exist_ok=True)
    sim_snap = copy.deepcopy(baseline_snap)
    sim_snap["pinned_version"] = target_version
    sim_snap["pinned_data_version"] = target_data_version
    ttypes = sim_snap["target_types"]

    # 1. Added field on Sekai.AssetBundleInfo
    ab_info = ttypes["Sekai.AssetBundleInfo"]
    ab_info["fields"].append(
        {
            "is_static": False,
            "name": "cdnSignature",
            "offset": "0x20",
            "type": "string",
        }
    )

    # 2. Retyped field + shifted offset + removed field on Sekai.AssetBundleElement
    ab_elem = ttypes["Sekai.AssetBundleElement"]
    updated_elem_fields: list[dict[str, Any]] = []
    for f in ab_elem["fields"]:
        if f["name"] == "isRelocate":
            # Simulate removed field
            continue
        nf = dict(f)
        if nf["name"] == "crc":
            # Simulate retyped field (uint -> ulong)
            nf["type"] = "ulong"
        elif nf["name"] == "fileSize":
            # Simulate 8-byte alignment shift caused by 64-bit crc
            nf["offset"] = "0x44"
        updated_elem_fields.append(nf)
    ab_elem["fields"] = updated_elem_fields

    # 3. Renamed field at identical offset & type on LiveEffectBehaviour
    live_eff = ttypes["LiveEffectBehaviour"]
    for f in live_eff["fields"]:
        if f["name"] == "parentNodeName":
            f["name"] = "attachBoneName"
            break

    # 4. Breaking protocol constant change on Sekai.AssetBundleManager (CRYPT_BUFFER_SIZE 128 -> 256)
    ab_mgr = ttypes.get("Sekai.AssetBundleManager") or ttypes.get("AssetBundleManager")
    new_crypt_buf_size = 256
    if ab_mgr is not None:
        for c in ab_mgr["constants"]:
            if c["name"] == "CRYPT_BUFFER_SIZE":
                c["value"] = new_crypt_buf_size
                break

    # Write staged dump.cs
    dump_cs_path = staging_dir / "dump.cs"
    dump_cs_path.write_text(render_dump_cs_from_snapshot(sim_snap), encoding="utf-8", newline="\n")

    # Write staged AssetBundleInfo with bumped data version and an added top-level metadata key
    staged_manifest_doc = {
        "version": target_data_version,
        "cdnSignature": "sim-ed25519-sig",
        "bundles": {
            "live_pv/model/stage/0001": {
                "bundleName": "live_pv/model/stage/0001",
                "cacheFileName": "d0d0ab393aab59699993694818239d20",
                "cacheDirectoryName": "f7b2",
                "hash": "0123456789abcdef0123456789abcdef",
                "category": " Additional",
                "crc": 12345678,
                "fileSize": 512,
                "dependencies": [],
                "paths": ["Assets/ Sekai/Stage0001.prefab"],
                "isBuiltin": False,
            }
        },
    }
    manifest_path = staging_dir / "AssetBundleInfo"
    manifest_path.write_bytes(msgpack.packb(staged_manifest_doc, use_bin_type=True))

    # Write staged sample bundle encrypted with the new 256-byte XOR window + new flag 0x10000001
    # (or 0x10000000 with 256-byte XOR window; using 0x10000002 simulates a new crypt header flag!)
    bc = cfg.raw["formats"]["bundle_container"]
    inner_payload = make_synthetic_unityfs_payload() + (b"\x42" * 300)
    new_flag = 0x10000002
    staged_raw = bytearray(int(bc["prefix_size"]) + len(inner_payload))
    struct.pack_into("<I", staged_raw, 0, new_flag)
    body = bytearray(inner_payload)
    grp_sz = int(bc["xor_group_size"])
    grp_act = int(bc["xor_group_active"])
    mask = int(bc["xor_mask"])
    for idx in range(min(new_crypt_buf_size, len(body))):
        if (idx % grp_sz) < grp_act:
            body[idx] ^= mask
    staged_raw[int(bc["prefix_size"]) :] = body
    bundle_path = staging_dir / "sample_candidate.bundle"
    bundle_path.write_bytes(bytes(staged_raw))

    return {
        "dump_cs": dump_cs_path,
        "manifest": manifest_path,
        "sample_bundle": bundle_path,
    }


def _load_baseline_state(cfg: GameConfig) -> dict[str, Any]:
    snap_path = cfg.generated_dir / "schema_snapshot.json"
    if not snap_path.is_file():
        raise FileNotFoundError(f"Baseline schema_snapshot.json missing at {snap_path}")
    baseline_snap = json.loads(snap_path.read_text(encoding="utf-8"))

    run_manifest_path = cfg.dump_dir / "re_run_manifest.json"
    if run_manifest_path.is_file():
        last_run = json.loads(run_manifest_path.read_text(encoding="utf-8"))
        pinned_ver = str(last_run.get("client_version") or cfg.raw["client"]["pinned_version"])
        pinned_data_ver = str(last_run.get("data_version") or cfg.raw["client"]["pinned_data_version"])
    else:
        last_run = None
        pinned_ver = str(cfg.raw["client"]["pinned_version"])
        pinned_data_ver = str(cfg.raw["client"]["pinned_data_version"])

    manifest_path = cfg.artifact_path("asset_bundle_info")
    sample_name = str(cfg.raw["performance_targets"]["benchmark_samples"]["live2d"])
    sample_bundle = resolve_store_file(sample_name, cfg)

    return {
        "pinned_version": pinned_ver,
        "pinned_data_version": pinned_data_ver,
        "snapshot": baseline_snap,
        "snapshot_path": snap_path,
        "last_run_manifest": last_run,
        "manifest_path": manifest_path if manifest_path.is_file() else None,
        "sample_bundle_path": sample_bundle if sample_bundle.is_file() else None,
    }


def run_staging_validation_checks(
    cfg: GameConfig,
    *,
    candidate_manifest: Path | None,
    candidate_bundle: Path | None,
) -> dict[str, Any]:
    """Run baseline golden parser tests plus candidate manifest/bundle compatibility checks."""
    from tests.test_golden_parsers import GoldenAndRoundTripTest

    suite = unittest.defaultTestLoader.loadTestsFromTestCase(GoldenAndRoundTripTest)
    res = unittest.TextTestRunner(stream=io.StringIO(), verbosity=0).run(suite)
    golden_ok = res.wasSuccessful()

    manifest_check: dict[str, Any] = {"tested": False}
    if candidate_manifest is not None and candidate_manifest.is_file():
        manifest_check["tested"] = True
        try:
            parsed = ManifestParser(cfg).parse_bytes(candidate_manifest.read_bytes(), source=candidate_manifest)
            manifest_check["passed"] = True
            manifest_check["version"] = parsed.version
            manifest_check["bundle_count"] = len(parsed.bundles)
        except Exception as exc:
            manifest_check["passed"] = False
            manifest_check["error"] = f"{type(exc).__name__}: {exc}"

    bundle_check: dict[str, Any] = {"tested": False}
    if candidate_bundle is not None and candidate_bundle.is_file():
        bundle_check["tested"] = True
        src_label = (
            candidate_bundle.relative_to(cfg.root).as_posix()
            if candidate_bundle.resolve().is_relative_to(cfg.root.resolve())
            else candidate_bundle.name
        )
        try:
            codec = BundleContainerCodec(cfg)
            dec = codec.decrypt_bytes(candidate_bundle.read_bytes(), source=src_label)
            hdr = codec.parse_unityfs_header(dec, source=src_label)
            bundle_check["passed"] = True
            bundle_check["unityfs_version"] = hdr.get("format_version")
        except AssetParseError as exc:
            bundle_check["passed"] = False
            bundle_check["error"] = str(exc)
        except Exception as exc:
            bundle_check["passed"] = False
            bundle_check["error"] = f"{type(exc).__name__}: {exc}"

    all_compatible = golden_ok and manifest_check.get("passed", True) and bundle_check.get("passed", True)
    return {
        "golden_suite_passed": golden_ok,
        "golden_tests_run": res.testsRun,
        "candidate_manifest_check": manifest_check,
        "candidate_bundle_check": bundle_check,
        "candidate_compatible_with_current_parsers": all_compatible,
    }


def write_update_report(result: dict[str, Any], report_path: Path) -> None:
    report_path.parent.mkdir(parents=True, exist_ok=True)
    sd = result["schema_diff"]
    totals = sd["totals"]
    impact = result["impact"]
    tests = result["validation"]

    lines: list[str] = [
        f"# Client Update Assessment Report — `{result['candidate_version']}` (`PLAN.md` §7)",
        "",
        "## Version & Promotion Status",
        f"- **Game**: `{result['game_id']}`",
        f"- **Pinned Baseline Version**: `{result['baseline_version']}` (data `{result['baseline_data_version']}`)",
        f"- **Candidate Version**: `{result['candidate_version']}` (data `{result['candidate_data_version']}`)",
        f"- **Baseline Dump SHA-256**: `{sd['old_dump_sha256']}`",
        f"- **Candidate Dump SHA-256**: `{sd['new_dump_sha256']}`",
        f"- **Staging Directory**: `{result['staging_dir']}`",
        f"- **Impact Severity**: **{impact['severity'].upper()}**",
        f"- **Auto-Promoted to `games/{result['game_id']}.yaml`**: **`False`** (manual review required)",
        "",
        "## Impacted Formats & Parsers",
        f"- **Impacted Format Specs**: {', '.join(f'`ai-docs/formats/{f}.md`' for f in impact['impacted_formats']) or 'None'}",
        f"- **Impacted Parser Classes**: {', '.join(f'`{p}`' for p in impact['impacted_parsers']) or 'None'}",
    ]
    if impact["breaking_reasons"]:
        lines.append("- **Breaking Change Triggers**:")
        for reason in impact["breaking_reasons"]:
            lines.append(f"  - {reason}")

    lines.extend(
        [
            "",
            "## Schema Diff Summary",
            "",
            "| Category | Count |",
            "| :--- | ---: |",
            f"| Added target types | `{totals['added_types']}` |",
            f"| Removed target types | `{totals['removed_types']}` |",
            f"| Added fields | `{totals['added_fields']}` |",
            f"| Removed fields | `{totals['removed_fields']}` |",
            f"| Renamed fields (same offset & type) | `{totals['renamed_fields']}` |",
            f"| Retyped fields | `{totals['retyped_fields']}` |",
            f"| Shifted field offsets | `{totals['offset_changed_fields']}` |",
            f"| Changed MessagePack `[Key]` indices | `{totals['key_changed_fields']}` |",
            f"| Enum value changes | `{totals['enum_changes']}` |",
            f"| Protocol constant changes | `{totals['constant_changes']}` |",
        ]
    )

    if sd["modified_types"]:
        lines.extend(["", "### Detailed Type & Field Changes"])
        for tname, tdiff in sd["modified_types"].items():
            lines.append(f"#### `{tname}`")
            for f in tdiff.get("added_fields", ()):
                lines.append(f"- **Added field**: `{f['type']} {f['name']}` at `{f.get('offset')}`")
            for f in tdiff.get("removed_fields", ()):
                lines.append(f"- **Removed field**: `{f['type']} {f['name']}` (was `{f.get('offset')}`)")
            for r in tdiff.get("renamed_fields", ()):
                lines.append(
                    f"- **Renamed field**: `{r['old_name']}` -> `{r['new_name']}` (`{r['type']}` at `{r['offset']}`)"
                )
            for rt in tdiff.get("retyped_fields", ()):
                lines.append(
                    f"- **Retyped field**: `{rt['field']}`: `{rt['old_type']}` -> `{rt['new_type']}` (`{rt['old_offset']}` -> `{rt['new_offset']}`)"
                )
            for oc in tdiff.get("offset_changed_fields", ()):
                lines.append(
                    f"- **Offset shift**: `{oc['field']}` (`{oc['type']}`): `{oc['old_offset']}` -> `{oc['new_offset']}`"
                )
            for kc in tdiff.get("msgpack_key_changed_fields", ()):
                lines.append(f"- **MsgPack Key changed**: `{kc['field']}`: `{kc['old_key']}` -> `{kc['new_key']}`")
            ec = tdiff.get("enum_changes", {})
            for k, v in ec.get("added", {}).items():
                lines.append(f"- **Added enum value**: `{k} = {v}`")
            for k, v in ec.get("removed", {}).items():
                lines.append(f"- **Removed enum value**: `{k} = {v}`")
            for k, v in ec.get("changed", {}).items():
                lines.append(f"- **Changed enum value**: `{k}`: `{v['old']}` -> `{v['new']}`")
            cc = tdiff.get("constant_changes", {})
            for k, v in cc.get("added", {}).items():
                lines.append(f"- **Added constant**: `{k} = {v!r}`")
            for k, v in cc.get("removed", {}).items():
                lines.append(f"- **Removed constant**: `{k} = {v!r}`")
            for k, v in cc.get("changed", {}).items():
                lines.append(f"- **Changed constant**: `{k}`: `{v['old']!r}` -> `{v['new']!r}`")

    lines.extend(["", "## Format Signal Comparison"])
    if result["signal_diffs"]:
        lines.extend(
            [
                "",
                "| Signal | Baseline | Candidate | Breaking |",
                "| :--- | :--- | :--- | :--- |",
            ]
        )
        for s in result["signal_diffs"]:
            lines.append(
                f"| `{s['signal']}` | `{s['old']}` | `{s['new']}` | **{'YES' if s['breaking'] else 'no'}** |"
            )
    else:
        lines.append("- No binary format signal changes detected.")

    mc = tests["candidate_manifest_check"]
    bc = tests["candidate_bundle_check"]
    lines.extend(
        [
            "",
            "## Staging Test & Compatibility Results",
            f"- **Baseline Golden Parser Suite**: **{'PASS' if tests['golden_suite_passed'] else 'FAIL'}** (`{tests['golden_tests_run']}` tests)",
            f"- **Candidate Manifest (`AssetBundleInfo`) Parse**: "
            + (
                f"**PASS** (version `{mc.get('version')}`, `{mc.get('bundle_count')}` bundle(s))"
                if mc.get("passed")
                else (f"**FAIL** — `{mc.get('error')}`" if mc.get("tested") else "Not supplied")
            ),
            f"- **Candidate Bundle (`BundleContainerCodec`) Parse**: "
            + (
                f"**PASS** (UnityFS v`{bc.get('unityfs_version')}`)"
                if bc.get("passed")
                else (f"**FAIL** — `{bc.get('error')}`" if bc.get("tested") else "Not supplied")
            ),
            "",
            "## Promotion Checklist (Manual)",
            "1. Review breaking schema and format signal diffs above.",
            "2. Update `ai-docs/formats/*.md` and config parameters in `games/pjsekai.yaml` if protocol flags changed.",
            "3. Re-run `python tools/re/run.py --game pjsekai` to promote `/generated/` types.",
            "4. Run `python -m unittest discover -s tests -t . -v` and confirm all tests pass before committing.",
            "",
        ]
    )
    report_path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def check_for_update(
    game_id: str = "pjsekai",
    *,
    candidate_version: str | None = None,
    candidate_data_version: str | None = None,
    candidate_dump: Path | None = None,
    candidate_manifest: Path | None = None,
    candidate_bundle: Path | None = None,
    simulate_bump: bool = False,
    staging_root: Path | None = None,
    report_dir: Path | None = None,
    root: Path | None = None,
) -> dict[str, Any]:
    """Detect whether a candidate version differs from pinned baseline, run staging diff, and write report."""
    cfg = load_game_config(game_id, root=root)
    base = _load_baseline_state(cfg)

    if simulate_bump and not candidate_version:
        candidate_version = "7.2.0-sim"
    if simulate_bump and not candidate_data_version:
        candidate_data_version = "7.2.0.105"

    # Discover candidate data version from candidate manifest if provided
    if candidate_manifest is not None and candidate_manifest.is_file() and not candidate_data_version:
        doc = msgpack.unpackb(candidate_manifest.read_bytes(), raw=False, strict_map_key=False)
        if isinstance(doc, dict) and "version" in doc:
            candidate_data_version = str(doc["version"])

    eff_ver = candidate_version or base["pinned_version"]
    eff_data_ver = candidate_data_version or base["pinned_data_version"]
    cand_dump_sha = sha256_file(candidate_dump) if (candidate_dump and candidate_dump.is_file()) else base["snapshot"]["source_dump_sha256"]

    update_detected = (
        simulate_bump
        or eff_ver != base["pinned_version"]
        or eff_data_ver != base["pinned_data_version"]
        or cand_dump_sha != base["snapshot"]["source_dump_sha256"]
    )
    if not update_detected:
        return {
            "game_id": cfg.game_id,
            "update_detected": False,
            "baseline_version": base["pinned_version"],
            "candidate_version": eff_ver,
            "auto_promoted": False,
        }

    sroot = staging_root or (cfg.root / "staging")
    staging_dir = sroot / eff_ver
    staging_dir.mkdir(parents=True, exist_ok=True)

    if simulate_bump:
        staged_files = build_simulated_bump_staging(
            cfg,
            base["snapshot"],
            staging_dir,
            target_version=eff_ver,
            target_data_version=eff_data_ver,
        )
        candidate_dump = staged_files["dump_cs"]
        candidate_manifest = staged_files["manifest"]
        candidate_bundle = staged_files["sample_bundle"]
    elif candidate_dump is not None and candidate_dump.is_file():
        dest_dump = staging_dir / "dump.cs"
        if candidate_dump.resolve() != dest_dump.resolve():
            dest_dump.write_bytes(candidate_dump.read_bytes())
        candidate_dump = dest_dump
    else:
        # Render baseline snapshot into staging so pipeline stages run self-contained
        dest_dump = staging_dir / "dump.cs"
        dest_dump.write_text(render_dump_cs_from_snapshot(base["snapshot"]), encoding="utf-8", newline="\n")
        candidate_dump = dest_dump

    if candidate_manifest is not None and candidate_manifest.is_file():
        dest_manifest = staging_dir / "AssetBundleInfo"
        if candidate_manifest.resolve() != dest_manifest.resolve():
            dest_manifest.write_bytes(candidate_manifest.read_bytes())
        candidate_manifest = dest_manifest

    # 1. Run RE pipeline (`dump` -> `codegen`) isolated inside `staging_dir`
    pipeline_manifest = run_pipeline(
        cfg.game_id,
        stages=["dump", "codegen"],
        staging_dir=staging_dir,
        root=cfg.root,
    )
    staging_snap_path = staging_dir / "generated" / "schema_snapshot.json"
    staging_snap = json.loads(staging_snap_path.read_text(encoding="utf-8"))
    staging_snap["pinned_version"] = eff_ver
    staging_snap["pinned_data_version"] = eff_data_ver

    # 2. Schema diff
    schema_diff = diff_schema_snapshots(base["snapshot"], staging_snap)

    # 3. Format signal extraction & diff
    base_signals = extract_format_signals(
        cfg,
        schema_snap=base["snapshot"],
        manifest_path=base["manifest_path"],
        sample_bundle_path=base["sample_bundle_path"],
    )
    cand_signals = extract_format_signals(
        cfg,
        schema_snap=staging_snap,
        manifest_path=candidate_manifest or base["manifest_path"],
        sample_bundle_path=candidate_bundle or base["sample_bundle_path"],
    )
    signal_diffs = diff_format_signals(base_signals, cand_signals)

    # 4. Impact mapping
    impact = map_impacted_formats_and_parsers(schema_diff, signal_diffs)

    # 5. Run golden & staging compatibility checks
    validation = run_staging_validation_checks(
        cfg,
        candidate_manifest=candidate_manifest,
        candidate_bundle=candidate_bundle,
    )

    # 6. Write `ai-docs/reports/update-<version>.md` without auto-promoting config or /generated/
    rdir = report_dir or (cfg.root / "ai-docs" / "reports")
    report_path = rdir / f"update-{eff_ver}.md"
    staging_display = (
        staging_dir.relative_to(cfg.root).as_posix()
        if staging_dir.resolve().is_relative_to(cfg.root.resolve())
        else str(staging_dir)
    )
    result = {
        "game_id": cfg.game_id,
        "update_detected": True,
        "auto_promoted": False,
        "checked_utc": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "baseline_version": base["pinned_version"],
        "baseline_data_version": base["pinned_data_version"],
        "candidate_version": eff_ver,
        "candidate_data_version": eff_data_ver,
        "staging_dir": staging_display,
        "report_path": str(report_path),
        "pipeline_stages": pipeline_manifest["stages_executed"],
        "schema_diff": schema_diff,
        "signal_diffs": signal_diffs,
        "impact": impact,
        "validation": validation,
    }
    write_update_report(result, report_path)
    return result


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", default="pjsekai", help="game id under games/<game>.yaml")
    ap.add_argument("--candidate-version", default=None, help="candidate client version string")
    ap.add_argument("--candidate-data-version", default=None, help="candidate AssetBundleInfo version string")
    ap.add_argument("--candidate-dump", type=Path, default=None, help="path to candidate Il2CppDumper dump.cs")
    ap.add_argument("--candidate-manifest", type=Path, default=None, help="path to candidate AssetBundleInfo")
    ap.add_argument("--candidate-bundle", type=Path, default=None, help="path to candidate sample AssetBundle")
    ap.add_argument("--simulate-bump", action="store_true", help="simulate a version bump in staging/<version>/")
    ap.add_argument("--staging-root", type=Path, default=None, help="override staging directory root")
    ap.add_argument("--report-dir", type=Path, default=None, help="override report output directory")
    args = ap.parse_args(argv)

    res = check_for_update(
        args.game,
        candidate_version=args.candidate_version,
        candidate_data_version=args.candidate_data_version,
        candidate_dump=args.candidate_dump,
        candidate_manifest=args.candidate_manifest,
        candidate_bundle=args.candidate_bundle,
        simulate_bump=args.simulate_bump,
        staging_root=args.staging_root,
        report_dir=args.report_dir,
    )
    summary = {
        "game_id": res["game_id"],
        "update_detected": res["update_detected"],
        "baseline_version": res["baseline_version"],
        "candidate_version": res["candidate_version"],
        "auto_promoted": res["auto_promoted"],
    }
    if res["update_detected"]:
        summary["severity"] = res["impact"]["severity"]
        summary["impacted_formats"] = res["impact"]["impacted_formats"]
        summary["impacted_parsers"] = res["impact"]["impacted_parsers"]
        summary["schema_totals"] = res["schema_diff"]["totals"]
        summary["report_path"] = res["report_path"]
    print(json.dumps(summary, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
