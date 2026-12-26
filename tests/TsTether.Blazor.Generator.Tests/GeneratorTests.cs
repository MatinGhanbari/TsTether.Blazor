using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.JSInterop;
using TsTether.Blazor.Runtime;
using Xunit;

namespace TsTether.Blazor.Generator.Tests;

public sealed class GeneratorTests
{
    private const string ChartContractSource = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Text.Json.Serialization;
        using System.Threading;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Components;
        using TsTether.Blazor.Runtime;

        namespace Sample.Components;

        public enum ChartMode
        {
            Line = 0,
            Bar = 2,
            Scatter = 5
        }

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public enum ChartTheme
        {
            Light,
            Dark
        }

        public record ChartPoint(double X, double Y, string? Label);

        public sealed class ChartOptions
        {
            [JsonPropertyName("max_points")]
            public int MaxPoints { get; set; }

            public ChartMode Mode { get; set; }

            public ChartTheme Theme { get; set; }

            public DateTime UpdatedAt { get; set; }

            [JsonIgnore]
            public string InternalSecret { get; set; } = string.Empty;
        }

        [JsContract(ModulePath = "Components/Chart.razor.ts")]
        public interface IChartJs
        {
            ValueTask Render(double[] data, ChartOptions options);
            ValueTask<int> HitTest(double x, double y, CancellationToken ct = default);
            Task<ChartPoint?> GetPoint(int index);
            Task UploadRaw(byte[] payload);
        }

        [JsEvents]
        public interface IChartEvents
        {
            Task OnSelected(int index);
            ValueTask<bool> OnConfirm(string message);
        }
        """;

    [Fact]
    public void ChartContract_MatchesSnapshots_AndEmitsValidDts()
    {
        var result = RunGenerator(ChartContractSource);
        Assert.Empty(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(result.OutputCompilationDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));

        var contractTree = Assert.Single(result.GeneratedTrees, t => t.FilePath.EndsWith("Sample.Components.IChartJs.g.cs", StringComparison.Ordinal));
        var eventsTree = Assert.Single(result.GeneratedTrees, t => t.FilePath.EndsWith("Sample.Components.IChartEvents.g.cs", StringComparison.Ordinal));

        var actualContract = Normalize(contractTree.ToString());
        var actualEvents = Normalize(eventsTree.ToString());

        AssertMatchesSnapshot("ChartJsContract.verified.cs", actualContract);
        AssertMatchesSnapshot("ChartEvents.verified.cs", actualEvents);

        // Compile generated assembly to a real temp DLL and run the real TsTether.Blazor.DtsGen CLI on it!
        var tempDir = Path.Combine(Path.GetTempPath(), "tstether-dtsgen-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var dllPath = Path.Combine(tempDir, "TestContracts.dll");
            var emitResult = result.OutputCompilation.Emit(dllPath);
            Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

            var typesDir = Path.Combine(tempDir, "obj", "tstether", "types");
            var tsconfigPath = Path.Combine(tempDir, "obj", "tstether", "tsconfig.tstether.json");
            var dtsGenDll = FindDtsGenDll();

            var exitCode = RunProcess("dotnet", $"\"{dtsGenDll}\" --assembly \"{dllPath}\" --project-dir \"{tempDir}\" --out-dir \"{typesDir}\" --tsconfig \"{tsconfigPath}\"", out var stdout, out var stderr);
            Assert.True(exitCode == 0, $"DtsGen failed ({exitCode}): {stdout} {stderr}");

            var dtsPath = Path.Combine(typesDir, "Components", "Chart.razor.contract.d.ts");
            Assert.True(File.Exists(dtsPath), $"Expected .d.ts at {dtsPath}");
            Assert.True(File.Exists(tsconfigPath), $"Expected tsconfig at {tsconfigPath}");

            var actualDts = Normalize(File.ReadAllText(dtsPath));
            AssertMatchesSnapshot("Chart.razor.verified.d.ts", actualDts);

            var tsconfig = File.ReadAllText(tsconfigPath);
            Assert.Contains("\"rootDirs\"", tsconfig);
            Assert.Contains("\"./types\"", tsconfig);
            Assert.Contains("\"../..\"", tsconfig);
            Assert.Contains("\"allowImportingTsExtensions\": true", tsconfig);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void AllSupportedTypes_MapAccurately()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using TsTether.Blazor.Runtime;

            namespace Sample.Types;

            public enum NumEnum { Zero = 0, Neg = -1, Ten = 10 }

            [JsonConverter(typeof(JsonStringEnumConverter))]
            public enum StrEnum { Alpha, Beta }

            public sealed class RecursiveNode
            {
                public string Name { get; set; } = string.Empty;
                public RecursiveNode? Next { get; set; }
            }

            public sealed class DtoBag
            {
                public bool Flag { get; set; }
                public byte B { get; set; }
                public sbyte Sb { get; set; }
                public short S { get; set; }
                public ushort Us { get; set; }
                public int I { get; set; }
                public uint Ui { get; set; }
                public float F { get; set; }
                public double D { get; set; }
                public decimal Dec { get; set; }
                public int? NullableInt { get; set; }
                public string? NullableString { get; set; }
                public NumEnum NumericEnum { get; set; }
                public StrEnum StringEnum { get; set; }
                [JsonConverter(typeof(JsonStringEnumConverter))]
                public NumEnum OverriddenEnum { get; set; }
                public DateTime Dt { get; set; }
                public DateTimeOffset Dto { get; set; }
                public DateOnly DateOnly { get; set; }
                public TimeOnly TimeOnly { get; set; }
                public Guid Id { get; set; }
                public byte[] Bytes { get; set; } = [];
                public List<int> IntList { get; set; } = [];
                public IReadOnlyList<string> ReadOnlyStrings { get; set; } = [];
                public IEnumerable<double> EnumerableDoubles { get; set; } = [];
                public Dictionary<string, int> Dict { get; set; } = [];
                public IReadOnlyDictionary<string, string?> RoDict { get; set; } = new Dictionary<string, string?>();
                public ElementReference Host { get; set; }
                public RecursiveNode? Root { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
                public int KeptProp { get; set; }
                [JsonIgnore]
                public int IgnoredProp { get; set; }
            }

            [JsContract(ModulePath = "Components/Bag.razor.ts")]
            public interface IBagJs
            {
                ValueTask<DtoBag> RoundTrip(DtoBag input);
                ValueTask SendStrings(string[] values);
            }
            """;

