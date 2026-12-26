using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Playwright;

namespace TsTether.Blazor.PlaywrightTests;

/// <summary>
/// Starts the real TsTether.Sample.Server app on a free loopback port in Production mode
/// and shares a single headless Chromium instance across E2E tests.
/// </summary>
public sealed class SampleServerFixture : IAsyncLifetime
{
    private Process? _serverProcess;
    private IPlaywright? _playwright;
    private string? _publishDir;
    private readonly ConcurrentQueue<string> _serverLogs = new();

    public Uri BaseUri { get; private set; } = new("http://127.0.0.1:0");
    public IBrowser Browser { get; private set; } = null!;
    public string BrowserSource { get; private set; } = "unknown";
    public string EnvironmentName { get; } = "Production";

    public async Task InitializeAsync()
    {
        var repoRoot = FindRepoRoot();
        var serverDir = Path.Combine(repoRoot, "samples", "TsTether.Sample", "TsTether.Sample.Server");
        var serverProj = Path.Combine(serverDir, "TsTether.Sample.Server.csproj");

        // Publish into a temp folder so Production mode serves real published wwwroot static web assets
        // (minified *.razor.js, compressed assets, and Blazor WASM bundle).
        _publishDir = Path.Combine(Path.GetTempPath(), "tstether-e2e-pub-" + Guid.NewGuid().ToString("N"));
        await RunDotNetPublishAsync(serverProj, _publishDir, repoRoot);

        var serverDll = Path.Combine(_publishDir, "TsTether.Sample.Server.dll");
        var port = GetFreeLoopbackPort();
        BaseUri = new Uri($"http://127.0.0.1:{port}");

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"\"{serverDll}\" --urls {BaseUri.GetLeftPart(UriPartial.Authority)}",
            WorkingDirectory = _publishDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = EnvironmentName;
        startInfo.Environment["DOTNET_ENVIRONMENT"] = EnvironmentName;

        _serverProcess = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start TsTether.Sample.Server process.");

        _serverProcess.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null) _serverLogs.Enqueue($"[OUT] {e.Data}");
        };
        _serverProcess.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) _serverLogs.Enqueue($"[ERR] {e.Data}");
        };
        _serverProcess.BeginOutputReadLine();
        _serverProcess.BeginErrorReadLine();

        await WaitForServerReadyAsync(BaseUri, TimeSpan.FromSeconds(30));

        _playwright = await Playwright.CreateAsync();
        (Browser, BrowserSource) = await LaunchChromiumAsync(_playwright);
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null)
        {
            await Browser.CloseAsync();
        }

        _playwright?.Dispose();

        if (_serverProcess is not null)
        {
            try
            {
                if (!_serverProcess.HasExited)
                {
                    _serverProcess.Kill(entireProcessTree: true);
                    await _serverProcess.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
                }
            }
            catch
            {
                // Best-effort cleanup; ignore already-exited race.
            }
            finally
            {
                _serverProcess.Dispose();
                _serverProcess = null;
            }
        }

        if (_publishDir is not null && Directory.Exists(_publishDir))
        {
            try
            {
                Directory.Delete(_publishDir, recursive: true);
            }
            catch
            {
                // Best-effort temp folder cleanup.
            }
            _publishDir = null;
        }
    }

    public string GetRecentLogs() => string.Join(Environment.NewLine, _serverLogs.TakeLast(40));

    private static async Task<(IBrowser Browser, string Source)> LaunchChromiumAsync(IPlaywright playwright)
    {
        try
        {
            var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
            });
            return (browser, $"playwright-default ({playwright.Chromium.ExecutablePath})");
        }
        catch (PlaywrightException)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = new[]
            {
                Path.Combine(localAppData, "ms-playwright", "chromium-1254", "chrome-win64", "chrome.exe"),
                Path.Combine(localAppData, "ms-playwright", "chromium_headless_shell-1254", "chrome-headless-shell-win64", "chrome-headless-shell.exe"),
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                    {
                        Headless = true,
                        ExecutablePath = candidate,
                    });
                    return (browser, $"cached-fallback ({candidate})");
                }
            }

            throw;
        }
    }

    private async Task WaitForServerReadyAsync(Uri baseUri, TimeSpan timeout)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (_serverProcess is null || _serverProcess.HasExited)
            {
                throw new InvalidOperationException(
                    $"TsTether.Sample.Server exited prematurely with code {_serverProcess?.ExitCode}.{Environment.NewLine}{GetRecentLogs()}");
            }

            try
            {
                using var response = await http.GetAsync(baseUri);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch
            {
                // Server not listening yet.
            }

            await Task.Delay(200);
        }

        throw new TimeoutException(
            $"Timed out waiting for TsTether.Sample.Server at {baseUri}.{Environment.NewLine}{GetRecentLogs()}");
    }

    private static async Task RunDotNetPublishAsync(string projectPath, string outputDir, string workingDir)
    {
        Directory.CreateDirectory(outputDir);
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"publish \"{projectPath}\" -c Release --no-restore --nologo -o \"{outputDir}\"",
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start dotnet publish for sample server.");
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Sample server publish failed (exit {proc.ExitCode}):{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
        }
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TsTether.Blazor.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate TsTether.Blazor.sln above test output directory.");
    }
}

[CollectionDefinition(Name)]
public sealed class SampleServerCollection : ICollectionFixture<SampleServerFixture>
{
    public const string Name = "SampleServer";
}
