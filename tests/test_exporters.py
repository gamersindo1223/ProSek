"""Exporter re-import verification tests for glTF 2.0 (.glb) and Binary FBX (7400) (`PLAN.md` §6 & §8)."""

from __future__ import annotations

import tempfile
import unittest
from pathlib import Path

import numpy as np

from src.core.config import load_game_config
from src.core.exporters import export_fbx, export_glb, read_fbx_summary, read_glb_summary
from src.core.unity_assets import (
    ParsedAnimation,
    ParsedMaterial,
    ParsedModel,
    ParsedSubMesh,
    ParsedTexture,
    TransformNode,
    TransformTrack,
    UnityAssetParser,
    crc32_path,
)


def _make_synthetic_skinned_model_and_anim() -> tuple[ParsedModel, ParsedAnimation]:
    nodes = [
        TransformNode(
            index=0,
            name="Root",
            parent_index=-1,
            path="",
            path_crc32=crc32_path(""),
            local_position=(0.0, 0.0, 0.0),
            local_rotation=(0.0, 0.0, 0.0, 1.0),
            local_scale=(1.0, 1.0, 1.0),
            world_matrix=np.eye(4, dtype=np.float64),
        ),
        TransformNode(
            index=1,
            name="Spine",
            parent_index=0,
            path="Spine",
            path_crc32=crc32_path("Spine"),
            local_position=(0.0, 1.0, 0.0),
            local_rotation=(0.0, 0.0, 0.0, 1.0),
            local_scale=(1.0, 1.0, 1.0),
            world_matrix=np.eye(4, dtype=np.float64),
        ),
    ]
    positions = np.array([[0, 0, 0], [1, 0, 0], [0, 1, 0], [1, 1, 0]], dtype=np.float32)
    normals = np.array([[0, 0, 1]] * 4, dtype=np.float32)
    uv0 = np.array([[0, 0], [1, 0], [0, 1], [1, 1]], dtype=np.float32)
    indices = np.array([0, 1, 2, 2, 1, 3], dtype=np.uint32)
    joints = np.array([[0, 1, 0, 0]] * 4, dtype=np.uint16)
    weights = np.array([[0.6, 0.4, 0.0, 0.0]] * 4, dtype=np.float32)
    bindposes = np.stack([np.eye(4, dtype=np.float32), np.eye(4, dtype=np.float32)], axis=0)

    # Minimal 1x1 PNG
    from PIL import Image
    import io

    buf = io.BytesIO()
    Image.new("RGBA", (2, 2), (120, 200, 255, 255)).save(buf, format="PNG")
    png_bytes = buf.getvalue()

    submesh = ParsedSubMesh(
        name="QuadBody",
        positions=positions,
        normals=normals,
        uv0=uv0,
        indices=indices,
        joints=joints,
        weights=weights,
        bindposes=bindposes,
        bone_node_indices=[0, 1],
        material_name="MatBody",
    )
    model = ParsedModel(
        name="SynthRig",
        nodes=nodes,
        meshes=[submesh],
        materials={
            "MatBody": ParsedMaterial(
                name="MatBody",
                shader_name="ProSek/Stage",
                base_color=(1.0, 1.0, 1.0, 1.0),
                albedo_texture="TexBody",
                alpha_mode="OPAQUE",
                alpha_cutoff=0.5,
                is_additive=False,
            )
        },
        textures={
            "TexBody": ParsedTexture(
                name="TexBody",
                width=2,
                height=2,
                format_id=4,
                format_name="RGBA32",
                mip_count=1,
                rgba_bytes=b"\x78\xc8\xff\xff" * 4,
                png_bytes=png_bytes,
            )
        },
    )
    anim = ParsedAnimation(
        name="SynthDance",
        duration=2.5,
        sample_rate=60.0,
        is_looping=True,
        binding_count=1,
        tracks=[
            TransformTrack(
                path_crc32=crc32_path("Spine"),
                attribute=1,
                times=np.array([0.0, 1.25, 2.5], dtype=np.float32),
                values=np.array([[0.0, 1.0, 0.0], [0.2, 1.1, 0.0], [0.0, 1.0, 0.0]], dtype=np.float32),
            )
        ],
    )
    return model, anim


