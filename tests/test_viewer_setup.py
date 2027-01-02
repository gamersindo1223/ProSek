import json
from pathlib import Path
import unittest
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from contextlib import redirect_stderr
from io import StringIO

from tools.export_mv_data import simplify
from tools.export_viewer_data import _load_mv_data_docs, validate_setup


class SetupTests(unittest.TestCase):
    def setUp(self):
        self.doc = simplify({
            'id': 97, 'characterInfos': [
                {'id': 4, 'isHeelOffset': True, 'musicItemInfos': [{'id': 5, 'useNonDefaultShader': 1}]},
                {'id': 4, 'isInsertCharacter': 1},
            ],
            'cameraInfo': {'subCameraResolution': 2, 'propCameraFixedFov': 45, 'isRenderManyCharacter': 1},
            'stageInfo': {'id': 7, 'stageDecorationInfos': [{'id': 0}, {'id': 9}, {'id': 9}], 'inheritStage': 1},
            'postEffectInfo': {'SaturationBlurType': 2}, 'cutinInfo': {'ChildIds': [200001]},
        })

    def test_preserves_slots_and_authored_controls(self):
        doc = self.doc
        validate_setup(doc, 97)
        self.assertEqual(doc['stageDecorationIds'], [0, 9, 9])
        self.assertEqual(doc['cutinInfo'], {'ChildIds': [200001], 'ParentId': 0})
        self.assertEqual(doc['subCameraResolution'], 2)
        self.assertEqual(doc['propCameraFixedFov'], 45)
        self.assertEqual(doc['postEffectInfo']['SaturationBlurType'], 2)
        self.assertTrue(doc['characters'][0]['musicItemInfos'][0]['useNonDefaultShader'])
        self.assertTrue(doc['characters'][1]['isInsertCharacter'])
        self.assertIs(type(doc['characters'][0]['isHeelOffset']), int)
        self.assertEqual(simplify({'id': 60})['cutinInfo']['ChildIds'], [])

    def test_cut_in_group_marker_is_not_a_self_link(self):
        for parent, children in [(0, []), (8, []), (97, [200001, 200002])]:
            validate_setup({**self.doc, 'cutinInfo': {'ParentId': parent, 'ChildIds': children}}, 97)
        for parent, children in [(97, []), (97, [1, 1]), (0, [1, 1]), (3, [1, 1]), (0, [97]), (97, [97]), (97, [0]),
                                 (100000000, []), (0, ['1']), (0, [True]), (0, [1] * 129)]:
            with self.subTest(parent=parent, children=children), self.assertRaises(ValueError):
                validate_setup({**self.doc, 'cutinInfo': {'ParentId': parent, 'ChildIds': children}}, 97)

    def test_reject_bad_stage_and_cast(self):
        for patch in [{'id': 99}, {'stageId': -2}, {'version': 33}, {'characters': []}, {'stageDecorationIds': ['9']},
                      {'characters': [{'id': 7, 'isInsertCharacter': True}]}, {'characters': [{'id': 1}] * 129},
                      {'skipBaseStageLoad': 'false'}, {'propCameraFixedFov': float('nan')}]:
            with self.subTest(patch=patch), self.assertRaises(ValueError):
                validate_setup({**self.doc, **patch}, 97)

    def test_bad_sidecars_are_not_projected(self):
        with TemporaryDirectory() as folder, redirect_stderr(StringIO()):
            root = Path(folder)
            cfg = SimpleNamespace(raw={'paths': {'mv_data_dir': folder}}, resolve_path=Path)
            for filename in ('0097', '0098', '97', '100600'):
                (root / (filename + '.json')).write_text(json.dumps(self.doc), encoding='utf8')
            (root / '0010.json').write_text('{', encoding='utf8')
            (root / '0020.json').write_text(' ' * 262145, encoding='utf8')
            self.assertEqual(_load_mv_data_docs(cfg), {97: self.doc})
