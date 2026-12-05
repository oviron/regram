<#
.SYNOPSIS
    Windows Named-Mutex semaphore for the Regram local pipeline (replaces macOS lockf).
.DESCRIPTION
    Serialises resource-heavy operations across concurrent worker worktrees:
      build / heavy / merge / ui -> 1 slot
      test                       -> 2 slots
.EXAMPLE
    .\bin\slot.ps1 build -- MSBuild.exe Telegram.Modern.slnx -p:Configuration=Debug -p:Platform=x64
#>
$ErrorActionPreference = 'Stop'

if ($args.Count -lt 3) {
    [Console]::Error.WriteLine('Usage: slot.ps1 <build|heavy|merge|test|ui> -- <command> [args...]')
    exit 2
}

$kind = $args[0]
$rawArgs = if ($args[1] -eq '--') {
    @($args[2..($args.Count - 1)])
} else {
    @($args[1..($args.Count - 1)])
}

# PowerShell splits unquoted `-p:Foo=Bar` passed to a .ps1 into `-p:` + `Foo=Bar`.
$cmdArgs = [System.Collections.Generic.List[string]]::new()
for ($idx = 0; $idx -lt $rawArgs.Count; $idx++) {
    $tok = [string]$rawArgs[$idx]
    if ($tok -match '^-[A-Za-z0-9_]+:$' -and ($idx + 1) -lt $rawArgs.Count) {
        $cmdArgs.Add($tok + [string]$rawArgs[$idx + 1])
        $idx++
    } else {
        $cmdArgs.Add($tok)
    }
}

switch ($kind) {
    'build' { $slots = 1 }
    'heavy' { $slots = 1 }
    'merge' { $slots = 1 }
    'ui'    { $slots = 1 }
    'test'  { $slots = 2 }
    default {
        [Console]::Error.WriteLine("Unknown slot kind: $kind (expected build, heavy, merge, test, ui)")
        exit 2
    }
}

$repoRoot = Split-Path $PSScriptRoot -Parent
$lockDir = if ($env:PIPELINE_LOCKS) { $env:PIPELINE_LOCKS } else { Join-Path $repoRoot '.pipeline\locks' }
New-Item -ItemType Directory -Force -Path $lockDir | Out-Null

# Include a deterministic hash of the repo root so unrelated clones do not collide.
$sha = [System.Security.Cryptography.SHA256]::Create()
$rootBytes = [System.Text.Encoding]::UTF8.GetBytes($repoRoot.ToLowerInvariant())
$rootTag = ([System.BitConverter]::ToString($sha.ComputeHash($rootBytes)).Replace('-', '').Substring(0, 8))
$sha.Dispose()

$mutex = $null
$acquired = $false
$chosenIdx = 1

try {
    for ($i = 1; $i -le $slots; $i++) {
        $candidate = [System.Threading.Mutex]::new($false, "Local\RegramSlot_${rootTag}_${kind}_${i}")
        try {
            if ($candidate.WaitOne(0)) {
                $mutex = $candidate
                $acquired = $true
                $chosenIdx = $i
                break
            } else {
                $candidate.Dispose()
            }
        } catch [System.Threading.AbandonedMutexException] {
            $mutex = $candidate
            $acquired = $true
            $chosenIdx = $i
            break
        }
    }

    if (-not $acquired) {
        $chosenIdx = ($PID % $slots) + 1
        $mutex = [System.Threading.Mutex]::new($false, "Local\RegramSlot_${rootTag}_${kind}_${chosenIdx}")
        try {
            $acquired = $mutex.WaitOne([TimeSpan]::FromSeconds(600))
        } catch [System.Threading.AbandonedMutexException] {
            $acquired = $true
        }
        if (-not $acquired) {
            [Console]::Error.WriteLine("Timed out after 600s waiting for slot $kind.$chosenIdx")
            exit 124
        }
    }

    $stampFile = Join-Path $lockDir "${kind}.${chosenIdx}.holder"
    Set-Content -Path $stampFile -Value ("pid={0} started={1:o} cmd={2}" -f $PID, [DateTimeOffset]::UtcNow, ($cmdArgs -join ' ')) -ErrorAction SilentlyContinue

    $exe = $cmdArgs[0]
    $rest = if ($cmdArgs.Count -gt 1) { @($cmdArgs[1..($cmdArgs.Count - 1)]) } else { @() }

    & $exe @rest
    $code = if ($null -eq $LASTEXITCODE) { 0 } else { $LASTEXITCODE }
    exit $code
} finally {
    if ($acquired -and $mutex) {
        $stampFile = Join-Path $lockDir "${kind}.${chosenIdx}.holder"
        Remove-Item -Path $stampFile -Force -ErrorAction SilentlyContinue
        try { $mutex.ReleaseMutex() } catch {}
        $mutex.Dispose()
    }
}
