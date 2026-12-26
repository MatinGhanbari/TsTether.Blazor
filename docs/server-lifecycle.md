# Blazor Server Lifecycle, Cleanup, and Reconnect

This guide documents how to keep colocated `*.razor.ts` modules leak-free across Blazor Server re-renders, disposals, and circuit disconnects.

## Component Checklist (`*.razor`)

1. Implement `IAsyncDisposable` on the component.
2. Call generated `StartAsync` only inside `OnAfterRenderAsync(bool firstRender)`, never in `OnInitialized` or `OnInitializedAsync`.
3. Guard against disposal while `StartAsync` is awaiting module import or `create(...)`.
4. Cancel background loops (`PeriodicTimer`, timers, queues) before calling `DisposeAsync()` on the generated client.
5. Catch `JSDisconnectedException` and `OperationCanceledException` around background JS calls so circuit teardown stays clean.

See `samples/TsTether.Sample/TsTether.Sample.Client/Components/RealtimeChart.razor` for a complete implementation covering all five rules.

## Idempotent Attach / Detach / Dispose (`*.razor.ts`)

When a module manages DOM event listeners or observers, guard `attach`, `detach`, and `dispose` so repeated calls never double-subscribe or throw:

```ts
export function create(host: HTMLElement, dotnet: MyEvents): MyJs {
  let attached = false;
  let disposed = false;

  const onClick = () => {
    if (disposed) return;
    void dotnet.invokeMethodAsync("onClicked").catch(() => {
      // Circuit may be disconnected or disposed before the callback settles.
    });
  };

  const attach = () => {
    if (disposed || attached) return;
    attached = true;
    host.addEventListener("click", onClick);
  };

  const detach = () => {
    if (!attached) return;
    attached = false;
    host.removeEventListener("click", onClick);
  };

  attach();

  return {
    attach,
    detach,
    dispose() {
      if (disposed) return;
      disposed = true;
      detach();
    },
  };
}
```

## Disconnect and Reconnect Behavior

- **Active circuit (`detach` / `reattach`):** Calling `detach()` removes listeners without destroying the JS instance; calling `attach()` again re-subscribes once because of the `attached` flag.
- **JS -> C# calls while disconnected:** `dotnet.invokeMethodAsync(...)` returns a rejected Promise when the Blazor Server circuit is gone. Attach `.catch(...)` in `.razor.ts` to avoid unhandled Promise rejections in the browser console.
- **C# -> JS calls during teardown:** `JsInstance.DisposeAsync()` ignores `JSDisconnectedException` and `OperationCanceledException` while still completing `DotNetObjectReference.Dispose()`. For explicit `InvokeAsync` / `InvokeVoidAsync` calls from background loops (such as `PeriodicTimer`), catch `JSDisconnectedException` in the component loop.
- **Server restart:** After a server process restart, the previous Server circuit cannot resume automatically; Blazor shows its reconnect UI, and refreshing the page initializes a fresh circuit and JS instance.

## Verification Coverage

- Unit tests (`tests/TsTether.Blazor.Runtime.Tests/JsInstanceTests.cs`): cover idempotent `StartAsync`/`DisposeAsync`, mid-import and mid-create disposal, and `JSDisconnectedException`/`OperationCanceledException` cleanup.
- End-to-end browser tests (`tests/TsTether.Blazor.PlaywrightTests/RealtimeChartE2ETests.cs`): cover Server, WebAssembly, and Auto render modes, repeated navigation cleanup, and disconnect/fresh-page recovery.
