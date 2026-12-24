<#
.SYNOPSIS
  Downloads pinned native esbuild 0.28.2 (MIT) and optionally typescript 7.1.2 (Apache-2.0)
  binaries into src/TsTether.Blazor.Build/tools/runtimes/<rid>/ with SHA-512 integrity
  verification, plus third-party license/NOTICE files into tools/licenses/.

.DESCRIPTION
  Pinned versions:
    - esbuild 0.28.2 (MIT) — verified npm dist.integrity SHA-512 hashes.
      Note: npm does not publish a separate linux-musl-x64 package for esbuild; the linux-x64
      binary is a static ELF64 executable (no PT_INTERP / no glibc dependency).
    - typescript 7.1.2 (@typescript/typescript-*, Apache-2.0) — verified npm dist.integrity
      SHA-512 hashes, enabled with -IncludeTsc. Each platform tarball bundles package/lib/tsc[.exe]
      together with all 116 lib*.d.ts files required in the same directory at runtime.
      Verified main package reference (not needed for native binary extraction):
        typescript@7.1.2: https://registry.npmjs.org/typescript/-/typescript-7.1.2.tgz
        sha512-cdQgy9zeZD9/O33DgeCRmRCC2Krndfwy28I/iE3smiIe94nXIxVHOHTWDa/uVFOXVjsUlc6IWAgtn7cGAVIEog==

.PARAMETER OutputRoot
  Destination root directory for extracted runtimes (defaults to src/TsTether.Blazor.Build/tools/runtimes).

.PARAMETER LicensesRoot
  Destination root directory for license/NOTICE files (defaults to src/TsTether.Blazor.Build/tools/licenses).

.PARAMETER IncludeTsc
  Also download and extract @typescript/typescript-* 7.1.2 native binaries and lib*.d.ts files.
