<#
.SYNOPSIS
  Makes the firmware manifest (schema 2) for one board image from a finished ESP-IDF build. Offline: files only.

.DESCRIPTION
  Copies the three images into a new folder under <Root>/build and writes manifest.json beside them, then checks the
  result with Test-ArtifactSet, the same check tools/flash-bench.ps1 uses. If anything is wrong, nothing is left behind.

  It never runs esptool, never builds, never looks for a device and never opens a port. A manifest is a list of
  files and hashes. It grants no permission to write a board: see docs/hardware/DESK_BENCH_CHECKLIST.md.

  Refused, among others:
    - a working tree with uncommitted changes;
    - an image whose own embedded version is not this commit (ESP-IDF stores 'git describe' in the application);
    - an image of another project, so the pretend car can never be listed for the car reader's board;
    - a transmit build called listen-only, or the other way round;
    - an encrypted image, an extra image, a file reached through a link, an output folder that already exists.

  What it cannot show: that the image behaves correctly, or that it is the right one for the unit on the desk.

.PARAMETER Image       reader-listen-only (board A) | reader-active (board A) | pretend-car (board B)
.PARAMETER BuildDir    ESP-IDF build folder. Offsets, files and flash settings come from its flasher_args.json.
.PARAMETER Bootloader  With -PartitionTable, -App, -FlashSizeMiB, -FlashMode and -FlashFreq: explicit files instead of -BuildDir.
                       The compiled settings cannot be compared with sdkconfig this way, so prefer -BuildDir.
.PARAMETER SdkConfig   The sdkconfig used. Default: the one in the build folder or in its parent, if there is exactly one.
.PARAMETER Sdk         Toolchain text for the manifest. Default: esp-idf and its version, read from the image.
.PARAMETER OutDir      New folder under <Root>/build. Default: build/firmware/<image>-<first 12 digits of the commit>.
.PARAMETER Root        Repository root (default: parent of this script).
.PARAMETER SelfTest    Runs the built-in tests on invented files in a temporary folder.

  Exit codes: 0 ok | 1 refused | 2 self-test failed
#>
[CmdletBinding()]
param(
    [ValidateSet('reader-listen-only', 'reader-active', 'pretend-car')][string]$Image,
    [string]$BuildDir,
    [string]$Bootloader,
    [string]$PartitionTable,
    [string]$App,
    [int]$FlashSizeMiB,
    [string]$FlashMode,
    [string]$FlashFreq,
    [string]$SdkConfig,
    [string]$Sdk,
    [string]$OutDir,
    [string]$Root = (Join-Path $PSScriptRoot '..'),
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

. (Join-Path $PSScriptRoot 'artifact-policy.ps1')

# The closed set of images. Board A is the car reader's board and board B is the pretend car's, always.
$Images = @{
    'reader-listen-only' = @{ Board = 'A'; Project = 'ovl_esp32s3_vehicle_reader'; Transmits = $false }
    'reader-active'      = @{ Board = 'A'; Project = 'ovl_esp32s3_vehicle_reader'; Transmits = $true }
    'pretend-car'        = @{ Board = 'B'; Project = 'ovl_esp32s3_pretend_car'; Transmits = $null }   # No such setting: it always sends.
}
$TransmitSettings = @('CONFIG_OVL_CAR_ACTIVE_READS', 'CONFIG_OVL_CAR_FLOW_CONTROL')
$ChipIdEsp32S3 = 9
$MaxImageBytes = 16MB

# Reads one regular file once. Refuses links anywhere on the way to it.
function Read-SourceFile([string]$path, [string]$what) {
    $e = Get-PathTextError $path
    if ($e) { throw "$what refused: $e" }
    $full = [IO.Path]::GetFullPath($path)
    if (Get-LinkInPath $full) { throw "$what is reached through a link, refused" }
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "$what is missing" }
    if ((Get-Item -LiteralPath $full -Force).Length -gt $MaxImageBytes) { throw "$what is too large" }
    return , [IO.File]::ReadAllBytes($full)
}

function Get-AsciiField([byte[]]$b, [int]$at, [int]$length) {
    $s = [Text.Encoding]::Latin1.GetString($b, $at, $length)
    $z = $s.IndexOf([char]0)
    if ($z -ge 0) { return $s.Substring(0, $z) }
    return $s
}

# ESP image header: magic 0xE9, chip number at bytes 12 and 13.
function Assert-ChipImage([byte[]]$b, [string]$what) {
    if ($b.Length -lt 24) { throw "$what is too short to be an image" }
    if ($b[0] -ne 0xE9 -or ($b[12] -bor ($b[13] -shl 8)) -ne $ChipIdEsp32S3) { throw "$what is not an image for the ESP32-S3" }
}

# The description ESP-IDF places at byte 32 of every application (esp_app_desc_t).
function Read-AppDescription([byte[]]$b) {
    if ($b.Length -lt 288) { throw 'application is too short to be an image' }
    Assert-ChipImage $b 'application'
    if ((Get-LE32 $b 32) -ne 0xABCD5432L) { throw 'application has no ESP-IDF description' }
    return @{ Version = (Get-AsciiField $b 48 32); Project = (Get-AsciiField $b 80 32); Idf = (Get-AsciiField $b 144 32) }
}

