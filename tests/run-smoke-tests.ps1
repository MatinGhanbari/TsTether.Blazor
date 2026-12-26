<#
.SYNOPSIS
  End-to-end smoke verification for TsTether.Blazor.Build (0.4.0-preview.1)
  using a locally packed .nupkg and an isolated NuGet cache.

.DESCRIPTION
  By default, runs against the REAL bundled native binaries (esbuild 0.28.2 + tsc 7.1.2)
  resolved directly from the packed .nupkg in the isolated NuGet cache — with NO
  TsTetherEsbuildPath / TsTetherTscPath override.
  Pass -UseFakeTools to run against tests/FakeTools instead (no native binaries needed).
#>
[CmdletBinding()]
param(
  [string]$TargetFramework = "net10.0",
  [string]$SdkVersion = "",
  [switch]$UseFakeTools,
  [switch]$KeepTemp
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot ".."))
$BuildProj = Join-Path $RepoRoot "src\TsTether.Blazor.Build\TsTether.Blazor.Build.csproj"
$FakeEsbuildProj = Join-Path $RepoRoot "tests\FakeTools\FakeEsbuild\FakeEsbuild.csproj"
$FakeTscProj = Join-Path $RepoRoot "tests\FakeTools\FakeTsc\FakeTsc.csproj"
$FixturesSrc = Join-Path $RepoRoot "tests\fixtures"

$RunRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("tstether-smoke-" + [Guid]::NewGuid().ToString("N"))
$LocalFeed = Join-Path $RunRoot "local-feed"
$NugetCache = Join-Path $RunRoot "nuget-cache"
$WorkFixtures = Join-Path $RunRoot "fixtures"
$NugetConfig = Join-Path $WorkFixtures "NuGet.Config"
$EsbuildLog = Join-Path $RunRoot "fake-esbuild.log"
$TscLog = Join-Path $RunRoot "fake-tsc.log"

$Results = [System.Collections.Generic.List[object]]::new()

function Add-Result {
  param([string]$Name, [bool]$Passed, [string]$Detail)
  $Results.Add([PSCustomObject]@{ Check = $Name; Status = $(if ($Passed) { "PASS" } else { "FAIL" }); Detail = $Detail })
  $tag = if ($Passed) { "[PASS]" } else { "[FAIL]" }
  Write-Host "$tag $Name - $Detail"
  if (-not $Passed) {
    throw "Smoke check failed: $Name ($Detail)"
  }
}

