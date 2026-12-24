// MSBuild contract test double for tsc.
// NOT a real TypeScript compiler — enforces --noEmit and simulates TS diagnostics
// when a source file contains the marker "// @fake-ts-error".

if (!args.Contains("--noEmit", StringComparer.Ordinal))
{
    Console.Error.WriteLine($"FakeTsc: expected --noEmit flag, got: {string.Join(" ", args)}");
    return 1;
}

var logFile = Environment.GetEnvironmentVariable("FAKE_TSC_LOG");
if (!string.IsNullOrEmpty(logFile))
{
    File.AppendAllText(logFile, $"{DateTimeOffset.UtcNow:O}|{string.Join(" ", args)}{Environment.NewLine}");
}

var filesToCheck = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    var arg = args[i];
    if (arg == "-p" && i + 1 < args.Length)
    {
        var tsconfigPath = args[++i];
        if (!File.Exists(tsconfigPath))
        {
            Console.Error.WriteLine($"error TS5058: The specified path does not exist: '{tsconfigPath}'.");
            return 1;
        }

        var dir = Path.GetDirectoryName(tsconfigPath) ?? Directory.GetCurrentDirectory();
        filesToCheck.AddRange(Directory.EnumerateFiles(dir, "*.razor.ts", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)));
    }
    else if (!arg.StartsWith("-", StringComparison.Ordinal) && File.Exists(arg))
    {
        filesToCheck.Add(arg);
    }
}

var hasError = false;
foreach (var file in filesToCheck.Distinct(StringComparer.OrdinalIgnoreCase))
{
    var lines = File.ReadAllLines(file);
    for (var i = 0; i < lines.Length; i++)
    {
        if (lines[i].Contains("@fake-ts-error", StringComparison.Ordinal))
        {
            Console.WriteLine($"{file}({i + 1},5): error TS2322: Simulated type mismatch from FakeTsc.");
            hasError = true;
        }
    }
}

return hasError ? 2 : 0;
