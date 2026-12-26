# Troubleshooting

## Build Tool Errors (`TTB001`–`TTB003`)

| Code | Cause | Fix |
| --- | --- | --- |
| `TTB001` | Bundled or overridden `esbuild` binary was not found at `TsTetherEsbuildPath`. | Ensure `TsTether.Blazor.Build` restored completely (or ran `scripts/fetch-tools` when packing from source), or set `<TsTetherEsbuildPath>` explicitly. |
| `TTB002` | `tsc` binary was not found while `TsTetherTypeCheck=true`. | Restore `TsTether.Blazor.Build`, set `<TsTetherTscPath>`, or temporarily set `<TsTetherTypeCheck>false</TsTetherTypeCheck>`. |
| `TTB003` | Current OS/architecture has no bundled binary RID (`_TsTetherRid` is empty). | Provide explicit `<TsTetherEsbuildPath>` and (if type-checking) `<TsTetherTscPath>` overrides. |

## Source Generator Diagnostics (`TTG001`–`TTG005`, `TTG101`)

| Code | Severity | Cause | Fix |
| --- | --- | --- | --- |
| `TTG001` | Error | Invalid contract/events interface (generic interface, duplicate method names, or overloads). | Remove generic type parameters and give every method a unique name (JavaScript does not support overloading). |
| `TTG002` | Error | `[JsContract]` method has an unsupported return type. | Return `ValueTask`, `ValueTask<T>`, `Task`, or `Task<T>`. |
| `TTG003` | Error | `[JsEvents]` method has an unsupported return type. | Return `Task`, `ValueTask`, `Task<T>`, or `ValueTask<T>`. |
| `TTG004` | Error | Unsupported type in a contract (`object`, `dynamic`, `Stream`, delegate, open generic, non-string dictionary key, etc.). | Replace with a concrete DTO, primitive, array/`Uint8Array`, `ElementReference`, or `Dictionary<string, T>`. |
| `TTG005` | Error | Invalid or conflicting `ModulePath` on `[JsContract]`. | Use a unique project-relative path such as `"Components/Chart.razor.ts"`. |
| `TTG101` | Warning | `long` or `ulong` used in a contract. | JS `number` loses precision beyond `±(2^53 - 1)`. Use `int`/`double`, or convert to `string` if full 64-bit precision is required. |

## Static Web Assets & TypeScript Issues

### `BLAZOR106` (duplicate or conflicting static web assets)

`TsTether.Blazor.Build` writes bundled outputs to `obj/<Config>/<TFM>/tstether/js/` instead of next to `.razor` files specifically to avoid `BLAZOR106` and dirtying source control. If you see `BLAZOR106`, check whether:

- An old hand-written or previously generated `Component.razor.js` file still exists beside `Component.razor.ts`. Delete the stale `.razor.js` file.
- `TsTetherOutDir` was overridden to point into `wwwroot/` or the source directory. Reset it to keep outputs under `$(IntermediateOutputPath)`.

### `TS2303` (circular definition / self-import)

If a `*.razor.ts` file imports `./MyComponent.razor.d.ts`, TypeScript treats it as the declaration file for `MyComponent.razor.ts` itself and reports `TS2303`. Always import from the `.contract.d.ts` suffix emitted by `TsTether.Blazor.DtsGen`:

```ts
import type { MyComponentJs, MyComponentEvents } from "./MyComponent.razor.contract.d.ts";
```

### `StartAsync` or JS interop throws during prerendering

Blazor Server and `InteractiveAuto` prerender components before a browser circuit or WebAssembly runtime exists. Always call `StartAsync` inside `OnAfterRenderAsync(bool firstRender)`, never in `OnInitialized` or `OnInitializedAsync`.

## Stale `obj/` Outputs & Clean Builds

If you rename or delete a `*.razor.ts` file, `_TsTetherCleanupStaleOutputs` removes its previous output listed in `obj/.../tstether/outputs.manifest`. If a manual edit, interrupted build, or branch switch leaves stale generated declarations or bundles behind:

```bash
dotnet clean
```

`TsTetherClean` deletes the entire `obj/<Config>/<TFM>/tstether/` directory. If issues persist across target frameworks, delete the project's `obj/` folder and rebuild.

## `NUGET_PACKAGES` Cache Issues

When testing local `.nupkg` builds (for example with `tests/run-smoke-tests.ps1`), NuGet caches packages by version number. If you repack the same version (`0.4.0-preview.1`) without changing the version:

- Use an isolated cache (`NUGET_PACKAGES` pointing to a temp folder) as `run-smoke-tests.ps1` and `run-phase3-smoke.ps1` do, or
- Clear the specific package folder from your global NuGet cache before restoring again:

```powershell
Remove-Item -Recurse -Force "$env:USERPROFILE\.nuget\packages\tstether.blazor*"
```

## When to Use `TsTether.Blazor` vs Plain `IJSRuntime`

| Scenario | Recommended Approach |
| --- | --- |
| One-off browser call (focus an input, copy text, alert) | Plain `IJSRuntime` (less build setup and smaller tooling footprint). |
| Stateful colocated widget (canvas, charts, editors, observers, `requestAnimationFrame` loops) | `TsTether.Blazor` (typed compile-time contracts, bundled ESM output, and managed `IAsyncDisposable` lifecycle). |
| Multi-team apps sharing Blazor Server, WebAssembly, and Auto | `TsTether.Blazor` (same contract and cleanup path across all interactive render modes). |
