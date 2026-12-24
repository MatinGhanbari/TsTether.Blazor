# Phase 3 Design Proposal: Typed Contracts (`TsTether.Blazor.Generator`, v0.3)

> Status: **Implemented in v0.3.0-preview.1** (verified with unit tests, snapshots, `/bl` binlog target order, and real `esbuild 0.28.2` + `tsc 7.1.2` E2E tests on SDK `10.0.302` and `11.0.101`).
> Implementation notes:
> - Generated declaration files use the `.contract.d.ts` suffix (e.g., `Chart.razor.contract.d.ts`) so `Chart.razor.ts` can import them through `rootDirs` without triggering TS2303 self-import cycles.
> - Event interfaces are typed with `invokeMethodAsync(method: "camelCase", ...): Promise<T>` to match Blazor's real `DotNetObjectReference` runtime contract.
> - `TsTether.Blazor.DtsGen` runs as a zero-dependency companion executable (`net10.0;net11.0`) packed in `TsTether.Blazor.Build` (`tools/dtsgen/`), reading `@(IntermediateAssembly)` via `System.Reflection.Metadata`.
> - `tsconfig.tstether.json` emits paths relative to its own directory (`obj/.../tstether/`), avoiding `TS18003` when passed via `tsc -p`.

## 1. Goals

- C# interfaces are the single source of truth for JS interop contracts.
- An **incremental Roslyn source generator** (`netstandard2.0`) emits **C# only** (zero non-C# files).
- A **build-time MSBuild task** emits `.d.ts` declarations into `obj/` (never beside source files).
- Users do **not** inherit from a base class and do **not** manually write `[JSInvokable]`.
- Type mapping matches real Blazor `System.Text.Json` JSInterop serialization; unsupported types produce hard build diagnostics (never silent `any`).
- `long` / `ulong` emit a precision warning diagnostic (`TTG101`).

## 2. Public C# Contract API

Minimal attributes in `TsTether.Blazor.Runtime` (so runtime-only consumers stay lightweight and generator stays build-only):

```csharp
namespace TsTether.Blazor.Runtime;

[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class JsContractAttribute : Attribute
{
    /// <summary>Optional relative path to the colocated module (e.g. "Components/Chart.razor.ts").</summary>
    public string? ModulePath { get; init; }

    /// <summary>Optional TypeScript export/declaration name override.</summary>
    public string? Name { get; init; }
}

[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class JsEventsAttribute : Attribute
{
    /// <summary>Optional TypeScript export/declaration name override.</summary>
    public string? Name { get; init; }
}
```

### Example User Code (Zero Inheritance, Zero Manual `[JSInvokable]`)

```csharp
[JsContract(ModulePath = "Components/Chart.razor.ts")]
public interface IChartJs
{
    ValueTask Render(double[] data);
    ValueTask<int> HitTest(double x, double y, CancellationToken ct = default);
}

[JsEvents]
public interface IChartEvents
{
    Task OnSelected(int index);
}
```

### Generated C# (Emitted by `IIncrementalGenerator`)

1. **Client wrapper** implementing `IChartJs` (composition over `JsInstance`):
   - `public sealed class ChartJsClient : IChartJs, IAsyncDisposable`
   - Calls `_js.InvokeVoidAsync("render", ct, data)` and `_js.InvokeAsync<int>("hitTest", ct, x, y)`.
