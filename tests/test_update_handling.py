"""Tests for Phase 6: update detection, isolated staging pipeline, schema/signal diff, and no auto-promotion."""

from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

from src.core.config import load_game_config
from src.core.schema_diff import diff_schema_snapshots
from tools.re.dump_parser import sha256_file
from tools.re.update_check import check_for_update


class UpdateHandlingTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cfg = load_game_config()

    def test_same_version_reports_no_update(self) -> None:
        res = check_for_update(self.cfg.game_id)
        self.assertFalse(res["update_detected"])
        self.assertFalse(res["auto_promoted"])
        self.assertEqual(res["candidate_version"], res["baseline_version"])

    def test_enum_and_type_addition_removal_diff(self) -> None:
        old_snap = {
            "pinned_version": "7.1.0",
            "source_dump_sha256": "11" * 32,
            "target_types": {
                "Sekai.AssetBundleCategory": {
                    "kind": "enum",
                    "enum_members": [
                        {"name": "StartApp", "value": 0},
                        {"name": "Tutorial", "value": 1},
                    ],
                    "fields": [],
                    "constants": [],
                },
                "Sekai.LegacyHelper": {
                    "kind": "class",
                    "enum_members": [],
                    "fields": [],
                    "constants": [],
                },
            },
        }
        new_snap = {
            "pinned_version": "7.2.0",
            "source_dump_sha256": "22" * 32,
            "target_types": {
                "Sekai.AssetBundleCategory": {
                    "kind": "enum",
                    "enum_members": [
                        {"name": "StartApp", "value": 0},
                        {"name": "Tutorial", "value": 2},
                        {"name": "Streaming", "value": 3},
                    ],
                    "fields": [],
                    "constants": [],
                },
                "Sekai.NewStreamingCatalog": {
                    "kind": "class",
                    "enum_members": [],
                    "fields": [],
                    "constants": [],
                },
            },
        }
        diff = diff_schema_snapshots(old_snap, new_snap)
        self.assertTrue(diff["has_changes"])
        self.assertEqual(diff["added_types"], ["Sekai.NewStreamingCatalog"])
        self.assertEqual(diff["removed_types"], ["Sekai.LegacyHelper"])
        ec = diff["modified_types"]["Sekai.AssetBundleCategory"]["enum_changes"]
        self.assertEqual(ec["added"], {"Streaming": 3})
        self.assertEqual(ec["changed"], {"Tutorial": {"old": 1, "new": 2}})

    def test_simulated_version_bump_end_to_end_staging_diff_and_no_autopromote(self) -> None:
        config_sha_before = sha256_file(self.cfg.config_path)
        baseline_snap_path = self.cfg.generated_dir / "schema_snapshot.json"
        snap_sha_before = sha256_file(baseline_snap_path)

        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            staging_root = tmp_path / "staging"
            report_dir = tmp_path / "reports"

            res = check_for_update(
                self.cfg.game_id,
                candidate_version="7.2.0-sim",
                simulate_bump=True,
                staging_root=staging_root,
                report_dir=report_dir,
            )

            self.assertTrue(res["update_detected"])
            self.assertFalse(res["auto_promoted"])
            self.assertEqual(res["candidate_version"], "7.2.0-sim")

            # Verify isolated staging pipeline artifacts
            staged_dir = staging_root / "7.2.0-sim"
            self.assertTrue((staged_dir / "schema.json").is_file())
            self.assertTrue((staged_dir / "re_run_manifest.json").is_file())
            self.assertTrue((staged_dir / "generated" / "schema_snapshot.json").is_file())
            self.assertTrue((staged_dir / "generated" / "pjsekai_types.py").is_file())
            self.assertTrue((staged_dir / "generated" / "PjskGeneratedTypes.cs").is_file())

            # Verify schema diff detected every mutation category
            totals = res["schema_diff"]["totals"]
            self.assertGreaterEqual(totals["added_fields"], 1)
            self.assertGreaterEqual(totals["removed_fields"], 1)
            self.assertGreaterEqual(totals["renamed_fields"], 1)
            self.assertGreaterEqual(totals["retyped_fields"], 1)
            self.assertGreaterEqual(totals["offset_changed_fields"], 1)
            self.assertGreaterEqual(totals["constant_changes"], 1)

            mod = res["schema_diff"]["modified_types"]
            self.assertEqual(
                mod["LiveEffectBehaviour"]["renamed_fields"][0]["new_name"],
                "attachBoneName",
            )
            self.assertEqual(
                mod["Sekai.AssetBundleElement"]["retyped_fields"][0]["new_type"],
                "ulong",
            )
            self.assertEqual(
                mod["Sekai.AssetBundleManager"]["constant_changes"]["changed"]["CRYPT_BUFFER_SIZE"],
                {"old": 128, "new": 256},
            )

            # Verify format signal diffs and impact flagging
            sig_names = {s["signal"] for s in res["signal_diffs"]}
            self.assertIn("container.CRYPT_BUFFER_SIZE", sig_names)
            self.assertIn("container.sample_header_flags_hex", sig_names)
            self.assertIn("manifest.top_keys", sig_names)

            impact = res["impact"]
            self.assertEqual(impact["severity"], "breaking")
            self.assertTrue(impact["has_breaking_changes"])
            self.assertIn("bundle_container", impact["impacted_formats"])
            self.assertIn("manifest_assetbundleinfo", impact["impacted_formats"])
            self.assertIn("animations_and_timelines", impact["impacted_formats"])
            self.assertIn("BundleContainerCodec", impact["impacted_parsers"])
            self.assertIn("ManifestParser", impact["impacted_parsers"])

            # Verify baseline golden tests passed while incompatible candidate bundle failed loudly
            val = res["validation"]
            self.assertTrue(val["golden_suite_passed"])
            self.assertFalse(val["candidate_bundle_check"]["passed"])
            self.assertIn("BundleContainer.crypt_flags", val["candidate_bundle_check"]["error"])

            # Verify report written
            report_file = report_dir / "update-7.2.0-sim.md"
            self.assertTrue(report_file.is_file())
            report_text = report_file.read_text(encoding="utf-8")
            self.assertIn("Client Update Assessment Report — `7.2.0-sim`", report_text)
            self.assertIn("BREAKING", report_text)
            self.assertIn("attachBoneName", report_text)
            self.assertIn("CRYPT_BUFFER_SIZE", report_text)

        # Verify zero auto-promotion: games/pjsekai.yaml and /generated/ are untouched
        self.assertEqual(sha256_file(self.cfg.config_path), config_sha_before)
        self.assertEqual(sha256_file(baseline_snap_path), snap_sha_before)


if __name__ == "__main__":
    unittest.main()
