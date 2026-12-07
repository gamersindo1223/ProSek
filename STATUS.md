# Project Status Tracker

| Game | Engine | Client version | Asset format | Encryption | RE status | Pipeline | Parsers | Tests | Viewer status | Export | Last update |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| Project Sekai (`com.sega.pjsekai`) | Unity `2022.3.62f2` (IL2CPP) | `7.1.0` (data `7.1.0.92`) | UnityFS (`0x10`+XOR128), MsgPack, CRI ACB/HCA, CRI USM, Live2D `.moc3` | Custom 5/8-byte XOR header (bundles); AES-128-CBC (master data) | in progress | not started | in progress | not started | in progress | not started | 2026-12-07 |

## MVP Feature Checklist

- [x] Git: `broken` frozen, `dev` active
- [ ] Config-driven, hardcode lint passing
- [ ] RE complete and documented
- [ ] One-command pipeline
- [ ] Parsers with golden tests
- [ ] Smoke test
- [ ] Model viewer
- [ ] Textures
- [ ] Animation playback
- [ ] Audio
- [ ] Camera and lighting
- [ ] glTF export
- [ ] FBX export
- [ ] Asset browser
- [ ] Lazy loading and cache
- [ ] Streaming for large files
- [ ] Update detection and schema diff
