<#
.SYNOPSIS
  Builds the car version of the app and installs it for this Windows user. Started by "Install car app.cmd".

.DESCRIPTION
  Builds into a new folder and switches the shortcuts only when the build is complete, so a failed update leaves the
  installed app working. It keeps the previous version and removes older ones. It needs no administrator rights,
  opens no port and does not touch recordings, settings or the permission file.
  Runs in Windows PowerShell 5.1 and PowerShell 7.

.PARAMETER InstallRoot      Where the app goes (default: Programs\OpenVehicleLab in the user's local application data).
.PARAMETER ShortcutFolder   Where the shortcuts go (default: the user's Desktop and Start menu).
.PARAMETER Yes              Do not ask before installing a version that is changed or not the newest.
.PARAMETER SelfTest         Tests the rules with a pretend build in a temporary folder.

  Exit codes: 0 installed | 1 not installed | 2 self-test failed
#>
[CmdletBinding()]
param(
    [string]$InstallRoot = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\OpenVehicleLab'),
    [string[]]$ShortcutFolder = @([Environment]::GetFolderPath('DesktopDirectory'), [Environment]::GetFolderPath('Programs')),
    [switch]$Yes,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$AppExe = 'OpenVehicleLab.Desktop.exe'
$ShortcutName = 'OpenVehicleLab Car.lnk'
$VersionFolder = '^car-\d{8}-\d{6}\z'
# The one before last is only in a car build. The last one is the read-only server for AI apps.
$NeededFiles = @($AppExe, 'OpenVehicleLab.Desktop.dll', 'OpenVehicleLab.Core.dll', 'OpenVehicleLab.Adapters.Wire.dll', 'Microsoft.Windows.SDK.NET.dll', 'mcp\ovl-mcp.exe')

function Invoke-Git([string]$root, [string[]]$arguments) {
    $ErrorActionPreference = 'Continue'   # Windows PowerShell turns a program's error text into an exception otherwise.
    $text = & git -C $root @arguments 2>$null
    return [pscustomobject]@{ Ok = $LASTEXITCODE -eq 0; Text = "$($text -join "`n")".Trim() }
}

# What is about to be installed. Question: why to ask first. Note: only worth knowing.
function Get-ProjectState([string]$root) {
    $state = [pscustomobject]@{ Version = 'unknown'; Question = @(); Note = '' }
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        $state.Question = @('Git is not installed, so the version is not known.')
        return $state
    }

    $head = Invoke-Git $root @('log', '-1', '--format=%H %cs')
    if (-not $head.Ok) {
        $state.Question = @('Git cannot read this folder, so the version is not known.')
        return $state
    }

    $commit, $date = $head.Text -split ' '
    $changes = Invoke-Git $root @('status', '--porcelain')
    $clean = $changes.Ok -and $changes.Text -eq ''
    $state.Version = $date + $(if ($clean) { '' } else { '-changed' })
    if (-not $clean) { $state.Question += 'The project folder has changes that are not saved in Git.' }

    $fetched = Invoke-Git $root @('-c', 'http.lowSpeedLimit=1', '-c', 'http.lowSpeedTime=15', 'fetch', '--quiet', 'origin', 'main')
    if (-not $fetched.Ok) { $state.Note = 'Could not look for a newer version on the internet.' }
    $main = Invoke-Git $root @('rev-parse', '--verify', '--quiet', 'refs/remotes/origin/main')
    if (-not $main.Ok) {
        $state.Question += 'The main version is not known, so this cannot be compared with it.'
    } elseif ($main.Text -ne $commit) {
        $state.Question += $(if ((Invoke-Git $root @('merge-base', '--is-ancestor', $commit, $main.Text)).Ok) {
            'This is not the newest version. Get the newest main in your Git program first.'
        } else {
            'This version contains work that is not in main.'
        })
    }

    return $state
}

# Its working files go to a temporary folder, so the project folder stays as it is.
function Publish-CarApp([string]$root, [string]$output, [string]$version, [string]$log) {
    $work = Join-Path ([IO.Path]::GetTempPath()) ('ovl-car-build-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    $ErrorActionPreference = 'Continue'
    Push-Location -LiteralPath $root   # global.json here chooses the SDK.
    try {
        & dotnet publish (Join-Path $root 'src\OpenVehicleLab.Desktop\OpenVehicleLab.Desktop.csproj') -c Release -p:OvlCar=true `
            "-p:InformationalVersion=$version" --artifacts-path $work -o $output --disable-build-servers -nodeReuse:false -nologo *> $log
        if ($LASTEXITCODE -ne 0) { return $false }
        & dotnet publish (Join-Path $root 'src\OpenVehicleLab.Mcp\OpenVehicleLab.Mcp.csproj') -c Release `
            "-p:InformationalVersion=$version" --artifacts-path $work -o (Join-Path $output 'mcp') --disable-build-servers -nodeReuse:false -nologo *>> $log
        return $LASTEXITCODE -eq 0
    } finally {
        Pop-Location
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Test-Sdk([string]$root) {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return $false }
    $ErrorActionPreference = 'Continue'
    Push-Location -LiteralPath $root
    try { & dotnet --version *> $null; return $LASTEXITCODE -eq 0 } finally { Pop-Location }
}

function Test-AppRunning([string]$installed) {
    $inside = [IO.Path]::GetFullPath($installed).TrimEnd('\') + '\'
    return @(Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($AppExe)) -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($inside, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
}

# Written beside the old shortcut and then moved over it, so there is always a working one.
function Set-Shortcut([string]$folder, [string]$target) {
    $new = Join-Path $folder ('ovl-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.lnk')
    try {
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($new)
        $link.TargetPath = $target
        $link.WorkingDirectory = Split-Path $target
        $link.Description = 'Read your car with OpenVehicleLab'
        $link.Save()
        Move-Item -LiteralPath $new -Destination (Join-Path $folder $ShortcutName) -Force
    } finally {
        if (Test-Path -LiteralPath $new) { Remove-Item -LiteralPath $new -Force }
    }
}

# AI apps are told one path, so the server has a folder that stays. Windows refuses to rename it while it runs.
function Set-AiConnection([string]$from, [string]$to) {
    $new = "$to.new"
    $old = "$to.old"
    try {
        Remove-Item -LiteralPath $new, $old -Recurse -Force -ErrorAction SilentlyContinue
        Copy-Item -LiteralPath $from -Destination $new -Recurse
        if (Test-Path -LiteralPath $to) { [IO.Directory]::Move($to, $old) }
        [IO.Directory]::Move($new, $to)
        return $true
    } catch {
        return $false
    } finally {
        Remove-Item -LiteralPath $new -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $to) { Remove-Item -LiteralPath $old -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

# The steps and their order. What touches the outside world is passed in, so the self-test can replace it.
function Install-CarApp([string]$Root, [string]$To, [string[]]$Links, [scriptblock]$State, [scriptblock]$Sdk, [scriptblock]$Build, [scriptblock]$Running, [scriptblock]$Ask) {
    function Stop-With([string]$why) { return [pscustomobject]@{ Installed = $false; Message = $why; Version = '' } }

    if (& $Running $To) { return Stop-With 'The app is open. Close it, then start this again.' }
    if (-not (& $Sdk $Root)) { return Stop-With 'The .NET 10 SDK is missing. Install it from https://dotnet.microsoft.com/download, then start this again.' }

    New-Item -ItemType Directory -Force -Path $To | Out-Null
    try { $lock = [IO.File]::Open((Join-Path $To 'install.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
    catch [IO.IOException] { return Stop-With 'Another installation is still running. Wait for it to finish.' }

    try {
        $found = & $State $Root
        if ($found.Note) { Write-Host $found.Note }
        if ($found.Question.Count -gt 0) {
            $found.Question | ForEach-Object { Write-Host "Please note: $_" }
            if (-not (& $Ask)) { return Stop-With 'Nothing was changed.' }
        }

        # Left over from an installation that was cut off. No shortcut ever points to one.
        Get-ChildItem -LiteralPath $To -Directory -Filter 'car-*.partial' | Remove-Item -Recurse -Force

        $name = 'car-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss', [Globalization.CultureInfo]::InvariantCulture)
        $partial = Join-Path $To "$name.partial"
        $log = Join-Path $To 'last-build.log'
        Write-Host 'Building the app. This can take a few minutes...'
        $built = & $Build $Root $partial $found.Version $log
        $missing = @($NeededFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $partial $_) -PathType Leaf) })
        if ($built -ne $true -or $missing.Count -gt 0) {
            if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Recurse -Force -ErrorAction SilentlyContinue }
            return Stop-With "The build failed. If the app was installed before, it still works. Details: $log"
        }

        $previous = @(Get-ChildItem -LiteralPath $To -Directory | Where-Object { $_.Name -match $VersionFolder } | Sort-Object Name -Descending)
        $folder = Join-Path $To $name
        Move-Item -LiteralPath $partial -Destination $folder
        foreach ($place in $Links) { Set-Shortcut $place (Join-Path $folder $AppExe) }
        $message = 'Done.'
        if (-not (Set-AiConnection (Join-Path $folder 'mcp') (Join-Path $To 'mcp'))) {
            $message = 'Done. An AI app is using the old AI connection. Close it and start this again to update that part.'
        }

        # The version before this one stays. Nothing is removed while an app from here is open.
        if (-not (& $Running $To)) {
            $previous | Select-Object -Skip 1 | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
        }

        return [pscustomobject]@{ Installed = $true; Message = $message; Version = $found.Version }
    } finally {
        $lock.Dispose()
    }
}

if ($SelfTest) {
    $work = Join-Path ([IO.Path]::GetTempPath()) ('ovl install ' + [Guid]::NewGuid().ToString('N').Substring(0, 8))   # With spaces on purpose.
    $to = Join-Path $work 'installed'; $desktop = Join-Path $work 'desktop'; $menu = Join-Path $work 'menu'
    New-Item -ItemType Directory -Path $desktop, $menu, $to | Out-Null
    $fail = New-Object Collections.Generic.List[string]
    $script:checks = 0
    function Check([string]$name, [bool]$ok) { $script:checks++; if (-not $ok) { $fail.Add($name) } }
    function Get-Target([string]$folder) {
        $path = Join-Path $folder $ShortcutName
        if (Test-Path -LiteralPath $path) { return (New-Object -ComObject WScript.Shell).CreateShortcut($path).TargetPath }
        return ''
    }
    function Get-Versions { return @(Get-ChildItem -LiteralPath $to -Directory | Where-Object Name -ne 'mcp' | Sort-Object Name | ForEach-Object Name) }

    $script:asked = 0; $script:builds = 0
    $good = @{
        Root = $work; To = $to; Links = @($desktop, $menu)
        State = { [pscustomobject]@{ Version = '2030-06-01'; Question = @(); Note = '' } }
        Sdk = { $true }; Running = { $false }; Ask = { $script:asked++; $false }
        Build = {
            param($root, $output, $version, $log)
            $script:builds++
            New-Item -ItemType Directory -Path $output | Out-Null
            New-Item -ItemType Directory -Path (Join-Path $output 'mcp') | Out-Null
            foreach ($f in $NeededFiles) { Set-Content -LiteralPath (Join-Path $output $f) $version }
            return $true
        }
    }
    function Try-Install([hashtable]$other = @{}) {
        $request = $good.Clone(); foreach ($k in $other.Keys) { $request[$k] = $other[$k] }
        $script:asked = 0; $script:builds = 0
        return Install-CarApp @request 6>$null
    }

    try {
        $r = Try-Install
        $first = Get-Target $desktop
        Check "a good build is installed ($($r.Message))" ($r.Installed -and $r.Version -eq '2030-06-01')
        Check 'both shortcuts start it' ($first -eq (Get-Target $menu) -and (Test-Path -LiteralPath $first) -and $first.EndsWith($AppExe))
        Check 'a clean newest version asks nothing' ($script:asked -eq 0)

        # It wrote every file and then failed.
        $r = Try-Install @{ Build = { param($root, $output, $version, $log) [void](& $good.Build $root $output $version $log); $false } }
        Check 'a failed build keeps the old app' (-not $r.Installed -and (Get-Target $desktop) -eq $first -and (Test-Path -LiteralPath $first))
        Check 'a failed build leaves nothing behind' (@(Get-Versions).Count -eq 1)

        # A build that says it worked but is not a car build.
        $r = Try-Install @{ Build = { param($root, $output) New-Item -ItemType Directory -Path $output | Out-Null; Set-Content (Join-Path $output $AppExe) 'x'; $true } }
        Check 'an incomplete build is refused' (-not $r.Installed -and (Get-Target $desktop) -eq $first -and @(Get-Versions).Count -eq 1)

        $r = Try-Install @{ Running = { $true } }
        Check 'an open app stops it before the build' (-not $r.Installed -and $script:builds -eq 0 -and $r.Message -match 'Close it')
        $r = Try-Install @{ Sdk = { $false } }
        Check 'a missing SDK stops it before the build' (-not $r.Installed -and $script:builds -eq 0 -and $r.Message -match 'SDK')

        $old = @{ State = { [pscustomobject]@{ Version = '2030-05-01'; Question = @('old'); Note = '' } } }
        $r = Try-Install $old
        Check 'an old version asks, and No changes nothing' (-not $r.Installed -and $script:asked -eq 1 -and $script:builds -eq 0 -and (Get-Target $desktop) -eq $first)

        $held = [IO.File]::Open((Join-Path $to 'install.lock'), 'OpenOrCreate', 'ReadWrite', 'ReadWrite')
        try { $r = Try-Install } finally { $held.Dispose() }
        Check 'two installations at once are refused' (-not $r.Installed -and $script:builds -eq 0)

        # Things that are not ours, and a folder from a cut-off installation.
        New-Item -ItemType Directory -Path (Join-Path $to 'my notes'), (Join-Path $to 'car-20300101-000000.partial') | Out-Null
        Start-Sleep -Milliseconds 1100   # Folder names have whole seconds.
        $r = Try-Install ($old + @{ Ask = { $true } })
        $second = Get-Target $desktop
        Check 'Yes installs it' ($r.Installed -and $second -ne $first)
        Check 'the previous version stays' (Test-Path -LiteralPath $first)
        Start-Sleep -Milliseconds 1100
        $r = Try-Install
        $third = Get-Target $desktop
        Check 'only the version before the last is removed' (-not (Test-Path -LiteralPath (Split-Path $first)) -and (Test-Path -LiteralPath $second) -and (Test-Path -LiteralPath $third))
        Check 'a cut-off installation is cleaned up and other folders stay' ((Test-Path -LiteralPath (Join-Path $to 'my notes')) -and @(Get-Versions | Where-Object { $_ -like '*.partial' }).Count -eq 0)
        Check 'no extra shortcut is left' (@(Get-ChildItem -LiteralPath $desktop, $menu).Count -eq 2)

        # ---- the AI connection, which an AI app may be using ----
        $ai = Join-Path $to 'mcp\ovl-mcp.exe'
        Check 'the AI connection is at a place that stays' (Test-Path -LiteralPath $ai)
        Start-Sleep -Milliseconds 1100
        $held = [IO.File]::Open($ai, 'Open', 'Read', 'Read')
        try { $r = Try-Install @{ State = { [pscustomobject]@{ Version = '2030-07-01'; Question = @(); Note = '' } } } } finally { $held.Dispose() }
        Check 'an AI connection in use is kept and the app still installs' ($r.Installed -and $r.Message -match 'AI' -and (Get-Content -LiteralPath $ai) -eq '2030-06-01')
        Start-Sleep -Milliseconds 1100
        $r = Try-Install @{ State = { [pscustomobject]@{ Version = '2030-08-01'; Question = @(); Note = '' } } }
        Check 'the next update replaces it' ($r.Installed -and (Get-Content -LiteralPath $ai) -eq '2030-08-01' -and @(Get-ChildItem -LiteralPath $to -Directory | Where-Object Name -like 'mcp.*').Count -eq 0)

        # ---- what Git says ----
        $g = Join-Path $work 'project'; $server = Join-Path $work 'server.git'
        $me = '-c', 'user.name=synthetic', '-c', 'user.email=synthetic@example.invalid', '-c', 'commit.gpgsign=false'
        Check 'a folder without Git is asked about' ((Get-ProjectState $work).Question.Count -eq 1)
        [void](Invoke-Git $work @('init', '-q', '--bare', '-b', 'main', $server))
        [void](Invoke-Git $work @('init', '-q', '-b', 'main', $g))
        [void](Invoke-Git $g @('remote', 'add', 'origin', $server))
        [void](Invoke-Git $g ($me + @('commit', '-q', '--allow-empty', '-m', 'one')))
        [void](Invoke-Git $g @('push', '-q', 'origin', 'main'))
        $s = Get-ProjectState $g
        Check "clean newest main asks nothing (said '$($s.Question)')" ($s.Question.Count -eq 0 -and $s.Note -eq '' -and $s.Version -match '^\d{4}-\d\d-\d\d\z')
        Set-Content (Join-Path $g 'a.txt') 'x'
        $s = Get-ProjectState $g
        Check 'a changed folder asks and shows it in the version' ("$($s.Question)" -match 'not saved' -and $s.Version -match '-changed\z')
        Remove-Item (Join-Path $g 'a.txt')
        [void](Invoke-Git $g ($me + @('commit', '-q', '--allow-empty', '-m', 'two')))
        Check 'work outside main asks' ("$((Get-ProjectState $g).Question)" -match 'not in main')
        [void](Invoke-Git $g @('push', '-q', 'origin', 'main'))
        [void](Invoke-Git $g @('reset', '-q', '--hard', 'HEAD~1'))
        Check 'an old version asks' ("$((Get-ProjectState $g).Question)" -match 'not the newest')
        [void](Invoke-Git $g @('remote', 'set-url', 'origin', (Join-Path $work 'gone.git')))
        Check 'without a connection it says so' ((Get-ProjectState $g).Note -match 'Could not look')

        if ($fail.Count -gt 0) {
            Write-Host "install-car-app self-test FAILED ($($fail.Count) of $($script:checks)):"
            $fail | ForEach-Object { Write-Host "  $_" }
            exit 2
        }
        Write-Host "install-car-app self-test PASSED ($($script:checks) checks; pretend build in a temporary folder)."
        exit 0
    } finally {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---- real use ----
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:GIT_TERMINAL_PROMPT = '0'   # Never stop to ask for a password.
$env:GCM_INTERACTIVE = 'never'
try {
    $result = Install-CarApp -Root (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path -To $InstallRoot -Links $ShortcutFolder `
        -State ${function:Get-ProjectState} -Sdk ${function:Test-Sdk} -Build ${function:Publish-CarApp} -Running ${function:Test-AppRunning} `
        -Ask { $Yes -or (Read-Host 'Install it anyway? Type Y and press Enter, or only Enter to stop') -match '^\s*y(es)?\s*$' }
} catch {
    Write-Host "NOT INSTALLED. $($_.Exception.Message)"
    exit 1
}

Write-Host ''
if (-not $result.Installed) { Write-Host "NOT INSTALLED. $($result.Message)"; exit 1 }
Write-Host "INSTALLED: version $($result.Version)."
if ($result.Message -ne 'Done.') { Write-Host $result.Message }
Write-Host "Start it with 'OpenVehicleLab Car' on your Desktop or in the Start menu."
Write-Host 'After an update, press Allow again at the car. Your recordings are not changed.'
exit 0