# Names, places and sizes for the manifest. Test-ArtifactSet checks the table itself, checksum included, afterwards.
function Read-PartitionRows([byte[]]$b) {
    if ($b.Length -eq 0 -or $b.Length % 32 -ne 0) { throw 'partition table length must be a multiple of 32 bytes' }
    $rows = [Collections.Generic.List[object]]::new()
    for ($p = 0; $p -lt $b.Length -and $b[$p] -eq 0xAA -and $b[$p + 1] -eq 0x50; $p += 32) {
        $rows.Add([ordered]@{ name = (Get-AsciiField $b ($p + 12) 16); offset = ('0x{0:x}' -f (Get-LE32 $b ($p + 4))); size = ('0x{0:x}' -f (Get-LE32 $b ($p + 8))) })
    }
    return , $rows
}

function Get-JsonText($obj, [string[]]$names, [string]$what) {
    foreach ($n in $names) {
        if ($obj -isnot $script:JsonObj -or -not $obj.ContainsKey($n)) { throw "flasher_args.json has no $what" }
        $obj = $obj[$n]
    }
    if ($obj -isnot [string]) { throw "flasher_args.json: $what must be text" }
    return $obj
}

# flasher_args.json -> files, offsets and flash settings.
function Read-BuildFolder([string]$dir) {
    $e = Get-PathTextError $dir
    if ($e) { throw "build folder refused: $e" }
    $dir = [IO.Path]::GetFullPath($dir)
    $file = Join-Path $dir 'flasher_args.json'
    if (Get-LinkInPath $file) { throw 'flasher_args.json is reached through a link, refused' }
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw 'flasher_args.json is missing: not a finished ESP-IDF build folder' }
    $rd = Read-StrictJsonFile $file 'flasher_args.json'
    if ($rd.Error) { throw $rd.Error }
    $f = $rd.Value
    if ((Get-JsonText $f @('extra_esptool_args', 'chip') 'chip') -cne 'esp32s3') { throw 'the build is not for esp32s3' }
    if (-not $f.ContainsKey('flash_files') -or $f['flash_files'] -isnot $script:JsonObj -or $f['flash_files'].Count -ne 3) {
        throw 'the build must have exactly three images (bootloader, partition table, application)'
    }
    $parts = @{}
    foreach ($role in 'bootloader', 'partition-table', 'app') {
        $name = Get-JsonText $f @($role, 'file') "$role file"
        $offset = Get-JsonText $f @($role, 'offset') "$role offset"
        if ((Get-JsonText $f @($role, 'encrypted') "$role encrypted") -cne 'false') { throw "$role is encrypted: refused" }
        if (-not $f['flash_files'].ContainsKey($offset) -or $f['flash_files'][$offset] -cne $name) { throw "flasher_args.json: image list and roles disagree about $role" }
        if ((Get-PathTextError $name) -or [IO.Path]::IsPathRooted($name) -or -not (Test-PathContained (Join-Path $dir $name) $dir)) { throw "$role lies outside the build folder" }
        $parts[$role] = @{ Path = (Join-Path $dir $name); Offset = $offset }
    }
    $size = Get-JsonText $f @('flash_settings', 'flash_size') 'flash_size'
    if ($size -cnotmatch '^([0-9]{1,2})MB\z') { throw "flash_size '$(Format-Untrusted $size)' is not a fixed size" }
    return @{ Parts = $parts; FlashSizeMiB = [int]$Matches[1]
              FlashMode = (Get-JsonText $f @('flash_settings', 'flash_mode') 'flash_mode'); FlashFreq = (Get-JsonText $f @('flash_settings', 'flash_freq') 'flash_freq') }
}

# Compares the transmit settings with what the image is called, in sdkconfig and in the header that was compiled.
function Assert-TransmitSettings([hashtable]$spec, [string]$image, [byte[]]$sdkconfig, [string]$header) {
    if ($null -eq $spec.Transmits) { return }
    $config = [Text.Encoding]::UTF8.GetString($sdkconfig)
    foreach ($k in $TransmitSettings) {
        if (($config -cmatch "(?m)^$k=y\s*$") -ne $spec.Transmits) { throw "sdkconfig does not fit '$image': $k is $(if ($spec.Transmits) { 'off' } else { 'on' })" }
    }
    if (-not $header) { return }
    $compiled = [Text.Encoding]::UTF8.GetString((Read-SourceFile $header 'config/sdkconfig.h'))
    foreach ($k in $TransmitSettings) {
        if (($compiled -cmatch "(?m)^#define\s+$k\s+1\s*$") -ne $spec.Transmits) { throw "the compiled settings do not fit '$image' and sdkconfig ($k): build again" }
    }
}

