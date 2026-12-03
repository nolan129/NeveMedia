#requires -Version 7
<#
  Generates the ECDSA P-256 release signing key pair used by Make-UpdateManifest.ps1 (signing) and the app (verifying).

  - The PRIVATE key is written ONLY to -PrivateKeyPath, which must be OUTSIDE this repository, and is restricted to the
    current Windows user. Keep it secret and backed up; whoever holds it can publish updates that every installed app accepts.
  - The PUBLIC key (SPKI PEM) is printed (and written next to the private key as <name>.pub.pem). Paste it into
    src/Desktop/Services/Update/ReleasePublicKey.cs (const Pem) and rebuild. Until then the app rejects every update manifest.
  - Never commit the private key. Refuses to overwrite an existing file.

  Usage: pwsh packaging/Make-UpdateKey.ps1 -PrivateKeyPath D:\Secrets\nevemedia-release.pem
#>
param([Parameter(Mandatory)][string]$PrivateKeyPath)
$ErrorActionPreference = 'Stop'
$repo = (Split-Path -Parent $PSScriptRoot).TrimEnd('\') + '\'
$private = [IO.Path]::GetFullPath($PrivateKeyPath)
if ($private.StartsWith($repo, [StringComparison]::OrdinalIgnoreCase)) { throw "Refusing: the private key must be outside the repository ($repo)." }
if (Test-Path -LiteralPath $private) { throw "Refusing to overwrite an existing file: $private" }
$publicPath = [IO.Path]::ChangeExtension($private, 'pub.pem')
if (Test-Path -LiteralPath $publicPath) { throw "Refusing to overwrite an existing file: $publicPath" }
$directory = Split-Path -Parent $private
if (-not (Test-Path -LiteralPath $directory)) { New-Item -ItemType Directory -Force $directory | Out-Null }

$key = [Security.Cryptography.ECDsa]::Create()
$key.GenerateKey([Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP256'))
if ($key.ExportParameters($false).Curve.Oid.Value -ne '1.2.840.10045.3.1.7') { throw 'Generated key is not ECDSA P-256.' }
try {
    $privatePem = $key.ExportPkcs8PrivateKeyPem()
    $publicPem = $key.ExportSubjectPublicKeyInfoPem()
    # Create the file first, lock the ACL, then write the secret.
    New-Item -ItemType File -Path $private | Out-Null
    $acl = Get-Acl -LiteralPath $private
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($rule in @($acl.Access)) { [void]$acl.RemoveAccessRule($rule) }
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($me, 'FullControl', 'Allow'))
    Set-Acl -LiteralPath $private -AclObject $acl
    [IO.File]::WriteAllText($private, $privatePem)
    [IO.File]::WriteAllText($publicPath, $publicPem)
}
finally { $key.Dispose() }

Write-Host "Private key (KEEP SECRET, back it up): $private"
Write-Host "Public key file: $publicPath"
Write-Host ''
Write-Host 'Paste this into src/Desktop/Services/Update/ReleasePublicKey.cs as the value of Pem (raw string literal), then rebuild:'
Write-Host ''
Write-Host $publicPem
