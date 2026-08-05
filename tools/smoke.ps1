<#
.SYNOPSIS
    Headless end-to-end check: build, NETLOAD into AutoCAD, parse a script.

.DESCRIPTION
    Verifies the one thing unit tests cannot — that LlmDwg.Core, a
    netstandard2.0 assembly, loads and runs inside AutoCAD's .NET Framework
    AppDomain. Runs under accoreconsole.exe, so no AutoCAD window opens and it
    is safe to wire into CI.

    Exits non-zero when the add-in fails to load, the script fails to parse, or
    the entity count does not match what the parser produces outside AutoCAD.

.EXAMPLE
    pwsh tools/smoke.ps1
    pwsh tools/smoke.ps1 -AcadDir "C:\Program Files\Autodesk\AutoCAD 2025\"
#>
[CmdletBinding()]
param(
    [string]$AcadDir = 'C:\Program Files\Autodesk\AutoCAD 2024\',
    [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

$console = Join-Path $AcadDir 'accoreconsole.exe'
if (-not (Test-Path $console)) {
    throw "accoreconsole.exe not found under '$AcadDir'. Pass -AcadDir."
}

# ── Build ───────────────────────────────────────────────────────────────────
Write-Host '── building ────────────────────────────────' -ForegroundColor Cyan
dotnet build (Join-Path $repo 'src\LlmDwg\LlmDwg.csproj') -c $Configuration -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

$addin = Join-Path $repo "src\LlmDwg\bin\$Configuration\net48\LlmDwg.dll"
if (-not (Test-Path $addin)) { throw "add-in not found at $addin" }

# ── Fixtures ────────────────────────────────────────────────────────────────
$work = Join-Path ([System.IO.Path]::GetTempPath()) "llmdwg-smoke-$PID"
New-Item -ItemType Directory -Force -Path $work | Out-Null
try {
    # accoreconsole needs a drawing to open; any template will do.
    $seed = Get-ChildItem $AcadDir -Filter '*.dwt' -Recurse -ErrorAction SilentlyContinue |
            Select-Object -First 1
    if (-not $seed) { throw "no .dwt template found under '$AcadDir' to seed the session" }

    $dwg = Join-Path $work 'smoke.dwg'
    Copy-Item $seed.FullName $dwg -Force

    # Insertion-point picking is switched off for the run: there is no cursor to
    # pick with, and the setting persists, so leaving it to whatever the user
    # last chose would make the entity counts below non-deterministic. It is
    # restored at the end.
    $settingsFile = Join-Path $env:APPDATA 'llmdwg\settings.txt'
    $savedSettings = if (Test-Path $settingsFile) { Get-Content $settingsFile -Raw } else { $null }

    $fixtures = Join-Path $repo 'tests\LlmDwg.Core.Tests\Fixtures'
    $bmd = Join-Path $fixtures 'BMD.txt'
    $all = Join-Path $fixtures 'AllEntities.txt'
    foreach ($f in @($bmd, $all)) {
        if (-not (Test-Path $f)) { throw "fixture not found: $f" }
    }

    # SECURELOAD 0 permits loading from an arbitrary path; this is a local
    # developer/CI check, and the assembly being loaded is the one just built.
    #
    # Two phases: parse BMD.txt (no database writes), then draw AllEntities.txt,
    # which exercises every entity kind the generator knows how to build.
    #
    # The bare DIMLINEAR after it is a control, not a stray command. Annotation
    # is the drawing's to decide, and the only way to show we honour that is to
    # put a dimension AutoCAD drew itself next to ours and compare what each
    # ended up carrying. verify-dxf.py picks it out by its coordinates, which is
    # why they are far away from anything in the fixture.
    # LLMDWGASK reaches the network and bills the user's OpenRouter account, so
    # it is only exercised when no key is configured — where the whole point is
    # that it must refuse cleanly and say how to set one up. With a key present
    # the check is skipped rather than silently spending money.
    # Every place ApiKey/ProtectedKeyStore looks, or the skip does not skip:
    # the palette's [API 키] button writes the DPAPI file, and checking only the
    # plain-text one let a real request through — billed, and drawing an extra
    # entity that threw off the model-space counts below.
    $keyFiles = @('llmdwg\secrets.dat', 'llmdwg\secrets.txt') |
        ForEach-Object { Join-Path $env:APPDATA $_ }
    $hasKey = (-not [string]::IsNullOrWhiteSpace($env:OPENROUTER_API_KEY)) -or
              ($keyFiles | Where-Object { Test-Path $_ }).Count -gt 0
    $askScript = if ($hasKey) { '' } else { "LLMDWGASK`n원 하나" }

    # FILEDIA 0 keeps DXFOUT on the command line instead of opening a dialog.
    $dxf = Join-Path $work 'drawn.dxf'
    $scr = Join-Path $work 'smoke.scr'
    @"
SECURELOAD
0
NETLOAD
$addin
LLMDWGINFO
LLMDWGPLACE
Off
LLMDWGPARSE
$bmd
LLMDWGDRAW
$all
DIMLINEAR
9000,9000
10000,9000
9000,8800
FILEDIA
0
DXFOUT
$dxf
16
LLMDWGTEMPLATES
LLMDWGDRAWT
box-culvert
B=2500 H=2200
LLMDWGMODEL

$askScript
QUIT
N
"@ | Set-Content -Path $scr -Encoding ascii

    # ── Run ─────────────────────────────────────────────────────────────────
    Write-Host '── accoreconsole ───────────────────────────' -ForegroundColor Cyan

    # accoreconsole emits UTF-16LE. Capturing it through a PowerShell pipe
    # decodes it with the console codepage, which survives for ASCII but turns
    # every Korean character into U+FFFD — unrecoverably. Redirect to a file so
    # the raw bytes land intact, then decode them explicitly.
    $log = Join-Path $work 'console.log'
    $proc = Start-Process -FilePath $console -ArgumentList '/i', "`"$dwg`"", '/s', "`"$scr`"" `
        -NoNewWindow -Wait -PassThru -RedirectStandardOutput $log

    $out = [System.IO.File]::ReadAllText($log, [System.Text.Encoding]::Unicode)
    Write-Host $out

    # ── Assertions ──────────────────────────────────────────────────────────
    $failures = @()

    if ($proc.ExitCode -ne 0) {
        $failures += "accoreconsole exited with $($proc.ExitCode)"
    }
    if ($out -notmatch 'llmdwg .* loaded') {
        $failures += 'add-in did not report loading (NETLOAD failed?)'
    }
    # The version printed here comes from typeof(ScriptParser).Assembly, so
    # seeing a number at all proves LlmDwg.Core resolved inside AutoCAD.
    if ($out -notmatch 'script engine\s+\d+\.\d+') {
        $failures += 'LlmDwg.Core did not resolve inside the AutoCAD AppDomain'
    }

    # BMD.txt is the regression baseline shared with LlmDwg.Core.Tests. Asserted
    # against the per-kind breakdown rather than the total: it is a strictly
    # stronger check, and those lines are ASCII whatever the UI language is.
    foreach ($expected in @{ Line = 18; Text = 3; Dimension = 1 }.GetEnumerator()) {
        $pattern = "$($expected.Key)\s+$($expected.Value)\b"
        if ($out -notmatch $pattern) {
            $failures += "BMD.txt: expected $($expected.Value) x $($expected.Key)"
        }
    }

    # The drawing phases. The model-space count either side of each draw is what
    # proves the entities reached the database — a generator that threw every
    # entity away would still print a cheerful summary.
    #
    # Two draws in order: AllEntities.txt (every command in the grammar), then
    # the box-culvert template resized through its #param inputs.
    $deltas = [regex]::Matches($out, '(\d+)\s*->\s*(\d+)') |
        ForEach-Object { [int]$_.Groups[2].Value - [int]$_.Groups[1].Value }

    $expectedDeltas = @(15, 10)
    if ($deltas.Count -ne $expectedDeltas.Count) {
        $failures += "expected $($expectedDeltas.Count) draws, saw $($deltas.Count)"
    }
    else {
        for ($i = 0; $i -lt $expectedDeltas.Count; $i++) {
            if ($deltas[$i] -ne $expectedDeltas[$i]) {
                $failures += "draw $($i + 1): model space grew by $($deltas[$i]), expected $($expectedDeltas[$i])"
            }
        }
    }

    # The template must be found and listed, not just drawable by luck.
    if ($out -notmatch 'box-culvert') {
        $failures += 'LLMDWGTEMPLATES did not list box-culvert'
    }

    if ($out -match '작도 실패' -or $out -match '작도하지 않았습니다') {
        $failures += 'a draw command refused to draw'
    }

    # ── Natural-language entry point ────────────────────────────────────────
    # The palette itself cannot be checked here — accoreconsole has no UI. That
    # its WPF tree builds is covered by LlmDwg.Tests; that it works in AutoCAD
    # needs a human with AutoCAD open.
    foreach ($command in @('LLMDWG ', 'LLMDWGASK', 'LLMDWGREVISE', 'LLMDWGMODEL')) {
        if ($out -notmatch $command) { $failures += "$($command.Trim()) is not registered" }
    }

    # Kept in step with ModelCatalog.DefaultModelId by a test in LlmDwg.Tests,
    # so a change there fails fast rather than drifting from this line.
    if ($out -notmatch [regex]::Escape('deepseek/deepseek-v4-flash')) {
        $failures += 'LLMDWGMODEL did not report the default model'
    }

    if ($hasKey) {
        Write-Host '── SKIPPED: LLMDWGASK not run (an OpenRouter key is configured) ──' -ForegroundColor Yellow
    }
    elseif ($out -notmatch 'OPENROUTER_API_KEY') {
        # No key, so the command must explain how to supply one rather than
        # failing with a stack trace or, worse, appearing to hang.
        $failures += 'LLMDWGASK did not explain how to configure a key'
    }

    # ── Geometry ────────────────────────────────────────────────────────────
    # Entity counts say nothing about whether the geometry is right: a SOLID
    # with its corners in outline order renders as a bowtie and still counts as
    # one entity. Read the exported DXF back and check the numbers.
    $verify = Join-Path $repo 'tools\verify-dxf.py'
    $python = Get-Command python -ErrorAction SilentlyContinue
    if (-not $python) {
        Write-Host '── SKIPPED: geometry check needs python on PATH ──' -ForegroundColor Yellow
    }
    elseif (-not (Test-Path $dxf)) {
        $failures += 'DXFOUT produced no file — geometry could not be checked'
    }
    else {
        Write-Host '── geometry (verify-dxf.py) ────────────────' -ForegroundColor Cyan
        & $python.Source $verify $dxf
        if ($LASTEXITCODE -ne 0) { $failures += 'DXF geometry check failed' }
    }

    if ($failures.Count -gt 0) {
        Write-Host '── FAILED ──────────────────────────────────' -ForegroundColor Red
        $failures | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
        exit 1
    }

    Write-Host '── OK ──────────────────────────────────────' -ForegroundColor Green
    Write-Host '  add-in loaded, LlmDwg.Core ran inside AutoCAD' -ForegroundColor Green
    Write-Host '  BMD.txt parsed to 18 line / 3 text / 1 dim' -ForegroundColor Green
    Write-Host '  AllEntities.txt drew 15 entities into model space' -ForegroundColor Green
    if ($python) { Write-Host '  DXF geometry matches (SOLID Z order, text alignment, donut, arc, polygon)' -ForegroundColor Green }
    Write-Host '  box-culvert template drew 10 entities at B=2500 H=2200' -ForegroundColor Green
    Write-Host '  LLMDWGASK / LLMDWGREVISE / LLMDWGMODEL registered' -ForegroundColor Green
    if (-not $hasKey) { Write-Host '  LLMDWGASK refuses cleanly without a key' -ForegroundColor Green }
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue

    # Put the user's insertion-point preference back the way it was.
    if ($null -ne $savedSettings) {
        Set-Content -Path $settingsFile -Value $savedSettings -NoNewline
    }
    elseif ($settingsFile -and (Test-Path $settingsFile)) {
        Remove-Item $settingsFile -Force -ErrorAction SilentlyContinue
    }
}
