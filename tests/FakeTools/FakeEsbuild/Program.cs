// MSBuild contract test double for esbuild.
// NOT a real bundler — only validates CLI flags and writes deterministic stub outputs.

var inputFile = string.Empty;
var outfile = string.Empty;
var hasBundle = false;
var hasFormatEsm = false;
var hasSourceMap = false;
var hasMinify = false;

foreach (var arg in args)
{
    if (arg == "--bundle")
    {
        hasBundle = true;
    }
    else if (arg == "--format=esm")
    {
        hasFormatEsm = true;
    }
    else if (arg == "--sourcemap")
    {
        hasSourceMap = true;
    }
    else if (arg == "--minify")
    {
        hasMinify = true;
    }
    else if (arg.StartsWith("--outfile=", StringComparison.Ordinal))
    {
        outfile = arg["--outfile=".Length..];
    }
    else if (!arg.StartsWith("-", StringComparison.Ordinal) && string.IsNullOrEmpty(inputFile))
    {
        inputFile = arg;
    }
}

if (string.IsNullOrEmpty(inputFile) || string.IsNullOrEmpty(outfile) || !hasBundle || !hasFormatEsm)
{
    Console.Error.WriteLine($"FakeEsbuild: invalid arguments: {string.Join(" ", args)}");
    return 1;
}

if (!File.Exists(inputFile))
{
    Console.Error.WriteLine($"FakeEsbuild: input file not found: {inputFile}");
    return 1;
}

var outDir = Path.GetDirectoryName(outfile);
if (!string.IsNullOrEmpty(outDir))
{
    Directory.CreateDirectory(outDir);
}

var sourceText = File.ReadAllText(inputFile);
var jsContent = hasMinify
    ? $"/*fake-esbuild:minified*/export const source={System.Text.Json.JsonSerializer.Serialize(Path.GetFileName(inputFile))};export const bytes={sourceText.Length};"
    : $"// fake-esbuild output from {Path.GetFileName(inputFile)}\nexport const source = {System.Text.Json.JsonSerializer.Serialize(Path.GetFileName(inputFile))};\nexport const bytes = {sourceText.Length};\n";

if (hasSourceMap)
{
    jsContent += $"\n//# sourceMappingURL={Path.GetFileName(outfile)}.map\n";
}

File.WriteAllText(outfile, jsContent);

if (hasSourceMap)
{
    var mapPath = outfile + ".map";
    var mapContent = $$"""
    {"version":3,"file":"{{Path.GetFileName(outfile)}}","sources":["{{Path.GetFileName(inputFile)}}"],"names":[],"mappings":""}
    """;
    File.WriteAllText(mapPath, mapContent);
}

// Optional call counter log for incremental build verification.
var logFile = Environment.GetEnvironmentVariable("FAKE_ESBUILD_LOG");
if (!string.IsNullOrEmpty(logFile))
{
    File.AppendAllText(logFile, $"{DateTimeOffset.UtcNow:O}|{inputFile}|{outfile}|sourcemap={hasSourceMap}|minify={hasMinify}{Environment.NewLine}");
}

return 0;
