# Windows PowerShell 5.1 compatible. Run a trusted copy outside the app directory.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][int]$ParentProcessId,
    [Parameter(Mandatory=$true)][string]$AppDirectory,
    [Parameter(Mandatory=$true)][string]$StagedDirectory,
    [int]$WaitSeconds = 60,
    [switch]$LogOnly
)
$ErrorActionPreference = 'Stop'
$app = [IO.Path]::GetFullPath($AppDirectory).TrimEnd('\')
$stage = [IO.Path]::GetFullPath($StagedDirectory).TrimEnd('\')
$backup = $app + '.bak'
$replacement = $app + '.update-' + [Guid]::NewGuid().ToString('N')
$log = Join-Path $PSScriptRoot 'apply-result.log'
$moved = $false
$installed = $false
function Assert-NoLinks([string]$path) {
    $cursor = $path
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked path refused: $cursor" }
        }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    if (Test-Path -LiteralPath $path -PathType Container) {
        # Inspect before recursion, so no junction is traversed.
        foreach ($item in Get-ChildItem -LiteralPath $path -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked item refused: $($item.FullName)" }
            if ($item.PSIsContainer) { Assert-NoLinks $item.FullName }
        }
    }
}
function Assert-Sibling([string]$path) {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($path)) -ne [IO.Path]::GetDirectoryName($app) -or $path -eq $app) { throw 'Unsafe sibling path.' }
    Assert-NoLinks $path
}
try {
    if (-not [IO.Path]::GetDirectoryName($app) -or $app -eq [IO.Path]::GetPathRoot($app).TrimEnd('\') -or
        $stage.StartsWith($app + '\', [StringComparison]::OrdinalIgnoreCase) -or $app.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase) -or $app -eq $stage) { throw 'Invalid app/staging directory.' }
    Assert-NoLinks $app; Assert-NoLinks $stage; Assert-Sibling $backup; Assert-Sibling $replacement
    if (-not (Test-Path -LiteralPath (Join-Path $app 'NeveMedia.Desktop.exe') -PathType Leaf) -or
        -not (Test-Path -LiteralPath (Join-Path $stage 'NeveMedia.Desktop.exe') -PathType Leaf)) { throw 'Missing portable entry point.' }
    $localData = [Environment]::GetFolderPath('LocalApplicationData')
    if ($app -eq $localData -or $localData.StartsWith($app + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'App directory must not contain user LocalAppData.' }
    $parent = Get-Process -Id $ParentProcessId -ErrorAction SilentlyContinue
    if ($parent -and -not $parent.WaitForExit($WaitSeconds * 1000)) { throw 'App did not exit; nothing was changed.' }
    # Validate write access and space on the app volume before touching the running installation.
    $bytes = (Get-ChildItem -LiteralPath $stage -Recurse -File -Force | Measure-Object Length -Sum).Sum
    $bytes += (Get-ChildItem -LiteralPath $app -Recurse -File -Force | Measure-Object Length -Sum).Sum
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($app))
    if ($drive.AvailableFreeSpace -lt ($bytes + 100MB)) { throw 'Not enough free space on app volume.' }
    New-Item -ItemType Directory -Path $replacement | Out-Null
    # Preserve files absent from the package (including user-saved files in the portable folder).
    foreach ($item in Get-ChildItem -LiteralPath $app -Force) { Copy-Item -LiteralPath $item.FullName -Destination $replacement -Recurse -Force }
    foreach ($item in Get-ChildItem -LiteralPath $stage -Force) { Copy-Item -LiteralPath $item.FullName -Destination $replacement -Recurse -Force }
    if (Test-Path -LiteralPath $backup) {
        if (-not (Test-Path -LiteralPath (Join-Path $backup '.nevemedia-update-backup') -PathType Leaf)) { throw 'Existing .bak is not owned by the updater; move it manually.' }
        Assert-Sibling $backup
        Remove-Item -LiteralPath $backup -Recurse -Force
    }
    Move-Item -LiteralPath $app -Destination $backup
    $moved = $true
    [IO.File]::WriteAllText((Join-Path $backup '.nevemedia-update-backup'), 'NeveMedia portable updater v1')
    Move-Item -LiteralPath $replacement -Destination $app
    $installed = $true
    $started = Start-Process -FilePath (Join-Path $app 'NeveMedia.Desktop.exe') -WorkingDirectory $app -WindowStyle Hidden -PassThru
    if ($started.WaitForExit(2000) -and $started.ExitCode -ne 0) { throw "New app exited with code $($started.ExitCode)." }
    [IO.File]::WriteAllText($log, 'SUCCESS: portable update applied; previous app retained in .bak.')
} catch {
    $message = $_.Exception.Message
    try {
        if ($moved) {
            if ($installed -and (Test-Path -LiteralPath $app)) {
                # Preserve the failed version for diagnosis, rather than deleting arbitrary contents.
                Assert-Sibling $replacement
                Move-Item -LiteralPath $app -Destination $replacement
            }
            Move-Item -LiteralPath $backup -Destination $app
            Start-Process -FilePath (Join-Path $app 'NeveMedia.Desktop.exe') -WorkingDirectory $app -WindowStyle Hidden | Out-Null
            $message = 'ROLLED BACK: ' + $message
        }
    } catch { $message += '; restore failed: ' + $_.Exception.Message + '; backup: ' + $backup }
    [IO.File]::WriteAllText($log, 'FAILED: ' + $message)
    # Visible diagnostic after the parent exits (no console is shown during normal application).
    if (-not $LogOnly) {
        try { Add-Type -AssemblyName PresentationFramework; [System.Windows.MessageBox]::Show("Không áp dụng được cập nhật. Bản cũ đã được giữ lại hoặc khôi phục.`nChi tiết: $log", 'NeveMedia') | Out-Null } catch { Write-Warning $message }
    }
    exit 1
}
