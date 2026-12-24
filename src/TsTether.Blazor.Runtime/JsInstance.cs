using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace TsTether.Blazor.Runtime;

/// <summary>
/// Manages the lifecycle of a single colocated JavaScript ES module instance via composition.
/// Call <see cref="StartAsync{TOwner}"/> only from <c>OnAfterRenderAsync</c>.
/// </summary>
/// <remarks>
/// Expected JS module contract:
/// <code>
/// export function create(host, dotnet) {
///   return {
///     // instance methods invoked via InvokeVoidAsync / InvokeAsync
///     dispose() { /* release DOM listeners, timers, observers */ }
///   };
/// }
/// </code>
/// </remarks>
public sealed partial class JsInstance : IAsyncDisposable
{
    private const DynamicallyAccessedMemberTypes JsReturnMemberTypes =
        DynamicallyAccessedMemberTypes.PublicConstructors |
        DynamicallyAccessedMemberTypes.PublicFields |
        DynamicallyAccessedMemberTypes.PublicProperties;

    private readonly IJSRuntime _jsRuntime;
    private readonly ILogger<JsInstance>? _logger;
    private readonly object _gate = new();

    private Task? _startTask;
    private Task? _disposeTask;
    private bool _isStarted;
    private bool _isDisposed;
    private IJSObjectReference? _module;
    private IJSObjectReference? _instance;
    private IDisposable? _dotNetRef;

    /// <summary>
    /// Initializes a new <see cref="JsInstance"/> bound to the supplied <see cref="IJSRuntime"/>.
    /// </summary>
    /// <param name="jsRuntime">The Blazor JS runtime used to import the module.</param>
    /// <param name="logger">Optional logger for unexpected cleanup failures during disposal.</param>
    public JsInstance(IJSRuntime jsRuntime, ILogger<JsInstance>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(jsRuntime);
        _jsRuntime = jsRuntime;
        _logger = logger;
    }

    /// <summary>
    /// Gets a value indicating whether the JavaScript instance has been created and is ready for calls.
    /// </summary>
    public bool IsStarted
    {
        get
        {
            lock (_gate)
            {
                return _isStarted && !_isDisposed;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether this instance has been disposed or disposal has started.
    /// </summary>
    public bool IsDisposed
    {
        get
        {
            lock (_gate)
            {
                return _isDisposed;
            }
        }
    }

    /// <summary>
    /// Imports the ES module at <paramref name="modulePath"/> and invokes its exported <c>create(host, dotnet)</c> function.
    /// Must be called only from <c>OnAfterRenderAsync</c>.
    /// </summary>
    /// <typeparam name="TOwner">The owner component or callback object type exposed to JavaScript.</typeparam>
    /// <param name="modulePath">The URL/path of the ES module to import.</param>
    /// <param name="host">The host DOM element reference passed as the first argument to <c>create</c>.</param>
    /// <param name="owner">The .NET object wrapped in a <see cref="DotNetObjectReference{TValue}"/> passed as the second argument to <c>create</c>.</param>
    /// <param name="cancellationToken">Optional cancellation token for module import and instance creation.</param>
    /// <returns>
    /// A task representing the startup operation. Repeated or concurrent calls while starting or after succeeding
    /// return the exact same <see cref="Task"/> instance without importing or creating the module twice.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="modulePath"/> is null, empty, or whitespace.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This instance has already been disposed.</exception>
    /// <remarks>
    /// If import or <c>create</c> fails (or is canceled), all partially created resources are cleaned up
    /// and the failed start task is cleared (unless already disposed), allowing a subsequent retry.
    /// </remarks>
    public Task StartAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] TOwner>(
        string modulePath,
        ElementReference host,
        TOwner owner,
        CancellationToken cancellationToken = default)
        where TOwner : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modulePath);
        ArgumentNullException.ThrowIfNull(owner);

        TaskCompletionSource startTcs;
        lock (_gate)
        {
            if (_isDisposed)
            {
                return Task.FromException(new ObjectDisposedException(nameof(JsInstance)));
            }

            if (_startTask is not null)
            {
                return _startTask;
            }

            startTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _startTask = startTcs.Task;
        }

        _ = RunStartAsync(startTcs, modulePath, host, owner, cancellationToken);
        return startTcs.Task;
    }

