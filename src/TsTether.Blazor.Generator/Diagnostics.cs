using Microsoft.CodeAnalysis;

namespace TsTether.Blazor.Generator;

internal static class Diagnostics
{
    private const string Category = "TsTether.Generator";

    public static readonly DiagnosticDescriptor InvalidContractInterface = new(
        id: "TTG001",
        title: "Invalid contract interface",
        messageFormat: "Interface '{0}' is not a valid TsTether contract: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidContractReturnType = new(
        id: "TTG002",
        title: "Invalid JsContract method return type",
        messageFormat: "Method '{0}.{1}' has invalid return type '{2}'. [JsContract] methods must return ValueTask, ValueTask<T>, Task, or Task<T>.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidEventsReturnType = new(
        id: "TTG003",
        title: "Invalid JsEvents method return type",
        messageFormat: "Method '{0}.{1}' has invalid return type '{2}'. [JsEvents] methods must return Task, ValueTask, Task<T>, or ValueTask<T>.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedType = new(
        id: "TTG004",
        title: "Unsupported type in TsTether contract",
        messageFormat: "Type '{0}' in '{1}' is not supported by TsTether.Blazor.Generator: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidModulePath = new(
        id: "TTG005",
        title: "Invalid or conflicting ModulePath",
        messageFormat: "ModulePath '{0}' on interface '{1}' is invalid: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor LongPrecisionWarning = new(
        id: "TTG101",
        title: "64-bit integer precision loss in JavaScript",
        messageFormat: "Type '{0}' in '{1}' maps to JavaScript 'number', which loses precision beyond -(2^53 - 1) to (2^53 - 1)",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);
}
