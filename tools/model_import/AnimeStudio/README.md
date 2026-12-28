# Vendored AnimeStudio reader core

This folder is a source copy of the Unity asset-format reader core from
[AnimeStudio](https://github.com/Escartem/AnimeStudio), compiled into
`UmaViewer.AnimeStudio.dll` so the local model readers do not depend on a
prebuilt `AnimeStudio.dll`.

- Upstream revision: `c37b6a592f0ac469fecb429e716851dd40166b02`
- License: MIT — see [LICENSE.AnimeStudio](LICENSE.AnimeStudio)
- Copied files: every `AnimeStudio/*.cs` source, `CNKeys.json` and the
  `AnimeStudio.Ooz.dll` native Oodle shim. Only the project file
  (`AnimeStudio.csproj`) is local: it targets `net10.0`, sets
  `RootNamespace=AnimeStudio` (so `using AnimeStudio;` still resolves), and
  references the staged third-party assemblies in `../.local/StarRail/` as plain
  `<Reference>` items — no NuGet feeds or `PackageReference`.

Local changes are limited to the project file. Keep edits to the copied sources
to a minimum so upstream updates can be re-copied with a file diff.

Runtime files produced next to the reader:

- `UmaViewer.AnimeStudio.dll` — this project
- `AnimeStudio.Ooz.dll` — native Oodle decoder wrapper (binaries must be replaced
  from upstream, not rebuilt here)
- `CNKeys.json` — documented in upstream; only used by `UnityCNManager`
