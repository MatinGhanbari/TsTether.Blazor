using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

namespace TsTether.Blazor.DtsGen;

internal static class Program
{
    private const string SchemaAttributeNamespace = "TsTether.Blazor.Runtime";
    private const string SchemaAttributeName = "TsTetherContractSchemaAttribute";

    public static int Main(string[] args)
    {
        string? assemblyPath = null;
        string? projectDir = null;
        string? outDir = null;
        string? tsconfigPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--assembly" when i + 1 < args.Length:
                    assemblyPath = args[++i];
                    break;
                case "--project-dir" when i + 1 < args.Length:
                    projectDir = args[++i];
                    break;
                case "--out-dir" when i + 1 < args.Length:
                    outDir = args[++i];
                    break;
                case "--tsconfig" when i + 1 < args.Length:
                    tsconfigPath = args[++i];
                    break;
                default:
                    Console.Error.WriteLine($"Unknown or incomplete argument: {args[i]}");
                    return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(assemblyPath) ||
            string.IsNullOrWhiteSpace(projectDir) ||
            string.IsNullOrWhiteSpace(outDir) ||
            string.IsNullOrWhiteSpace(tsconfigPath))
        {
            Console.Error.WriteLine("Usage: TsTether.Blazor.DtsGen --assembly <dll> --project-dir <dir> --out-dir <dir> --tsconfig <file>");
            return 2;
        }

        if (!File.Exists(assemblyPath))
        {
            return 0;
        }

        var schemas = ReadSchemasFromAssembly(assemblyPath);
        var contracts = schemas
            .Where(s => s.Kind == "contract" && !string.IsNullOrWhiteSpace(s.ModulePath))
            .OrderBy(s => s.ModulePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var eventsByFullName = schemas
            .Where(s => s.Kind == "events")
            .ToDictionary(s => s.FullTypeName, StringComparer.Ordinal);

        if (contracts.Count == 0)
        {
            CleanupStaleFiles(outDir, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            if (File.Exists(tsconfigPath))
            {
                File.Delete(tsconfigPath);
            }

            return 0;
        }

        var writtenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fullOutDir = Path.GetFullPath(outDir);

        foreach (var contract in contracts)
        {
            var relTs = contract.ModulePath!.Replace('\\', '/');
            var relDts = relTs.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)
                ? relTs[..^3] + ".contract.d.ts"
                : relTs + ".contract.d.ts";
            var dtsFullPath = Path.GetFullPath(Path.Combine(fullOutDir, relDts.Replace('/', Path.DirectorySeparatorChar)));

            ContractSchemaDto? pairedEvents = null;
            if (!string.IsNullOrEmpty(contract.PairedEventsInterface))
            {
                eventsByFullName.TryGetValue(contract.PairedEventsInterface, out pairedEvents);
            }

            var dtsContent = EmitDeclarationFile(contract, pairedEvents);
            WriteIfChanged(dtsFullPath, dtsContent);
            writtenFiles.Add(dtsFullPath);
        }

        CleanupStaleFiles(fullOutDir, writtenFiles);

        var fullProjectDir = Path.GetFullPath(projectDir);
        var fullTsConfigPath = Path.GetFullPath(tsconfigPath);
        var tsconfigDir = Path.GetDirectoryName(fullTsConfigPath) ?? fullProjectDir;
        var relProjectDir = ToRelativePosix(tsconfigDir, fullProjectDir);
        var relTypesDir = ToRelativePosix(tsconfigDir, fullOutDir);

        var tsconfigContent = EmitTsConfig(relProjectDir, relTypesDir);
        WriteIfChanged(fullTsConfigPath, tsconfigContent);
        return 0;
    }

