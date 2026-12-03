#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$PrivateKeyPath,
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$Repo = 'nolan129/NeveMedia',
    [string]$Notes = '',
    [string]$MinimumVersion,
    [string]$ReleasedAt = ([DateTime]::UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"))
)
$ErrorActionPreference = 'Stop'
$semver = '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$'
foreach ($v in @($Version, $MinimumVersion) | Where-Object { $_ }) {
    if ($v.Length -gt 128 -or $v -notmatch $semver) { throw 'Version must be SemVer.' }
    if ($Matches[4]) { foreach ($part in $Matches[4].Split('.')) { if ($part -match '^0[0-9]+$') { throw 'Invalid numeric prerelease.' } } }
}
if ($Repo -cnotmatch '^[A-Za-z0-9-]+/[A-Za-z0-9._-]+$') { throw 'Repo must be owner/repository.' }
if ($Notes.Length -gt 4000 -or $ReleasedAt -notmatch '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$') { throw 'Invalid notes or release time.' }
$package = Get-Item -LiteralPath $InstallerPath
if ($package.Name -cne "NeveMedia-Setup-$Version.exe") { throw 'Installer name must be NeveMedia-Setup-<version>.exe.' }
if ($package.PSIsContainer -or ($package.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Installer must be a regular file.' }
$PackageUrl = "https://github.com/$Repo/releases/download/v$Version/$($package.Name)"
if ($package.Length -le 0 -or $package.Length -gt 1GB) { throw 'Package must be 1 byte to 1 GB.' }
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if (Test-Path -LiteralPath $output) { throw 'Output already exists; choose a new file.' }
# Fixed ordinal property order is the canonical v1 wire representation. Default Utf8JsonWriter escaping.
$memory = [IO.MemoryStream]::new()
$writer = [System.Text.Json.Utf8JsonWriter]::new($memory)
$key = [Security.Cryptography.ECDsa]::Create()
try {
    $writer.WriteStartObject()
    if ($MinimumVersion) { $writer.WriteString('minimumVersion', $MinimumVersion) }
    $writer.WriteString('notes', $Notes)
    $writer.WriteStartArray('packages'); $writer.WriteStartObject()
    $writer.WriteString('arch', 'win-x64')
    $writer.WriteString('kind', 'installer')
    $writer.WriteString('sha256', (Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash.ToLowerInvariant())
    $writer.WriteNumber('size', [long]$package.Length)
    $writer.WriteString('url', $PackageUrl)
    $writer.WriteEndObject(); $writer.WriteEndArray()
    $writer.WriteString('releasedAt', $ReleasedAt)
    $writer.WriteString('schema', 'nevemedia.update.ecdsa-p256.v1')
    $writer.WriteString('version', $Version)
    $writer.WriteEndObject(); $writer.Flush()
    $body = $memory.ToArray()
    $key.ImportFromPem([IO.File]::ReadAllText((Resolve-Path -LiteralPath $PrivateKeyPath)))
    if ($key.ExportParameters($false).Curve.Oid.Value -ne '1.2.840.10045.3.1.7') { throw 'Signing key must be ECDSA P-256.' }
    $signature = [Convert]::ToBase64String($key.SignData($body, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation))
    $json = [Text.Encoding]::UTF8.GetString($body)
    $signed = $json.Substring(0, $json.Length - 1) + ',"signature":"' + $signature + '"}'
    if ([Text.Encoding]::UTF8.GetByteCount($signed) -gt 256KB) { throw 'Manifest exceeds 256 KB.' }
    [IO.File]::WriteAllText($output, $signed, [Text.UTF8Encoding]::new($false))
    Write-Output "Signed manifest: $output"
} finally { $writer.Dispose(); $memory.Dispose(); $key.Dispose() }
