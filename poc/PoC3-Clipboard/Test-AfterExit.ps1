param(
    [string]$FilePath,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug'
)
$ErrorActionPreference = 'Stop'
Write-Warning 'Test này ghi đè clipboard hiện tại; giữ file nguồn để còn paste được.'
if (-not $FilePath) {
    $evidencePath = Join-Path $PSScriptRoot 'artifacts/publish-200MiB.json'
    $FilePath = (Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json).Packet.FilePath
}
$FilePath = [IO.Path]::GetFullPath($FilePath)
$packetId = [guid]::NewGuid().ToString('D')
$probePath = Join-Path $PSScriptRoot "Clipboard.Probe/bin/$Configuration/net10.0-windows/Clipboard.Probe.exe"
# Synchronous invocation waits until the publisher process exits completely.
$publishJson = & $probePath test-publish $FilePath $packetId
if ($LASTEXITCODE -ne 0) { throw "Publisher failed: $publishJson" }
$snapshotJson = & (Join-Path $PSScriptRoot 'Read-Clipboard.ps1') -ExpectedFile $FilePath -ExpectedPacketId $packetId -Configuration $Configuration
$snapshot = $snapshotJson | ConvertFrom-Json
if ($snapshot.DropEffect -ne 1 -or $snapshot.History -ne 0 -or $snapshot.Cloud -ne 0 -or -not $snapshot.Excluded) {
    throw 'Clipboard policy formats differ from the required packet.'
}
[pscustomobject]@{
    Status = 'PASS'
    PublisherExited = $true
    Publish = ($publishJson | ConvertFrom-Json)
    Snapshot = $snapshot
} | ConvertTo-Json -Depth 8