    internal static List<ContractSchemaDto> ReadSchemasFromAssembly(string assemblyPath)
    {
        var schemas = new List<ContractSchemaDto>();
        using var stream = new FileStream(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var peReader = new PEReader(stream);
        if (!peReader.HasMetadata)
        {
            return schemas;
        }

        var reader = peReader.GetMetadataReader();
        foreach (var attrHandle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attr = reader.GetCustomAttribute(attrHandle);
            if (!IsSchemaAttribute(reader, attr.Constructor))
            {
                continue;
            }

            var blob = reader.GetBlobReader(attr.Value);
            if (blob.Length < 2 || blob.ReadUInt16() != 0x0001)
            {
                continue;
            }

            var json = blob.ReadSerializedString();
            if (string.IsNullOrWhiteSpace(json))
            {
                continue;
            }

            var dto = JsonSerializer.Deserialize<ContractSchemaDto>(json);
            if (dto is not null)
            {
                schemas.Add(dto);
            }
        }

        return schemas;
    }

    internal static string EmitDeclarationFile(ContractSchemaDto contract, ContractSchemaDto? events)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("// <auto-generated by TsTether.Blazor.DtsGen />");
        sb.AppendLine();

        var emittedTypes = new HashSet<string>(StringComparer.Ordinal);
        var allTypes = new List<TypeSchemaDto>();
        foreach (var t in contract.Types)
        {
            if (emittedTypes.Add(t.Name)) allTypes.Add(t);
        }

        if (events is not null)
        {
            foreach (var t in events.Types)
            {
                if (emittedTypes.Add(t.Name)) allTypes.Add(t);
            }
        }

        foreach (var t in allTypes.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            if (t.Kind == "enum")
            {
                sb.Append("export type ").Append(t.Name).Append(" = ")
                  .Append(string.Join(" | ", t.EnumValues))
                  .AppendLine(";");
                sb.AppendLine();
            }
            else if (t.Kind == "interface")
            {
                sb.Append("export interface ").Append(t.Name).AppendLine(" {");
                foreach (var member in t.Members)
                {
                    if (!string.IsNullOrEmpty(member.Doc))
                    {
                        sb.Append("  /** ").Append(member.Doc).AppendLine(" */");
                    }

                    var opt = member.Optional ? "?" : string.Empty;
                    sb.Append("  ").Append(FormatPropertyName(member.Name)).Append(opt).Append(": ").Append(member.Type).AppendLine(";");
                }

                sb.AppendLine("}");
                sb.AppendLine();
            }
        }

        sb.Append("export interface ").Append(contract.ExportName).AppendLine(" {");
        foreach (var method in contract.Methods)
        {
            EmitMethodJsDoc(sb, method);
            sb.Append("  ").Append(method.Name).Append('(');
            for (var i = 0; i < method.Parameters.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var p = method.Parameters[i];
                sb.Append(p.Name).Append(": ").Append(p.Type);
            }

            sb.Append("): ").Append(method.ReturnType).AppendLine(";");
        }

        sb.AppendLine("  dispose(): void | Promise<void>;");
        sb.AppendLine("}");

        if (events is not null)
        {
            sb.AppendLine();
            sb.Append("export interface ").Append(events.ExportName).AppendLine(" {");
            foreach (var method in events.Methods)
            {
                EmitMethodJsDoc(sb, method);
                sb.Append("  invokeMethodAsync(method: \"").Append(method.Name).Append('"');
                foreach (var p in method.Parameters)
                {
                    sb.Append(", ").Append(p.Name).Append(": ").Append(p.Type);
                }

                sb.Append("): ").Append(method.ReturnType).AppendLine(";");
            }

            sb.AppendLine("}");
        }

        return sb.ToString();
    }

    private static void EmitMethodJsDoc(StringBuilder sb, MethodSchemaDto method)
    {
        var docs = new List<string>();
        foreach (var p in method.Parameters)
        {
            if (!string.IsNullOrEmpty(p.Doc))
            {
                docs.Add($"@param {p.Name} {p.Doc}");
            }
        }

        if (!string.IsNullOrEmpty(method.ReturnDoc))
        {
            docs.Add($"@returns {method.ReturnDoc}");
        }

        if (docs.Count == 0) return;

        sb.AppendLine("  /**");
        foreach (var line in docs)
        {
            sb.Append("   * ").AppendLine(line);
        }

        sb.AppendLine("   */");
    }

    private static string ToRelativePosix(string fromDir, string toDir)
    {
        var rel = Path.GetRelativePath(fromDir, toDir).Replace('\\', '/').TrimEnd('/');
        if (string.IsNullOrEmpty(rel)) return ".";
        if (!rel.StartsWith(".", StringComparison.Ordinal)) return "./" + rel;
        return rel;
    }