        var result = RunGenerator(source);
        Assert.Empty(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(result.OutputCompilationDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var contractCode = result.GeneratedTrees.Single(t => t.FilePath.EndsWith("IBagJs.g.cs", StringComparison.Ordinal)).ToString();
        // Verify string[] is cast to (object?) so params object?[]? never unpacks it!
        Assert.Contains("(object?)values", contractCode);

        var dts = EmitDtsFromCompilation(result.OutputCompilation, "Components/Bag.razor.contract.d.ts");
        Assert.Contains("export type NumEnum = 0 | -1 | 10;", dts);
        Assert.Contains("export type StrEnum = \"Alpha\" | \"Beta\";", dts);
        Assert.Contains("overriddenEnum: \"Zero\" | \"Neg\" | \"Ten\";", dts);
        Assert.Contains("flag: boolean;", dts);
        Assert.Contains("nullableInt: number | null;", dts);
        Assert.Contains("nullableString?: string | null;", dts);
        Assert.Contains("dt: string;", dts);
        Assert.Contains("dto: string;", dts);
        Assert.Contains("dateOnly: string;", dts);
        Assert.Contains("timeOnly: string;", dts);
        Assert.Contains("id: string;", dts);
        Assert.Contains("bytes: Uint8Array;", dts);
        Assert.Contains("intList: number[];", dts);
        Assert.Contains("readOnlyStrings: readonly string[];", dts);
        Assert.Contains("enumerableDoubles: readonly number[];", dts);
        Assert.Contains("dict: Record<string, number>;", dts);
        Assert.Contains("roDict: Record<string, string | null>;", dts);
        Assert.Contains("host: HTMLElement;", dts);
        Assert.Contains("next?: RecursiveNode | null;", dts);
        Assert.Contains("keptProp: number;", dts);
        Assert.DoesNotContain("ignoredProp", dts);
        Assert.DoesNotMatch(@"\bany\b", dts);
    }

    [Fact]
    public void TypedErrorEnvelopeAndNestedRecordDtos_EmitCleanContracts()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using TsTether.Blazor.Runtime;

            namespace Sample.Errors;

            public enum LoadStatus { Ok = 0, Failed = 1 }

            public sealed record JsError(string Code, string Message, DateTimeOffset Timestamp);

            public sealed record SeriesItem(string Id, double? Value, string? Note);

            public sealed record LoadSeriesResult(
                LoadStatus Status,
                SeriesItem[]? Items,
                Dictionary<string, SeriesItem>? ById,
                string?[] Labels,
                JsError? Error);

            [JsContract(ModulePath = "Components/Series.razor.ts")]
            public interface ISeriesJs
            {
                ValueTask<LoadSeriesResult> LoadSeries(string seriesId);
            }
            """;

        var result = RunGenerator(source);
        Assert.Empty(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(result.OutputCompilationDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

        var dts = EmitDtsFromCompilation(result.OutputCompilation, "Components/Series.razor.contract.d.ts");
        Assert.Contains("export type LoadStatus = 0 | 1;", dts);
        Assert.Contains("export interface JsError", dts);
        Assert.Contains("export interface SeriesItem", dts);
        Assert.Contains("export interface LoadSeriesResult", dts);
        Assert.Contains("items?: SeriesItem[] | null;", dts);
        Assert.Contains("byId?: Record<string, SeriesItem> | null;", dts);
        Assert.Contains("labels: (string | null)[];", dts);
        Assert.Contains("error?: JsError | null;", dts);
        Assert.DoesNotMatch(@"\bany\b", dts);
    }

    [Fact]
    public void LongAndUlong_EmitTTG101Warning()
    {
        const string source = """
            #nullable enable
            using System.Threading.Tasks;
            using TsTether.Blazor.Runtime;

            namespace Sample.Longs;

            [JsContract(ModulePath = "Components/Longs.razor.ts")]
            public interface ILongsJs
            {
                ValueTask Send(long a, ulong b);
            }
            """;

        var result = RunGenerator(source);
        var warnings = result.GeneratorDiagnostics.Where(d => d.Id == "TTG101").ToList();
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(DiagnosticSeverity.Warning, w.Severity));
        Assert.Empty(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void InvalidContractInterface_EmitsTTG001()
    {
        const string source = """
            #nullable enable
            using System.Threading.Tasks;
            using TsTether.Blazor.Runtime;

            namespace Sample.Bad;

            [JsContract]
            public interface IGenericJs<T>
            {
                ValueTask Ping();
            }

            [JsContract]
            public interface IOverloadedJs
            {
                ValueTask Ping(int a);
                ValueTask Ping(string b);
            }

            public interface INotEvents { }

            [JsContract(EventsType = typeof(INotEvents))]
            public interface IBadEventsLinkJs
            {
                ValueTask Ping();
            }
            """;

        var result = RunGenerator(source);
        var ttg001 = result.GeneratorDiagnostics.Where(d => d.Id == "TTG001").ToList();
        Assert.True(ttg001.Count >= 3, $"Expected >=3 TTG001 diagnostics, got {ttg001.Count}");
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public void InvalidReturnTypes_EmitTTG002AndTTG003()
    {
        const string source = """
            #nullable enable
            using TsTether.Blazor.Runtime;

            namespace Sample.BadReturns;

            [JsContract]
            public interface IBadContractJs
            {
                void SyncVoid();
                int SyncInt();
            }

            [JsEvents]
            public interface IBadEvents
            {
                void SyncEvent();
            }
            """;

        var result = RunGenerator(source);
        Assert.Equal(2, result.GeneratorDiagnostics.Count(d => d.Id == "TTG002"));
        Assert.Single(result.GeneratorDiagnostics, d => d.Id == "TTG003");
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public void UnsupportedTypes_EmitTTG004_AndNeverEmitAny()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;
            using TsTether.Blazor.Runtime;

            namespace Sample.Unsupported;

            [JsContract]
            public interface IUnsupportedJs
            {
                ValueTask SendObject(object x);
                ValueTask SendDynamic(dynamic d);
                ValueTask SendStream(Stream s);
                ValueTask SendBadDict(Dictionary<int, string> dict);
                ValueTask SendDelegate(Action cb);
                ValueTask BadCtPos(CancellationToken ct, int x);
            }
            """;

        var result = RunGenerator(source);
        var ttg004 = result.GeneratorDiagnostics.Where(d => d.Id == "TTG004").ToList();
        Assert.Equal(6, ttg004.Count);
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public void InvalidAndConflictingModulePath_EmitTTG005()
    {
        const string source = """
            #nullable enable
            using System.Threading.Tasks;
            using TsTether.Blazor.Runtime;

            namespace Sample.Paths;

            [JsContract(ModulePath = "   ")]
            public interface IBlankJs { ValueTask Ping(); }

            [JsContract(ModulePath = "../escape.razor.ts")]
            public interface IEscapeJs { ValueTask Ping(); }

            [JsContract(ModulePath = "C:/abs/file.razor.ts")]
            public interface IAbsJs { ValueTask Ping(); }

            [JsContract(ModulePath = "Components/Dup.razor.ts")]
            public interface IDup1Js { ValueTask Ping(); }

            [JsContract(ModulePath = "Components/Dup.razor.ts")]
            public interface IDup2Js { ValueTask Ping(); }
            """;

        var result = RunGenerator(source);
        Assert.Equal(5, result.GeneratorDiagnostics.Count(d => d.Id == "TTG005"));
    }

    [Fact]
    public void StandaloneContractWithoutEvents_GeneratesNoEventsStartAsync()
    {
        const string source = """
            #nullable enable
            using System.Threading.Tasks;
            using TsTether.Blazor.Runtime;

            namespace Sample.Solo;

            [JsContract(ModulePath = "Components/Solo.razor.ts")]
            public interface ISoloJs
            {
                ValueTask Ping();
            }
            """;

        var result = RunGenerator(source);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.OutputCompilationDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var code = Assert.Single(result.GeneratedTrees).ToString();
        Assert.Contains("private sealed class EmptyOwner", code);
        Assert.Contains("public static async global::System.Threading.Tasks.Task<SoloJsClient> StartAsync(", code);
    }

    [Fact]
    public void IncrementalGenerator_CachesWhenUnrelatedSyntaxChanges()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree1 = CSharpSyntaxTree.ParseText(ChartContractSource, parseOptions, "Contracts.cs");
        var unrelated1 = CSharpSyntaxTree.ParseText("namespace Other; public class Foo { public int X => 1; }", parseOptions, "Other.cs");
        var compilation1 = CreateCompilation([tree1, unrelated1]);

        var generator = new TsTetherGenerator().AsSourceGenerator();
        var options = new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([generator], parseOptions: parseOptions, driverOptions: options);

        driver = driver.RunGenerators(compilation1);
        var run1 = driver.GetRunResult().Results.Single();
        Assert.Empty(run1.Diagnostics);

        var unrelated2 = CSharpSyntaxTree.ParseText("namespace Other; public class Foo { public int X => 42; public string Y => \"hi\"; }", parseOptions, "Other.cs");
        var compilation2 = compilation1.ReplaceSyntaxTree(unrelated1, unrelated2);

        driver = driver.RunGenerators(compilation2);
        var run2 = driver.GetRunResult().Results.Single();
        var tracked = run2.TrackedOutputSteps;
        Assert.NotEmpty(tracked);
        var allCachedOrUnchanged = tracked.SelectMany(kv => kv.Value).SelectMany(s => s.Outputs)
            .All(o => o.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged);
        Assert.True(allCachedOrUnchanged, "Expected incremental output steps to be cached/unchanged on unrelated edit.");
    }

