<#
.SYNOPSIS
  Shared, side-effect-free policy checks for tools/flash-bench.ps1 and tools/hw-preflight.ps1 (SB06).
  Dot-source only. Nothing here opens a port, runs esptool, writes a file or grants permission.

.DESCRIPTION
  Test-ArtifactSet  validates a firmware manifest (schema 2) for one board against the files on disk,
                    including the binary partition table.
  Test-Approval     validates an owner-held approval file (schema 1) and returns the one record for an action and board.
  Test-DeviceBinding compares the record's USB device identity with a read-only PnP lookup of the named port.
  All of them return an Error string (or $null) and never throw for bad input.

  JSON is read with System.Text.Json through ConvertFrom-StrictJson below, not ConvertFrom-Json:
  exact types (a string is a string, an array is an array), no duplicate keys, no comments, no trailing
  commas, and date strings stay raw text. Every object must carry exactly the property set the schema names.

  An approval record is only a precondition that must be present and consistent. A script accepting
  a record cannot grant permission; the owner's decision happens outside this code (see
  docs/hardware/G1_STAGED_APPROVALS_PROPOSAL.md). A blank, stale, conflicting or malformed entry blocks.
#>

if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'artifact-policy.ps1 needs PowerShell 7 or later (System.Text.Json).' }

# Strict JSON -> plain .NET values. Objects become Dictionary<string, object> with ordinal keys, arrays List<object>,
# strings string, integer tokens long, any other number double, true/false bool, null $null.
# Duplicate property names (including escaped spellings) are an error. Comments and trailing commas are not accepted.
function ConvertFrom-JsonElement([System.Text.Json.JsonElement]$e) {
    switch ($e.ValueKind.ToString()) {
        'Object' {
            $d = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
            foreach ($p in $e.EnumerateObject()) {
                if ($d.ContainsKey($p.Name)) { throw [FormatException]::new('duplicate property') }
                $d[$p.Name] = ConvertFrom-JsonElement $p.Value
            }
            return $d
        }
        'Array' {
            $l = [System.Collections.Generic.List[object]]::new()
            foreach ($x in $e.EnumerateArray()) { $l.Add((ConvertFrom-JsonElement $x)) }
            return , $l
        }
        'String' { return [string]$e.GetString() }
        'Number' {
            $raw = $e.GetRawText()
            if ($raw -cmatch '^-?[0-9]{1,18}\z') { return [long]::Parse($raw, [Globalization.CultureInfo]::InvariantCulture) }
            return [double]$e.GetDouble()
        }
        'True' { return $true }
        'False' { return $false }
        'Null' { return $null }
        default { throw [FormatException]::new('unsupported JSON value') }
    }
}

function ConvertFrom-StrictJson([string]$Text) {
    $opts = [System.Text.Json.JsonDocumentOptions]::new()
    $opts.CommentHandling = [System.Text.Json.JsonCommentHandling]::Disallow
    $opts.AllowTrailingCommas = $false
    $opts.MaxDepth = 16
    $doc = [System.Text.Json.JsonDocument]::Parse($Text, $opts)
    try { return (ConvertFrom-JsonElement $doc.RootElement) } finally { $doc.Dispose() }
}

$script:JsonObj = [System.Collections.Generic.Dictionary[string, object]]
$script:JsonArr = [System.Collections.Generic.List[object]]

# Both bench boards are ESP32-S3, so the chip cannot catch a swapped board. The USB serial number in each approval does.
$script:BoardChip = @{ A = 'esp32s3'; B = 'esp32s3' }
$script:AppPartitionNames = @('app', 'factory')   # 'factory' is the name in ESP-IDF's standard layout
$script:ChipBootloaderOffset = @{ esp32s3 = [uint64]0x0; esp32 = [uint64]0x1000 }
$script:PartitionTableOffset = [uint64]0x8000
$script:PartitionTableReservedEnd = [uint64]0x9000   # one 4 KiB sector reserved for the table
$script:AllowedRoles = @('bootloader', 'partition-table', 'app')
$script:AllowedFlashModes = @('dio', 'qio', 'dout')
$script:AllowedFlashFreqs = @('40m', '80m')
$script:AllowedFlashMiB = @(2, 4, 8, 16, 32)
$script:MaxApprovalLifetime = [timespan]::FromHours(24)
$script:MaxJsonBytes = 1048576
$script:ApprovalActions = @('identify', 'backup', 'write')
$script:ApprovalBaseKeys = @('action', 'board', 'status', 'approver', 'reviewer', 'issued_utc', 'expires_utc', 'commit', 'device')

# Untrusted text (file contents, device names) is shown only after control characters are removed and the length is capped.
function Format-Untrusted([string]$s, [int]$max = 48) {
    if ($null -eq $s) { return '' }
    $t = [regex]::Replace($s, '[^\x20-\x7E]', '?')
    if ($t.Length -gt $max) { $t = $t.Substring(0, $max) + '...' }
    return $t
}

function Get-Chip([string]$board) {
    if ($board -cmatch '^[AB]\z' -and $script:BoardChip.ContainsKey($board)) { return $script:BoardChip[$board] }
    return $null
}

function ConvertTo-Offset($value) {
    if ($value -is [string] -and $value -cmatch '^0x[0-9a-fA-F]{1,8}\z') { return [uint64]([Convert]::ToUInt64($value.Substring(2), 16)) }
    return $null
}

