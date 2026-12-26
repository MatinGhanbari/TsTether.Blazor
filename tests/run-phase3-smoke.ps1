<#
.SYNOPSIS
  End-to-end Phase 3 smoke verification for TsTether.Blazor (.Runtime + .Generator + .Build)
  using locally packed .nupkg files, an isolated NuGet cache, real bundled esbuild 0.28.2,
  real bundled tsc 7.1.2, real TsTether.Blazor.DtsGen, and MSBuild binary log (/bl).
#>
[CmdletBinding()]
param(
  [string]$TargetFramework = "net10.0",
  [string]$SdkVersion = "",
  [switch]$KeepTemp
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$RuntimeProj = Join-Path $RepoRoot "src\TsTether.Blazor.Runtime\TsTether.Blazor.Runtime.csproj"
$GenProj = Join-Path $RepoRoot "src\TsTether.Blazor.Generator\TsTether.Blazor.Generator.csproj"
$BuildProj = Join-Path $RepoRoot "src\TsTether.Blazor.Build\TsTether.Blazor.Build.csproj"

$RunRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("tstether-p3-" + [Guid]::NewGuid().ToString("N"))
$LocalFeed = Join-Path $RunRoot "local-feed"
$NugetCache = Join-Path $RunRoot "nuget-cache"
$AppDir = Join-Path $RunRoot "Phase3App"
$ComponentsDir = Join-Path $AppDir "Components"
$NugetConfig = Join-Path $AppDir "NuGet.Config"
$AppProj = Join-Path $AppDir "Phase3App.csproj"

$Results = [System.Collections.Generic.List[object]]::new()

function Add-Result {
  param([string]$Name, [bool]$Passed, [string]$Detail)
  $Results.Add([PSCustomObject]@{ Check = $Name; Status = $(if ($Passed) { "PASS" } else { "FAIL" }); Detail = $Detail })
  $tag = if ($Passed) { "[PASS]" } else { "[FAIL]" }
  Write-Host "$tag $Name - $Detail"
  if (-not $Passed) {
    throw "Phase 3 smoke check failed: $Name ($Detail)"
  }
}

function Invoke-DotNet {
  param(
    [string[]]$DotNetArgs,
    [string]$WorkingDirectory = $AppDir,
    [switch]$AllowFailure
  )
  Push-Location $WorkingDirectory
  try {
    $output = & dotnet @DotNetArgs 2>&1 | Out-String
    $exit = $LASTEXITCODE
    if (-not $AllowFailure -and $exit -ne 0) {
      throw "dotnet $($DotNetArgs -join ' ') failed (exit $exit):`n$output"
    }
    return [PSCustomObject]@{ ExitCode = $exit; Output = $output }
  } finally {
    Pop-Location
  }
}

$origNugetPackages = $env:NUGET_PACKAGES
try {
  New-Item -ItemType Directory -Path $LocalFeed, $NugetCache, $ComponentsDir -Force | Out-Null

  if ($SdkVersion) {
    $globalJson = @{ sdk = @{ version = $SdkVersion; rollForward = "disable" } } | ConvertTo-Json
    Set-Content -Path (Join-Path $RunRoot "global.json") -Value $globalJson -Encoding UTF8
    Set-Content -Path (Join-Path $AppDir "global.json") -Value $globalJson -Encoding UTF8
  }

  $activeSdk = (Invoke-DotNet -DotNetArgs @("--version") -WorkingDirectory $AppDir).Output.Trim()
  Write-Host "=== Running TsTether.Blazor Phase 3 E2E smoke tests (SDK=$activeSdk, TFM=$TargetFramework) ==="

  # Isolated cache: local project packages only from this run; SDK assets only from NuGet.org.
  $env:NUGET_PACKAGES = $NugetCache
  $nugetXml = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-tstether" value="$LocalFeed" />
    <add key="nuget-org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local-tstether"><package pattern="TsTether.Blazor.*" /></packageSource>
    <packageSource key="nuget-org"><package pattern="Microsoft.AspNetCore.App.Internal.Assets" /></packageSource>
  </packageSourceMapping>
</configuration>
"@
  Set-Content -Path $NugetConfig -Value $nugetXml -Encoding UTF8

  # Pack all three packages into isolated local feed
  Invoke-DotNet -DotNetArgs @("pack", $RuntimeProj, "-c", "Release", "-o", $LocalFeed, "--nologo") -WorkingDirectory $RepoRoot | Out-Null
  Invoke-DotNet -DotNetArgs @("pack", $GenProj, "-c", "Release", "-o", $LocalFeed, "--nologo") -WorkingDirectory $RepoRoot | Out-Null
  Invoke-DotNet -DotNetArgs @("pack", $BuildProj, "-c", "Release", "-o", $LocalFeed, "--nologo") -WorkingDirectory $RepoRoot | Out-Null

  $rtPkg = Get-ChildItem $LocalFeed -Filter "TsTether.Blazor.Runtime.*.nupkg" | Select-Object -First 1
  $genPkg = Get-ChildItem $LocalFeed -Filter "TsTether.Blazor.Generator.*.nupkg" | Select-Object -First 1
  $bldPkg = Get-ChildItem $LocalFeed -Filter "TsTether.Blazor.Build.*.nupkg" | Select-Object -First 1
  Write-Host "Packed: $($rtPkg.Name) ($([math]::Round($rtPkg.Length/1KB,1)) KB), $($genPkg.Name) ($([math]::Round($genPkg.Length/1KB,1)) KB), $($bldPkg.Name) ($([math]::Round($bldPkg.Length/1MB,2)) MB)"

  # Create minimal Phase 3 Blazor Web App fixture using all 3 packages strictly from isolated cache
  Set-Content -Path $AppProj -Encoding UTF8 -Value @"
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>$TargetFramework</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="TsTether.Blazor.Runtime" Version="0.1.0-preview.1" />
    <PackageReference Include="TsTether.Blazor.Generator" Version="0.3.0-preview.1" PrivateAssets="all" />
    <PackageReference Include="TsTether.Blazor.Build" Version="0.2.0-preview.1" PrivateAssets="all" />
  </ItemGroup>
</Project>
"@

  Set-Content -Path (Join-Path $AppDir "Program.cs") -Encoding UTF8 -Value @"
using Phase3App.Components;
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var app = builder.Build();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
"@

  Set-Content -Path (Join-Path $ComponentsDir "_Imports.razor") -Encoding UTF8 -Value @"
@using Microsoft.AspNetCore.Components
@using Microsoft.AspNetCore.Components.Routing
@using Microsoft.AspNetCore.Components.Web
@using Microsoft.JSInterop
@using Phase3App.Components
"@

  Set-Content -Path (Join-Path $ComponentsDir "App.razor") -Encoding UTF8 -Value @"
<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8" /><base href="/" /><ImportMap /><HeadOutlet /></head>
<body><Routes /><script src="_framework/blazor.web.js"></script></body></html>
"@

  Set-Content -Path (Join-Path $ComponentsDir "Routes.razor") -Encoding UTF8 -Value @"
<Router AppAssembly="typeof(Program).Assembly"><Found Context="routeData"><RouteView RouteData="routeData" /></Found></Router>
"@

  Set-Content -Path (Join-Path $ComponentsDir "ChartContracts.cs") -Encoding UTF8 -Value @"
using System.Text.Json.Serialization;
using TsTether.Blazor.Runtime;

namespace Phase3App.Components;

public enum ChartMode { Line = 0, Bar = 1 }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChartTheme { Light, Dark }

public record ChartPoint(double X, double Y, string? Label);

[JsContract(ModulePath = "Components/Chart.razor.ts")]
public interface IChartJs
{
    ValueTask Render(double[] data, ChartMode mode, ChartTheme theme);
    ValueTask<int> HitTest(double x, double y, CancellationToken ct = default);
    ValueTask<ChartPoint?> GetPoint(int index);
    ValueTask UploadRaw(byte[] payload);
}

[JsEvents]
public interface IChartEvents
{
    Task OnSelected(int index);
}
"@

  Set-Content -Path (Join-Path $ComponentsDir "Chart.razor") -Encoding UTF8 -Value @"
@page "/"
@inject IJSRuntime JS
@implements IAsyncDisposable

<div @ref="_host">Chart</div>

@code {
    private ElementReference _host;
    private ChartJsClient? _chart;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _chart = await ChartJsInterop.StartAsync(JS, "./Components/Chart.razor.js", _host, new Handler());
        }
    }

    public ValueTask DisposeAsync() => _chart?.DisposeAsync() ?? ValueTask.CompletedTask;

    private sealed class Handler : IChartEvents
    {
        public Task OnSelected(int index) => Task.CompletedTask;
    }
}
"@

  $matchingChartTs = @"
