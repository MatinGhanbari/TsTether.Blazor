using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Xunit;

namespace TsTether.Blazor.Runtime.Tests;

public sealed class JsInstanceTests
{
    private sealed class TestOwner
    {
        [JSInvokable]
        public void Ping() { }
    }

    private static (FakeJSRuntime Runtime, FakeJSObjectReference Module, FakeJSObjectReference Instance, List<string> Events)
        CreateHappyPathFakes(Action<DotNetObjectReference<TestOwner>>? captureDotNetRef = null)
    {
        var events = new List<string>();
        var jsInstance = new FakeJSObjectReference("instance", events);
        var jsModule = new FakeJSObjectReference("module", events)
        {
            InvokeHandler = (id, _, args) =>
            {
                if (id == "create")
                {
                    if (args is { Length: >= 2 } && args[1] is DotNetObjectReference<TestOwner> dotNetRef)
                    {
                        captureDotNetRef?.Invoke(dotNetRef);
                    }

                    return ValueTask.FromResult<object?>(jsInstance);
                }

                throw new InvalidOperationException($"Unexpected module call: {id}");
            }
        };
        var runtime = new FakeJSRuntime(events)
        {
            ImportHandler = (_, _, _) => ValueTask.FromResult<IJSObjectReference>(jsModule)
        };

        return (runtime, jsModule, jsInstance, events);
    }

    [Fact]
    public async Task HappyPath_ImportsCreatesInvokesAndDisposesInOrder()
    {
        DotNetObjectReference<TestOwner>? capturedRef = null;
        var (runtime, module, jsInstance, events) = CreateHappyPathFakes(r => capturedRef = r);
        jsInstance.InvokeHandler = (id, _, args) => id switch
        {
            "getValue" => ValueTask.FromResult<object?>(42),
            "notify" => ValueTask.FromResult<object?>(null),
            "dispose" => ValueTask.FromResult<object?>(null),
            _ => throw new InvalidOperationException($"Unexpected call: {id}")
        };

        var logger = new FakeLogger<JsInstance>();
        var sut = new JsInstance(runtime, logger);
        var owner = new TestOwner();
        var host = new ElementReference("host-1");

        await sut.StartAsync("./Widget.razor.js", host, owner);

        Assert.True(sut.IsStarted);
        Assert.False(sut.IsDisposed);
        Assert.Single(runtime.Calls);
        Assert.Equal("import", runtime.Calls[0].Identifier);
        Assert.Equal("./Widget.razor.js", runtime.Calls[0].Args[0]);

        var createCall = Assert.Single(module.Calls);
        Assert.Equal("create", createCall.Identifier);
        Assert.Equal(host, createCall.Args[0]);
        Assert.NotNull(capturedRef);
        Assert.Same(owner, capturedRef.Value);

        await sut.InvokeVoidAsync("notify", "hello");
        var value = await sut.InvokeAsync<int>("getValue");
        Assert.Equal(42, value);

        await sut.DisposeAsync();

        Assert.False(sut.IsStarted);
        Assert.True(sut.IsDisposed);
        Assert.Equal(1, jsInstance.DisposeCount);
        Assert.Equal(1, module.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => _ = capturedRef.Value);
        Assert.Empty(logger.Entries);

        var disposeIdx = events.IndexOf("instance:dispose");
        var instDisposeIdx = events.IndexOf("instance:DisposeAsync");
        var modDisposeIdx = events.IndexOf("module:DisposeAsync");
        Assert.True(disposeIdx >= 0 && instDisposeIdx > disposeIdx && modDisposeIdx > instDisposeIdx,
            $"Unexpected event order: {string.Join(" -> ", events)}");
    }