function Get-FlashSizeArg([uint64]$bytes) {
    foreach ($m in $script:AllowedFlashMiB) { if ($bytes -eq [uint64]$m * 1MB) { return "${m}MB" } }
    return $null
}

function Get-Sha256Lower([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Get-Sha256OfBytes([byte[]]$bytes) { return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant() }

# ---------------------------------------------------------------------------------------------
# Paths. Text containment alone is not enough: a junction or symbolic link at ANY component can lead outside.
function Test-PathContained([string]$path, [string]$root) {
    $full = [IO.Path]::GetFullPath($path)
    $r = [IO.Path]::GetFullPath($root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    return $full.StartsWith($r, [StringComparison]::OrdinalIgnoreCase)
}

function Test-OutsideRepository([string]$path, [string]$repoRoot) {
    return -not (Test-PathContained $path $repoRoot)
}

# $null when the text form is acceptable, otherwise the reason. Refuses device-namespace paths and
# alternate data streams (a colon anywhere but a leading drive letter) on Windows.
function Get-PathTextError([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return 'path is empty' }
    if ($path.IndexOf([char]0) -ge 0) { return 'path contains a NUL character' }
    if ([IO.Path]::DirectorySeparatorChar -eq '\') {
        if ($path -match '^[\\/]{2}[?.][\\/]') { return 'device-namespace paths are refused' }
        $rest = $path -replace '^[A-Za-z]:', ''
        if ($rest.Contains(':')) { return "path contains ':' (alternate data stream or device name)" }
    }
    return $null
}

# Returns the first existing path component (from the drive root down to the leaf) that is a reparse point
# (junction, symbolic link, mount point), or $null. Components that do not exist yet end the walk.
function Get-LinkInPath([string]$path) {
    $full = [IO.Path]::GetFullPath($path)
    $root = [IO.Path]::GetPathRoot($full)
    $cur = $root.TrimEnd('\', '/')
    $segments = @($full.Substring($root.Length) -split '[\\/]' | Where-Object { $_ -ne '' })
    $check = @($root) + @(foreach ($s in $segments) { $cur = $cur + [IO.Path]::DirectorySeparatorChar + $s; $cur })
    foreach ($c in $check) {
        try { $attr = [IO.File]::GetAttributes($c) } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { break } catch { return $c }
        if ($attr -band [IO.FileAttributes]::ReparsePoint) { return $c }
    }
    return $null
}

# ---------------------------------------------------------------------------------------------
# Strict JSON reading and field checks
function Read-StrictJsonFile([string]$Path, [string]$What) {
    function JFail([string]$m) { return @{ Error = $m; Value = $null; Sha256 = $null } }
    try {
        $len = ([IO.FileInfo]::new($Path)).Length
        if ($len -gt $script:MaxJsonBytes) { return (JFail "$What is larger than $($script:MaxJsonBytes) bytes") }
        $bytes = [IO.File]::ReadAllBytes($Path)
    } catch { return (JFail "$What cannot be read") }
    try { $text = ([Text.UTF8Encoding]::new($false, $true)).GetString($bytes) } catch { return (JFail "$What is not valid JSON (not valid UTF-8)") }
    if ($text.Length -gt 0 -and $text[0] -eq [char]0xFEFF) { $text = $text.Substring(1) }
    try { $value = ConvertFrom-StrictJson $text } catch {
        $ex = $_.Exception; while ($ex.InnerException) { $ex = $ex.InnerException }
        return (JFail "$What is not valid JSON ($(Format-Untrusted $ex.Message 90))")
    }
    return @{ Error = $null; Value = $value; Sha256 = (Get-Sha256OfBytes $bytes) }
}

# Exact property set: every name in $Required present, nothing else, names compared case-sensitively.
function Test-ExactKeys($Obj, [string[]]$Required, [string]$What) {
    if ($Obj -isnot $script:JsonObj) { return "$What must be a JSON object" }
    foreach ($k in $Obj.Keys) { if ($Required -cnotcontains $k) { return "$What has unknown property '$(Format-Untrusted $k)'" } }
    foreach ($k in $Required) { if (-not $Obj.ContainsKey($k)) { return "$What is missing property '$k'" } }
    return $null
}

# $null when $v is a string that fully matches $Pattern (case-sensitive; anchored with \z by the caller).
function Get-StringError($v, [string]$What, [string]$Pattern = '', [string]$Expect = '') {
    if ($v -isnot [string]) { return "$What must be a string" }
    if ($v.Length -gt 256) { return "$What is too long" }
    if ($Pattern -and $v -cnotmatch $Pattern) { return "$What is malformed$(if ($Expect) { ' (' + $Expect + ')' })" }
    return $null
}

# ---------------------------------------------------------------------------------------------
# ESP partition table binary: 32-byte entries (0xAA 0x50, type, subtype, offset LE32, size LE32, 16-byte name, flags LE32),
# one MD5 row (0xEB 0xEB, 14 x 0xFF, 16-byte digest of all entry bytes before it), then 0xFF padding.
function Get-LE32([byte[]]$b, [int]$p) { return [uint64]$b[$p] -bor ([uint64]$b[$p + 1] -shl 8) -bor ([uint64]$b[$p + 2] -shl 16) -bor ([uint64]$b[$p + 3] -shl 24) }

function Test-PartitionTableBinary([byte[]]$b, [uint64]$flashBytes, [string]$appName, [uint64]$appOffset, [uint64]$appSize) {
    $pt = 'partition table'
    if ($b.Length -eq 0 -or ($b.Length % 32) -ne 0) { return "$pt length must be a non-zero multiple of 32 bytes (got $($b.Length))" }
    if ([uint64]$b.Length -gt ($script:PartitionTableReservedEnd - $script:PartitionTableOffset)) { return "$pt image is larger than its 4 KiB sector" }
    $entries = New-Object System.Collections.Generic.List[object]
    $pos = 0; $md5Ok = $false
    while ($pos -lt $b.Length) {
        if ($b[$pos] -eq 0xAA -and $b[$pos + 1] -eq 0x50) {
            if ($entries.Count -ge 95) { return "$pt has more than 95 entries" }
            $nameBytes = [byte[]]$b[($pos + 12)..($pos + 27)]
            $z = [Array]::IndexOf($nameBytes, [byte]0)
            $len = if ($z -ge 0) { $z } else { 16 }
            $nameOk = $len -gt 0
            for ($k = 0; $k -lt $len; $k++) { if ($nameBytes[$k] -lt 0x21 -or $nameBytes[$k] -gt 0x7E) { $nameOk = $false } }
            for ($k = $len; $k -lt 16; $k++) { if ($nameBytes[$k] -ne 0) { $nameOk = $false } }
            if (-not $nameOk) { return "$pt entry $($entries.Count) has an invalid name" }
            $entries.Add(@{ Type = [int]$b[$pos + 2]; Sub = [int]$b[$pos + 3]; Offset = (Get-LE32 $b ($pos + 4)); Size = (Get-LE32 $b ($pos + 8))
                            Name = [Text.Encoding]::ASCII.GetString($nameBytes, 0, $len) })
            $pos += 32
            continue
        }
        if ($b[$pos] -eq 0xEB -and $b[$pos + 1] -eq 0xEB) {
            for ($k = 2; $k -lt 16; $k++) { if ($b[$pos + $k] -ne 0xFF) { return "$pt MD5 row is malformed" } }
            $slice = [byte[]]::new($pos); [Array]::Copy($b, 0, $slice, 0, $pos)
            $digest = [Security.Cryptography.MD5]::HashData($slice)
            for ($k = 0; $k -lt 16; $k++) { if ($digest[$k] -ne $b[$pos + 16 + $k]) { return "$pt MD5 does not match its entries (corrupt or edited table)" } }
            $md5Ok = $true; $pos += 32
            break
        }
        if ($b[$pos] -eq 0xFF -and $b[$pos + 1] -eq 0xFF) { break }
        return ("$pt has an invalid entry magic 0x{0:X2}{1:X2} at offset 0x{2:x}" -f $b[$pos], $b[$pos + 1], $pos)
    }
    for ($k = $pos; $k -lt $b.Length; $k++) {
        if ($b[$k] -ne 0xFF) { return "$pt has data at offset 0x$('{0:x}' -f $k) after its end that is not 0xFF padding$(if ($md5Ok) { ' (after the MD5 row)' })" }
    }
    if (-not $md5Ok) { return "$pt has no MD5 row (required: it detects a corrupt or edited table)" }
    if ($entries.Count -eq 0) { return "$pt has no entries" }

    foreach ($e in $entries) {
        $n = $e.Name
        if ($e.Size -eq 0) { return "$pt entry '$n' has size 0" }
        if ($e.Offset -lt $script:PartitionTableReservedEnd) { return "$pt entry '$n' starts before 0x9000 (the bootloader and table area is reserved)" }
        $align = if ($e.Type -eq 0) { [uint64]0x10000 } else { [uint64]0x1000 }
        if (($e.Offset % $align) -ne 0) { return "$pt entry '$n' offset 0x$('{0:x}' -f $e.Offset) is not aligned to 0x$('{0:x}' -f $align)" }
        if ($e.Offset + $e.Size -gt $flashBytes) { return "$pt entry '$n' ends at 0x$('{0:x}' -f ($e.Offset + $e.Size)) which exceeds the flash capacity" }
    }
    $names = @{}
    foreach ($e in $entries) { if ($names.ContainsKey($e.Name)) { return "$pt has duplicate partition names ('$($e.Name)'); names must be unique" }; $names[$e.Name] = $true }
    $sorted = @($entries | Sort-Object { $_.Offset })
    for ($k = 1; $k -lt $sorted.Count; $k++) {
        if ($sorted[$k - 1].Offset + $sorted[$k - 1].Size -gt $sorted[$k].Offset) { return "$pt entries '$($sorted[$k - 1].Name)' and '$($sorted[$k].Name)' overlap" }
    }
    $app = @($entries | Where-Object { $_.Name -ceq $appName })
    if ($app.Count -ne 1) { return "$pt has no entry named $appName" }
    if ($app[0].Type -ne 0) { return "$pt entry $appName is not of type app (0x00)" }
    if (@($entries | Where-Object { $_.Type -eq 0 }).Count -ne 1) { return "$pt has more than one application partition" }
    if ($app[0].Offset -ne $appOffset -or $app[0].Size -ne $appSize) {
        return "$pt app entry (offset 0x$('{0:x}' -f $app[0].Offset), size 0x$('{0:x}' -f $app[0].Size)) does not match the manifest app partition (offset 0x$('{0:x}' -f $appOffset), size 0x$('{0:x}' -f $appSize))"
    }
    return $null
}

# ---------------------------------------------------------------------------------------------
# Manifest + artifact set. Returns @{ Error; Items; FlashBytes; FlashMode; FlashFreq; ManifestSha256; Commit }
function Test-ArtifactSet {
    param([string]$ManifestPath, [string]$Board, [string]$ExpectedCommit, [string]$Root)
    function Fail([string]$m) { return @{ Error = $m; Items = @() } }

    $chip = Get-Chip $Board
    if (-not $chip) { return (Fail "unknown board '$(Format-Untrusted $Board)'") }
    if (-not $ExpectedCommit -or $ExpectedCommit -notmatch '^[0-9a-fA-F]{40}\z') { return (Fail 'expected commit unknown or not a full 40-hex revision') }
    if (-not $ManifestPath -or -not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) { return (Fail "manifest missing: $ManifestPath") }
    $textErr = Get-PathTextError $ManifestPath
    if ($textErr) { return (Fail "manifest path refused: $textErr") }
    $manifestFull = [IO.Path]::GetFullPath($ManifestPath)
    $manifestDir = Split-Path -Parent $manifestFull
    if (-not (Test-PathContained $manifestFull $Root)) { return (Fail "manifest path outside allowed root: $manifestFull") }
    $link = Get-LinkInPath $manifestFull
    if ($link) { return (Fail "manifest path contains a link (reparse point), refused: $link") }
    $rd = Read-StrictJsonFile $manifestFull 'manifest'
    if ($rd.Error) { return (Fail $rd.Error) }
    $m = $rd.Value

    $e = Test-ExactKeys $m @('schema', 'commit', 'idf_version', 'sdk', 'sdkconfig_sha256', 'boards', 'artifacts') 'manifest'
    if ($e) { return (Fail $e) }
    if ($m['schema'] -isnot [long] -or $m['schema'] -ne 2) { return (Fail 'manifest schema must be 2 (an integer)') }
    $e = Get-StringError $m['commit'] 'manifest commit' '^[0-9a-fA-F]{40}\z' 'a full 40-hex revision'
    if ($e) { return (Fail $e) }
    $commit = [string]$m['commit']
    if ($commit -ne $ExpectedCommit) { return (Fail "stale commit: manifest built from $commit, expected $ExpectedCommit") }
    foreach ($f in 'idf_version', 'sdk') {
        $e = Get-StringError $m[$f] "manifest $f" '^[\x21-\x7E][\x20-\x7E]{0,127}\z' 'printable text, 1 to 128 characters'
        if ($e) { return (Fail $e) }
    }
    $e = Get-StringError $m['sdkconfig_sha256'] 'manifest sdkconfig_sha256' '^[0-9a-fA-F]{64}\z' '64 hex digits'
    if ($e) { return (Fail $e) }

    # Board table: every declared board must be known, complete, and carry the chip its letter implies (no target swap).
    $boards = $m['boards']
    if ($boards -isnot $script:JsonObj) { return (Fail 'manifest boards must be a JSON object') }
    foreach ($bn in $boards.Keys) {
        $expectChip = Get-Chip $bn
        if (-not $expectChip) { return (Fail "unknown board '$(Format-Untrusted $bn)' in manifest") }
        $b = $boards[$bn]
        $e = Test-ExactKeys $b @('chip', 'flash_size_bytes', 'flash_mode', 'flash_freq', 'partitions') "manifest board $bn"
        if ($e) { return (Fail $e) }
        $e = Get-StringError $b['chip'] "board $bn chip"
        if ($e) { return (Fail $e) }
        if ($b['chip'] -cne $expectChip) { return (Fail "target mismatch: board $bn requires chip $expectChip, manifest says '$(Format-Untrusted $b['chip'])'") }
        if ($b['flash_size_bytes'] -isnot [long]) { return (Fail "board $bn flash_size_bytes must be an integer") }
        if ($b['flash_size_bytes'] -le 0 -or -not (Get-FlashSizeArg ([uint64]$b['flash_size_bytes']))) { return (Fail "board $bn flash_size_bytes $($b['flash_size_bytes']) is not a supported size") }
        foreach ($f in 'flash_mode', 'flash_freq') { $e = Get-StringError $b[$f] "board $bn $f"; if ($e) { return (Fail $e) } }
        if ($script:AllowedFlashModes -cnotcontains $b['flash_mode']) { return (Fail "flash_mode '$(Format-Untrusted $b['flash_mode'])' not allowed") }
        if ($script:AllowedFlashFreqs -cnotcontains $b['flash_freq']) { return (Fail "flash_freq '$(Format-Untrusted $b['flash_freq'])' not allowed") }
        if ($b['partitions'] -isnot $script:JsonArr) { return (Fail "board $bn partitions must be a JSON array") }
        $pi = 0
        foreach ($pe in $b['partitions']) {
            $pi++
            $e = Test-ExactKeys $pe @('name', 'offset', 'size') "board $bn partition $pi"
            if ($e) { return (Fail $e) }
            $e = Get-StringError $pe['name'] "board $bn partition $pi name" '^[A-Za-z0-9_.-]{1,16}\z' '1 to 16 characters'
            if ($e) { return (Fail $e) }
            foreach ($f in 'offset', 'size') { $e = Get-StringError $pe[$f] "board $bn partition $pi $f"; if ($e) { return (Fail $e) } }
        }
    }
    if (-not $boards.ContainsKey($Board)) { return (Fail "board $Board not declared in manifest") }
    $bd = $boards[$Board]
    $flashBytes = [uint64]$bd['flash_size_bytes']
    $mode = [string]$bd['flash_mode']; $freq = [string]$bd['flash_freq']

    # Artifact entries: unknown target or role anywhere in the file denies the whole manifest.
    if ($m['artifacts'] -isnot $script:JsonArr) { return (Fail 'manifest artifacts must be a JSON array') }
    $mine = New-Object System.Collections.Generic.List[object]
    $ai = 0
    foreach ($a in $m['artifacts']) {
        $ai++
        $e = Test-ExactKeys $a @('target', 'role', 'offset', 'path', 'size', 'sha256') "manifest artifact $ai"
        if ($e) { return (Fail $e) }
        foreach ($f in 'target', 'role', 'offset', 'path', 'sha256') { $e = Get-StringError $a[$f] "manifest artifact $ai $f"; if ($e) { return (Fail $e) } }
        if ($a['size'] -isnot [long] -or $a['size'] -le 0) { return (Fail "size missing or not a positive integer for artifact $ai") }
        $t = [string]$a['target']; $r = [string]$a['role']
        if (-not (Get-Chip $t)) { return (Fail "unknown target '$(Format-Untrusted $t)' in artifact entry") }
        if ($script:AllowedRoles -cnotcontains $r) { return (Fail "unknown role '$(Format-Untrusted $r)' (target $t)") }
        if ($t -ceq $Board) { $mine.Add($a) }
    }
    foreach ($r in $script:AllowedRoles) {
        $n = 0; foreach ($a in $mine) { if ($a['role'] -ceq $r) { $n++ } }
        if ($n -eq 0) { return (Fail "missing role '$r' for board $Board (complete set required)") }
        if ($n -gt 1) { return (Fail "duplicate role '$r' for board $Board") }
    }

    $items = @()
    $seen = @{}
    foreach ($a in $mine) {
        $role = [string]$a['role']
        $off = ConvertTo-Offset $a['offset']
        if ($null -eq $off) { return (Fail "malformed offset for role '$role'") }
        if ($seen.ContainsKey($off)) { return (Fail "duplicate offset 0x$('{0:x}' -f $off) ($($seen[$off]) and $role)") }
        $seen[$off] = $role
        $sha = [string]$a['sha256']
        if ($sha -cnotmatch '^[0-9a-fA-F]{64}\z') { return (Fail "sha256 malformed for role '$role'") }
        $items += @{ Role = $role; Offset = $off; Size = [uint64]$a['size']; Sha = $sha.ToLowerInvariant(); Rel = [string]$a['path'] }
    }

    # Role offsets for this chip, partition bounds, flash capacity, non-overlap.
    $byRole = @{}; foreach ($i in $items) { $byRole[$i.Role] = $i }
    if ($byRole['bootloader'].Offset -ne $script:ChipBootloaderOffset[$chip]) { return (Fail "target mismatch: bootloader offset must be 0x$('{0:x}' -f $script:ChipBootloaderOffset[$chip]) for $chip") }
    if ($byRole['partition-table'].Offset -ne $script:PartitionTableOffset) { return (Fail 'partition-table offset must be 0x8000') }
    $appPart = @($bd['partitions'] | Where-Object { $script:AppPartitionNames -ccontains $_['name'] })
    if ($appPart.Count -ne 1) { return (Fail 'board must declare exactly one partition named app or factory') }
    $po = ConvertTo-Offset $appPart[0]['offset']; $ps = ConvertTo-Offset $appPart[0]['size']
    if ($null -eq $po -or $null -eq $ps -or $ps -eq 0) { return (Fail 'app partition offset/size malformed') }
    if ($po -lt $script:PartitionTableReservedEnd) { return (Fail 'app partition overlaps the partition table sector') }
    if ($po + $ps -gt $flashBytes) { return (Fail 'partition bounds exceed declared flash capacity') }
    if ($byRole['app'].Offset -ne $po) { return (Fail 'partition bounds: app offset does not equal the app partition offset') }
    if ($byRole['app'].Size -gt $ps) { return (Fail 'partition bounds: app image larger than its partition') }
    foreach ($i in $items) { if ($i.Offset + $i.Size -gt $flashBytes) { return (Fail "partition bounds: $($i.Role) exceeds flash capacity") } }
    if ($byRole['bootloader'].Offset + $byRole['bootloader'].Size -gt $script:PartitionTableOffset) { return (Fail 'overlap: bootloader runs into the partition table') }
    if ($byRole['partition-table'].Size -gt ($script:PartitionTableReservedEnd - $script:PartitionTableOffset)) { return (Fail 'overlap: partition table larger than its sector') }
    $sorted = @($items | Sort-Object { $_.Offset })
    for ($k = 1; $k -lt $sorted.Count; $k++) {
        if ($sorted[$k - 1].Offset + $sorted[$k - 1].Size -gt $sorted[$k].Offset) { return (Fail "overlap: $($sorted[$k - 1].Role) and $($sorted[$k].Role)") }
    }

    # Files: relative, plain names, no link at any component, regular, exact size, exact hash (hashed from the bytes that were read).
    $tableBytes = $null
    foreach ($i in $items) {
        $rel = $i.Rel
        $segs = @(if ($rel) { $rel -split '[\\/]' })
        $bad = (-not $rel) -or [IO.Path]::IsPathRooted($rel) -or $segs.Count -eq 0
        foreach ($s in $segs) {
            if ($s -cnotmatch '^[A-Za-z0-9_][A-Za-z0-9._-]{0,63}\z' -or $s.EndsWith('.') -or $s -imatch '^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?\z') { $bad = $true }
        }
        if ($bad) { return (Fail "artifact path outside allowed root or malformed: '$(Format-Untrusted $rel)'") }
        $p = [IO.Path]::GetFullPath((Join-Path $manifestDir $rel))
        if (-not (Test-PathContained $p $manifestDir)) { return (Fail "artifact path outside allowed root: '$(Format-Untrusted $rel)'") }
        $link = Get-LinkInPath $p
        if ($link) { return (Fail "artifact path contains a link (reparse point), refused: $rel (at $link)") }
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { return (Fail "artifact missing: $rel") }
        $fi = Get-Item -LiteralPath $p
        if ($fi.Attributes -band [IO.FileAttributes]::ReparsePoint) { return (Fail "artifact is a link, refused: $rel") }
        if ([uint64]$fi.Length -ne $i.Size) { return (Fail "size mismatch: $rel (manifest $($i.Size), file $($fi.Length))") }
        $bytes = [IO.File]::ReadAllBytes($p)
        if ([uint64]$bytes.Length -ne $i.Size) { return (Fail "size mismatch: $rel (manifest $($i.Size), file $($bytes.Length))") }
        if ((Get-Sha256OfBytes $bytes) -ne $i.Sha) { return (Fail "hash mismatch: $rel") }
        if ($i.Role -eq 'partition-table') { $tableBytes = $bytes }
        $i.Path = $p
    }
    $tableErr = Test-PartitionTableBinary $tableBytes $flashBytes $appPart[0]['name'] $po $ps
    if ($tableErr) { return (Fail $tableErr) }
    return @{ Error = $null; Items = ($sorted | ForEach-Object { $_ }); FlashBytes = $flashBytes; FlashMode = $mode; FlashFreq = $freq
              ManifestSha256 = $rd.Sha256; Commit = $commit }
}

# Names of the boards a manifest declares, for hw-preflight. Strict parse; no field other than the board keys is read.
function Get-ManifestBoardNames([string]$ManifestPath) {
    $rd = Read-StrictJsonFile $ManifestPath 'manifest'
    if ($rd.Error) { return @{ Error = $rd.Error; Boards = @() } }
    if ($rd.Value -isnot $script:JsonObj -or -not $rd.Value.ContainsKey('boards') -or $rd.Value['boards'] -isnot $script:JsonObj) { return @{ Error = 'manifest boards must be a JSON object'; Boards = @() } }
    return @{ Error = $null; Boards = @($rd.Value['boards'].Keys) }
}

# ---------------------------------------------------------------------------------------------
# Approvals (schema 1)
function ConvertFrom-UtcZ([string]$s) {
    if ($s -cnotmatch '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z\z') { return $null }
    $dt = [datetime]::MinValue
    $styles = [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal
    if (-not [datetime]::TryParseExact($s, "yyyy-MM-dd'T'HH:mm:ss'Z'", [Globalization.CultureInfo]::InvariantCulture, $styles, [ref]$dt)) { return $null }
    return $dt
}

# Schema-level check of one record. The action decides which properties the record must carry:
#   identify: base + device;  backup: + manifest_sha256, chip_id, flash_size_bytes;  write: + backup_sha256.
function Test-ApprovalRecord($r, [int]$n) {
    $w = "approval record $n"
    if ($r -isnot $script:JsonObj) { return "$w must be a JSON object" }
    if (-not $r.ContainsKey('action')) { return "$w is missing property 'action'" }
    if ($r['action'] -isnot [string]) { return "$w action must be a string" }
    $a = $r['action']
    if ($script:ApprovalActions -cnotcontains $a) { return "$w action must be one of identify, backup, write" }
    $req = @($script:ApprovalBaseKeys)
    if ($a -ne 'identify') { $req += @('manifest_sha256', 'chip_id', 'flash_size_bytes') }
    if ($a -eq 'write') { $req += 'backup_sha256' }
    $e = Test-ExactKeys $r $req $w
    if ($e) { return $e }
    $e = Get-StringError $r['board'] "$w board" '^[AB]\z' 'A or B'; if ($e) { return $e }
    $e = Get-StringError $r['status'] "$w status" '^[A-Z_]{1,32}\z' 'upper-case word'; if ($e) { return $e }
    foreach ($f in 'approver', 'reviewer') {
        $e = Get-StringError $r[$f] "$w $f" '^[^\x00-\x1F\x7F]{1,128}\z' '1 to 128 printable characters'; if ($e) { return $e }
        if (-not $r[$f].Trim()) { return "$w $f is blank" }
    }
    $e = Get-StringError $r['commit'] "$w commit" '^[0-9a-fA-F]{40}\z' 'a full 40-hex revision'; if ($e) { return $e }
    foreach ($f in 'issued_utc', 'expires_utc') {
        if ($r[$f] -isnot [string]) { return "$w $f must be a string" }
        if ($null -eq (ConvertFrom-UtcZ $r[$f])) { return "$w $f must be a UTC time of the form 2030-01-01T00:00:00Z" }
    }
    $issued = ConvertFrom-UtcZ $r['issued_utc']; $expires = ConvertFrom-UtcZ $r['expires_utc']
    if ($expires -le $issued) { return "$w expires_utc is not after issued_utc" }
    if (($expires - $issued) -gt $script:MaxApprovalLifetime) { return "$w lifetime exceeds the 24 hour maximum" }
    $d = $r['device']
    $e = Test-ExactKeys $d @('usb_vid', 'usb_pid', 'usb_serial') "$w device"; if ($e) { return $e }
    $e = Get-StringError $d['usb_vid'] "$w usb_vid" '^[0-9A-Fa-f]{4}\z' '4 hex digits'; if ($e) { return $e }
    $e = Get-StringError $d['usb_pid'] "$w usb_pid" '^[0-9A-Fa-f]{4}\z' '4 hex digits'; if ($e) { return $e }
    $e = Get-StringError $d['usb_serial'] "$w usb_serial" '^[A-Za-z0-9:._-]{1,64}\z' '1 to 64 of A-Z a-z 0-9 : . _ -'; if ($e) { return $e }
    if ($a -ne 'identify') {
        $e = Get-StringError $r['manifest_sha256'] "$w manifest_sha256" '^[0-9a-fA-F]{64}\z' '64 hex digits'; if ($e) { return $e }
        $e = Get-StringError $r['chip_id'] "$w chip_id" '^[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5,7}\z' '6 to 8 colon-separated hex bytes from the identification evidence'; if ($e) { return $e }
        if ($r['flash_size_bytes'] -isnot [long]) { return "$w flash_size_bytes must be an integer" }
        if ($r['flash_size_bytes'] -le 0 -or -not (Get-FlashSizeArg ([uint64]$r['flash_size_bytes']))) { return "$w flash_size_bytes is not a supported size" }
    }
    if ($a -eq 'write') {
        $e = Get-StringError $r['backup_sha256'] "$w backup_sha256" '^[0-9a-fA-F]{64}\z' '64 hex digits'; if ($e) { return $e }
    }
    return $null
}

# Returns @{ Error; Record; FileSha256 }. Record is the validated record (a dictionary) for exactly this action and board.
function Test-Approval {
    param([string]$ApprovalFile, [string]$Action, [string]$Board, [string]$RepoRoot, [datetime]$Now = [datetime]::UtcNow,
          [string]$Commit, [string]$ManifestSha256)
    function Fail([string]$m) { return @{ Error = $m; Record = $null; FileSha256 = $null } }
    if (-not $ApprovalFile) { return (Fail "unsigned: no approval file supplied for action '$Action' (board $Board)") }
    if (-not (Test-Path -LiteralPath $ApprovalFile -PathType Leaf)) { return (Fail "unsigned: approval file missing: $ApprovalFile") }
    $textErr = Get-PathTextError $ApprovalFile
    if ($textErr) { return (Fail "approval file path refused: $textErr") }
    if (-not (Test-OutsideRepository $ApprovalFile $RepoRoot)) { return (Fail 'approval file must be kept outside the repository') }
    $link = Get-LinkInPath $ApprovalFile
    if ($link) { return (Fail "approval file path contains a link (reparse point), refused: $link") }
    if ($script:ApprovalActions -cnotcontains $Action -or $Board -cnotmatch '^[AB]\z') { return (Fail 'action or board is not one of the closed sets') }
    if (-not $Commit -or $Commit -notmatch '^[0-9a-fA-F]{40}\z') { return (Fail "approval for '$Action' cannot be bound: expected commit unknown or not a full 40-hex revision") }
    if ($Action -ne 'identify' -and $ManifestSha256 -notmatch '^[0-9a-fA-F]{64}\z') { return (Fail "approval for '$Action' cannot be bound: manifest hash unavailable") }

    $rd = Read-StrictJsonFile $ApprovalFile 'approval file'
    if ($rd.Error) { return (Fail $rd.Error) }
    $doc = $rd.Value
    $e = Test-ExactKeys $doc @('schema', 'approvals') 'approval file'
    if ($e) { return (Fail $e) }
    if ($doc['schema'] -isnot [long] -or $doc['schema'] -ne 1) { return (Fail 'approval file schema must be 1 (an integer)') }
    if ($doc['approvals'] -isnot $script:JsonArr) { return (Fail 'approval file approvals must be a JSON array') }
    # The whole file is validated before any record is looked at: one malformed record blocks every action.
    $n = 0; $pairs = @{}
    foreach ($rec in $doc['approvals']) {
        $n++
        $e = Test-ApprovalRecord $rec $n
        if ($e) { return (Fail $e) }
        $key = "$($rec['action'])|$($rec['board'])"
        if ($pairs.ContainsKey($key)) { $pairs[$key]++ } else { $pairs[$key] = 1 }
    }
    foreach ($k in $pairs.Keys) {
        if ($pairs[$k] -gt 1) { $parts = $k -split '\|'; return (Fail "conflicting approvals for action '$($parts[0])' on board $($parts[1]): $($pairs[$k]) entries") }
    }
    $units = @{}
    foreach ($rec in $doc['approvals']) {
        $unit = $rec['device']['usb_serial'].ToUpperInvariant()
        if ($units.ContainsKey($unit) -and $units[$unit] -cne $rec['board']) { return (Fail 'one USB device is approved as both boards') }
        $units[$unit] = $rec['board']
    }
    $r = $null
    foreach ($rec in $doc['approvals']) { if ($rec['action'] -ceq $Action -and $rec['board'] -ceq $Board) { $r = $rec } }
    if ($null -eq $r) { return (Fail "unsigned: no approval for action '$Action' on board $Board") }
    if ($r['status'] -cne 'APPROVED') { return (Fail "approval for '$Action' on board $Board is not APPROVED (status '$($r['status'])')") }
    if ($r['approver'].Trim() -ieq $r['reviewer'].Trim()) { return (Fail "approval for '$Action': reviewer must differ from approver") }
    $issued = ConvertFrom-UtcZ $r['issued_utc']; $exp = ConvertFrom-UtcZ $r['expires_utc']; $nowUtc = $Now.ToUniversalTime()
    if ($issued -gt $nowUtc) { return (Fail "approval for '$Action' has an issued_utc in the future ($($r['issued_utc']))") }
    if ($exp -le $nowUtc) { return (Fail "approval for '$Action' expired at $($exp.ToString('o'))") }
    if ($r['commit'] -ne $Commit) { return (Fail "approval for '$Action' is bound to a different commit") }
    if ($Action -ne 'identify' -and $r['manifest_sha256'] -ne $ManifestSha256) { return (Fail "approval for '$Action' is bound to a different manifest hash") }
    return @{ Error = $null; Record = $r; FileSha256 = $rd.Sha256 }
}

# ---------------------------------------------------------------------------------------------
# USB device identity of a COM port. Read-only: a PnP query, never a port open.
function ConvertFrom-UsbInstanceId([string]$InstanceId) {
    # USB\VID_xxxx&PID_xxxx\<serial>. A serial containing '&' is a location-derived id (the device reports no serial number).
    $m = [regex]::Match($InstanceId, '^USB\\VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})\\([^\\&]{1,64})\z')
    if (-not $m.Success) { return $null }
    return @{ VendorId = $m.Groups[1].Value.ToUpperInvariant(); ProductId = $m.Groups[2].Value.ToUpperInvariant(); Serial = $m.Groups[3].Value }
}

function Resolve-PortUsbIdentity([string]$Port, [object[]]$Devices, [scriptblock]$ParentLookup) {
    function Bad([string]$m) { return @{ Error = $m; VendorId = $null; ProductId = $null; Serial = $null } }
    if ($Port -cnotmatch '^COM[0-9]{1,3}\z') { return (Bad "port '$(Format-Untrusted $Port)' is not a COM port name") }
    $hits = New-Object System.Collections.Generic.List[object]
    foreach ($d in $Devices) {
        $mm = [regex]::Match([string]$d.FriendlyName, '\((COM[0-9]{1,3})\)\s*\z')
        if ($mm.Success -and $mm.Groups[1].Value -ceq $Port) { $hits.Add($d) }
    }
    if ($hits.Count -eq 0) { return (Bad "no present USB serial device found on $Port") }
    if ($hits.Count -gt 1) { return (Bad "more than one present device claims $Port") }
    $iid = [string]$hits[0].InstanceId
    if ($iid -imatch '^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}&MI_[0-9A-F]{2}\\') {
        if (-not $ParentLookup) { return (Bad 'the port is an interface of a composite USB device and its parent cannot be looked up') }
        $iid = [string](& $ParentLookup $iid)
        if (-not $iid) { return (Bad 'the parent USB device of the port interface could not be found') }
    }
    $id = ConvertFrom-UsbInstanceId $iid
    if ($null -eq $id) {
        if ($iid -imatch '^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}\\') { return (Bad 'the USB device reports no serial number (location-derived instance id)') }
        return (Bad 'the device on the port is not a USB device with a usable instance id')
    }
    return @{ Error = $null; VendorId = $id.VendorId; ProductId = $id.ProductId; Serial = $id.Serial }
}

function Get-PortUsbIdentity([string]$Port) {
    if (-not (Get-Command Get-PnpDevice -ErrorAction SilentlyContinue)) { return @{ Error = 'PnP device query is not available on this platform'; VendorId = $null; ProductId = $null; Serial = $null } }
    try { $devs = @(Get-PnpDevice -PresentOnly -Class Ports -ErrorAction Stop) }
    catch { return @{ Error = 'PnP device query failed'; VendorId = $null; ProductId = $null; Serial = $null } }
    $parent = { param($iid) try { [string](Get-PnpDeviceProperty -InstanceId $iid -KeyName 'DEVPKEY_Device_Parent' -ErrorAction Stop).Data } catch { $null } }
    return (Resolve-PortUsbIdentity -Port $Port -Devices $devs -ParentLookup $parent)
}

# $null when the unit on $Port is the one the record names (vendor id, product id and USB serial number), else the reason.
# The reason never repeats identifiers.
function Test-DeviceBinding($Record, [string]$Port) {
    $dev = $Record['device']
    $id = Get-PortUsbIdentity $Port
    if ($id.Error) { return "device check failed for ${Port}: $($id.Error)" }
    if ($id.VendorId -ne $dev['usb_vid'].ToUpperInvariant()) { return "device mismatch: the USB vendor id on $Port differs from the approval" }
    if ($id.ProductId -ne $dev['usb_pid'].ToUpperInvariant()) { return "device mismatch: the USB product id on $Port differs from the approval" }
    if (-not [string]::Equals([string]$id.Serial, [string]$dev['usb_serial'], [StringComparison]::OrdinalIgnoreCase)) { return "device mismatch: the USB serial number on $Port differs from the approval (another unit)" }
    return $null
}