class ExporterReimportTest(unittest.TestCase):
    def test_synthetic_glb_and_fbx_reimport_counts_match_exactly(self) -> None:
        model, anim = _make_synthetic_skinned_model_and_anim()
        with tempfile.TemporaryDirectory() as tmp:
            glb_path = Path(tmp) / "synth.glb"
            fbx_path = Path(tmp) / "synth.fbx"

            export_glb(model, glb_path, animations=[anim])
            export_fbx(model, fbx_path, animations=[anim])

            glb_info = read_glb_summary(glb_path)
            self.assertEqual(glb_info["vertex_count"], 4)
            self.assertEqual(glb_info["triangle_count"], 2)
            self.assertEqual(glb_info["skeleton_node_count"], 2)
            self.assertEqual(glb_info["texture_count"], 1)
            self.assertEqual(len(glb_info["animations"]), 1)
            self.assertAlmostEqual(glb_info["animations"][0]["duration"], 2.5, places=3)

            fbx_info = read_fbx_summary(fbx_path)
            self.assertEqual(fbx_info["vertex_count"], 4)
            self.assertEqual(fbx_info["triangle_count"], 2)
            self.assertEqual(fbx_info["bone_count"], 2)
            self.assertEqual(fbx_info["texture_count"], 1)
            self.assertEqual(fbx_info["texture_with_filename_count"], 1)
            self.assertEqual(fbx_info["geom_with_layer_count"], fbx_info["geom_count"])
            self.assertGreaterEqual(fbx_info["pose_count"], 1)
            self.assertTrue(fbx_info["has_global_settings"])
            self.assertTrue(fbx_info["has_definitions"])
            self.assertTrue(fbx_info["has_documents"])
            self.assertTrue(fbx_info["has_footer"])
            self.assertEqual(len(fbx_info["animations"]), 1)
            self.assertAlmostEqual(fbx_info["animations"][0]["duration"], 2.5, places=3)

    def test_real_character_glb_and_fbx_reimport_counts_match_exactly(self) -> None:
        cfg = load_game_config()
        if not cfg.store_root.is_dir():
            self.skipTest(f"Local asset store absent at {cfg.store_root}")

        parser = UnityAssetParser(cfg)
        model = parser.load_merged_character_model(21)
        clips = parser.parse_animations(cfg.raw["performance_targets"]["benchmark_samples"]["timeline_character"])
        motion = next(c for c in clips if c.name.startswith("motion_"))

        with tempfile.TemporaryDirectory() as tmp:
            glb_path = Path(tmp) / "miku_0001.glb"
            fbx_path = Path(tmp) / "miku_0001.fbx"

            export_glb(model, glb_path, animations=[motion])
            export_fbx(model, fbx_path, animations=[motion])

            glb_info = read_glb_summary(glb_path)
            self.assertEqual(glb_info["vertex_count"], model.total_vertices)
            self.assertEqual(glb_info["triangle_count"], model.total_triangles)
            self.assertEqual(glb_info["skeleton_node_count"], len(model.nodes))
            self.assertEqual(glb_info["texture_count"], len(model.textures))
            self.assertEqual(len(glb_info["animations"]), 1)
            self.assertAlmostEqual(glb_info["animations"][0]["duration"], motion.duration, delta=0.05)

            fbx_info = read_fbx_summary(fbx_path)
            self.assertEqual(fbx_info["vertex_count"], model.total_vertices)
            self.assertEqual(fbx_info["triangle_count"], model.total_triangles)
            self.assertEqual(fbx_info["bone_count"], len(model.nodes))
            self.assertEqual(fbx_info["texture_count"], len(model.textures))
            self.assertEqual(fbx_info["texture_with_filename_count"], len(model.textures))
            self.assertEqual(fbx_info["geom_with_layer_count"], fbx_info["geom_count"])
            self.assertGreaterEqual(fbx_info["pose_count"], 1)
            self.assertTrue(fbx_info["has_global_settings"])
            self.assertTrue(fbx_info["has_definitions"])
            self.assertTrue(fbx_info["has_documents"])
            self.assertTrue(fbx_info["has_footer"])
            self.assertEqual(len(fbx_info["animations"]), 1)
            self.assertAlmostEqual(fbx_info["animations"][0]["duration"], motion.duration, delta=0.05)

            # Eye-highlight (_ehl_) material must use MASK alpha mode with red-channel alpha baked into PNG
            ehl_mats = [m for name, m in model.materials.items() if "_ehl_" in name.lower()]
            self.assertGreaterEqual(len(ehl_mats), 1)
            self.assertEqual(ehl_mats[0].alpha_mode, "MASK")

            # Miku's original unified Sekai Face mesh must preserve all 59 blendshapes, UV1, and supplied face lightmaps
            required_shapes = {
                "BS_mouth.mouth_a",
                "BS_mouth.mouth_i",
                "BS_mouth.mouth_u",
                "BS_mouth.mouth_e",
                "BS_mouth.mouth_o",
                "BS_eye.eye_close",
                "BS_eye.eye_wink_L",
                "BS_eye.eye_wink_R",
            }
            self.assertEqual(fbx_info["blendshape_count"], 59)
            self.assertEqual(fbx_info["shape_geom_count"], 59)
            self.assertEqual(glb_info["blendshape_count"], 59)
            self.assertTrue(required_shapes.issubset(set(fbx_info["blendshape_names"])))
            self.assertTrue(required_shapes.issubset(set(glb_info["blendshape_names"])))
            self.assertGreaterEqual(fbx_info["max_uv_layers"], 2)
            self.assertTrue(glb_info["has_uv1"])
            self.assertGreaterEqual(fbx_info["lightmap_link_count"], 9)
            face_mat = model.materials.get("mtl_chr_00")
            self.assertIsNotNone(face_mat)
            self.assertIsNotNone(face_mat.shadow_texture)
            self.assertIsNotNone(face_mat.value_texture)
            self.assertEqual(face_mat.face_shadow_texture, "faceSdf")

    def test_shadow_off_import_export_option(self) -> None:
        model, _ = _make_synthetic_skinned_model_and_anim()
        with tempfile.TemporaryDirectory() as tmp:
            glb_path = Path(tmp) / "synth_shadow_off.glb"
            fbx_path = Path(tmp) / "synth_shadow_off.fbx"
            glb_rep = export_glb(model, glb_path, shadow_off=True)
            fbx_rep = export_fbx(model, fbx_path, shadow_off=True)
            self.assertTrue(glb_rep["shadow_off"])
            self.assertTrue(fbx_rep["shadow_off"])
            self.assertIn(b"KHR_materials_unlit", glb_path.read_bytes())
            self.assertIn(b"SekaiShadowOff", fbx_path.read_bytes())
            self.assertEqual(read_glb_summary(glb_path)["vertex_count"], 4)
            self.assertEqual(read_fbx_summary(fbx_path)["vertex_count"], 4)

    def test_real_stage_glb_and_fbx_preserve_hierarchy_nodes(self) -> None:
        cfg = load_game_config()
        if not cfg.store_root.is_dir():
            self.skipTest(f"Local asset store absent at {cfg.store_root}")

        parser = UnityAssetParser(cfg)
        stage = parser.parse_model_bundle(cfg.raw["performance_targets"]["benchmark_samples"]["stage"])
        self.assertTrue(any(sm.node_index is not None for sm in stage.meshes))

        with tempfile.TemporaryDirectory() as tmp:
            glb_path = Path(tmp) / "stage.glb"
            fbx_path = Path(tmp) / "stage.fbx"
            export_glb(stage, glb_path)
            export_fbx(stage, fbx_path)

            glb_info = read_glb_summary(glb_path)
            self.assertEqual(glb_info["vertex_count"], stage.total_vertices)
            self.assertEqual(glb_info["triangle_count"], stage.total_triangles)
            self.assertEqual(glb_info["skeleton_node_count"], len(stage.nodes))

            fbx_info = read_fbx_summary(fbx_path)
            self.assertEqual(fbx_info["vertex_count"], stage.total_vertices)
            self.assertEqual(fbx_info["triangle_count"], stage.total_triangles)
            self.assertEqual(fbx_info["bone_count"], len(stage.nodes))
            self.assertEqual(fbx_info["texture_with_filename_count"], len(stage.textures))
            self.assertEqual(fbx_info["geom_with_layer_count"], fbx_info["geom_count"])
            self.assertTrue(fbx_info["has_global_settings"])
            self.assertTrue(fbx_info["has_definitions"])
            self.assertTrue(fbx_info["has_documents"])
            self.assertTrue(fbx_info["has_footer"])


if __name__ == "__main__":
    unittest.main()
