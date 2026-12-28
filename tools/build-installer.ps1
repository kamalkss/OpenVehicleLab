<#
.SYNOPSIS
  Builds the one setup program a car owner downloads: OpenVehicleLab-Setup-<version>.exe.

.DESCRIPTION
  Publishes the car build of the app and the read-only AI connection with their own copy of .NET (win-x64), checks
  the files, and packs them with Inno Setup 6.7.3 (tools/installer/OpenVehicleLab.iss). Writes the .exe and its
  SHA-256 beside it. Nothing is published anywhere; no port is opened.
  Build from a clean checkout of the commit you want to release. Steps: docs/release/RELEASING.md.
  Runs in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER Version      The release number, such as 0.1.0.
.PARAMETER OutputDir    Where the setup program goes (default: artifacts\installer, which Git ignores).
.PARAMETER Iscc         Path of Inno Setup's ISCC.exe, when it is not in its usual place.
.PARAMETER PayloadOnly  Build and check the files, keep them in <OutputDir>\payload and stop. Needs no Inno Setup.
.PARAMETER SelfTest     Tests the rules with a pretend build in a temporary folder.

  Exit codes: 0 built | 1 not built | 2 self-test failed
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.1.0',
    [string]$OutputDir,
    [string]$Iscc,
    [switch]$PayloadOnly,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$Script = Join-Path $PSScriptRoot 'installer\OpenVehicleLab.iss'
# The .NET files prove that nothing has to be installed first; the SDK.NET one is only in a car build.
$NeededFiles = @('OpenVehicleLab.Desktop.exe', 'OpenVehicleLab.Core.dll', 'OpenVehicleLab.Adapters.Wire.dll',
    'Microsoft.Windows.SDK.NET.dll', 'coreclr.dll', 'PresentationFramework.dll', 'e_sqlite3.dll',
    'mcp\ovl-mcp.exe', 'mcp\coreclr.dll',
    'LICENSE.md', 'COMMERCIAL.md', 'THIRD-PARTY-NOTICES.md', 'dotnet-LICENSE.txt', 'dotnet-ThirdPartyNotices.txt')

