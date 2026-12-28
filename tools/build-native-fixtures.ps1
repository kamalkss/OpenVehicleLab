<#
.SYNOPSIS
  Builds the native C++ OVL-WIRE-1 fixture producer and runs the native unit tests.

.DESCRIPTION
  Local, offline, software-only. Uses the existing firmware/protocol/CMakeLists.txt
  (no new build system, no firmware source change). Output goes to the gitignored
  firmware/protocol/build/ directory, which is where the C# interop tests look first
  (tests also honour OVL_NATIVE_PRODUCER_PATH).

  Toolchain discovery (first match wins):
    1. A C++ compiler already on PATH (cl from a Developer prompt, or g++/clang++) plus cmake.
    2. Windows: Visual Studio / Build Tools located with vswhere (override with
       OVL_VSWHERE), its vcvars64.bat environment, and cmake (PATH or VS-bundled).
  Nothing is installed or downloaded. If no toolchain is found the script FAILS (exit 2)
  with install guidance; it never reports success without a producer binary.

  Exit codes: 0 ok | 2 missing prerequisite | 3 configure/compile failure |
              4 native unit tests failed | 5 producer binary missing after build

.PARAMETER BuildDir
  Build directory. Must be inside firmware/protocol/ of this repository checkout.

.PARAMETER Clean
  Delete the build directory first (only if it is inside this checkout) for a from-scratch build.
