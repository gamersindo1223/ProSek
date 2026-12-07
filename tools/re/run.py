#!/usr/bin/env python3
"""One-command reproducible RE pipeline (`fetch -> dump -> decrypt -> codegen`).

Usage:
    python tools/re/run.py --game pjsekai
    python tools/re/run.py --game pjsekai --stage dump
    python tools/re/run.py --game pjsekai --staging-dir staging/v7.2.0
"""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import io
import json
import os
import platform
import struct
import subprocess
import sys
import time
import zipfile
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.core.errors import AssetParseError, PipelineStageError  # noqa: E402
from tools.codegen.generate import GENERATOR_VERSION, run_codegen  # noqa: E402
from tools.re.dump_parser import parse_dump_cs, sha256_file, write_schema_json  # noqa: E402

PIPELINE_STAGES = ("fetch", "dump", "decrypt", "codegen")


def _md5_hex(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def _bundle_store_path(store_root: Path, bundle_name: str, prefix_chars: int) -> Path:
    dirname = bundle_name.rsplit("/", 1)[0] if "/" in bundle_name else ""
    return store_root / _md5_hex(dirname)[:prefix_chars] / _md5_hex(bundle_name)


def _decrypt_bundle_bytes(raw: bytes, cfg: GameConfig, source: str = "<bundle>") -> bytes:
    bc = cfg.raw["formats"]["bundle_container"]
    magic_str = str(bc["inner_magic_ascii"])
    magic = magic_str.encode("ascii") + (b"\x00" if bc.get("inner_magic_nul") else b"")
    if raw.startswith(magic):
        return raw

    prefix_size = int(bc["prefix_size"])
    if len(raw) <= prefix_size:
        raise AssetParseError(
            "bundle_container.size",
            file=source,
            offset=0,
            expected=f">{prefix_size} bytes",
            actual=len(raw),
        )

    header_val = struct.unpack_from("<I", raw, 0)[0]
    inv_on = int(bc["header_value_le"])
    inv_off = int(bc.get("plain_header_value_le", 32))
    if header_val not in (inv_on, inv_off):
        raise AssetParseError(
            "bundle_container.crypt_flags",
            file=source,
            offset=0,
            expected=f"0x{inv_on:08X} or 0x{inv_off:08X}",
            actual=f"0x{header_val:08X}",
        )

    payload = bytearray(raw[prefix_size:])
    if header_val == inv_on:
        prot = min(int(bc["protected_bytes"]), len(payload))
        grp = int(bc["xor_group_size"])
        active = int(bc["xor_group_active"])
        mask = int(bc["xor_mask"])
        for idx in range(prot):
            if (idx % grp) < active:
                payload[idx] ^= mask

    out = bytes(payload)
    if not out.startswith(magic):
        raise AssetParseError(
            "bundle_container.inner_magic",
            file=source,
            offset=prefix_size,
            expected=magic,
            actual=out[: len(magic)],
        )
    return out


def _decrypt_master_blob(cipher_bytes: bytes, cfg: GameConfig, source: str) -> bytes:
    from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

    mcfg = cfg.raw["formats"]["master_data"]
    block = int(mcfg["block_size"])
    if len(cipher_bytes) == 0 or (len(cipher_bytes) % block) != 0:
        raise AssetParseError(
            "master_data.block_alignment",
            file=source,
            offset=0,
            expected=f"non-empty multiple of {block}",
            actual=len(cipher_bytes),
        )
    key = cfg.require_secret_bytes(mcfg["key_env"], block)
    iv = cfg.require_secret_bytes(mcfg["iv_env"], block)
    dec = Cipher(algorithms.AES(key), modes.CBC(iv)).decryptor()
    plain = dec.update(cipher_bytes) + dec.finalize()
    pad = plain[-1]
    if pad < 1 or pad > block or plain[-pad:] != bytes([pad]) * pad:
        raise AssetParseError(
            "master_data.pkcs7_padding",
            file=source,
            offset=len(plain) - 1,
            expected="valid PKCS#7 padding (1..16)",
            actual=pad,
        )
    return plain[:-pad]


def stage_fetch(cfg: GameConfig) -> dict[str, Any]:
    """Verify or extract pinned client artifacts defined in `games/<game>.yaml`."""
    artifacts = cfg.raw["client"]["artifacts"]
    verified: dict[str, dict[str, Any]] = {}

    # 1. Verify primary client APKs & manifest
    required_primary = ("base_apk", "split_arm64_apk", "split_unity_data_apk", "asset_bundle_info")
    for key in required_primary:
        meta = artifacts[key]
        path = cfg.resolve_path(meta["relpath"])
        if not path.is_file():
            # Attempt adb pull if device serial configured and artifact is manifest
            serial = cfg.env_get("PROSEK_ADB_SERIAL")
            if key == "asset_bundle_info" and serial:
                pkg = cfg.raw["game"]["package_id"]
                sub = cfg.raw["paths"]["device_game_store_subdir"]
                remote = f"/sdcard/Android/data/{pkg}/{sub}/{cfg.raw['formats']['manifest']['filename']}"
                path.parent.mkdir(parents=True, exist_ok=True)
                subprocess.run(["adb", "-s", serial, "pull", remote, str(path)], check=False, capture_output=True)
        if not path.is_file():
            raise PipelineStageError(
                "fetch",
                f"Pinned client artifact {key!r} missing at {path} (expected sha256={meta['sha256']})",
            )
        actual_size = path.stat().st_size
        if actual_size != int(meta["size"]):
            raise PipelineStageError(
                "fetch",
                f"Size mismatch for {path}: expected {meta['size']} bytes, got {actual_size}",
            )
        actual_sha = sha256_file(path)
        if actual_sha != meta["sha256"]:
            raise PipelineStageError(
                "fetch",
                f"SHA-256 mismatch for {path}: expected {meta['sha256']}, got {actual_sha}",
            )
        verified[key] = {"path": meta["relpath"], "size": actual_size, "sha256": actual_sha, "status": "cached_verified"}

    # 2. Extract libil2cpp.so and global-metadata.dat from verified split APKs if absent
    extractions = (
        ("libil2cpp", "split_arm64_apk", "lib/arm64-v8a/libil2cpp.so"),
        ("global_metadata_encrypted", "split_unity_data_apk", "assets/bin/Data/Managed/Metadata/global-metadata.dat"),
    )
    for target_key, apk_key, zip_member in extractions:
        meta = artifacts[target_key]
        dest = cfg.resolve_path(meta["relpath"])
        status = "cached_verified"
        if not dest.is_file():
            apk_path = cfg.resolve_path(artifacts[apk_key]["relpath"])
            dest.parent.mkdir(parents=True, exist_ok=True)
            with zipfile.ZipFile(apk_path, "r") as zf:
                dest.write_bytes(zf.read(zip_member))
            status = "extracted_from_apk"
        actual_sha = sha256_file(dest)
        if actual_sha != meta["sha256"]:
            raise PipelineStageError(
                "fetch",
                f"SHA-256 mismatch for {dest}: expected {meta['sha256']}, got {actual_sha}",
            )
        verified[target_key] = {
            "path": meta["relpath"],
            "size": dest.stat().st_size,
            "sha256": actual_sha,
            "status": status,
        }

    return {"artifacts": verified}


def stage_dump(
    cfg: GameConfig,
    *,
    staging_dir: Path | None = None,
    force_dumper: bool = False,
) -> dict[str, Any]:
    """Run Il2CppDumper (if needed) and parse `dump.cs` into structured `schema.json`."""
    artifacts = cfg.raw["client"]["artifacts"]
    dump_cs_meta = artifacts["il2cpp_dump_cs"]
    if staging_dir is not None and (staging_dir / "dump.cs").is_file():
        dump_cs_path = staging_dir / "dump.cs"
    else:
        dump_cs_path = cfg.resolve_path(dump_cs_meta["relpath"])
    dumper_exe = cfg.resolve_path(
        cfg.env_get("PROSEK_IL2CPPDUMPER", "tools/Il2CppDumper/Il2CppDumper.exe")
    )

    dumper_ran = False
    if force_dumper or not dump_cs_path.is_file():
        if not dumper_exe.is_file():
            raise PipelineStageError(
                "dump",
                f"dump.cs missing at {dump_cs_path} and Il2CppDumper executable not found at {dumper_exe}",
            )
        lib_path = cfg.resolve_path(artifacts["libil2cpp"]["relpath"])
        meta_dec = cfg.resolve_path(artifacts["global_metadata_decrypted"]["relpath"])
        meta_path = meta_dec if meta_dec.is_file() else cfg.resolve_path(artifacts["global_metadata_encrypted"]["relpath"])
        out_dir = staging_dir or cfg.dump_dir
        out_dir.mkdir(parents=True, exist_ok=True)
        cmd = [str(dumper_exe), str(lib_path), str(meta_path), str(out_dir)]
        proc = subprocess.run(cmd, input="\n", text=True, capture_output=True, check=False)
        produced = out_dir / "dump.cs"
        if not produced.is_file():
            raise PipelineStageError(
                "dump",
                f"Il2CppDumper failed (rc={proc.returncode}): {(proc.stderr or proc.stdout)[-400:]}",
            )
        dump_cs_path = produced
        dumper_ran = True

    actual_dump_sha = sha256_file(dump_cs_path)
    if staging_dir is None and actual_dump_sha != dump_cs_meta["sha256"]:
        raise PipelineStageError(
            "dump",
            f"dump.cs SHA-256 mismatch: expected {dump_cs_meta['sha256']}, got {actual_dump_sha}",
        )

    target_types = cfg.raw.get("codegen", {}).get("target_types", [])
    schema = parse_dump_cs(dump_cs_path, target_types=target_types, include_all_game_types=True)
    schema_out = (staging_dir or cfg.dump_dir) / "schema.json"
    schema_sha = write_schema_json(schema, schema_out)

    return {
        "dump_cs_path": str(dump_cs_path.relative_to(cfg.root)) if dump_cs_path.is_relative_to(cfg.root) else str(dump_cs_path),
        "dump_cs_sha256": actual_dump_sha,
        "dumper_executable": str(dumper_exe.name),
        "dumper_sha256": sha256_file(dumper_exe) if dumper_exe.is_file() else None,
        "dumper_invoked": dumper_ran,
        "schema_json_path": str(schema_out.relative_to(cfg.root)) if schema_out.is_relative_to(cfg.root) else str(schema_out),
        "schema_json_sha256": schema_sha,
        "total_types_in_dump": schema["total_types_in_dump"],
        "extracted_type_count": schema["extracted_type_count"],
    }


def stage_decrypt(cfg: GameConfig, *, staging_dir: Path | None = None) -> dict[str, Any]:
    """Verify manifest, master-data AES-128-CBC decryption, and sample bundle UnityFS decompression."""
    import msgpack
    import UnityPy

    UnityPy.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])

    # 1. Verify AssetBundleInfo MessagePack manifest
    manifest_meta = cfg.raw["client"]["artifacts"]["asset_bundle_info"]
    if staging_dir is not None and (staging_dir / "AssetBundleInfo").is_file():
        manifest_path = staging_dir / "AssetBundleInfo"
    else:
        manifest_path = cfg.resolve_path(manifest_meta["relpath"])
    if not manifest_path.is_file():
        raise PipelineStageError("decrypt", f"Manifest not found at {manifest_path}")
    manifest_doc = msgpack.unpackb(manifest_path.read_bytes(), raw=False, strict_map_key=False)
    for req_key in cfg.raw["formats"]["manifest"]["top_keys"]:
        if req_key not in manifest_doc:
            raise AssetParseError(
                "manifest.top_keys",
                file=manifest_path,
                offset=0,
                expected=req_key,
                actual=list(manifest_doc.keys()),
            )
    bundles_map = manifest_doc["bundles"]
    if not isinstance(bundles_map, dict) or len(bundles_map) == 0:
        raise AssetParseError(
            "manifest.bundles",
            file=manifest_path,
            offset=0,
            expected="non-empty dict",
            actual=type(bundles_map).__name__,
        )

    # 2. Verify AES-128-CBC master data key/IV from .env against master version/snippets or round-trip check
    mcfg = cfg.raw["formats"]["master_data"]
    # Always require valid .env key & IV (never silently skip)
    _ = cfg.require_secret_bytes(mcfg["key_env"], int(mcfg["block_size"]))
    _ = cfg.require_secret_bytes(mcfg["iv_env"], int(mcfg["block_size"]))

    master_verified: dict[str, Any] = {"cipher": mcfg["cipher"]}
    version_blob = cfg.resolve_path(Path(mcfg["archive_relpath"]).parent / "version")
    archive_blob = cfg.resolve_path(mcfg["archive_relpath"])
    if version_blob.is_file():
        plain_ver = _decrypt_master_blob(version_blob.read_bytes(), cfg, str(version_blob))
        ver_doc = msgpack.unpackb(plain_ver, raw=False, strict_map_key=False)
        if not isinstance(ver_doc, dict) or "DataVersion" not in ver_doc:
            raise AssetParseError(
                "master_data.version",
                file=version_blob,
                offset=0,
                expected="msgpack map containing DataVersion",
                actual=ver_doc,
            )
        master_verified["version_blob"] = ver_doc
    elif archive_blob.is_file():
        # Verify first block + full PKCS7 on snippets if present, or archive size alignment
        if archive_blob.stat().st_size % int(mcfg["block_size"]) != 0:
            raise AssetParseError(
                "master_data.archive_size",
                file=archive_blob,
                expected="multiple of 16",
                actual=archive_blob.stat().st_size,
            )
        master_verified["archive_size"] = archive_blob.stat().st_size

    snippets_dir = cfg.resolve_path(mcfg["snippets_dir"])
    if snippets_dir.is_dir():
        snippet_files = sorted(p for p in snippets_dir.iterdir() if p.is_file())
        decoded_snippets = 0
        for sp in snippet_files[:3]:
            plain_snip = _decrypt_master_blob(sp.read_bytes(), cfg, str(sp))
            unpacked = msgpack.unpackb(plain_snip, raw=False, strict_map_key=False, use_list=False)
            if unpacked is None:
                raise AssetParseError("master_data.snippet", file=sp, expected="non-null msgpack", actual=None)
            decoded_snippets += 1
        master_verified["snippets_verified"] = decoded_snippets

    # 3. Decrypt, decompress, and deserialize sample bundles across MVP categories
    prefix_chars = int(cfg.raw["formats"]["bundle_container"]["addressing"]["folder_prefix_chars"])
    samples = cfg.raw["performance_targets"]["benchmark_samples"]
    bundle_checks: dict[str, Any] = {}
    for label, bname in samples.items():
        bpath = _bundle_store_path(cfg.store_root, bname, prefix_chars)
        if not bpath.is_file():
            raise PipelineStageError(
                "decrypt",
                f"Required benchmark/sample bundle {label!r} ({bname}) missing at {bpath}",
            )
        dec = _decrypt_bundle_bytes(bpath.read_bytes(), cfg, str(bpath))
        env = UnityPy.load(io.BytesIO(dec))
        obj_types: dict[str, int] = {}
        for obj in env.objects:
            tname = obj.type.name
            obj_types[tname] = obj_types.get(tname, 0) + 1
        if not obj_types:
            raise AssetParseError(
                "bundle.objects",
                file=bpath,
                expected=">=1 serialized Unity object",
                actual=0,
            )
        bundle_checks[label] = {
            "bundle_name": bname,
            "payload_bytes": len(dec),
            "object_count": sum(obj_types.values()),
            "types": obj_types,
        }

    return {
        "manifest_version": manifest_doc.get("version"),
        "manifest_bundle_count": len(bundles_map),
        "master_data": master_verified,
        "verified_bundles": bundle_checks,
    }


