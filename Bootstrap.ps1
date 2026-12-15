<#
.SYNOPSIS
  Does the first-time work a clone needs before Visual Studio can build it.

.DESCRIPTION
  Checks the toolchain, initializes the submodules, finds or clones vcpkg, applies the tdjson patch
  to TDLib, builds TDLib for every requested triplet and, for the windows target, builds our
  Microsoft.ui.xaml.dll, which the WinUI app cannot run without. Each step is skipped when its output
  is already up to date, so running it again after pulling is cheap; -WhatIf shows what it would do
  without doing any of it.

  The vcpkg packages themselves are installed by the TDLib build, into the same per-triplet roots
  Visual Studio uses, so the first build from the IDE finds them ready.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Bootstrap.ps1

.EXAMPLE
  .\Bootstrap.ps1 -Arch x64,ARM64 -Target uwp
#>
[CmdletBinding(SupportsShouldProcess)]
param (
  # x64, ARM64 or both; this machine's architecture by default. A comma-separated string is accepted
  # as well, because powershell.exe -File hands a list over as a single string.
  [string[]]$Arch,
  # uwp is the TDLib Telegram.slnx and Telegram.Modern.slnx take, windows the one Telegram.WinUI.slnx takes.
  [string[]]$Target = @("uwp", "windows"),
  # A clone of our WinUI fork to build XAML from; ..\winui next to this repository by default.
  [string]$WinUIRoot,
  [switch]$SkipTdlib,
  # For whoever builds the fork themselves and points TelegramXaml at it.
  [switch]$SkipWinUI,
  # Rebuilds outputs that are up to date, or that were built outside this script and so carry no stamp.
  [switch]$Force
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 3

# The WinUI app draws text and 3D scenes through a per-element render callback that only this
# build of Microsoft.ui.xaml.dll has, so a commit the app relies on is a bump here.
$WinUIRepository = "https://github.com/UnigramDev/microsoft-ui-xaml.git"
$WinUICommit = "bc4f292a6b2efb18405b6a6856084122ea57a6e2"

$VcpkgRepository = "https://github.com/microsoft/vcpkg.git"

$Root = $PSScriptRoot
$TdlibRoot = Join-Path $Root "Libraries\tdlib"
$TdjsonRoot = Join-Path $Root "Libraries\tdjson"
$WinUIOutputRoot = Join-Path $Root "Libraries\winui"
$StampName = "bootstrap.stamp"

if (-not $WinUIRoot) {
  $WinUIRoot = Join-Path (Split-Path $Root -Parent) "winui"
}
$WinUIRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WinUIRoot)

function Split-List {
  param([string[]]$Values, [string[]]$Known, [string]$What)

  $list = New-Object System.Collections.Generic.List[string]
  foreach ($name in ($Values -split '[,|]')) {
    $trimmed = $name.Trim()
    if (-not $trimmed) {
      continue
    }

    # -eq is case-insensitive, so -Arch arm64 still reaches cmake and the triplet spelled as below.
    $canonical = $Known | Where-Object { $_ -eq $trimmed } | Select-Object -First 1
    if (-not $canonical) {
      throw "Unknown $What '$trimmed'. Expected one or more of $($Known -join ', ')."
    }
    if (-not $list.Contains($canonical)) {
      $list.Add($canonical)
    }
  }
  return ,$list
}

function Write-Step {
  param([string]$Text)
  Write-Host ""
  Write-Host "==> $Text" -ForegroundColor Cyan
}

function Write-Note {
  param([string]$Text)
  Write-Host "    $Text"
}

function Invoke-Native {
  param([string]$FilePath, [string[]]$Arguments)

  & $FilePath @Arguments
  if ($LASTEXITCODE -ne 0) {
    throw "$FilePath $($Arguments -join ' ') exited with code $LASTEXITCODE."
  }
}

# Windows PowerShell turns a native command's redirected stderr into a terminating error under
# ErrorActionPreference Stop, so a probe that is expected to fail has to lower it first.
function Test-Native {
  param([string]$FilePath, [string[]]$Arguments)

  $previous = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    & $FilePath @Arguments 2>&1 | Out-Null
    return $LASTEXITCODE
  } finally {
    $ErrorActionPreference = $previous
  }
}

