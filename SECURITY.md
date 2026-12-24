# Security Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| `0.x-preview` (latest) | Yes |
| Older preview releases | No |

Security fixes are shipped as a new package version; consumers should upgrade to the latest release.

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for security vulnerabilities.

Instead, report vulnerabilities privately through **GitHub Security Advisories**:

- Go to `https://github.com/MatinGhanbari/TsTether.Blazor/security/advisories/new`
- Include the affected package name and version, target framework / render mode, steps to reproduce, and potential impact.

You should receive an initial acknowledgment within 5 business days. Coordinated disclosure will be agreed upon before any advisory is published.

## Supply-Chain Controls

`TsTether.Blazor` enforces the following build and release safeguards:

- **Pinned native binaries with SHA-512 verification:** `scripts/fetch-tools.ps1` and `scripts/fetch-tools.sh` download `esbuild 0.28.2` (MIT) and `typescript 7.1.2` / `@typescript/typescript-*` (Apache-2.0) from `registry.npmjs.org` and verify the exact SHA-512 `dist.integrity` hash of every tarball before extracting. Any checksum mismatch aborts the script immediately.
- **No binaries committed to Git:** Downloaded tool binaries under `src/TsTether.Blazor.Build/tools/` are gitignored and fetched fresh in CI/release builds.
- **Keyless NuGet Trusted Publishing (OIDC):** `.github/workflows/release.yml` uses `NuGet/login@v1` with `id-token: write` to obtain a short-lived NuGet API token. No long-lived NuGet API keys or secrets are stored in the repository.
- **Tag-only release workflow with manual approval gate:** Releases trigger only on `v*` tag pushes and require approval in the `nuget-release` GitHub Environment.
- **Deterministic builds and Source Link:** Packages are built with `Deterministic=true`, `ContinuousIntegrationBuild=true` in CI, `PublishRepositoryUrl=true`, `EmbedUntrackedSources=true`, and `.snupkg` symbol packages for `TsTether.Blazor.Runtime`.
- **Safe metadata inspection:** `TsTether.Blazor.DtsGen` reads compiled assemblies using `System.Reflection.Metadata` only — it never loads or executes user code at build time.
- **Minimal dependencies:** `TsTether.Blazor.DtsGen` has zero external NuGet dependencies; `TsTether.Blazor.Generator` uses only `Microsoft.CodeAnalysis.CSharp` (`PrivateAssets="all"`).
