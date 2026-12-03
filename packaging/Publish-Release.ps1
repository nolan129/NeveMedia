#requires -Version 7
<#
  Publishes a NeveMedia release to GitHub: builds the installer, signs update-manifest.json and creates the GitHub Release
  (tag v<Version>) with both assets. The app's updater reads exactly these two assets from the latest release.

  Prerequisites: gh CLI logged in (gh auth login), Inno Setup 6.5+, .NET 10 SDK, the release PRIVATE key
  (created once with packaging/Make-UpdateKey.ps1; the matching public key must be in src/Desktop/Services/Update/ReleasePublicKey.cs).

  Usage:
    pwsh packaging/Publish-Release.ps1 -PrivateKeyPath D:\Secrets\nevemedia-release.pem -FfmpegSource <ffmpeg bin dir> -NotesFile notes.md
    pwsh packaging/Publish-Release.ps1 ... -DryRun        # build + sign, print the gh command, publish nothing
#>
param(
    [Parameter(Mandatory)][string]$PrivateKeyPath,
    [string]$Version,
    [string]$FfmpegSource,
    [string]$NotesFile,
    [string]$Repo = 'nolan129/NeveMedia',
    [string]$OutDir,
    [switch]$Draft,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Version) {
    $props = [xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)
    $Version = [string]($props.Project.PropertyGroup.Version | Select-Object -First 1)
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must be x.y.z (got '$Version')." }
if (-not (Test-Path -LiteralPath $PrivateKeyPath)) { throw "Private key not found: $PrivateKeyPath" }
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'out' }
$tag = "v$Version"

Push-Location $root
try {
    if (git status --porcelain) { throw 'Working tree is not clean. Commit or stash before releasing.' }
    $publicKey = Select-String -Path (Join-Path $root 'src/Desktop/Services/Update/ReleasePublicKey.cs') -Pattern 'BEGIN PUBLIC KEY' -Quiet
    if (-not $publicKey) { throw 'ReleasePublicKey.cs has no public key: installed apps would reject this release. Run Make-UpdateKey.ps1 and commit the key first.' }
    if (-not $DryRun) {
        gh auth status *> $null; if ($LASTEXITCODE) { throw 'gh is not logged in (gh auth login).' }
        gh release view $tag --repo $Repo *> $null
        if ($LASTEXITCODE -eq 0) { throw "Release $tag already exists on $Repo." }
    }

    # Named-parameter splatting needs a hashtable (an array would be passed positionally).
    $buildArgs = @{ Version = $Version; OutDir = $OutDir }
    if ($FfmpegSource) { $buildArgs.FfmpegSource = $FfmpegSource }
    & (Join-Path $PSScriptRoot 'Build-Installer.ps1') @buildArgs
    if ($LASTEXITCODE) { throw 'Installer build failed.' }
    $installer = Join-Path $OutDir "NeveMedia-Setup-$Version.exe"

    $manifest = Join-Path $OutDir 'update-manifest.json'
    if (Test-Path $manifest) { Remove-Item $manifest -Force }
    & (Join-Path $PSScriptRoot 'Make-UpdateManifest.ps1') -InstallerPath $installer -Version $Version -PrivateKeyPath $PrivateKeyPath -OutputPath $manifest -Repo $Repo
    if ($LASTEXITCODE -or -not (Test-Path $manifest)) { throw 'Manifest signing failed.' }

    $ghArgs = @('release', 'create', $tag, $installer, $manifest, '--repo', $Repo, '--title', "NeveMedia $Version", '--target', 'main')
    if ($NotesFile) { $ghArgs += @('--notes-file', $NotesFile) } else { $ghArgs += @('--notes', "NeveMedia $Version") }
    if ($Draft) { $ghArgs += '--draft' }
    if ($DryRun) { Write-Host ("DRY RUN: gh " + ($ghArgs -join ' ')); return }
    gh @ghArgs
    if ($LASTEXITCODE) { throw 'gh release create failed.' }
    Write-Host "Published ${tag}: https://github.com/$Repo/releases/tag/$tag"
}
finally { Pop-Location }