    private async Task RunStartAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] TOwner>(
        TaskCompletionSource startTcs,
        string modulePath,
        ElementReference host,
        TOwner owner,
        CancellationToken cancellationToken)
        where TOwner : class
    {
        try
        {
            await StartCoreAsync(modulePath, host, owner, cancellationToken).ConfigureAwait(false);
            startTcs.TrySetResult();
        }
        catch (OperationCanceledException oce)
        {
            startTcs.TrySetCanceled(oce.CancellationToken);
        }
        catch (Exception ex)
        {
            startTcs.TrySetException(ex);
        }
    }

    /// <summary>
    /// Invokes a void method on the JavaScript instance returned by <c>create</c>.
    /// </summary>
    /// <param name="identifier">The method name on the JS instance.</param>
    /// <param name="args">Optional JSON-serializable arguments.</param>
    /// <returns>A <see cref="ValueTask"/> that completes immediately as a no-op if the instance has been disposed.</returns>
    /// <exception cref="ArgumentException"><paramref name="identifier"/> is null, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><see cref="StartAsync{TOwner}"/> has not completed successfully yet.</exception>
    public ValueTask InvokeVoidAsync(string identifier, params object?[]? args) =>
        InvokeVoidAsync(identifier, CancellationToken.None, args);

    /// <summary>
    /// Invokes a void method on the JavaScript instance returned by <c>create</c>.
    /// </summary>
    /// <param name="identifier">The method name on the JS instance.</param>
    /// <param name="cancellationToken">A cancellation token forwarded to JS interop.</param>
    /// <param name="args">Optional JSON-serializable arguments.</param>
    /// <returns>A <see cref="ValueTask"/> that completes immediately as a no-op if the instance has been disposed.</returns>
    /// <exception cref="ArgumentException"><paramref name="identifier"/> is null, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><see cref="StartAsync{TOwner}"/> has not completed successfully yet.</exception>
    public ValueTask InvokeVoidAsync(string identifier, CancellationToken cancellationToken, params object?[]? args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);

        IJSObjectReference? instance;
        lock (_gate)
        {
            if (_isDisposed)
            {
                return ValueTask.CompletedTask;
            }

            if (!_isStarted || _instance is null)
            {
                throw new InvalidOperationException(
                    "JsInstance has not been started. Call StartAsync from OnAfterRenderAsync before invoking JavaScript methods.");
            }

            instance = _instance;
        }

        // Pass-through wrapper: callers own error handling for explicit invocations;
        // DisposeAsync handles JSDisconnectedException/OperationCanceledException directly.
#pragma warning disable BL0016
        return instance.InvokeVoidAsync(identifier, cancellationToken, args);