function Get-NativeOutput {
  param([string]$FilePath, [string[]]$Arguments)

  $previous = $ErrorActionPreference
  $ErrorActionPreference = "Continue"
  try {
    $output = & $FilePath @Arguments 2>$null
    if ($LASTEXITCODE -ne 0) {
      return $null
    }
    return ($output | Out-String).Trim()
  } finally {
    $ErrorActionPreference = $previous
  }
}

# Not Get-FileHash: Windows PowerShell's honours -WhatIf, and returns nothing under it.
function Get-FileSha {
  param([string]$Path)

  $sha = [System.Security.Cryptography.SHA256]::Create()
  $stream = [System.IO.File]::OpenRead($Path)
  try {
    return [System.BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "").ToLowerInvariant()
  } finally {
    $stream.Dispose()
    $sha.Dispose()
  }
}

function Read-Stamp {
  param([string]$Folder)

  $path = Join-Path $Folder $StampName
  if (Test-Path -LiteralPath $path) {
    return ([System.IO.File]::ReadAllText($path)).Trim()
  }
  return $null
}

function Write-Stamp {
  param([string]$Folder, [string]$Value)
  [System.IO.File]::WriteAllText((Join-Path $Folder $StampName), $Value + "`r`n")
}

# Missing, stale, up to date, or present without a stamp. The last is a build made by hand, which is
# kept: rebuilding TDLib costs the better part of an hour, and whoever made it can pass -Force.
function Get-OutputState {
  param([string]$Folder, [string]$File, [string]$Expected)

  if (-not (Test-Path -LiteralPath (Join-Path $Folder $File))) {
    return "missing"
  }
  $stamp = Read-Stamp $Folder
  if ($null -eq $stamp) {
    return "unstamped"
  }
  if ($stamp -ne $Expected) {
    return "stale"
  }
  return "current"
}

# The certificate XAML's init.cmd signs its test packages with. Made here because init.cmd's own
# script makes it through New-SelfSignedCertificate, which leaves it in the user's certificate store;
# one already on disk it keeps.
function New-TestCertificate {
  param([string]$PfxPath)

  $rsa = [System.Security.Cryptography.RSA]::Create(2048)
  try {
    $request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest("CN=WinUITest", $rsa, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $usages = New-Object System.Security.Cryptography.OidCollection
    [void]$usages.Add((New-Object System.Security.Cryptography.Oid "1.3.6.1.5.5.7.3.3"))
    $request.CertificateExtensions.Add((New-Object System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($usages, $false)))
    $request.CertificateExtensions.Add((New-Object System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension($false, $false, 0, $false)))

    $certificate = $request.CreateSelfSigned([DateTimeOffset]::Now.AddDays(-1), [DateTimeOffset]::Now.AddYears(1))
    try {
      [System.IO.File]::WriteAllBytes($PfxPath, $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12))
      [System.IO.File]::WriteAllBytes([System.IO.Path]::ChangeExtension($PfxPath, ".cer"), $certificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    } finally {
      $certificate.Dispose()
    }
  } finally {
    $rsa.Dispose()
  }
}

function Test-ShouldBuild {
  param([string]$Name, [string]$State)

  switch ($State) {
    "current" {
      if ($Force) {
        Write-Note "$Name is up to date; rebuilding it because of -Force."
        return $true
      }
      Write-Note "$Name is up to date."
      return $false
    }
    "unstamped" {
      if ($Force) {
        Write-Note "$Name was built outside this script; rebuilding it because of -Force."
        return $true
      }
      Write-Warning "$Name exists but was built outside this script, so it is kept as it is. Pass -Force to rebuild it."
      return $false
    }
    "stale" {
      Write-Note "$Name is out of date."
      return $true
    }
    default {
      Write-Note "$Name has not been built."
      return $true
    }
  }
}

if (-not $Arch) {
  $Arch = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq "Arm64") { "ARM64" } else { "x64" }
}
$ArchList = Split-List $Arch @("x64", "ARM64") "architecture"
$TargetList = Split-List $Target @("uwp", "windows") "target"

$stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

# ---------------------------------------------------------------------------------------------------
Write-Step "Checking the toolchain"

$missing = New-Object System.Collections.Generic.List[string]

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
  $missing.Add("git, on PATH")
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
$vs = $null
$msbuild = $null
if (Test-Path -LiteralPath $vswhere) {
  $vs = & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
}
if (-not $vs) {
  $missing.Add("Visual Studio 2026 with MSBuild")
} else {
  Write-Note "Visual Studio: $vs"
  $msbuild = Join-Path $vs "MSBuild\Current\Bin\amd64\MSBuild.exe"

  $components = [ordered]@{
    "Microsoft.VisualStudio.Workload.ManagedDesktop"       = ".NET desktop development"
    "Microsoft.VisualStudio.Workload.NativeDesktop"        = "Desktop development with C++"
    "Microsoft.VisualStudio.Workload.Universal"            = "Universal Windows Platform development"
    "Microsoft.VisualStudio.Component.VC.Llvm.Clang"       = "C++ Clang Compiler for Windows (vcpkg builds libyuv with it)"
    "Microsoft.VisualStudio.Component.Windows11SDK.26100"  = "Windows 11 SDK (10.0.26100.0)"
  }
  if ($TargetList.Contains("uwp")) {
    $components["Microsoft.VisualStudio.ComponentGroup.UWP.VC"] = "C++ (v145) Universal Windows Platform tools"
  }
  if ($ArchList.Contains("ARM64")) {
    $components["Microsoft.VisualStudio.Component.VC.Tools.ARM64"] = "MSVC ARM64 build tools"
  }

  # Queried per component and matched against the instance above: vswhere -path fails on some
  # installer versions, and -requires with several ids does not say which one is absent.
  foreach ($id in $components.Keys) {
    $instances = @(& $vswhere -prerelease -products * -requires $id -property installationPath)
    if ($instances -notcontains $vs) {
      $missing.Add("Visual Studio component: $($components[$id]) [$id]")
    }
  }
}

if (-not $SkipTdlib) {
  $cmake = Get-Command cmake -ErrorAction SilentlyContinue
  if (-not $cmake) {
    $missing.Add("CMake 4.4 or later, on PATH")
  } else {
    $line = (& cmake --version | Select-Object -First 1)
    if ($line -match '(\d+\.\d+(\.\d+)?)') {
      # Older versions have no Visual Studio 18 generator and silently fall back to an older toolset.
      if ([version]$Matches[1] -lt [version]"4.4") {
        $missing.Add("CMake 4.4 or later (found $($Matches[1]))")
      }
    }
  }
  if (-not (Get-Command php -ErrorAction SilentlyContinue)) {
    $missing.Add("PHP, with php.exe on PATH (TDLib's code generation runs it)")
  }
}

# Telegram.Rust builds with cargo in every solution.
if (-not (Get-Command rustup -ErrorAction SilentlyContinue) -or -not (Get-Command cargo -ErrorAction SilentlyContinue)) {
  $missing.Add("Rust, through rustup (https://rustup.rs), with cargo on PATH")
}

if ($missing.Count -gt 0) {
  throw "Install these first:`n  - $($missing -join "`n  - ")`nSee Documentation\Build-instructions.md."
}
Write-Note "Everything needed is installed."

# ---------------------------------------------------------------------------------------------------
Write-Step "Initializing submodules"

# Only the ones never checked out. An initialized submodule is left wherever it is: moving it back to
# the recorded commit would discard work in progress, TDLib's included.
$uninitialized = @(& git -C $Root submodule status | Where-Object { $_.StartsWith("-") } | ForEach-Object { ($_.Substring(1) -split '\s+')[1] })
if ($uninitialized.Count -eq 0) {
  Write-Note "All submodules are checked out."
} elseif ($PSCmdlet.ShouldProcess(($uninitialized -join ", "), "git submodule update --init --recursive")) {
  Invoke-Native git (@("-C", $Root, "submodule", "update", "--init", "--recursive", "--") + $uninitialized)
}

