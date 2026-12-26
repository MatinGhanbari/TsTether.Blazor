# Versioning Policy

`TsTether.Blazor` follows [Semantic Versioning 2.0.0](https://semver.org/) across all four NuGet packages.

## Current Preview Versions

During the `0.x-preview` phase, individual packages carry the preview version of the milestone that introduced them:

| Package | Current Version | Role |
| --- | --- | --- |
| `TsTether.Blazor` | `0.4.0-preview.1` | One-command metapackage |
| `TsTether.Blazor.Runtime` | `0.4.0-preview.1` | Runtime helper and contract attributes |
| `TsTether.Blazor.Build` | `0.4.0-preview.1` | MSBuild targets, `DtsGen`, native `esbuild` + `tsc` |
| `TsTether.Blazor.Generator` | `0.4.0-preview.1` | Incremental Roslyn source generator |

Starting with `0.4.0` / `1.0.0`, package versions may be aligned when coordinated releases simplify consumer upgrades, while still allowing patch updates to individual packages (for example, bumping `TsTether.Blazor.Build` alone for an `esbuild` or `typescript` security update).

## SemVer Rules

- **Pre-release (`0.x-preview.N`):** Public APIs, generated member names, MSBuild properties, and diagnostic codes may change between preview versions while real-world Blazor Server, WebAssembly, and Auto feedback is incorporated.
- **Major (`X.0.0`):** Breaking changes to public C# APIs, generated TypeScript contract shapes, required MSBuild properties, or supported target frameworks.
- **Minor (`x.Y.0`):** Backwards-compatible features, new type mappings, optional MSBuild properties, or new advisory diagnostics.
- **Patch (`x.y.Z`):** Backwards-compatible bug fixes, documentation fixes, and pinned native tool patch updates.

## Deprecation Policy

After `1.0.0`:

- Deprecated APIs and MSBuild properties are marked `[Obsolete]` or emit a build warning for at least one minor release before removal in the next major release.
- Existing NuGet package versions are immutable and are never overwritten. Superseded vulnerable versions are deprecated or unlisted on nuget.org rather than replaced.
- Release tags follow the `v*` pattern (for example, `v1.0.0` or `v0.4.0-preview.1`) and trigger `.github/workflows/release.yml` through a manual approval gate.
