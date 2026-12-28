<#
.SYNOPSIS
  Guarded esptool wrapper for the Gate G1 bench. DRY RUN BY DEFAULT. Refuses erase and eFuse operations.

.DESCRIPTION
  Actions (closed set):
    identify   esptool flash_id                                  (read-only)
    backup     esptool read_flash <offset> <size> <file>         (read-only; file outside the repository; size = manifest flash capacity)
    write      esptool write_flash <manifest offsets/files>      (writes flash; needs approval, item 16 GIVEN, complete verified set, matching backup)
  Anything else (erase_flash, erase_region, burn_efuse, write_flash to unknown offsets, ...) is refused.
  Without -Execute the tool only PRINTS the esptool command. -Execute is needed to run it, and 'write' also
  requires the checkpoint item 16 to read GIVEN and every manifest hash to match.
  EVERY action (identify, backup, write) needs its own approval entry; one never covers another. Records are
  strictly typed, at most 24 hours long and name the USB device, and backup and write also name the chip ID and flash size.
  With -Execute every check (files re-read and re-hashed, approval, device) runs a second time immediately before esptool starts.
  A record only has to be present and consistent: the script cannot grant permission (see
  docs/hardware/G1_STAGED_APPROVALS_PROPOSAL.md). Policy lives in tools/artifact-policy.ps1.

.PARAMETER Action     identify | backup | write
.PARAMETER Port       Serial port, COM1 to COM999 (owner-supplied; never guessed). The approval's USB device identity must match the unit
                  on this port, found by a read-only PnP lookup that never opens the port.
.PARAMETER Board      'A' (passive node, ESP32-S3) or 'B' (sender or pretend car, ESP32-S3). Selects the esptool --chip value.
.PARAMETER BackupFile Required for 'backup'. Must resolve outside the repository.
.PARAMETER Execute    Actually run esptool. Without it: dry run.
.PARAMETER Root       Repository root (default: parent of this script).
.PARAMETER Manifest   Artifact manifest (default: <Root>/build/firmware-manifest.json).
.PARAMETER ApprovalFile Owner-held approval file (schema 1, strict types and property sets), kept OUTSIDE the repository. Each action needs its own record.
.PARAMETER SelfTest   Run the refusal and argument-construction tests (no hardware, no esptool run).

  Exit codes: 0 ok | 1 refused or failed | 2 self-test failed