# ---------------------------------------------------------------------------------------------------
Write-Step "Finding vcpkg"

# Asked of Directory.Build.props rather than repeated here, so that this finds the same vcpkg the
# build does: an explicit VcpkgRoot, VCPKG_ROOT, ..\vcpkg, then Visual Studio's own component.
function Get-VcpkgRoot {
  $props = Join-Path $Root "Directory.Build.props"
  $stub = Join-Path ([System.IO.Path]::GetTempPath()) "bootstrap-vcpkg-root-$PID.proj"
  Set-Content -LiteralPath $stub -Value "<Project><Import Project=`"$props`" /></Project>" -WhatIf:$false
  try {
    $json = & $msbuild $stub -nologo "-p:TelegramUsesVcpkg=true" "-p:Platform=x64" "-getProperty:VcpkgRoot" | Out-String
    if ($LASTEXITCODE -ne 0) {
      throw "MSBuild could not evaluate Directory.Build.props: $json"
    }
  } finally {
    Remove-Item -LiteralPath $stub -Force -ErrorAction SilentlyContinue -WhatIf:$false
  }

  # A single -getProperty prints the bare value, not JSON.
  $value = $json.Trim()
  if ($value) {
    return $value.TrimEnd('\')
  }
  return $null
}

$vcpkgRoot = Get-VcpkgRoot
if (-not $vcpkgRoot) {
  $vcpkgRoot = Join-Path (Split-Path $Root -Parent) "vcpkg"
  Write-Note "No vcpkg found; cloning one to $vcpkgRoot."
  # A full clone: manifest mode checks every port out of vcpkg's history, which --depth would cut.
  if ($PSCmdlet.ShouldProcess($vcpkgRoot, "git clone $VcpkgRepository")) {
    Invoke-Native git @("clone", $VcpkgRepository, $vcpkgRoot)
  }
} else {
  Write-Note "vcpkg: $vcpkgRoot"
}

if (Test-Path -LiteralPath (Join-Path $vcpkgRoot ".git")) {
  $manifest = [System.IO.File]::ReadAllText((Join-Path $Root "vcpkg.json"))
  if ($manifest -match '"builtin-baseline"\s*:\s*"([0-9a-f]{40})"') {
    $baseline = $Matches[1]
    # vcpkg reads its version database from the working tree, so a checkout older than the pin
    # fails much later with "no version database entry". Exit code 1 alone means "not an ancestor".
    if ((Test-Native git @("-C", $vcpkgRoot, "merge-base", "--is-ancestor", $baseline, "HEAD")) -eq 1) {
      throw "The vcpkg checkout at $vcpkgRoot is older than the commit pinned in vcpkg.json. Update it:`n  git -C `"$vcpkgRoot`" fetch`n  git -C `"$vcpkgRoot`" checkout $baseline`n  `"$vcpkgRoot\bootstrap-vcpkg.bat`""
    }
  }

  if (-not (Test-Path -LiteralPath (Join-Path $vcpkgRoot "vcpkg.exe"))) {
    if ($PSCmdlet.ShouldProcess($vcpkgRoot, "bootstrap-vcpkg.bat")) {
      Invoke-Native (Join-Path $vcpkgRoot "bootstrap-vcpkg.bat") @("-disableMetrics")
    }
  }
}

