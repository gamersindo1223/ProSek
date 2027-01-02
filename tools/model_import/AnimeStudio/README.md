# Vendored AnimeStudio reader core

This folder is a source copy of the Unity asset-format reader core from
[AnimeStudio](https://github.com/Escartem/AnimeStudio), compiled into
`UmaViewer.AnimeStudio.dll` so the local model readers do not depend on a
prebuilt `AnimeStudio.dll`.

- Upstream revision: `c37b6a592f0ac469fecb429e716851dd40166b02`
- License: MIT — see [LICENSE.AnimeStudio](LICENSE.AnimeStudio)
- Copied files: every `AnimeStudio/*.cs` source, `CNKeys.json` and the
  `AnimeStudio.Ooz.dll` native Oodle shim. The local project file
  (`AnimeStudio.csproj`) is local: it targets `net10.0`, sets
  `RootNamespace=AnimeStudio` (so `using AnimeStudio;` still resolves), and
  references the staged third-party assemblies in `../.local/StarRail/` as plain
  `<Reference>` items — no NuGet feeds or `PackageReference`.

The offline build excludes the unused upstream `AIVersionManager.cs` downloader.
The upstream source and its attribution are retained for comparison. The local
patches cover exact big-endian reads, view-relative offset seeking, validated
UnityWebData entries and an unused catch variable. Preserve those changes when
updating the source. The lint pins the upstream dictionary and excluded updater;
review changes before refreshing their fingerprints.

With the staged dependencies present, run the [offline regression checks](../../../tests/AnimeStudioChecks/Program.cs)
from the repository root using a .NET 10 SDK, not the runtime-only host:

```text
dotnet run --project tests/AnimeStudioChecks/AnimeStudioChecks.csproj -c Release
```

The 12 checks reference the reader project directly. They cover numeric and
stream reads, LZ4, Brotli (including a static-dictionary test vector), LZMA,
UnityWebData and offline assembly composition. They do not read game files,
fetch index data or use the legacy prebuilt reader.

Runtime files produced next to the reader:

- `UmaViewer.AnimeStudio.dll` — this project
- `AnimeStudio.Ooz.dll` — native Oodle decoder wrapper (binaries must be replaced
  from upstream, not rebuilt here)
- `CNKeys.json` — documented in upstream; only used by `UnityCNManager`