#>
[CmdletBinding()]
param(
    [ValidateSet('identify', 'backup', 'write')][string]$Action,
    [string]$Port,
    [ValidateSet('A', 'B')][string]$Board = 'A',
    [string]$BackupFile,
    [switch]$Execute,
    [string]$Root = (Join-Path $PSScriptRoot '..'),
    [string]$Manifest,
    [string]$ApprovalFile,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Shared, side-effect-free policy checks (manifest, artifact set, approval record).
. (Join-Path $PSScriptRoot 'artifact-policy.ps1')

# Closed vocabulary. Any esptool subcommand not in this map is refused.
$AllowedEsptool = @('flash_id', 'read_flash', 'write_flash')
$ForbiddenWords = @('erase_flash', 'erase_region', 'burn_efuse', 'burn_key', 'write_flash_status', 'set_flash_voltage')

# The only place an external process can start. The self-test asserts this counter stays at zero.
$script:EsptoolInvocations = 0
function Invoke-Esptool([string[]]$CallArgs) {
    $script:EsptoolInvocations++
    & python @CallArgs
    return $LASTEXITCODE
}

function Test-SignOff([string]$checkpointPath) {
    if (-not (Test-Path -LiteralPath $checkpointPath)) { return "checkpoint missing: $checkpointPath" }
    $row = Get-Content -LiteralPath $checkpointPath | Where-Object { $_ -match '^\|\s*16\s*\|' } | Select-Object -First 1
    $status = if ($row) { (($row -split '\|')[-2]).Trim() } else { '' }
    if ($status -ne 'GIVEN') { return "owner sign-off not GIVEN (item 16 status '$status')" }
    return $null
}

function Test-BackupPath([string]$file, [string]$repoRoot) {
    if (-not $file) { return 'backup requires -BackupFile' }
    $textErr = Get-PathTextError $file
    if ($textErr) { return "backup path refused: $textErr" }
    if (-not (Test-OutsideRepository $file $repoRoot)) { return "backup file must be outside the repository (got $([IO.Path]::GetFullPath($file)))" }
    $link = Get-LinkInPath $file
    if ($link) { return "backup path contains a link (reparse point), refused: $link" }
    return $null
}

# Returns @{ Error = $null|string; Args = string[]; Fingerprint = string }. Never runs anything.
# Every physical operation needs its own approval record (identify, backup, write are separate).
# The fingerprint covers the approval file, manifest, artifact hashes, backup hash and device identity the command was built from.
function New-EsptoolCall {
    param([string]$Action, [string]$Port, [string]$Board, [string]$BackupFile, [string]$RepoRoot, [string]$ManifestPath,
          [string]$CheckpointPath, [string]$ApprovalFile, [string]$ExpectedCommit, [datetime]$Now = [datetime]::UtcNow)
    function Refuse([string]$m) { return @{ Error = $m; Args = @(); Fingerprint = '' } }

    if (@('identify', 'backup', 'write') -cnotcontains $Action) { return (Refuse "action '$(Format-Untrusted $Action)' is not in the closed set") }
    $chip = Get-Chip $Board
    if (-not $chip) { return (Refuse "unknown board '$(Format-Untrusted $Board)'") }
    if (-not $Port) { return (Refuse 'port missing') }
    if ($Port -cnotmatch '^COM[0-9]{1,3}\z') { return (Refuse "port '$(Format-Untrusted $Port)' is not a COM port name such as COM5") }
    $base = @('-m', 'esptool', '--chip', $chip, '-p', $Port)

    if ($Action -eq 'identify') {
        $ap = Test-Approval -ApprovalFile $ApprovalFile -Action 'identify' -Board $Board -RepoRoot $RepoRoot -Now $Now -Commit $ExpectedCommit
        if ($ap.Error) { return (Refuse $ap.Error) }
        $devErr = Test-DeviceBinding $ap.Record $Port
        if ($devErr) { return (Refuse $devErr) }
        $dev = $ap.Record['device']
        return @{ Error = $null; Args = $base + @('flash_id'); Fingerprint = "identify|$($ap.FileSha256)|$($dev['usb_vid'])|$($dev['usb_pid'])|$($dev['usb_serial'])" }
    }

    # backup and write both bind the complete artifact set and the manifest's flash capacity.
    $set = Test-ArtifactSet -ManifestPath $ManifestPath -Board $Board -ExpectedCommit $ExpectedCommit -Root (Join-Path $RepoRoot 'build')
    if ($set.Error) { return (Refuse $set.Error) }
    $ap = Test-Approval -ApprovalFile $ApprovalFile -Action $Action -Board $Board -RepoRoot $RepoRoot -Now $Now -Commit $ExpectedCommit -ManifestSha256 $set.ManifestSha256
    if ($ap.Error) { return (Refuse $ap.Error) }
    $devErr = Test-DeviceBinding $ap.Record $Port
    if ($devErr) { return (Refuse $devErr) }
    if ([uint64]$ap.Record['flash_size_bytes'] -ne $set.FlashBytes) { return (Refuse "approval flash_size_bytes does not equal the manifest flash capacity ($($set.FlashBytes) bytes)") }
    $pathErr = Test-BackupPath $BackupFile $RepoRoot
    if ($pathErr) { return (Refuse $pathErr) }
    $dev = $ap.Record['device']
    $fp = "$Action|$($ap.FileSha256)|$($set.ManifestSha256)|$($dev['usb_vid'])|$($dev['usb_pid'])|$($dev['usb_serial'])|" + (($set.Items | ForEach-Object { "$($_.Role):$($_.Sha)" }) -join ',')

    if ($Action -eq 'backup') {
        if (Test-Path -LiteralPath $BackupFile) { return (Refuse 'backup file already exists; refusing to overwrite') }
        return @{ Error = $null; Args = $base + @('read_flash', '0x0', ('0x{0:x}' -f $set.FlashBytes), $BackupFile); Fingerprint = $fp }
    }

    # write: a protected full-flash backup of the bound capacity must already exist, and the approval must name its hash.
    $signErr = Test-SignOff $CheckpointPath
    if ($signErr) { return (Refuse $signErr) }
    if (-not (Test-Path -LiteralPath $BackupFile -PathType Leaf)) { return (Refuse 'write requires an existing backup file (-BackupFile)') }
    if ([uint64](Get-Item -LiteralPath $BackupFile).Length -ne $set.FlashBytes) { return (Refuse 'backup size does not equal the bound flash capacity') }
    $backupSha = Get-Sha256Lower $BackupFile
    if ($ap.Record['backup_sha256'] -ne $backupSha) { return (Refuse 'write approval is not bound to this backup (backup_sha256 mismatch)') }
    $pairs = @()
    foreach ($i in $set.Items) { $pairs += @(('0x{0:x}' -f $i.Offset), $i.Path) }
    # No --erase-all, ever. Flash size, mode and frequency come from the manifest, not an assumption.
    $cmd = $base + @('--before', 'default_reset', '--after', 'hard_reset', 'write_flash',
        '--flash_mode', $set.FlashMode, '--flash_size', (Get-FlashSizeArg $set.FlashBytes), '--flash_freq', $set.FlashFreq) + $pairs
    return @{ Error = $null; Args = $cmd; Fingerprint = "$fp|backup:$backupSha" }
}

# Runs every check again immediately before execution (files are re-read and re-hashed, the approval and the device on the
# port are re-validated) and compares the result with what the command was built from. Returns $null or the reason.
function Confirm-CallStillValid($First, [hashtable]$Params) {
    $again = New-EsptoolCall @Params
    if ($again.Error) { return "recheck before execution failed: $($again.Error)" }
    if ($again.Fingerprint -cne $First.Fingerprint -or (($again.Args -join "`n") -cne ($First.Args -join "`n"))) { return 'recheck before execution failed: inputs changed after the command was built' }
    return $null
}

if ($SelfTest) {
    $work = Join-Path ([IO.Path]::GetTempPath()) ('ovl-flash-' + [Guid]::NewGuid().ToString('N').Substring(0, 10))
    $repo = Join-Path $work 'repo'          # synthetic repository root
    $priv = Join-Path $work 'private'       # synthetic owner-held location, outside the repository
    New-Item -ItemType Directory -Path (Join-Path $repo 'build') | Out-Null
    New-Item -ItemType Directory -Path $priv | Out-Null
    $fail = New-Object System.Collections.Generic.List[string]
    $skipped = New-Object System.Collections.Generic.List[string]
    $script:links = New-Object System.Collections.Generic.List[string]
    $commit = ('ab12' * 10)
    $now = [datetime]::new(2030, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
    function Check([string]$name, [bool]$cond) { if (-not $cond) { $fail.Add($name) } }
    function Blocks($r, [string]$why, [string]$pattern) {
        Check "blocks: $why (error was '$($r.Error)')" ($null -ne $r.Error -and $r.Args.Count -eq 0 -and $r.Error -match $pattern)
        Check "no esptool invocation after: $why" ($script:EsptoolInvocations -eq 0)
    }
    # The self-test never queries real devices: this fake replaces the real read-only PnP lookup of the named port.
    $script:FakeUsb = @{ 'COM9' = @{ Error = $null; VendorId = '1A86'; ProductId = '55D3'; Serial = 'SYN-SERIAL-0001' } }
    $script:FakeLookups = 0
    function Get-PortUsbIdentity([string]$Port) {
        $script:FakeLookups++
        if ($script:FakeUsb.ContainsKey($Port)) { $d = $script:FakeUsb[$Port]; return @{ Error = $d.Error; VendorId = $d.VendorId; ProductId = $d.ProductId; Serial = $d.Serial } }
        return @{ Error = "no present USB serial device found on $Port"; VendorId = $null; ProductId = $null; Serial = $null }
    }
    function New-Link([string]$link, [string]$target) {
        try { New-Item -ItemType Junction -Path $link -Target $target -ErrorAction Stop | Out-Null; $script:links.Add($link); return $true } catch { return $false }
    }
    try {
        $cp = Join-Path $repo 'checkpoint.md'
        Set-Content -LiteralPath $cp -Value @('| 16 | **Owner sign-off** | z | NOT GIVEN |')
        $cpGiven = Join-Path $priv 'checkpoint-given.md'   # synthetic copy; the real checkpoint is never touched
        Set-Content -LiteralPath $cpGiven -Value @('| 16 | **Owner sign-off** | z | GIVEN |')
        $backup = Join-Path $priv 'flash-backup.bin'

        # ---- synthetic ESP partition table (32-byte entries 0xAA 0x50, MD5 row 0xEB 0xEB, 0xFF padding) ----
        function New-PartTable([object[]]$entries, [switch]$NoMd5, [int]$Length = 3072) {
            $buf = [byte[]]::new($Length); [Array]::Fill($buf, [byte]0xFF)
            $pos = 0
            foreach ($e in $entries) {
                $buf[$pos] = 0xAA; $buf[$pos + 1] = 0x50; $buf[$pos + 2] = [byte]$e.Type; $buf[$pos + 3] = [byte]$e.Sub
                [BitConverter]::GetBytes([uint32]$e.Offset).CopyTo($buf, $pos + 4)
                [BitConverter]::GetBytes([uint32]$e.Size).CopyTo($buf, $pos + 8)
                $name = [byte[]]::new(16); [Text.Encoding]::ASCII.GetBytes([string]$e.Name).CopyTo($name, 0); $name.CopyTo($buf, $pos + 12)
                [BitConverter]::GetBytes([uint32]0).CopyTo($buf, $pos + 28)
                $pos += 32
            }
            if (-not $NoMd5) {
                $slice = [byte[]]::new($pos); [Array]::Copy($buf, 0, $slice, 0, $pos)
                $md5 = [Security.Cryptography.MD5]::HashData($slice)
                $buf[$pos] = 0xEB; $buf[$pos + 1] = 0xEB; $md5.CopyTo($buf, $pos + 16)
            }
            return , $buf
        }
        function New-DefaultEntries {
            return @(
                @{ Type = 1; Sub = 2; Offset = 0x9000; Size = 0x6000; Name = 'nvs' },
                @{ Type = 1; Sub = 1; Offset = 0xF000; Size = 0x1000; Name = 'phy_init' },
                @{ Type = 0; Sub = 0; Offset = 0x10000; Size = 0x100000; Name = 'app' })
        }

        # Build a complete synthetic fixture. $mutate edits the manifest object before it is written; $raw edits the JSON text.
        $script:caseNo = 0
        function Set-Artifact($m, [string]$dir, [string]$role, [byte[]]$bytes) {
            $a = $m.artifacts | Where-Object { $_.role -eq $role }
            $f = Join-Path $dir $a.path
            [IO.File]::WriteAllBytes($f, $bytes)
            $a.size = $bytes.Length; $a.sha256 = Get-Sha256Lower $f
        }
        function New-Fixture([scriptblock]$mutate, [scriptblock]$raw) {
            $script:caseNo++
            $dir = Join-Path $repo "build\case$($script:caseNo)"
            New-Item -ItemType Directory -Path $dir | Out-Null
            $files = @{ 'bootloader' = 'bootloader.bin'; 'partition-table' = 'partition-table.bin'; 'app' = 'app.bin' }
            $offs = @{ 'bootloader' = '0x0'; 'partition-table' = '0x8000'; 'app' = '0x10000' }
            $arts = @()
            foreach ($role in 'bootloader', 'partition-table', 'app') {
                if ($role -eq 'partition-table') { $bytes = New-PartTable (New-DefaultEntries) }
                else {
                    $bytes = [byte[]]::new($(if ($role -eq 'bootloader') { 4096 } else { 8192 }))
                    for ($k = 0; $k -lt $bytes.Length; $k++) { $bytes[$k] = ($k + $role.Length) % 251 }
                }
                [IO.File]::WriteAllBytes((Join-Path $dir $files[$role]), $bytes)
                $arts += [pscustomobject]@{ target = 'A'; role = $role; offset = $offs[$role]; path = $files[$role]; size = $bytes.Length
                                            sha256 = (Get-Sha256Lower (Join-Path $dir $files[$role])) }
            }
            $m = [pscustomobject]@{
                schema = 2; commit = $commit; idf_version = 'v0.0-synthetic'; sdk = 'synthetic-sdk'; sdkconfig_sha256 = ('c' * 64)
                boards = [pscustomobject]@{ A = [pscustomobject]@{ chip = 'esp32s3'; flash_size_bytes = 16777216; flash_mode = 'dio'; flash_freq = '80m'
                            partitions = @([pscustomobject]@{ name = 'app'; offset = '0x10000'; size = '0x100000' }) } }
                artifacts = $arts }
            if ($mutate) { & $mutate $m $dir }
            $path = Join-Path $dir 'manifest.json'
            $json = $m | ConvertTo-Json -Depth 8
            if ($raw) { $json = & $raw $json }
            Set-Content -LiteralPath $path -Value $json
            return $path
        }

        # ---- approval records (schema 1). Each action has its own exact property set. ----
        function New-Rec([string]$a, [hashtable]$over = @{}, [string]$manifestPath, [string[]]$drop = @()) {
            $msha = if ($manifestPath) { Get-Sha256Lower $manifestPath } else { ('1' * 64) }
            $rec = [ordered]@{ action = $a; board = 'A'; status = 'APPROVED'; approver = 'synthetic-approver'; reviewer = 'synthetic-reviewer'
                               issued_utc = '2029-12-31T23:00:00Z'; expires_utc = '2030-01-01T11:00:00Z'; commit = $commit
                               device = [ordered]@{ usb_vid = '1A86'; usb_pid = '55D3'; usb_serial = 'SYN-SERIAL-0001' } }
            if ($a -ne 'identify') { $rec['manifest_sha256'] = $msha; $rec['chip_id'] = '02:00:00:00:00:01'; $rec['flash_size_bytes'] = 16777216 }
            if ($a -eq 'write') { $rec['backup_sha256'] = $(if (Test-Path -LiteralPath $backup) { Get-Sha256Lower $backup } else { ('d' * 64) }) }
            foreach ($k in $over.Keys) { $rec[$k] = $over[$k] }
            foreach ($k in $drop) { $rec.Remove($k) }
            return $rec
        }
        function Get-ApprovalsJson($recs, $schema = 1, [hashtable]$top = @{}) {
            $obj = [ordered]@{ schema = $schema; approvals = @($recs) }
            foreach ($k in $top.Keys) { $obj[$k] = $top[$k] }
            return ($obj | ConvertTo-Json -Depth 6)
        }
        function New-RawApprovals([string]$text, [string]$dir = $priv) {
            $f = Join-Path $dir ('approvals-' + [Guid]::NewGuid().ToString('N').Substring(0, 8) + '.json')
            Set-Content -LiteralPath $f -Value $text
            return $f
        }
        function New-Approvals([string[]]$actions, [hashtable]$over = @{}, [string]$manifestPath, [string[]]$drop = @()) {
            $list = New-Object System.Collections.Generic.List[object]
            foreach ($a in $actions) { $list.Add((New-Rec $a $over $manifestPath $drop)) }
            return (New-RawApprovals (Get-ApprovalsJson $list.ToArray()))
        }
        function CallParams([string]$action, [string]$board, [string]$manifest, [string]$approvals, [string]$bk = '', [string]$cpath = $cp, [string]$commitArg = $commit, [string]$port = 'COM9') {
            return @{ Action = $action; Port = $port; Board = $board; BackupFile = $bk; RepoRoot = $repo; ManifestPath = $manifest
                      CheckpointPath = $cpath; ApprovalFile = $approvals; ExpectedCommit = $commitArg; Now = $now }
        }
        function Call([string]$action, [string]$board, [string]$manifest, [string]$approvals, [string]$bk = '', [string]$cpath = $cp, [string]$commitArg = $commit, [string]$port = 'COM9') {
            $p = CallParams $action $board $manifest $approvals $bk $cpath $commitArg $port
            return New-EsptoolCall @p
        }

        # --- closed vocabulary ---
        foreach ($w in ($ForbiddenWords + 'erase')) {
            Blocks (Call $w 'A' '' '') "action '$w' outside the closed set" 'closed set'
            Check "forbidden '$w' not in allowlist" (-not ($AllowedEsptool -contains $w))
        }

        # --- good fixture ---
        $good = New-Fixture $null
        $apAll = New-Approvals @('identify', 'backup') -manifestPath $good

        # --- unsigned physical operations (each action needs its own approval) ---
        Blocks (Call 'identify' 'A' $good '') 'identify with no approval file' 'unsigned'
        Blocks (Call 'identify' 'A' $good (Join-Path $priv 'absent.json')) 'identify with missing approval file' 'unsigned'
        $apBackupOnly = New-Approvals @('backup') -manifestPath $good
        Blocks (Call 'identify' 'A' $good $apBackupOnly) 'identify when only backup is approved' "no approval for action 'identify'"
        $apIdOnly = New-Approvals @('identify') -manifestPath $good
        Blocks (Call 'backup' 'A' $good $apIdOnly (Join-Path $priv 'b1.bin')) 'backup when only identify is approved' "no approval for action 'backup'"
        Blocks (Call 'backup' 'A' $good '' (Join-Path $priv 'b1.bin')) 'backup with no approval file' 'unsigned'
        Blocks (Call 'write' 'A' $good $apAll $backup $cpGiven) 'write when only identify and backup are approved' "no approval for action 'write'"
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ status = 'PROPOSED' })) 'identify with status not APPROVED' 'not APPROVED'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ expires_utc = '2029-12-31T23:30:00Z' })) 'expired identify approval' 'expired'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ reviewer = 'synthetic-approver' })) 'reviewer equals approver' 'reviewer must differ'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ commit = ('f' * 40) })) 'approval bound to another commit' 'different commit'
        Blocks (Call 'backup' 'A' $good (New-Approvals @('backup') @{ manifest_sha256 = ('e' * 64) }) (Join-Path $priv 'b1.bin')) 'approval bound to another manifest hash' 'different manifest hash'
        $inRepoAp = Join-Path $repo 'approvals.json'
        Copy-Item -LiteralPath $apAll -Destination $inRepoAp
        Blocks (Call 'identify' 'A' $good $inRepoAp) 'approval file inside the repository' 'outside the repository'
        Blocks (Call 'identify' 'B' $good $apAll) 'identify for a board without an approval' 'unsigned'

        # --- 6.1 exact JSON types: the arrays-for-action-and-board record must be refused ---
        $apArr = New-Approvals @('write') @{ action = @('identify', 'backup', 'write'); board = @('A', 'B') } -manifestPath $good
        $rArr = Test-Approval -ApprovalFile $apArr -Action 'write' -Board 'B' -RepoRoot $repo -Now $now -Commit $commit -ManifestSha256 (Get-Sha256Lower $good)
        Check "6.1 record with action and board arrays is refused for write on board B (error '$($rArr.Error)')" ($null -ne $rArr.Error -and $null -eq $rArr.Record)
        $rArr = Test-Approval -ApprovalFile $apArr -Action 'write' -Board 'A' -RepoRoot $repo -Now $now -Commit $commit -ManifestSha256 (Get-Sha256Lower $good)
        Check "6.1 same record is refused for write on board A (error '$($rArr.Error)')" ($null -ne $rArr.Error -and $null -eq $rArr.Record)
        Blocks (Call 'identify' 'B' $good (New-Approvals @('identify') @{ action = @('identify', 'backup', 'write'); board = @('A', 'B') })) '6.1 arrays record used for identify on board B' 'must be a string|schema|record'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ action = @('identify') })) '6.1 single-element action array (unrolls in PowerShell)' 'must be a string'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ board = @('A') })) '6.1 single-element board array' 'must be a string'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ status = @('APPROVED') })) '6.1 status as array' 'must be a string'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ approver = @('a', 'b') })) '6.1 approver as array' 'must be a string'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ commit = @($commit) })) '6.1 commit as array' 'must be a string'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ device = @{ usb_vid = @('1A86'); usb_pid = '55D3'; usb_serial = 'SYN-SERIAL-0001' } })) '6.1 device field as array' 'must be a string'

        # --- 6.2 strict schema, one case per violation ---
        function IdCase([string]$why, [hashtable]$over, [string]$pattern, [string[]]$drop = @()) { Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') $over $null $drop)) $why $pattern }
        function IdRaw([string]$why, [string]$text, [string]$pattern) { Blocks (Call 'identify' 'A' $good (New-RawApprovals $text)) $why $pattern }
        $recId = New-Rec 'identify'
        IdRaw '6.2 schema as string "1"' (Get-ApprovalsJson @($recId) '1') 'schema'
        IdRaw '6.2 schema 1.0 (not an integer token)' ((Get-ApprovalsJson @($recId)) -replace '"schema":\s*1', '"schema": 1.0') 'schema'
        IdRaw '6.2 schema 2' (Get-ApprovalsJson @($recId) 2) 'schema'
        IdRaw '6.2 numeric approver' (Get-ApprovalsJson @((New-Rec 'identify' @{ approver = 123 }))) 'must be a string'
        IdRaw '6.2 boolean reviewer' (Get-ApprovalsJson @((New-Rec 'identify' @{ reviewer = $true }))) 'must be a string'
        IdRaw '6.2 null approver' (Get-ApprovalsJson @((New-Rec 'identify' @{ approver = $null }))) 'must be a string'
        IdRaw '6.2 approvals as a nested object' (([ordered]@{ schema = 1; approvals = [ordered]@{ x = $recId } }) | ConvertTo-Json -Depth 6) 'array'
        IdRaw '6.2 approvals as a single object' (([ordered]@{ schema = 1; approvals = $recId }) | ConvertTo-Json -Depth 6) 'array'
        IdRaw '6.2 approvals missing' (([ordered]@{ schema = 1 }) | ConvertTo-Json) 'missing property'
        IdRaw '6.2 unknown top-level property' (Get-ApprovalsJson @($recId) 1 @{ note = 'x' }) 'unknown property'
        IdRaw '6.2 root is an array' '[]' 'object|schema'
        IdRaw '6.2 not JSON' '{ "schema": 1, ' 'not valid JSON'
        IdRaw '6.2 comment in JSON' ((Get-ApprovalsJson @($recId)) -replace '^\{', "{ /* c */") 'not valid JSON'
        IdRaw '6.2 trailing comma' ((Get-ApprovalsJson @($recId)) -replace '\}\s*$', ', }') 'not valid JSON'
        IdRaw '6.2 duplicate key in a record' ((Get-ApprovalsJson @($recId)) -replace '"status":\s*"APPROVED"', '"status": "APPROVED", "status": "APPROVED"') 'duplicate'
        IdRaw '6.2 duplicate key (escaped spelling) in a record' ((Get-ApprovalsJson @($recId)) -replace '"status":\s*"APPROVED"', '"status": "APPROVED", "stat\u0075s": "APPROVED"') 'duplicate'
        IdRaw '6.2 duplicate top-level key' ((Get-ApprovalsJson @($recId)) -replace '"schema":\s*1', '"schema": 1, "schema": 1') 'duplicate'
        IdCase '6.2 unknown property in a record' @{ extra = 'x' } 'unknown property'
        IdCase '6.2 case-variant property name' @{ Status = 'APPROVED' } 'unknown property'
        IdCase '6.2 missing status' @{} 'missing property' @('status')
        IdCase '6.2 missing device' @{} 'missing property' @('device')
        IdCase '6.2 unknown action value' @{ action = 'erase' } 'action'
        IdCase '6.2 unknown board value' @{ board = 'Z' } 'board'
        IdCase '6.2 identify record carrying backup_sha256' @{ backup_sha256 = ('d' * 64) } 'unknown property'
        IdCase '6.2 identify record carrying manifest_sha256' @{ manifest_sha256 = ('1' * 64) } 'unknown property'
        IdCase '6.2 blank approver' @{ approver = '  ' } 'approver'
        IdCase '6.2 malformed commit' @{ commit = 'abc' } 'commit'
        Blocks (Call 'identify' 'A' $good (New-RawApprovals (Get-ApprovalsJson @($recId, (New-Rec 'backup' @{ approver = 7 }))))) '6.2 a malformed record for another action blocks the whole file' 'must be a string'
        Blocks (Call 'identify' 'A' $good (New-RawApprovals (Get-ApprovalsJson @($recId, $recId)))) '6.2 two identical records for one action and board' 'conflicting'
        Blocks (Call 'identify' 'A' $good (New-RawApprovals (Get-ApprovalsJson @($recId, (New-Rec 'identify' @{ device = [ordered]@{ usb_vid = '1A86'; usb_pid = '55D3'; usb_serial = 'SYN-SERIAL-0002' } }))))) '6.2 two records for one action and board naming different devices' 'conflicting'

        # --- 6.3 timestamps ---
        IdCase '6.3 expiry in year 9999' @{ expires_utc = '9999-12-31T23:59:59Z' } 'lifetime'
        IdCase '6.3 lifetime 24 hours and 1 second' @{ issued_utc = '2029-12-31T12:00:00Z'; expires_utc = '2030-01-01T12:00:01Z' } 'lifetime'
        IdCase '6.3 expiry with an offset instead of Z' @{ expires_utc = '2030-01-01T11:00:00+00:00' } 'expires_utc'
        IdCase '6.3 expiry without a zone' @{ expires_utc = '2030-01-01T11:00:00' } 'expires_utc'
        IdCase '6.3 expiry with fractional seconds' @{ expires_utc = '2030-01-01T11:00:00.000Z' } 'expires_utc'
        IdCase '6.3 expiry as a number' @{ expires_utc = 1893495600 } 'must be a string'
        IdCase '6.3 missing issue time' @{} 'missing property' @('issued_utc')
        IdCase '6.3 issue time with an offset' @{ issued_utc = '2029-12-31T23:00:00-05:00' } 'issued_utc'
        IdCase '6.3 issued in the future' @{ issued_utc = '2030-01-01T00:00:01Z'; expires_utc = '2030-01-01T11:00:00Z' } 'issued_utc'
        IdCase '6.3 expiry before issue' @{ issued_utc = '2029-12-31T23:00:00Z'; expires_utc = '2029-12-31T22:00:00Z' } 'expires_utc|lifetime|expired'
        IdCase '6.3 impossible date' @{ expires_utc = '2030-02-30T00:00:00Z' } 'expires_utc'

        # --- 6.4 backup_sha256 is required for write ---
        foreach ($c in @(
                @{ n = 'missing'; over = @{}; drop = @('backup_sha256'); pat = 'missing property' },
                @{ n = 'null'; over = @{ backup_sha256 = $null }; drop = @(); pat = 'backup_sha256' },
                @{ n = 'an empty array'; over = @{ backup_sha256 = @() }; drop = @(); pat = 'backup_sha256' },
                @{ n = 'a one-element array'; over = @{ backup_sha256 = @(('d' * 64)) }; drop = @(); pat = 'backup_sha256' },
                @{ n = 'malformed'; over = @{ backup_sha256 = 'zz' }; drop = @(); pat = 'backup_sha256' },
                @{ n = 'a 63-digit value'; over = @{ backup_sha256 = ('d' * 63) }; drop = @(); pat = 'backup_sha256' })) {
            $f = New-Approvals @('write') $c.over $good $c.drop
            Blocks (Call 'write' 'A' $good $f $backup $cpGiven) "6.4 write approval with backup_sha256 $($c.n)" $c.pat
        }
        Blocks (Call 'backup' 'A' $good (New-Approvals @('backup') @{ backup_sha256 = ('d' * 64) } $good) (Join-Path $priv 'b1.bin')) '6.4 backup record carrying backup_sha256' 'unknown property'

        # --- 6.6 device binding: other port, other unit, capacity mismatch ---
        Blocks (Call 'identify' 'A' $good $apAll '' $cp $commit 'COM8') '6.6 identify on a different port (no such device)' 'device|no present'
        $script:FakeUsb['COM9'].Serial = 'SYN-SERIAL-0002'
        Blocks (Call 'identify' 'A' $good $apAll) '6.6 identify on a different unit (serial differs)' 'device|serial'
        $script:FakeUsb['COM9'].Serial = 'SYN-SERIAL-0001'
        $script:FakeUsb['COM9'].VendorId = '303A'
        Blocks (Call 'identify' 'A' $good $apAll) '6.6 identify on a different vendor id' 'device|vendor'
        $script:FakeUsb['COM9'].VendorId = '1A86'
        $script:FakeUsb['COM9'].ProductId = '1001'
        Blocks (Call 'identify' 'A' $good $apAll) '6.6 identify on a different product id' 'device|product'
        $script:FakeUsb['COM9'].ProductId = '55D3'
        $script:FakeUsb['COM9'].Error = 'device has no USB serial number'
        Blocks (Call 'identify' 'A' $good $apAll) '6.6 device lookup failure (no serial number)' 'device|serial'
        $script:FakeUsb['COM9'].Error = $null
        Blocks (Call 'backup' 'A' $good $apAll (Join-Path $priv 'b1.bin') $cp $commit 'COM8') '6.6 backup on a different port' 'device|no present'
        $script:FakeUsb['COM9'].Serial = 'SYN-SERIAL-0002'
        Blocks (Call 'backup' 'A' $good $apAll (Join-Path $priv 'b1.bin')) '6.6 backup on a different unit' 'device|serial'
        $script:FakeUsb['COM9'].Serial = 'SYN-SERIAL-0001'
        Blocks (Call 'backup' 'A' $good (New-Approvals @('backup') @{ flash_size_bytes = 8388608 } $good) (Join-Path $priv 'b1.bin')) '6.6 backup approval names 8 MiB but the manifest says 16 MiB' 'capacity'
        Blocks (Call 'backup' 'A' $good (New-Approvals @('backup') @{} $good @('chip_id')) (Join-Path $priv 'b1.bin')) '6.6 backup approval without chip_id' 'missing property'
        Blocks (Call 'backup' 'A' $good (New-Approvals @('backup') @{ chip_id = 'not-a-chip-id' } $good) (Join-Path $priv 'b1.bin')) '6.6 backup approval with malformed chip_id' 'chip_id'
        Blocks (Call 'backup' 'A' $good (New-Approvals @('backup') @{ chip_id = $null } $good) (Join-Path $priv 'b1.bin')) '6.6 backup approval with null chip_id' 'chip_id'
        Blocks (Call 'backup' 'A' $good (New-Approvals @('backup') @{ flash_size_bytes = '16777216' } $good) (Join-Path $priv 'b1.bin')) '6.6 backup approval with flash size as a string' 'flash_size_bytes'
        Blocks (Call 'backup' 'A' $good (New-Approvals @('backup') @{} $good @('device')) (Join-Path $priv 'b1.bin')) '6.6 backup approval without device' 'missing property'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ device = [ordered]@{ usb_vid = '1A86'; usb_pid = '55D3' } })) '6.6 device without usb_serial' 'missing property'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ device = [ordered]@{ usb_vid = '1A86'; usb_pid = '55D3'; usb_serial = 'S'; extra = 'x' } })) '6.6 device with an unknown property' 'unknown property'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ device = [ordered]@{ usb_vid = 'ZZZZ'; usb_pid = '55D3'; usb_serial = 'S' } })) '6.6 malformed usb_vid' 'usb_vid'
        Blocks (Call 'identify' 'A' $good (New-Approvals @('identify') @{ device = [ordered]@{ usb_vid = '1A86'; usb_pid = '55D3'; usb_serial = '' } })) '6.6 empty usb_serial' 'usb_serial'
        foreach ($badPort in 'COM9 --baud', '/dev/ttyUSB0', 'COM', 'COM1234', '-pCOM9') {
            Blocks (Call 'identify' 'A' $good $apAll '' $cp $commit $badPort) "6.6 malformed port '$badPort'" 'port'
        }
        # pure resolution of a port to a USB identity from synthetic PnP records (no real query)
        try {
            $mk = { param($n, $i) [pscustomobject]@{ FriendlyName = $n; InstanceId = $i } }
            $r = Resolve-PortUsbIdentity -Port 'COM9' -Devices @(& $mk 'USB Serial Device (COM9)' 'USB\VID_1A86&PID_55D3\SYNSER0001')
            Check '6.6 resolve: present device with serial' ($null -eq $r.Error -and $r.VendorId -eq '1A86' -and $r.ProductId -eq '55D3' -and $r.Serial -eq 'SYNSER0001')
            $r = Resolve-PortUsbIdentity -Port 'COM9' -Devices @(& $mk 'USB Serial Device (COM9)' 'USB\VID_1A86&PID_55D3\5&2A3B4C&0&2')
            Check '6.6 resolve: location-derived instance id is no serial number' ($null -ne $r.Error -and $r.Error -match 'serial')
            $r = Resolve-PortUsbIdentity -Port 'COM9' -Devices @((& $mk 'USB Serial Device (COM9)' 'USB\VID_1A86&PID_55D3\SYNSER0001'), (& $mk 'Other (COM9)' 'USB\VID_303A&PID_1001\SYNSER0002'))
            Check '6.6 resolve: two entries on one port are refused' ($null -ne $r.Error -and $r.Error -match 'more than one')
            $r = Resolve-PortUsbIdentity -Port 'COM3' -Devices @(& $mk 'USB Serial Device (COM9)' 'USB\VID_1A86&PID_55D3\SYNSER0001')
            Check '6.6 resolve: no device on the named port' ($null -ne $r.Error -and $r.Error -match 'no present')
            $r = Resolve-PortUsbIdentity -Port 'COM9' -Devices @(& $mk 'Communications Port (COM9)' 'ACPI\PNP0501\1')
            Check '6.6 resolve: not a USB device' ($null -ne $r.Error -and $r.Error -match 'USB')
            $r = Resolve-PortUsbIdentity -Port 'COM9' -Devices @(& $mk 'USB Serial Device (COM9)' 'USB\VID_303A&PID_1001&MI_00\6&1&0&0000') -ParentLookup { param($i) 'USB\VID_303A&PID_1001\SYNSER0002' }
            Check '6.6 resolve: interface child takes the identity from its parent' ($null -eq $r.Error -and $r.Serial -eq 'SYNSER0002')
            $r = Resolve-PortUsbIdentity -Port 'COM9' -Devices @(& $mk 'USB Serial Device (COM9)' 'USB\VID_303A&PID_1001&MI_00\6&1&0&0000') -ParentLookup { param($i) $null }
            Check '6.6 resolve: interface child without a parent is refused' ($null -ne $r.Error)
        } catch { Check "6.6 resolve functions exist and run ($($_.Exception.Message))" $false }

        # --- artifact set failures (valid backup approval present, so only the artifact check can block) ---
        function ArtifactCase([string]$why, [scriptblock]$mut, [string]$pattern, [string]$board = 'A', [string]$commitArg = $commit, [scriptblock]$raw) {
            $mp = New-Fixture $mut $raw
            $ap = New-Approvals @('backup') -manifestPath $mp
            Blocks (Call 'backup' $board $mp $ap (Join-Path $priv "b-$($script:caseNo).bin") $cp $commitArg) $why $pattern
        }
        ArtifactCase 'missing role (bootloader)' { param($m, $d) $m.artifacts = @($m.artifacts | Where-Object { $_.role -ne 'bootloader' }) } "missing role 'bootloader'"
        ArtifactCase 'partial set (app only)' { param($m, $d) $m.artifacts = @($m.artifacts | Where-Object { $_.role -eq 'app' }) } 'missing role'
        ArtifactCase 'duplicate role' { param($m, $d) $m.artifacts = @($m.artifacts) + @($m.artifacts | Where-Object { $_.role -eq 'app' }) } 'duplicate role'
        ArtifactCase 'unknown role' { param($m, $d) $m.artifacts[2].role = 'nvs-erase' } 'unknown role'
        ArtifactCase 'stale commit' { param($m, $d) } 'stale commit' 'A' ('9' * 40)
        ArtifactCase 'short expected commit' { param($m, $d) } 'expected commit' 'A' 'abc123'
        ArtifactCase 'duplicate offset' { param($m, $d) $m.artifacts[1].offset = '0x0' } 'duplicate offset'
        ArtifactCase 'overlapping images' { param($m, $d) $m.artifacts[0].size = 40000 } 'overlap|size mismatch'
        ArtifactCase 'wrong board (not declared)' { param($m, $d) } 'not declared' 'B'
        ArtifactCase 'target swap (board A declared as esp32)' { param($m, $d) $m.boards.A.chip = 'esp32' } 'target mismatch'
        ArtifactCase 'artifact entry for unknown target' { param($m, $d) $m.artifacts[0].target = 'Z' } 'unknown target'
        ArtifactCase 'bootloader offset for wrong chip' { param($m, $d) $m.artifacts[0].offset = '0x1000' } 'target mismatch'
        ArtifactCase 'path traversal outside allowed root' { param($m, $d) $m.artifacts[2].path = '..\..\..\outside.bin' } 'outside allowed root'
        ArtifactCase 'absolute artifact path' { param($m, $d) $m.artifacts[2].path = 'C:\Windows\notepad.exe' } 'outside allowed root'
        ArtifactCase 'alternate data stream in artifact path' { param($m, $d) $m.artifacts[2].path = 'app.bin:stream' } 'outside allowed root'
        ArtifactCase 'size mismatch' { param($m, $d) $m.artifacts[2].size = 8191 } 'size mismatch'
        ArtifactCase 'altered hash (manifest)' { param($m, $d) $m.artifacts[2].sha256 = ('0' * 64) } 'hash mismatch'
        ArtifactCase 'altered file after manifest' { param($m, $d) $b = [IO.File]::ReadAllBytes((Join-Path $d 'app.bin')); $b[5] = ($b[5] + 1) % 256; [IO.File]::WriteAllBytes((Join-Path $d 'app.bin'), $b) } 'hash mismatch'
        ArtifactCase 'artifact file missing' { param($m, $d) Remove-Item -LiteralPath (Join-Path $d 'app.bin') } 'artifact missing'
        ArtifactCase 'app larger than its partition' { param($m, $d) $m.boards.A.partitions[0].size = '0x1000' } 'larger than its partition'
        ArtifactCase 'partition exceeds declared 2 MiB flash' { param($m, $d) $m.boards.A.flash_size_bytes = 2097152; $m.boards.A.partitions[0].size = '0x300000' } 'exceed'
        ArtifactCase 'unsupported flash size' { param($m, $d) $m.boards.A.flash_size_bytes = 12345 } 'not a supported size'
        ArtifactCase 'flash size missing' { param($m, $d) $m.boards.A.PSObject.Properties.Remove('flash_size_bytes') } 'flash_size_bytes'
        ArtifactCase 'schema 1 manifest' { param($m, $d) $m.schema = 1 } 'schema must be 2'
        ArtifactCase 'sdkconfig hash missing' { param($m, $d) $m.sdkconfig_sha256 = '' } 'sdkconfig_sha256'

        # --- 6.2 strict manifest schema, one case per violation ---
        ArtifactCase '6.2 manifest schema as string "2"' { param($m, $d) $m.schema = '2' } 'schema must be 2'
        ArtifactCase '6.2 manifest schema 2.0' { param($m, $d) } 'schema must be 2' 'A' $commit { param($j) $j -replace '"schema":\s*2', '"schema": 2.0' }
        ArtifactCase '6.2 manifest unknown top-level property' { param($m, $d) $m | Add-Member -NotePropertyName extra -NotePropertyValue 'x' } 'unknown property'
        ArtifactCase '6.2 manifest duplicate key' { param($m, $d) } 'duplicate' 'A' $commit { param($j) $j -replace '"sdk":\s*"synthetic-sdk"', '"sdk": "synthetic-sdk", "sdk": "other"' }
        ArtifactCase '6.2 manifest artifacts as a single object' { param($m, $d) $m.artifacts = $m.artifacts[0] } 'artifacts|array'
        ArtifactCase '6.2 manifest boards as an array' { param($m, $d) $m.boards = @($m.boards.A) } 'boards|object'
        ArtifactCase '6.2 manifest board with unknown property' { param($m, $d) $m.boards.A | Add-Member -NotePropertyName extra -NotePropertyValue 'x' } 'unknown property'
        ArtifactCase '6.2 manifest partitions as an object' { param($m, $d) $m.boards.A.partitions = $m.boards.A.partitions[0] } 'partitions|array'
        ArtifactCase '6.2 manifest partition entry with unknown property' { param($m, $d) $m.boards.A.partitions[0] | Add-Member -NotePropertyName extra -NotePropertyValue 'x' } 'unknown property'
        ArtifactCase '6.2 manifest partition offset as a number' { param($m, $d) $m.boards.A.partitions[0].offset = 65536 } 'must be a string'
        ArtifactCase '6.2 manifest flash_size_bytes as a string' { param($m, $d) $m.boards.A.flash_size_bytes = '16777216' } 'flash_size_bytes'
        ArtifactCase '6.2 manifest chip as an array' { param($m, $d) $m.boards.A.chip = @('esp32s3') } 'must be a string'
        ArtifactCase '6.2 manifest artifact size as a string' { param($m, $d) $m.artifacts[2].size = '8192' } 'size'
        ArtifactCase '6.2 manifest artifact offset as a number' { param($m, $d) $m.artifacts[2].offset = 65536 } 'must be a string'
        ArtifactCase '6.2 manifest artifact path as an array' { param($m, $d) $m.artifacts[2].path = @('app.bin') } 'must be a string'
        ArtifactCase '6.2 manifest artifact role as an array' { param($m, $d) $m.artifacts[2].role = @('app') } 'must be a string'
        ArtifactCase '6.2 manifest artifact target as a number' { param($m, $d) $m.artifacts[2].target = 1 } 'must be a string'
        ArtifactCase '6.2 manifest artifact with unknown property' { param($m, $d) $m.artifacts[2] | Add-Member -NotePropertyName extra -NotePropertyValue 'x' } 'unknown property'
        ArtifactCase '6.2 manifest commit as a number' { param($m, $d) $m.commit = 12345 } 'must be a string'
        ArtifactCase '6.2 manifest idf_version empty' { param($m, $d) $m.idf_version = '' } 'idf_version'

        # Manifest itself outside the allowed root, or absent
        $outMan = Join-Path $priv 'manifest.json'; Copy-Item -LiteralPath $good -Destination $outMan
        Blocks (Call 'backup' 'A' $outMan $apAll (Join-Path $priv 'b2.bin')) 'manifest outside the allowed root' 'outside allowed root'
        Blocks (Call 'backup' 'A' (Join-Path $repo 'build\nope.json') $apAll (Join-Path $priv 'b2.bin')) 'manifest missing' 'manifest missing'

        # --- 6.7 partition table binary: magic, MD5, alignment, overlap, bounds, app entry equals the manifest ---
        function TableCase([string]$why, [scriptblock]$make, [string]$pattern) {
            $sbx = $make
            ArtifactCase $why { param($m, $d) $t = & $sbx; Set-Artifact $m $d 'partition-table' $t } $pattern
        }
        TableCase '6.7 overlapping partitions' { $e = New-DefaultEntries; $e[0].Size = 0x7000; New-PartTable $e } 'overlap'
        TableCase '6.7 bad MD5 (digest byte flipped)' { $t = New-PartTable (New-DefaultEntries); $t[3 * 32 + 20] = $t[3 * 32 + 20] -bxor 1; , $t } 'MD5'
        TableCase '6.7 bad MD5 (entry changed after the digest)' { $t = New-PartTable (New-DefaultEntries); $t[0 * 32 + 8] = 0x05; , $t } 'MD5'
        TableCase '6.7 no MD5 row' { New-PartTable (New-DefaultEntries) -NoMd5 } 'MD5'
        TableCase '6.7 partition beyond the flash capacity' { $e = New-DefaultEntries; $e += @{ Type = 1; Sub = 0x80; Offset = 0xF00000; Size = 0x200000; Name = 'big' }; New-PartTable $e } 'exceed'
        TableCase '6.7 app entry size differs from the manifest' { $e = New-DefaultEntries; $e[2].Size = 0x80000; New-PartTable $e } 'manifest'
        TableCase '6.7 app entry offset differs from the manifest' { $e = New-DefaultEntries; $e[2].Offset = 0x20000; New-PartTable $e } 'manifest'
        TableCase '6.7 no app entry in the table' { $e = New-DefaultEntries; $e[2].Name = 'factory'; New-PartTable $e } 'app'
        TableCase '6.7 duplicate partition names' { $e = New-DefaultEntries; $e[1].Name = 'nvs'; New-PartTable $e } 'duplicate|unique'
        TableCase '6.7 misaligned data partition' { $e = New-DefaultEntries; $e[0].Offset = 0x9100; $e[0].Size = 0x5F00; New-PartTable $e } 'align'
        TableCase '6.7 partition inside the table sector' { $e = New-DefaultEntries; $e[0].Offset = 0x8000; $e[0].Size = 0x1000; New-PartTable $e } 'reserved|before'
        TableCase '6.7 zero-size partition' { $e = New-DefaultEntries; $e[1].Size = 0; New-PartTable $e } 'size'
        TableCase '6.7 bad entry magic' { $t = New-PartTable (New-DefaultEntries); $t[32] = 0x12; $t[33] = 0x34; , $t } 'magic'
        TableCase '6.7 garbage after the MD5 row' { $t = New-PartTable (New-DefaultEntries); $t[3000] = 0x00; , $t } 'padding|0xFF|trailing'
        TableCase '6.7 length not a multiple of 32' { New-PartTable (New-DefaultEntries) -Length 3010 } 'length'
        TableCase '6.7 table with no entries' { New-PartTable @() } 'no entries|entries'
        TableCase '6.7 entry after the MD5 row' { $t = New-PartTable (New-DefaultEntries); $t[4 * 32] = 0xAA; $t[4 * 32 + 1] = 0x50; , $t } 'after the MD5|MD5'
        TableCase '6.7 partition name with control characters' { $e = New-DefaultEntries; $e[0].Name = "n`tvs"; New-PartTable $e } 'name'
        ArtifactCase '6.7 app not 64 KiB aligned' { param($m, $d)
            $m.artifacts[2].offset = '0x18000'; $m.boards.A.partitions[0].offset = '0x18000'
            $e = New-DefaultEntries; $e[2].Offset = 0x18000; Set-Artifact $m $d 'partition-table' (New-PartTable $e) } 'align'
        # positive: a valid table with extra data partitions passes
        $e = New-DefaultEntries; $e += @{ Type = 1; Sub = 0x82; Offset = 0x110000; Size = 0x100000; Name = 'storage' }
        $mpT = New-Fixture { param($m, $d) Set-Artifact $m $d 'partition-table' (New-PartTable $e) }
        $rT = Test-ArtifactSet -ManifestPath $mpT -Board 'A' -ExpectedCommit $commit -Root (Join-Path $repo 'build')
        Check "6.7 a valid table with an extra data partition is accepted (error '$($rT.Error)')" ($null -eq $rT.Error)

        # ESP-IDF's standard layout names the application partition 'factory'. The manifest must say the same name.
        $e = New-DefaultEntries; $e[2].Name = 'factory'
        $mpF = New-Fixture { param($m, $d) $m.boards.A.partitions[0].name = 'factory'; Set-Artifact $m $d 'partition-table' (New-PartTable $e) }
        $rF = Test-ArtifactSet -ManifestPath $mpF -Board 'A' -ExpectedCommit $commit -Root (Join-Path $repo 'build')
        Check "6.7 the standard ESP-IDF layout is accepted (error '$($rF.Error)')" ($null -eq $rF.Error)
        ArtifactCase '6.7 manifest says factory, table says app' { param($m, $d) $m.boards.A.partitions[0].name = 'factory' } 'factory'
        ArtifactCase '6.7 manifest declares app and factory' { param($m, $d) $m.boards.A.partitions = @($m.boards.A.partitions[0], [pscustomobject]@{ name = 'factory'; offset = '0x110000'; size = '0x100000' }) } 'exactly one'
        TableCase '6.7 a second application partition' { $e = New-DefaultEntries; $e += @{ Type = 0; Sub = 0x10; Offset = 0x110000; Size = 0x100000; Name = 'ota_0' }; New-PartTable $e } 'more than one'

        # --- both bench boards are ESP32-S3, so only the USB serial number tells them apart ---
        $mpB = New-Fixture { param($m, $d) $m.boards = [pscustomobject]@{ B = $m.boards.A }; foreach ($a in $m.artifacts) { $a.target = 'B' } }
        $script:FakeUsb['COM8'] = @{ Error = $null; VendorId = '303A'; ProductId = '1001'; Serial = 'SYN-SERIAL-000B' }
        $devB = [ordered]@{ usb_vid = '303A'; usb_pid = '1001'; usb_serial = 'SYN-SERIAL-000B' }
        $apB = New-Approvals @('write') @{ board = 'B'; device = $devB } -manifestPath $mpB
        $bkB = Join-Path $priv 'fresh-b.bin'
        $r = Call 'backup' 'B' $mpB (New-Approvals @('backup') @{ board = 'B'; device = $devB } -manifestPath $mpB) $bkB $cp $commit 'COM8'
        Check "board B is an ESP32-S3 (error '$($r.Error)')" ($null -eq $r.Error -and ($r.Args -join ' ') -match '--chip esp32s3 -p COM8 read_flash')
        Blocks (Call 'write' 'B' $mpB $apB $backup $cpGiven $commit 'COM9') "board B's approval used on board A's port" 'device|serial'
        Blocks (Call 'identify' 'A' $good (New-RawApprovals (Get-ApprovalsJson @((New-Rec 'identify'), (New-Rec 'identify' @{ board = 'B'; device = [ordered]@{ usb_vid = '1A86'; usb_pid = '55D3'; usb_serial = 'syn-serial-0001' } }))))) 'one unit approved as both boards' 'both boards'

        # --- 6.5 links at ANY path component are refused (junctions; a file symlink where the platform allows it) ---
        $extArt = Join-Path $priv 'ext-art'; New-Item -ItemType Directory -Path $extArt | Out-Null
        $mpL = New-Fixture { param($m, $d)
            Get-ChildItem -LiteralPath $d -Filter *.bin | Move-Item -Destination $extArt
            if (New-Link (Join-Path $d 'viaLink') $extArt) { foreach ($a in $m.artifacts) { $a.path = 'viaLink\' + $a.path } } else { $skipped.Add('junction support') } }
        if (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $mpL) 'viaLink')) {
            Blocks (Call 'backup' 'A' $mpL (New-Approvals @('backup') -manifestPath $mpL) (Join-Path $priv 'bl1.bin')) '6.5 junction inside build/ pointing outside, artifacts reached through it' 'link'
        }
        $realDir = Join-Path $priv 'real-manifest-dir'
        $mpReal = New-Fixture $null
        Copy-Item -LiteralPath (Split-Path -Parent $mpReal) -Destination $realDir -Recurse
        $jx = Join-Path $repo 'build\jx'
        if (New-Link $jx $realDir) {
            $mpJ = Join-Path $jx 'manifest.json'
            Blocks (Call 'backup' 'A' $mpJ (New-Approvals @('backup') -manifestPath $mpJ) (Join-Path $priv 'bl2.bin')) '6.5 manifest directory is a junction to a place outside build/' 'link'
        } else { $skipped.Add('junction support') }
        $realAp = Join-Path $priv 'real-approvals'; New-Item -ItemType Directory -Path $realAp | Out-Null
        $apInReal = New-RawApprovals (Get-ApprovalsJson @((New-Rec 'identify'))) $realAp
        $apLinkDir = Join-Path $priv 'link-approvals'
        if (New-Link $apLinkDir $realAp) {
            Blocks (Call 'identify' 'A' $good (Join-Path $apLinkDir (Split-Path -Leaf $apInReal))) '6.5 approval file reached through a junction' 'link'
        } else { $skipped.Add('junction support') }
        $realBk = Join-Path $priv 'real-backups'; New-Item -ItemType Directory -Path $realBk | Out-Null
        $bkLinkDir = Join-Path $priv 'link-backups'
        if (New-Link $bkLinkDir $realBk) {
            Blocks (Call 'backup' 'A' $good $apAll (Join-Path $bkLinkDir 'b.bin')) '6.5 backup path reached through a junction' 'link'
        } else { $skipped.Add('junction support') }
        $mpS = New-Fixture { param($m, $d)
            Remove-Item -LiteralPath (Join-Path $d 'app.bin')
            try { New-Item -ItemType SymbolicLink -Path (Join-Path $d 'app.bin') -Target (Join-Path $d 'bootloader.bin') -ErrorAction Stop | Out-Null } catch { $skipped.Add('file symlink support') } }
        if ((Test-Path -LiteralPath (Join-Path (Split-Path -Parent $mpS) 'app.bin'))) {
            Blocks (Call 'backup' 'A' $mpS (New-Approvals @('backup') -manifestPath $mpS) (Join-Path $priv 'bl3.bin')) '6.5 artifact file is a symbolic link' 'link|size mismatch|hash mismatch'
        }

        # --- backup path rules ---
        Blocks (Call 'backup' 'A' $good $apAll (Join-Path $repo 'backup.bin')) 'backup file inside repository' 'outside the repository'
        Blocks (Call 'backup' 'A' $good $apAll '') 'backup without -BackupFile' 'requires -BackupFile'
        Set-Content -LiteralPath (Join-Path $priv 'exists.bin') -Value 'x'
        Blocks (Call 'backup' 'A' $good $apAll (Join-Path $priv 'exists.bin')) 'backup would overwrite a file' 'overwrite'

        # --- write-specific ---
        $apW = New-Approvals @('write') -manifestPath $good   # no backup yet: backup_sha256 is a well-formed placeholder
        Blocks (Call 'write' 'A' $good $apW $backup $cp) 'write with item 16 NOT GIVEN' 'sign-off not GIVEN'
        Blocks (Call 'write' 'A' $good $apW $backup $cpGiven) 'write without an existing backup' 'existing backup'
        [IO.File]::WriteAllBytes($backup, [byte[]]::new(1000))
        Blocks (Call 'write' 'A' $good $apW $backup $cpGiven) 'write with backup smaller than bound capacity' 'backup size'
        $fs = [IO.File]::Open($backup, 'Open', 'Write'); $fs.SetLength(16777216); $fs.Close()
        $apBadBk = New-Approvals @('write') @{ backup_sha256 = ('d' * 64) } -manifestPath $good
        Blocks (Call 'write' 'A' $good $apBadBk $backup $cpGiven) 'write approval not bound to this backup' 'backup_sha256'
        $script:FakeUsb['COM9'].Serial = 'SYN-SERIAL-0002'
        Blocks (Call 'write' 'A' $good (New-Approvals @('write') -manifestPath $good) $backup $cpGiven) '6.6 write on a different unit' 'device|serial'
        $script:FakeUsb['COM9'].Serial = 'SYN-SERIAL-0001'
        Blocks (Call 'write' 'A' $good (New-Approvals @('write') @{ flash_size_bytes = 8388608 } $good) $backup $cpGiven) '6.6 write approval names 8 MiB but the manifest says 16 MiB' 'capacity'
        Blocks (Call 'write' 'A' $good (New-Approvals @('write') -manifestPath $good) $backup $cpGiven (('f' * 40))) '6.6 write with the wrong expected commit' 'stale commit'

        # --- positive cases ---
        $r = Call 'identify' 'A' $good $apAll
        Check 'identify with its own approval builds flash_id only' ($null -eq $r.Error -and ($r.Args -join ' ') -eq '-m esptool --chip esp32s3 -p COM9 flash_id')
        $r = Call 'backup' 'A' $good $apAll (Join-Path $priv 'fresh-backup.bin')
        Check 'backup with its own approval reads the bound 16 MiB capacity' ($null -eq $r.Error -and ($r.Args -join ' ') -match 'read_flash 0x0 0x1000000 ')
        $m2 = New-Fixture { param($m, $d) $m.boards.A.flash_size_bytes = 8388608 }
        $ap2 = New-Approvals @('backup') @{ flash_size_bytes = 8388608 } $m2
        $r = Call 'backup' 'A' $m2 $ap2 (Join-Path $priv 'fresh-backup2.bin')
        Check "backup size follows the manifest capacity (8 MiB), not an assumed 16 MiB (error '$($r.Error)')" ($null -eq $r.Error -and ($r.Args -join ' ') -match 'read_flash 0x0 0x800000 ')
        $apGood = New-Approvals @('write') -manifestPath $good   # backup exists now, hash bound
        $r = Call 'write' 'A' $good $apGood $backup $cpGiven
        $joined = $r.Args -join ' '
        Check "write builds with approval, sign-off, backup and complete set (error '$($r.Error)')" ($null -eq $r.Error)
        Check 'write flashes all three roles at their offsets' ($joined -match ' 0x0 .*bootloader\.bin 0x8000 .*partition-table\.bin 0x10000 .*app\.bin')
        Check 'write takes flash settings from the manifest' ($joined -match '--flash_mode dio --flash_size 16MB --flash_freq 80m')
        Check 'write has no erase flag' ($joined -notmatch 'erase')
        # 6.3 boundary: an approval with exactly 24 hours of lifetime is accepted
        $r = Call 'identify' 'A' $good (New-Approvals @('identify') @{ issued_utc = '2029-12-31T12:00:00Z'; expires_utc = '2030-01-01T12:00:00Z' })
        Check "6.3 lifetime of exactly 24 hours is accepted (error '$($r.Error)')" ($null -eq $r.Error)

        # --- 6.5 re-verification right before execution (the same checks run again; nothing is executed) ---
        try {
            $pW = CallParams 'write' 'A' $good $apGood $backup $cpGiven
            $first = New-EsptoolCall @pW
            Check 'recheck: unchanged inputs pass the pre-execution recheck' ($null -eq (Confirm-CallStillValid -First $first -Params $pW))
            $appBin = Join-Path (Split-Path -Parent $good) 'app.bin'
            $orig = [IO.File]::ReadAllBytes($appBin); $chg = $orig.Clone(); $chg[7] = ($chg[7] + 1) % 256
            [IO.File]::WriteAllBytes($appBin, $chg)
            $err = Confirm-CallStillValid -First $first -Params $pW
            Check "recheck: an artifact changed after the command was built is caught (got '$err')" ($null -ne $err -and $err -match 'hash mismatch')
            [IO.File]::WriteAllBytes($appBin, $orig)
            $bkBytes = [IO.File]::ReadAllBytes($backup); $bkNew = $bkBytes.Clone(); $bkNew[0] = 1
            [IO.File]::WriteAllBytes($backup, $bkNew)
            $err = Confirm-CallStillValid -First $first -Params $pW
            Check "recheck: a backup changed after the command was built is caught (got '$err')" ($null -ne $err -and $err -match 'backup')
            [IO.File]::WriteAllBytes($backup, $bkBytes)
            $script:FakeUsb['COM9'].Serial = 'SYN-SERIAL-0002'
            $err = Confirm-CallStillValid -First $first -Params $pW
            Check "recheck: a different unit on the port after the command was built is caught (got '$err')" ($null -ne $err -and $err -match 'device|serial')
            $script:FakeUsb['COM9'].Serial = 'SYN-SERIAL-0001'
            $pLate = $pW.Clone(); $pLate.Now = [datetime]::new(2030, 1, 2, 0, 0, 0, [DateTimeKind]::Utc)
            $err = Confirm-CallStillValid -First $first -Params $pLate
            Check "recheck: an approval that expired after the command was built is caught (got '$err')" ($null -ne $err -and $err -match 'expired')
            Check 'recheck: unchanged inputs still pass after restoring them' ($null -eq (Confirm-CallStillValid -First $first -Params $pW))
        } catch { Check "6.5 Confirm-CallStillValid exists and runs ($($_.Exception.Message))" $false }

        Check 'the fake device lookup was the one in use' ($script:FakeLookups -gt 0)
        Check 'zero esptool invocations in the whole self-test' ($script:EsptoolInvocations -eq 0)
        if ($fail.Count -gt 0) {
            Write-Host "flash-bench self-test FAILED ($($fail.Count)): $($fail -join '; ')"
            exit 2
        }
        $note = if ($skipped.Count -gt 0) { " Skipped (platform): $(($skipped | Select-Object -Unique) -join ', ')." } else { '' }
        Write-Host "flash-bench self-test PASSED (every block case refused, positive cases built, 0 esptool invocations, no hardware, no port, fake device lookup only).$note"
        exit 0
    }
    finally {
        foreach ($l in $script:links) { try { [IO.Directory]::Delete($l) } catch { } }
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}


