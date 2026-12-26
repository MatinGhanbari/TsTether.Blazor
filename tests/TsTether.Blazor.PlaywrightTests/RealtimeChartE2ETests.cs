using System.Text.Json;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace TsTether.Blazor.PlaywrightTests;

[Collection(SampleServerCollection.Name)]
public sealed class RealtimeChartE2ETests(SampleServerFixture fixture, ITestOutputHelper output)
{
    private const int ExpectedActiveInstances = 2;
    private const int ExpectedListenersPerInstance = 5; // 4 DOM listeners + 1 ResizeObserver
    private const int ExpectedActiveListeners = ExpectedActiveInstances * ExpectedListenersPerInstance;
    private const int NavigationCycles = 3;

    private sealed record DiagSnapshot(
        int ActiveInstances,
        int ActiveListeners,
        int TotalCreated,
        int TotalDisposed);

    private sealed record CanvasStats(
        int Width,
        int Height,
        int DistinctColors,
        bool HasNonBackgroundPixels);

    [Fact]
    public async Task Server_Renders_Interacts_And_Disposes_Without_Leaks()
    {
        await RunModeLifecycleAndInteractionTestAsync(
            navTestId: "nav-server",
            routeSuffix: "/server",
            modeLabel: "InteractiveServer");
    }

    [Fact]
    public async Task WebAssembly_Renders_Interacts_And_Disposes_Without_Leaks()
    {
        await RunModeLifecycleAndInteractionTestAsync(
            navTestId: "nav-wasm",
            routeSuffix: "/wasm",
            modeLabel: "InteractiveWebAssembly");
    }

    [Fact]
    public async Task Auto_Renders_Interacts_And_Disposes_Without_Leaks()
    {
        await RunModeLifecycleAndInteractionTestAsync(
            navTestId: "nav-auto",
            routeSuffix: "/auto",
            modeLabel: "InteractiveAuto");
    }

    [Fact]
    public async Task Auto_After_Wasm_Warmup_And_Refresh_Is_Interactive()
    {
        await using var context = await fixture.Browser.NewContextAsync(NewContextOptions());
        var page = await context.NewPageAsync();
        var (consoleErrors, pageErrors) = AttachErrorCollectors(page);
        await page.GotoAsync(new Uri(fixture.BaseUri, "/wasm").ToString());
        await WaitForDiagAsync(page, d => d.ActiveInstances == 2 && d.ActiveListeners == 10,
            TimeSpan.FromSeconds(25), "WASM warmup", consoleErrors, pageErrors);
        await page.GetByTestId("nav-auto").ClickAsync();
        await page.WaitForURLAsync("**/auto");
        await WaitForDiagAsync(page, d => d.ActiveInstances == 2 && d.ActiveListeners == 10,
            TimeSpan.FromSeconds(25), "Auto before refresh", consoleErrors, pageErrors);
        await page.ReloadAsync();
        var active = await WaitForDiagAsync(page, d => d.ActiveInstances == 2 && d.ActiveListeners == 10,
            TimeSpan.FromSeconds(25), "Auto after refresh", consoleErrors, pageErrors);
        output.WriteLine($"[Auto warm refresh] {active}; getDotnetRuntime={await page.EvaluateAsync<string>("() => typeof globalThis.getDotnetRuntime")}");
        await AssertRendererAsync(page, "WebAssembly");
        await AssertCanvasesRenderedAsync(page, "Auto warm refresh");
        await AssertIndependentInteractionsAsync(page, "Auto warm refresh");
        AssertNoUnexpectedErrors(consoleErrors, pageErrors, "Auto warm refresh");
    }

