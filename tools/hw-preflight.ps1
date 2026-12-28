<#
.SYNOPSIS
  Read-only hardware preflight for the Gate G1 bench. Opens NO serial port and changes NOTHING.

.DESCRIPTION
  Reports:
    1. USB serial devices seen by Windows PnP (names and VID/PID only, no port open).
    2. Whether the esptool package is importable (importlib lookup only; esptool is never run).
    3. Whether the firmware manifest (schema 2) exists and, for every declared board, the artifact set is
       COMPLETE and consistent: current commit, roles, offsets, partition bounds, flash capacity, contained
       paths, sizes and SHA-256 hashes. A partial set fails.
    3b. Whether an owner-held approval record (outside the repository) holds a separate entry for each
       physical operation (identify, backup, write) per board. Presence only; this tool grants nothing.
    4. The owner sign-off state in docs/tasks/OVL-007-G1-BENCH-CHECKPOINT.md (row 16).
  Exit 0 only when every check passes. Exit 1 otherwise. Even on exit 0 this tool never flashes.

.PARAMETER Root       Repository root (default: parent of this script).
.PARAMETER Manifest   Schema 2 firmware manifest (default: <Root>/build/firmware-manifest.json). Made by tools/new-firmware-manifest.ps1;
                  see docs/hardware/FIRMWARE_MANIFEST.md and docs/hardware/G1_STAGED_APPROVALS_PROPOSAL.md.
.PARAMETER ApprovalFile Optional approval file (schema 1, per-action records with device identity) kept outside the repository.
#>
[CmdletBinding()]
param(
    [string]$Root = (Join-Path $PSScriptRoot '..'),
    [string]$Manifest,
    [string]$ApprovalFile
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root = (Resolve-Path -LiteralPath $Root).Path
. (Join-Path $PSScriptRoot 'artifact-policy.ps1')
if (-not $Manifest) { $Manifest = Join-Path $Root 'build\firmware-manifest.json' }
$checkpoint = Join-Path $Root 'docs\tasks\OVL-007-G1-BENCH-CHECKPOINT.md'
$problems = New-Object System.Collections.Generic.List[string]

Write-Host '== 1. USB serial devices (PnP only; no port opened)'
$devices = Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
    Where-Object { $_.InstanceId -match 'VID_(303A|1A86)' } |
    Select-Object -Property Status, Class, FriendlyName, InstanceId
if ($devices) { $devices | Format-Table -AutoSize | Out-String | Write-Host } else { Write-Host '  no Espressif (303A) or CH343 (1A86) devices present' }

Write-Host '== 2. esptool package (lookup only; esptool is not run)'
$spec = & python -c "import importlib.util as u; print('found' if u.find_spec('esptool') else 'absent')" 2>&1
if ($LASTEXITCODE -eq 0 -and "$spec" -match 'found') { Write-Host '  esptool package importable' } else { $problems.Add('esptool package not importable by python') }

$head = (& git -C $Root rev-parse HEAD 2>$null)
if ($LASTEXITCODE -ne 0) { $head = '' }
Write-Host '== 3. Firmware manifest and COMPLETE artifact set (per declared board)'
$boardsToCheck = @()
$manifestSha = ''
if (-not (Test-Path -LiteralPath $Manifest -PathType Leaf)) {
    $problems.Add("manifest missing: $Manifest (make it with tools/new-firmware-manifest.ps1; see docs/hardware/FIRMWARE_MANIFEST.md)")
} else {
    $names = Get-ManifestBoardNames $Manifest
    if ($names.Error) { $problems.Add($names.Error) } else { $boardsToCheck = @($names.Boards) }
    if ($boardsToCheck.Count -eq 0 -and $problems.Count -eq 0) { $problems.Add('manifest declares no boards') }
    foreach ($b in $boardsToCheck) {
        $set = Test-ArtifactSet -ManifestPath $Manifest -Board $b -ExpectedCommit ([string]$head) -Root (Join-Path $Root 'build')
        if ($set.Error) { $problems.Add("board ${b}: $($set.Error)"); continue }
        $manifestSha = $set.ManifestSha256
        Write-Host "  board $b OK: $($set.Items.Count) roles, flash $($set.FlashBytes) bytes, manifest sha256 $($set.ManifestSha256)"
        foreach ($i in $set.Items) { Write-Host ("    {0,-16} 0x{1:x} size {2} {3}" -f $i.Role, $i.Offset, $i.Size, $i.Sha) }
    }
}

Write-Host '== 3b. Per-action approvals (presence and consistency only; nothing is granted here)'
foreach ($b in 'A', 'B') {
    foreach ($act in 'identify', 'backup', 'write') {
        $ap = Test-Approval -ApprovalFile $ApprovalFile -Action $act -Board $b -RepoRoot $Root -Commit ([string]$head) -ManifestSha256 $manifestSha
        if ($ap.Error) { Write-Host "  board $b $act : BLOCKED ($($ap.Error))"; $problems.Add("approval for $act on board ${b}: $($ap.Error)") } else { Write-Host "  board $b $act : record present and well-formed" }
    }
}
Write-Host '  (each action needs its own record; flash-bench re-checks per action, binds the manifest hash, and compares the record'
Write-Host '   device identity, chip ID and flash size with the unit on -Port. This preflight has no port and does not check those.)'

Write-Host '== 4. Owner sign-off (checkpoint item 16)'
if (-not (Test-Path -LiteralPath $checkpoint)) {
    $problems.Add("checkpoint missing: $checkpoint")
} else {
    $row = Get-Content -LiteralPath $checkpoint | Where-Object { $_ -match '^\|\s*16\s*\|' } | Select-Object -First 1
    $status = if ($row) { (($row -split '\|')[-2]).Trim() } else { '' }
    Write-Host "  item 16 status: '$status'"
    if ($status -ne 'GIVEN') { $problems.Add("owner sign-off not GIVEN (status '$status'); flashing and powering are blocked") }
}

if ($problems.Count -gt 0) {
    Write-Host "PREFLIGHT: FAIL ($($problems.Count) blocker(s)):"
    $problems | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host 'PREFLIGHT: PASS. Nothing was flashed or opened by this check.'
exit 0