function Invoke-DotNet {
  param(
    [string[]]$DotNetArgs,
    [string]$WorkingDirectory = $RepoRoot,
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
$origEsbuildLog = $env:FAKE_ESBUILD_LOG
$origTscLog = $env:FAKE_TSC_LOG
$origPath = $env:PATH

try {
  New-Item -ItemType Directory -Path $LocalFeed, $NugetCache, $WorkFixtures -Force | Out-Null

  if ($SdkVersion) {
    $globalJson = @{ sdk = @{ version = $SdkVersion; rollForward = "disable" } } | ConvertTo-Json
    Set-Content -Path (Join-Path $RunRoot "global.json") -Value $globalJson -Encoding UTF8
    Set-Content -Path (Join-Path $WorkFixtures "global.json") -Value $globalJson -Encoding UTF8
  }

  $activeSdk = (Invoke-DotNet -DotNetArgs @("--version") -WorkingDirectory $WorkFixtures).Output.Trim()
  $modeLabel = if ($UseFakeTools) { "FAKE TOOLS" } else { "REAL BUNDLED BINARIES" }
  Write-Host "=== Running TsTether.Blazor.Build smoke tests ($modeLabel, SDK=$activeSdk, TFM=$TargetFramework) ==="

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

  # Copy fixtures to isolated temp dir so repo stays clean
  Copy-Item -Path (Join-Path $FixturesSrc "*") -Destination $WorkFixtures -Recurse -Force
  $SampleRclDir = Join-Path $WorkFixtures "SampleRcl"
  $SampleAppDir = Join-Path $WorkFixtures "SampleApp"
  $SampleRclProj = Join-Path $SampleRclDir "SampleRcl.csproj"
  $SampleAppProj = Join-Path $SampleAppDir "SampleApp.csproj"

  # Pack TsTether.Blazor.Build into local feed
  Invoke-DotNet -DotNetArgs @("pack", $BuildProj, "-c", "Release", "-o", $LocalFeed, "--nologo") | Out-Null
  $nupkg = Get-ChildItem -Path $LocalFeed -Filter "TsTether.Blazor.Build.*.nupkg" | Select-Object -First 1
  if (-not $nupkg) { throw "Packed nupkg not found in $LocalFeed" }

  # Seed the isolated cache through NuGet without the user-cache fallback, so the
  # fixture cannot accidentally use an older package with the same version.
  $seedDir = Join-Path $RunRoot 'seed'
  New-Item -ItemType Directory -Path $seedDir -Force | Out-Null
  $seedConfig = Join-Path $seedDir 'NuGet.Config'
  Set-Content $seedConfig "<configuration><packageSources><clear /><add key='local' value='$LocalFeed' /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>" -Encoding UTF8
  $seedProj = Join-Path $seedDir 'Seed.csproj'
  Set-Content $seedProj '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="TsTether.Blazor.Build" Version="0.4.0-preview.1" /></ItemGroup></Project>' -Encoding UTF8
  Invoke-DotNet -DotNetArgs @('restore', $seedProj, '--configfile', $seedConfig, '--packages', $NugetCache, '--nologo') -WorkingDirectory $seedDir | Out-Null

  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $zip = [System.IO.Compression.ZipFile]::OpenRead($nupkg.FullName)
  try {
    $pkgEntries = $zip.Entries | ForEach-Object { $_.FullName } | Sort-Object
  } finally {
    $zip.Dispose()
  }
  $nupkgMb = [math]::Round($nupkg.Length / 1MB, 2)
  Write-Host "Packed $($nupkg.Name): $($nupkg.Length) bytes ($nupkgMb MB), $($pkgEntries.Count) entries"

  $hasProps = $pkgEntries -contains "buildTransitive/TsTether.Blazor.Build.props"
  $hasTargets = $pkgEntries -contains "buildTransitive/TsTether.Blazor.Build.targets"
  if ($UseFakeTools) {
    Add-Result "0. Pack contents" ($hasProps -and $hasTargets) "entries=$($pkgEntries.Count), size=$nupkgMb MB, props=$hasProps, targets=$hasTargets"
  } else {
    $expectedRids = @(
      @{ Rid = "win-x64";     Es = "esbuild.exe"; Tsc = "tsc.exe" }
      @{ Rid = "win-arm64";   Es = "esbuild.exe"; Tsc = "tsc.exe" }
      @{ Rid = "linux-x64";   Es = "esbuild";     Tsc = "tsc" }
      @{ Rid = "linux-arm64"; Es = "esbuild";     Tsc = "tsc" }
      @{ Rid = "osx-x64";     Es = "esbuild";     Tsc = "tsc" }
      @{ Rid = "osx-arm64";   Es = "esbuild";     Tsc = "tsc" }
    )
    $allRidsOk = $true
    foreach ($r in $expectedRids) {
      $prefix = "tools/runtimes/$($r.Rid)/"
      if (-not (($pkgEntries -contains "$prefix$($r.Es)") -and ($pkgEntries -contains "$prefix$($r.Tsc)") -and ($pkgEntries -contains "${prefix}lib.d.ts"))) {
        $allRidsOk = $false
      }
    }
    $hasLicenses = ($pkgEntries -contains "tools/licenses/LICENSE-esbuild.txt") -and ($pkgEntries -contains "tools/licenses/LICENSE-typescript.txt") -and ($pkgEntries -contains "tools/licenses/NOTICE-typescript.txt")
    $underLimit = $nupkg.Length -lt (250MB)
    Add-Result "0. Pack contents" ($hasProps -and $hasTargets -and $allRidsOk -and $hasLicenses -and $underLimit) "entries=$($pkgEntries.Count), size=$($nupkg.Length) bytes ($nupkgMb MB), allRids=$allRidsOk, licenses=$hasLicenses, under250MB=$underLimit"
  }

  $FakeEsbuildExe = ""
  $FakeTscExe = ""
  $commonProps = @(
    "-p:TargetFramework=$TargetFramework",
    "--no-restore",
    "--nologo"
  )
  if ($UseFakeTools) {
    Invoke-DotNet -DotNetArgs @("build", $FakeEsbuildProj, "-c", "Release", "--nologo") | Out-Null
    Invoke-DotNet -DotNetArgs @("build", $FakeTscProj, "-c", "Release", "--nologo") | Out-Null
    $FakeEsbuildExe = Join-Path $RepoRoot "tests\FakeTools\FakeEsbuild\bin\Release\net10.0\FakeEsbuild.exe"
    $FakeTscExe = Join-Path $RepoRoot "tests\FakeTools\FakeTsc\bin\Release\net10.0\FakeTsc.exe"
    $commonProps += "-p:TsTetherEsbuildPath=$FakeEsbuildExe"
    $commonProps += "-p:TsTetherTscPath=$FakeTscExe"
    $env:FAKE_ESBUILD_LOG = $EsbuildLog
    $env:FAKE_TSC_LOG = $TscLog
  }

  # Restore fixtures from local feed into isolated NuGet cache
  Invoke-DotNet -DotNetArgs @("restore", $SampleAppProj, "--configfile", $NugetConfig, "--packages", $NugetCache, "--nologo", "-p:TargetFramework=$TargetFramework") -WorkingDirectory $WorkFixtures | Out-Null

  # Verify TsTether.Blazor.Build resolved strictly from isolated NuGet cache
  $isolatedPkgDir = Join-Path $NugetCache "tstether.blazor.build\0.4.0-preview.1"
  $appAssets = Get-Content -Path (Join-Path $SampleAppDir "obj\project.assets.json") -Raw | ConvertFrom-Json
  $pkgFolders = @($appAssets.packageFolders.PSObject.Properties.Name)
  $resolvedInIsolated = (Test-Path (Join-Path $isolatedPkgDir "buildTransitive\TsTether.Blazor.Build.targets")) -and ($pkgFolders | Where-Object { $_.TrimEnd('\') -eq $NugetCache.TrimEnd('\') })
  if (-not $resolvedInIsolated) { throw "TsTether.Blazor.Build did not resolve into isolated NuGet cache: $NugetCache" }

  # 1. Clean Debug build
  $build1 = Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Debug") + $commonProps) -WorkingDirectory $WorkFixtures
  $appJsOut = Join-Path $SampleAppDir "obj\Debug\$TargetFramework\tstether\js\Components\Pages\Home.razor.js"
  $appMapOut = "$appJsOut.map"
  $rclJsOut = Join-Path $SampleRclDir "obj\Debug\$TargetFramework\tstether\js\Widget.razor.js"
  $appJsBeside = Join-Path $SampleAppDir "Components\Pages\Home.razor.js"
  $rclJsBeside = Join-Path $SampleRclDir "Widget.razor.js"
  $noBlazor106 = ($build1.Output -notmatch "BLAZOR106")
  $debugHomeJsContent = if (Test-Path $appJsOut) { Get-Content $appJsOut -Raw } else { "" }
  $debugRclJsContent = if (Test-Path $rclJsOut) { Get-Content $rclJsOut -Raw } else { "" }
  $validRealJs = if ($UseFakeTools) {
    $true
  } else {
    ($debugHomeJsContent -match "initHome") -and ($debugHomeJsContent -match "sourceMappingURL=Home\.razor\.js\.map") -and ($debugHomeJsContent -notmatch "fake-esbuild") -and ($debugRclJsContent -match "getWidgetGreeting")
  }
  $ok1 = (Test-Path $appJsOut) -and (Test-Path $appMapOut) -and (Test-Path $rclJsOut) -and -not (Test-Path $appJsBeside) -and -not (Test-Path $rclJsBeside) -and $noBlazor106 -and $validRealJs
  Add-Result "1. Clean Debug build" $ok1 "appJs=$(Test-Path $appJsOut), appMap=$(Test-Path $appMapOut), rclJs=$(Test-Path $rclJsOut), validJs=$validRealJs, besideSource=False, noBLAZOR106=$noBlazor106"

  # 2. Static web assets manifest & endpoints inspection
  $swaBuildPath = Join-Path $SampleAppDir "obj\Debug\$TargetFramework\staticwebassets.build.json"
  $swaEndpointsPath = Join-Path $SampleAppDir "obj\Debug\$TargetFramework\staticwebassets.build.endpoints.json"
  $swaBuild = Get-Content -Path $swaBuildPath -Raw | ConvertFrom-Json
  $swaEndpoints = Get-Content -Path $swaEndpointsPath -Raw | ConvertFrom-Json

  $homeAsset = $swaBuild.Assets | Where-Object { $_.RelativePath -eq "Components/Pages/Home#[.{fingerprint}]?.razor.js" -and $_.BasePath -eq "/" -and $_.SourceType -eq "Computed" }
  $homeMapAsset = $swaBuild.Assets | Where-Object { $_.RelativePath -eq "Components/Pages/Home.razor.js#[.{fingerprint}]?.map" -and $_.BasePath -eq "/" -and $_.SourceType -eq "Computed" }
  $widgetAsset = $swaBuild.Assets | Where-Object { $_.RelativePath -eq "Widget#[.{fingerprint}]?.razor.js" -and $_.BasePath -eq "_content/SampleRcl" -and $_.SourceType -eq "Project" }
  $homeTsLeak = $swaBuild.Assets | Where-Object { $_.RelativePath -like "*.razor.ts*" }

  $homeJsEp = $swaEndpoints.Endpoints | Where-Object { $_.Route -match "Components/Pages/Home(\.[^.]+)?\.razor\.js$" } | Select-Object -First 1
  $homeJsHasModule = ($null -ne $homeJsEp) -and ($null -ne ($homeJsEp.EndpointProperties | Where-Object { $_.Name -eq "script-type" -and $_.Value -eq "module" }))
  $widgetJsEp = $swaEndpoints.Endpoints | Where-Object { $_.Route -match "_content/SampleRcl/Widget(\.[^.]+)?\.razor\.js$" } | Select-Object -First 1
  $widgetJsHasModule = ($null -ne $widgetJsEp) -and ($null -ne ($widgetJsEp.EndpointProperties | Where-Object { $_.Name -eq "script-type" -and $_.Value -eq "module" }))
  $homeMapEp = $swaEndpoints.Endpoints | Where-Object { $_.Route -match "Components/Pages/Home(\.[^.]+)?\.razor\.js\.map$" } | Select-Object -First 1
  $homeMapHasNoModule = ($null -ne $homeMapEp) -and ($null -eq ($homeMapEp.EndpointProperties | Where-Object { $_.Name -eq "script-type" }))

  $ok2 = ($null -ne $homeAsset) -and ($null -ne $homeMapAsset) -and ($null -ne $widgetAsset) -and ($null -eq $homeTsLeak) -and $homeJsHasModule -and $widgetJsHasModule -and $homeMapHasNoModule
  Add-Result "2. Manifest & endpoints" $ok2 "homeAsset=$($null -ne $homeAsset), widgetAsset=$($null -ne $widgetAsset), homeMap=$($null -ne $homeMapAsset), homeModule=$homeJsHasModule, widgetModule=$widgetJsHasModule, mapNoModule=$homeMapHasNoModule, tsLeak=$($null -ne $homeTsLeak)"

  # 3. Incremental second build skips typecheck & bundle
  $appStamp = Join-Path $SampleAppDir "obj\Debug\$TargetFramework\tstether\typecheck.stamp"
  $rclStamp = Join-Path $SampleRclDir "obj\Debug\$TargetFramework\tstether\typecheck.stamp"
  $beforeAppJs = (Get-Item $appJsOut).LastWriteTimeUtc
  $beforeRclJs = (Get-Item $rclJsOut).LastWriteTimeUtc
  $beforeAppStamp = (Get-Item $appStamp).LastWriteTimeUtc
  $beforeRclStamp = (Get-Item $rclStamp).LastWriteTimeUtc
  Start-Sleep -Milliseconds 150
  if ($UseFakeTools) {
    Clear-Content -Path $EsbuildLog -ErrorAction SilentlyContinue
    Clear-Content -Path $TscLog -ErrorAction SilentlyContinue
  }
  Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Debug") + $commonProps) -WorkingDirectory $WorkFixtures | Out-Null
  $timestampsUnchanged = ((Get-Item $appJsOut).LastWriteTimeUtc -eq $beforeAppJs) -and ((Get-Item $rclJsOut).LastWriteTimeUtc -eq $beforeRclJs) -and ((Get-Item $appStamp).LastWriteTimeUtc -eq $beforeAppStamp) -and ((Get-Item $rclStamp).LastWriteTimeUtc -eq $beforeRclStamp)
  if ($UseFakeTools) {
    $esbuildLines = if (Test-Path $EsbuildLog) { @(Get-Content $EsbuildLog | Where-Object { $_ -ne "" }).Count } else { 0 }
    $tscLines = if (Test-Path $TscLog) { @(Get-Content $TscLog | Where-Object { $_ -ne "" }).Count } else { 0 }
    Add-Result "3. Incremental rebuild" ($timestampsUnchanged -and $esbuildLines -eq 0 -and $tscLines -eq 0) "timestampsUnchanged=$timestampsUnchanged, esbuildCalls=$esbuildLines, tscCalls=$tscLines"
  } else {
    Add-Result "3. Incremental rebuild" $timestampsUnchanged "timestampsUnchanged=$timestampsUnchanged"
  }

  # 4. Type error stops build with file/line diagnostic (no IgnoreExitCode)
  $badRazor = Join-Path $SampleAppDir "Components\Pages\Bad.razor"
  $badTs = Join-Path $SampleAppDir "Components\Pages\Bad.razor.ts"
  Set-Content -Path $badRazor -Value "<div>Bad</div>" -Encoding UTF8
  if ($UseFakeTools) {
    Set-Content -Path $badTs -Value "export const ok = 1;`n// @fake-ts-error`n" -Encoding UTF8
  } else {
    Set-Content -Path $badTs -Value "export const ok = 1;`nexport const bad: number = 'not-a-number';`n" -Encoding UTF8
  }
  $errBuild = Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Debug") + $commonProps) -WorkingDirectory $WorkFixtures -AllowFailure
  $hasTsDiag = $errBuild.Output -match "Bad\.razor\.ts\(\d+,\d+\): error TS2322"
  Add-Result "4. Type error fails build" ($errBuild.ExitCode -ne 0 -and $hasTsDiag) "exit=$($errBuild.ExitCode), hasFileLineTS2322=$hasTsDiag"
  Remove-Item -Path $badRazor, $badTs -Force

  # 5. Rename & delete removes stale output from obj and manifest
  $tempRazorA = Join-Path $SampleAppDir "Components\Pages\TempA.razor"
  $tempTsA = Join-Path $SampleAppDir "Components\Pages\TempA.razor.ts"
  $tempRazorB = Join-Path $SampleAppDir "Components\Pages\TempB.razor"
  $tempTsB = Join-Path $SampleAppDir "Components\Pages\TempB.razor.ts"
  Set-Content -Path $tempRazorA -Value "<div>A</div>" -Encoding UTF8
  Set-Content -Path $tempTsA -Value "export const a: number = 1;" -Encoding UTF8
  Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Debug") + $commonProps) -WorkingDirectory $WorkFixtures | Out-Null
  $outA = Join-Path $SampleAppDir "obj\Debug\$TargetFramework\tstether\js\Components\Pages\TempA.razor.js"
  $outB = Join-Path $SampleAppDir "obj\Debug\$TargetFramework\tstether\js\Components\Pages\TempB.razor.js"
  $createdA = Test-Path $outA

  Move-Item -Path $tempRazorA -Destination $tempRazorB -Force
  Move-Item -Path $tempTsA -Destination $tempTsB -Force
  Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Debug") + $commonProps) -WorkingDirectory $WorkFixtures | Out-Null
  $swaAfterRename = Get-Content -Path $swaBuildPath -Raw | ConvertFrom-Json
  $aGoneOnRename = (-not (Test-Path $outA)) -and (-not (Test-Path "$outA.map")) -and ($null -eq ($swaAfterRename.Assets | Where-Object { $_.RelativePath -like "*TempA*" }))
  $bPresentOnRename = (Test-Path $outB) -and ($null -ne ($swaAfterRename.Assets | Where-Object { $_.RelativePath -like "*TempB*" }))

  Remove-Item -Path $tempRazorB, $tempTsB -Force
  Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Debug") + $commonProps) -WorkingDirectory $WorkFixtures | Out-Null
  $swaAfterDelete = Get-Content -Path $swaBuildPath -Raw | ConvertFrom-Json
  $bGoneOnDelete = (-not (Test-Path $outB)) -and (-not (Test-Path "$outB.map")) -and ($null -eq ($swaAfterDelete.Assets | Where-Object { $_.RelativePath -like "*TempB*" }))
  Add-Result "5. Rename & delete cleanup" ($createdA -and $aGoneOnRename -and $bPresentOnRename -and $bGoneOnDelete) "createdA=$createdA, aGoneOnRename=$aGoneOnRename, bPresent=$bPresentOnRename, bGoneOnDelete=$bGoneOnDelete"

  # 6. dotnet clean removes obj/.../tstether/
  $cleanArgs = @("clean", $SampleAppProj, "-c", "Debug", "-p:TargetFramework=$TargetFramework", "--nologo")
  if ($UseFakeTools) {
    $cleanArgs += "-p:TsTetherEsbuildPath=$FakeEsbuildExe"
    $cleanArgs += "-p:TsTetherTscPath=$FakeTscExe"
  }
  Invoke-DotNet -DotNetArgs $cleanArgs -WorkingDirectory $WorkFixtures | Out-Null
  $appTstetherDir = Join-Path $SampleAppDir "obj\Debug\$TargetFramework\tstether"
  $rclTstetherDir = Join-Path $SampleRclDir "obj\Debug\$TargetFramework\tstether"
  Add-Result "6. Clean removes tstether/" ((-not (Test-Path $appTstetherDir)) -and (-not (Test-Path $rclTstetherDir))) "appRemoved=$(-not (Test-Path $appTstetherDir)), rclRemoved=$(-not (Test-Path $rclTstetherDir))"

  # 7. dotnet pack SampleRcl + dotnet publish SampleApp (Release)
  $rclOutPkgDir = Join-Path $RunRoot "rcl-pack"
  $appPubDir = Join-Path $RunRoot "app-publish"
  New-Item -ItemType Directory -Path $rclOutPkgDir, $appPubDir -Force | Out-Null
  $packRcl = Invoke-DotNet -DotNetArgs (@("pack", $SampleRclProj, "-c", "Release", "-o", $rclOutPkgDir) + $commonProps) -WorkingDirectory $WorkFixtures
  $rclNupkg = Get-ChildItem -Path $rclOutPkgDir -Filter "SampleRcl.*.nupkg" | Select-Object -First 1
  $rclZip = [System.IO.Compression.ZipFile]::OpenRead($rclNupkg.FullName)
  try {
    $rclEntries = $rclZip.Entries | ForEach-Object { $_.FullName }
  } finally {
    $rclZip.Dispose()
  }
  $rclHasWidgetJs = $null -ne ($rclEntries | Where-Object { $_ -like "staticwebassets/*Widget.razor.js" })
  $rclNoTs = $null -eq ($rclEntries | Where-Object { $_ -like "*.razor.ts" })
  $rclNoBlazor106 = $packRcl.Output -notmatch "BLAZOR106"

  $pubApp = Invoke-DotNet -DotNetArgs (@("publish", $SampleAppProj, "-c", "Release", "-o", $appPubDir) + $commonProps) -WorkingDirectory $WorkFixtures
  $pubNoBlazor106 = $pubApp.Output -notmatch "BLAZOR106"
  $pubHomeJs = Get-ChildItem -Path (Join-Path $appPubDir "wwwroot\Components\Pages") -Filter "Home*.razor.js" -ErrorAction SilentlyContinue | Select-Object -First 1
  $pubWidgetJs = Get-ChildItem -Path (Join-Path $appPubDir "wwwroot\_content\SampleRcl") -Filter "Widget*.razor.js" -ErrorAction SilentlyContinue | Select-Object -First 1
  $pubHomeContent = if ($null -ne $pubHomeJs) { Get-Content $pubHomeJs.FullName -Raw } else { "" }
  $pubMinified = if ($UseFakeTools) {
    $pubHomeContent -match "fake-esbuild:minified"
  } else {
    ($pubHomeContent.Length -gt 0) -and ($pubHomeContent.Length -lt $debugHomeJsContent.Length) -and ($pubHomeContent -match "export") -and ($pubHomeContent -notmatch "sourceMappingURL")
  }
  $pubNoMap = $null -eq (Get-ChildItem -Path (Join-Path $appPubDir "wwwroot") -Filter "*.razor.js.map" -Recurse -ErrorAction SilentlyContinue)
  Add-Result "7. RCL pack & App publish" ($rclHasWidgetJs -and $rclNoTs -and $rclNoBlazor106 -and $pubNoBlazor106 -and ($null -ne $pubHomeJs) -and ($null -ne $pubWidgetJs) -and $pubMinified -and $pubNoMap) "rclJs=$rclHasWidgetJs, rclNoTs=$rclNoTs, pubHomeJs=$($null -ne $pubHomeJs), pubWidgetJs=$($null -ne $pubWidgetJs), minified=$pubMinified (rel=$($pubHomeContent.Length)B vs dbg=$($debugHomeJsContent.Length)B), noMapInRelease=$pubNoMap, noBLAZOR106=$($rclNoBlazor106 -and $pubNoBlazor106)"

  # 8. Missing tool errors (TTB001 & TTB002) via nonexistent override
  $missingPath = Join-Path $RunRoot "does-not-exist.exe"
  $ttb001Args = @("build", $SampleRclProj, "-c", "Debug", "-p:TargetFramework=$TargetFramework", "-p:TsTetherEsbuildPath=$missingPath", "--no-restore", "--nologo")
  $ttb002Args = @("build", $SampleRclProj, "-c", "Debug", "-p:TargetFramework=$TargetFramework", "-p:TsTetherTscPath=$missingPath", "--no-restore", "--nologo")
  if ($UseFakeTools) {
    $ttb001Args += "-p:TsTetherTscPath=$FakeTscExe"
    $ttb002Args += "-p:TsTetherEsbuildPath=$FakeEsbuildExe"
  }
  $ttb001 = Invoke-DotNet -DotNetArgs $ttb001Args -WorkingDirectory $WorkFixtures -AllowFailure
  $ttb002 = Invoke-DotNet -DotNetArgs $ttb002Args -WorkingDirectory $WorkFixtures -AllowFailure
  $has001 = $ttb001.ExitCode -ne 0 -and ($ttb001.Output -match "TTB001")
  $has002 = $ttb002.ExitCode -ne 0 -and ($ttb002.Output -match "TTB002")
  Add-Result "8. Missing tool codes" ($has001 -and $has002) "TTB001=$has001, TTB002=$has002"

  # 9. Empty source list no-op + last file deletion cleanup
  $emptyRclDir = Join-Path $RunRoot "EmptyRcl"
  New-Item -ItemType Directory -Path $emptyRclDir -Force | Out-Null
  Copy-Item -Path (Join-Path $SampleRclDir "*") -Destination $emptyRclDir -Force
  $emptyProj = Join-Path $emptyRclDir "SampleRcl.csproj"
  Set-Content -Path (Join-Path $emptyRclDir "NuGet.Config") -Value $nugetXml -Encoding UTF8
  Set-Content -Path (Join-Path $emptyRclDir "Directory.Build.props") -Value "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>" -Encoding UTF8
  if ($SdkVersion) { Copy-Item -Path (Join-Path $WorkFixtures "global.json") -Destination (Join-Path $emptyRclDir "global.json") -Force }
  Invoke-DotNet -DotNetArgs @("restore", $emptyProj, "--configfile", $NugetConfig, "--packages", $NugetCache, "--nologo", "-p:TargetFramework=$TargetFramework") -WorkingDirectory $emptyRclDir | Out-Null
  Invoke-DotNet -DotNetArgs (@("build", $emptyProj, "-c", "Debug") + $commonProps) -WorkingDirectory $emptyRclDir | Out-Null
  $emptyOut = Join-Path $emptyRclDir "obj\Debug\$TargetFramework\tstether\js\Widget.razor.js"
  $existedBefore = Test-Path $emptyOut
  Remove-Item -Path (Join-Path $emptyRclDir "Widget.razor.ts") -Force
  Invoke-DotNet -DotNetArgs (@("build", $emptyProj, "-c", "Debug") + $commonProps) -WorkingDirectory $emptyRclDir | Out-Null
  $removedAfter = -not (Test-Path $emptyOut)
  Add-Result "9. Last-file delete & empty" ($existedBefore -and $removedAfter) "existedBefore=$existedBefore, removedAfter=$removedAfter"

  # 10. Local helper .ts import bundling (real mode)
  if (-not $UseFakeTools) {
    $helperTs = Join-Path $SampleAppDir "Components\Pages\formatHelper.ts"
    $helperRazor = Join-Path $SampleAppDir "Components\Pages\HelperDemo.razor"
    $helperDemoTs = Join-Path $SampleAppDir "Components\Pages\HelperDemo.razor.ts"
    Set-Content -Path $helperTs -Value "export function formatLabel(name: string): string { return 'Label:' + name.toUpperCase(); }" -Encoding UTF8
    Set-Content -Path $helperRazor -Value "<div>HelperDemo</div>" -Encoding UTF8
    Set-Content -Path $helperDemoTs -Value "import { formatLabel } from './formatHelper'; export function renderLabel(el: HTMLElement | null): string { return formatLabel(el?.tagName ?? 'none'); }" -Encoding UTF8
    Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Debug") + $commonProps) -WorkingDirectory $WorkFixtures | Out-Null
    $helperJsOut = Join-Path $SampleAppDir "obj\Debug\$TargetFramework\tstether\js\Components\Pages\HelperDemo.razor.js"
    $helperBundled = (Test-Path $helperJsOut) -and ((Get-Content $helperJsOut -Raw) -match "formatLabel") -and ((Get-Content $helperJsOut -Raw) -match "Label:")
    Add-Result "10. Helper .ts import bundle" $helperBundled "bundled=$helperBundled"
    Remove-Item -Path $helperTs, $helperRazor, $helperDemoTs -Force
  }

  # 11. Local publish inside project directory followed by rebuild (Issue #6: no BLAZOR106)
  $inProjPubDir = Join-Path $SampleAppDir "publish"
  $inProjPub = Invoke-DotNet -DotNetArgs (@("publish", $SampleAppProj, "-c", "Release", "-o", $inProjPubDir) + $commonProps) -WorkingDirectory $WorkFixtures
  $inProjRebuildDebug = Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Debug") + $commonProps) -WorkingDirectory $WorkFixtures
  $inProjRebuildRelease = Invoke-DotNet -DotNetArgs (@("build", $SampleAppProj, "-c", "Release") + $commonProps) -WorkingDirectory $WorkFixtures
  $pubExists = Test-Path (Join-Path $inProjPubDir "wwwroot\Components\Pages")
  $noBlazor106AfterPub = ($inProjPub.Output -notmatch "BLAZOR106") -and ($inProjRebuildDebug.Output -notmatch "BLAZOR106") -and ($inProjRebuildRelease.Output -notmatch "BLAZOR106")
  Add-Result "11. In-project publish + rebuild" ($pubExists -and $noBlazor106AfterPub) "pubExists=$pubExists, noBLAZOR106=$noBlazor106AfterPub"
  if (Test-Path $inProjPubDir) { Remove-Item -Path $inProjPubDir -Recurse -Force }

  Write-Host "`n=== ALL CHECKS PASSED ($modeLabel, SDK=$activeSdk, TFM=$TargetFramework) ==="
  $Results | Format-Table -AutoSize
} finally {
  $env:NUGET_PACKAGES = $origNugetPackages
  $env:FAKE_ESBUILD_LOG = $origEsbuildLog
  $env:FAKE_TSC_LOG = $origTscLog
  $env:PATH = $origPath
  if (-not $KeepTemp -and (Test-Path $RunRoot)) {
    Remove-Item -Path $RunRoot -Recurse -Force -ErrorAction SilentlyContinue
  } elseif ($KeepTemp) {
    Write-Host "Temp directory kept at: $RunRoot"
  }
}