    [Fact]
    public async Task CrossMode_Navigation_Disposes_All_Instances_And_Listeners()
    {
        await using var context = await fixture.Browser.NewContextAsync(NewContextOptions());
        var page = await context.NewPageAsync();
        var (consoleErrors, pageErrors) = AttachErrorCollectors(page);

        await page.GotoAsync(fixture.BaseUri.ToString(), new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        var expectedCreated = 0;
        foreach (var (navId, route, label) in new[]
                 {
                     ("nav-server", "/server", "Server"),
                     ("nav-wasm", "/wasm", "WebAssembly"),
                     ("nav-auto", "/auto", "Auto"),
                 })
        {
            expectedCreated += 2;
            await page.GetByTestId(navId).ClickAsync();
            await page.WaitForURLAsync($"**{route}");
            var active = await WaitForDiagAsync(
                page,
                d => d.ActiveInstances == ExpectedActiveInstances && d.ActiveListeners == ExpectedActiveListeners
                     && d.TotalCreated == expectedCreated && d.TotalDisposed == expectedCreated - 2,
                TimeSpan.FromSeconds(25),
                $"{label} active charts",
                consoleErrors,
                pageErrors);
            output.WriteLine($"[CrossMode -> {label}] {active}");
            await AssertCanvasesRenderedAsync(page, label);
        }

        await page.GetByTestId("nav-other").ClickAsync();
        await page.WaitForURLAsync("**/other");
        var disposed = await WaitForDiagAsync(
            page,
            d => d.ActiveInstances == 0 && d.ActiveListeners == 0 && d.TotalCreated == d.TotalDisposed && d.TotalCreated >= 6,
            TimeSpan.FromSeconds(15),
            "CrossMode /other full disposal",
            consoleErrors,
            pageErrors);
        output.WriteLine($"[CrossMode -> /other] {disposed}");

        Assert.Equal(0, disposed.ActiveInstances);
        Assert.Equal(0, disposed.ActiveListeners);
        Assert.Equal(disposed.TotalCreated, disposed.TotalDisposed);
        AssertNoUnexpectedErrors(consoleErrors, pageErrors, "CrossMode");
    }

    [Fact]
    public async Task Server_Abrupt_Disconnect_Produces_No_PageErrors_And_Server_Stays_Healthy()
    {
        await using var context = await fixture.Browser.NewContextAsync(NewContextOptions());
        var page = await context.NewPageAsync();
        var (consoleErrors, pageErrors) = AttachErrorCollectors(page);
        IWebSocketRoute? route = null;
        await page.RouteWebSocketAsync("**/_blazor**", ws => { route = ws; ws.ConnectToServer(); });
        IWebSocket? circuitSocket = null;
        page.WebSocket += (_, socket) => { if (socket.Url.Contains("/_blazor", StringComparison.Ordinal)) circuitSocket = socket; };

        await page.GotoAsync(new Uri(fixture.BaseUri, "/server").ToString());
        var initial = await WaitForDiagAsync(
            page,
            d => d.ActiveInstances == ExpectedActiveInstances && d.ActiveListeners == ExpectedActiveListeners,
            TimeSpan.FromSeconds(15),
            "Server initial mount before disconnect",
            consoleErrors,
            pageErrors);
        output.WriteLine($"[Disconnect before] {initial}");
        Assert.NotNull(circuitSocket);
        Assert.False(circuitSocket.IsClosed);

        AssertNoUnexpectedErrors(consoleErrors, pageErrors, "Server before disconnect");
        Assert.NotNull(route);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        circuitSocket.Close += (_, _) => closed.TrySetResult();
        await route.CloseAsync();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        output.WriteLine("[Disconnect] Blazor WebSocket closed on the page.");
        Assert.Empty(pageErrors);

        // Fresh page in a new context must connect cleanly and mount 2 healthy instances.
        await using var recoveryContext = await fixture.Browser.NewContextAsync(NewContextOptions());
        var recoveryPage = await recoveryContext.NewPageAsync();
        var (recConsoleErrors, recPageErrors) = AttachErrorCollectors(recoveryPage);

        await recoveryPage.GotoAsync(new Uri(fixture.BaseUri, "/server").ToString());
        var recovered = await WaitForDiagAsync(
            recoveryPage,
            d => d.ActiveInstances == ExpectedActiveInstances && d.ActiveListeners == ExpectedActiveListeners,
            TimeSpan.FromSeconds(20),
            "Server recovery after disconnect");
        output.WriteLine($"[Disconnect recovery] {recovered}");
        await AssertCanvasesRenderedAsync(recoveryPage, "Server recovery");
        await AssertIndependentInteractionsAsync(recoveryPage, "Server recovery");
        AssertNoUnexpectedErrors(recConsoleErrors, recPageErrors, "Server recovery");
    }

    private async Task RunModeLifecycleAndInteractionTestAsync(
        string navTestId,
        string routeSuffix,
        string modeLabel)
    {
        output.WriteLine($"Browser: {fixture.BrowserSource}, Env: {fixture.EnvironmentName}, BaseUri: {fixture.BaseUri}");

        await using var context = await fixture.Browser.NewContextAsync(NewContextOptions());
        var page = await context.NewPageAsync();
        var (consoleErrors, pageErrors) = AttachErrorCollectors(page);

        await page.GotoAsync(fixture.BaseUri.ToString(), new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        for (var cycle = 1; cycle <= NavigationCycles; cycle++)
        {
            await page.GetByTestId(navTestId).ClickAsync();
            await page.WaitForURLAsync($"**{routeSuffix}");

            var expectedCreated = cycle * ExpectedActiveInstances;
            var active = await WaitForDiagAsync(
                page,
                d => d.ActiveInstances == ExpectedActiveInstances
                     && d.ActiveListeners == ExpectedActiveListeners
                     && d.TotalCreated == expectedCreated,
                TimeSpan.FromSeconds(25),
                $"{modeLabel} cycle {cycle} active",
                consoleErrors,
                pageErrors);
            output.WriteLine($"[{modeLabel} cycle {cycle} active] {active}");

            if (modeLabel == "InteractiveServer") await AssertRendererAsync(page, "Server");
            if (modeLabel == "InteractiveWebAssembly") await AssertRendererAsync(page, "WebAssembly");
            await AssertCanvasesRenderedAsync(page, $"{modeLabel} cycle {cycle}");

            if (cycle == 1)
            {
                await AssertIndependentInteractionsAsync(page, modeLabel);
            }

            await page.GetByTestId("nav-other").ClickAsync();
            await page.WaitForURLAsync("**/other");

            var disposed = await WaitForDiagAsync(
                page,
                d => d.ActiveInstances == 0
                     && d.ActiveListeners == 0
                     && d.TotalCreated == expectedCreated
                     && d.TotalDisposed == expectedCreated,
                TimeSpan.FromSeconds(15),
                $"{modeLabel} cycle {cycle} disposed",
                consoleErrors,
                pageErrors);
            output.WriteLine($"[{modeLabel} cycle {cycle} /other] {disposed}");

            Assert.Equal(0, disposed.ActiveInstances);
            Assert.Equal(0, disposed.ActiveListeners);
            Assert.Equal(disposed.TotalCreated, disposed.TotalDisposed);
        }

        AssertNoUnexpectedErrors(consoleErrors, pageErrors, modeLabel);
    }

    private static async Task AssertRendererAsync(IPage page, string expected)
    {
        foreach (var id in new[] { "chart-a", "chart-b" })
        {
            var chart = page.GetByTestId(id);
            await Assertions.Expect(chart).ToHaveAttributeAsync("data-renderer", expected);
            await Assertions.Expect(chart).ToHaveAttributeAsync("data-interactive", "true");
        }
    }

    private async Task AssertIndependentInteractionsAsync(IPage page, string modeLabel)
    {
        var chartASelected = page.GetByTestId("chart-a-selected");
        var chartBSelected = page.GetByTestId("chart-b-selected");
        Assert.Equal("none", (await chartASelected.InnerTextAsync()).Trim());
        Assert.Equal("none", (await chartBSelected.InnerTextAsync()).Trim());

        // Click inside chart-a canvas and verify ONLY chart-a-selected updates.
        var canvasA = page.Locator("[data-testid='chart-a'] canvas");
        var boxA = await canvasA.BoundingBoxAsync();
        Assert.NotNull(boxA);
        await canvasA.ClickAsync(new LocatorClickOptions
        {
            Position = new Position { X = boxA!.Width * 0.55f, Y = boxA.Height * 0.5f },
        });

        await WaitForTextNotEqualAsync(chartASelected, "none", TimeSpan.FromSeconds(10), $"{modeLabel} chart-a click selection");
        var aText = (await chartASelected.InnerTextAsync()).Trim();
        var bTextAfterA = (await chartBSelected.InnerTextAsync()).Trim();
        output.WriteLine($"[{modeLabel} after click A] A='{aText}', B='{bTextAfterA}'");
        Assert.NotEqual("none", aText);
        Assert.Equal("none", bTextAfterA);

        // Keyboard selection on chart-b canvas.
        var canvasB = page.Locator("[data-testid='chart-b'] canvas");
        await canvasB.FocusAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        await WaitForTextNotEqualAsync(chartBSelected, "none", TimeSpan.FromSeconds(10), $"{modeLabel} chart-b keyboard selection");
        var bText = (await chartBSelected.InnerTextAsync()).Trim();
        output.WriteLine($"[{modeLabel} after ArrowRight B] B='{bText}'");
        Assert.NotEqual("none", bText);

        // Pause the stream so a manual push has an observable, deterministic effect.
        var toggleBtn = page.GetByTestId("chart-a-toggle");
        var pressedBefore = await toggleBtn.GetAttributeAsync("aria-pressed");
        await toggleBtn.ClickAsync();
        await WaitForAttributeValueAsync(toggleBtn, "aria-pressed", pressedBefore == "true" ? "false" : "true", TimeSpan.FromSeconds(5));
        var pressedAfter = await toggleBtn.GetAttributeAsync("aria-pressed");
        output.WriteLine($"[{modeLabel} toggle] aria-pressed: {pressedBefore} -> {pressedAfter}");
        Assert.NotEqual(pressedBefore, pressedAfter);
        var labelBeforePush = await canvasA.GetAttributeAsync("aria-label");
        await page.GetByTestId("chart-a-push").ClickAsync();
        await page.WaitForFunctionAsync("([el, previous]) => el.getAttribute('aria-label') !== previous", new object?[] { await canvasA.ElementHandleAsync(), labelBeforePush });
    }

    private static async Task AssertCanvasesRenderedAsync(IPage page, string label)
    {
        foreach (var chartId in new[] { "chart-a", "chart-b" })
        {
            var canvas = page.Locator($"[data-testid='{chartId}'] canvas");
            await canvas.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 15000 });

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            CanvasStats? stats = null;
            while (DateTime.UtcNow < deadline)
            {
                var json = await canvas.EvaluateAsync<string>(@"el => {
                    const ctx = el.getContext('2d');
                    if (!ctx || el.width <= 0 || el.height <= 0) {
                        return JSON.stringify({ width: el.width, height: el.height, distinctColors: 0, hasNonBackgroundPixels: false });
                    }
                    const data = ctx.getImageData(0, 0, el.width, el.height).data;
                    const colors = new Set();
                    let nonBg = false;
                    // Sample across canvas pixels to verify real chart drawing (not blank / solid fill).
                    const step = Math.max(4, Math.floor((data.length / 4) / 8000) * 4);
                    for (let i = 0; i < data.length; i += step) {
                        const r = data[i], g = data[i + 1], b = data[i + 2], a = data[i + 3];
                        if (a > 0) {
                            const key = (r << 16) | (g << 8) | b;
                            colors.add(key);
                            if (Math.abs(r - 15) > 8 || Math.abs(g - 23) > 8 || Math.abs(b - 42) > 8) {
                                nonBg = true;
                            }
                        }
                        if (colors.size >= 16 && nonBg) break;
                    }
                    return JSON.stringify({ width: el.width, height: el.height, distinctColors: colors.size, hasNonBackgroundPixels: nonBg });
                }");
                stats = JsonSerializer.Deserialize<CanvasStats>(json, JsonOptions);

                if (stats is not null && stats.Width > 0 && stats.Height > 0 && stats.HasNonBackgroundPixels && stats.DistinctColors >= 3)
                {
                    break;
                }
                await Task.Delay(100);
            }

            Assert.NotNull(stats);
            Assert.True(stats!.Width > 0 && stats.Height > 0, $"{label} {chartId} canvas had zero size: {stats}");
            Assert.True(stats.HasNonBackgroundPixels && stats.DistinctColors >= 3, $"{label} {chartId} canvas appeared blank: {stats}");
        }
    }

