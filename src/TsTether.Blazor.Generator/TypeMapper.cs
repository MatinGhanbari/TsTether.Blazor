using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace TsTether.Blazor.Generator;

internal sealed class TypeMapper
{
    private readonly List<TypeDeclarationModel> _types = new();
    private readonly HashSet<string> _emittedTypeNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inProgressTypes = new(StringComparer.Ordinal);
    private readonly List<DiagnosticModel> _diagnostics;

    public TypeMapper(List<DiagnosticModel> diagnostics) => _diagnostics = diagnostics;

    public bool HasError { get; private set; }

    public EquatableArray<TypeDeclarationModel> GetCollectedTypes() => new(_types.ToImmutableArray());

    public (string TsType, string? Doc) MapType(
        ITypeSymbol type,
        string contextName,
        Location? location,
        bool forceStringEnum = false)
    {
        var isNullable = false;
        var current = type;

        if (current is INamedTypeSymbol nullableNamed &&
            nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            isNullable = true;
            current = nullableNamed.TypeArguments[0];
        }
        else if (current.IsReferenceType && current.NullableAnnotation == NullableAnnotation.Annotated)
        {
            isNullable = true;
        }

        var (coreType, doc) = MapNonNullableType(current, contextName, location, forceStringEnum);
        if (isNullable && !coreType.EndsWith(" | null", StringComparison.Ordinal))
        {
            return ($"{coreType} | null", doc);
        }

        return (coreType, doc);
    }

