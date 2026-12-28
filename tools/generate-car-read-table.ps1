<#
.SYNOPSIS
  Generates the C# and C++ mirrors of vehicle-profiles/car-read-table.v3.txt (CAR-03).
.DESCRIPTION
  The text table is the source of truth. This script rewrites:
    src/OpenVehicleLab.Core/Diagnostics/CarReadTable.cs
    firmware/protocol/include/ovl/car_read_table.hpp
  It refuses any request outside the allowed services, and it computes the FNV-1a checksum itself.
  Use -Check to fail (exit 1) if the mirrors are stale instead of rewriting them.
#>
[CmdletBinding()]
param(
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$sourcePath = Join-Path $root 'vehicle-profiles/car-read-table.v3.txt'
$csPath = Join-Path $root 'src/OpenVehicleLab.Core/Diagnostics/CarReadTable.cs'
$cppPath = Join-Path $root 'firmware/protocol/include/ovl/car_read_table.hpp'
$allowedServices = @('01', '02', '03', '06', '07', '09', '0A')

$entries = @()
foreach ($line in Get-Content -LiteralPath $sourcePath) {
    $trimmed = $line.Trim()
    if ($trimmed.Length -eq 0 -or $trimmed.StartsWith('#')) { continue }
    $parts = $trimmed.Split('|') | ForEach-Object { $_.Trim() }
    if ($parts.Count -ne 3) { throw "Malformed row (expected 3 fields): $trimmed" }
    $entry = [pscustomobject]@{ Id = $parts[0]; Request = $parts[1]; Label = $parts[2] }
    if ($entry.Request -notmatch '^[0-9A-F]+$' -or ($entry.Request.Length % 2) -ne 0) {
        throw "Request is not even-length hex: $($entry.Id)"
    }
    $service = $entry.Request.Substring(0, 2)
    if ($allowedServices -notcontains $service) {
        throw "Service $service is not allowed: $($entry.Id)"
    }
    if ($service -eq '09' -and @('0900', '0904', '0906', '0908', '090A', '090B') -notcontains $entry.Request) {
        throw "This part of service 09 is not allowed (0902 is the VIN): $($entry.Id)"
    }
    $entries += $entry
}
if ($entries.Count -eq 0) { throw 'No entries found.' }

# FNV-1a 32 over "id request\n" per entry, using 64-bit arithmetic so nothing overflows before masking.
[long]$hash = 2166136261
$canonical = ($entries | ForEach-Object { "$($_.Id) $($_.Request)`n" }) -join ''
foreach ($byte in [System.Text.Encoding]::ASCII.GetBytes($canonical)) {
    $hash = (($hash -bxor [long]$byte) * 16777619L) % 4294967296L
}
$checksum = '0x{0:X8}' -f $hash

$csRows = ($entries | ForEach-Object {
    "        new(`"$($_.Id)`", `"$($_.Request)`", `"$($_.Label)`"),"
}) -join "`n"
$cppRows = ($entries | ForEach-Object {
    "    {`"$($_.Id)`", `"$($_.Request)`", `"$($_.Label)`"},"
}) -join "`n"

$csText = @"
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>One approved read: a fixed request, identified by a stable id.</summary>
public sealed record CarReadEntry(string Id, string RequestHex, string Label);

/// <summary>
/// GENERATED from vehicle-profiles/car-read-table.v3.txt by tools/generate-car-read-table.ps1. Do not edit by hand.
/// The C++ mirror in firmware/protocol/include/ovl/car_read_table.hpp is generated from the same file.
/// CarReadTableTests fail if the copies differ or the checksum is wrong.
/// </summary>
public static class CarReadTable
{
    public const string Version = "car-read.v3";

    /// <summary>FNV-1a 32 over each entry as "id request\n", in table order.</summary>
    public const uint Checksum = $checksum;

    public static readonly ImmutableArray<CarReadEntry> Entries =
    [
$csRows
    ];
}
"@

$cppText = @"
// GENERATED from vehicle-profiles/car-read-table.v3.txt by tools/generate-car-read-table.ps1. Do not edit by hand.
// Mirrored in src/OpenVehicleLab.Core/Diagnostics/CarReadTable.cs. CarReadTableTests fail on drift.
#pragma once

#include <cstddef>
#include <cstdint>

namespace ovl::car {

struct CarReadEntry {
    const char* id;
    const char* request_hex;
    const char* label;
};

inline constexpr const char* kCarReadTableVersion = "car-read.v3";

// FNV-1a 32 over each entry as "id request\n", in table order.
inline constexpr std::uint32_t kCarReadTableChecksum = $($checksum)u;

inline constexpr CarReadEntry kCarReadTable[] = {
$cppRows
};

inline constexpr std::size_t kCarReadTableCount = sizeof(kCarReadTable) / sizeof(kCarReadTable[0]);

}  // namespace ovl::car
"@

$csText = $csText -replace "`r`n", "`n"
$cppText = $cppText -replace "`r`n", "`n"

if ($Check) {
    $stale = @()
    if ((Get-Content -Raw -LiteralPath $csPath) -replace "`r`n", "`n" -ne $csText) { $stale += $csPath }
    if ((Get-Content -Raw -LiteralPath $cppPath) -replace "`r`n", "`n" -ne $cppText) { $stale += $cppPath }
    if ($stale.Count -gt 0) {
        Write-Error "Stale generated files: $($stale -join ', '). Run tools/generate-car-read-table.ps1."
        exit 1
    }
    Write-Output "Car read table mirrors are current. Checksum $checksum, $($entries.Count) entries."
    exit 0
}

[System.IO.File]::WriteAllText($csPath, $csText, [System.Text.UTF8Encoding]::new($false))
[System.IO.File]::WriteAllText($cppPath, $cppText, [System.Text.UTF8Encoding]::new($false))
Write-Output "Wrote $($entries.Count) entries, checksum $checksum."