    private static GeneratorTestResult RunGenerator(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, "Test.cs");
        var compilation = CreateCompilation([tree]);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new TsTetherGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);
        var runResult = driver.GetRunResult();
        return new GeneratorTestResult(
            generatorDiagnostics,
            outputCompilation.GetDiagnostics(),
            runResult.GeneratedTrees,
            outputCompilation);
    }

    private static CSharpCompilation CreateCompilation(IEnumerable<SyntaxTree> trees)
    {
        var refPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trusted = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var path in trusted)
        {
            refPaths.Add(path);
        }

        refPaths.Add(typeof(JsInstance).Assembly.Location);
        refPaths.Add(typeof(ElementReference).Assembly.Location);
        refPaths.Add(typeof(IJSRuntime).Assembly.Location);
        refPaths.Add(typeof(JsonSerializer).Assembly.Location);

        var references = refPaths.Select(p => MetadataReference.CreateFromFile(p)).ToArray();
        return CSharpCompilation.Create(
            assemblyName: "TestContracts",
            syntaxTrees: trees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static string EmitDtsFromCompilation(Compilation compilation, string relativeDtsPath)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "tstether-dtsgen-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var dllPath = Path.Combine(tempDir, "TestContracts.dll");
            var emitResult = compilation.Emit(dllPath);
            Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

            var typesDir = Path.Combine(tempDir, "obj", "tstether", "types");
            var tsconfigPath = Path.Combine(tempDir, "obj", "tstether", "tsconfig.tstether.json");
            var dtsGenDll = FindDtsGenDll();
            var exitCode = RunProcess("dotnet", $"\"{dtsGenDll}\" --assembly \"{dllPath}\" --project-dir \"{tempDir}\" --out-dir \"{typesDir}\" --tsconfig \"{tsconfigPath}\"", out var stdout, out var stderr);
            Assert.True(exitCode == 0, $"DtsGen failed ({exitCode}): {stdout} {stderr}");
            return Normalize(File.ReadAllText(Path.Combine(typesDir, relativeDtsPath.Replace('/', Path.DirectorySeparatorChar))));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static string FindDtsGenDll()
    {
        var baseDir = AppContext.BaseDirectory;
        var repoRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", ".."));
#if NET11_0
        var tfm = "net11.0";
#else
        var tfm = "net10.0";
#endif
        var release = Path.Combine(repoRoot, "src", "TsTether.Blazor.DtsGen", "bin", "Release", tfm, "TsTether.Blazor.DtsGen.dll");
        if (File.Exists(release)) return release;
        var debug = Path.Combine(repoRoot, "src", "TsTether.Blazor.DtsGen", "bin", "Debug", tfm, "TsTether.Blazor.DtsGen.dll");
        if (File.Exists(debug)) return debug;
        throw new FileNotFoundException($"TsTether.Blazor.DtsGen.dll not found for {tfm}. Checked: {release}");
    }

    private static int RunProcess(string fileName, string arguments, out string stdout, out string stderr)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi)!;
        stdout = proc.StandardOutput.ReadToEnd();
        stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return proc.ExitCode;
    }

    private static void AssertMatchesSnapshot(string snapshotName, string actual)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Snapshots", snapshotName);
        Assert.True(File.Exists(path), $"Snapshot file missing: {path}\nActual output:\n{actual}");
        var expected = Normalize(File.ReadAllText(path));
        Assert.Equal(expected, actual);
    }

    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n").TrimEnd('\n') + "\n";

    private sealed record GeneratorTestResult(
        ImmutableArray<Diagnostic> GeneratorDiagnostics,
        ImmutableArray<Diagnostic> OutputCompilationDiagnostics,
        ImmutableArray<SyntaxTree> GeneratedTrees,
        Compilation OutputCompilation);
}