    private (string TsType, string? Doc) MapNonNullableType(
        ITypeSymbol type,
        string contextName,
        Location? location,
        bool forceStringEnum)
    {
        // Reject dynamic, type parameters, pointers, function pointers.
        if (type.TypeKind == TypeKind.Dynamic || type.TypeKind == TypeKind.TypeParameter ||
            type.TypeKind == TypeKind.Pointer || type.TypeKind == TypeKind.FunctionPointer)
        {
            ReportUnsupported(type, contextName, location, "Dynamic, generic type parameter, or pointer types cannot be mapped to TypeScript.");
            return ("never", null);
        }

        // Special primitives.
        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean:
                return ("boolean", null);
            case SpecialType.System_String:
                return ("string", null);
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
                return ("number", null);
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
                _diagnostics.Add(new DiagnosticModel(
                    "TTG101",
                    DiagnosticLocation.From(location),
                    new EquatableArray<string>(ImmutableArray.Create(type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), contextName))));
                return ("number", "64-bit integer; precision may be lost beyond -(2^53 - 1) .. (2^53 - 1).");
            case SpecialType.System_Object:
                ReportUnsupported(type, contextName, location, "'object' is not allowed because TsTether never emits 'any'.");
                return ("never", null);
            case SpecialType.System_IntPtr:
            case SpecialType.System_UIntPtr:
            case SpecialType.System_Char:
                ReportUnsupported(type, contextName, location, "Type has no direct safe Blazor JSON JSInterop mapping in v0.3.");
                return ("never", null);
        }

        // Arrays (including byte[] -> Uint8Array).
        if (type is IArrayTypeSymbol arrayType)
        {
            if (arrayType.Rank != 1)
            {
                ReportUnsupported(type, contextName, location, "Multi-dimensional arrays are not supported.");
                return ("never", null);
            }

            if (arrayType.ElementType.SpecialType == SpecialType.System_Byte)
            {
                return ("Uint8Array", null);
            }

            var (elemTs, elemDoc) = MapType(arrayType.ElementType, contextName, location);
            return (FormatArrayType(elemTs, isReadOnly: false), elemDoc);
        }

        if (type is not INamedTypeSymbol named)
        {
            ReportUnsupported(type, contextName, location, "Unsupported type shape.");
            return ("never", null);
        }

        // Open generic types are rejected.
        if (named.IsUnboundGenericType || named.TypeArguments.Any(a => a.TypeKind == TypeKind.TypeParameter))
        {
            ReportUnsupported(type, contextName, location, "Open generic types are not supported.");
            return ("never", null);
        }

        var fullName = GetFullMetadataName(named);

        // Well-known Blazor / BCL string-serialized types.
        switch (fullName)
        {
            case "Microsoft.AspNetCore.Components.ElementReference":
                return ("HTMLElement", null);
            case "System.DateTime":
                return ("string", "ISO-8601 date-time string (C# DateTime).");
            case "System.DateTimeOffset":
                return ("string", "ISO-8601 date-time with offset string (C# DateTimeOffset).");
            case "System.DateOnly":
                return ("string", "ISO-8601 date string YYYY-MM-DD (C# DateOnly).");
            case "System.TimeOnly":
                return ("string", "ISO-8601 time string HH:mm:ss (C# TimeOnly).");
            case "System.Guid":
                return ("string", "UUID string (C# Guid).");
        }

        // Delegates and Streams are rejected.
        if (named.TypeKind == TypeKind.Delegate || IsStreamType(named))
        {
            ReportUnsupported(type, contextName, location, "Delegates and Stream types are not supported in v0.3.");
            return ("never", null);
        }

        // Dictionaries.
        if (named.IsGenericType && named.TypeArguments.Length == 2 &&
            (fullName == "System.Collections.Generic.Dictionary`2" ||
             fullName == "System.Collections.Generic.IReadOnlyDictionary`2" ||
             fullName == "System.Collections.Generic.IDictionary`2"))
        {
            var keyType = named.TypeArguments[0];
            if (keyType.SpecialType != SpecialType.System_String)
            {
                ReportUnsupported(type, contextName, location, "Dictionary keys must be 'string' for JSON object mapping.");
                return ("never", null);
            }

            var (valTs, valDoc) = MapType(named.TypeArguments[1], contextName, location);
            return ($"Record<string, {valTs}>", valDoc);
        }

        // Collections.
        if (named.IsGenericType && named.TypeArguments.Length == 1)
        {
            var isMutableList =
                fullName == "System.Collections.Generic.List`1" ||
                fullName == "System.Collections.Generic.IList`1" ||
                fullName == "System.Collections.Generic.ICollection`1";
            var isReadOnlyList =
                fullName == "System.Collections.Generic.IReadOnlyList`1" ||
                fullName == "System.Collections.Generic.IReadOnlyCollection`1" ||
                fullName == "System.Collections.Generic.IEnumerable`1";

            if (isMutableList || isReadOnlyList)
            {
                var (elemTs, elemDoc) = MapType(named.TypeArguments[0], contextName, location);
                return (FormatArrayType(elemTs, isReadOnly: isReadOnlyList), elemDoc);
            }
        }

        // Enums.
        if (named.TypeKind == TypeKind.Enum)
        {
            var isStringEnum = forceStringEnum || HasStringEnumConverter(named.GetAttributes());
            if (forceStringEnum && !HasStringEnumConverter(named.GetAttributes()))
            {
                // Property-level [JsonConverter(typeof(JsonStringEnumConverter))]: emit inline string union
                // without altering the shared enum declaration.
                var inlineValues = GetEnumValues(named, isString: true);
                return (string.Join(" | ", inlineValues), null);
            }

            var enumName = named.Name;
            var key = GetTypeKey(named);
            if (_emittedTypeNames.Add(key))
            {
                var values = GetEnumValues(named, isStringEnum);
                _types.Add(new TypeDeclarationModel(
                    Kind: "enum",
                    Name: enumName,
                    IsStringEnum: isStringEnum,
                    EnumValues: new EquatableArray<string>(values),
                    Members: EquatableArray<DtoMemberModel>.Empty));
            }

            return (enumName, null);
        }

        // Reject remaining interfaces and System.* / Microsoft.AspNetCore.* built-ins.
        if (named.TypeKind == TypeKind.Interface ||
            fullName.StartsWith("System.", StringComparison.Ordinal) ||
            fullName.StartsWith("Microsoft.JSInterop.", StringComparison.Ordinal) ||
            named.IsGenericType)
        {
            ReportUnsupported(type, contextName, location, "Type is not a supported primitive, collection, string-keyed dictionary, enum, or DTO.");
            return ("never", null);
        }

        // DTO class / record / struct (cycle-safe recursive emission).
        if (named.TypeKind == TypeKind.Class || named.TypeKind == TypeKind.Struct)
        {
            var dtoName = named.Name;
            var key = GetTypeKey(named);
            if (!_emittedTypeNames.Contains(key) && _inProgressTypes.Add(key))
            {
                var members = CollectDtoMembers(named, contextName, location);
                _inProgressTypes.Remove(key);
                _emittedTypeNames.Add(key);
                _types.Add(new TypeDeclarationModel(
                    Kind: "interface",
                    Name: dtoName,
                    IsStringEnum: false,
                    EnumValues: EquatableArray<string>.Empty,
                    Members: new EquatableArray<DtoMemberModel>(members)));
            }

            return (dtoName, null);
        }

        ReportUnsupported(type, contextName, location, "Unsupported type kind.");
        return ("never", null);
    }

    private ImmutableArray<DtoMemberModel> CollectDtoMembers(INamedTypeSymbol dtoType, string contextName, Location? fallbackLocation)
    {
        var members = ImmutableArray.CreateBuilder<DtoMemberModel>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);

        // Include base class public instance properties first (excluding System.Object).
        var hierarchy = new Stack<INamedTypeSymbol>();
        var cursor = dtoType;
        while (cursor is not null && cursor.SpecialType != SpecialType.System_Object)
        {
            hierarchy.Push(cursor);
            cursor = cursor.BaseType;
        }

        while (hierarchy.Count > 0)
        {
            var current = hierarchy.Pop();
            foreach (var prop in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (prop.IsStatic || prop.IsIndexer || prop.DeclaredAccessibility != Accessibility.Public)
                {
                    continue;
                }

                // Skip compiler-generated EqualityContract on C# records.
                if (current.IsRecord && prop.Name == "EqualityContract")
                {
                    continue;
                }

                // Skip getter-less write-only properties.
                if (prop.GetMethod is null || prop.GetMethod.DeclaredAccessibility != Accessibility.Public)
                {
                    continue;
                }

                var attrs = prop.GetAttributes();
                if (IsJsonIgnored(attrs))
                {
                    continue;
                }

                var jsonName = GetJsonPropertyName(attrs) ?? ToCamelCase(prop.Name);
                if (!seenNames.Add(jsonName))
                {
                    continue;
                }

                var forceStringEnum = HasStringEnumConverter(attrs);
                var propLoc = prop.Locations.FirstOrDefault(l => l.IsInSource) ?? fallbackLocation;
                var (tsType, doc) = MapType(prop.Type, $"{dtoType.Name}.{prop.Name}", propLoc, forceStringEnum);
                var optional = prop.Type.IsReferenceType && prop.Type.NullableAnnotation == NullableAnnotation.Annotated;

                members.Add(new DtoMemberModel(jsonName, tsType, optional, doc));
            }
        }

        return members.ToImmutable();
    }

    private void ReportUnsupported(ITypeSymbol type, string contextName, Location? location, string reason)
    {
        HasError = true;
        _diagnostics.Add(new DiagnosticModel(
            "TTG004",
            DiagnosticLocation.From(location),
            new EquatableArray<string>(ImmutableArray.Create(
                type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                contextName,
                reason))));
    }

    private static string FormatArrayType(string elemTs, bool isReadOnly)
    {
        var needsParens = elemTs.Contains(" | ", StringComparison.Ordinal);
        var wrapped = needsParens ? $"({elemTs})" : elemTs;
        return isReadOnly ? $"readonly {wrapped}[]" : $"{wrapped}[]";
    }

    private static ImmutableArray<string> GetEnumValues(INamedTypeSymbol enumType, bool isString)
    {
        var values = ImmutableArray.CreateBuilder<string>();
        foreach (var field in enumType.GetMembers().OfType<IFieldSymbol>())
        {
            if (!field.HasConstantValue || field.ConstantValue is null)
            {
                continue;
            }

            if (isString)
            {
                var name = GetJsonPropertyName(field.GetAttributes()) ?? field.Name;
                values.Add(JsonSchemaWriter.ToCSharpStringLiteral(name));
            }
            else
            {
                values.Add(Convert.ToString(field.ConstantValue, CultureInfo.InvariantCulture) ?? "0");
            }
        }

        return values.Count == 0 ? ImmutableArray.Create("never") : values.ToImmutable();
    }

    public static bool HasStringEnumConverter(ImmutableArray<AttributeData> attrs)
    {
        foreach (var attr in attrs)
        {
            if (attr.AttributeClass is null) continue;
            var attrName = GetFullMetadataName(attr.AttributeClass);
            if (attrName != "System.Text.Json.Serialization.JsonConverterAttribute")
            {
                continue;
            }

            if (attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is INamedTypeSymbol converterType)
            {
                var convName = GetFullMetadataName(converterType);
                if (convName == "System.Text.Json.Serialization.JsonStringEnumConverter" ||
                    convName.StartsWith("System.Text.Json.Serialization.JsonStringEnumConverter`", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? GetJsonPropertyName(ImmutableArray<AttributeData> attrs)
    {
        foreach (var attr in attrs)
        {
            if (attr.AttributeClass is not null &&
                GetFullMetadataName(attr.AttributeClass) == "System.Text.Json.Serialization.JsonPropertyNameAttribute" &&
                attr.ConstructorArguments.Length > 0 &&
                attr.ConstructorArguments[0].Value is string customName)
            {
                return customName;
            }
        }

        return null;
    }

    private static bool IsJsonIgnored(ImmutableArray<AttributeData> attrs)
    {
        foreach (var attr in attrs)
        {
            if (attr.AttributeClass is null ||
                GetFullMetadataName(attr.AttributeClass) != "System.Text.Json.Serialization.JsonIgnoreAttribute")
            {
                continue;
            }

            // JsonIgnoreCondition: Never = 0, Always = 1 (default), WhenWritingDefault = 2, WhenWritingNull = 3.
            foreach (var namedArg in attr.NamedArguments)
            {
                if (namedArg.Key == "Condition" && namedArg.Value.Value is int cond && cond == 0)
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static bool IsStreamType(INamedTypeSymbol type)
    {
        var cursor = type;
        while (cursor is not null)
        {
            if (GetFullMetadataName(cursor) == "System.IO.Stream")
            {
                return true;
            }

            cursor = cursor.BaseType;
        }

        return false;
    }

    public static string GetFullMetadataName(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace;
        var nsName = ns is null || ns.IsGlobalNamespace ? string.Empty : ns.ToDisplayString();
        var name = type.MetadataName;
        return string.IsNullOrEmpty(nsName) ? name : $"{nsName}.{name}";
    }

    private static string GetTypeKey(INamedTypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    public static string ToCamelCase(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        if (name.Length == 1) return char.ToLowerInvariant(name[0]).ToString();
        if (char.IsLower(name[0])) return name;
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }
}
