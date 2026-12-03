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
function Apply([string]$app, [string]$stage, [int]$parentId, [int]$wait = 5) {
    $helper = Join-Path $testRoot 'Apply-Update.ps1'
    Copy-Item -LiteralPath (Join-Path $repo 'packaging/Apply-Update.ps1') -Destination $helper -Force
    $psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'))
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.WindowStyle = 'Hidden'
    foreach ($argument in @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $helper,
        '-ParentProcessId', "$parentId", '-AppDirectory', $app, '-StagedDirectory', $stage, '-WaitSeconds', "$wait", '-LogOnly')) { $psi.ArgumentList.Add($argument) }
    $p = [Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(30000)) { $p.Kill(); throw 'Helper smoke timed out.' }
    return $p.ExitCode
}
try {
    $app = Join-Path $testRoot 'portable'; $stage = Join-Path $testRoot 'stage'
    New-Item -ItemType Directory -Path $app, $stage | Out-Null
    # Tiny genuine Windows PE executable; renamed only inside this dedicated temp folder.
    $fakeExe = Join-Path $env:WINDIR 'System32/whoami.exe'
    Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $app 'NeveMedia.Desktop.exe')
    Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $stage 'NeveMedia.Desktop.exe')
    Copy-Item -LiteralPath (Join-Path $repo 'packaging/Apply-Update.ps1') -Destination $stage
    [IO.File]::WriteAllText((Join-Path $app 'version.txt'), 'old')
    [IO.File]::WriteAllText((Join-Path $app 'user-saved-video.mp4'), 'user data: preserve')
    [IO.File]::WriteAllText((Join-Path $stage 'version.txt'), 'new')
    New-Item -ItemType Directory -Path (Join-Path $app 'Tools'), (Join-Path $stage 'Tools') | Out-Null
    [IO.File]::WriteAllText((Join-Path $app 'Tools/tool.txt'), 'old tool')
    [IO.File]::WriteAllText((Join-Path $stage 'Tools/tool.txt'), 'new tool')
    $zip = Join-Path $testRoot 'portable.zip'
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
    $private = Join-Path $testRoot 'test-only-private.pem'
    [IO.File]::WriteAllText($private, $key.ExportPkcs8PrivateKeyPem())
    $manifest = Join-Path $testRoot 'manifest.json'
    & (Join-Path $repo 'packaging/Make-UpdateManifest.ps1') -PackagePath $zip -PackageUrl 'https://updates.invalid/portable.zip' -Version '2.0.0' -MinimumVersion '1.0.0' -PrivateKeyPath $private -OutputPath $manifest -Notes 'Bản thử tiếng Việt 中文 <>& +'
    foreach ($assembly in @('Domain', 'Application', 'Infrastructure.Storage')) {
        [Reflection.Assembly]::LoadFrom((Join-Path $repo "src/$assembly/bin/Debug/net10.0/NeveMedia.$assembly.dll")) | Out-Null
    }
    $verified = [NeveMedia.Infrastructure.Storage.Update.UpdateManifestVerifier]::Verify([IO.File]::ReadAllBytes($manifest), $key.ExportSubjectPublicKeyInfoPem(), '1.0.0')
    Assert-True ($verified.Version -eq '2.0.0' -and $verified.Notes.Contains('tiếng Việt')) 'PowerShell signature verifies in production C# (Unicode canonical JSON)'
    Assert-True ((Apply $app $stage $PID 0) -ne 0) 'Live parent timeout refuses update'
    Assert-True ([IO.File]::ReadAllText((Join-Path $app 'version.txt')) -eq 'old') 'Timeout leaves old app unchanged'
    $parentStart = [Diagnostics.ProcessStartInfo]::new((Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'))
    $parentStart.UseShellExecute = $false; $parentStart.CreateNoWindow = $true; $parentStart.WindowStyle = 'Hidden'
    foreach ($arg in @('-NoProfile', '-NonInteractive', '-Command', 'Start-Sleep -Seconds 3')) { $parentStart.ArgumentList.Add($arg) }
    $parent = [Diagnostics.Process]::Start($parentStart)
    Assert-True ((Apply $app $stage $parent.Id) -eq 0 -and $parent.HasExited) 'Apply helper waits for parent exit then installs temporary portable'
    Assert-True ([IO.File]::ReadAllText((Join-Path $app 'version.txt')) -eq 'new') 'New payload installed'
    Assert-True ([IO.File]::ReadAllText((Join-Path $app 'Tools/tool.txt')) -eq 'new tool') 'Nested package directories overwrite old binaries'
    Assert-True ([IO.File]::ReadAllText((Join-Path ($app + '.bak') 'version.txt')) -eq 'old') 'Previous app retained in .bak'
    Assert-True ([IO.File]::ReadAllText((Join-Path $app 'user-saved-video.mp4')) -eq 'user data: preserve') 'User-saved file absent from package is preserved'
    [IO.File]::WriteAllText((Join-Path $stage 'version.txt'), 'newer')
    Assert-True ((Apply $app $stage 2147483647) -eq 0) 'Second update replaces updater-owned backup'
    Assert-True ([IO.File]::ReadAllText((Join-Path ($app + '.bak') 'version.txt')) -eq 'new') 'Exactly one previous version retained'
    Assert-True ([IO.File]::ReadAllText((Join-Path $app 'user-saved-video.mp4')) -eq 'user data: preserve') 'Replacing backup preserves user-saved file in current app'
    [IO.File]::WriteAllText((Join-Path $stage 'NeveMedia.Desktop.exe'), 'invalid PE for rollback test')
    Assert-True ((Apply $app $stage 2147483647) -ne 0) 'Invalid executable triggers rollback'
    Assert-True ([IO.File]::ReadAllText((Join-Path $app 'version.txt')) -eq 'newer') 'Rollback restores last working version'
    Assert-True ([IO.File]::ReadAllText((Join-Path $testRoot 'apply-result.log')).Contains('ROLLED BACK')) 'Rollback result recorded'
    Copy-Item -LiteralPath $fakeExe -Destination (Join-Path $stage 'NeveMedia.Desktop.exe') -Force
    New-Item -ItemType Directory -Path ($app + '.bak') | Out-Null
    [IO.File]::WriteAllText((Join-Path ($app + '.bak') 'owner.txt'), 'user-owned backup')
    Assert-True ((Apply $app $stage 2147483647) -ne 0) 'Refuses to delete an unowned .bak directory'
    Assert-True ([IO.File]::ReadAllText((Join-Path ($app + '.bak') 'owner.txt')) -eq 'user-owned backup') 'Unowned backup remains intact'
    Write-Output "Smoke evidence root: $testRoot (test private key removed in finally)"
} finally {
    $key.Dispose()
    $privatePath = Join-Path $testRoot 'test-only-private.pem'
    if (([IO.Path]::GetFullPath($testRoot)).StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $privatePath)) { Remove-Item -LiteralPath $privatePath -Force }
    # Keep harmless temp payloads and log as evidence; never touch the real application.
}