function Find-Iscc {
    foreach ($base in @($env:LOCALAPPDATA, ${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        if (-not $base) { continue }
        foreach ($sub in @('Programs\Inno Setup 6\ISCC.exe', 'Inno Setup 6\ISCC.exe')) {
            $path = Join-Path $base $sub
            if (Test-Path -LiteralPath $path) { return $path }
        }
    }
    return ''
}

# Not Get-FileHash: Windows PowerShell started from PowerShell 7 cannot always load it.
function Get-Sha256([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($path)
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Dispose() }
}

# The version shown in the app says when the files are not exactly a commit.
function Get-BuildVersion([string]$root, [string]$version) {
    $ErrorActionPreference = 'Continue'
    $changes = & git -C $root status --porcelain 2>$null
    if ($LASTEXITCODE -ne 0 -or $changes) { return "$version-changed" }
    return $version
}

# Working files go to a temporary folder. A build for one processor adds to lock files, so these go there too
# (Directory.Build.props); the package versions are still the central ones in Directory.Packages.props.
function Publish-Payload([string]$root, [string]$output, [string]$work, [string]$version) {
    $ErrorActionPreference = 'Continue'
    $common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', '-p:OvlInstaller=true', '-p:DebugType=none',
        '-p:SatelliteResourceLanguages=en', "-p:InformationalVersion=$version", '--artifacts-path', $work,
        '--disable-build-servers', '-nodeReuse:false', '-nologo')
    Push-Location -LiteralPath $root   # global.json here chooses the SDK.
    try {
        & dotnet publish (Join-Path $root 'src\OpenVehicleLab.Desktop\OpenVehicleLab.Desktop.csproj') -p:OvlCar=true @common -o $output | Out-Host
        if ($LASTEXITCODE -ne 0) { return $false }
        & dotnet publish (Join-Path $root 'src\OpenVehicleLab.Mcp\OpenVehicleLab.Mcp.csproj') @common -o (Join-Path $output 'mcp') | Out-Host
        if ($LASTEXITCODE -ne 0) { return $false }
        # The terms travel with every copy.
        foreach ($f in @('LICENSE.md', 'COMMERCIAL.md', 'THIRD-PARTY-NOTICES.md')) { Copy-Item -LiteralPath (Join-Path $root $f) -Destination $output }
        $dotnet = Split-Path (Get-Command dotnet).Source
        Copy-Item -LiteralPath (Join-Path $dotnet 'LICENSE.txt') -Destination (Join-Path $output 'dotnet-LICENSE.txt')
        Copy-Item -LiteralPath (Join-Path $dotnet 'ThirdPartyNotices.txt') -Destination (Join-Path $output 'dotnet-ThirdPartyNotices.txt')
        return $true
    } finally {
        Pop-Location
    }
}

# Files that hold one of these texts, as plain bytes or as Windows writes text (UTF-16).
function Find-PersonalText([string]$folder, [string[]]$texts) {
    $bytes = [Text.Encoding]::GetEncoding(28591)   # One byte is one character, so bytes can be searched as text.
    $needles = @(foreach ($t in $texts) {
        foreach ($form in @($t, $t.Replace('\', '/'))) {
            $bytes.GetString([Text.Encoding]::UTF8.GetBytes($form))
            $bytes.GetString([Text.Encoding]::Unicode.GetBytes($form))
        }
    })
    $found = @()
    foreach ($file in Get-ChildItem -LiteralPath $folder -Recurse -File) {
        $content = $bytes.GetString([IO.File]::ReadAllBytes($file.FullName))
        foreach ($n in $needles) {
            if ($content.IndexOf($n, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found += $file.Name; break }
        }
    }
    return $found
}

function Invoke-Iscc([string]$compiler, [string]$version, [string]$payload, [string]$output) {
    $ErrorActionPreference = 'Continue'
    & $compiler '/Qp' "/DAppVersion=$version" "/DPayload=$payload" "/DOutputDir=$output" $Script | Out-Host
    return $LASTEXITCODE -eq 0
}

# The steps and their order. Publishing and compiling are passed in, so the self-test can replace them.
function Build-Installer([string]$Version, [string]$BuildVersion, [string]$To, [string[]]$Private, [scriptblock]$Publish, [scriptblock]$Compile, [switch]$PayloadOnly) {
    function Stop-With([string]$why) { return [pscustomobject]@{ Built = $false; Message = $why; Path = '' } }

    New-Item -ItemType Directory -Force -Path $To | Out-Null
    $setup = Join-Path $To "OpenVehicleLab-Setup-$Version.exe"
    $sum = "$setup.sha256"
    # An older file of the same name must never pass for this build.
    Remove-Item -LiteralPath $setup, $sum -Force -ErrorAction SilentlyContinue

    $work = Join-Path ([IO.Path]::GetTempPath()) ('ovl-setup-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    $payload = Join-Path $work 'app'
    try {
        New-Item -ItemType Directory -Force -Path $work | Out-Null
        if ((& $Publish $payload (Join-Path $work 'build') $BuildVersion) -ne $true) { return Stop-With 'The app did not build.' }
        $missing = @($NeededFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $payload $_) -PathType Leaf) })
        if ($missing.Count -gt 0) { return Stop-With "Files are missing: $($missing -join ', ')" }
        $personal = @(Find-PersonalText $payload ($Private + $work))
        if ($personal.Count -gt 0) { return Stop-With "These files hold a folder name of this PC: $($personal -join ', ')" }

        if ($PayloadOnly) {
            $kept = Join-Path $To 'payload'
            Remove-Item -LiteralPath $kept -Recurse -Force -ErrorAction SilentlyContinue
            Copy-Item -LiteralPath $payload -Destination $kept -Recurse
            return [pscustomobject]@{ Built = $true; Message = 'Files built and checked. No setup program was made.'; Path = $kept }
        }

        if ((& $Compile $Version $payload $To) -ne $true -or -not (Test-Path -LiteralPath $setup)) {
            Remove-Item -LiteralPath $setup -Force -ErrorAction SilentlyContinue
            return Stop-With 'Inno Setup did not make the setup program.'
        }

        $hash = Get-Sha256 $setup
        Set-Content -LiteralPath $sum -Value "$hash  $(Split-Path $setup -Leaf)" -Encoding ascii
        return [pscustomobject]@{ Built = $true; Message = "SHA-256 $hash"; Path = $setup }
    } finally {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($SelfTest) {
    $work = Join-Path ([IO.Path]::GetTempPath()) ('ovl setup ' + [Guid]::NewGuid().ToString('N').Substring(0, 8))   # With spaces on purpose.
    $to = Join-Path $work 'out'
    $fail = New-Object Collections.Generic.List[string]
    $script:checks = 0
    function Check([string]$name, [bool]$ok) { $script:checks++; if (-not $ok) { $fail.Add($name) } }
    $secret = 'C:\Users\synthetic-person'
    $script:extra = $null
    $good = @{
        Version = '9.8.7'; BuildVersion = '9.8.7'; To = $to; Private = @($secret)
        Publish = {
            param($output, $build, $version)
            New-Item -ItemType Directory -Force -Path (Join-Path $output 'mcp') | Out-Null
            foreach ($f in $NeededFiles) { Set-Content -LiteralPath (Join-Path $output $f) 'pretend' }
            if ($script:extra) { & $script:extra $output }
            return $true
        }
        Compile = {
            param($version, $payload, $output)
            Set-Content -LiteralPath (Join-Path $output "OpenVehicleLab-Setup-$version.exe") 'pretend setup'
            return $true
        }
    }
    function Try-Build([hashtable]$other = @{}) {
        $request = $good.Clone(); foreach ($k in $other.Keys) { $request[$k] = $other[$k] }
        return Build-Installer @request
    }

    try {
        $setup = Join-Path $to 'OpenVehicleLab-Setup-9.8.7.exe'
        $r = Try-Build
        Check "a good build makes the setup program ($($r.Message))" ($r.Built -and $r.Path -eq $setup -and (Test-Path -LiteralPath $setup))
        Check 'its SHA-256 is written beside it' ((Get-Content -LiteralPath "$setup.sha256").StartsWith((Get-Sha256 $setup)))

        $r = Try-Build @{ Publish = { $false } }
        Check 'a failed build leaves no older setup program' (-not $r.Built -and -not (Test-Path -LiteralPath $setup) -and -not (Test-Path -LiteralPath "$setup.sha256"))

        $script:extra = { param($output) Remove-Item -LiteralPath (Join-Path $output 'coreclr.dll') }
        $r = Try-Build
        Check 'an app without its own .NET is refused' (-not $r.Built -and $r.Message -match 'coreclr')

        $script:extra = { param($output) Set-Content -LiteralPath (Join-Path $output 'note.txt') "built in c:/users/SYNTHETIC-person/x" -Encoding ascii }
        $r = Try-Build
        Check 'a folder name of this PC is refused' (-not $r.Built -and $r.Message -match 'note\.txt')
        $script:extra = { param($output) Set-Content -LiteralPath (Join-Path $output 'mcp\wide.bin') "$secret\x" -Encoding Unicode }
        $r = Try-Build
        Check 'the same in UTF-16 and in a subfolder is refused' (-not $r.Built -and $r.Message -match 'wide\.bin')
        $script:extra = $null

        $r = Try-Build @{ Compile = { param($version, $payload, $output) Set-Content -LiteralPath (Join-Path $output "OpenVehicleLab-Setup-$version.exe") 'half'; $false } }
        Check 'a failed compile leaves no setup program' (-not $r.Built -and -not (Test-Path -LiteralPath $setup))

        $r = Try-Build @{ PayloadOnly = $true; Compile = { throw 'must not compile' } }
        Check 'PayloadOnly keeps the files and makes no setup program' ($r.Built -and (Test-Path -LiteralPath (Join-Path $to 'payload\mcp\ovl-mcp.exe')) -and -not (Test-Path -LiteralPath $setup))

        $iss = Get-Content -LiteralPath $Script -Raw
        Check 'it installs for one user and never asks for administrator rights' ($iss -match '(?m)^PrivilegesRequired=lowest\r?$' -and $iss -notmatch 'PrivilegesRequiredOverridesAllowed')
        Check 'the licence is shown and must be accepted' ($iss -match '(?m)^LicenseFile=\.\.\\\.\.\\LICENSE\.md\r?$')
        Check 'the compiler version is pinned' ($iss -match '#if Ver != EncodeVer\(6, 7, 3\)')
        Check 'it leaves recordings and permissions alone' ($iss -notmatch '\[UninstallDelete\]|\[InstallDelete\]|\[Registry\]')

        if ($fail.Count -gt 0) {
            Write-Host "build-installer self-test FAILED ($($fail.Count) of $($script:checks)):"
            $fail | ForEach-Object { Write-Host "  $_" }
            exit 2
        }
        Write-Host "build-installer self-test PASSED ($($script:checks) checks; pretend build in a temporary folder)."
        exit 0
    } finally {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---- real use ----
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot 'artifacts\installer' }
$OutputDir = [IO.Path]::GetFullPath([IO.Path]::Combine((Get-Location).ProviderPath, $OutputDir))
if (-not $PayloadOnly) {
    if (-not $Iscc) { $Iscc = Find-Iscc }
    if (-not $Iscc) {
        Write-Host 'NOT BUILT. Inno Setup 6.7.3 is not installed (docs/release/RELEASING.md). Use -PayloadOnly to check the files without it.'
        exit 1
    }
}

try {
    $result = Build-Installer -Version $Version -BuildVersion (Get-BuildVersion $repoRoot $Version) -To $OutputDir `
        -Private @([Environment]::GetFolderPath('UserProfile'), $repoRoot) -PayloadOnly:$PayloadOnly `
        -Publish { param($output, $work, $v) Publish-Payload $repoRoot $output $work $v } `
        -Compile { param($v, $payload, $output) Invoke-Iscc $Iscc $v $payload $output }
} catch {
    Write-Host "NOT BUILT. $($_.Exception.Message)"
    exit 1
}

if (-not $result.Built) { Write-Host "NOT BUILT. $($result.Message)"; exit 1 }
Write-Host "BUILT: $($result.Path)"
Write-Host $result.Message
exit 0
