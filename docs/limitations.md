# Known Limitations

This document tracks intentional scope boundaries and current `0.x-preview` limitations of `TsTether.Blazor`.

## Scope Boundaries

- **No Static SSR JavaScript execution:** `JsInstance` and generated `StartAsync` methods require an active `IJSRuntime` inside an interactive render mode (`InteractiveServer`, `InteractiveWebAssembly`, or `InteractiveAuto`). They must be called only inside `OnAfterRenderAsync`.
- **No `[JSImport]` / `[JSExport]` generation:** `TsTether.Blazor` targets standard `IJSRuntime` / `IJSObjectReference` ES module interop so the same code works identically across Server, WebAssembly, and Auto render modes.
- **No npm package management:** `TsTether.Blazor` does not install, restore, or run `npm`, `pnpm`, `yarn`, or `node`. Bundling works on local `.ts`/`.js` files directly via bundled native `esbuild`. If you import third-party npm packages, manage `node_modules/` yourself.

## Type System & Interop

- **`long` / `ulong` precision loss (`TTG101`):** JavaScript `number` is an IEEE-754 double and loses integer precision outside `-(2^53 - 1)` to `(2^53 - 1)`. The generator emits warning `TTG101` when `long` or `ulong` appears in a contract.
- **Strict unsupported-type rejection (`TTG004`):** `object`, `dynamic`, open generics, delegates, `Stream`, and dictionaries with non-string keys fail compilation with `TTG004`. `TsTether.Blazor` never silently emits `any`.
- **Date/time and GUID representation:** `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, and `Guid` serialize as ISO-8601 / UUID `string` values (matching `System.Text.Json`), not JavaScript `Date` objects.

## Bundling & Build Pipeline

- **No code-splitting yet:** Each `*.razor.ts` entry point is bundled independently with `esbuild --bundle --format=esm`. If two components import the same large local helper module, that helper code is duplicated in each output bundle.
- **Custom `tsconfig.json`:** When a project supplies its own `tsconfig.json`, `TsTetherTypeCheck` passes `-p tsconfig.json` instead of the generated `obj/.../tstether/tsconfig.tstether.json`. In that case, include `rootDirs` pointing to `obj/<Config>/<TFM>/tstether/types` (or reference the generated `.contract.d.ts` files directly).
- **`dotnet watch` / hot reload:** Full MSBuild rebuilds work cleanly, and incremental rebuilds skip unchanged outputs. Dedicated `dotnet watch` live-reload integration for `*.razor.ts` edits has not yet been verified across all hosts.

## Platform & Runtime Support

- **Alpine / `linux-musl-x64`:** npm does not publish separate `linux-musl-x64` binaries for `esbuild` or `typescript`. `TsTether.Blazor.Build.props` maps `linux-musl-x64` to `tools/runtimes/linux-x64/` because both `linux-x64` binaries are static ELF64 executables (no `PT_INTERP` / no glibc dependency). Real container execution is verified in CI via the `alpine-musl-check` job.
- **Unlisted OS/architecture:** Hosts outside `win-x64`, `win-arm64`, `linux-x64`, `linux-musl-x64`, `linux-arm64`, `osx-x64`, and `osx-arm64` trigger `TTB003` unless `TsTetherEsbuildPath` (and `TsTetherTscPath` when `TsTetherTypeCheck=true`) are overridden.
- **End-to-end browser verification:** Local Chromium tests cover interactive Server, WebAssembly, and Auto, including Auto after WebAssembly warm-up and refresh, repeated navigation and cleanup, and a disconnected Server connection followed by recovery in a fresh page. The Playwright suite has not been verified in CI or on other browsers.

## Running the browser tests locally

From a clean checkout, first follow the [README verification steps](../README.md#verification) to fetch the native tools and pack all four packages into `.artifacts`. The sample restores the local metapackage from that directory. Then run the following from the repository root on Windows:

```powershell
dotnet build samples/TsTether.Sample/TsTether.Sample.Server/TsTether.Sample.Server.csproj -c Release
dotnet build tests/TsTether.Blazor.PlaywrightTests/TsTether.Blazor.PlaywrightTests.csproj -c Release
# If a compatible Chromium is not already installed:
powershell -NoProfile -File tests/TsTether.Blazor.PlaywrightTests/bin/Release/net10.0/playwright.ps1 install chromium
dotnet test tests/TsTether.Blazor.PlaywrightTests/TsTether.Blazor.PlaywrightTests.csproj -c Release --nologo
```

The fixture publishes the sample with `--no-restore`, so the sample build above must succeed first. These steps describe the expected clean-checkout setup; the entire sequence has not yet been independently verified from a clean checkout.
