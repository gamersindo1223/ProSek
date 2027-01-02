"""Local metadata only: no bundles, network or installed catalogs are needed."""
import json
import tempfile
import unittest
from pathlib import Path

from tools.export_wardrobe import export_wardrobe


class WardrobeTest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)

    def put(self, name, data):
        (self.root / (name + '.json')).write_text(json.dumps(data), encoding='utf-8')

    def test_absent_optional_metadata(self):
        self.assertIsNone(export_wardrobe(self.root, self.root))
        self.assertFalse((self.root / 'wardrobe.json').exists())

    def test_filter_and_join(self):
        self.put('songs', {'characterUnits': [dict(gameCharacterId=3, unit='a', id=8),
                                             dict(gameCharacterId=3, unit='b', id=11)]})
        self.put('gameCharacters', [dict(id=3, figure='ladies', breastSize='small')])
        items = [('body', '01/0023'), ('hair', '01/0000'), ('head', '03/a01'),
                 ('head', '03/a02'), ('head', '03/a03'), ('head', '03/a04')]
        self.put('costume3ds', [dict(id=i, partType=part, characterId=3, name='試着' + str(i))
                                for i, (part, _) in enumerate(items, 1)])
        page = [dict(costume3dId=i, unit='a', assetbundleName=spec,
                     colorAssetbundleName='variant' if i == 6 else '')
                for i, (_, spec) in enumerate(items, 1)]
        self.put('costume3dModels', [page, dict(page[0], unit='b'), dict(page[0], unit='unknown')])
        self.put('costume3dModelNotAvailablePatterns', [dict(headCostume3dId=4, hairCostume3dId=2, unit='a')])
        paths = ['v2/body/01/0023/ladies_small', 'v2/face/01/0000', '/head_optional/03/a01',
                 'v2/head_optional/03/a02', 'v2/head_optional/03/a03', 'v2/head_optional/03/a04']
        self.put('manifest_index', {'bundles': [dict(name='live_pv/model/character' + p,
                                                     cached=not p.endswith('a03')) for p in paths]})
        path = export_wardrobe(self.root, self.root)
        self.assertIsNotNone(path)
        data = json.loads(path.read_text(encoding='utf-8'))
        self.assertEqual(data['version'], 1)
        self.assertEqual(data['items'], [
            dict(part='body', spec='01/0023/ladies_small', name='試着1', owners=[8, 11]),
            dict(part='face', spec='01/0000', name='試着2', owners=[8]),
            dict(part='head', spec='03/a01', name='試着3', owners=[8]),
        ])
