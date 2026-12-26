# Supported Contract Types and Error Handling

`TsTether.Blazor.Generator` validates every `[JsContract]` and `[JsEvents]` type at compile time and never silently emits TypeScript `any`.

## Type-Support Matrix

Source of truth: `src/TsTether.Blazor.Generator/TypeMapper.cs`.

| C# Type | TypeScript Output | Notes / Diagnostic |
| --- | --- | --- |
| `bool` | `boolean` | Supported |
| `string` | `string` | Supported |
| `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `float`, `double`, `decimal` | `number` | Supported |
| `long`, `ulong` | `number` | **Warning `TTG101`:** precision loss outside `±(2^53 - 1)` |
| `T?` (nullable value type) | `<T> \| null` | Supported |
| `T?` (nullable reference type) | `<T> \| null` (and optional `?` on DTO properties) | Supported |
| `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly` | `string` | ISO-8601 string (matches `System.Text.Json`) |
| `Guid` | `string` | UUID string |
| `ElementReference` | `HTMLElement` | Supported |
| `byte[]` | `Uint8Array` | Supported |
| `T[]` | `<T>[]` | Single-dimensional arrays only |
| `List<T>`, `IList<T>`, `ICollection<T>` | `<T>[]` | Supported |
| `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IEnumerable<T>` | `readonly <T>[]` | Supported |
| `Dictionary<string, T>`, `IDictionary<string, T>`, `IReadOnlyDictionary<string, T>` | `Record<string, <T>>` | Keys must be `string` |
| `enum` (default) | Numeric literal union (e.g. `0 \| 2 \| 5`) | Named `export type` |
| `enum` with `[JsonConverter(typeof(JsonStringEnumConverter))]` | String literal union (e.g. `"Light" \| "Dark"`) | Class-level or property-level override |
| Non-generic `class`, `record`, `struct` DTOs | `export interface` | Public instance properties with public getters; supports nesting, inheritance, and cycles; honors `[JsonPropertyName]` and `[JsonIgnore]` |
| `object`, `dynamic`, `char`, `nint`/`nuint` | Rejected | **Error `TTG004`** |
| Multi-dimensional arrays (`T[,]`) | Rejected | **Error `TTG004`** |
| Non-string dictionary keys (`Dictionary<int, T>`) | Rejected | **Error `TTG004`** |
| Generic DTOs / open generics / type parameters | Rejected | **Error `TTG004`** |
| `Stream`, delegates (`Action`, `Func<...>`), arbitrary interfaces | Rejected | **Error `TTG004`** |
| `System.*` (other than listed above), `Microsoft.JSInterop.*` | Rejected | **Error `TTG004`** |

## Typed JS-to-C# Error Handling Pattern

Unhandled exceptions thrown inside a `*.razor.ts` method surface in C# as untyped `JSException`. Because generic DTOs are rejected (`TTG004`), define concrete non-generic result and error records for operations where C# needs structured error codes:

```csharp
public sealed record JsError(string Code, string Message);

public sealed record LoadSeriesResult(
    bool Ok,
    ChartPoint[]? Points,
    JsError? Error);

[JsContract(ModulePath = "Components/Chart.razor.ts")]
public interface IChartJs
{
    ValueTask<LoadSeriesResult> LoadSeries(string seriesId);
}
```

In `Components/Chart.razor.ts`:

```ts
import type { IChartJs, LoadSeriesResult } from "./Chart.razor.contract.d.ts";

export function create(): IChartJs {
  return {
    async loadSeries(seriesId: string): Promise<LoadSeriesResult> {
      try {
        if (!seriesId.trim()) {
          return {
            ok: false,
            points: null,
            error: { code: "INVALID_SERIES", message: "Series ID is required." },
          };
        }
        return { ok: true, points: [{ x: 0, y: 1, label: "t0" }], error: null };
      } catch (err) {
        return {
          ok: false,
          points: null,
          error: {
            code: "UNEXPECTED",
            message: err instanceof Error ? err.message : String(err),
          },
        };
      }
    },
  };
}
```

Keep raw `try/catch (JSException)` around calls in C# as a fallback for unexpected transport failures (such as a failed module import or lost circuit).