    [Fact]
    public async Task StartAsync_RepeatedAndConcurrentCalls_ReturnSameTaskAndImportOnce()
    {
        var importTcs = new TaskCompletionSource<IJSObjectReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (_, module, _, _) = CreateHappyPathFakes();
        var runtime = new FakeJSRuntime
        {
            ImportHandler = (_, _, _) => new ValueTask<IJSObjectReference>(importTcs.Task)
        };

        var sut = new JsInstance(runtime);
        var owner = new TestOwner();
        var host = new ElementReference("host-2");

        var t1 = sut.StartAsync("./m.razor.js", host, owner);
        var t2 = sut.StartAsync("./m.razor.js", host, owner);
        Assert.Same(t1, t2);

        importTcs.SetResult(module);
        await Task.WhenAll(t1, t2);

        var t3 = sut.StartAsync("./m.razor.js", host, owner);
        Assert.Same(t1, t3);
        Assert.Single(runtime.Calls);
        Assert.Single(module.Calls);

        await sut.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_ImportFailure_CleansStateAndAllowsRetry()
    {
        var attempt = 0;
        var (_, module, _, _) = CreateHappyPathFakes();
        var runtime = new FakeJSRuntime
        {
            ImportHandler = (_, _, _) =>
            {
                attempt++;
                if (attempt == 1)
                {
                    return ValueTask.FromException<IJSObjectReference>(new JSException("404 Not Found"));
                }

                return ValueTask.FromResult<IJSObjectReference>(module);
            }
        };

        var sut = new JsInstance(runtime);
        var owner = new TestOwner();
        var host = new ElementReference("host-3");

        await Assert.ThrowsAsync<JSException>(() => sut.StartAsync("./missing.razor.js", host, owner));
        Assert.False(sut.IsStarted);
        Assert.False(sut.IsDisposed);

        await sut.StartAsync("./missing.razor.js", host, owner);
        Assert.True(sut.IsStarted);
        Assert.Equal(2, runtime.Calls.Count);
        Assert.Single(module.Calls);

        await sut.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_CreateFailure_DisposesModuleAndDotNetRefAndAllowsRetry()
    {
        DotNetObjectReference<TestOwner>? firstRef = null;
        var attempt = 0;
        var jsInstance = new FakeJSObjectReference("instance");
        var module = new FakeJSObjectReference("module")
        {
            InvokeHandler = (id, _, args) =>
            {
                if (id != "create")
                {
                    throw new InvalidOperationException(id);
                }

                attempt++;
                if (attempt == 1)
                {
                    firstRef = (DotNetObjectReference<TestOwner>)args![1]!;
                    return ValueTask.FromException<object?>(new JSException("create failed"));
                }

                return ValueTask.FromResult<object?>(jsInstance);
            }
        };
        var runtime = new FakeJSRuntime
        {
            ImportHandler = (_, _, _) => ValueTask.FromResult<IJSObjectReference>(module)
        };

        var sut = new JsInstance(runtime);
        var owner = new TestOwner();
        var host = new ElementReference("host-4");

        await Assert.ThrowsAsync<JSException>(() => sut.StartAsync("./broken.razor.js", host, owner));
        Assert.False(sut.IsStarted);
        Assert.Equal(1, module.DisposeCount);
        Assert.NotNull(firstRef);
        Assert.Throws<ObjectDisposedException>(() => _ = firstRef.Value);

        await sut.StartAsync("./broken.razor.js", host, owner);
        Assert.True(sut.IsStarted);
        Assert.Equal(2, runtime.Calls.Count);
        Assert.Equal(2, module.Calls.Count);

        await sut.DisposeAsync();
    }

    [Fact]
    public async Task InvokeMethods_BeforeStartAsync_ThrowInvalidOperationException()
    {
        var (runtime, _, _, _) = CreateHappyPathFakes();
        var sut = new JsInstance(runtime);

        var voidEx = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.InvokeVoidAsync("doWork").AsTask());
        var valEx = await Assert.ThrowsAsync<InvalidOperationException>(() => sut.InvokeAsync<int>("getWork").AsTask());

        Assert.Contains("StartAsync", voidEx.Message);
        Assert.Contains("OnAfterRenderAsync", voidEx.Message);
        Assert.Contains("StartAsync", valEx.Message);
        Assert.Contains("OnAfterRenderAsync", valEx.Message);
    }

    [Fact]
    public async Task InvokeMethods_AfterDisposeAsync_VoidIsNoOpAndValueReturnsDefault()
    {
        var (runtime, _, jsInstance, _) = CreateHappyPathFakes();
        var sut = new JsInstance(runtime);
        await sut.StartAsync("./m.razor.js", new ElementReference("host-6"), new TestOwner());
        await sut.DisposeAsync();

        var callsBefore = jsInstance.Calls.Count;
        await sut.InvokeVoidAsync("afterDispose");
        var intResult = await sut.InvokeAsync<int>("afterDisposeInt");
        var refResult = await sut.InvokeAsync<string>("afterDisposeString");

        Assert.Equal(callsBefore, jsInstance.Calls.Count);
        Assert.Equal(0, intResult);
        Assert.Null(refResult);
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotentSequentiallyAndConcurrently()
    {
        var disposeTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (runtime, module, jsInstance, _) = CreateHappyPathFakes();
        jsInstance.DisposeHandler = () => new ValueTask(disposeTcs.Task);

        var sut = new JsInstance(runtime);
        await sut.StartAsync("./m.razor.js", new ElementReference("host-7"), new TestOwner());

        var d1 = sut.DisposeAsync().AsTask();
        var d2 = sut.DisposeAsync().AsTask();
        Assert.Same(d1, d2);

        disposeTcs.SetResult();
        await Task.WhenAll(d1, d2);
        await sut.DisposeAsync();

        Assert.Single(jsInstance.Calls, c => c.Identifier == "dispose");
        Assert.Equal(1, jsInstance.DisposeCount);
        Assert.Equal(1, module.DisposeCount);
    }

    [Fact]
    public async Task DisposeAsync_MidImport_DisposesModuleWithoutCallingCreateOrLeaking()
    {
        var importTcs = new TaskCompletionSource<IJSObjectReference>(TaskCreationOptions.RunContinuationsAsynchronously);
        var module = new FakeJSObjectReference("module");
        var runtime = new FakeJSRuntime
        {
            ImportHandler = (_, _, _) => new ValueTask<IJSObjectReference>(importTcs.Task)
        };

        var sut = new JsInstance(runtime);
        var startTask = sut.StartAsync("./slow.razor.js", new ElementReference("host-8"), new TestOwner());
        var disposeTask = sut.DisposeAsync().AsTask();

        importTcs.SetResult(module);
        await Task.WhenAll(startTask, disposeTask);

        Assert.True(sut.IsDisposed);
        Assert.False(sut.IsStarted);
        Assert.Empty(module.Calls);
        Assert.Equal(1, module.DisposeCount);
    }

    [Fact]
    public async Task DisposeAsync_MidCreate_CallsJsDisposeAndDisposesAllResources()
    {
        DotNetObjectReference<TestOwner>? capturedRef = null;
        var createTcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<string>();
        var jsInstance = new FakeJSObjectReference("instance", events);
        var module = new FakeJSObjectReference("module", events)
        {
            InvokeHandler = (id, _, args) =>
            {
                Assert.Equal("create", id);
                capturedRef = (DotNetObjectReference<TestOwner>)args![1]!;
                return new ValueTask<object?>(createTcs.Task);
            }
        };
        var runtime = new FakeJSRuntime(events)
        {
            ImportHandler = (_, _, _) => ValueTask.FromResult<IJSObjectReference>(module)
        };

        var sut = new JsInstance(runtime);
        var startTask = sut.StartAsync("./slow-create.razor.js", new ElementReference("host-9"), new TestOwner());

        // Ensure create has been invoked before calling DisposeAsync.
        Assert.Single(module.Calls);
        var disposeTask = sut.DisposeAsync().AsTask();
        Assert.False(disposeTask.IsCompleted);

        createTcs.SetResult(jsInstance);
        await Task.WhenAll(startTask, disposeTask);

        Assert.True(sut.IsDisposed);
        Assert.False(sut.IsStarted);
        Assert.Single(jsInstance.Calls, c => c.Identifier == "dispose");
        Assert.Equal(1, jsInstance.DisposeCount);
        Assert.Equal(1, module.DisposeCount);
        Assert.NotNull(capturedRef);
        Assert.Throws<ObjectDisposedException>(() => _ = capturedRef.Value);
    }

    [Fact]
    public async Task DisposeAsync_JSDisconnectedException_IsIgnoredAndCompletesAllCleanup()
    {
        DotNetObjectReference<TestOwner>? capturedRef = null;
        var (runtime, module, jsInstance, _) = CreateHappyPathFakes(r => capturedRef = r);
        jsInstance.InvokeHandler = (id, _, _) =>
            id == "dispose"
                ? ValueTask.FromException<object?>(new JSDisconnectedException("circuit disconnected"))
                : ValueTask.FromResult<object?>(null);
        jsInstance.DisposeHandler = () => ValueTask.FromException(new JSDisconnectedException("disconnected"));
        module.DisposeHandler = () => ValueTask.FromException(new JSDisconnectedException("disconnected"));

        var logger = new FakeLogger<JsInstance>();
        var sut = new JsInstance(runtime, logger);
        await sut.StartAsync("./m.razor.js", new ElementReference("host-10"), new TestOwner());

        await sut.DisposeAsync();

        Assert.Empty(logger.Entries);
        Assert.Equal(1, jsInstance.DisposeCount);
        Assert.Equal(1, module.DisposeCount);
        Assert.NotNull(capturedRef);
        Assert.Throws<ObjectDisposedException>(() => _ = capturedRef.Value);
    }

    [Fact]
    public async Task DisposeAsync_OperationCanceledException_IsIgnoredAndCompletesAllCleanup()
    {
        DotNetObjectReference<TestOwner>? capturedRef = null;
        var (runtime, module, jsInstance, _) = CreateHappyPathFakes(r => capturedRef = r);
        jsInstance.InvokeHandler = (id, _, _) =>
            id == "dispose"
                ? ValueTask.FromException<object?>(new OperationCanceledException("canceled"))
                : ValueTask.FromResult<object?>(null);
        jsInstance.DisposeHandler = () => ValueTask.FromException(new OperationCanceledException("canceled"));
        module.DisposeHandler = () => ValueTask.FromException(new OperationCanceledException("canceled"));

        var logger = new FakeLogger<JsInstance>();
        var sut = new JsInstance(runtime, logger);
        await sut.StartAsync("./m.razor.js", new ElementReference("host-11"), new TestOwner());

        await sut.DisposeAsync();

        Assert.Empty(logger.Entries);
        Assert.Equal(1, jsInstance.DisposeCount);
        Assert.Equal(1, module.DisposeCount);
        Assert.NotNull(capturedRef);
        Assert.Throws<ObjectDisposedException>(() => _ = capturedRef.Value);
    }

    [Fact]
    public async Task DisposeAsync_UnexpectedExceptions_AreLoggedAndRemainingCleanupContinues()
    {
        DotNetObjectReference<TestOwner>? capturedRef = null;
        var (runtime, module, jsInstance, _) = CreateHappyPathFakes(r => capturedRef = r);
        var jsDisposeEx = new JSException("boom in js dispose");
        var refDisposeEx = new InvalidOperationException("boom in instance DisposeAsync");

        jsInstance.InvokeHandler = (id, _, _) =>
            id == "dispose"
                ? ValueTask.FromException<object?>(jsDisposeEx)
                : ValueTask.FromResult<object?>(null);
        jsInstance.DisposeHandler = () => ValueTask.FromException(refDisposeEx);

        var logger = new FakeLogger<JsInstance>();
        var sut = new JsInstance(runtime, logger);
        await sut.StartAsync("./m.razor.js", new ElementReference("host-12"), new TestOwner());

        await sut.DisposeAsync();

        Assert.Equal(2, logger.Entries.Count);
        Assert.All(logger.Entries, e => Assert.Equal(LogLevel.Warning, e.Level));
        Assert.Contains(logger.Entries, e => ReferenceEquals(e.Exception, jsDisposeEx));
        Assert.Contains(logger.Entries, e => ReferenceEquals(e.Exception, refDisposeEx));
        Assert.Equal(1, jsInstance.DisposeCount);
        Assert.Equal(1, module.DisposeCount);
        Assert.NotNull(capturedRef);
        Assert.Throws<ObjectDisposedException>(() => _ = capturedRef.Value);
    }

    [Fact]
    public async Task DisposeAsync_DisposesDotNetObjectReference()
    {
        DotNetObjectReference<TestOwner>? capturedRef = null;
        var (runtime, _, _, _) = CreateHappyPathFakes(r => capturedRef = r);
        var sut = new JsInstance(runtime);
        var owner = new TestOwner();

        await sut.StartAsync("./m.razor.js", new ElementReference("host-13"), owner);
        Assert.NotNull(capturedRef);
        Assert.Same(owner, capturedRef.Value);

        await sut.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => _ = capturedRef.Value);
    }

    [Fact]
    public async Task InvokeMethods_ForwardCancellationToken()
    {
        var (runtime, _, jsInstance, _) = CreateHappyPathFakes();
        jsInstance.InvokeHandler = (id, _, _) =>
            id == "valOp" ? ValueTask.FromResult<object?>("ok") : ValueTask.FromResult<object?>(null);

        var sut = new JsInstance(runtime);
        await sut.StartAsync("./m.razor.js", new ElementReference("host-14"), new TestOwner());

        using var ctsVoid = new CancellationTokenSource();
        using var ctsVal = new CancellationTokenSource();

        await sut.InvokeVoidAsync("voidOp", ctsVoid.Token, 123);
        var result = await sut.InvokeAsync<string>("valOp", ctsVal.Token, "abc");

        Assert.Equal("ok", result);
        Assert.Equal(ctsVoid.Token, jsInstance.Calls[0].CancellationToken);
        Assert.Equal(new object?[] { 123 }, jsInstance.Calls[0].Args);
        Assert.Equal(ctsVal.Token, jsInstance.Calls[1].CancellationToken);
        Assert.Equal(new object?[] { "abc" }, jsInstance.Calls[1].Args);

        await sut.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_CanceledTokenDuringImportOrCreate_CleansUpAndAllowsRetry()
    {
        var attempt = 0;
        var jsInstance = new FakeJSObjectReference("instance");
        var module = new FakeJSObjectReference("module")
        {
            InvokeHandler = (id, ct, _) =>
            {
                Assert.Equal("create", id);
                if (attempt == 2)
                {
                    ct.ThrowIfCancellationRequested();
                }

                return ValueTask.FromResult<object?>(jsInstance);
            }
        };
        var runtime = new FakeJSRuntime
        {
            ImportHandler = (_, ct, _) =>
            {
                attempt++;
                if (attempt == 1)
                {
                    ct.ThrowIfCancellationRequested();
                }

                return ValueTask.FromResult<IJSObjectReference>(module);
            }
        };

        var sut = new JsInstance(runtime);
        var owner = new TestOwner();
        var host = new ElementReference("host-15");

        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();

        // Cancel during import.
        var importCancel = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.StartAsync("./m.razor.js", host, owner, canceledCts.Token));
        Assert.Equal(canceledCts.Token, importCancel.CancellationToken);
        Assert.False(sut.IsStarted);

        // Cancel during create (import succeeds, create throws OCE).
        var createCancel = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sut.StartAsync("./m.razor.js", host, owner, canceledCts.Token));
        Assert.Equal(canceledCts.Token, createCancel.CancellationToken);
        Assert.False(sut.IsStarted);
        Assert.Equal(1, module.DisposeCount);

        // Retry with non-canceled token succeeds.
        await sut.StartAsync("./m.razor.js", host, owner, CancellationToken.None);
        Assert.True(sut.IsStarted);

        await sut.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_AfterDisposeAsync_ThrowsObjectDisposedException()
    {
        var (runtime, _, _, _) = CreateHappyPathFakes();
        var sut = new JsInstance(runtime);
        await sut.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            sut.StartAsync("./m.razor.js", new ElementReference("host-16"), new TestOwner()));
        Assert.Empty(runtime.Calls);
    }

    [Fact]
    public async Task ConstructorAndArguments_ValidateNullAndWhitespace()
    {
        Assert.Throws<ArgumentNullException>(() => new JsInstance(null!));

        var (runtime, _, _, _) = CreateHappyPathFakes();
        var sut = new JsInstance(runtime);
        var host = new ElementReference("host-17");

        await Assert.ThrowsAsync<ArgumentException>(() => sut.StartAsync("  ", host, new TestOwner()));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sut.StartAsync("./m.razor.js", host, (TestOwner)null!));
        await Assert.ThrowsAsync<ArgumentException>(() => sut.InvokeVoidAsync("").AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => sut.InvokeAsync<int>(" ").AsTask());
    }
}
