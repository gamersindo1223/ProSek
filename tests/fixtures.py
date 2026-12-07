"""Synthetic, non-redistributable format samples for golden and round-trip parser tests."""

from __future__ import annotations

import dataclasses
import struct
from typing import Any

import msgpack

from src.core.config import GameConfig, load_game_config
from src.game.pjsekai import (
    BundleContainerCodec,
    CriAcbParser,
    CriUsmParser,
    Live2DMocParser,
    ManifestParser,
    MasterDataCodec,
    resolve_store_relpath,
)

# Deterministic 16-byte test-only key & IV (ASCII 0x11..0x20 / 0x21..0x30 — NOT game secrets)
SYNTHETIC_TEST_KEY = bytes(range(0x11, 0x21))
SYNTHETIC_TEST_IV = bytes(range(0x21, 0x31))


def make_synthetic_unityfs_payload() -> bytes:
    """Construct a minimal, spec-valid UnityFS v8 payload."""
    magic = b"UnityFS\x00"
    version = struct.pack(">I", 8)
    u_ver = b"5.x.x\x00"
    u_rev = b"0.0.0\x00"
    blocks_comp = b"\x01\x02\x03\x04\x05\x06\x07\x08"
    blocks_uncomp_len = 24
    flags = 0x43  # LZ4HC blocks info at header
    body_block = b"\xAA" * 64
    head_len = len(magic) + 4 + len(u_ver) + len(u_rev) + 8 + 12
    aligned = (head_len + 15) & ~15
    pad = b"\x00" * (aligned - head_len)
    total_size = aligned + len(blocks_comp) + len(body_block)
    header = (
        magic
        + version
        + u_ver
        + u_rev
        + struct.pack(">qIII", total_size, len(blocks_comp), blocks_uncomp_len, flags)
        + pad
    )
    return header + blocks_comp + body_block


def make_synthetic_manifest_bytes(cfg: GameConfig) -> bytes:
    bname = "live_pv/model/stage/0001"
    c_dir, c_file = resolve_store_relpath(bname, cfg)
    doc = {
        "version": "1.0.0-synth",
        "bundles": {
            bname: {
                "bundleName": bname,
                "cacheFileName": c_file,
                "cacheDirectoryName": c_dir,
                "hash": "synth_hash_0001",
                "category": "LivePv",
                "crc": 123456789,
                "fileSize": 4096,
                "dependencies": ["shader/common", "shader/live"],
                "paths": ["Assets/Stage/0001/stage.prefab"],
                "isBuiltin": False,
                "isRelocate": False,
            }
        },
    }
    return msgpack.packb(doc, use_bin_type=True)


def make_synthetic_master_ciphertext(cfg: GameConfig) -> bytes:
    codec = MasterDataCodec(cfg, key=SYNTHETIC_TEST_KEY, iv=SYNTHETIC_TEST_IV)
    doc = {
        "gameCharacters": {
            "1": {"id": 1, "givenName": "Ichika", "unit": "light_sound"},
            "21": {"id": 21, "givenName": "Miku", "unit": "piapro"},
        },
        "compositeSample": {
            (1, 2): {"groupId": 1, "seq": 2, "label": "pair_1_2"},
        },
        "costume2ds": [
            [{"id": 10, "character2dId": 21, "live2dAssetbundleName": "21miku_normal"}],
            [{"id": 11, "character2dId": 1, "live2dAssetbundleName": "01ichika_normal"}],
        ],
    }
    plain = msgpack.packb(doc, use_bin_type=True)
    return codec.encrypt_bytes(plain)