import type { ChartJs, ChartEvents, ChartMode, ChartTheme, ChartPoint } from "./Chart.razor.contract.d.ts";

export function create(host: HTMLElement, dotnet: ChartEvents): ChartJs {
  return {
    render(data: number[], mode: ChartMode, theme: ChartTheme) {
      void host.tagName;
      void data.length;
      void mode;
      void theme;
      void dotnet.invokeMethodAsync("onSelected", 0);
    },
    hitTest(x: number, y: number): number {
      return Math.round(x + y);
    },
    getPoint(index: number): ChartPoint | null {
      return index >= 0 ? { x: index, y: index * 2, label: null } : null;
    },
    uploadRaw(payload: Uint8Array) {
      void payload.byteLength;
    },
    dispose() {},
  };
}
"@
  Set-Content -Path (Join-Path $ComponentsDir "Chart.razor.ts") -Value $matchingChartTs -Encoding UTF8

  # Restore strictly from isolated local feed
  Invoke-DotNet -DotNetArgs @("restore", $AppProj, "--configfile", $NugetConfig, "--packages", $NugetCache, "--nologo") | Out-Null

  # 1. Clean Debug build with /bl binlog and target order log
  $binlog = Join-Path $RunRoot "phase3-$activeSdk.binlog"
  $targetLog = Join-Path $RunRoot "phase3-$activeSdk.log"
  $build1 = Invoke-DotNet -DotNetArgs @("build", $AppProj, "-c", "Debug", "--no-restore", "--nologo", "-bl:$binlog", "-fl", "-flp:logfile=$targetLog;verbosity=detailed")

  $dtsFile = Join-Path $AppDir "obj\Debug\$TargetFramework\tstether\types\Components\Chart.razor.contract.d.ts"
  $tsconfigFile = Join-Path $AppDir "obj\Debug\$TargetFramework\tstether\tsconfig.tstether.json"
  $jsFile = Join-Path $AppDir "obj\Debug\$TargetFramework\tstether\js\Components\Chart.razor.js"
  $mapFile = "$jsFile.map"
  $noBlazor106 = $build1.Output -notmatch "BLAZOR106"
  $noCycle = $build1.Output -notmatch "MSB4006"
  $ok1 = (Test-Path $dtsFile) -and (Test-Path $tsconfigFile) -and (Test-Path $jsFile) -and (Test-Path $mapFile) -and (Test-Path $binlog) -and $noBlazor106 -and $noCycle
  Add-Result "1. Clean build + .d.ts + /bl" $ok1 "dts=$(Test-Path $dtsFile), tsconfig=$(Test-Path $tsconfigFile), js=$(Test-Path $jsFile), map=$(Test-Path $mapFile), binlog=$(Test-Path $binlog), noBLAZOR106=$noBlazor106, noCycle=$noCycle"

  # 2. Verify exact MSBuild target execution order from detailed file log
  $logLines = Get-Content $targetLog
  $idxCoreCompile = -1; $idxDts = -1; $idxTc = -1; $idxBundle = -1; $idxSwa = -1
  for ($i = 0; $i -lt $logLines.Count; $i++) {
    $line = $logLines[$i]
    if ($idxCoreCompile -lt 0 -and $line -match 'Done building target "CoreCompile"') { $idxCoreCompile = $i }
    if ($idxDts -lt 0 -and $line -match 'Done building target "TsTetherGenerateDeclarations"') { $idxDts = $i }
    if ($idxTc -lt 0 -and $line -match 'Done building target "TsTetherTypeCheck"') { $idxTc = $i }
    if ($idxBundle -lt 0 -and $line -match 'Done building target "TsTetherBundle"') { $idxBundle = $i }
    if ($idxSwa -lt 0 -and $line -match 'Done building target "TsTetherRegisterStaticWebAssets"') { $idxSwa = $i }
  }
  $orderOk = ($idxCoreCompile -ge 0) -and ($idxDts -gt $idxCoreCompile) -and ($idxTc -gt $idxDts) -and ($idxBundle -gt $idxTc) -and ($idxSwa -gt $idxBundle)
  Add-Result "2. Target order (zero cycle)" $orderOk "CoreCompile@$idxCoreCompile -> DtsGen@$idxDts -> TypeCheck@$idxTc -> Bundle@$idxBundle -> RegisterSWA@$idxSwa"

  # 3. Incremental rebuild leaves .d.ts and .js timestamps unchanged
  $dtsBefore = (Get-Item $dtsFile).LastWriteTimeUtc
  $jsBefore = (Get-Item $jsFile).LastWriteTimeUtc
  Start-Sleep -Milliseconds 150
  Invoke-DotNet -DotNetArgs @("build", $AppProj, "-c", "Debug", "--no-restore", "--nologo") | Out-Null
  $incOk = ((Get-Item $dtsFile).LastWriteTimeUtc -eq $dtsBefore) -and ((Get-Item $jsFile).LastWriteTimeUtc -eq $jsBefore)
  Add-Result "3. Incremental rebuild" $incOk "dtsUnchanged=$((Get-Item $dtsFile).LastWriteTimeUtc -eq $dtsBefore), jsUnchanged=$((Get-Item $jsFile).LastWriteTimeUtc -eq $jsBefore)"

  # 4. C# <-> TS mismatch breaks build (wrong parameter type in invokeMethodAsync AND missing method on ChartJs)
  $badParamTs = $matchingChartTs.Replace('dotnet.invokeMethodAsync("onSelected", 0)', 'dotnet.invokeMethodAsync("onSelected", "not-a-number")')
  Set-Content -Path (Join-Path $ComponentsDir "Chart.razor.ts") -Value $badParamTs -Encoding UTF8
  $err1 = Invoke-DotNet -DotNetArgs @("build", $AppProj, "-c", "Debug", "--no-restore", "--nologo") -AllowFailure
  $hasParamErr = $err1.ExitCode -ne 0 -and ($err1.Output -match "Chart\.razor\.ts\(\d+,\d+\): error TS")
  Add-Result "4a. TS event param mismatch fails" $hasParamErr "exit=$($err1.ExitCode), matchedDiag=$hasParamErr"
  if ($hasParamErr) {
    $diagLine = ($err1.Output -split "`r?`n" | Where-Object { $_ -match "Chart\.razor\.ts\(\d+,\d+\): error TS" } | Select-Object -First 1)
    Write-Host "    diag: $diagLine"
  }

  $missingMethodTs = $matchingChartTs.Replace("    uploadRaw(payload: Uint8Array) {`n      void payload.byteLength;`n    },", "")
  $missingMethodTs = $missingMethodTs.Replace("    uploadRaw(payload: Uint8Array) {`r`n      void payload.byteLength;`r`n    },", "")
  Set-Content -Path (Join-Path $ComponentsDir "Chart.razor.ts") -Value $missingMethodTs -Encoding UTF8
  $err2 = Invoke-DotNet -DotNetArgs @("build", $AppProj, "-c", "Debug", "--no-restore", "--nologo") -AllowFailure
  $hasMissingErr = $err2.ExitCode -ne 0 -and ($err2.Output -match "Chart\.razor\.ts\(\d+,\d+\): error TS") -and ($err2.Output -match "uploadRaw")
  Add-Result "4b. TS missing method mismatch fails" $hasMissingErr "exit=$($err2.ExitCode), matchedUploadRaw=$hasMissingErr"
  if ($hasMissingErr) {
    $diagLine2 = ($err2.Output -split "`r?`n" | Where-Object { $_ -match "Chart\.razor\.ts\(\d+,\d+\): error TS" } | Select-Object -First 1)
    Write-Host "    diag: $diagLine2"
  }

  # Restore valid TS and test Release publish
  Set-Content -Path (Join-Path $ComponentsDir "Chart.razor.ts") -Value $matchingChartTs -Encoding UTF8
  $pubDir = Join-Path $RunRoot "publish"
  $pub = Invoke-DotNet -DotNetArgs @("publish", $AppProj, "-c", "Release", "--no-restore", "--nologo", "-o", $pubDir)
  $pubJs = Get-ChildItem -Path (Join-Path $pubDir "wwwroot\Components") -Filter "Chart*.razor.js" -ErrorAction SilentlyContinue | Select-Object -First 1
  $pubNoMap = $null -eq (Get-ChildItem -Path (Join-Path $pubDir "wwwroot") -Filter "*.razor.js.map" -Recurse -ErrorAction SilentlyContinue)
  $pubNoBlazor106 = $pub.Output -notmatch "BLAZOR106"
  Add-Result "5. Release publish" (($null -ne $pubJs) -and $pubNoMap -and $pubNoBlazor106) "pubJs=$($null -ne $pubJs), noMap=$pubNoMap, noBLAZOR106=$pubNoBlazor106"

  Write-Host "`n=== ALL PHASE 3 E2E CHECKS PASSED (SDK=$activeSdk, TFM=$TargetFramework) ==="
  $Results | Format-Table -AutoSize
} finally {
  $env:NUGET_PACKAGES = $origNugetPackages
  if (-not $KeepTemp -and (Test-Path $RunRoot)) {
    Remove-Item -Path $RunRoot -Recurse -Force -ErrorAction SilentlyContinue
  } elseif ($KeepTemp) {
    Write-Host "Temp directory kept at: $RunRoot"
  }
}
