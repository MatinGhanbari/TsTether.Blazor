using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TsTether.Blazor.Generator;

[Generator(LanguageNames.CSharp)]
public sealed class TsTetherGenerator : IIncrementalGenerator
{
    private const string JsContractAttributeName = "TsTether.Blazor.Runtime.JsContractAttribute";
    private const string JsEventsAttributeName = "TsTether.Blazor.Runtime.JsEventsAttribute";

    private static readonly SymbolDisplayFormat CSharpTypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var contracts = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                JsContractAttributeName,
                predicate: static (node, _) => node is InterfaceDeclarationSyntax,
                transform: static (ctx, ct) => TransformInterface(ctx, isContract: true, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!);

        var events = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                JsEventsAttributeName,
                predicate: static (node, _) => node is InterfaceDeclarationSyntax,
                transform: static (ctx, ct) => TransformInterface(ctx, isContract: false, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!);

        var combined = contracts.Collect().Combine(events.Collect());

        context.RegisterSourceOutput(combined, static (spc, pair) => EmitAll(spc, pair.Left, pair.Right));
    }

    private static ContractModel? TransformInterface(GeneratorAttributeSyntaxContext context, bool isContract, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (context.TargetSymbol is not INamedTypeSymbol iface || iface.TypeKind != TypeKind.Interface)
        {
            return null;
        }

        var diagnostics = new List<DiagnosticModel>();
        var ifaceLoc = iface.Locations.FirstOrDefault(l => l.IsInSource);
        var hasErrors = false;

        // Validate interface shape (TTG001): non-generic, top-level (not nested inside a generic or non-namespace type).
        if (iface.IsGenericType || iface.Arity > 0)
        {
            hasErrors = true;
            diagnostics.Add(new DiagnosticModel(
                "TTG001",
                DiagnosticLocation.From(ifaceLoc),
                new EquatableArray<string>(ImmutableArray.Create(iface.Name, "Generic contract interfaces are not supported."))));
        }

        if (iface.ContainingType is not null)
        {
            hasErrors = true;
            diagnostics.Add(new DiagnosticModel(
                "TTG001",
                DiagnosticLocation.From(ifaceLoc),
                new EquatableArray<string>(ImmutableArray.Create(iface.Name, "Contract interfaces must be declared at namespace scope, not nested inside another type."))));
        }

        var attr = context.Attributes.FirstOrDefault();
        string? modulePath = null;
        string? nameOverride = null;
        string? explicitEventsFullTypeName = null;

        if (attr is not null)
        {
            foreach (var namedArg in attr.NamedArguments)
            {
                if (namedArg.Key == "Name" && namedArg.Value.Value is string n && !string.IsNullOrWhiteSpace(n))
                {
                    nameOverride = n;
                }
                else if (isContract && namedArg.Key == "ModulePath" && namedArg.Value.Value is string mp)
                {
                    var mpError = ValidateModulePath(mp);
                    if (mpError is not null)
                    {
                        hasErrors = true;
                        diagnostics.Add(new DiagnosticModel(
                            "TTG005",
                            DiagnosticLocation.From(ifaceLoc),
                            new EquatableArray<string>(ImmutableArray.Create(mp, iface.Name, mpError))));
                    }
                    else
                    {
                        modulePath = mp.Replace('\\', '/');
                    }
                }
                else if (isContract && namedArg.Key == "EventsType" && namedArg.Value.Value is INamedTypeSymbol eventsType)
                {
                    var hasEventsAttr = eventsType.GetAttributes().Any(a =>
                        a.AttributeClass is not null &&
                        TypeMapper.GetFullMetadataName(a.AttributeClass) == JsEventsAttributeName);
                    if (!hasEventsAttr)
                    {
                        hasErrors = true;
                        diagnostics.Add(new DiagnosticModel(
                            "TTG001",
                            DiagnosticLocation.From(ifaceLoc),
                            new EquatableArray<string>(ImmutableArray.Create(iface.Name, $"EventsType '{eventsType.Name}' must be decorated with [JsEvents]."))));
                    }
                    else
                    {
                        explicitEventsFullTypeName = eventsType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    }
                }
            }
        }

        var mapper = new TypeMapper(diagnostics);
        var methods = ImmutableArray.CreateBuilder<MethodModel>();
        var seenJsNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in iface.GetMembers().OfType<IMethodSymbol>())
        {
            if (member.MethodKind != MethodKind.Ordinary)
            {
                continue;
            }

            var methodLoc = member.Locations.FirstOrDefault(l => l.IsInSource) ?? ifaceLoc;
            var jsName = TypeMapper.ToCamelCase(member.Name);

            if (member.IsGenericMethod)
            {
                hasErrors = true;
                diagnostics.Add(new DiagnosticModel(
                    "TTG001",
                    DiagnosticLocation.From(methodLoc),
                    new EquatableArray<string>(ImmutableArray.Create(iface.Name, $"Generic method '{member.Name}' is not supported."))));
                continue;
            }

            if (!seenJsNames.Add(jsName))
            {
                hasErrors = true;
                diagnostics.Add(new DiagnosticModel(
                    "TTG001",
                    DiagnosticLocation.From(methodLoc),
                    new EquatableArray<string>(ImmutableArray.Create(iface.Name, $"Duplicate or overloaded method name '{jsName}' (JavaScript objects cannot overload methods by signature)."))));
                continue;
            }

            var returnInfo = ParseReturnType(member.ReturnType);
            if (!returnInfo.IsValid)
            {
                hasErrors = true;
                diagnostics.Add(new DiagnosticModel(
                    isContract ? "TTG002" : "TTG003",
                    DiagnosticLocation.From(methodLoc),
                    new EquatableArray<string>(ImmutableArray.Create(
                        iface.Name,
                        member.Name,
                        member.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)))));
                continue;
            }

            string tsReturnType;
            string? returnDoc = null;
            string? unwrappedCSharpReturn = null;
            var unwrappedIsNullableRef = true;

            if (returnInfo.ValueType is not null)
            {
                var (mappedTs, mappedDoc) = mapper.MapType(returnInfo.ValueType, $"{iface.Name}.{member.Name} return", methodLoc);
                returnDoc = mappedDoc;
                tsReturnType = isContract ? $"{mappedTs} | Promise<{mappedTs}>" : $"Promise<{mappedTs}>";
                unwrappedCSharpReturn = returnInfo.ValueType.ToDisplayString(CSharpTypeFormat);
                unwrappedIsNullableRef =
                    !returnInfo.ValueType.IsReferenceType ||
                    returnInfo.ValueType.NullableAnnotation == NullableAnnotation.Annotated;
            }
            else
            {
                tsReturnType = isContract ? "void | Promise<void>" : "Promise<void>";
            }

            var paramModels = ImmutableArray.CreateBuilder<ParameterModel>();
            for (var i = 0; i < member.Parameters.Length; i++)
            {
                var p = member.Parameters[i];
                var pLoc = p.Locations.FirstOrDefault(l => l.IsInSource) ?? methodLoc;
                var isCt = IsCancellationToken(p.Type);
                var defaultSuffix = FormatDefaultValue(p);

                if (isCt)
                {
                    if (!isContract || i != member.Parameters.Length - 1)
                    {
                        hasErrors = true;
                        diagnostics.Add(new DiagnosticModel(
                            "TTG004",
                            DiagnosticLocation.From(pLoc),
                            new EquatableArray<string>(ImmutableArray.Create(
                                "CancellationToken",
                                $"{iface.Name}.{member.Name}({p.Name})",
                                "CancellationToken is only allowed as the trailing parameter of a [JsContract] method."))));
                        continue;
                    }

                    paramModels.Add(new ParameterModel(
                        p.Name,
                        p.Type.ToDisplayString(CSharpTypeFormat),
                        defaultSuffix,
                        IsCancellationToken: true,
                        JsName: p.Name,
                        TsType: string.Empty,
                        Doc: null));
                    continue;
                }

                if (p.RefKind != RefKind.None)
                {
                    hasErrors = true;
                    diagnostics.Add(new DiagnosticModel(
                        "TTG004",
                        DiagnosticLocation.From(pLoc),
                        new EquatableArray<string>(ImmutableArray.Create(
                            p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                            $"{iface.Name}.{member.Name}({p.Name})",
                            "ref, out, and in parameters are not supported."))));
                    continue;
                }

                var forceStringEnum = TypeMapper.HasStringEnumConverter(p.GetAttributes());
                var (pTs, pDoc) = mapper.MapType(p.Type, $"{iface.Name}.{member.Name}({p.Name})", pLoc, forceStringEnum);
                paramModels.Add(new ParameterModel(
                    p.Name,
                    p.Type.ToDisplayString(CSharpTypeFormat),
                    defaultSuffix,
                    IsCancellationToken: false,
                    JsName: TypeMapper.ToCamelCase(p.Name),
                    TsType: pTs,
                    Doc: pDoc));
            }

            methods.Add(new MethodModel(
                CSharpName: member.Name,
                JsName: jsName,
                CSharpReturnType: member.ReturnType.ToDisplayString(CSharpTypeFormat),
                IsTask: returnInfo.IsTask,
                ReturnsValue: returnInfo.ValueType is not null,
                UnwrappedCSharpReturnType: unwrappedCSharpReturn,
                UnwrappedReturnIsNullableReference: unwrappedIsNullableRef,
                TsReturnType: tsReturnType,
                ReturnDoc: returnDoc,
                Parameters: new EquatableArray<ParameterModel>(paramModels.ToImmutable())));
        }

        if (mapper.HasError)
        {
            hasErrors = true;
        }

        var ns = iface.ContainingNamespace is null || iface.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : iface.ContainingNamespace.ToDisplayString();
        var baseStem = StripLeadingI(iface.Name);
        var exportName = nameOverride ?? baseStem;
        var accessibility = iface.DeclaredAccessibility == Accessibility.Public ? "public" : "internal";

        return new ContractModel(
            Kind: isContract ? "contract" : "events",
            Accessibility: accessibility,
            Namespace: ns,
            FullTypeName: iface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            InterfaceName: iface.Name,
            ExportName: exportName,
            BaseStem: baseStem,
            ModulePath: modulePath,
            ExplicitEventsFullTypeName: explicitEventsFullTypeName,
            Methods: new EquatableArray<MethodModel>(methods.ToImmutable()),
            Types: mapper.GetCollectedTypes(),
            Diagnostics: new EquatableArray<DiagnosticModel>(diagnostics.ToImmutableArray()),
            Location: DiagnosticLocation.From(ifaceLoc),
            HasErrors: hasErrors);
    }

    private static void EmitAll(
        SourceProductionContext spc,
        ImmutableArray<ContractModel> contracts,
        ImmutableArray<ContractModel> events)
    {
        // Report per-interface diagnostics first.
        foreach (var c in contracts)
        {
            foreach (var d in c.Diagnostics) spc.ReportDiagnostic(d.ToDiagnostic());
        }

        foreach (var e in events)
        {
            foreach (var d in e.Diagnostics) spc.ReportDiagnostic(d.ToDiagnostic());
        }

        // Check conflicting ModulePath mappings across contracts (TTG005).
        var conflictingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pathGroups = contracts
            .Where(c => !string.IsNullOrEmpty(c.ModulePath))
            .GroupBy(c => c.ModulePath!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in pathGroups)
        {
            if (group.Count() > 1)
            {
                conflictingPaths.Add(group.Key);
                foreach (var c in group)
                {
                    spc.ReportDiagnostic(Diagnostic.Create(
                        Diagnostics.InvalidModulePath,
                        c.Location?.ToLocation() ?? Location.None,
                        c.ModulePath!,
                        c.InterfaceName,
                        "Multiple [JsContract] interfaces map to the same ModulePath."));
                }
            }
        }

        var eventsByFullName = events.ToDictionary(e => e.FullTypeName, StringComparer.Ordinal);
        var eventsByStem = events
            .GroupBy(e => (e.Namespace, Stem: StripTrailingEvents(e.BaseStem)))
            .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First() : null);

        foreach (var e in events)
        {
            if (e.HasErrors) continue;
            spc.AddSource(e.HintName, CodeEmitter.EmitEvents(e));
        }

        foreach (var c in contracts)
        {
            if (c.HasErrors) continue;
            if (!string.IsNullOrEmpty(c.ModulePath) && conflictingPaths.Contains(c.ModulePath!)) continue;

            ContractModel? paired = null;
            if (!string.IsNullOrEmpty(c.ExplicitEventsFullTypeName))
            {
                eventsByFullName.TryGetValue(c.ExplicitEventsFullTypeName!, out paired);
            }
            else
            {
                var stem = StripTrailingJs(c.BaseStem);
                eventsByStem.TryGetValue((c.Namespace, stem), out paired);
            }

            if (paired is not null && paired.HasErrors) continue;

            spc.AddSource(c.HintName, CodeEmitter.EmitContract(c, paired));
        }
    }

    private static (bool IsValid, bool IsTask, ITypeSymbol? ValueType) ParseReturnType(ITypeSymbol returnType)
    {
        if (returnType is not INamedTypeSymbol named)
        {
            return (false, false, null);
        }

        var full = TypeMapper.GetFullMetadataName(named);
        return full switch
        {
            "System.Threading.Tasks.ValueTask" => (true, false, null),
            "System.Threading.Tasks.ValueTask`1" when named.TypeArguments.Length == 1 => (true, false, named.TypeArguments[0]),
            "System.Threading.Tasks.Task" => (true, true, null),
            "System.Threading.Tasks.Task`1" when named.TypeArguments.Length == 1 => (true, true, named.TypeArguments[0]),
            _ => (false, false, null),
        };
    }

    private static bool IsCancellationToken(ITypeSymbol type) =>
        type is INamedTypeSymbol named &&
        TypeMapper.GetFullMetadataName(named) == "System.Threading.CancellationToken";

    private static string? ValidateModulePath(string modulePath)
    {
        if (string.IsNullOrWhiteSpace(modulePath))
        {
            return "ModulePath cannot be empty or whitespace.";
        }

        var normalized = modulePath.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal) ||
            (normalized.Length >= 2 && normalized[1] == ':'))
        {
            return "ModulePath must be relative to the project root.";
        }

        var segments = normalized.Split('/');
        if (segments.Any(s => s == ".."))
        {
            return "ModulePath cannot contain parent directory traversal ('..').";
        }

        if (!normalized.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
        {
            return "ModulePath must end with '.ts' (for example, 'Components/Chart.razor.ts').";
        }

        return null;
    }

    private static string FormatDefaultValue(IParameterSymbol p)
    {
        if (!p.HasExplicitDefaultValue) return string.Empty;
        if (p.ExplicitDefaultValue is null) return " = default";
        if (p.ExplicitDefaultValue is bool b) return b ? " = true" : " = false";
        if (p.ExplicitDefaultValue is string s) return " = " + JsonSchemaWriter.ToCSharpStringLiteral(s);
        if (p.ExplicitDefaultValue is char c) return $" = '{c}'";
        if (p.Type.TypeKind == TypeKind.Enum)
        {
            return $" = ({p.Type.ToDisplayString(CSharpTypeFormat)}){Convert.ToString(p.ExplicitDefaultValue, CultureInfo.InvariantCulture)}";
        }

        return " = " + Convert.ToString(p.ExplicitDefaultValue, CultureInfo.InvariantCulture);
    }

    private static string StripLeadingI(string name) =>
        name.Length >= 2 && name[0] == 'I' && char.IsUpper(name[1]) ? name.Substring(1) : name;

    private static string StripTrailingJs(string name) =>
        name.Length > 2 && name.EndsWith("Js", StringComparison.Ordinal) ? name.Substring(0, name.Length - 2) : name;

    private static string StripTrailingEvents(string name) =>
        name.Length > 6 && name.EndsWith("Events", StringComparison.Ordinal) ? name.Substring(0, name.Length - 6) : name;
}