# Returns @{ Error; Path; ManifestSha256; Board; Artifacts }. On any error the output folder is not left behind.
function New-FirmwareManifest {
    param([string]$Image, [string]$BuildDir, [string]$Bootloader, [string]$PartitionTable, [string]$App, [int]$FlashSizeMiB,
          [string]$FlashMode, [string]$FlashFreq, [string]$SdkConfig, [string]$Sdk, [string]$OutDir, [string]$RepoRoot,
          [string]$Commit, [string]$Version)
    $created = $null
    try {
        if (-not $Image -or -not $Images.ContainsKey($Image)) { throw 'unknown image' }
        $spec = $Images[$Image]
        if ($Commit -cnotmatch '^[0-9a-f]{40}\z') { throw 'the commit must be a full 40-hex revision' }

        # Inputs: a build folder, or every file and setting by name.
        $given = [ordered]@{ Bootloader = $Bootloader; PartitionTable = $PartitionTable; App = $App; FlashSizeMiB = $FlashSizeMiB; FlashMode = $FlashMode; FlashFreq = $FlashFreq }
        $header = $null
        if ($BuildDir) {
            if (@($given.Values | Where-Object { $_ }).Count -gt 0) { throw 'give a build folder or explicit files, not both' }
            $build = Read-BuildFolder $BuildDir
            $header = Join-Path $BuildDir 'config/sdkconfig.h'
            if (-not $SdkConfig) {
                $found = @(@((Join-Path $BuildDir 'sdkconfig'), (Join-Path $BuildDir '../sdkconfig')) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })
                if ($found.Count -ne 1) { throw "found $($found.Count) sdkconfig files beside the build: name the one used with -SdkConfig" }
                $SdkConfig = $found[0]
            }
        } else {
            foreach ($k in $given.Keys) { if (-not $given[$k]) { throw "without a build folder, -$k is required" } }
            if (-not $SdkConfig) { throw 'without a build folder, -SdkConfig is required' }
            $build = @{ FlashSizeMiB = $FlashSizeMiB; FlashMode = $FlashMode; FlashFreq = $FlashFreq; Parts = @{
                'bootloader' = @{ Path = $Bootloader; Offset = '0x0' }
                'partition-table' = @{ Path = $PartitionTable; Offset = '0x8000' }
                'app' = @{ Path = $App; Offset = $null } } }   # Taken from the partition table below.
        }

        $data = @{}
        foreach ($role in 'bootloader', 'partition-table', 'app') { $data[$role] = Read-SourceFile $build.Parts[$role].Path $role }
        $configBytes = Read-SourceFile $SdkConfig 'sdkconfig'
        Assert-ChipImage $data['bootloader'] 'bootloader'
        $about = Read-AppDescription $data['app']
        if ($about.Project -cne $spec.Project) { throw "'$Image' must be $($spec.Project), but the application says it is '$(Format-Untrusted $about.Project)'" }
        # The field holds 31 characters at most.
        $expected = if ($Version.Length -gt 31) { $Version.Substring(0, 31) } else { $Version }
        if (-not $expected -or $about.Version -cne $expected) { throw "the application was built from another commit: it says '$(Format-Untrusted $about.Version)', this commit is '$(Format-Untrusted $expected)'" }
        Assert-TransmitSettings $spec $Image $configBytes $header

        $rows = Read-PartitionRows $data['partition-table']
        $appRow = @($rows | Where-Object { $script:AppPartitionNames -ccontains $_.name })
        if ($appRow.Count -ne 1) { throw 'the partition table must have exactly one partition named app or factory' }
        if (-not $build.Parts['app'].Offset) { $build.Parts['app'].Offset = $appRow[0].offset }

        # Output: a new folder under build/, where the flash tool looks.
        $buildRoot = Join-Path ([IO.Path]::GetFullPath($RepoRoot)) 'build'
        if (-not $OutDir) { $OutDir = Join-Path $buildRoot "firmware/$Image-$($Commit.Substring(0, 12))" }
        $e = Get-PathTextError $OutDir
        if ($e) { throw "output folder refused: $e" }
        $OutDir = [IO.Path]::GetFullPath($OutDir)
        if (-not (Test-PathContained $OutDir $buildRoot)) { throw 'the output folder must be under build/ of the repository' }
        if (Get-LinkInPath $OutDir) { throw 'the output folder is reached through a link, refused' }
        if (Test-Path -LiteralPath $OutDir) { throw 'the output folder already exists; nothing was overwritten' }
        New-Item -ItemType Directory -Path $OutDir | Out-Null
        $created = $OutDir

        $names = @{ 'bootloader' = 'bootloader.bin'; 'partition-table' = 'partition-table.bin'; 'app' = "$($spec.Project).bin" }
        $artifacts = foreach ($role in 'bootloader', 'partition-table', 'app') {
            [IO.File]::WriteAllBytes((Join-Path $OutDir $names[$role]), $data[$role])
            [ordered]@{ target = $spec.Board; role = $role; offset = $build.Parts[$role].Offset; path = $names[$role]; size = $data[$role].Length; sha256 = (Get-Sha256OfBytes $data[$role]) }
        }
        $manifest = [ordered]@{
            schema = 2; commit = $Commit; idf_version = $about.Idf; sdk = $(if ($Sdk) { $Sdk } else { "esp-idf $($about.Idf)" })
            sdkconfig_sha256 = (Get-Sha256OfBytes $configBytes)
            boards = [ordered]@{ $spec.Board = [ordered]@{ chip = (Get-Chip $spec.Board); flash_size_bytes = [long]$build.FlashSizeMiB * 1MB
                flash_mode = $build.FlashMode; flash_freq = $build.FlashFreq; partitions = @($rows) } }
            artifacts = @($artifacts) }
        $path = Join-Path $OutDir 'manifest.json'
        [IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json -Depth 6) + "`n", [Text.UTF8Encoding]::new($false))

        $set = Test-ArtifactSet -ManifestPath $path -Board $spec.Board -ExpectedCommit $Commit -Root $buildRoot
        if ($set.Error) { throw "the finished manifest does not pass the flash tool's check: $($set.Error)" }
        return @{ Error = $null; Path = $path; ManifestSha256 = $set.ManifestSha256; Board = $spec.Board; Artifacts = @($artifacts) }
    } catch {
        # Only ever the new folder this call made.
        if ($created) { Remove-Item -LiteralPath $created -Recurse -Force -ErrorAction SilentlyContinue }
        return @{ Error = $_.Exception.Message; Path = $null; ManifestSha256 = $null; Board = $null; Artifacts = @() }
    }
}