#>
[CmdletBinding()]
param(
    [string]$BuildDir,
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$srcDir = Join-Path $repoRoot (Join-Path 'firmware' 'protocol')
if (-not $BuildDir) { $BuildDir = Join-Path $srcDir 'build' }
$BuildDir = [System.IO.Path]::GetFullPath($BuildDir)
$isWin = $env:OS -eq 'Windows_NT'
$exeName = if ($isWin) { 'ovl_wire_fixture_producer.exe' } else { 'ovl_wire_fixture_producer' }

function Fail([int]$code, [string]$msg) {
    [Console]::Error.WriteLine("build-native-fixtures: ERROR: $msg")
    exit $code
}

# --- safety: never delete or build outside this checkout's firmware/protocol -----------
$srcPrefix = $srcDir.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
if (-not ($BuildDir + [System.IO.Path]::DirectorySeparatorChar).StartsWith($srcPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
    $BuildDir.TrimEnd('\', '/') -eq $srcDir.TrimEnd('\', '/')) {
    Fail 2 "BuildDir '$BuildDir' must be a sub-directory of '$srcDir'."
}
if (-not (Test-Path (Join-Path $srcDir 'CMakeLists.txt'))) { Fail 2 "Missing '$srcDir\CMakeLists.txt'." }

# --- toolchain discovery -----------------------------------------------------------------
function Find-OnPath([string[]]$names) {
    foreach ($n in $names) { $c = Get-Command $n -ErrorAction SilentlyContinue | Select-Object -First 1; if ($c) { return $c.Source } }
    return $null
}

function Import-VcVars {
    $vswhere = $env:OVL_VSWHERE
    if (-not $vswhere) { $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe' }
    if (-not (Test-Path -LiteralPath $vswhere)) { return $null }
    $installs = @(& $vswhere -all -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null)
    foreach ($inst in ($installs | Where-Object { $_ } | Sort-Object -Descending)) {
        $vcvars = Join-Path $inst 'VC\Auxiliary\Build\vcvars64.bat'
        if (-not (Test-Path -LiteralPath $vcvars)) { continue }
        # A temp .cmd avoids cmd.exe quoting problems with spaces/parentheses in the VS path.
        $tmpCmd = Join-Path ([IO.Path]::GetTempPath()) ("ovl-vcvars-" + [Guid]::NewGuid().ToString('N') + '.cmd')
        try {
            Set-Content -LiteralPath $tmpCmd -Value @('@echo off', "call `"$vcvars`" >nul 2>&1", 'if errorlevel 1 exit /b 1', 'set') -Encoding ascii
            $dump = & cmd.exe /d /c $tmpCmd
            $vcvarsExit = $LASTEXITCODE
        } finally { Remove-Item -LiteralPath $tmpCmd -Force -ErrorAction SilentlyContinue }
        if ($vcvarsExit -ne 0) { continue }
        foreach ($line in $dump) {
            $i = $line.IndexOf('=')
            if ($i -gt 0) { [Environment]::SetEnvironmentVariable($line.Substring(0, $i), $line.Substring($i + 1), 'Process') }
        }
        return $inst
    }
    return $null
}

$vsInstall = $null
$compiler = Find-OnPath @('cl', 'c++', 'g++', 'clang++')
if (-not $compiler -and $isWin) {
    $vsInstall = Import-VcVars
    if ($vsInstall) { $compiler = Find-OnPath @('cl') }
}
if (-not $compiler) {
    Fail 2 ("No C++ compiler found (looked for cl/c++/g++/clang++ on PATH and, on Windows, a Visual Studio install with the 'Desktop development with C++' / VC.Tools.x86.x64 component via vswhere). " +
        "Install Visual Studio Build Tools (C++ workload), or put g++/clang++ and cmake on PATH, then re-run. The native fixture is MANDATORY for the interop tests; they will fail without it.")
}

$cmake = Find-OnPath @('cmake')
if (-not $cmake -and $vsInstall) {
    $bundled = Join-Path $vsInstall 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
    if (Test-Path -LiteralPath $bundled) {
        $cmake = $bundled
        $ninjaDir = Join-Path $vsInstall 'Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja'
        if (Test-Path -LiteralPath $ninjaDir) { $env:PATH = "$ninjaDir$([IO.Path]::PathSeparator)$env:PATH" }
    }
}
if (-not $cmake) { Fail 2 "cmake not found on PATH or in the Visual Studio install. Install CMake (>= 3.16) and re-run." }

$generator = if (Find-OnPath @('ninja')) { 'Ninja' } elseif ($compiler -match '(^|[\\/])cl(\.exe)?$') { 'NMake Makefiles' } else { 'Unix Makefiles' }
Write-Host "build-native-fixtures: compiler=$compiler"
Write-Host "build-native-fixtures: cmake=$cmake generator=$generator"
Write-Host "build-native-fixtures: source=$srcDir"
Write-Host "build-native-fixtures: build=$BuildDir"

# --- build ---------------------------------------------------------------------------------
if ($Clean -and (Test-Path -LiteralPath $BuildDir)) {
    Remove-Item -LiteralPath $BuildDir -Recurse -Force
}

# A CMake cache created for a different source dir/generator (e.g. copied worktree) cannot be reused.
$cache = Join-Path $BuildDir 'CMakeCache.txt'
if (Test-Path -LiteralPath $cache) {
    $homeLine = (Select-String -LiteralPath $cache -Pattern '^CMAKE_HOME_DIRECTORY:INTERNAL=(.*)$' | Select-Object -First 1)
    $genLine = (Select-String -LiteralPath $cache -Pattern '^CMAKE_GENERATOR:INTERNAL=(.*)$' | Select-Object -First 1)
    $cachedHome = if ($homeLine) { $homeLine.Matches[0].Groups[1].Value } else { '' }
    $cachedGen = if ($genLine) { $genLine.Matches[0].Groups[1].Value } else { '' }
    $sameHome = $cachedHome -and ([System.IO.Path]::GetFullPath($cachedHome).TrimEnd('\', '/') -ieq $srcDir.TrimEnd('\', '/'))
    if (-not $sameHome -or $cachedGen -ne $generator) {
        Write-Host "build-native-fixtures: discarding stale CMake cache (home='$cachedHome' generator='$cachedGen')."
        Remove-Item -LiteralPath $BuildDir -Recurse -Force
    }
}

& $cmake -S $srcDir -B $BuildDir -G $generator -DCMAKE_BUILD_TYPE=Release
if ($LASTEXITCODE -ne 0) { Fail 3 "cmake configure failed (exit $LASTEXITCODE)." }

& $cmake --build $BuildDir
if ($LASTEXITCODE -ne 0) { Fail 3 "native compilation failed (exit $LASTEXITCODE). Output above is the compiler diagnostics." }

# --- native unit tests (firmware/protocol/tests/protocol_tests.cpp) -----------------------
$ctest = Join-Path (Split-Path -Parent $cmake) ($(if ($isWin) { 'ctest.exe' } else { 'ctest' }))
if (-not (Test-Path -LiteralPath $ctest)) { $ctest = Find-OnPath @('ctest') }
if (-not $ctest) { Fail 2 "ctest not found next to cmake or on PATH." }
& $ctest --test-dir $BuildDir --output-on-failure --no-tests=error
if ($LASTEXITCODE -ne 0) { Fail 4 "native C++ unit tests failed (ctest exit $LASTEXITCODE)." }

# --- postcondition: the binary the C# tests look for must exist ---------------------------
$producer = Join-Path $BuildDir $exeName
if (-not (Test-Path -LiteralPath $producer)) { Fail 5 "Build reported success but '$producer' does not exist." }
# --- car reader engine, its tests and the PC simulator used by the C# end-to-end tests ------
$carSrc = Join-Path $repoRoot 'firmware/app/car_reader'
$carBuild = Join-Path $carSrc 'build'
if (Test-Path -LiteralPath $carBuild) { Remove-Item -LiteralPath $carBuild -Recurse -Force }
& $cmake -S $carSrc -B $carBuild -G $generator -DCMAKE_BUILD_TYPE=Release
if ($LASTEXITCODE -ne 0) { Fail 3 "car reader cmake configure failed (exit $LASTEXITCODE)." }
& $cmake --build $carBuild
if ($LASTEXITCODE -ne 0) { Fail 3 "car reader compilation failed (exit $LASTEXITCODE)." }
& $ctest --test-dir $carBuild --output-on-failure --no-tests=error
if ($LASTEXITCODE -ne 0) { Fail 4 "car reader native tests failed (ctest exit $LASTEXITCODE)." }
$carSim = Join-Path $carBuild $(if ($isWin) { 'ovl_car_reader_sim.exe' } else { 'ovl_car_reader_sim' })
if (-not (Test-Path -LiteralPath $carSim)) { Fail 5 "Build reported success but '$carSim' does not exist." }

Write-Host "build-native-fixtures: OK producer=$producer"
exit 0
