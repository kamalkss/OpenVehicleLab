<#
.SYNOPSIS
  One-command local verification of a clean OpenVehicleLab checkout (offline, software-only).

.DESCRIPTION
  Steps, in order:
    1 prerequisites   dotnet SDK (global.json), python 3, native toolchain (diagnosed, not installed)
    2 restore         dotnet restore OpenVehicleLab.slnx --locked-mode
    3 build           dotnet build  OpenVehicleLab.slnx -c Release --no-restore
    4 native          tools/build-native-fixtures.ps1 (CMake build of the C++ producer + native unit tests)
    5 test:<project>  dotnet test <each tests/*/*.csproj> -c Release --no-build, up to four projects at once
    6 oracle:<name>   independent Python oracles (incl. --verify-native against the compiled producer)
      hw:*, setup:*   guard scripts and the self-tests of the tools (no hardware)
    7 desktop-smoke   dotnet run --file tests/DesktopReplaySmoke.cs  (Windows desktop session only)
    8 car:*           build the Desktop with -p:OvlCar=true and run the tests of what only that build has
                      (-FullCarMatrix runs every Desktop test again). Windows only. The car build has its own
                      output folders (Directory.Build.props), so it leaves the ordinary ones alone.
  Restore and the native fixtures are reused (REUSED) when nothing they are made from has changed; -ForceNative
  rebuilds the fixtures, and -Strict rebuilds both.
  The oracles and tool scripts of step 6 run up to four at a time.

  -Fast is for everyday work, not for a release or a change to firmware/, tools/, fixtures/, the wire
  protocol or storage. It runs the .NET tests without [Category("Slow")] and reports the oracles, tool
  self-tests and desktop smoke as SKIP.

  Policy: a missing mandatory prerequisite or a failed step is a FAILURE (non-zero exit). A step that
  depends on a failed step is reported NOT RUN and also counts as failure. The only SKIPs are
  explicit: -SkipDesktopSmoke, or the desktop smoke on a non-Windows host; they are listed loudly and
  the run ends "PASSED WITH SKIPS". Use -Strict to turn any skip into a failure.
  Tests marked [Explicit] (benchmarks) are reported by NUnit as skipped; the count is shown.

  Exit codes: 0 all mandatory steps passed | 1 at least one step failed / not run / strict skip.

.PARAMETER Configuration   Build configuration (default Release).
.PARAMETER StepTimeoutMinutes  Kill a step (whole process tree) after this long (default 30).
.PARAMETER LogDir          Where per-step logs go (default: a new unique directory under the OS temp dir).
.PARAMETER SkipDesktopSmoke  Explicitly skip the WPF desktop smoke (reported as SKIP).
.PARAMETER Strict          Treat any SKIP as failure.
.PARAMETER Fast            The everyday tier described above. It ends "PASSED WITH SKIPS".
.PARAMETER ForceNative     Rebuild the native fixtures even when they look up to date.
.PARAMETER FullCarMatrix   Run every Desktop test in the car build, not only the car tests.
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [double]$StepTimeoutMinutes = 30,
    [string]$LogDir,
    [switch]$SkipDesktopSmoke,
    [switch]$Strict,
    [switch]$Fast,
    [switch]$ForceNative,
    [switch]$FullCarMatrix
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$isWin = $env:OS -eq 'Windows_NT'
if (-not $LogDir) { $LogDir = Join-Path ([IO.Path]::GetTempPath()) ("ovl-verify-" + [Guid]::NewGuid().ToString('N').Substring(0, 12)) }
$LogDir = [IO.Path]::GetFullPath($LogDir)
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null

# Deterministic, hermetic child environment: no first-run banners/telemetry, no inherited override
# of the native producer (the script passes the freshly built one explicitly below).
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$inheritedProducer = $env:OVL_NATIVE_PRODUCER_PATH
if ($inheritedProducer) { Write-Host "verify-all: NOTE ignoring inherited OVL_NATIVE_PRODUCER_PATH='$inheritedProducer' (tests use the freshly built producer)." }
Remove-Item Env:OVL_NATIVE_PRODUCER_PATH -ErrorAction SilentlyContinue

$results = New-Object System.Collections.Generic.List[object]
$script:failed = @{}   # step name -> $true when FAIL or NOT RUN

function Add-Result([string]$name, [string]$status, [string]$detail, [double]$secs = 0) {
    $results.Add([pscustomobject]@{ Step = $name; Status = $status; Seconds = [math]::Round($secs, 1); Detail = $detail })
    if ($status -in 'FAIL', 'NOT RUN') { $script:failed[$name] = $true }
    Write-Host ("verify-all: [{0}] {1} {2}" -f $status, $name, $detail)
}

function Stop-Tree([System.Diagnostics.Process]$p) {
    try {
        if ($isWin) { & taskkill.exe /PID $p.Id /T /F *> $null } else { $p.Kill($true) }
    } catch { }
}

# Starts a child with output captured to a per-step log.
function Start-Child([string]$name, [string]$exe, [string[]]$argList, [string]$workDir) {
    $safe = ($name -replace '[^A-Za-z0-9._-]', '_')
    $out = Join-Path $LogDir "$safe.out.log"
    $err = Join-Path $LogDir "$safe.err.log"
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $info = @{ Exit = -1; Out = $out; Err = $err; TimedOut = $false; Secs = 0.0; Process = $null; Watch = $sw }
    # Start-Process joins -ArgumentList without quoting, so quote anything containing whitespace/quotes (paths with spaces).
    $quoted = @($argList | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } })
    try {
        $p = Start-Process -FilePath $exe -ArgumentList $quoted -WorkingDirectory $workDir -NoNewWindow -PassThru `
            -RedirectStandardOutput $out -RedirectStandardError $err
        $null = $p.Handle   # Windows PowerShell 5.1 has no exit code later unless the handle was taken now
        $info.Process = $p
    } catch {
        Set-Content -LiteralPath $err -Value "Could not start '$exe': $($_.Exception.Message)"
        $info.Secs = $sw.Elapsed.TotalSeconds
    }
    return $info
}

# Enforces the timeout; the exit code stays -1 on timeout or start failure.
function Wait-Child($info) {
    $p = $info.Process
    if (-not $p) { return $info }
    $left = [int][math]::Max(0, $StepTimeoutMinutes * 60 * 1000 - $info.Watch.ElapsedMilliseconds)
    if (-not $p.WaitForExit($left)) {
        Stop-Tree $p
        $p.WaitForExit(10000) | Out-Null
        $info.TimedOut = $true
        Add-Content -LiteralPath $info.Err -Value "TIMEOUT: killed process tree after $StepTimeoutMinutes minute(s)."
    } else {
        $p.WaitForExit()   # flush redirected streams
        $info.Exit = $p.ExitCode
    }
    $info.Secs = $info.Watch.Elapsed.TotalSeconds
    return $info
}

function Show-Tail([string]$path, [int]$n = 25) {
    if (Test-Path -LiteralPath $path) { Get-Content -LiteralPath $path -Tail $n | ForEach-Object { Write-Host "    | $_" } }
}

# Runs one step. $dependsOn: step names that must have passed. $summarize: scriptblock(outLogPath) -> short string.
function Invoke-Step([string]$name, [string]$exe, [string[]]$argList, [string[]]$dependsOn = @(), [scriptblock]$summarize = $null, [string]$workDir = $repoRoot) {
    foreach ($d in $dependsOn) {
        if ($script:failed.ContainsKey($d)) { Add-Result $name 'NOT RUN' "dependency '$d' did not pass"; return }
    }
    Write-Host "verify-all: running $name ..."
    Complete-Step $name (Wait-Child (Start-Child $name $exe $argList $workDir)) $summarize
}

function Complete-Step([string]$name, $r, [scriptblock]$summarize = $null) {
    $summary = ''
    if ($summarize) { $summary = & $summarize $r.Out }
    if ($r.TimedOut) {
        Add-Result $name 'FAIL' "TIMED OUT after $StepTimeoutMinutes min; log=$($r.Out)" $r.Secs; Show-Tail $r.Out; Show-Tail $r.Err
    } elseif ($r.Exit -eq 0) {
        Add-Result $name 'PASS' $summary $r.Secs
    } else {
        Add-Result $name 'FAIL' "exit=$($r.Exit) $summary log=$($r.Out)" $r.Secs; Show-Tail $r.Out; Show-Tail $r.Err
    }
}

# Runs independent steps up to four at a time. Each item: @{ N; Exe; A; D; S (optional summary) }. Results are reported in the given order.
function Invoke-StepGroup([object[]]$items, [int]$limit = 4) {
    $running = New-Object System.Collections.Generic.List[object]
    foreach ($item in $items) {
        $blocked = @($item.D | Where-Object { $script:failed.ContainsKey($_) })
        if ($blocked.Count -gt 0) { $running.Add(@{ Item = $item; Info = $null; Blocked = $blocked[0] }); continue }
        while (@($running | Where-Object { $_.Info -and $_.Info.Process -and -not $_.Info.Process.HasExited -and
                    $_.Info.Watch.Elapsed.TotalMinutes -lt $StepTimeoutMinutes }).Count -ge $limit) { Start-Sleep -Milliseconds 100 }
        Write-Host "verify-all: running $($item.N) ..."
        $running.Add(@{ Item = $item; Info = (Start-Child $item.N $item.Exe $item.A $repoRoot); Blocked = $null })
    }
    foreach ($r in $running) {
        if ($r.Blocked) { Add-Result $r.Item.N 'NOT RUN' "dependency '$($r.Blocked)' did not pass" }
        else {
            # A step that ended while another was waited for keeps its own time, not the waiting time.
            $info = $r.Info
            $ended = $info.Process -and $info.Process.HasExited
            $own = if ($ended) { ($info.Process.ExitTime - $info.Process.StartTime).TotalSeconds } else { 0 }
            $done = Wait-Child $info
            if ($ended) { $done.Secs = $own }
            Complete-Step $r.Item.N $done $r.Item['S']
        }
    }
}

# Whether the built file exists and nothing it is made from is newer.
function Test-UpToDate([string[]]$outputs, [string[]]$inputDirs) {
    if (@($outputs | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0) { return $false }
    $built = ($outputs | ForEach-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } | Sort-Object)[0]
    foreach ($item in $inputDirs) {
        $newer = Get-ChildItem -Path (Join-Path $repoRoot $item) -Recurse -File |
            Where-Object { $_.FullName -notmatch '[\\/]build[\\/]' -and $_.LastWriteTimeUtc -gt $built } | Select-Object -First 1
        if ($newer) { return $false }
    }
    return $true
}

# Whether every project has restored packages that are newer than what says which packages it needs.
function Test-Restored {
    $projects = @(Get-ChildItem -Path (Join-Path $repoRoot 'src'), (Join-Path $repoRoot 'tests') -Filter '*.csproj' -Recurse -Depth 2)
    foreach ($project in $projects) {
        $assets = Join-Path $project.DirectoryName 'obj/project.assets.json'
        if (-not (Test-Path -LiteralPath $assets)) { return $false }
        $restored = (Get-Item -LiteralPath $assets).LastWriteTimeUtc
        $needs = @($project.FullName, (Join-Path $project.DirectoryName 'packages.lock.json'),
            (Join-Path $repoRoot 'Directory.Packages.props'), (Join-Path $repoRoot 'Directory.Build.props'), (Join-Path $repoRoot 'global.json'))
        if (@($needs | Where-Object { (Test-Path -LiteralPath $_) -and (Get-Item -LiteralPath $_).LastWriteTimeUtc -gt $restored }).Count -gt 0) { return $false }
    }
    return $true
}

function Summarize-DotnetTest([string]$log) {
    if (-not (Test-Path -LiteralPath $log)) { return '' }
    $m = Select-String -LiteralPath $log -Pattern '(Passed|Failed)!\s+-\s+Failed:\s+(\d+), Passed:\s+(\d+), Skipped:\s+(\d+), Total:\s+(\d+)' | Select-Object -Last 1
    if ($m) { return "failed=$($m.Matches[0].Groups[2].Value) passed=$($m.Matches[0].Groups[3].Value) skipped=$($m.Matches[0].Groups[4].Value) total=$($m.Matches[0].Groups[5].Value)" }
    return '(no NUnit summary line found)'
}

Write-Host "verify-all: repo=$repoRoot"
Write-Host "verify-all: logs=$LogDir"

# ------------------------------------------------------------------ 1 prerequisites
$prereqOk = $true
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1)
if (-not $dotnet) {
    Add-Result 'prereq:dotnet' 'FAIL' 'dotnet not on PATH. Install the SDK pinned in global.json.'; $prereqOk = $false
} else {
    Push-Location $repoRoot
    try { $sdkOut = (& dotnet --version 2>&1 | Out-String).Trim(); $sdkExit = $LASTEXITCODE } finally { Pop-Location }
    if ($sdkExit -ne 0) { Add-Result 'prereq:dotnet' 'FAIL' "no SDK satisfying global.json: $sdkOut"; $prereqOk = $false }
    else { Add-Result 'prereq:dotnet' 'PASS' "sdk=$sdkOut (pinned by global.json)" }
}

$python = $null
$pyCandidates = @()
if ($env:OVL_PYTHON_EXECUTABLE) { $pyCandidates += , @($env:OVL_PYTHON_EXECUTABLE) }
foreach ($n in 'python', 'python3') { $c = Get-Command $n -ErrorAction SilentlyContinue | Select-Object -First 1; if ($c) { $pyCandidates += , @($c.Source) } }
foreach ($cand in $pyCandidates) {
    try {
        $v = (& $cand[0] -B -c "import sys; print(sys.version_info[0])" 2>$null | Out-String).Trim()
        if ($LASTEXITCODE -eq 0 -and $v -eq '3') { $python = $cand[0]; break }
    } catch { }
}
if ($python) { Add-Result 'prereq:python' 'PASS' "python3=$python" }
else { Add-Result 'prereq:python' 'FAIL' 'Python 3 not found (set OVL_PYTHON_EXECUTABLE or put python on PATH). Oracles are mandatory.'; $prereqOk = $false }

if (-not $prereqOk) { Write-Host 'verify-all: mandatory prerequisites missing; later steps will be NOT RUN.' }
$deps = @($script:failed.Keys)   # empty when all prerequisites passed; otherwise blocks every later step

# ------------------------------------------------------------------ 2,3 restore + build
if (-not $Strict -and $deps.Count -eq 0 -and (Test-Restored)) { Add-Result 'restore' 'REUSED' 'packages are restored and newer than the project files' }
else { Invoke-Step 'restore' 'dotnet' @('restore', 'OpenVehicleLab.slnx', '--locked-mode') $deps }
Invoke-Step 'build' 'dotnet' @('build', 'OpenVehicleLab.slnx', '-c', $Configuration, '--no-restore') ($deps + 'restore')

# ------------------------------------------------------------------ 4 native fixtures
$shell = (Get-Process -Id $PID).Path
$producer = Join-Path $repoRoot ('firmware' + [IO.Path]::DirectorySeparatorChar + 'protocol' + [IO.Path]::DirectorySeparatorChar + 'build' + [IO.Path]::DirectorySeparatorChar + $(if ($isWin) { 'ovl_wire_fixture_producer.exe' } else { 'ovl_wire_fixture_producer' }))
$carSim = Join-Path $repoRoot ('firmware/app/car_reader/build/ovl_car_reader_sim' + $(if ($isWin) { '.exe' } else { '' }))
if (-not $ForceNative -and -not $Strict -and $deps.Count -eq 0 -and
    (Test-UpToDate @($producer, $carSim) @('firmware/protocol', 'firmware/app/car_reader', 'firmware/app/pretend_car', 'tools/build-native-fixtures.ps1'))) {
    Add-Result 'native' 'REUSED' 'fixtures are newer than their sources; native unit tests NOT rerun (-ForceNative to rebuild)'
} else {
    # Remove any stale producer first so a failed build can never be masked by a leftover binary.
    if (Test-Path -LiteralPath $producer) { Remove-Item -LiteralPath $producer -Force }
    Invoke-Step 'native' $shell @('-NoProfile', '-NonInteractive', '-File', (Join-Path $PSScriptRoot 'build-native-fixtures.ps1')) $deps `
        { param($l) if (Test-Path -LiteralPath $l) { (Select-String -LiteralPath $l -Pattern '(\d+)% tests passed.*' | Select-Object -Last 1 | ForEach-Object { $_.Matches[0].Value }) } }
}

# ------------------------------------------------------------------ 5 test projects
$testProjects = @(Get-ChildItem -Path (Join-Path $repoRoot 'tests') -Filter '*.csproj' -Recurse -Depth 2 | Sort-Object FullName)
if ($testProjects.Count -eq 0) { Add-Result 'tests:discover' 'FAIL' 'no test projects found under tests/' }
if (-not $Fast) {
    # Every test project is mandatory; interop tests need the native producer, so they depend on 'native'.
    Invoke-StepGroup @($testProjects | ForEach-Object {
        @{ N = "test:" + $_.BaseName; Exe = 'dotnet'; D = $deps + 'build' + 'native'; S = ${function:Summarize-DotnetTest}
            A = @('test', $_.FullName, '-c', $Configuration, '--no-build') }
    })
} else {
    Invoke-Step 'test:fast' 'dotnet' @('test', 'OpenVehicleLab.slnx', '-c', $Configuration, '--no-build', '--filter', 'TestCategory!=Slow') ($deps + 'build' + 'native')
    # One row for each project, so that a project that did not run cannot pass unseen.
    $fastLog = Join-Path $LogDir 'test_fast.out.log'
    if (Test-Path -LiteralPath $fastLog) {
        foreach ($proj in $testProjects) {
            $pattern = 'Failed:\s+(\d+), Passed:\s+(\d+), Skipped:\s+(\d+), Total:\s+(\d+).*\s' + [regex]::Escape($proj.BaseName) + '\.dll'
            $m = Select-String -LiteralPath $fastLog -Pattern $pattern | Select-Object -Last 1
            if (-not $m) { Add-Result ("test:" + $proj.BaseName) 'FAIL' 'no result for this project' ; continue }
            $g = $m.Matches[0].Groups
            $status = if ($g[1].Value -eq '0') { 'PASS' } else { 'FAIL' }
            Add-Result ("test:" + $proj.BaseName) $status "failed=$($g[1].Value) passed=$($g[2].Value) skipped=$($g[3].Value) total=$($g[4].Value) (without Slow)"
        }
    }
}

# ------------------------------------------------------------------ 6 python oracles
$oracles = @(
    @{ N = 'canonical-reference'; A = @('fixtures/synthetic/canonical-v1/reference_oracle.py', '--verify'); D = @() },
    @{ N = 'canonical-interpretation'; A = @('fixtures/synthetic/canonical-v1/interpretation_oracle.py', '--verify'); D = @() },
    @{ N = 'diagnostics'; A = @('fixtures/synthetic/diagnostics-v1/diagnostics_oracle.py', '--verify'); D = @() },
    @{ N = 'wire-golden'; A = @('fixtures/synthetic/wire-v1/wire_oracle.py', '--verify'); D = @() },
    @{ N = 'wire-firmware-capture'; A = @('fixtures/synthetic/wire-v1/firmware_capture_oracle.py', '--verify'); D = @() },
    @{ N = 'wire-native-decode'; A = @('fixtures/synthetic/wire-v1/wire_oracle.py', '--verify-native', $producer); D = @('native') }
)
# ------------------------------------------------------------------ 6b hardware safety guards (no hardware touched)
# Static no-transmit guard on the passive firmware, its planted-violation self-test, and the flash-tool refusal self-test.
$psExe = if (Get-Command pwsh -ErrorAction SilentlyContinue) { (Get-Command pwsh).Source } else { (Get-Command powershell).Source }
function Get-ScriptStep([string]$name, [string]$script, [switch]$SelfTest) {
    $a = @('-NoProfile', '-File', (Join-Path $repoRoot $script))
    if ($SelfTest) { $a += '-SelfTest' }
    return @{ N = $name; Exe = $psExe; A = $a; D = $deps }
}
# The two static checks are quick and run in both tiers.
$group = @(
    (Get-ScriptStep 'hw:check-no-tx' 'tools/check-no-tx.ps1'),
    (Get-ScriptStep 'hw:check-car-firmware' 'tools/check-car-firmware.ps1')
)
$fullOnly = @(
    (Get-ScriptStep 'hw:check-no-tx-selftest' 'tools/check-no-tx.ps1' -SelfTest),
    (Get-ScriptStep 'hw:check-car-firmware-selftest' 'tools/check-car-firmware.ps1' -SelfTest),
    (Get-ScriptStep 'hw:flash-bench-selftest' 'tools/flash-bench.ps1' -SelfTest),
    (Get-ScriptStep 'hw:new-firmware-manifest-selftest' 'tools/new-firmware-manifest.ps1' -SelfTest)
)
if ($isWin) {
    $fullOnly += @{ N = 'setup:install-car-app-selftest'; Exe = 'powershell'; D = $deps
        A = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repoRoot 'tools/install-car-app.ps1'), '-SelfTest') }
    $fullOnly += @{ N = 'setup:build-installer-selftest'; Exe = 'powershell'; D = $deps
        A = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $repoRoot 'tools/build-installer.ps1'), '-SelfTest') }
}
if ($Fast) {
    foreach ($o in $oracles) { Add-Result ("oracle:" + $o.N) 'SKIP' '(-Fast): NOT verified' }
    foreach ($step in $fullOnly) { Add-Result $step.N 'SKIP' '(-Fast): NOT verified' }
} else {
    foreach ($o in $oracles) {
        if ($python) { $group += @{ N = "oracle:" + $o.N; Exe = $python; A = @('-B') + $o.A; D = $deps + $o.D } }
        else { Add-Result ("oracle:" + $o.N) 'NOT RUN' 'python 3 missing' }
    }
    $group += $fullOnly
}
if (-not $isWin) {
    foreach ($n in @('setup:install-car-app-selftest', 'setup:build-installer-selftest')) {
        Add-Result $n 'SKIP' 'the installer needs Windows; NOT verified on this host'
    }
}
Invoke-StepGroup $group

# ------------------------------------------------------------------ 7 desktop smoke
if ($Fast) { Add-Result 'desktop-smoke' 'SKIP' '(-Fast): WPF replay/simulator smoke NOT verified' }
elseif ($SkipDesktopSmoke) { Add-Result 'desktop-smoke' 'SKIP' 'explicitly skipped (-SkipDesktopSmoke); WPF replay/simulator smoke NOT verified' }
elseif (-not $isWin) { Add-Result 'desktop-smoke' 'SKIP' 'WPF requires Windows; desktop smoke NOT verified on this host' }
else {
    Invoke-Step 'desktop-smoke' 'dotnet' @('run', '--file', (Join-Path $repoRoot 'tests\DesktopReplaySmoke.cs'), '-c', $Configuration) ($deps + 'restore' + 'build') `
        { param($l) if (Test-Path -LiteralPath $l) { (Get-Content -LiteralPath $l -Tail 1) } }
}

# ------------------------------------------------------------------ 8 car build
# Last and alone: it builds the referenced libraries into the same folders as the ordinary build.
if (-not $isWin) { Add-Result 'car:desktop' 'SKIP' 'the car build needs Windows; NOT verified on this host' }
else {
    $carTests = Join-Path $repoRoot 'tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj'
    Invoke-Step 'car:build' 'dotnet' @('build', $carTests, '-c', $Configuration, '-p:OvlCar=true') ($deps + 'build')
    $carArgs = @('test', $carTests, '-c', $Configuration, '-p:OvlCar=true', '--no-build')
    # Only what the car build has: the rest already ran in the ordinary build.
    $carOnly = 'FullyQualifiedName~.Car|FullyQualifiedName~Ble|FullyQualifiedName~UsbObd|FullyQualifiedName~Bluetooth|FullyQualifiedName~GuidedTest|FullyQualifiedName~ConnectWizard|FullyQualifiedName~Permission|FullyQualifiedName~FreeOfSerialPort|FullyQualifiedName~OrdinaryBuild'
    if ($Fast) { $carArgs += '--filter', "TestCategory!=Slow&($carOnly)" }
    elseif (-not $FullCarMatrix) { $carArgs += '--filter', $carOnly }
    Invoke-Step 'car:test' 'dotnet' $carArgs ($deps + 'car:build' + 'native') ${function:Summarize-DotnetTest}
}

# ------------------------------------------------------------------ report
Write-Host ''
Write-Host '================ verify-all summary ================'
$results | Format-Table Step, Status, Seconds, Detail -AutoSize -Wrap | Out-String -Width 220 | Write-Host
$nFail = @($results | Where-Object { $_.Status -in 'FAIL', 'NOT RUN' }).Count
$nSkip = @($results | Where-Object { $_.Status -eq 'SKIP' }).Count
$nPass = @($results | Where-Object { $_.Status -eq 'PASS' }).Count
Write-Host "passed=$nPass failed_or_not_run=$nFail skipped=$nSkip logs=$LogDir"
if ($nFail -gt 0) { Write-Host 'RESULT: FAILED'; exit 1 }
if ($nSkip -gt 0 -and $Strict) { Write-Host 'RESULT: FAILED (-Strict: skips not allowed)'; exit 1 }
if ($Fast) { Write-Host 'verify-all: -Fast is not the full verification. Run without it before a release or after changing firmware/, tools/, fixtures/, the wire protocol or storage.' }
if ($nSkip -gt 0) { Write-Host 'RESULT: PASSED WITH SKIPS (see SKIP rows: those areas were NOT verified)'; exit 0 }
Write-Host 'RESULT: PASSED'
exit 0