#pragma warning restore BL0016
    }

    /// <summary>
    /// Invokes a method returning <typeparamref name="TValue"/> on the JavaScript instance returned by <c>create</c>.
    /// </summary>
    /// <typeparam name="TValue">The expected JSON-deserializable return type.</typeparam>
    /// <param name="identifier">The method name on the JS instance.</param>
    /// <param name="args">Optional JSON-serializable arguments.</param>
    /// <returns>
    /// The returned value, or <see langword="default"/>(<typeparamref name="TValue"/>) if the instance has been disposed.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="identifier"/> is null, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><see cref="StartAsync{TOwner}"/> has not completed successfully yet.</exception>
    public ValueTask<TValue?> InvokeAsync<[DynamicallyAccessedMembers(JsReturnMemberTypes)] TValue>(
        string identifier,
        params object?[]? args) =>
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    /// <summary>
    /// Invokes a method returning <typeparamref name="TValue"/> on the JavaScript instance returned by <c>create</c>.
    /// </summary>
    /// <typeparam name="TValue">The expected JSON-deserializable return type.</typeparam>
    /// <param name="identifier">The method name on the JS instance.</param>
    /// <param name="cancellationToken">A cancellation token forwarded to JS interop.</param>
    /// <param name="args">Optional JSON-serializable arguments.</param>
    /// <returns>
    /// The returned value, or <see langword="default"/>(<typeparamref name="TValue"/>) if the instance has been disposed.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="identifier"/> is null, empty, or whitespace.</exception>
    /// <exception cref="InvalidOperationException"><see cref="StartAsync{TOwner}"/> has not completed successfully yet.</exception>
    public ValueTask<TValue?> InvokeAsync<[DynamicallyAccessedMembers(JsReturnMemberTypes)] TValue>(
        string identifier,
        CancellationToken cancellationToken,
        params object?[]? args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);

        IJSObjectReference? instance;
        lock (_gate)
        {
            if (_isDisposed)
            {
                return ValueTask.FromResult<TValue?>(default);
            }

            if (!_isStarted || _instance is null)
            {
                throw new InvalidOperationException(
                    "JsInstance has not been started. Call StartAsync from OnAfterRenderAsync before invoking JavaScript methods.");
            }

            instance = _instance;
        }

        // Pass-through wrapper: callers own error handling for explicit invocations;
        // DisposeAsync handles JSDisconnectedException/OperationCanceledException directly.
#pragma warning disable BL0016
        return instance.InvokeAsync<TValue?>(identifier, cancellationToken, args);
