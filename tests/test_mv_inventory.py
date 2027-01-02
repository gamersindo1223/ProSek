import json
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import patch

from generated.pjsekai_types import MasterDataConstants
from src.core.config import load_game_config
from src.game.pjsekai import resolve_store_relpath
from tools import sync_store
from tools.mv_inventory import merge_local_index, related, relative, song_supplement, write_supplement


class MvInventoryTest(unittest.TestCase):
    def setUp(self):
        self.tmp = TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.cfg = SimpleNamespace(store_root=self.root, raw=load_game_config().raw)
        self.paths = self.cfg.raw['bundles']['templates']
        self.catalog = {'source': 'old', 'songs': [{'id': 4}]}
        self.info = SimpleNamespace(version='2.1.0.3', bundles={})
        self.tables = {
            'versions': {'assetVersion': self.info.version, 'dataVersion': '2.1.0.4'},
            'musics': [dict(id=96, releaseConditionId=7, title='Song', pronunciation='song', creatorArtistId=2,
                            fillerSec=8.1, publishedAt=555, assetbundleName='cover', liveStageId=1)],
            'musicArtists': [dict(id=2, name='Artist')],
            'musicVideoCharacters': [dict(musicId=96, seq=2, gameCharacterUnitId=6), dict(musicId=96, seq=1, gameCharacterUnitId=31)],
            'musicCategories': [dict(musicId=96, musicCategoryName='mv')],
            'musicVocals': [dict(id=12, musicId=96, seq=1, musicVocalType='original', assetbundleName='voice')]
        }
        for i, kind in enumerate(('camera', 'character')):
            entry = SimpleNamespace(cacheDirectoryName='beef', cacheFileName=f'{i:032x}', fileSize=9)
            self.info.bundles[self.paths['timeline'].format(music_id=96, kind=kind)] = entry
            path = self.root / relative(entry)
            path.parent.mkdir(exist_ok=True)
            path.write_bytes(bytes(9 + i * self.cfg.raw['formats']['bundle_container']['prefix_size']))
        for category, key in [('jacket', 'cover'), ('music_short', 'voice')]:
            self.info.bundles[self.paths[category].format(assetbundle_name=key)] = object()

    def build(self, now=555):
        for key, val in self.tables.items():
            (self.root / (key + '.json')).write_text(json.dumps(val), encoding='utf8')
        return song_supplement(self.cfg, self.info, self.root, self.catalog, now)

    def test_paths_follow_generated_metadata_and_config(self):
        cfg = SimpleNamespace(raw={'game': {'package_id': 'app.example'}, 'paths': {'device_game_store_subdir': 'other/content'}})
        store, master = sync_store.device_paths(cfg)
        self.assertEqual(master, store.parent / MasterDataConstants.sizeoffs)
        self.assertEqual(store.parts[-3:], ('app.example', 'other', 'content'))
        cfg.raw['paths']['device_game_store_subdir'] = 'other/../content'
        with self.assertRaises(ValueError):
            sync_store.device_paths(cfg)
        with self.assertRaises(ValueError):
            relative(SimpleNamespace(cacheDirectoryName='../', cacheFileName='abc'))

    def test_dry_run_cannot_pull_or_reindex(self):
        with patch.object(sync_store, 'device_listing', return_value=[]), patch.object(sync_store, '_adb') as adb, \
                patch.object(sync_store.subprocess, 'run') as process:
            sync_store.main(['--dry-run', '--master', '--index'])
            adb.assert_not_called()
            process.assert_not_called()

    def test_join_is_additive_and_has_no_invented_stage(self):
        delta = self.build()
        self.assertEqual(len(delta['songs']), 1)
        row = delta['songs'][0]
        self.assertEqual((row['title'], row['artist'], row['mvCharacters'], row['releaseConditionId']), ('Song', 'Artist', [31, 6], 7))
        self.assertFalse({'stageId', 'skipBaseStage', 'cameraBundle', 'audioCached'} & row.keys())
        file = self.root / 'result.json'
        write_supplement(file, delta)
        write_supplement(file, delta)
        with self.assertRaises(FileExistsError):
            write_supplement(file, {**delta, 'dataVersion': '2.1.0.5'})
        self.assertEqual(json.loads(file.read_bytes()), delta)
        self.catalog['songs'].append({'id': row['id']})
        self.assertEqual(self.build()['songs'], [])

    def test_unpublished_mismatched_or_incomplete_inputs(self):
        self.assertEqual(self.build(554)['songs'], [])
        self.tables['versions']['assetVersion'] = 'different'
        with self.assertRaises(ValueError):
            self.build()
        self.tables['versions']['assetVersion'] = self.info.version
        self.tables['musicVideoCharacters'][0]['seq'] = 1
        with self.assertRaises(ValueError):
            self.build()
        self.tables['musicVideoCharacters'][0]['seq'] = 2
        file = self.root / relative(next(iter(self.info.bundles.values())))
        file.write_bytes(bytes(4))
        self.assertEqual(self.build()['songs'], [])
        file.unlink()
        self.assertEqual(self.build()['songs'], [])

    def test_local_index_merge_is_versioned_and_dependency_first(self):
        info = SimpleNamespace(version=self.info.version, bundles={})
        cfg = SimpleNamespace(store_root=self.root, desktop_store_root=self.root / 'desktop', raw=load_game_config().raw)
        camera = self.paths['timeline'].format(music_id=96, kind='camera')
        character = self.paths['timeline'].format(music_id=96, kind='character')
        rows = [
            {'name': camera, 'size': 9},
            {'name': character, 'size': 9, 'deps': [camera]},
        ]
        for row in rows:
            folder, filename = resolve_store_relpath(row['name'], cfg)
            path = self.root / folder / filename
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(bytes(row['size'] + cfg.raw['formats']['bundle_container']['prefix_size']))
        sidecar = self.root / 'prosek' / 'mv_local_index.json'
        sidecar.parent.mkdir()
        sidecar.write_text(json.dumps({'baseVersion': info.version, 'bundles': rows}), encoding='utf8')
        added, edges = merge_local_index(cfg, info, self.root / 'AssetBundleInfo')
        self.assertEqual((added, edges), (2, 1))
        self.assertEqual(info.bundles[character].dependencies, [camera])
        sidecar.write_text(json.dumps({'baseVersion': 'different', 'bundles': rows}), encoding='utf8')
        with self.assertRaises(ValueError):
            merge_local_index(cfg, SimpleNamespace(version=self.info.version, bundles={}), self.root / 'AssetBundleInfo')

    def test_slots_and_track_kinds_come_from_data(self):
        timeline = self.paths['timeline']
        marker = timeline.format(music_id=96, kind='new_kind')
        cut = timeline.format(music_id=96, kind='cutin')
        doc = dict(id=96, characters=[{'id': 1}], stageId=6, skipBaseStageLoad=True,
                   stageDecorationIds=[0, 7, 7], hasCameraDecoration=True, cutinInfo={'ChildIds': [80]})
        result = related(self.paths, [marker, cut], 96, doc)
        self.assertIn(marker, result)
        self.assertIn(cut, result)
        self.assertIn(self.paths['stage_decoration'].format(id=7), result)
        self.assertIn(self.paths['camera_decoration'].format(id=96), result)
        self.assertIn(self.paths['mv_data'].format(music_id=80), result)
        self.assertNotIn(self.paths['stage'].format(stage_id=6), result)
        self.assertNotIn(timeline.format(music_id=80, kind='camera'), result)

    def test_mobile_etc_converts_to_desktop_rgba(self):
        from UnityPy.classes import Texture2D
        from UnityPy.enums import TextureFormat as Format
        from tools.make_desktop_bundles import desktop_texture
        settings = self.cfg.raw['formats']['textures']
        for fmt, size in ((Format.ETC_RGB4, 8), (Format.ETC2_RGB, 8), (Format.ETC2_RGBA1, 8), (Format.ETC2_RGBA8, 16)):
            tex = Texture2D(bytes(size), size, 4, 1, True, 0, 'test', 2, fmt, None, 4, m_MipCount=1)
            self.assertTrue(desktop_texture(tex, set(settings['mobile_compressed_format_ids']), settings['rgba32_format_id']))
            self.assertEqual((tex.m_TextureFormat, len(tex.image_data)), (Format.RGBA32, 64))
            self.assertFalse(desktop_texture(tex, set(settings['mobile_compressed_format_ids']), settings['rgba32_format_id']))
