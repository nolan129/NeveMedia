param(
    [string]$ExpectedFile,
    [string]$ExpectedPacketId,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
# Read-only: launch a fresh process and list native formats/files, without OLE deserialization.
$probePath = Join-Path $PSScriptRoot "Clipboard.Probe/bin/$Configuration/net10.0-windows/Clipboard.Probe.exe"
$json = & $probePath read
if ($LASTEXITCODE -ne 0) { throw "Clipboard reader failed: $json" }
$snapshot = $json | ConvertFrom-Json
if ($ExpectedFile -and ($snapshot.Files.Count -ne 1 -or $snapshot.Files[0] -ine [IO.Path]::GetFullPath($ExpectedFile))) {
    throw 'CF_HDROP file list differs from expected single file.'
}
if ($ExpectedPacketId -and $snapshot.PacketId -ne ([guid]$ExpectedPacketId).ToString('D')) {
    throw 'Clipboard marker differs from expected packet ID.'
}
$snapshot | ConvertTo-Json -Depth 5