    private async Task<DiagSnapshot> WaitForDiagAsync(
        IPage page,
        Func<DiagSnapshot, bool> predicate,
        TimeSpan timeout,
        string description,
        List<string>? consoleErrors = null,
        List<string>? pageErrors = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        DiagSnapshot last = new(-1, -1, -1, -1);

        while (DateTime.UtcNow < deadline)
        {
            var json = await page.EvaluateAsync<string?>(@"() => window.__tsTetherDiag ? JSON.stringify(window.__tsTetherDiag) : null");
            if (!string.IsNullOrEmpty(json))
            {
                last = JsonSerializer.Deserialize<DiagSnapshot>(json, JsonOptions) ?? last;
                if (predicate(last))
                {
                    return last;
                }
            }
            await Task.Delay(150);
        }

        var cErr = consoleErrors is { Count: > 0 } ? string.Join(" | ", consoleErrors) : "(none)";
        var pErr = pageErrors is { Count: > 0 } ? string.Join(" | ", pageErrors) : "(none)";
        var logs = fixture.GetRecentLogs();
        throw new TimeoutException(
            $"Timed out waiting for diagnostics ({description}). Last observed: {last}\n" +
            $"Console errors: {cErr}\nPage errors: {pErr}\nServer logs:\n{logs}");
    }

