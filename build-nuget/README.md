# LibDmd.Core NuGet packaging

Produces `LibDmd.Core`, its Unity integrations, and the per-platform native binary packages.

## Packages produced

| Package | Contents |
|---|---|
| `LibDmd.Core` | The managed assembly (`netstandard2.1` + `net8.0`). Depends on `LibDmd.Core.Native`. |
| `LibDmd.Core.Unity` | Windows and SDL display backends and the Unity-compatible `System.IO.Ports.dll` shim under `unity/managed/`. |
| `LibDmd.Core.Native` | Meta-package; depends on all per-RID native packages below (`include="native"`). |
| `LibDmd.Core.Native.win-x64` | `runtimes/win-x64/native/` → Serum, ZeDMD, USB and Windows support DLLs, including `libserialport.dll`. |
| `LibDmd.Core.Native.osx-x64` | `runtimes/osx-x64/native/` → `libserum`/`libzedmd` + serial deps (`.dylib`) |
| `LibDmd.Core.Native.osx-arm64` | `runtimes/osx-arm64/native/` → same, arm64 |
| `LibDmd.Core.Native.linux-x64` | `runtimes/linux-x64/native/` → `libserum`/`libzedmd` + serial deps (`.so`) |

A consumer just installs `LibDmd.Core` (+ `LibDmd.Core.Native`); NuGet then deploys the matching
`runtimes/<rid>/native/` binaries and the .NET host resolves them at runtime via `deps.json`.

Unity integrations restore `LibDmd.Core` and `LibDmd.Core.Unity` at the same version. Deploy the assemblies from `unity/managed/` alongside the managed core and its dependencies. Use the shim in place of the stock `System.IO.Ports.dll`, and deploy the native payload under `runtimes/<rid>/native/` to the matching Unity plugin directory.

> Windows is **x64 only** — `LibDmd.Core` is built with `PLATFORM_X64` (so the P/Invokes use the
> `*64.dll` names). 32-bit Windows is served by the legacy WPF build, not this package.

## Native binary source & versions

Binaries are downloaded from the upstream GitHub releases:

- **libserum** — https://github.com/PPUC/libserum/releases
- **libzedmd** — https://github.com/PPUC/libzedmd/releases

`SERUM_VERSION` and `ZEDMD_VERSION` are set in one file, `build-nuget/natives-sources.sh`, and both
scripts read them from there. Setting either as an environment variable overrides it for one run.

> Keep these in sync with the C# wrappers (`Converter/Serum`, `Output/ZeDMD`). The Windows DLLs
> committed under `LibDmd/Costura64` (used by the legacy WPF product) may be a different build —
> bump the versions when you update those.

## Build locally

```pwsh
# 1) stage native binaries  (bash; Git Bash on Windows. Linux symlinks need Linux/macOS or CI)
./build-nuget/fetch-natives.sh

# 2) pack everything into ./artifacts
pwsh ./build-nuget/pack.ps1 -Version 0.1.0 -SkipFetch
```

`pack.ps1` packs the native and Unity `.nuspec` files with `nuget.exe` and the managed core with `dotnet pack`, resolving the native dependency from `./artifacts`.

To publish: `pwsh ./build-nuget/pack.ps1 -Version 0.1.0 -Push -ApiKey <key>`.

## CI

`.github/workflows/build-core-nuget.yml` stages the natives, packs, and uploads the `.nupkg` files as a build artifact. A `core-v*` tag also publishes the packages using NuGet Trusted Publishing. Configure the policy for `freezy/dmd-extensions`, workflow file `build-core-nuget.yml`, and package glob `LibDmd.Core*`. Set `NUGET_USER` to the NuGet profile username in GitHub Actions secrets. [NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)

To publish an existing tag, run the workflow from the default branch and supply `release_tag`. The build checks out that tag and derives the package version from its name.

## Files

- `native/nuget/*.nuspec` — package definitions (`__VERSION__` is substituted at pack time)
- `native/nuget/targets/*.targets` — copy the native libs next to the consumer output (best-effort
  for non-RID builds; RID publish & Unity resolve them on their own)
- `native/nuget/runtimes/` — staging dir populated by `fetch-natives.sh` (git-ignored)
- `build-nuget/natives-sources.sh` — the versions to download, asset names and release URLs, sourced
  by the two scripts below
- `build-nuget/natives.sha256` — one recorded value per archive, keyed by file name
- `build-nuget/update-digests.sh` — rewrites that record for the versions in `natives-sources.sh`
