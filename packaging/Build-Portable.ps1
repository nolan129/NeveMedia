#requires -Version 7
<#
  Builds the portable NeveMedia package (self-contained win-x64, no .NET runtime needed on the target PC).
  Output: packaging/out/NeveMedia/            (run NeveMedia.Desktop.exe)
          packaging/out/NeveMedia-portable-<version>.zip
  Needs network once (runtime packs) unless they are already in the NuGet cache. libmpv-2.dll comes from
  poc/PoC2-Mpv/deps (see src/Desktop/Services/Player/README.md for how it was downloaded).
  Uses --artifacts-path so it never fights with a running IDE/test build over src/**/bin|obj.
#>
param(
    [string]$Version = (Get-Date -Format 'yyyy.MM.dd'),
    [switch]$SkipZip
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $PSScriptRoot 'out'
$app = Join-Path $out 'NeveMedia'
$art = Join-Path $PSScriptRoot 'artifacts'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
New-Item -ItemType Directory -Force $app | Out-Null

Write-Host '== Publish Desktop (self-contained win-x64)'
dotnet publish "$root/src/Desktop/NeveMedia.Desktop.csproj" -c Release -r win-x64 --self-contained true `
    --artifacts-path "$art/desktop" -o $app -p:DebugType=none -p:DebugSymbols=false -p:SkipRecorderWorkerCopy=true
if ($LASTEXITCODE) { throw 'Desktop publish failed' }

Write-Host '== Publish Recorder worker (self-contained, next to the app in Recorder\)'
dotnet publish "$root/src/Recorder.Worker/NeveMedia.Recorder.Worker.csproj" -c Release -r win-x64 --self-contained true `
    -p:Platform=x64 --artifacts-path "$art/worker" -o (Join-Path $app 'Recorder') -p:DebugType=none -p:DebugSymbols=false
if ($LASTEXITCODE) { throw 'Worker publish failed' }

$mpv = Join-Path $root 'poc/PoC2-Mpv/deps/libmpv-2.dll'
if (-not (Test-Path (Join-Path $app 'libmpv-2.dll'))) {
    if (Test-Path $mpv) { Copy-Item $mpv $app } else { Write-Warning 'libmpv-2.dll missing: the player will not work (see Player README).' }
}
# ffmpeg/ffprobe for compress / cut / convert / snapshot (GPL build, personal use). Found via PATH or the winget package; placed in Tools\ beside the app.
$tools = Join-Path $app 'Tools'
New-Item -ItemType Directory -Force $tools | Out-Null
foreach ($name in 'ffmpeg.exe', 'ffprobe.exe') {
    $found = $null
    $cmd = Get-Command $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { $item = Get-Item $cmd.Source; $found = if ($item.Target) { [string]($item.Target | Select-Object -First 1) } else { $item.FullName } }
    if (-not $found -or -not (Test-Path $found)) {
        $found = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter $name -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
    }
    if ($found -and (Test-Path $found)) { Copy-Item $found $tools -Force } else { Write-Warning "$name not found: compress/cut will be unavailable in this package." }
}
# Optional AI worker (Python sources only; the heavy runtime is created later by workers\ai\Install-AiRuntime.ps1 on demand).
$ai = Join-Path $app 'workers\ai'
New-Item -ItemType Directory -Force $ai | Out-Null
Copy-Item (Join-Path $root 'workers\ai\neve_ai') $ai -Recurse -Force
foreach ($name in 'requirements.txt', 'Install-AiRuntime.ps1', 'README.md') { Copy-Item (Join-Path $root "workers\ai\$name") $ai -Force }
Get-ChildItem $ai -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $PSScriptRoot 'README-portable.txt') (Join-Path $app 'README.txt') -ErrorAction SilentlyContinue

$size = (Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Portable folder: {0} ({1:N0} MB)" -f $app, ($size / 1MB))
if (-not $SkipZip) {
    $zip = Join-Path $out "NeveMedia-portable-$Version.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $app '*') -DestinationPath $zip -CompressionLevel Optimal
    Write-Host ("Zip: {0} ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
}