    private static async Task WaitForTextNotEqualAsync(ILocator locator, string forbidden, TimeSpan timeout, string description)
    {
        var deadline = DateTime.UtcNow + timeout;
        var last = forbidden;
        while (DateTime.UtcNow < deadline)
        {
            last = (await locator.InnerTextAsync()).Trim();
            if (!string.Equals(last, forbidden, StringComparison.Ordinal))
            {
                return;
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"Timed out waiting for {description}; text remained '{last}'.");
    }

    private static async Task WaitForAttributeValueAsync(ILocator locator, string name, string expected, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        string? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = await locator.GetAttributeAsync(name);
            if (string.Equals(last, expected, StringComparison.Ordinal))
            {
                return;
            }
            await Task.Delay(100);
        }
        throw new TimeoutException($"Timed out waiting for attribute '{name}'='{expected}'; last='{last}'.");
    }

    private static (List<string> ConsoleErrors, List<string> PageErrors) AttachErrorCollectors(IPage page)
    {
        var consoleErrors = new List<string>();
        var pageErrors = new List<string>();

        page.Console += (_, msg) =>
        {
            if (string.Equals(msg.Type, "error", StringComparison.OrdinalIgnoreCase))
            {
                consoleErrors.Add($"{msg.Text} ({msg.Location})");
            }
        };
        page.PageError += (_, err) => pageErrors.Add(err);

        return (consoleErrors, pageErrors);
    }

    private static void AssertNoUnexpectedErrors(List<string> consoleErrors, List<string> pageErrors, string context)
    {
        Assert.True(pageErrors.Count == 0, $"{context} had pageerror(s): {string.Join(" | ", pageErrors)}");
        Assert.True(consoleErrors.Count == 0, $"{context} had console error(s): {string.Join(" | ", consoleErrors)}");
    }

    private static BrowserNewContextOptions NewContextOptions() => new()
    {
        ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };
}
