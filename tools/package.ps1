<#
.SYNOPSIS
    Build the LlmDwg.bundle AutoCAD plug-in package, and optionally install it.

.DESCRIPTION
    A .bundle folder under ApplicationPlugins is how AutoCAD loads a plug-in
    without NETLOAD: it reads PackageContents.xml at startup and loads the
    assembly itself. That also means the add-in survives an AutoCAD restart,
    which NETLOAD does not.

    Installing writes to the per-user plug-in folder
    (%APPDATA%\Autodesk\ApplicationPlugins), so it needs no elevation and
    affects only the current user.

.EXAMPLE
    pwsh tools/package.ps1                      # build the bundle under dist/
    pwsh tools/package.ps1 -Install             # build and install for this user
    pwsh tools/package.ps1 -Uninstall           # remove the installed bundle
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$AcadDir = 'C:\Program Files\Autodesk\AutoCAD 2024\',
    [switch]$Install,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$bundleName = 'LlmDwg.bundle'
$installRoot = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins'
$installed = Join-Path $installRoot $bundleName

# ── Uninstall ───────────────────────────────────────────────────────────────
if ($Uninstall) {
    if (Test-Path $installed) {
        Remove-Item $installed -Recurse -Force
        Write-Host "제거했습니다: $installed" -ForegroundColor Green
    }
    else {
        Write-Host "설치되어 있지 않습니다: $installed" -ForegroundColor Yellow
    }
    return
}

