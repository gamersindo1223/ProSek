"""End-to-end real-asset smoke test (`PLAN.md` §6)."""

from __future__ import annotations

import io
import tempfile
import unittest
import wave
from pathlib import Path

from src.core.config import load_game_config
from src.core.unity_assets import UnityAssetParser
from src.game.pjsekai import BundleContainerCodec, CriAcbParser, Live2DMocParser, resolve_store_file
from tools.decode_audio import decode_acb_to_wav, extract_acb_bytes


class RealAssetSmokeTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cfg = load_game_config()
        if not cls.cfg.store_root.is_dir():
            raise unittest.SkipTest(
                f"Local game asset store absent at {cls.cfg.store_root}; configure PROSEK_STORE to run real smoke tests"
            )
        cls.parser = UnityAssetParser(cls.cfg)

    def test_end_to_end_character_model_textures_animation_audio_live2d(self) -> None:
        samples = self.cfg.raw["performance_targets"]["benchmark_samples"]

        # 1. Model + Skeleton + Skin Weights (Body + Face merged)
        model = self.parser.load_merged_character_model(21)
        self.assertGreater(model.total_vertices, 5000)
        self.assertGreater(model.total_triangles, 5000)
        self.assertGreater(len(model.nodes), 100)
        self.assertLess(model.worst_bind_delta_m, 0.01)
        skinned = [m for m in model.meshes if m.weights is not None and m.joints is not None]
        self.assertGreater(len(skinned), 0)

        # 2. Compressed GPU Texture (ASTC -> RGBA8888)
        card_textures = self.parser.parse_textures(samples["card"])
        self.assertGreater(len(card_textures), 0)
        tex0 = card_textures[0]
        self.assertGreater(tex0.width, 0)
        self.assertGreater(tex0.height, 0)
        self.assertEqual(len(tex0.rgba_bytes), tex0.width * tex0.height * 4)

        # 3. Animation Clip (non-zero duration & unpacked transform tracks)
        clips = self.parser.parse_animations(samples["timeline_character"])
        motion = next((c for c in clips if c.name.startswith("motion_")), clips[0])
        self.assertGreater(motion.duration, 100.0)
        self.assertEqual(motion.sample_rate, 60.0)
        self.assertGreater(len(motion.tracks), 50)

        # 4. Audio (CRI ACB -> HCA header + real PCM WAV samples)
        acb_bytes = extract_acb_bytes(samples["audio"], self.cfg)
        acb_info = CriAcbParser(self.cfg).parse_acb_bytes(acb_bytes, source=samples["audio"])
        self.assertIsNotNone(acb_info["hca"])
        self.assertGreater(acb_info["hca"]["sample_count"], 1_000_000)
        with tempfile.TemporaryDirectory() as tmp:
            wav_path = Path(tmp) / "smoke.wav"
            decode_acb_to_wav(acb_bytes, wav_path, self.cfg)
            with wave.open(str(wav_path), "rb") as wf:
                self.assertGreater(wf.getnframes(), 1_000_000)
                self.assertEqual(wf.getnchannels(), 2)

        # 5. Live2D moc3 + atlas
        import UnityPy

        UnityPy.config.FALLBACK_UNITY_VERSION = str(self.cfg.raw["game"]["unity_version"])
        l2d_path = resolve_store_file(samples["live2d"], self.cfg)
        dec = BundleContainerCodec(self.cfg).decrypt_bytes(l2d_path.read_bytes(), source=l2d_path)
        env = UnityPy.load(io.BytesIO(dec))
        moc_found = False
        moc_ext = str(self.cfg.raw["formats"]["live2d"]["moc_extension"])
        for obj in env.objects:
            if obj.type.name == "TextAsset":
                ta = obj.read()
                if ta.m_Name.endswith(moc_ext):
                    moc_hdr = Live2DMocParser(self.cfg).parse_moc3_header(
                        ta.m_Script.encode("utf-8", "surrogateescape"),
                        source=l2d_path,
                    )
                    self.assertEqual(moc_hdr["version"], 2)
                    moc_found = True
        self.assertTrue(moc_found)


if __name__ == "__main__":
    unittest.main()
