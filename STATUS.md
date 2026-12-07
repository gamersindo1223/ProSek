# Project Status Tracker

| Game | Engine | Client version | Asset format | Encryption | RE status | Pipeline | Parsers | Tests | Viewer status | Export | Last update |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| Project Sekai (`com.sega.pjsekai`) | Unity `2022.3.62f2` (IL2CPP) | `7.1.0` (data `7.1.0.92`) | UnityFS (`0x10`+XOR128), MsgPack, CRI ACB/HCA, CRI USM, Live2D `.moc3` | Custom 5/8-byte XOR header (bundles); AES-128-CBC (master data) | done | done | done | done | done | done | 2026-12-07 |

## MVP Feature Checklist

- [x] Git: `broken` frozen, `dev` active
- [x] Config-driven, hardcode lint passing
- [x] RE complete and documented
- [x] One-command pipeline
- [x] Parsers with golden tests
- [x] Smoke test
- [x] Model viewer
- [x] Textures
- [x] Animation playback
- [x] Audio
- [x] Camera and lighting
- [x] glTF export
- [x] FBX export
- [x] Asset browser
- [x] Lazy loading and cache
- [x] Streaming for large files
- [ ] Update detection and schema diff