def make_synthetic_acb_bytes() -> bytes:
    """Build a minimal valid `@UTF` ACB containing an `AFS2` sub-archive with an `HCA` header."""
    # HCA header: "HCA\0" (with high bit set 0xC8,0xC3,0xC1,0x00), ver 0x0200, data_offset=32
    # followed by "fmt\0" (masked): ch=2, rate=48000 (0x00BB80), blocks=100, pad to 32B
    hca = bytearray(64)
    hca[0:4] = bytes([ord("H") | 0x80, ord("C") | 0x80, ord("A") | 0x80, 0x00])
    struct.pack_into(">HH", hca, 4, 0x0200, 32)
    hca[8:12] = bytes([ord("f") | 0x80, ord("m") | 0x80, ord("t") | 0x80, 0x00])
    hca[12] = 2  # stereo
    hca[13:16] = (48000).to_bytes(3, "big")
    struct.pack_into(">I", hca, 16, 100)  # 100 blocks -> 102,400 samples

    # AFS2 archive: "AFS2", ver=1, offset_size=4, id_size=2, count=1, align=32
    # ids=[0] (2 bytes), offsets=[32, 32+64] (8 bytes) -> header=26 bytes, pad to 32 -> hca
    afs2_head = bytearray(32)
    afs2_head[0:4] = b"AFS2"
    afs2_head[4:8] = bytes([1, 4, 2, 0])
    struct.pack_into("<IH", afs2_head, 8, 1, 32)
    struct.pack_into("<H", afs2_head, 16, 0)
    struct.pack_into("<II", afs2_head, 18, 32, 32 + len(hca))
    afs2 = bytes(afs2_head) + bytes(hca)

    strings = b"\x00CueSheetSynth\x00"
    rows_off_rel = 24  # 32 - 8
    strings_off_rel = rows_off_rel + 8
    bin_off_rel = strings_off_rel + len(strings)
    table_size = bin_off_rel + len(afs2)

    utf_head = bytearray(32)
    utf_head[0:4] = b"@UTF"
    struct.pack_into(">I", utf_head, 4, table_size)
    utf_head[8] = 1  # UTF-8
    utf_head[9] = 0
    struct.pack_into(">HIIIHHI", utf_head, 10, rows_off_rel, strings_off_rel, bin_off_rel, 1, 2, 4, 2)
    row_pad = b"\x00" * 8
    return bytes(utf_head) + row_pad + strings + afs2


def make_synthetic_usm_bytes() -> bytes:
    """Build a minimal valid `CRID` USM with header + two `@SFV` MPEG video chunks."""
    def make_chunk(fourcc: bytes, payload_type: int, body: bytes) -> bytes:
        cri_hdr = bytearray(24)
        struct.pack_into(">HH", cri_hdr, 2, 24, 0)  # data_offset=24, pad=0
        cri_hdr[9] = payload_type
        chunk_payload = bytes(cri_hdr) + body
        return fourcc + struct.pack(">I", len(chunk_payload)) + chunk_payload

    crid = make_chunk(b"CRID", 1, b"synth_crid_meta\x00")
    sfv_hdr = make_chunk(b"@SFV", 1, b"synth_sfv_hdr\x00\x00\x00")
    mpeg_seq = b"\x00\x00\x01\xB3\x24\x01\x48\x15"
    mpeg_pic = b"\x00\x00\x01\x00\x00\x0F\xFF\xF8"
    sfv_f0 = make_chunk(b"@SFV", 0, mpeg_seq)
    sfv_f1 = make_chunk(b"@SFV", 0, mpeg_pic)
    return crid + sfv_hdr + sfv_f0 + sfv_f1


def make_synthetic_moc3_bytes() -> bytes:
    buf = bytearray(128)
    buf[0:4] = b"MOC3"
    buf[4] = 2  # Cubism 3.3
    buf[5] = 0  # little-endian
    struct.pack_into("<I", buf, 64, 96)
    return bytes(buf)


def compute_all_golden_outputs(cfg: GameConfig | None = None) -> dict[str, dict[str, Any]]:
    c = cfg or load_game_config()
    bundle_codec = BundleContainerCodec(c)
    unity_payload = make_synthetic_unityfs_payload()
    wrapped_obf = bundle_codec.encrypt_bytes(unity_payload, obfuscate=True)
    dec_obf = bundle_codec.decrypt_bytes(wrapped_obf, source="synth.bundle")

    manifest_parser = ManifestParser(c)
    manifest_info = manifest_parser.parse_bytes(make_synthetic_manifest_bytes(c), source="synth_manifest")

    master_codec = MasterDataCodec(c, key=SYNTHETIC_TEST_KEY, iv=SYNTHETIC_TEST_IV)
    master_tables = master_codec.decode_tables(make_synthetic_master_ciphertext(c), source="synth_master")

    acb_parsed = CriAcbParser(c).parse_acb_bytes(make_synthetic_acb_bytes(), source="synth.acb")
    usm_meta, usm_es = CriUsmParser(c).parse_usm(make_synthetic_usm_bytes(), source="synth.usm")
    moc_parsed = Live2DMocParser(c).parse_moc3_header(make_synthetic_moc3_bytes(), source="synth.moc3")

    return {
        "bundle_container": {
            "wrapped_prefix_hex": wrapped_obf[:16].hex(),
            "header": bundle_codec.parse_unityfs_header(dec_obf, source="synth.bundle"),
        },
        "manifest_assetbundleinfo": dataclasses.asdict(manifest_info),
        "master_data": master_tables,
        "cri_acb_hca": acb_parsed,
        "cri_usm": {**usm_meta, "elementary_hex": usm_es.hex()},
        "live2d_moc3": moc_parsed,
    }
