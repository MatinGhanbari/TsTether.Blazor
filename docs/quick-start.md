# Quick Start

Install the single `TsTether.Blazor` metapackage to get the runtime helper, MSBuild TypeScript pipeline (bundled native `esbuild` and `tsc`), and incremental Roslyn source generator in one command.

## 1. Install

```bash
dotnet add package TsTether.Blazor --prerelease
```

Or add it directly to your `.csproj`:

```xml
<ItemGroup>
  <PackageReference Include="TsTether.Blazor" Version="0.4.0-preview.1" />
</ItemGroup>
```

The metapackage brings in:

- `TsTether.Blazor.Runtime` (`0.4.0-preview.1`) — `JsInstance`, `[JsContract]`, `[JsEvents]`, and `[TsTetherContractSchema]`
- `TsTether.Blazor.Build` (`0.4.0-preview.1`) — MSBuild targets, `TsTether.Blazor.DtsGen`, native `esbuild 0.28.2`, and native `typescript 7.1.2`
- `TsTether.Blazor.Generator` (`0.4.0-preview.1`) — incremental Roslyn source generator (`TTG001`–`TTG005`, `TTG101`)

> **Prefer granular packages?** You can reference `TsTether.Blazor.Runtime`, `TsTether.Blazor.Build`, and `TsTether.Blazor.Generator` individually with `PrivateAssets="all"` on the build and generator packages.

## 2. Define a typed contract

Create two interfaces decorated with `[JsContract]` and `[JsEvents]` (no base class, no manual `[JSInvokable]`):

```csharp
using TsTether.Blazor.Runtime;

namespace MyApp.Components;

public enum ChartMode { Line = 0, Bar = 1 }

[JsContract(ModulePath = "Components/Chart.razor.ts", EventsType = typeof(IChartEvents))]
public interface IChartJs
{
    ValueTask Render(double[] data, ChartMode mode);
    ValueTask<int> HitTest(double x, double y, CancellationToken ct = default);
}

[JsEvents]
public interface IChartEvents
{
    Task OnSelected(int index);
}
```

## 3. Add a colocated `Chart.razor.ts`

Import the generated types from `./Chart.razor.contract.d.ts` (resolved through `obj/.../tstether/tsconfig.tstether.json` using `rootDirs`):

```ts
import type { ChartJs, ChartEvents, ChartMode } from "./Chart.razor.contract.d.ts";

export function create(host: HTMLElement, dotnet: ChartEvents): ChartJs {
  const onClick = () => {
    void dotnet.invokeMethodAsync("onSelected", 0);
  };
  host.addEventListener("click", onClick);

  return {
    render(data: number[], mode: ChartMode) {
      void data.length;
      void mode;
    },
    hitTest(x: number, y: number) {
      return Math.round(x + y);
    },
    dispose() {
      host.removeEventListener("click", onClick);
    },
  };
}
```

> **Important:** Always import from `./<Component>.razor.contract.d.ts`, never from `./<Component>.razor.d.ts`, to avoid TypeScript `TS2303` circular definition errors.

## 4. Wire the component in `OnAfterRenderAsync`

Use composition and implement `IAsyncDisposable`. Call `StartAsync` **only** inside `OnAfterRenderAsync(bool firstRender)`:

```razor
@inject IJSRuntime JS
@implements IAsyncDisposable

<div @ref="_host"></div>

@code {
    private ElementReference _host;
    private ChartJsClient? _chart;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _chart = await ChartJsInterop.StartAsync(JS, "./Components/Chart.razor.js", _host, new Handler());
            await _chart.Render([1, 3, 2, 5], ChartMode.Line);
        }
    }

    public ValueTask DisposeAsync() => _chart?.DisposeAsync() ?? ValueTask.CompletedTask;

    private sealed class Handler : IChartEvents
    {
        public Task OnSelected(int index) => Task.CompletedTask;
    }
}
```

## 5. Build

```bash
dotnet build
```

On build, `TsTether.Blazor`:

1. Compiles C# and runs the source generator (`ChartJsClient`, `ChartEventsAdapter`, `ChartJsInterop`, and `[assembly: TsTetherContractSchema]`).
2. Runs `TsTether.Blazor.DtsGen` to emit `obj/.../tstether/types/Components/Chart.razor.contract.d.ts` and `tsconfig.tstether.json`.
3. Runs `tsc --noEmit` to type-check your TypeScript against the generated contract (type errors fail the build with file and line numbers).
4. Bundles `Chart.razor.ts` with `esbuild` into `obj/.../tstether/js/Components/Chart.razor.js` (sourcemap in Debug, minified in Release).
5. Registers the generated `.js` (and optional `.js.map`) as computed static web assets with `script-type=module`.

## Razor Class Libraries (RCLs)

When a component lives in a Razor Class Library (or a Blazor WebAssembly `.Client` project referenced by a Server host), load the module from its `_content/<PackageId>/...` URL, for example:

```csharp
await ChartJsInterop.StartAsync(JS, "./_content/MyRcl/Chart.razor.js", _host, events);
```
