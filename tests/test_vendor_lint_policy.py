"""Exercise the actual lint, including its path and redaction decisions."""

import unittest
from xml.etree import ElementTree

from tests import test_hardcode_lint as lint


class VendorUrlLintPolicyTest(unittest.TestCase):
    url = 'https' + '://fixture.invalid/example'
    code = 'const string endpoint = "' + url + '";'

    def test_only_standalone_vendor_comments(self):
        for rel in (lint._ANIME + 'Math/Half.cs', lint._MMD + 'LibMMD/a.shader', lint._MMD + 'a.cginc'):
            with self.subTest(rel=rel):
                text = f'\ufeff/*\n * {self.url}\n */\n   // {self.url}\n'
                self.assertEqual(lint._scan_text(rel, text, []), [])
                self.assertEqual(lint._scan_text(rel, '// Upgrade NOTE\n\n' + text[1:], []), [])
                self.assertEqual(lint._scan_text(rel, text + self.code, []), [f'{rel}:5 [http_url] <redacted>'])
                self.assertIn('[http_url]', lint._scan_text(rel, '/* notice */ ' + self.code, [])[0])

    def test_comment_lookalikes_inside_strings(self):
        rel = lint._MMD + 'Fixture.cs'
        for opening, closing in (('@"', '"'), ('@$"', '"'), ('"""', '"""')):
            with self.subTest(opening=opening):
                text = f'var data = {opening}\n// {self.url}\n{closing};'
                self.assertEqual(lint._scan_text(rel, text, []), [f'{rel}:2 [http_url] <redacted>'])

    def test_project_license_does_not_exempt_build_steps(self):
        rel = lint._ANIME + 'AnimeStudio.csproj'
        text = (lint.REPO_ROOT / rel).read_text(encoding='utf-8')
        self.assertEqual(lint._scan_text(rel, text, []), [])
        root = f'<Project Sdk="{self.url}"> <!-- license -->\n</Project>'
        self.assertEqual(lint._scan_text(rel, root, []), [f'{rel}:1 [http_url] <redacted>'])
        step = f'<Exec Command="fetch {self.url}" />'
        for project in (rel, 'tests/AnimeStudioChecks/AnimeStudioChecks.csproj'):
            with self.subTest(project=project):
                body = '<Project>\n<!-- license -->' + step + '\n</Project>'
                self.assertEqual(lint._scan_text(project, body, []), [f'{project}:2 [http_url] <redacted>'])

    def test_actual_vendor_sources_still_reject_runtime_urls(self):
        # Check every tracked source with a URL, including shader includes, without
        # freezing the number of files or contacting an upstream server.
        checked = set()
        url_pattern = dict(lint.GLOBAL_FORBIDDEN_PATTERNS)['http_url']
        for path in lint._tracked_files():
            rel = path.relative_to(lint.REPO_ROOT).as_posix()
            if not rel.startswith((lint._ANIME, lint._MMD)) or path.suffix not in ('.cs', '.shader', '.cginc'):
                continue
            text = path.read_text(encoding='utf-8')
            if not url_pattern.search(text):
                continue
            with self.subTest(rel=rel):
                self.assertEqual(lint._scan_text(rel, text, []), [])
                changed = text + '\n' + self.code
                self.assertIn(f'{rel}:{len(changed.splitlines())} [http_url] <redacted>',
                              lint._scan_text(rel, changed, []))
                checked.add(path.suffix)
        self.assertEqual(checked, {'.cs', '.shader', '.cginc'})

    def test_authored_and_lookalike_paths(self):
        # A documentation host (or a hostname with that prefix) is not a code exception.
        for host in ('unity3d.com', 'unity3d.com.example.invalid'):
            rel = lint._ANIME + 'Extra.cs'
            source = self.code.replace('fixture.invalid', host)
            self.assertEqual(lint._scan_text(rel, source, []), [f'{rel}:1 [http_url] <redacted>'])
        for rel in ('src/tool.py', 'generated/file.cs', lint._ANIME[:-1] + 'New/file.cs', lint._MMD + 'config.yaml'):
            with self.subTest(rel=rel):
                self.assertEqual(lint._scan_text(rel, '// ' + self.url, []), [f'{rel}:1 [http_url] <redacted>'])

    def test_vendor_comments_still_check_other_rules(self):
        rel = lint._ANIME + 'Extra.cs'
        marker = '-' * 5 + 'BEGIN PRIVATE KEY' + '-' * 5
        path = 'C' + ':/fixture'
        text = f'// {self.url} {marker} {path} examplevalue'
        self.assertEqual(lint._scan_text(rel, text, [('fixture', 'examplevalue')]), [
            f'{rel}:1 [dotenv_fixture] <redacted>', f'{rel}:1 [private_key_block] <redacted>',
            f'{rel}:1 [windows_drive_path] <redacted>',
        ])

    def test_upstream_data_and_excluded_updater_fail_closed_on_changes(self):
        for rel in lint._PINNED_URL_SOURCES:
            with self.subTest(rel=rel):
                text = (lint.REPO_ROOT / rel).read_text(encoding='utf-8')
                self.assertEqual(lint._scan_text(rel, text, []), [])
                # No extra URL: a changed fingerprint must expose the ORIGINAL hits.
                hits = lint._scan_text(rel, text + '\n// upstream edit', [])
                self.assertTrue(hits and all('[http_url]' in hit for hit in hits))
        project = ElementTree.parse(lint.REPO_ROOT / lint._ANIME / 'AnimeStudio.csproj')
        self.assertIsNotNone(project.find("./ItemGroup/Compile[@Remove='AIVersionManager.cs']"))
