using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace TsTether.Blazor.Generator;

internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
    where T : IEquatable<T>
{
    public static readonly EquatableArray<T> Empty = new(ImmutableArray<T>.Empty);

    private readonly ImmutableArray<T> _array;

    public EquatableArray(ImmutableArray<T> array) => _array = array.IsDefault ? ImmutableArray<T>.Empty : array;

    public EquatableArray(IEnumerable<T> items) => _array = items is null ? ImmutableArray<T>.Empty : items.ToImmutableArray();

    public int Length => _array.IsDefault ? 0 : _array.Length;

    public T this[int index] => _array[index];

    public bool Equals(EquatableArray<T> other)
    {
        if (Length != other.Length)
        {
            return false;
        }

        for (var i = 0; i < Length; i++)
        {
            if (!_array[i].Equals(other._array[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;
            for (var i = 0; i < Length; i++)
            {
                hash = (hash * 31) + _array[i].GetHashCode();
            }

            return hash;
        }
    }

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)(_array.IsDefault ? ImmutableArray<T>.Empty : _array)).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed record DiagnosticLocation(string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan)
{
    public static DiagnosticLocation? From(Location? location)
    {
        if (location is null || !location.IsInSource)
        {
            return null;
        }

        var lineSpan = location.GetLineSpan();
        return new DiagnosticLocation(lineSpan.Path ?? string.Empty, location.SourceSpan, lineSpan.Span);
    }

    public Location ToLocation() =>
        string.IsNullOrEmpty(FilePath)
            ? Location.None
            : Location.Create(FilePath, TextSpan, LineSpan);
}

internal sealed record DiagnosticModel(string Id, DiagnosticLocation? Location, EquatableArray<string> Args)
{
    public Diagnostic ToDiagnostic()
    {
        var descriptor = Id switch
        {
            "TTG001" => Diagnostics.InvalidContractInterface,
            "TTG002" => Diagnostics.InvalidContractReturnType,
            "TTG003" => Diagnostics.InvalidEventsReturnType,
            "TTG004" => Diagnostics.UnsupportedType,
            "TTG005" => Diagnostics.InvalidModulePath,
            "TTG101" => Diagnostics.LongPrecisionWarning,
            _ => Diagnostics.InvalidContractInterface,
        };

        var loc = Location?.ToLocation() ?? Microsoft.CodeAnalysis.Location.None;
        var args = new object[Args.Length];
        for (var i = 0; i < Args.Length; i++)
        {
            args[i] = Args[i];
        }

        return Diagnostic.Create(descriptor, loc, args);
    }
}

internal sealed record ParameterModel(
    string CSharpName,
    string CSharpType,
    string DefaultValueSuffix,
    bool IsCancellationToken,
    string JsName,
    string TsType,
    string? Doc);

internal sealed record MethodModel(
    string CSharpName,
    string JsName,
    string CSharpReturnType,
    bool IsTask,
    bool ReturnsValue,
    string? UnwrappedCSharpReturnType,
    bool UnwrappedReturnIsNullableReference,
    string TsReturnType,
    string? ReturnDoc,
    EquatableArray<ParameterModel> Parameters);

internal sealed record DtoMemberModel(
    string Name,
    string TsType,
    bool Optional,
    string? Doc);

internal sealed record TypeDeclarationModel(
    string Kind, // "interface" or "enum"
    string Name,
    bool IsStringEnum,
    EquatableArray<string> EnumValues,
    EquatableArray<DtoMemberModel> Members);

internal sealed record ContractModel(
    string Kind, // "contract" or "events"
    string Accessibility, // "public" or "internal"
    string Namespace,
    string FullTypeName,
    string InterfaceName,
    string ExportName,
    string BaseStem,
    string? ModulePath,
    string? ExplicitEventsFullTypeName,
    EquatableArray<MethodModel> Methods,
    EquatableArray<TypeDeclarationModel> Types,
    EquatableArray<DiagnosticModel> Diagnostics,
    DiagnosticLocation? Location,
    bool HasErrors)
{
    public string HintName =>
        string.IsNullOrEmpty(Namespace)
            ? $"{InterfaceName}.g.cs"
            : $"{Namespace}.{InterfaceName}.g.cs";

    public string ClientTypeName =>
        BaseStem.EndsWith("Js", StringComparison.Ordinal)
            ? $"{BaseStem}Client"
            : $"{BaseStem}JsClient";

    public string InteropTypeName =>
        BaseStem.EndsWith("Js", StringComparison.Ordinal)
            ? $"{BaseStem}Interop"
            : $"{BaseStem}JsInterop";

    public string AdapterTypeName =>
        BaseStem.EndsWith("Events", StringComparison.Ordinal)
            ? $"{BaseStem}Adapter"
            : $"{BaseStem}EventsAdapter";
}