    private static string EmitTsConfig(string relProjectDir, string relTypesDir)
    {
        var includePattern = relProjectDir == "." ? "**/*.razor.ts" : $"{relProjectDir}/**/*.razor.ts";
        var binExclude = relProjectDir == "." ? "bin/**" : $"{relProjectDir}/bin/**";
        var objExclude = relProjectDir == "." ? "obj/**" : $"{relProjectDir}/obj/**";
        var nmExclude = relProjectDir == "." ? "node_modules/**" : $"{relProjectDir}/node_modules/**";

        var sb = new StringBuilder(512);
        sb.AppendLine("{");
        sb.AppendLine("  \"compilerOptions\": {");
        sb.AppendLine("    \"target\": \"ES2022\",");
        sb.AppendLine("    \"module\": \"ESNext\",");
        sb.AppendLine("    \"moduleResolution\": \"bundler\",");
        sb.AppendLine("    \"strict\": true,");
        sb.AppendLine("    \"noEmit\": true,");
        sb.AppendLine("    \"allowImportingTsExtensions\": true,");
        sb.AppendLine("    \"rootDirs\": [");
        sb.Append("      \"").Append(relProjectDir).AppendLine("\",");
        sb.Append("      \"").Append(relTypesDir).AppendLine("\"");
        sb.AppendLine("    ]");
        sb.AppendLine("  },");
        sb.AppendLine("  \"include\": [");
        sb.Append("    \"").Append(includePattern).AppendLine("\"");
        sb.AppendLine("  ],");
        sb.AppendLine("  \"exclude\": [");
        sb.Append("    \"").Append(binExclude).AppendLine("\",");
        sb.Append("    \"").Append(objExclude).AppendLine("\",");
        sb.Append("    \"").Append(nmExclude).AppendLine("\"");
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static bool IsSchemaAttribute(MetadataReader reader, EntityHandle constructor)
    {
        if (constructor.Kind == HandleKind.MemberReference)
        {
            var memberRef = reader.GetMemberReference((MemberReferenceHandle)constructor);
            if (memberRef.Parent.Kind == HandleKind.TypeReference)
            {
                var typeRef = reader.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
                return reader.StringComparer.Equals(typeRef.Namespace, SchemaAttributeNamespace) &&
                       reader.StringComparer.Equals(typeRef.Name, SchemaAttributeName);
            }

            if (memberRef.Parent.Kind == HandleKind.TypeDefinition)
            {
                var typeDef = reader.GetTypeDefinition((TypeDefinitionHandle)memberRef.Parent);
                return reader.StringComparer.Equals(typeDef.Namespace, SchemaAttributeNamespace) &&
                       reader.StringComparer.Equals(typeDef.Name, SchemaAttributeName);
            }
        }
        else if (constructor.Kind == HandleKind.MethodDefinition)
        {
            var methodDef = reader.GetMethodDefinition((MethodDefinitionHandle)constructor);
            var typeDef = reader.GetTypeDefinition(methodDef.GetDeclaringType());
            return reader.StringComparer.Equals(typeDef.Namespace, SchemaAttributeNamespace) &&
                   reader.StringComparer.Equals(typeDef.Name, SchemaAttributeName);
        }

        return false;
    }

    private static string FormatPropertyName(string name)
    {
        var isIdent = name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_' || name[0] == '$') &&
                      name.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '$');
        return isIdent ? name : JsonSerializer.Serialize(name);
    }

    private static void WriteIfChanged(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path, Encoding.UTF8);
            if (string.Equals(existing, content, StringComparison.Ordinal))
            {
                return;
            }
        }

        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void CleanupStaleFiles(string outDir, HashSet<string> expectedFiles)
    {
        if (!Directory.Exists(outDir)) return;
        foreach (var file in Directory.GetFiles(outDir, "*.d.ts", SearchOption.AllDirectories))
        {
            if (!expectedFiles.Contains(Path.GetFullPath(file)))
            {
                File.Delete(file);
            }
        }
    }
}