#>
[CmdletBinding()]
param(
  [string]$OutputRoot = "",
  [string]$LicensesRoot = "",
  [switch]$IncludeTsc
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if (-not $OutputRoot) {
  $OutputRoot = Join-Path $PSScriptRoot "..\src\TsTether.Blazor.Build\tools\runtimes"
}
if (-not $LicensesRoot) {
  $LicensesRoot = Join-Path $PSScriptRoot "..\src\TsTether.Blazor.Build\tools\licenses"
}

$EsbuildVersion = "0.28.2"
$EsbuildLicenseUrl = "https://raw.githubusercontent.com/evanw/esbuild/v$EsbuildVersion/LICENSE.md"
$EsbuildLicenseIntegrity = "sha512-oQ9lr3GFGv53nYkl4A1WgBdsYLdqABglgLT15u2KH3GyGBkTT0Aa1apEyikCaWk8KOERe9SHT8f7hVezAfkAxw=="

$TscVersion = "7.1.2"
# Reference hash for main typescript@7.1.2 package (platform tarballs already include lib*.d.ts):
# https://registry.npmjs.org/typescript/-/typescript-7.1.2.tgz
# sha512-cdQgy9zeZD9/O33DgeCRmRCC2Krndfwy28I/iE3smiIe94nXIxVHOHTWDa/uVFOXVjsUlc6IWAgtn7cGAVIEog==

# Verified SHA-512 integrity hashes from https://registry.npmjs.org/@esbuild/<pkg>/0.28.2
$EsbuildTargets = @(
  @{ Rid = "win-x64";     Pkg = "win32-x64";    Exe = "esbuild.exe"; ArchivePath = "package/esbuild.exe"; Integrity = "sha512-5ebpxr3nWMzrL/rnUI755Jkuee0bHL/Gq0WTF9lvcpv73wAp5eu8MfBUgWK9bhWvZjj7yX8etf/8tI8Ney695g==" }
  @{ Rid = "win-arm64";   Pkg = "win32-arm64";  Exe = "esbuild.exe"; ArchivePath = "package/esbuild.exe"; Integrity = "sha512-PIhhEkE9uPBleRBrQEJpUn7MBnibZzbGzYWPmY3x+YoVg/95zbjB4CxPPOQ8l5tYYM4mMaCthF8/1DIfBQQyWQ==" }
  @{ Rid = "linux-x64";   Pkg = "linux-x64";    Exe = "esbuild";     ArchivePath = "package/bin/esbuild"; Integrity = "sha512-4xTZr1FUmSoQW4XIWmit3tzQrUTZM+N3P0XV8xROKYF50XfI7xeO90+1bZvNwxIufQ9hDQVRJH5YhgPVF8A/HQ==" }
  @{ Rid = "linux-arm64"; Pkg = "linux-arm64";  Exe = "esbuild";     ArchivePath = "package/bin/esbuild"; Integrity = "sha512-pW4AC0P3it8c7do9MVM4p51FzHzdM/TZrerurgRcHJ2WTa1VQ1CIq18xncfpBJw4ojkiZZrKW2yIBWBP92j6Ug==" }
  @{ Rid = "osx-x64";     Pkg = "darwin-x64";   Exe = "esbuild";     ArchivePath = "package/bin/esbuild"; Integrity = "sha512-uq6suIWYP37qzGddBKPw5QEQPi6HiLGsO7UmkpfyaYNQ3D+rN6w6WfwH+nuqcGXWvawGwxOEroO4YGnFh95azw==" }
  @{ Rid = "osx-arm64";   Pkg = "darwin-arm64"; Exe = "esbuild";     ArchivePath = "package/bin/esbuild"; Integrity = "sha512-n4KqkOQrraxHJcgjM1RvwbigfQKIKJVpM7xp+KsxiyUSrRdIXnt73VhrPAx0fV44hgfmIVKjxMN9J1t5jySVkw==" }
)

# Verified SHA-512 integrity hashes from https://registry.npmjs.org/@typescript/<pkg>/7.1.2
$TscTargets = @(
  @{ Rid = "win-x64";     Pkg = "typescript-win32-x64";    Exe = "tsc.exe"; Integrity = "sha512-SNVdGaIOq1Ju3DwgbFp6ZgO3mLjR2Glav8VZkTVcfl3yrVVnU5XXKHLHzSNuuQzh/eB72A/+ekqeJ3vr8ofvgQ==" }
  @{ Rid = "win-arm64";   Pkg = "typescript-win32-arm64";  Exe = "tsc.exe"; Integrity = "sha512-rX04yghyJ/j+MHeTZ4tF+UEGxJd5ou3vN8/MhEP1HyiGwxDx+di6AWv7jfQppBW5L31d9eIraIgkI64SDwYiFA==" }
  @{ Rid = "linux-x64";   Pkg = "typescript-linux-x64";    Exe = "tsc";     Integrity = "sha512-LSv/JtN5OWFCbptROBUlqgGaYF1f7oF8jDCvrZiGIUQJZZEfCWI6QPVzV3L/o8at0PavPSzrjVhfUPdpJvg0cg==" }
  @{ Rid = "linux-arm64"; Pkg = "typescript-linux-arm64";  Exe = "tsc";     Integrity = "sha512-zq0kYEeJC23DfgGqh8muxOJEAhNxbWpsHpjz1iSex7sO7mX5tGZsLPmIGQO7IkJPQYNLxSQRX4FHpvH094uT1w==" }
  @{ Rid = "osx-x64";     Pkg = "typescript-darwin-x64";   Exe = "tsc";     Integrity = "sha512-M6lYqP/RRk/R7qhC1/1w529Ta9j+xPmPC07VVqJffPRDcSeV6gapFu3z6kpjv8pt5D3ukjjonG7OZ+6laa4A9Q==" }
  @{ Rid = "osx-arm64";   Pkg = "typescript-darwin-arm64"; Exe = "tsc";     Integrity = "sha512-ROVgh8dtipoZEPF/9iT0KXjmSYYqEvJkE0lZ04hCOXuJM7aaZk/cqorkjTTxTg5flNNmgTkinIMKLso7xsqQAA==" }
)

function Get-SriSha512 {
  param([Parameter(Mandatory)][string]$FilePath)
  $sha = [System.Security.Cryptography.SHA512]::Create()
  try {
    $stream = [System.IO.File]::OpenRead($FilePath)
    try {
      $hash = $sha.ComputeHash($stream)
    } finally {
      $stream.Dispose()
    }
    return "sha512-" + [Convert]::ToBase64String($hash)
  } finally {
    $sha.Dispose()
  }
}

function Assert-Integrity {
  param(
    [Parameter(Mandatory)][string]$Name,
    [Parameter(Mandatory)][string]$FilePath,
    [Parameter(Mandatory)][string]$Expected
  )
  $actual = Get-SriSha512 -FilePath $FilePath
  if ($actual -ne $Expected) {
    throw "Integrity mismatch for $Name. Expected '$Expected', got '$actual'."
  }
  Write-Host "[OK] $Name ($actual)"
}

$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("tstether-tools-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempDir, $OutputRoot, $LicensesRoot -Force | Out-Null

try {
  # Fetch esbuild MIT license (not included in @esbuild/* npm tarballs).
  $esbuildLicTemp = Join-Path $tempDir "LICENSE-esbuild.txt"
  Write-Host "Fetching $EsbuildLicenseUrl ..."
  Invoke-WebRequest -Uri $EsbuildLicenseUrl -OutFile $esbuildLicTemp -UseBasicParsing
  Assert-Integrity -Name "esbuild@$EsbuildVersion LICENSE.md" -FilePath $esbuildLicTemp -Expected $EsbuildLicenseIntegrity
  Copy-Item -Path $esbuildLicTemp -Destination (Join-Path $LicensesRoot "LICENSE-esbuild.txt") -Force

  foreach ($target in $EsbuildTargets) {
    $url = "https://registry.npmjs.org/@esbuild/$($target.Pkg)/-/$($target.Pkg)-$EsbuildVersion.tgz"
    $tgzPath = Join-Path $tempDir "esbuild-$($target.Pkg)-$EsbuildVersion.tgz"
    $destDir = Join-Path $OutputRoot $target.Rid
    $destExe = Join-Path $destDir $target.Exe

    Write-Host "Fetching $url ..."
    Invoke-WebRequest -Uri $url -OutFile $tgzPath -UseBasicParsing
    Assert-Integrity -Name "@esbuild/$($target.Pkg)@$EsbuildVersion" -FilePath $tgzPath -Expected $target.Integrity

    $extractDir = Join-Path $tempDir "esbuild-$($target.Rid)"
    New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
    & tar -xzf $tgzPath -C $extractDir
    if ($LASTEXITCODE -ne 0) {
      throw "Failed to extract $tgzPath (exit code $LASTEXITCODE)."
    }

    New-Item -ItemType Directory -Path $destDir -Force | Out-Null
    Copy-Item -Path (Join-Path $extractDir $target.ArchivePath) -Destination $destExe -Force
    Write-Host "  -> placed $destExe"
  }

  if ($IncludeTsc) {
    $copiedTsLicenses = $false
    foreach ($target in $TscTargets) {
      $url = "https://registry.npmjs.org/@typescript/$($target.Pkg)/-/$($target.Pkg)-$TscVersion.tgz"
      $tgzPath = Join-Path $tempDir "$($target.Pkg)-$TscVersion.tgz"
      $destDir = Join-Path $OutputRoot $target.Rid

      Write-Host "Fetching $url ..."
      Invoke-WebRequest -Uri $url -OutFile $tgzPath -UseBasicParsing
      Assert-Integrity -Name "@typescript/$($target.Pkg)@$TscVersion" -FilePath $tgzPath -Expected $target.Integrity

      $extractDir = Join-Path $tempDir "tsc-$($target.Rid)"
      New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
      & tar -xzf $tgzPath -C $extractDir
      if ($LASTEXITCODE -ne 0) {
        throw "Failed to extract $tgzPath (exit code $LASTEXITCODE)."
      }

      $pkgDir = Join-Path $extractDir "package"
      $pkgLibDir = Join-Path $pkgDir "lib"
      New-Item -ItemType Directory -Path $destDir -Force | Out-Null

      # Copy native tsc binary, optional signature file, and all lib*.d.ts files
      # directly alongside tsc[.exe] (required by tsc 7.1.2 bundled lib lookup).
      Copy-Item -Path (Join-Path $pkgLibDir $target.Exe) -Destination (Join-Path $destDir $target.Exe) -Force
      $sigPath = Join-Path $pkgLibDir "tsc.sig"
      if (Test-Path $sigPath) {
        Copy-Item -Path $sigPath -Destination (Join-Path $destDir "tsc.sig") -Force
      }
      $dtsFiles = Get-ChildItem -Path $pkgLibDir -Filter "lib*.d.ts" -File
      if ($dtsFiles.Count -eq 0) {
        throw "No lib*.d.ts files found in $pkgLibDir for @typescript/$($target.Pkg)@$TscVersion."
      }
      foreach ($dts in $dtsFiles) {
        Copy-Item -Path $dts.FullName -Destination (Join-Path $destDir $dts.Name) -Force
      }
      Write-Host "  -> placed $(Join-Path $destDir $target.Exe) + $($dtsFiles.Count) lib*.d.ts files"

      if (-not $copiedTsLicenses) {
        $licSrc = Join-Path $pkgDir "LICENSE"
        if (Test-Path $licSrc) {
          Copy-Item -Path $licSrc -Destination (Join-Path $LicensesRoot "LICENSE-typescript.txt") -Force
        }
        $noticeSrc = Join-Path $pkgDir "NOTICE.txt"
        if (Test-Path $noticeSrc) {
          Copy-Item -Path $noticeSrc -Destination (Join-Path $LicensesRoot "NOTICE-typescript.txt") -Force
        }
        $copiedTsLicenses = $true
      }
    }
  }
} finally {
  if (Test-Path $tempDir) {
    Remove-Item -Path $tempDir -Recurse -Force -ErrorAction SilentlyContinue
  }
}
