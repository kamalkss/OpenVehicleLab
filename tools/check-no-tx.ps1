<#
.SYNOPSIS
  Static guard: the passive CAN firmware must never be able to transmit on the bus (Gate G1/G2 passive safety).

.DESCRIPTION
  Scans firmware/esp32s3_passive_can (main + components, not build output) after stripping
  block (/* ... */) and line (// ...) comments for:
    FORBIDDEN  twai_transmit*, TWAI_MODE_NORMAL, TWAI_MODE_NO_ACK, twai_initiate_recovery,
               twai_reconfigure_alerts, TWAI_IO_UNUSED, any post-assignment .tx_io = or .mode =
               override, any non-zero tx_queue_len, or any TWAI_GENERAL_CONFIG_DEFAULT(...) whose
               first argument is not kTwaiIsolatedDummyTxGpio or third argument is not
               TWAI_MODE_LISTEN_ONLY (including multiline spans).
    REQUIRED   Exactly one centralized definition:
                 constexpr gpio_num_t kTwaiIsolatedDummyTxGpio = GPIO_NUM_11;
               and TWAI_MODE_LISTEN_ONLY, TWAI_GENERAL_CONFIG_DEFAULT(kTwaiIsolatedDummyTxGpio, ...),
               and tx_queue_len = 0/0U in the passive app.
  This is a source-level guard only. It does not replace the independent bus observation required by SAFETY.md.

.PARAMETER Root      Repository root (default: parent of this script).
.PARAMETER SelfTest  Plant violations in temporary copies and check the guard catches them.

  Exit codes: 0 guard passed | 1 violation found | 2 guard self-test failed
#>
[CmdletBinding()]
param(
    [string]$Root = (Join-Path $PSScriptRoot '..'),
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$forbidden = @(
    'twai_transmit',
    'twai_transmit_v2',
    'TWAI_MODE_NORMAL',
    'TWAI_MODE_NO_ACK',
    'twai_initiate_recovery',
    'twai_reconfigure_alerts',
    'TWAI_IO_UNUSED'
)

function Test-PassiveTree {
    param([string]$AppDir)

    $violations = New-Object System.Collections.Generic.List[string]
    $files = Get-ChildItem -LiteralPath $AppDir -Recurse -File -Include *.cpp, *.c, *.h, *.hpp |
        Where-Object { $_.FullName -notmatch '[\\/]build[\\/]' }

    if (-not $files) {
        $violations.Add("no source files found under $AppDir (guard cannot prove anything)")
        return , $violations
    }

    $strippedByFile = @{}
    $configCallCount = 0
    $zeroTxQueueCount = 0
    $isolatedConstAssignCount = 0
    $isolatedConstValidCount = 0

    foreach ($f in $files) {
        $raw = Get-Content -LiteralPath $f.FullName -Raw
        if ($null -eq $raw) { $raw = '' }

        # Strip block comments (/* ... */) and line comments (// ...) in one left-to-right pass.
        $code = [regex]::Replace($raw, '(?s)/\*.*?\*/|//[^\r\n]*', ' ')
        $strippedByFile[$f.FullName] = $code

        foreach ($tok in $forbidden) {
            if ($code -match "\b$tok\b") {
                $violations.Add("$($f.FullName): forbidden '$tok'")
            }
        }

        # Forbid any post-assignment or designated-initializer .tx_io = or .mode = overrides.
        if ($code -match '(?:\.|->)\s*tx_io\s*=') {
            $violations.Add("$($f.FullName): forbidden .tx_io override")
        }
        if ($code -match '(?:\.|->)\s*mode\s*=') {
            $violations.Add("$($f.FullName): forbidden .mode override")
        }

        # Validate all tx_queue_len assignments are strictly 0 or 0U.
        $txqMatches = [regex]::Matches($code, '(?:\.|->)\s*tx_queue_len\s*=\s*([^;]+);')
        foreach ($m in $txqMatches) {
            $rhs = $m.Groups[1].Value.Trim()
            if ($rhs -notmatch '^0[uU]?$') {
                $violations.Add("$($f.FullName): non-zero tx_queue_len ('$rhs')")
            } else {
                $zeroTxQueueCount++
            }
        }

        # Validate all TWAI_GENERAL_CONFIG_DEFAULT(...) calls, including multiline spans.
        $openMatches = [regex]::Matches($code, '\bTWAI_GENERAL_CONFIG_DEFAULT\s*\(')
        $cfgMatches = [regex]::Matches($code, '(?s)\bTWAI_GENERAL_CONFIG_DEFAULT\s*\(([^)]*)\)')
        if ($openMatches.Count -ne $cfgMatches.Count) {
            $violations.Add("$($f.FullName): malformed or nested TWAI_GENERAL_CONFIG_DEFAULT(...) call")
        }
        foreach ($m in $cfgMatches) {
            $configCallCount++
            $args = $m.Groups[1].Value -split ','
            if ($args.Count -lt 3) {
                $violations.Add("$($f.FullName): TWAI_GENERAL_CONFIG_DEFAULT has fewer than 3 arguments")
                continue
            }
            $txArg = $args[0].Trim()
            $modeArg = $args[2].Trim()
            if ($txArg -cne 'kTwaiIsolatedDummyTxGpio') {
                $violations.Add("$($f.FullName): TWAI_GENERAL_CONFIG_DEFAULT TX pin '$txArg' is not centralized kTwaiIsolatedDummyTxGpio")
            }
            if ($modeArg -cne 'TWAI_MODE_LISTEN_ONLY') {
                $violations.Add("$($f.FullName): TWAI_GENERAL_CONFIG_DEFAULT mode '$modeArg' is not TWAI_MODE_LISTEN_ONLY")
            }
        }

        # Count all assignments to kTwaiIsolatedDummyTxGpio and verify strict GPIO_NUM_11 definition.
        $isolatedConstAssignCount += ([regex]::Matches($code, '\bkTwaiIsolatedDummyTxGpio\s*=')).Count
        $isolatedConstValidCount += ([regex]::Matches($code, '\bconstexpr\s+gpio_num_t\s+kTwaiIsolatedDummyTxGpio\s*=\s*GPIO_NUM_11\s*;')).Count
    }

    $all = ($strippedByFile.Values -join "`n")
    if ($all -notmatch '\bTWAI_MODE_LISTEN_ONLY\b') {
        $violations.Add("required TWAI_MODE_LISTEN_ONLY not found")
    }
    if ($isolatedConstAssignCount -ne 1 -or $isolatedConstValidCount -ne 1) {
        $violations.Add("required exactly 1 centralized 'constexpr gpio_num_t kTwaiIsolatedDummyTxGpio = GPIO_NUM_11;' (found assign=$isolatedConstAssignCount, valid=$isolatedConstValidCount)")
    }
    if ($configCallCount -lt 1) {
        $violations.Add("required TWAI_GENERAL_CONFIG_DEFAULT(kTwaiIsolatedDummyTxGpio, ..., TWAI_MODE_LISTEN_ONLY) not found")
    }
    if ($zeroTxQueueCount -lt 1) {
        $violations.Add("required tx_queue_len = 0U not found")
    }

    return , $violations
}

$passive = Join-Path $Root 'firmware\esp32s3_passive_can'
if ($SelfTest) {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('ovl-notx-' + [Guid]::NewGuid().ToString('N').Substring(0, 10))
    try {
        Copy-Item -LiteralPath $passive -Destination $tmp -Recurse
        $appMain = Join-Path $tmp 'main\app_main.cpp'
        $origContent = Get-Content -LiteralPath (Join-Path $passive 'main\app_main.cpp') -Raw

        # Baseline copy must pass.
        $base = Test-PassiveTree -AppDir $tmp
        if ($base.Count -ne 0) {
            Write-Host "check-no-tx self-test: baseline copy unexpectedly failed:"; $base | ForEach-Object { Write-Host "  $_" }
            exit 2
        }

        # Block comment containing forbidden tokens must still pass (comment stripping sanity check).
        Set-Content -LiteralPath $appMain -Value ($origContent + "`n/* twai_transmit TWAI_MODE_NORMAL .tx_io = GPIO_NUM_5 */`n") -NoNewline
        $commentCheck = Test-PassiveTree -AppDir $tmp
        if ($commentCheck.Count -ne 0) {
            Write-Host "check-no-tx self-test: block comment stripping unexpectedly failed:"; $commentCheck | ForEach-Object { Write-Host "  $_" }
            exit 2
        }

        # Planted violations must each be caught.
        $plants = @(
            @{ Name = 'twai_transmit call'; Add = "`nvoid planted() { twai_message_t m{}; (void)twai_transmit(&m, 0); }`n" },
            @{ Name = 'twai_transmit_v2 call'; Add = "`nvoid planted_v2() { twai_message_t m{}; (void)twai_transmit_v2(nullptr, &m, 0); }`n" },
            @{ Name = 'TWAI_MODE_NORMAL'; Add = "`nstatic const auto kPlantedMode = TWAI_MODE_NORMAL;`n" },
            @{ Name = 'TWAI_MODE_NO_ACK'; Add = "`nstatic const auto kPlantedNoAck = TWAI_MODE_NO_ACK;`n" },
            @{ Name = 'twai_initiate_recovery'; Add = "`nvoid planted_rec() { (void)twai_initiate_recovery(); }`n" },
            @{ Name = 'twai_reconfigure_alerts'; Add = "`nvoid planted_alerts() { (void)twai_reconfigure_alerts(0, nullptr); }`n" },
            @{ Name = 'TX pin -1'; Add = "`nstatic auto kPlantedNeg1 = TWAI_GENERAL_CONFIG_DEFAULT(-1, GPIO_NUM_4, TWAI_MODE_LISTEN_ONLY);`n" },
            @{ Name = 'TX pin TWAI_IO_UNUSED'; Add = "`nstatic auto kPlantedUnused = TWAI_GENERAL_CONFIG_DEFAULT(TWAI_IO_UNUSED, GPIO_NUM_4, TWAI_MODE_LISTEN_ONLY);`n" },
            @{ Name = 'TX pin connected GPIO5'; Add = "`nstatic auto kPlantedGpio5 = TWAI_GENERAL_CONFIG_DEFAULT(GPIO_NUM_5, GPIO_NUM_4, TWAI_MODE_LISTEN_ONLY);`n" },
            @{ Name = 'TX pin raw GPIO_NUM_11 bypassing constant'; Add = "`nstatic auto kPlantedRaw11 = TWAI_GENERAL_CONFIG_DEFAULT(GPIO_NUM_11, GPIO_NUM_4, TWAI_MODE_LISTEN_ONLY);`n" },
            @{ Name = 'multiline TWAI_GENERAL_CONFIG_DEFAULT'; Add = "`nstatic auto kPlantedMultiline = TWAI_GENERAL_CONFIG_DEFAULT(`n    GPIO_NUM_5,`n    GPIO_NUM_4,`n    TWAI_MODE_LISTEN_ONLY);`n" },
            @{ Name = 'post-config .tx_io override'; Add = "`nvoid planted_override(twai_general_config_t& cfg) { cfg.tx_io = GPIO_NUM_5; }`n" },
            @{ Name = 'non-zero tx_queue_len'; Add = "`nvoid planted_txq(twai_general_config_t& cfg) { cfg.tx_queue_len = 1U; }`n" },
            @{ Name = 'duplicate kTwaiIsolatedDummyTxGpio'; Add = "`nconstexpr gpio_num_t kTwaiIsolatedDummyTxGpio = GPIO_NUM_5;`n" },
            @{ Name = 'code after block comment'; Add = "`nvoid planted_after_comment() { /* harmless */ twai_message_t m{}; (void)twai_transmit(&m, 0); }`n" }
        )
        $missed = @()
        foreach ($p in $plants) {
            Set-Content -LiteralPath $appMain -Value ($origContent + $p.Add) -NoNewline
            $r = Test-PassiveTree -AppDir $tmp
            if ($r.Count -eq 0) { $missed += $p.Name }
        }
        if ($missed.Count -gt 0) {
            Write-Host "check-no-tx self-test FAILED: guard missed: $($missed -join ', ')"
            exit 2
        }
        Write-Host "check-no-tx self-test PASSED ($($plants.Count) planted violations caught, baseline + block-comment clean)."
        exit 0
    }
    finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$violations = Test-PassiveTree -AppDir $passive
if ($violations.Count -gt 0) {
    Write-Host "check-no-tx: FAIL ($($violations.Count) violation(s)):"
    $violations | ForEach-Object { Write-Host "  $_" }
    exit 1
}
Write-Host "check-no-tx: PASS (passive app has no transmit path; TWAI listen-only, isolated dummy TX GPIO11)."
exit 0