#pragma warning restore BL0016
    }

    /// <summary>
    /// Idempotently disposes the JavaScript instance, imported module, and <see cref="DotNetObjectReference{TValue}"/>.
    /// </summary>
    /// <remarks>
    /// If called while <see cref="StartAsync{TOwner}"/> is still in-flight, waits for the active import or
    /// <c>create</c> call to settle and then cleans up all created resources in order:
    /// JS <c>dispose()</c>, <c>instance.DisposeAsync()</c>, <c>module.DisposeAsync()</c>, and <c>dotNetRef.Dispose()</c>.
    /// <see cref="JSDisconnectedException"/> and <see cref="OperationCanceledException"/> are silently ignored;
    /// any other exception is logged via <see cref="ILogger"/> while remaining cleanup steps continue.
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        Task disposeTask;
        lock (_gate)
        {
            if (_disposeTask is not null)
            {
                return new ValueTask(_disposeTask);
            }

            _isDisposed = true;
            _isStarted = false;
            var inFlightStart = _startTask;
            _disposeTask = DisposeCoreAsync(inFlightStart);
            disposeTask = _disposeTask;
        }

        return new ValueTask(disposeTask);
    }

    private async Task StartCoreAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] TOwner>(
        string modulePath,
        ElementReference host,
        TOwner owner,
        CancellationToken cancellationToken)
        where TOwner : class
    {
        IJSObjectReference? localModule = null;
        IDisposable? localDotNetRef = null;
        IJSObjectReference? localInstance = null;
        var moduleStored = false;
        var dotNetRefStored = false;
        var instanceStored = false;

        try
        {
            localModule = await _jsRuntime
                .InvokeAsync<IJSObjectReference>("import", cancellationToken, modulePath)
                .ConfigureAwait(false);

            lock (_gate)
            {
                _module = localModule;
                moduleStored = true;

                if (_isDisposed)
                {
                    // Hand ownership to DisposeCoreAsync, which is awaiting this task.
                    return;
                }
            }

            localDotNetRef = DotNetObjectReference.Create(owner);

            lock (_gate)
            {
                _dotNetRef = localDotNetRef;
                dotNetRefStored = true;

                if (_isDisposed)
                {
                    return;
                }
            }

            localInstance = await localModule
                .InvokeAsync<IJSObjectReference>("create", cancellationToken, host, localDotNetRef)
                .ConfigureAwait(false);

            lock (_gate)
            {
                _instance = localInstance;
                instanceStored = true;

                if (!_isDisposed)
                {
                    _isStarted = true;
                }
            }
        }
        catch
        {
            IJSObjectReference? cleanupInstance = null;
            IJSObjectReference? cleanupModule = null;
            IDisposable? cleanupDotNetRef = null;

            lock (_gate)
            {
                if (!_isDisposed)
                {
                    cleanupInstance = instanceStored ? _instance : localInstance;
                    cleanupModule = moduleStored ? _module : localModule;
                    cleanupDotNetRef = dotNetRefStored ? _dotNetRef : localDotNetRef;

                    _instance = null;
                    _module = null;
                    _dotNetRef = null;
                    _isStarted = false;
                    _startTask = null;
                }
                else
                {
                    // Store any newly created handles that weren't yet attached so DisposeCoreAsync owns all cleanup.
                    if (!instanceStored && localInstance is not null)
                    {
                        _instance = localInstance;
                    }

                    if (!moduleStored && localModule is not null)
                    {
                        _module = localModule;
                    }

                    if (!dotNetRefStored && localDotNetRef is not null)
                    {
                        _dotNetRef = localDotNetRef;
                    }
                }
            }

            if (cleanupInstance is not null || cleanupModule is not null || cleanupDotNetRef is not null)
            {
                await CleanupResourcesAsync(cleanupInstance, cleanupModule, cleanupDotNetRef).ConfigureAwait(false);
            }

            throw;
        }
    }

    private async Task DisposeCoreAsync(Task? inFlightStart)
    {
        if (inFlightStart is not null && !inFlightStart.IsCompleted)
        {
            try
            {
                await inFlightStart.ConfigureAwait(false);
            }
            catch
            {
                // Startup failure is already surfaced to StartAsync callers; continue cleanup of any stored handles.
            }
        }

        IJSObjectReference? instance;
        IJSObjectReference? module;
        IDisposable? dotNetRef;

        lock (_gate)
        {
            instance = _instance;
            module = _module;
            dotNetRef = _dotNetRef;

            _instance = null;
            _module = null;
            _dotNetRef = null;
            _isStarted = false;
        }

        await CleanupResourcesAsync(instance, module, dotNetRef).ConfigureAwait(false);
    }

    private async Task CleanupResourcesAsync(
        IJSObjectReference? instance,
        IJSObjectReference? module,
        IDisposable? dotNetRef)
    {
        if (instance is not null)
        {
            try
            {
                await instance.InvokeVoidAsync("dispose").ConfigureAwait(false);
            }
            catch (JSDisconnectedException)
            {
                // Expected during circuit disconnect.
            }
            catch (OperationCanceledException)
            {
                // Expected during host shutdown or cancellation.
            }
            catch (Exception ex)
            {
                LogCleanupError("JS instance dispose()", ex);
            }

            try
            {
                await instance.DisposeAsync().ConfigureAwait(false);
            }
            catch (JSDisconnectedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogCleanupError("JS instance reference DisposeAsync()", ex);
            }
        }

        if (module is not null)
        {
            try
            {
                await module.DisposeAsync().ConfigureAwait(false);
            }
            catch (JSDisconnectedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogCleanupError("JS module reference DisposeAsync()", ex);
            }
        }

        if (dotNetRef is not null)
        {
            try
            {
                dotNetRef.Dispose();
            }
            catch (JSDisconnectedException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogCleanupError("DotNetObjectReference.Dispose()", ex);
            }
        }
    }

    private void LogCleanupError(string step, Exception exception)
    {
        if (_logger is not null)
        {
            Log.CleanupStepFailed(_logger, step, exception);
        }
    }

    private static partial class Log
    {
        [LoggerMessage(
            EventId = 1,
            Level = LogLevel.Warning,
            Message = "Unexpected error during TsTether JS cleanup step '{Step}'. Remaining cleanup steps will continue.")]
        public static partial void CleanupStepFailed(ILogger logger, string step, Exception exception);
    }
}
