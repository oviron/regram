<#
.SYNOPSIS
    Creates worker git worktrees (.worktrees/w1..wN) and links heavy build caches via NTFS junctions.
.DESCRIPTION
    Because TDLib and vcpkg_installed take >1 hour and multiple gigabytes to build, each worker
    worktree shares the root checkout's vcpkg_installed and Libraries/tdjson/*-uwp folders via
    NTFS directory junctions (mklink /J), and receives a copy of Telegram/Constants.Secret.cs.
#>
[CmdletBinding()]
param(
    [int]$Slots = 3,
    [string]$BaseRef = 'main',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path $PSScriptRoot -Parent
$WorktreesRoot = Join-Path $RepoRoot '.worktrees'
New-Item -ItemType Directory -Force -Path $WorktreesRoot | Out-Null

function Ensure-Junction {
    param([string]$LinkPath, [string]$TargetPath)

    if (-not (Test-Path $TargetPath)) {
        return
    }
    if (Test-Path $LinkPath) {
        $item = Get-Item $LinkPath -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            return
        }
        Write-Warning "Skipping junction $LinkPath because a real directory already exists there."
        return
    }
    $parent = Split-Path $LinkPath -Parent
    New-Item -ItemType Directory -Force -Path $parent | Out-Null
    cmd /c mklink /J "`"$LinkPath`"" "`"$TargetPath`"" | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to create NTFS junction: $LinkPath -> $TargetPath"
    }
}

git -C $RepoRoot config core.hooksPath .githooks

for ($i = 1; $i -le $Slots; $i++) {
    $wtPath = Join-Path $WorktreesRoot "w$i"
    if ((Test-Path $wtPath) -and $Force) {
        git -C $RepoRoot worktree remove --force $wtPath
    }
    if (-not (Test-Path $wtPath)) {
        Write-Host "==> Creating worktree w$i from $BaseRef ..." -ForegroundColor Cyan
        git -C $RepoRoot worktree add --detach $wtPath $BaseRef
        if ($LASTEXITCODE -ne 0) {
            throw "git worktree add failed for $wtPath"
        }
    } else {
        Write-Host "==> Worktree w$i already exists." -ForegroundColor DarkGray
    }

    # Share heavy prebuilt caches via NTFS junctions
    Ensure-Junction (Join-Path $wtPath 'vcpkg_installed') (Join-Path $RepoRoot 'vcpkg_installed')
    foreach ($triplet in @('x64-uwp', 'arm64-uwp', 'x64-windows', 'arm64-windows')) {
        Ensure-Junction (Join-Path $wtPath "Libraries\tdjson\$triplet") (Join-Path $RepoRoot "Libraries\tdjson\$triplet")
    }
    Ensure-Junction (Join-Path $wtPath 'Libraries\wallet-engine') (Join-Path $RepoRoot 'Libraries\wallet-engine')
    Ensure-Junction (Join-Path $wtPath 'Libraries\nova-safe\target') (Join-Path $RepoRoot 'Libraries\nova-safe\target')

    # Copy gitignored Telegram/Constants.Secret.cs if present in root checkout
    $secretSrc = Join-Path $RepoRoot 'Telegram\Constants.Secret.cs'
    $secretDst = Join-Path $wtPath 'Telegram\Constants.Secret.cs'
    if ((Test-Path $secretSrc) -and (-not (Test-Path $secretDst))) {
        Copy-Item -Path $secretSrc -Destination $secretDst
    }
}

git -C $RepoRoot worktree list