# ── Build ───────────────────────────────────────────────────────────────────
Write-Host '── building ────────────────────────────────' -ForegroundColor Cyan
dotnet build (Join-Path $repo 'src\LlmDwg\LlmDwg.csproj') `
    -c $Configuration -p:AcadDir="$AcadDir" -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$binDir = Join-Path $repo "src\LlmDwg\bin\$Configuration\net48"
if (-not (Test-Path (Join-Path $binDir 'LlmDwg.dll'))) {
    throw "build output not found under $binDir"
}

# ── Lay out the bundle ──────────────────────────────────────────────────────
$dist = Join-Path $repo 'dist'
$bundle = Join-Path $dist $bundleName
$contents = Join-Path $bundle 'Contents'

if (Test-Path $bundle) { Remove-Item $bundle -Recurse -Force }
New-Item -ItemType Directory -Force -Path $contents | Out-Null

# Only our own assemblies and the template library. AutoCAD's own DLLs are
# referenced with Private=false precisely so they never end up here — a second
# copy in the AppDomain breaks every cast across the boundary.
Copy-Item (Join-Path $binDir 'LlmDwg.dll') $contents
Copy-Item (Join-Path $binDir 'LlmDwg.Core.dll') $contents
if (Test-Path (Join-Path $binDir 'templates')) {
    Copy-Item (Join-Path $binDir 'templates') $contents -Recurse
}

$version = (Get-Item (Join-Path $binDir 'LlmDwg.dll')).VersionInfo.FileVersion
if (-not $version) { $version = '1.0.0.0' }

# Shape copied from a bundle AutoCAD itself ships (AcVBA2024.Bundle). Three
# details there are easy to omit and quietly stop the bundle loading:
# RuntimeRequirements at the package level as well as the component level,
# Platform spelled "AutoCAD|AutoCAD*", and SupportPath on the component.
#
# SeriesMin/Max pin the releases this build is valid for: the managed API is
# .NETFramework on R24, and AutoCAD 2025 (R25.0) moved to .NET 8, so this
# assembly must not be offered to it.
@"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0"
                    ProductCode="{8E2B1C4A-5D3F-4A17-9C68-2B7E4F1A9D30}"
                    Name="llmdwg"
                    Description="자연어로 요청하면 메타스크립트로 도면 객체를 작도합니다"
                    Author="llmdwg"
                    AppVersion="$version"
                    FriendlyVersion="$version"
                    AutodeskProduct="AutoCAD"
                    ProductType="Application">
  <CompanyDetails Name="llmdwg" />
  <RuntimeRequirements OS="Win64"
                       Platform="AutoCAD|AutoCAD*"
                       SeriesMin="R24.0"
                       SeriesMax="R24.3" />
  <Components Description="llmdwg">
    <RuntimeRequirements SupportPath="./Contents/"
                         OS="Win64"
                         Platform="AutoCAD|AutoCAD*"
                         SeriesMin="R24.0"
                         SeriesMax="R24.3" />
    <ComponentEntry AppName="llmdwg"
                    Version="$version"
                    ModuleName="./Contents/LlmDwg.dll"
                    AppDescription="llmdwg"
                    LoadOnAutoCADStartup="True" />
  </Components>
</ApplicationPackage>
"@ | Set-Content -Path (Join-Path $bundle 'PackageContents.xml') -Encoding UTF8

# ── Validate ────────────────────────────────────────────────────────────────
# accoreconsole does not load ApplicationPlugins at all — verified against a
# bundle already known to work in full AutoCAD — so the only headless check
# available is of the manifest itself. A bundle AutoCAD rejects fails silently:
# no error, the commands simply do not exist. These are the mistakes that cause
# that.
$manifestPath = Join-Path $bundle 'PackageContents.xml'
$manifest = [xml](Get-Content $manifestPath -Raw)
$package = $manifest.ApplicationPackage
$problems = @()

if (-not $package) { $problems += 'root element is not ApplicationPackage' }
if (-not $package.ProductCode -match '^\{[0-9A-Fa-f-]{36}\}$') {
    $problems += "ProductCode must be a braced GUID, got '$($package.ProductCode)'"
}
if (-not $package.RuntimeRequirements) {
    $problems += 'no package-level RuntimeRequirements (AutoCAD skips the bundle)'
}

$entry = $package.Components.ComponentEntry
if (-not $entry) {
    $problems += 'no ComponentEntry'
}
else {
    $module = $entry.ModuleName -replace '^\./', ''
    if (-not (Test-Path (Join-Path $bundle $module))) {
        $problems += "ModuleName points at a file that is not in the bundle: $($entry.ModuleName)"
    }
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    throw 'PackageContents.xml is not valid'
}

Write-Host "번들 생성: $bundle" -ForegroundColor Green
Get-ChildItem $bundle -Recurse -File |
    ForEach-Object { Write-Host "  $($_.FullName.Substring($bundle.Length + 1))" }

# ── Install ─────────────────────────────────────────────────────────────────
if ($Install) {
    # Clear the old payload file by file, then copy over the top — rather than
    # removing the bundle folder and recreating it.
    #
    # Autodesk's own AdskAccess services hold directory handles under
    # ApplicationPlugins, so removing the folder fails with "being used by
    # another process". Deleting a *file* is not blocked by a handle on the
    # directory containing it, which is what makes this work. The old
    # delete-then-copy did the delete depth-first and then threw, leaving the
    # user with a gutted bundle: the plug-in was uninstalled and not replaced,
    # and the only clue was an error naming a folder rather than the add-in.
    if (Test-Path $installed) {
        Get-ChildItem $installed -Recurse -File | Remove-Item -Force
    }

    New-Item -ItemType Directory -Force -Path $installed | Out-Null
    Copy-Item (Join-Path $bundle '*') $installed -Recurse -Force

    Write-Host "설치했습니다: $installed" -ForegroundColor Green
    Write-Host 'AutoCAD를 다시 시작하면 자동으로 로드됩니다. LLMDWG 로 팔레트를 여세요.'
    Write-Host '자동 로드는 AutoCAD 본체에서만 확인할 수 있습니다 — accoreconsole은 번들을 읽지 않습니다.' -ForegroundColor Yellow
}
else {
    Write-Host ''
    Write-Host "설치하려면:   pwsh tools/package.ps1 -Install"
    Write-Host "제거하려면:   pwsh tools/package.ps1 -Uninstall"
}