def stage_codegen(
    cfg: GameConfig,
    *,
    staging_dir: Path | None = None,
) -> dict[str, Any]:
    """Generate deterministic Python, C#, and snapshot definitions from `schema.json`."""
    schema_dir = staging_dir or cfg.dump_dir
    schema_path = schema_dir / "schema.json"
    if not schema_path.is_file():
        # Fall back to primary dump_dir schema if staging only overrides output
        alt = cfg.dump_dir / "schema.json"
        if alt.is_file():
            schema_path = alt
        else:
            raise PipelineStageError(
                "codegen",
                f"schema.json not found at {schema_path}; run --stage dump first",
            )

    schema = json.loads(schema_path.read_text(encoding="utf-8"))
    out_dir = (staging_dir / "generated") if staging_dir else cfg.generated_dir
    output_hashes = run_codegen(
        schema,
        cfg,
        out_dir=out_dir,
        sync_unity=(staging_dir is None),
    )
    return {
        "generator_version": GENERATOR_VERSION,
        "output_dir": str(out_dir.relative_to(cfg.root)) if out_dir.is_relative_to(cfg.root) else str(out_dir),
        "output_hashes": output_hashes,
    }


def run_pipeline(
    game_id: str,
    *,
    stages: list[str] | None = None,
    staging_dir: Path | None = None,
    force_dumper: bool = False,
    root: Path | None = None,
) -> dict[str, Any]:
    cfg = load_game_config(game_id, root=root)
    selected = stages or list(PIPELINE_STAGES)
    for st in selected:
        if st not in PIPELINE_STAGES:
            raise ValueError(f"Unknown stage {st!r}; valid stages: {PIPELINE_STAGES}")

    started_utc = dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    timings_ms: dict[str, float] = {}
    results: dict[str, Any] = {}

    for st in selected:
        t0 = time.perf_counter()
        if st == "fetch":
            results[st] = stage_fetch(cfg)
        elif st == "dump":
            results[st] = stage_dump(cfg, staging_dir=staging_dir, force_dumper=force_dumper)
        elif st == "decrypt":
            results[st] = stage_decrypt(cfg, staging_dir=staging_dir)
        elif st == "codegen":
            results[st] = stage_codegen(cfg, staging_dir=staging_dir)
        timings_ms[st] = round((time.perf_counter() - t0) * 1000.0, 2)

    import msgpack
    import UnityPy

    run_manifest = {
        "game": cfg.game_id,
        "package_id": cfg.raw["game"]["package_id"],
        "client_version": cfg.raw["client"]["pinned_version"],
        "data_version": cfg.raw["client"]["pinned_data_version"],
        "run_started_utc": started_utc,
        "stages_executed": selected,
        "stage_timings_ms": timings_ms,
        "tool_versions": {
            "python": platform.python_version(),
            "codegen": GENERATOR_VERSION,
            "unitypy": getattr(UnityPy, "__version__", "unknown"),
            "msgpack": ".".join(str(x) for x in msgpack.version),
        },
        "config_sha256": sha256_file(cfg.config_path),
        "results": results,
    }

    manifest_dest = (staging_dir or cfg.dump_dir) / "re_run_manifest.json"
    manifest_dest.parent.mkdir(parents=True, exist_ok=True)
    manifest_dest.write_text(
        json.dumps(run_manifest, ensure_ascii=False, indent=2, sort_keys=True) + "\n",
        encoding="utf-8",
        newline="\n",
    )
    return run_manifest


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", default="pjsekai", help="game config id under games/<game>.yaml")
    ap.add_argument(
        "--stage",
        choices=PIPELINE_STAGES,
        action="append",
        dest="stages",
        help="run specific stage(s); omit to run full fetch->dump->decrypt->codegen chain",
    )
    ap.add_argument("--staging-dir", type=Path, default=None, help="write dump/codegen outputs to staging dir")
    ap.add_argument("--force-dump", action="store_true", help="re-invoke Il2CppDumper even if dump.cs exists")
    args = ap.parse_args(argv)

    try:
        manifest = run_pipeline(
            args.game,
            stages=args.stages,
            staging_dir=args.staging_dir,
            force_dumper=args.force_dump,
        )
    except Exception as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1

    print(
        json.dumps(
            {
                "game": manifest["game"],
                "client_version": manifest["client_version"],
                "stages_executed": manifest["stages_executed"],
                "stage_timings_ms": manifest["stage_timings_ms"],
                "output_hashes": manifest["results"].get("codegen", {}).get("output_hashes"),
            },
            indent=2,
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
