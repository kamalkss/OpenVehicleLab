<#
.SYNOPSIS
  Static guard: the car reader firmware stays listen-only unless transmit is switched on by name, and has one send path.
.DESCRIPTION
  Source check only. It does not replace the bench tests or the electrical review in docs/agents/REAL_VEHICLE_PLAN.md.
  Exit codes: 0 passed | 1 violation | 2 self-test failed
#>
[CmdletBinding()]
param([string]$Root = (Join-Path $PSScriptRoot '..'), [switch]$SelfTest)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Test-CarTree([string]$Dir) {
    $bad = [System.Collections.Generic.List[string]]::new()
    $kconfig = Get-Content -LiteralPath (Join-Path $Dir 'main/Kconfig.projbuild') -Raw
    foreach ($o in 'OVL_CAR_ACTIVE_READS', 'OVL_CAR_FLOW_CONTROL') {
        if ($kconfig -notmatch "(?s)config $o\b(?:(?!\bconfig\b).)*?default n") { $bad.Add("$o does not default to off") }
    }
    if ($kconfig -match 'default y') { $bad.Add('an option defaults to on') }
    if ((Get-Content -LiteralPath (Join-Path $Dir 'sdkconfig.defaults') -Raw) -match 'CONFIG_OVL_CAR') {
        $bad.Add('sdkconfig.defaults changes a transmit option')
    }

    $code = ''
    foreach ($f in Get-ChildItem -LiteralPath (Join-Path $Dir 'main') -Recurse -File -Include *.c, *.cpp, *.h, *.hpp) {
        $code += [regex]::Replace((Get-Content -LiteralPath $f.FullName -Raw), '(?s)/\*.*?\*/|//[^\r\n]*', ' ') + "`n"
    }
    # What is left when the option is off must hold no way to transmit.
    $off = [System.Text.StringBuilder]::new()
    $stack = [System.Collections.Generic.Stack[string]]::new()
    foreach ($line in $code -split "`r?`n") {
        if ($line -match '^\s*#\s*if') { $stack.Push($(if ($line -match '^\s*#\s*if\s+CONFIG_OVL_CAR_ACTIVE_READS\s*$') { 'on' } else { 'any' })) }
        elseif ($line -match '^\s*#\s*else') { if ($stack.Pop() -eq 'on') { $stack.Push('off') } else { $stack.Push('any') } }
        elseif ($line -match '^\s*#\s*endif') { [void]$stack.Pop() }
        elseif (-not $stack.Contains('on')) { [void]$off.AppendLine($line) }
    }
    foreach ($t in 'twai_transmit\w*', 'TWAI_MODE_NORMAL', 'Beat\s*\(') {
        if ($off.ToString() -match "\b$t") { $bad.Add("'$t' is present with transmit switched off") }
    }
    foreach ($t in 'TWAI_MODE_NO_ACK', 'twai_initiate_recovery\w*', 'ledc_\w+', 'rmt_\w+') {
        if ($code -match "\b$t\b") { $bad.Add("forbidden '$t'") }
    }
    if ([regex]::Matches($code, '\btwai_transmit\w*\s*\(').Count -ne 1) { $bad.Add('expected exactly one transmit call') }
    if ([regex]::Matches($code, '\.ss\s*=').Count -ne 1 -or $code -notmatch '\.ss\s*=\s*1U\s*;') { $bad.Add('single-attempt flag missing or changed') }
    return , $bad
}

# The reader listens before it asks and never acknowledges while listening. A pretend car that needs an acknowledgement
# would raise bus errors on a two-board bench, and one bus error stops the reader.
function Test-PretendCar([string]$File) {
    $code = [regex]::Replace((Get-Content -LiteralPath $File -Raw), '(?s)/\*.*?\*/|//[^\r\n]*', ' ')
    $modes = @([regex]::Matches($code, '\bTWAI_MODE_\w+') | ForEach-Object Value)
    if (($modes -join ',') -ceq 'TWAI_MODE_NO_ACK') { return , @() }
    return , @("the pretend car must use TWAI_MODE_NO_ACK only (found '$($modes -join ',')')")
}

$dir = Join-Path $Root 'firmware/esp32s3_vehicle_reader'
$pretend = Join-Path $Root 'firmware/esp32s3_pretend_car/main/app_main.cpp'
if ($SelfTest) {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('ovl-car-guard-' + [Guid]::NewGuid().ToString('N'))
    try {
        Copy-Item -LiteralPath $dir -Destination $tmp -Recurse
        if ((Test-CarTree $tmp).Count -ne 0) { Write-Host 'check-car-firmware self-test: clean copy failed'; exit 2 }
        $main = 'main/app_main.cpp'; $kc = 'main/Kconfig.projbuild'
        $plants = @(
            @($kc, 'default n', 'default y'), @('sdkconfig.defaults', 'CONFIG_IDF', "CONFIG_OVL_CAR_ACTIVE_READS=y`nCONFIG_IDF"),
            @($main, 'message.ss = 1U;', 'message.ss = 0U;'), @($main, 'return Start(TWAI_MODE_LISTEN_ONLY, 0U);', 'return Start(TWAI_MODE_NORMAL, 0U);'),
            @($main, 'IdlePinsRecessive();', 'twai_message_t m{}; twai_transmit(&m, 0);'))
        foreach ($p in $plants) {
            $file = Join-Path $tmp $p[0]; $orig = Get-Content -LiteralPath $file -Raw
            $changed = $orig.Replace($p[1], $p[2])
            if ($changed -ceq $orig) { Write-Host "self-test: could not plant '$($p[2])'"; exit 2 }
            Set-Content -LiteralPath $file -Value $changed -NoNewline
            if ((Test-CarTree $tmp).Count -eq 0) { Write-Host "self-test: missed '$($p[2])'"; exit 2 }
            Set-Content -LiteralPath $file -Value $orig -NoNewline
        }
        $file = Join-Path $tmp 'pretend.cpp'; $orig = Get-Content -LiteralPath $pretend -Raw
        $changed = $orig.Replace('TWAI_MODE_NO_ACK', 'TWAI_MODE_NORMAL')
        if ($changed -ceq $orig) { Write-Host 'self-test: could not plant the pretend-car mode'; exit 2 }
        Set-Content -LiteralPath $file -Value $changed -NoNewline
        if ((Test-PretendCar $file).Count -eq 0) { Write-Host 'self-test: missed the pretend-car mode'; exit 2 }
        Write-Host "check-car-firmware self-test PASSED ($($plants.Count + 1) planted violations caught)."; exit 0
    } finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}
$found = Test-CarTree $dir
foreach ($problem in (Test-PretendCar $pretend)) { $found.Add($problem) }
if ($found.Count) { Write-Host 'check-car-firmware: FAIL'; $found | ForEach-Object { Write-Host "  $_" }; exit 1 }
Write-Host 'check-car-firmware: PASS (listen-only by default; one single-attempt send path).'; exit 0
