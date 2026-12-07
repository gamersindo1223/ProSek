"""Golden-file, round-trip, loud-failure, and determinism tests (`PLAN.md` §5 & §6)."""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path

from src.core.config import load_game_config
from src.core.errors import AssetParseError
from src.game.pjsekai import (
    BundleContainerCodec,
    CriAcbParser,
    CriUsmParser,
    Live2DMocParser,
    ManifestParser,
    MasterDataCodec,
)
from tests.fixtures import (
    SYNTHETIC_TEST_IV,
    SYNTHETIC_TEST_KEY,
    compute_all_golden_outputs,
    make_synthetic_manifest_bytes,
    make_synthetic_unityfs_payload,
)
from tools.codegen.generate import run_codegen

GOLDEN_DIR = Path(__file__).resolve().parent / "golden"


class GoldenAndRoundTripTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cfg = load_game_config()

    def test_all_parsers_match_golden_files_exactly(self) -> None:
        computed = compute_all_golden_outputs(self.cfg)
        for name, actual in computed.items():
            golden_path = GOLDEN_DIR / f"{name}.json"
            self.assertTrue(
                golden_path.is_file(),
                f"Missing golden file {golden_path}; run `python tools/update_goldens.py --update-golden`",
            )
            expected = json.loads(golden_path.read_text(encoding="utf-8"))
            self.assertEqual(actual, expected, f"Golden mismatch for parser {name!r}")

    def test_bundle_container_round_trip_both_modes(self) -> None:
        codec = BundleContainerCodec(self.cfg)
        plain = make_synthetic_unityfs_payload()

        enc_obf = codec.encrypt_bytes(plain, obfuscate=True)
        self.assertNotEqual(enc_obf[4:12], plain[:8])
        self.assertEqual(codec.decrypt_bytes(enc_obf, source="rt_obf"), plain)

        enc_plain = codec.encrypt_bytes(plain, obfuscate=False)
        self.assertEqual(enc_plain[4:12], plain[:8])
        self.assertEqual(codec.decrypt_bytes(enc_plain, source="rt_plain"), plain)

    def test_manifest_round_trip(self) -> None:
        parser = ManifestParser(self.cfg)
        raw1 = make_synthetic_manifest_bytes(self.cfg)
        parsed1 = parser.parse_bytes(raw1, source="rt_manifest_1")
        raw2 = parser.serialize_bytes(parsed1)
        parsed2 = parser.parse_bytes(raw2, source="rt_manifest_2")
        self.assertEqual(parsed1, parsed2)

    def test_master_data_round_trip(self) -> None:
        codec = MasterDataCodec(self.cfg, key=SYNTHETIC_TEST_KEY, iv=SYNTHETIC_TEST_IV)
        sample = b"\x81\xa4test\x92\x01\x02"
        cipher = codec.encrypt_bytes(sample)
        self.assertEqual(codec.decrypt_bytes(cipher, source="rt_master"), sample)

    def test_loud_failures_include_file_offset_expected_actual(self) -> None:
        bcodec = BundleContainerCodec(self.cfg)
        with self.assertRaises(AssetParseError) as ctx:
            bcodec.decrypt_bytes(b"\x99\x00\x00\x00abcdef", source="bad_flags.bundle")
        err = ctx.exception
        self.assertEqual(err.file, "bad_flags.bundle")
        self.assertEqual(err.offset, 0)
        self.assertIsNotNone(err.expected)
        self.assertEqual(err.actual, 0x99)

        with self.assertRaises(AssetParseError) as ctx2:
            bcodec.parse_unityfs_header(b"UnityFS\x00\x00\x00\x00\x99" + b"\x00" * 40, source="bad_ver.unityfs")
        self.assertEqual(ctx2.exception.offset, 8)
        self.assertEqual(ctx2.exception.actual, 0x99)

        mcodec = MasterDataCodec(self.cfg, key=SYNTHETIC_TEST_KEY, iv=SYNTHETIC_TEST_IV)
        with self.assertRaises(AssetParseError) as ctx3:
            mcodec.decrypt_bytes(b"short_not_16", source="bad_master.bin")
        self.assertEqual(ctx3.exception.file, "bad_master.bin")
        self.assertEqual(ctx3.exception.offset, 0)

        with self.assertRaises(AssetParseError) as ctx4:
            CriAcbParser(self.cfg).parse_acb_bytes(b"NOPE" + b"\x00" * 40, source="bad.acb")
        self.assertEqual(ctx4.exception.offset, 0)

        with self.assertRaises(AssetParseError) as ctx5:
            CriUsmParser(self.cfg).parse_usm(b"NOPE" + b"\x00" * 40, source="bad.usm")
        self.assertEqual(ctx5.exception.offset, 0)

        with self.assertRaises(AssetParseError) as ctx6:
            Live2DMocParser(self.cfg).parse_moc3_header(b"MOC3\x99\x00" + b"\x00" * 80, source="bad.moc3")
        self.assertEqual(ctx6.exception.offset, 4)

    def test_codegen_is_byte_deterministic(self) -> None:
        schema_path = self.cfg.dump_dir / "schema.json"
        if not schema_path.is_file():
            self.skipTest(f"Local dump schema absent at {schema_path}; run tools/re/run.py first")
        schema = json.loads(schema_path.read_text(encoding="utf-8"))
        with tempfile.TemporaryDirectory() as d1, tempfile.TemporaryDirectory() as d2:
            h1 = run_codegen(schema, self.cfg, out_dir=Path(d1), sync_unity=False)
            h2 = run_codegen(schema, self.cfg, out_dir=Path(d2), sync_unity=False)
            self.assertEqual(h1, h2)


if __name__ == "__main__":
    unittest.main()