# ---------------------------------------------------------------------------------------------------
if (-not $SkipTdlib) {
  Write-Step "Patching TDLib"

  # Applied as LF: git matches a patch against the normalized form of a text file, whatever the
  # working tree's line endings, whereas a CRLF copy only applies to a CRLF checkout.
  $patchSource = Join-Path $TdjsonRoot "tdjson.patch"
  $patch = Join-Path ([System.IO.Path]::GetTempPath()) "bootstrap-tdjson-$PID.patch"
  $text = [System.IO.File]::ReadAllText($patchSource).Replace("`r`n", "`n")
  [System.IO.File]::WriteAllText($patch, $text, (New-Object System.Text.UTF8Encoding $false))

  try {
    $tdlibHead = Get-NativeOutput git @("-C", $TdlibRoot, "rev-parse", "HEAD")
    if ((Test-Native git @("-C", $TdlibRoot, "apply", "--reverse", "--check", $patch)) -eq 0) {
      Write-Note "Already applied."
    } elseif ((Test-Native git @("-C", $TdlibRoot, "apply", "--check", $patch)) -eq 0) {
      if ($PSCmdlet.ShouldProcess($TdlibRoot, "git apply tdjson.patch")) {
        Invoke-Native git @("-C", $TdlibRoot, "apply", $patch)
        Write-Note "Applied to $tdlibHead."
      }
    } else {
      throw "Libraries\tdjson\tdjson.patch does not apply to Libraries\tdlib at $tdlibHead. Either TDLib has moved past what the patch was written against, or its working tree has conflicting changes; see git -C Libraries\tdlib status."
    }
  } finally {
    Remove-Item -LiteralPath $patch -Force -ErrorAction SilentlyContinue -WhatIf:$false
  }

  # -------------------------------------------------------------------------------------------------
  Write-Step "Building TDLib"

  # Everything that changes tdjson.dll: the TDLib commit, its working tree (the patch and any local
  # edits), the zlib vcpkg.json resolves, the BoringSSL in webrtc.lib, and the flags build.ps1 passes.
  $diff = Join-Path ([System.IO.Path]::GetTempPath()) "bootstrap-tdlib-$PID.diff"
  try {
    Invoke-Native git @("-C", $TdlibRoot, "diff", "HEAD", "--binary", "--output=$diff")
    $tdlibStamp = @(
      "tdlib=$(Get-NativeOutput git @("-C", $TdlibRoot, "rev-parse", "HEAD"))",
      "worktree=$(Get-FileSha $diff)",
      "vcpkg.json=$(Get-FileSha (Join-Path $Root "vcpkg.json"))",
      "webrtc=$(Get-FileSha (Join-Path $Root "Libraries\vcpkg-ports\webrtc\portfile.cmake"))",
      "build.ps1=$(Get-FileSha (Join-Path $TdjsonRoot "build.ps1"))"
    ) -join "`r`n"
  } finally {
    Remove-Item -LiteralPath $diff -Force -ErrorAction SilentlyContinue -WhatIf:$false
  }

  foreach ($t in $TargetList) {
    $needed = New-Object System.Collections.Generic.List[string]
    foreach ($a in $ArchList) {
      $triplet = "$($a.ToLowerInvariant())-$t"
      $state = Get-OutputState (Join-Path $TdjsonRoot $triplet) "tdjson.dll" $tdlibStamp
      if (Test-ShouldBuild "tdjson $triplet" $state) {
        $needed.Add($a)
      }
    }

    if ($needed.Count -eq 0) {
      continue
    }

    # Tens of minutes per triplet from cold, most of it vcpkg installing the app's packages into the
    # same roots Visual Studio uses, which is what makes its first build fast.
    if ($PSCmdlet.ShouldProcess("$($needed -join ', ') for $t", "Libraries\tdjson\build.ps1")) {
      # build.ps1 resolves the TDLib and manifest roots relative to its own folder.
      Push-Location $TdjsonRoot
      try {
        & (Join-Path $TdjsonRoot "build.ps1") -arch $needed.ToArray() -target $t
      } finally {
        Pop-Location
      }

      foreach ($a in $needed) {
        Write-Stamp (Join-Path $TdjsonRoot "$($a.ToLowerInvariant())-$t") $tdlibStamp
      }
    }
  }

  # Gitignored and written by build.ps1's export, so a tree whose DLLs were all kept may lack it.
  $schema = Join-Path $TdjsonRoot "td_api.tl"
  if (-not (Test-Path -LiteralPath $schema)) {
    if ($PSCmdlet.ShouldProcess($schema, "Copy the TDLib schema")) {
      Copy-Item -LiteralPath (Join-Path $TdlibRoot "td\generate\scheme\td_api.tl") -Destination $schema
    }
  }
}

