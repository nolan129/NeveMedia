#requires -Version 7.4
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testRoot = Join-Path $tempRoot ('NeveMedia-UpdateSmoke-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
function Assert-True($condition, [string]$message) { if (-not $condition) { throw $message }; Write-Output "PASS $message" }
try {
    $installer = Join-Path $testRoot 'NeveMedia-Setup-2.0.0.exe'
    [IO.File]::WriteAllBytes($installer, [byte[]](1,2,3,4))
    $private = Join-Path $testRoot 'test-only-private.pem'
    [IO.File]::WriteAllText($private, $key.ExportPkcs8PrivateKeyPem())
    $manifest = Join-Path $testRoot 'update-manifest.json'
    & (Join-Path $repo 'packaging/Make-UpdateManifest.ps1') -InstallerPath $installer -Version '2.0.0' -MinimumVersion '1.0.0' -PrivateKeyPath $private -OutputPath $manifest -Notes 'Bản thử tiếng Việt 中文 <>& +'
    foreach ($assembly in @('Domain', 'Application', 'Infrastructure.Storage')) {
        [Reflection.Assembly]::LoadFrom((Join-Path $repo "src/$assembly/bin/Debug/net10.0/NeveMedia.$assembly.dll")) | Out-Null
    }
    $verified = [NeveMedia.Infrastructure.Storage.Update.UpdateManifestVerifier]::Verify([IO.File]::ReadAllBytes($manifest), $key.ExportSubjectPublicKeyInfoPem(), '1.0.0')
    Assert-True ($verified.Version -eq '2.0.0' -and $verified.Notes.Contains('tiếng Việt')) 'PowerShell signature verifies in production C# (Unicode canonical JSON)'
    Assert-True ($verified.Packages[0].Kind -eq 'installer') 'Installer kind is signed'
    Assert-True ($verified.Packages[0].Url -ceq 'https://github.com/nolan129/NeveMedia/releases/download/v2.0.0/NeveMedia-Setup-2.0.0.exe') 'Fixed repository and tag URL'
    Assert-True ($verified.Packages[0].Size -eq 4 -and $verified.Packages[0].Sha256 -ieq (Get-FileHash -LiteralPath $installer).Hash) 'Size and SHA256 match installer'
    $tampered = [Text.Encoding]::UTF8.GetBytes(([IO.File]::ReadAllText($manifest)).Replace('"kind":"installer"', '"kind":"other"'))
    $rejected = $false
    try { [NeveMedia.Infrastructure.Storage.Update.UpdateManifestVerifier]::Verify($tampered, $key.ExportSubjectPublicKeyInfoPem(), '1.0.0') | Out-Null } catch { $rejected = $true }
    Assert-True $rejected 'Tampered kind fails signature verification'
    $rejected = $false
    try { & (Join-Path $repo 'packaging/Make-UpdateManifest.ps1') -InstallerPath $installer -Version '2.0.0' -PrivateKeyPath $private -OutputPath $manifest } catch { $rejected = $true }
    Assert-True $rejected 'Existing manifest is never overwritten'
    Write-Output "Smoke evidence root: $testRoot (test private key removed in finally)"
} finally {
    $key.Dispose()
    $privatePath = Join-Path $testRoot 'test-only-private.pem'
    if (([IO.Path]::GetFullPath($testRoot)).StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $privatePath)) { Remove-Item -LiteralPath $privatePath -Force }
}
