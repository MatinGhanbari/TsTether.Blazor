# TsTether.Blazor

Zero-dependency MSBuild pipeline, composition-based runtime helper, and incremental Roslyn source generator for colocated Blazor `*.razor.ts` modules.

## Packages

| Package | Version | Purpose |
| --- | --- | --- |
| `TsTether.Blazor` | `0.4.0-preview.1` | One-command metapackage installing Runtime, Build, and Generator |
| `TsTether.Blazor.Runtime` | `0.4.0-preview.1` | `JsInstance` lifecycle helper, `[JsContract]`, `[JsEvents]`, `[TsTetherContractSchema]` (`net10.0;net11.0`, `IsAotCompatible=true`, `.snupkg` symbols) |
| `TsTether.Blazor.Build` | `0.4.0-preview.1` | Pure MSBuild targets bundling native `esbuild 0.28.2` (MIT), `typescript 7.1.2` (Apache-2.0) across 6 platforms, and `TsTether.Blazor.DtsGen` |
| `TsTether.Blazor.Generator` | `0.4.0-preview.1` | Incremental `netstandard2.0` Roslyn source generator emitting typed clients, event adapters, interop factories, and canonical schema metadata |

## Install

```bash
dotnet add package TsTether.Blazor --prerelease
```

See [Quick Start](docs/quick-start.md) for a complete `[JsContract]` + `[JsEvents]` + `*.razor.ts` example.

## Documentation

- [Quick Start](docs/quick-start.md) — single-package install, typed contracts, `OnAfterRenderAsync`, and RCL paths
- [Supported Types & Error Handling](docs/types-and-errors.md) — full C#-to-TypeScript type matrix, diagnostics, and typed error DTO pattern
- [Blazor Server Lifecycle](docs/server-lifecycle.md) — `IAsyncDisposable`, idempotent `attach`/`detach`, and disconnect/reconnect behavior
- [Known Limitations](docs/limitations.md) — SSR, `[JSImport]`/`[JSExport]`, npm, `long`/`ulong`, code-splitting, and musl notes
- [Troubleshooting](docs/troubleshooting.md) — `TTB001`–`TTB003`, `TTG001`–`TTG005`, `TTG101`, `BLAZOR106`, `TS2303`, and cache cleanup
- [Versioning Policy](docs/versioning.md) — SemVer, `0.x-preview` versions, and deprecation rules
- [Security Policy](SECURITY.md) — vulnerability reporting and supply-chain controls
- [Phase 3 Design](docs/phase-3-design.md) — architecture of the source generator and `.d.ts` handoff

## Key Features

- **No Node.js or npm required:** Bundles SHA-512-verified native `esbuild 0.28.2` and `typescript 7.1.2` binaries for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, and `osx-arm64` (with `linux-musl-x64` falling back to static `linux-x64` ELF64 binaries).
- **Composition over inheritance:** `JsInstance` and generated `<Name>Client` wrappers implement `IAsyncDisposable` without forcing a component base class or manual `[JSInvokable]` methods.
- **Zero-drift TypeScript contracts:** `TsTether.Blazor.DtsGen` reads `[assembly: TsTetherContractSchema]` via `System.Reflection.Metadata` (never executing user assemblies) and emits `obj/.../tstether/types/<Relative>.contract.d.ts` and `tsconfig.tstether.json`.
- **Clean static web assets:** Outputs live strictly under `obj/.../tstether/js/` (zero `BLAZOR106`), register as computed static web assets with `script-type=module`, and clean up automatically on rename/delete or `dotnet clean`.

## MSBuild Properties

| Property | Default | Description |
| --- | --- | --- |
| `TsTetherEnabled` | `true` | Enables or disables discovery, checking, bundling, and registration. |
| `TsTetherTypeCheck` | `true` | Runs `tsc --noEmit` without `IgnoreExitCode`. |
| `TsTetherOutDir` | `$(IntermediateOutputPath)tstether\js\` | Output directory for bundled `*.razor.js` and optional `.js.map` files. |
| `TsTetherTypesDir` | `$(IntermediateOutputPath)tstether\types\` | Output directory for generated `*.contract.d.ts` declarations. |
| `TsTetherManifestFile` | `$(IntermediateOutputPath)tstether\outputs.manifest` | Tracks generated files for stale cleanup on rename/delete. |
| `TsTetherSourceMap` | `true` (Debug) / `false` (Release) | Passes `--sourcemap` to `esbuild` and registers generated `.js.map` assets. |
| `TsTetherMinify` | `true` (Release) / `false` (Debug) | Passes `--minify` to `esbuild`. |
| `TsTetherTsConfig` | *(auto-detects `tsconfig.json`)* | Optional explicit path to a `tsconfig.json` file for `tsc --noEmit -p`. |
| `TsTetherEsbuildPath` | `tools/runtimes/$(_TsTetherRid)/esbuild[.exe]` | Override path to the `esbuild` executable. |
| `TsTetherTscPath` | `tools/runtimes/$(_TsTetherRid)/tsc[.exe]` | Override path to the `tsc` executable. |
| `TypeScriptCompileBlocked` | `true` | Prevents double-compilation if `Microsoft.TypeScript.MSBuild` is also installed. |

## Verification

```powershell
# 1. Fetch verified native binaries (required before packing Build from source)
powershell -NoProfile -File .\scripts\fetch-tools.ps1 -IncludeTsc

# 2. Build, test, and pack all 4 packages
dotnet build TsTether.Blazor.sln -c Release
dotnet test tests/TsTether.Blazor.Runtime.Tests/TsTether.Blazor.Runtime.Tests.csproj -c Release --no-build
dotnet test tests/TsTether.Blazor.Generator.Tests/TsTether.Blazor.Generator.Tests.csproj -c Release --no-build

dotnet pack src/TsTether.Blazor.Runtime/TsTether.Blazor.Runtime.csproj -c Release -o .artifacts --no-build
dotnet pack src/TsTether.Blazor.Generator/TsTether.Blazor.Generator.csproj -c Release -o .artifacts --no-build
dotnet pack src/TsTether.Blazor.Build/TsTether.Blazor.Build.csproj -c Release -o .artifacts --no-build
dotnet pack src/TsTether.Blazor/TsTether.Blazor.csproj -c Release -o .artifacts --no-build

# 3. End-to-end smoke tests (isolated NuGet cache, real bundled binaries)
powershell -NoProfile -File .\tests\run-smoke-tests.ps1 -TargetFramework net10.0 -SdkVersion 11.0.101
powershell -NoProfile -File .\tests\run-phase3-smoke.ps1 -TargetFramework net10.0 -SdkVersion 11.0.101
```

## License

MIT — see [LICENSE](LICENSE). Bundled third-party tool licenses (`esbuild` MIT, `typescript` Apache-2.0) are shipped in `tools/licenses/` inside `TsTether.Blazor.Build`.