# ---- real invocation ----
if (-not $Action) { Write-Host 'Specify -Action identify|backup|write (or -SelfTest).'; exit 1 }
if (-not $Port) { Write-Host 'Specify -Port (owner-supplied COM port; never guessed).'; exit 1 }
$Root = (Resolve-Path -LiteralPath $Root).Path
if (-not $Manifest) { $Manifest = Join-Path $Root 'build\firmware-manifest.json' }
$checkpoint = Join-Path $Root 'docs\tasks\OVL-007-G1-BENCH-CHECKPOINT.md'
$head = (& git -C $Root rev-parse HEAD 2>$null)
if ($LASTEXITCODE -ne 0) { $head = '' }

$callParams = @{ Action = $Action; Port = $Port; Board = $Board; BackupFile = $BackupFile; RepoRoot = $Root; ManifestPath = $Manifest
                 CheckpointPath = $checkpoint; ApprovalFile = $ApprovalFile; ExpectedCommit = [string]$head }
$call = New-EsptoolCall @callParams
if ($call.Error) { Write-Host "REFUSED: $($call.Error)"; exit 1 }

Write-Host ('command: python ' + ($call.Args -join ' '))
if (-not $Execute) { Write-Host 'DRY RUN: nothing executed. Add -Execute to run this exact command.'; exit 0 }

# Re-verify everything (re-read and re-hash artifacts and backup, re-validate approval and device) right before the process starts.
$stale = Confirm-CallStillValid -First $call -Params $callParams
if ($stale) { Write-Host "REFUSED: $stale"; exit 1 }
exit (Invoke-Esptool $call.Args)