# ---------------------------------------------------------------------------------------------------
if ($TargetList.Contains("windows") -and -not $SkipWinUI) {
  Write-Step "Building XAML for WinUI"

  $winuiStamp = "winui=$WinUICommit"

  # init.cmd's flavour, and the folder under BuildOutput\bin its build lands in.
  $flavours = @{ "x64" = @("x64fre", "amd64fre"); "ARM64" = @("arm64fre", "arm64fre") }

  $needed = New-Object System.Collections.Generic.List[string]
  foreach ($a in $ArchList) {
    $state = Get-OutputState (Join-Path $WinUIOutputRoot $a) "Microsoft.ui.xaml.dll" $winuiStamp
    if (Test-ShouldBuild "Microsoft.ui.xaml $a" $state) {
      $needed.Add($a)
    }
  }

  if ($needed.Count -gt 0) {
    if (-not (Test-Path -LiteralPath $WinUIRoot)) {
      if ($PSCmdlet.ShouldProcess($WinUIRoot, "git fetch $WinUIRepository $WinUICommit")) {
        # The one commit: XAML's history is large, and nothing here reads it.
        Invoke-Native git @("init", "--quiet", $WinUIRoot)
        Invoke-Native git @("-C", $WinUIRoot, "remote", "add", "origin", $WinUIRepository)
        Invoke-Native git @("-C", $WinUIRoot, "fetch", "--depth", "1", "origin", $WinUICommit)
        Invoke-Native git @("-C", $WinUIRoot, "-c", "advice.detachedHead=false", "checkout", "--detach", "FETCH_HEAD")
      }
    } else {
      # A clone that already exists is somebody's, so it is never moved, only checked.
      $head = Get-NativeOutput git @("-C", $WinUIRoot, "rev-parse", "HEAD")
      if ($head -ne $WinUICommit) {
        throw "$WinUIRoot is at $head, but this repository builds against $WinUICommit. Check that commit out there, pass -WinUIRoot with another clone, or pass -SkipWinUI and set TelegramXaml to your own build."
      }
      if (Get-NativeOutput git @("-C", $WinUIRoot, "status", "--porcelain", "--untracked-files=no")) {
        Write-Warning "$WinUIRoot has local changes, which go into the build."
      }
      Write-Note "WinUI: $WinUIRoot"
    }

    if ($PSCmdlet.ShouldProcess("$($needed -join ', ')", "init.cmd and Build.cmd mux in $WinUIRoot")) {
      $src = Join-Path $WinUIRoot "src"

      $pfx = Join-Path $src "build\WinUITest.pfx"
      if (-not (Test-Path -LiteralPath $pfx)) {
        New-TestCertificate $pfx
      }

      $initialized = $false
      foreach ($a in $needed) {
        $init = $flavours[$a][0]
        $bin = Join-Path $src "BuildOutput\bin\$($flavours[$a][1])"
        $log = Join-Path $WinUIRoot "bootstrap-$init.log"
        $script = Join-Path ([System.IO.Path]::GetTempPath()) "bootstrap-winui-$PID.cmd"

        $lines = New-Object System.Collections.Generic.List[string]
        $lines.Add("@echo off")
        # init.cmd is called from its own folder, which cmd does not search with this set.
        $lines.Add("set NoDefaultCurrentDirectoryInExePath=")
        # Inherited from PowerShell 7, it stops the Windows PowerShell that init.cmd runs from loading its own modules.
        $lines.Add("set PSModulePath=")
        $lines.Add("cd /d `"$src`"")
        $lines.Add("(")
        # The whole init once - the .NET SDK, the submodules, the restore - and then only its environment.
        # Without PGO: its training data is not public.
        if (-not $initialized) {
          $lines.Add("  call init.cmd $init /notitle || exit /b 1")
        }
        $lines.Add("  call init.cmd $init /envonly /notitle /nopgo || exit /b 1")
        $lines.Add("  .tools\nuget.exe restore eng\RestoreComponentDependencies.csproj -ConfigFile nuget.config -PackagesDirectory packages -Verbosity quiet || exit /b 1")
        if ($a -eq "ARM64") {
          # The per-architecture Windows SDK package, which init.cmd does not restore; without it the link fails on urlmon.lib.
          $lines.Add("  .tools\nuget.exe restore packages.arm64.config -ConfigFile nuget.config -PackagesDirectory packages -Verbosity quiet || exit /b 1")
        }
        $lines.Add("  call Build.cmd mux /m /restore")
        $lines.Add(") > `"$log`" 2>&1")

        [System.IO.File]::WriteAllLines($script, $lines)
        Write-Note "Building $init, logged to $log. From cold this takes a couple of hours."
        try {
          & cmd.exe /d /c $script
          if ($LASTEXITCODE -ne 0) {
            throw "init.cmd or the restore failed for $a; see $log."
          }
        } finally {
          Remove-Item -LiteralPath $script -Force -ErrorAction SilentlyContinue -WhatIf:$false
        }
        $initialized = $true

        # Build.cmd exits 0 when a project fails, so its log is what says whether it built. Matched
        # case-sensitively: MSBuild's "Build FAILED." and "error C2065", not init's "Failed to fetch".
        $text = [System.IO.File]::ReadAllText($log)
        if ($text -cnotmatch 'BUILD SUCCEEDED\.' -or $text -cmatch ': (fatal )?error [A-Z]+\d+|\bFAILED\b') {
          throw "Building XAML for $a failed; see $log."
        }

        # Filled beside the folder and moved into place whole. A .mui left over from another build
        # fails the checksum LoadMUILibrary makes against the DLL, and a DLL without its .mui files
        # passes the app's build; either way the first localized string the app asks for is a fail-fast.
        $folder = Join-Path $WinUIOutputRoot $a
        # Named for the architecture, which keeps it under the x64/ and ARM64/ ignore rules.
        $staging = Join-Path $WinUIOutputRoot "partial\$a"
        if (Test-Path -LiteralPath $staging) {
          Remove-Item -LiteralPath $staging -Recurse -Force
        }
        New-Item -ItemType Directory -Force -Path $staging | Out-Null

        $product = Join-Path $bin "Product"
        Copy-Item -LiteralPath (Join-Path $product "Microsoft.ui.xaml.dll") -Destination $staging
        Copy-Item -LiteralPath (Join-Path $bin "Symbols\Product\Microsoft.ui.xaml.pdb") -Destination $staging
        foreach ($language in Get-ChildItem -LiteralPath $product -Directory) {
          $mui = Join-Path $language.FullName "Microsoft.ui.xaml.dll.mui"
          if (Test-Path -LiteralPath $mui) {
            $languageFolder = Join-Path $staging $language.Name
            New-Item -ItemType Directory -Force -Path $languageFolder | Out-Null
            Copy-Item -LiteralPath $mui -Destination $languageFolder
          }
        }
        Write-Stamp $staging $winuiStamp

        if (Test-Path -LiteralPath $folder) {
          Remove-Item -LiteralPath $folder -Recurse -Force
        }
        Move-Item -LiteralPath $staging -Destination $folder
        Remove-Item -LiteralPath (Split-Path $staging -Parent) -Force -ErrorAction SilentlyContinue
      }
    }
  }
}

# ---------------------------------------------------------------------------------------------------
Write-Step "Done in $([int]$stopwatch.Elapsed.TotalMinutes) min"

if (-not (Test-Path -LiteralPath (Join-Path $Root "Telegram\Constants.Secret.cs"))) {
  Write-Warning "Telegram\Constants.Secret.cs is missing, and nothing compiles without it. Create it with your api_id and api_hash from https://my.telegram.org/apps, as Documentation\Build-instructions.md shows."
}

if ($TargetList.Contains("windows") -and $SkipWinUI) {
  Write-Note "XAML for WinUI was skipped: set TelegramXaml to your own build of it, or Telegram.WinUI.slnx fails to build."
}

Write-Note "Open Telegram.slnx for the UWP app, or Telegram.WinUI.slnx for the WinUI one, and build."