# The commit and the version text ESP-IDF would store for it. Only from a clean working tree.
function Get-CleanRevision([string]$RepoRoot) {
    $r = @{ Error = $null; Commit = $null; Version = $null }
    $commit = [string](& git -C $RepoRoot rev-parse HEAD 2>$null)
    if ($LASTEXITCODE -ne 0 -or $commit -cnotmatch '^[0-9a-f]{40}\z') { $r.Error = 'the commit cannot be read from Git'; return $r }
    $changes = @(& git -C $RepoRoot status --porcelain 2>$null)
    if ($LASTEXITCODE -ne 0) { $r.Error = 'the working tree state cannot be read from Git'; return $r }
    if ($changes.Count -gt 0) { $r.Error = "the working tree has $($changes.Count) uncommitted change(s): commit first, then build again"; return $r }
    $version = [string](& git -C $RepoRoot describe --always --tags --dirty 2>$null)
    if ($LASTEXITCODE -ne 0 -or -not $version) { $r.Error = 'the version cannot be read from Git'; return $r }
    $r.Commit = $commit; $r.Version = $version
    return $r
}

if ($SelfTest) {
    $work = Join-Path ([IO.Path]::GetTempPath()) ('ovl-manifest-' + [Guid]::NewGuid().ToString('N').Substring(0, 10))
    $repo = Join-Path $work 'repo'
    New-Item -ItemType Directory -Path (Join-Path $repo 'build') | Out-Null
    $fail = [Collections.Generic.List[string]]::new()
    $skipped = [Collections.Generic.List[string]]::new()
    $links = [Collections.Generic.List[string]]::new()
    $commit = 'ab12' * 10
    $version = 'v0.0-7-gab12ab1'
    $script:case = 0
    $script:checks = 0
    function Check([string]$name, [bool]$ok) { $script:checks++; if (-not $ok) { $fail.Add($name) } }

    # ---- invented ESP-IDF files ----
    function Set-Text([byte[]]$b, [int]$at, [string]$text) { [Text.Encoding]::ASCII.GetBytes($text).CopyTo($b, $at) }
    function New-Img([int]$length, [int]$chip = 9) {
        $b = [byte[]]::new($length)
        for ($i = 0; $i -lt $length; $i++) { $b[$i] = $i % 251 }
        $b[0] = 0xE9; $b[12] = $chip; $b[13] = 0
        return , $b
    }
    function New-App([string]$project, [string]$appVersion = $version, [int]$chip = 9) {
        $b = New-Img 8192 $chip
        [Array]::Clear($b, 32, 256)
        [byte[]](0x32, 0x54, 0xCD, 0xAB) | ForEach-Object { $i = 32 } { $b[$i++] = $_ }
        Set-Text $b 48 $appVersion; Set-Text $b 80 $project; Set-Text $b 144 'v5.2.7'
        return , $b
    }
    function New-Table([string]$appName = 'factory', [uint32]$appOffset = 0x10000, [switch]$NoMd5) {
        $b = [byte[]]::new(3072); [Array]::Fill($b, [byte]0xFF)
        $rows = @(1, 2, 0x9000, 0x6000, 'nvs'), @(1, 1, 0xF000, 0x1000, 'phy_init'), @(0, 0, $appOffset, 0x100000, $appName)
        $p = 0
        foreach ($r in $rows) {
            [Array]::Clear($b, $p, 32)
            $b[$p] = 0xAA; $b[$p + 1] = 0x50; $b[$p + 2] = $r[0]; $b[$p + 3] = $r[1]
            [BitConverter]::GetBytes([uint32]$r[2]).CopyTo($b, $p + 4); [BitConverter]::GetBytes([uint32]$r[3]).CopyTo($b, $p + 8)
            Set-Text $b ($p + 12) $r[4]
            $p += 32
        }
        if (-not $NoMd5) {
            $md5 = [Security.Cryptography.MD5]::HashData([byte[]]$b[0..($p - 1)])
            $b[$p] = 0xEB; $b[$p + 1] = 0xEB; $md5.CopyTo($b, $p + 16)
        }
        return , $b
    }

    # One invented build folder. $edit changes files or the flasher description before the generator sees them.
    function New-Build([string]$image, [scriptblock]$edit) {
        $script:case++
        $d = Join-Path $work "b$($script:case)"
        foreach ($s in 'bootloader', 'partition_table', 'config') { New-Item -ItemType Directory -Path (Join-Path $d $s) | Out-Null }
        $project = if ($image -eq 'pretend-car') { 'ovl_esp32s3_pretend_car' } else { 'ovl_esp32s3_vehicle_reader' }
        [IO.File]::WriteAllBytes("$d/bootloader/bootloader.bin", (New-Img 4096))
        [IO.File]::WriteAllBytes("$d/partition_table/partition-table.bin", (New-Table))
        [IO.File]::WriteAllBytes("$d/$project.bin", (New-App $project))
        $active = $image -eq 'reader-active'
        $lines = @('CONFIG_IDF_TARGET="esp32s3"'); $heads = @('#define CONFIG_IDF_TARGET "esp32s3"')
        foreach ($k in 'CONFIG_OVL_CAR_ACTIVE_READS', 'CONFIG_OVL_CAR_FLOW_CONTROL') {
            if ($active) { $lines += "$k=y"; $heads += "#define $k 1" } elseif ($image -ne 'pretend-car') { $lines += "# $k is not set" }
        }
        Set-Content -LiteralPath "$d/sdkconfig" -Value $lines
        Set-Content -LiteralPath "$d/config/sdkconfig.h" -Value $heads
        $f = [ordered]@{
            write_flash_args = @('--flash_mode', 'dio', '--flash_size', '16MB', '--flash_freq', '80m')
            flash_settings = [ordered]@{ flash_mode = 'dio'; flash_size = '16MB'; flash_freq = '80m' }
            flash_files = [ordered]@{ '0x0' = 'bootloader/bootloader.bin'; '0x10000' = "$project.bin"; '0x8000' = 'partition_table/partition-table.bin' }
            bootloader = [ordered]@{ offset = '0x0'; file = 'bootloader/bootloader.bin'; encrypted = 'false' }
            app = [ordered]@{ offset = '0x10000'; file = "$project.bin"; encrypted = 'false' }
            'partition-table' = [ordered]@{ offset = '0x8000'; file = 'partition_table/partition-table.bin'; encrypted = 'false' }
            extra_esptool_args = [ordered]@{ after = 'hard_reset'; before = 'default_reset'; stub = $true; chip = 'esp32s3' }
        }
        if ($edit) { & $edit $d $f }
        if ($f.Count -gt 0) { Set-Content -LiteralPath "$d/flasher_args.json" -Value ($f | ConvertTo-Json -Depth 5) }
        return $d
    }
    function Make([string]$image, [string]$dir, [hashtable]$more = @{}) {
        $p = @{ Image = $image; BuildDir = $dir; Commit = $commit; Version = $version; RepoRoot = $repo; OutDir = (Join-Path $repo "build/m$($script:case)-$([Guid]::NewGuid().ToString('N').Substring(0, 6))") }
        foreach ($k in $more.Keys) { $p[$k] = $more[$k] }
        return New-FirmwareManifest @p
    }
    function Refuses([string]$why, [string]$image, [scriptblock]$edit, [string]$pattern, [hashtable]$more = @{}) {
        $before = @(Get-ChildItem -LiteralPath (Join-Path $repo 'build') -Recurse -Force).Count
        $r = Make $image (New-Build $image $edit) $more
        Check "refuses: $why (error was '$($r.Error)')" ($null -ne $r.Error -and $r.Error -match $pattern)
        Check "leaves nothing behind: $why" (@(Get-ChildItem -LiteralPath (Join-Path $repo 'build') -Recurse -Force).Count -eq $before)
    }
    function Validate($r, [string]$board, [string]$expected = $commit) {
        return Test-ArtifactSet -ManifestPath $r.Path -Board $board -ExpectedCommit $expected -Root (Join-Path $repo 'build')
    }
    function New-Junction([string]$link, [string]$target) {
        try { New-Item -ItemType Junction -Path $link -Target $target -ErrorAction Stop | Out-Null; $links.Add($link); return $true } catch { $skipped.Add('junctions'); return $false }
    }

    try {
        # ---- accepted: each image gives a manifest the flash tool's own check accepts ----
        foreach ($c in @('reader-listen-only', 'A', 'B'), @('reader-active', 'A', 'B'), @('pretend-car', 'B', 'A')) {
            $r = Make $c[0] (New-Build $c[0])
            Check "$($c[0]) is accepted (error was '$($r.Error)')" ($null -eq $r.Error -and $null -ne $r.Path)
            if (-not $r.Path) { continue }
            $v = Validate $r $c[1]
            Check "$($c[0]) passes Test-ArtifactSet for board $($c[1]) (error was '$($v.Error)')" ($null -eq $v.Error)
            Check "$($c[0]) reports the hash an approval must name" ($r.ManifestSha256 -ceq (Get-Sha256Lower $r.Path) -and $v.ManifestSha256 -ceq $r.ManifestSha256)
            Check "$($c[0]) is not valid for board $($c[2])" ((Validate $r $c[2]).Error -match 'not declared')
            Check "$($c[0]) with another expected commit is stale" ((Validate $r $c[1] ('9' * 40)).Error -match 'stale commit')
            $m = (Read-StrictJsonFile $r.Path 'manifest').Value
            Check "$($c[0]) values come from the build" ($m['commit'] -ceq $commit -and $m['idf_version'] -ceq 'v5.2.7' -and $m['sdk'] -ceq 'esp-idf v5.2.7' -and
                $m['boards'].Count -eq 1 -and $m['boards'][$c[1]]['flash_size_bytes'] -eq 16777216 -and $m['boards'][$c[1]]['partitions'].Count -eq 3 -and $m['artifacts'].Count -eq 3)
            $text = [IO.File]::ReadAllText($r.Path)
            Check "$($c[0]) holds no folder names of this computer" ($text -notmatch [regex]::Escape($work.Substring(3, 5)) -and $text -notmatch '[A-Za-z]:[\\/]' -and $text -notmatch [regex]::Escape([Environment]::UserName))

            # A good manifest stops being valid when anything it names changes afterwards.
            $dir = Split-Path -Parent $r.Path
            $appFile = Join-Path $dir (@($m['artifacts'] | Where-Object { $_['role'] -ceq 'app' })[0]['path'])
            $bytes = [IO.File]::ReadAllBytes($appFile); $bytes[600] = $bytes[600] -bxor 1; [IO.File]::WriteAllBytes($appFile, $bytes)
            Check "$($c[0]): one changed bit is caught" ((Validate $r $c[1]).Error -match 'hash mismatch')
            Remove-Item -LiteralPath $appFile
            Check "$($c[0]): a missing file is caught" ((Validate $r $c[1]).Error -match 'artifact missing')
            try {
                New-Item -ItemType SymbolicLink -Path $appFile -Target (Join-Path $dir 'bootloader.bin') -ErrorAction Stop | Out-Null
                Check "$($c[0]): a file replaced by a link is caught" ((Validate $r $c[1]).Error -match 'link')
            } catch { $skipped.Add('file links') }
        }

        # ---- explicit files instead of a build folder ----
        $d = New-Build 'reader-listen-only'
        $files = @{ BuildDir = ''; Bootloader = "$d/bootloader/bootloader.bin"; PartitionTable = "$d/partition_table/partition-table.bin"
                    App = "$d/ovl_esp32s3_vehicle_reader.bin"; SdkConfig = "$d/sdkconfig"; FlashSizeMiB = 16; FlashMode = 'dio'; FlashFreq = '80m' }
        $r = Make 'reader-listen-only' '' $files
        Check "explicit files are accepted (error was '$($r.Error)')" ($null -eq $r.Error -and $null -eq (Validate $r 'A').Error)
        $r = Make 'reader-listen-only' $d $files.Clone()
        foreach ($drop in 'Bootloader', 'App', 'SdkConfig', 'FlashSizeMiB', 'FlashMode') {
            $less = $files.Clone(); $less.Remove($drop)
            $r = Make 'reader-listen-only' '' $less
            Check "explicit files without $drop are refused (error was '$($r.Error)')" ($null -ne $r.Error -and $r.Error -match $drop)
        }
        $r = Make 'reader-listen-only' $d @{ App = "$d/ovl_esp32s3_vehicle_reader.bin" }
        Check 'a build folder together with explicit files is refused' ($r.Error -match 'not both')

        # ---- wrong commit ----
        Refuses 'image built from another commit' 'reader-active' { param($d, $f) [IO.File]::WriteAllBytes("$d/ovl_esp32s3_vehicle_reader.bin", (New-App 'ovl_esp32s3_vehicle_reader' 'v0.0-7-g9999999')) } 'another commit'
        Refuses 'image built from a changed working tree' 'reader-active' { param($d, $f) [IO.File]::WriteAllBytes("$d/ovl_esp32s3_vehicle_reader.bin", (New-App 'ovl_esp32s3_vehicle_reader' "$version-dirty")) } 'another commit'
        Refuses 'image built outside Git (ESP-IDF then writes 1)' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/ovl_esp32s3_pretend_car.bin", (New-App 'ovl_esp32s3_pretend_car' '1')) } 'another commit'
        Refuses 'short commit' 'reader-active' $null 'full 40-hex' @{ Commit = 'ab12ab1' }

        # ---- wrong image ----
        Refuses 'pretend car offered as the reader' 'reader-listen-only' { param($d, $f) [IO.File]::WriteAllBytes("$d/ovl_esp32s3_vehicle_reader.bin", (New-App 'ovl_esp32s3_pretend_car')) } 'ovl_esp32s3_pretend_car'
        Refuses 'reader offered as the pretend car' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/ovl_esp32s3_pretend_car.bin", (New-App 'ovl_esp32s3_vehicle_reader')) } 'ovl_esp32s3_vehicle_reader'
        Refuses 'application for another chip' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/ovl_esp32s3_pretend_car.bin", (New-App 'ovl_esp32s3_pretend_car' $version 0)) } 'ESP32-S3'
        Refuses 'bootloader for another chip' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/bootloader/bootloader.bin", (New-Img 4096 0)) } 'ESP32-S3'
        Refuses 'application that is not an image' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/ovl_esp32s3_pretend_car.bin", [byte[]]::new(8192)) } 'ESP32-S3'
        Refuses 'application cut short' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/ovl_esp32s3_pretend_car.bin", [byte[]](New-App 'x')[0..99]) } 'too short'
        Refuses 'application without its description' 'pretend-car' { param($d, $f) $b = New-App 'ovl_esp32s3_pretend_car'; $b[32] = 0; [IO.File]::WriteAllBytes("$d/ovl_esp32s3_pretend_car.bin", $b) } 'description'

        # ---- listen-only and transmit builds can never be swapped ----
        Refuses 'transmit settings called listen-only' 'reader-listen-only' { param($d, $f) Set-Content "$d/sdkconfig" @('CONFIG_OVL_CAR_ACTIVE_READS=y', 'CONFIG_OVL_CAR_FLOW_CONTROL=y') } 'CONFIG_OVL_CAR_ACTIVE_READS'
        Refuses 'listen-only settings called active' 'reader-active' { param($d, $f) Set-Content "$d/sdkconfig" '# CONFIG_OVL_CAR_ACTIVE_READS is not set' } 'CONFIG_OVL_CAR_ACTIVE_READS'
        Refuses 'active without flow control' 'reader-active' { param($d, $f) Set-Content "$d/sdkconfig" 'CONFIG_OVL_CAR_ACTIVE_READS=y' } 'CONFIG_OVL_CAR_FLOW_CONTROL'
        Refuses 'sdkconfig edited after a transmit build' 'reader-listen-only' { param($d, $f) Set-Content "$d/config/sdkconfig.h" @('#define CONFIG_OVL_CAR_ACTIVE_READS 1', '#define CONFIG_OVL_CAR_FLOW_CONTROL 1') } 'compiled'
        Refuses 'compiled settings missing' 'reader-listen-only' { param($d, $f) Remove-Item "$d/config/sdkconfig.h" } 'sdkconfig\.h'

        # ---- files and links ----
        Refuses 'missing bootloader' 'reader-active' { param($d, $f) Remove-Item "$d/bootloader/bootloader.bin" } 'missing'
        Refuses 'missing partition table' 'reader-active' { param($d, $f) Remove-Item "$d/partition_table/partition-table.bin" } 'missing'
        Refuses 'missing application' 'reader-active' { param($d, $f) Remove-Item "$d/ovl_esp32s3_vehicle_reader.bin" } 'missing'
        Refuses 'missing flasher description' 'reader-active' { param($d, $f) $f.Clear() } 'flasher_args.json'
        Refuses 'missing sdkconfig' 'reader-active' { param($d, $f) Remove-Item "$d/sdkconfig" } 'sdkconfig'
        Refuses 'build folder reached through a junction' 'reader-active' { param($d, $f)
            $real = "$d-real"; New-Item -ItemType Directory $real | Out-Null; Move-Item "$d/bootloader" "$real/bootloader"
            if (-not (New-Junction "$d/bootloader" "$real/bootloader")) { Remove-Item "$real/bootloader/bootloader.bin" } } 'link|missing'
        $d = New-Build 'reader-active'
        try {
            Move-Item "$d/ovl_esp32s3_vehicle_reader.bin" "$d/real.bin"
            New-Item -ItemType SymbolicLink -Path "$d/ovl_esp32s3_vehicle_reader.bin" -Target "$d/real.bin" -ErrorAction Stop | Out-Null
            Check 'an application that is a link is refused' ((Make 'reader-active' $d).Error -match 'link')
        } catch { $skipped.Add('file links') }

        # ---- flasher description ----
        Refuses 'an extra image' 'reader-active' { param($d, $f) $f.flash_files['0x200000'] = 'extra.bin' } 'three images'
        Refuses 'image list and roles disagree' 'reader-active' { param($d, $f) $f.flash_files['0x10000'] = 'other.bin' } 'disagree'
        Refuses 'an encrypted image' 'reader-active' { param($d, $f) $f.app.encrypted = 'true' } 'encrypted'
        Refuses 'another chip' 'reader-active' { param($d, $f) $f.extra_esptool_args.chip = 'esp32' } 'esp32s3'
        Refuses 'an image outside the build folder' 'reader-active' { param($d, $f) $f.app.file = '../x.bin'; $f.flash_files['0x10000'] = '../x.bin' } 'outside'
        Refuses 'unknown flash size' 'reader-active' { param($d, $f) $f.flash_settings.flash_size = 'detect' } 'flash_size'
        Refuses 'unknown flash mode' 'reader-active' { param($d, $f) $f.flash_settings.flash_mode = 'xxx' } 'flash_mode'
        Refuses 'application at another place than its partition' 'reader-active' { param($d, $f) $f.app.offset = '0x20000'; $f.flash_files.Remove('0x10000'); $f.flash_files['0x20000'] = $f.app.file } 'app offset'

        # ---- partition table ----
        Refuses 'partition table without a checksum' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/partition_table/partition-table.bin", (New-Table -NoMd5)) } 'MD5'
        Refuses 'partition table changed by one bit' 'pretend-car' { param($d, $f) $t = New-Table; $t[72] = $t[72] -bxor 1; [IO.File]::WriteAllBytes("$d/partition_table/partition-table.bin", $t) } 'MD5|partition'
        Refuses 'empty partition table' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/partition_table/partition-table.bin", [byte[]]::new(0)) } 'partition table|size'
        Refuses 'application partition with another name' 'pretend-car' { param($d, $f) [IO.File]::WriteAllBytes("$d/partition_table/partition-table.bin", (New-Table 'ota_0')) } 'app or factory'

        # ---- output folder ----
        Refuses 'output outside build' 'pretend-car' $null 'under' @{ OutDir = (Join-Path $repo 'elsewhere') }
        Check 'nothing was written outside build' (-not (Test-Path (Join-Path $repo 'elsewhere')))
        $same = Join-Path $repo 'build/same'
        $r1 = Make 'pretend-car' (New-Build 'pretend-car') @{ OutDir = $same }
        $r2 = Make 'pretend-car' (New-Build 'pretend-car') @{ OutDir = $same }
        Check "an existing folder is never overwritten (error was '$($r2.Error)')" ($null -eq $r1.Error -and $r2.Error -match 'already exists' -and $null -eq (Validate $r1 'B').Error)
        $outside = Join-Path $work 'outside'; New-Item -ItemType Directory $outside | Out-Null
        if (New-Junction (Join-Path $repo 'build/jump') $outside) {
            $r = Make 'pretend-car' (New-Build 'pretend-car') @{ OutDir = (Join-Path $repo 'build/jump/x') }
            Check "output through a junction is refused (error was '$($r.Error)')" ($r.Error -match 'link' -and @(Get-ChildItem $outside).Count -eq 0)
        }

        # ---- the commit comes from Git and only from a clean tree ----
        $g = Join-Path $work 'git'; New-Item -ItemType Directory $g | Out-Null
        Check 'a folder that is no repository is refused' ($null -ne (Get-CleanRevision $g).Error)
        $id = '-c', 'user.name=synthetic', '-c', 'user.email=synthetic@example.invalid', '-c', 'commit.gpgsign=false'
        & git -C $g init -q 2>$null | Out-Null
        Set-Content "$g/a.txt" 'one'
        & git -C $g add a.txt 2>$null | Out-Null
        & git -C $g @id commit -q -m one 2>$null | Out-Null
        $rev = Get-CleanRevision $g
        Check "a clean tree gives its full commit and version (error was '$($rev.Error)')" ($null -eq $rev.Error -and $rev.Commit -cmatch '^[0-9a-f]{40}\z' -and $rev.Commit.StartsWith([string]$rev.Version))
        Set-Content "$g/b.txt" 'untracked'
        Check 'an untracked file is refused' ((Get-CleanRevision $g).Error -match 'uncommitted')
        Remove-Item "$g/b.txt"; Set-Content "$g/a.txt" 'two'
        Check 'a changed file is refused' ((Get-CleanRevision $g).Error -match 'uncommitted')

        # ---- this script starts nothing but Git and names no serial-port type ----
        $ast = [Management.Automation.Language.Parser]::ParseFile($PSCommandPath, [ref]$null, [ref]$null)
        $names = @($ast.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() } | Where-Object { $_ } | Select-Object -Unique)
        $programs = @($names | Where-Object { $c = Get-Command $_ -ErrorAction SilentlyContinue | Select-Object -First 1; $null -eq $c -or $c.CommandType -eq 'Application' })
        Check "only Git is started (found: $($programs -join ', '))" (($programs -join ',') -ceq 'git')
        Check 'no process or device command' (@($names | Where-Object { $_ -match '^(Start-Process|Invoke-Expression|Get-PnpDevice|Get-PortUsbIdentity)$' }).Count -eq 0)
        $types = @($ast.FindAll({ param($n) $n -is [Management.Automation.Language.TypeExpressionAst] }, $true) | ForEach-Object { $_.TypeName.FullName })
        Check 'no serial-port or process type' (@($types | Where-Object { $_ -match 'Ports|Process$|ProcessStartInfo' }).Count -eq 0)

        if ($fail.Count -gt 0) {
            Write-Host "new-firmware-manifest self-test FAILED ($($fail.Count) of $($script:checks)):"
            $fail | ForEach-Object { Write-Host "  $_" }
            exit 2
        }
        $note = if ($skipped.Count -gt 0) { " Skipped on this computer: $(($skipped | Select-Object -Unique) -join ', ')." } else { '' }
        Write-Host "new-firmware-manifest self-test PASSED ($($script:checks) checks; invented files only, no esptool, no port, no board).$note"
        exit 0
    }
    finally {
        foreach ($l in $links) { try { [IO.Directory]::Delete($l) } catch { } }
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---- real use ----
if (-not $Image) { Write-Host 'Specify -Image reader-listen-only|reader-active|pretend-car (or -SelfTest).'; exit 1 }
$Root = (Resolve-Path -LiteralPath $Root).Path
$revision = Get-CleanRevision $Root
if ($revision.Error) { Write-Host "REFUSED: $($revision.Error)"; exit 1 }
$request = @{ Image = $Image; BuildDir = $BuildDir; Bootloader = $Bootloader; PartitionTable = $PartitionTable; App = $App; FlashSizeMiB = $FlashSizeMiB
              FlashMode = $FlashMode; FlashFreq = $FlashFreq; SdkConfig = $SdkConfig; Sdk = $Sdk; OutDir = $OutDir; RepoRoot = $Root
              Commit = $revision.Commit; Version = $revision.Version }
$made = New-FirmwareManifest @request
if ($made.Error) { Write-Host "REFUSED: $($made.Error)"; exit 1 }
Write-Host "manifest: $([IO.Path]::GetRelativePath($Root, $made.Path)) (board $($made.Board), $Image)"
Write-Host "commit:   $($revision.Commit)"
Write-Host "sha256:   $($made.ManifestSha256)   <- the value an approval must name"
foreach ($a in $made.Artifacts) { Write-Host ('  {0,-15} {1,-8} {2,8} bytes  {3}' -f $a.role, $a.offset, $a.size, $a.sha256) }
if (-not $BuildDir) { Write-Host 'NOTE: explicit files: the compiled transmit settings were not compared with sdkconfig.' }
Write-Host 'Nothing was written to a board. This file is not a permission.'
exit 0
