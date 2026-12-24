using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace TsTether.Blazor.Runtime.Tests;

internal sealed class FakeCall
{
    public FakeCall(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        Identifier = identifier;
        CancellationToken = cancellationToken;
        Args = args ?? [];
    }

    public string Identifier { get; }
    public CancellationToken CancellationToken { get; }
    public object?[] Args { get; }
}

internal sealed class FakeJSRuntime : IJSRuntime
{
    private readonly List<string> _events;

    public FakeJSRuntime(List<string>? events = null)
    {
        _events = events ?? [];
    }

    public List<FakeCall> Calls { get; } = [];
    public Func<string, CancellationToken, object?[]?, ValueTask<IJSObjectReference>>? ImportHandler { get; set; }

    public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicConstructors |
        DynamicallyAccessedMemberTypes.PublicFields |
        DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(
        string identifier,
        object?[]? args) =>
#pragma warning disable BL0016 // Test double delegates directly to the CancellationToken overload.
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);
#pragma warning restore BL0016

    public async ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicConstructors |
        DynamicallyAccessedMemberTypes.PublicFields |
        DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(
        string identifier,
        CancellationToken cancellationToken,
        object?[]? args)
    {
        Calls.Add(new FakeCall(identifier, cancellationToken, args));
        _events.Add($"runtime:{identifier}");

        if (identifier == "import" && ImportHandler is not null)
        {
            var result = await ImportHandler(identifier, cancellationToken, args).ConfigureAwait(false);
            return (TValue)result;
        }

        throw new InvalidOperationException($"Unexpected JSRuntime call: {identifier}");
    }
}

internal sealed class FakeJSObjectReference : IJSObjectReference
{
    private readonly string _name;
    private readonly List<string> _events;

    public FakeJSObjectReference(string name, List<string>? events = null)
    {
        _name = name;
        _events = events ?? [];
    }

    public List<FakeCall> Calls { get; } = [];
    public int DisposeCount { get; private set; }
    public Func<string, CancellationToken, object?[]?, ValueTask<object?>>? InvokeHandler { get; set; }
    public Func<ValueTask>? DisposeHandler { get; set; }

    public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicConstructors |
        DynamicallyAccessedMemberTypes.PublicFields |
        DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(
        string identifier,
        object?[]? args) =>
#pragma warning disable BL0016 // Test double delegates directly to the CancellationToken overload.
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);
#pragma warning restore BL0016

    public async ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicConstructors |
        DynamicallyAccessedMemberTypes.PublicFields |
        DynamicallyAccessedMemberTypes.PublicProperties)] TValue>(
        string identifier,
        CancellationToken cancellationToken,
        object?[]? args)
    {
        Calls.Add(new FakeCall(identifier, cancellationToken, args));
        _events.Add($"{_name}:{identifier}");

        if (InvokeHandler is not null)
        {
            var result = await InvokeHandler(identifier, cancellationToken, args).ConfigureAwait(false);
            if (result is null)
            {
                return default!;
            }

            return (TValue)result;
        }

        return default!;
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        _events.Add($"{_name}:DisposeAsync");
        return DisposeHandler?.Invoke() ?? ValueTask.CompletedTask;
    }
}

internal sealed record LoggedEntry(LogLevel Level, EventId EventId, string Message, Exception? Exception);

internal sealed class FakeLogger<T> : ILogger<T>
{
    public List<LoggedEntry> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Entries.Add(new LoggedEntry(logLevel, eventId, formatter(state, exception), exception));
    }
}
