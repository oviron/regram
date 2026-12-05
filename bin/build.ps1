<#
.SYNOPSIS
    Standard build wrapper for Regram (Telegram.Modern.slnx) using bin/slot.ps1.
.DESCRIPTION
    1. Ensures the isolated Regram toolchain (_tools\env.ps1) is active.
    2. Acquires the `build` mutex slot (unless -NoSlot is passed).
    3. Prebuilds Libraries\nova-safe outside MSBuild's UWP LIB environment so cargo
       host build-scripts link against desktop CRT instead of UWP store\msvcrt.lib.
    4. Builds native C++/WinRT projects first, then Telegram_Modern, avoiding parallel
       ProjectReference contention on shared obj/tlog/pdb files.
.EXAMPLE
    .\bin\build.ps1
    .\bin\build.ps1 -Configuration Release -Platform x64
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [ValidateSet('x64', 'ARM64')]
    [string]$Platform = 'x64',

    [switch]$SkipNatives,
    [switch]$NoSlot
)

$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path $PSScriptRoot -Parent
$EnvScript = 'D:\dev\regram-workspace\_tools\env.ps1'

if ((-not (Get-Command MSBuild.exe -ErrorAction SilentlyContinue)) -or (-not (Get-Command cargo -ErrorAction SilentlyContinue))) {
    if (Test-Path $EnvScript) {
        . $EnvScript -Quiet
    }
}

if (-not $NoSlot) {
    $slotScript = Join-Path $PSScriptRoot 'slot.ps1'
    $pwshExe = if (Get-Command pwsh -ErrorAction SilentlyContinue) { (Get-Command pwsh).Source } else { 'powershell' }
    $forward = @($pwshExe, '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Configuration', $Configuration, '-Platform', $Platform, '-NoSlot')
    if ($SkipNatives) {
        $forward += '-SkipNatives'
    }
    & $slotScript build -- @forward
    exit $LASTEXITCODE
}

$solution = Join-Path $RepoRoot 'Telegram.Modern.slnx'
$novaRoot = Join-Path $RepoRoot 'Libraries\nova-safe'
$novaTarget = if ($Platform -eq 'ARM64') { 'aarch64-pc-windows-msvc' } else { 'x86_64-pc-windows-msvc' }
$novaLib = Join-Path $novaRoot "target\$novaTarget\release\nova_embed_ffi.lib"

if (-not (Test-Path $novaLib)) {
    Write-Host "==> Prebuilding nova-safe ($novaTarget) with desktop CRT ..." -ForegroundColor Cyan
    $prevLib = $env:LIB
    $prevInclude = $env:INCLUDE
    try {
        Remove-Item Env:\LIB -ErrorAction SilentlyContinue
        Remove-Item Env:\INCLUDE -ErrorAction SilentlyContinue
        Push-Location $novaRoot
        try {
            & rustup target add $novaTarget
            if ($LASTEXITCODE -ne 0) { throw "rustup target add $novaTarget failed with exit code $LASTEXITCODE" }
            & cargo rustc --release --locked --package nova_embed_ffi --lib --crate-type staticlib --target $novaTarget --target-dir (Join-Path $novaRoot 'target')
            if ($LASTEXITCODE -ne 0) { throw "cargo build for nova-safe failed with exit code $LASTEXITCODE" }
        } finally {
            Pop-Location
        }
    } finally {
        if ($null -ne $prevLib) { $env:LIB = $prevLib }
        if ($null -ne $prevInclude) { $env:INCLUDE = $prevInclude }
    }
}

$common = @(
    '-restore',
    "-p:Configuration=$Configuration",
    "-p:Platform=$Platform",
    '-p:RestorePackagesConfig=true',
    '-nologo',
    '-verbosity:minimal',
    '-m'
)

if (-not $SkipNatives) {
    Write-Host "==> Building native components ($Configuration|$Platform) ..." -ForegroundColor Cyan
    & MSBuild.exe $solution '-target:Telegram_Native;Telegram_Native_Calls;Telegram_Native_Widgets' @common
    if ($LASTEXITCODE -ne 0) {
        throw "Native components build failed with exit code $LASTEXITCODE"
    }
}

Write-Host "==> Building Telegram_Modern ($Configuration|$Platform) ..." -ForegroundColor Cyan
& MSBuild.exe $solution '-target:Telegram_Modern' @common
if ($LASTEXITCODE -ne 0) {
    throw "Telegram_Modern build failed with exit code $LASTEXITCODE"
}

Write-Host "==> Build succeeded ($Configuration|$Platform)." -ForegroundColor Green