2. **Events adapter** holding `[JSInvokable]` methods (user's component never writes `[JSInvokable]`):
   - `internal sealed class ChartEventsAdapter(IChartEvents handler)`
   - Each method forwards to `handler.OnSelected(index)` with matching camelCase JS name `[JSInvokable("onSelected")]`.
3. **One-line component binding factory**:
   - `ChartJsInterop.StartAsync(IJSRuntime js, string modulePath, ElementReference host, IChartEvents events, CancellationToken ct = default)` returning `Task<ChartJsClient>`.
   - Component usage (composition):
     ```csharp
     private ChartJsClient? _chart;

     protected override async Task OnAfterRenderAsync(bool firstRender)
     {
         if (firstRender)
             _chart = await ChartJsInterop.StartAsync(JS, "./Components/Chart.razor.js", _host, this);
     }

     public ValueTask DisposeAsync() => _chart?.DisposeAsync() ?? ValueTask.CompletedTask;
     ```
   - `ChartJsClient` stays AOT/trimming-safe by reusing `JsInstance` annotations.

## 3. `.d.ts` Generation & Build Ordering

### Architecture

- The Roslyn generator emits **C# only**: client, adapter, factory, and an internal assembly-level contract schema constant/attribute (`[assembly: ...]`) containing the already-validated contract graph.
- A companion **MSBuild task** (reading compiled `$(TargetPath)` via `System.Reflection.Metadata` — **no** loading/executing user code, **no** duplicate Roslyn parser) writes `.d.ts` files to:
  `$(IntermediateOutputPath)tstether/types/<Component>.razor.d.ts`
- Because both read the same canonical contract model produced by the generator, C# and TypeScript **cannot drift**.

### Verified Pipeline Order (to confirm with `/bl` binlog in Phase 3)

In SDK `11.0.101`, `StaticWebAssetsPrepareForRun` triggers `ResolveBuildStaticWebAssets` -> `ResolveStaticWebAssetsInputs` -> `GenerateStaticWebAssetsManifest` -> `CopyStaticWebAssetsToOutputDirectory`.

Target sequence:
1. `CoreCompile` (runs `TsTether.Blazor.Generator`, emits C# + contract metadata into `$(TargetPath)`)
2. `TsTetherGenerateDeclarations` (`AfterTargets="CoreCompile"`, reads `$(TargetPath)`, writes `obj/.../tstether/types/*.d.ts` only when changed)
3. `TsTetherTypeCheck` (depends on `TsTetherGenerateDeclarations`, runs `tsc --noEmit` with generated `rootDirs` config)
4. `TsTetherBundle` -> `TsTetherRegisterStaticWebAssets` (inside `ResolveStaticWebAssetsInputsDependsOn`)

`CoreCompile` must **never** depend on `TsTetherGenerateDeclarations` (that would introduce a cycle).

### TypeScript Import Resolution (`rootDirs`)

The task also emits `$(IntermediateOutputPath)tstether/tsconfig.tstether.json`:
```json
{
  "compilerOptions": {
    "rootDirs": [".", "./obj/Debug/net10.0/tstether/types"]
  }
}
```
Users either extend it in `tsconfig.json` or let `TsTetherTypeCheck` pass it automatically. Inside `Chart.razor.ts`:
```ts
import type { ChartJs, ChartEvents } from "./Chart.razor.d.ts";

export function create(host: HTMLElement, dotnet: ChartEvents): ChartJs {
  return {
    render(data) { /* ... */ },
    hitTest(x, y) { return 0; },
    dispose() { /* ... */ },
  };
}
```
Wait: note `ChartJs` includes `dispose(): void | Promise<void>;` automatically to stay aligned with the Phase 1 module contract.

## 4. C# <-> TypeScript Type Mapping (Aligned with Blazor JSInterop)

| C# Type | TypeScript Type | Notes / Diagnostics |
| --- | --- | --- |
| Method & DTO property names | `camelCase` | Matches `JsonSerializerDefaults.Web` in Blazor JSInterop; exact name passed to `Invoke*` and `[JSInvokable("...")]`. |
| `bool` | `boolean` | Exact match. |
| `string` | `string` | Exact match. |
| `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `float`, `double`, `decimal` | `number` | Exact JSON number mapping. |
| `long`, `ulong` | `number` | **Warning `TTG101`**: IEEE-754 `number` loses precision outside `±(2^53 - 1)`. |
| `T?` (value or NRT ref) | `T \| null` | Exact `System.Text.Json` nullability. |
| `enum` (default) | Numeric union / TS `enum` | Default `System.Text.Json` serializes enums as numbers. String union only when `[JsonConverter(typeof(JsonStringEnumConverter))]` is present. |
| `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `Guid` | `string` | Serialized as ISO-8601 / UUID strings, not JS `Date`. JSDoc comment emitted. |
| `record` / DTO `class` / `struct` | `export interface Name { ... }` | Cycle-safe recursive emission; respects `[JsonPropertyName]` and `[JsonIgnore]`. |
| `T[]`, `List<T>`, `IReadOnlyList<T>`, `IEnumerable<T>` | `T[]` / `readonly T[]` | Element type recursively validated. |
| `byte[]` | `Uint8Array` | Blazor binary JSInterop special-case (not base64). |
| `ElementReference` | `HTMLElement` | Matches host element reference. |
| `Dictionary<string, TValue>` | `Record<string, TValue>` | Non-string keys trigger `TTG004` error. |
| `object`, `dynamic`, open generics, delegates, `Stream` (v0.3), unsupported types | **No `any` emitted** | Hard build error `TTG004`. |

### Additional Diagnostics

- `TTG001`: Contract interface must be non-generic, top-level/accessible, and not declare duplicate method names (JS objects cannot overload by signature).
- `TTG002`: Invalid `JsContract` return type (must be `ValueTask`, `ValueTask<T>`, `Task`, or `Task<T>`).
- `TTG003`: Invalid `JsEvents` method signature (must return `Task`, `ValueTask`, `Task<T>`, or `ValueTask<T>`).
- `TTG004`: Unsupported parameter/return/property type (never falls back to `any`).
- `TTG005`: Missing/conflicting `ModulePath` mapping for `.d.ts` output path.
- `TTG101` (Warning): `long` / `ulong` may lose precision in JavaScript `number`.

## 5. Decisions Needed Before Coding Phase 3

1. **Contract attribute design:** Approve `[JsContract]` + `[JsEvents]` (with `ModulePath` optional when paired with `<ComponentName>.razor.ts`), or prefer a single combined attribute `[JsModule<TJs, TEvents>]` on the component?
2. **Enum emission style:** Prefer numeric literal union (`0 | 1 | 2`) or TypeScript `export const enum` / `export enum` (note: `erasableSyntaxOnly` / strict TS settings prefer unions or `as const` objects over `enum`)?
3. **`.d.ts` emitter dependency:** Approve adding `Microsoft.CodeAnalysis.CSharp` (`netstandard2.0`, Apache-2.0, `PrivateAssets=all`) for `TsTether.Blazor.Generator` and `System.Reflection.Metadata` (in-box in .NET 10/11; check NuGet if `netstandard2.0` task needs it) for the MSBuild task.
4. **Build ordering note:** For `TsTetherTypeCheck` to consume `.d.ts` generated from `CoreCompile`, type-checking runs after `CoreCompile` (with binlog verification in Phase 3 to guarantee zero cycle with `StaticWebAssets`).
5. **Phase 2 binaries:** Confirm your choice for `esbuild 0.28.2` (`MIT`) + `tsc` (`@typescript/typescript-* 7.1.2` `Apache-2.0` vs `Microsoft.TypeScript.MSBuild 7.0.1`) so real end-to-end browser round-trip tests can run in Phase 3.
