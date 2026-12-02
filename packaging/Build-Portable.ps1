#requires -Version 7
<#
  Builds the portable NeveMedia package (self-contained win-x64, no .NET runtime needed on the target PC).

  Output (default):  packaging/out/NeveMedia/                         (run NeveMedia.Desktop.exe)
                     packaging/out/NeveMedia-portable-<version>.zip

  What goes into the package:
    - Desktop publish (self-contained, incl. NAudio.Wasapi from Infrastructure.* and the x64\
      Tesseract/Leptonica OCR DLLs; tessdata is NOT bundled, it is downloaded on first use).
    - Recorder\ (self-contained Recorder worker) + libmpv-2.dll from poc/PoC2-Mpv/deps.
    - Tools\ffmpeg.exe + Tools\ffprobe.exe.
    - workers\ai\ Python sources only (neve_ai\ incl. cuemerge.py/warmup.py, requirements*.txt,
      Install-AiRuntime.ps1, README.md). The Python runtime + models are created on demand and are
      never part of this package.

  ffmpeg size: pass -FfmpegSource <dir> pointing at a folder that contains ffmpeg.exe and
  ffprobe.exe (e.g. the bin\ folder of a gyan.dev "essentials" build). Without the parameter the
  script keeps the previous behaviour: ffmpeg is resolved from PATH or the WinGet package.

  Needs network once (runtime packs) unless they are already in the NuGet cache.
  Uses --artifacts-path so it never fights with a running IDE/test build over src/**/bin|obj.

  Packaging notes: packaging/README-build.md
#>
param(
    [string]$Version = (Get-Date -Format 'yyyy.MM.dd'),
    # Where the package folder/zip is written. Use a temp path to test without touching packaging/out.
    [string]$OutDir,
    # Folder containing ffmpeg.exe + ffprobe.exe (e.g. ...\ffmpeg-<ver>-essentials_build\bin).
    [string]$FfmpegSource,
    [switch]$SkipZip
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'out' }
$out = $OutDir
$app = Join-Path $out 'NeveMedia'
$art = Join-Path $PSScriptRoot 'artifacts'
New-Item -ItemType Directory -Force $out | Out-Null
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
New-Item -ItemType Directory -Force $app | Out-Null

function Resolve-HostTool([string]$name) {
    $cmd = Get-Command $name -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) {
        $item = Get-Item $cmd.Source
        if ($item.Target) { return [string]($item.Target | Select-Object -First 1) }
        return $item.FullName
    }
    return (Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter $name -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName)
}

Write-Host '== Publish Desktop (self-contained win-x64)'
dotnet publish "$root/src/Desktop/NeveMedia.Desktop.csproj" -c Release -r win-x64 --self-contained true `
    --artifacts-path "$art/desktop" -o $app -p:DebugType=none -p:DebugSymbols=false -p:SkipRecorderWorkerCopy=true
if ($LASTEXITCODE) { throw 'Desktop publish failed' }

Write-Host '== Publish Recorder worker (self-contained, next to the app in Recorder\)'
dotnet publish "$root/src/Recorder.Worker/NeveMedia.Recorder.Worker.csproj" -c Release -r win-x64 --self-contained true `
    -p:Platform=x64 --artifacts-path "$art/worker" -o (Join-Path $app 'Recorder') -p:DebugType=none -p:DebugSymbols=false
if ($LASTEXITCODE) { throw 'Worker publish failed' }

$mpv = Join-Path $root 'poc/PoC2-Mpv/deps/libmpv-2.dll'
if (-not (Test-Path -LiteralPath $mpv)) {
    # poc/*/deps is gitignored, so a linked worktree does not have it. Fall back to the main checkout.
    $previousEncoding = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()   # git prints paths as UTF-8
        $common = & git -C $root rev-parse --path-format=absolute --git-common-dir 2>$null
    } finally {
        [Console]::OutputEncoding = $previousEncoding
    }
    if ($LASTEXITCODE -eq 0 -and $common) {
        $candidate = Join-Path (Split-Path -Parent ($common.Trim())) 'poc/PoC2-Mpv/deps/libmpv-2.dll'
        if (Test-Path -LiteralPath $candidate) {
            $mpv = $candidate
            Write-Host "libmpv source: $mpv (main checkout)"
        }
    }
}
if (-not (Test-Path (Join-Path $app 'libmpv-2.dll'))) {
    if (Test-Path -LiteralPath $mpv) { Copy-Item -LiteralPath $mpv $app } else { Write-Warning 'libmpv-2.dll missing: the player will not work (see Player README).' }
}

# ffmpeg/ffprobe for compress / cut / convert / subtitle burn-in (GPL build, personal use).
# Prefer the explicit -FfmpegSource folder (e.g. a gyan.dev "essentials" build bin\), then PATH/WinGet.
$tools = Join-Path $app 'Tools'
New-Item -ItemType Directory -Force $tools | Out-Null
$ffmpegCopied = $false
if ($FfmpegSource) {
    $sourceDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($FfmpegSource)
    $srcFfmpeg = Join-Path $sourceDir 'ffmpeg.exe'
    $srcFfprobe = Join-Path $sourceDir 'ffprobe.exe'
    if (-not (Test-Path -LiteralPath $sourceDir -PathType Container)) {
        Write-Warning "-FfmpegSource not found: $sourceDir. Falling back to PATH/WinGet ffmpeg."
    } elseif (-not (Test-Path -LiteralPath $srcFfmpeg) -or -not (Test-Path -LiteralPath $srcFfprobe)) {
        Write-Warning "-FfmpegSource needs both ffmpeg.exe and ffprobe.exe: $sourceDir. Falling back to PATH/WinGet ffmpeg."
    } else {
        Copy-Item -LiteralPath $srcFfmpeg, $srcFfprobe -Destination $tools -Force
        $ffmpegCopied = $true
        Write-Host ("ffmpeg source: {0} ({1:N1} MB + {2:N1} MB)" -f $sourceDir,
            ((Get-Item -LiteralPath $srcFfmpeg).Length / 1MB), ((Get-Item -LiteralPath $srcFfprobe).Length / 1MB))
    }
}
if (-not $ffmpegCopied) {
    Write-Warning 'No -FfmpegSource given: using ffmpeg from PATH/WinGet. Pass -FfmpegSource <dir with ffmpeg.exe/ffprobe.exe> to ship the smaller "essentials" build.'
    foreach ($name in 'ffmpeg.exe', 'ffprobe.exe') {
        $found = Resolve-HostTool $name
        if ($found -and (Test-Path -LiteralPath $found)) {
            Copy-Item -LiteralPath $found $tools -Force
        } else {
            Write-Warning "$name not found: compress/cut/subtitles will be unavailable in this package."
        }
    }
}

# Optional AI worker (Python sources only; the heavy runtime is created later by workers\ai\Install-AiRuntime.ps1).
$ai = Join-Path $app 'workers\ai'
New-Item -ItemType Directory -Force $ai | Out-Null
Copy-Item (Join-Path $root 'workers\ai\neve_ai') $ai -Recurse -Force
Copy-Item (Join-Path $root 'workers\ai\Install-AiRuntime.ps1') $ai -Force
Copy-Item (Join-Path $root 'workers\ai\README.md') $ai -Force
Get-ChildItem (Join-Path $root 'workers\ai') -Filter 'requirements*.txt' -File | ForEach-Object { Copy-Item $_.FullName $ai -Force }
Get-ChildItem $ai -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $PSScriptRoot 'README-portable.txt') (Join-Path $app 'README.txt') -ErrorAction SilentlyContinue

Write-Host '== Verify required package contents'
$missing = [System.Collections.Generic.List[string]]::new()
$requiredChecked = 0
function Require-PackageItem([string]$relative, [string]$why) {
    $script:requiredChecked++
    if (-not (Test-Path -LiteralPath (Join-Path $app $relative))) { $missing.Add("$relative  ($why)") }
}
Require-PackageItem 'NeveMedia.Desktop.exe' 'app entry point'
Require-PackageItem 'README.txt' 'portable readme'
Require-PackageItem 'Recorder\NeveMedia.Recorder.Worker.exe' 'screen recording worker'
Require-PackageItem 'libmpv-2.dll' 'player backend'
Require-PackageItem 'Tools\ffmpeg.exe' 'compress/cut/subtitle burn-in'
Require-PackageItem 'Tools\ffprobe.exe' 'media probing'
Require-PackageItem 'NAudio.Wasapi.dll' 'live subtitle audio capture'
Require-PackageItem 'x64\leptonica-1.82.0.dll' 'OCR native dependency'
Require-PackageItem 'x64\tesseract50.dll' 'OCR engine'
Require-PackageItem 'workers\ai\Install-AiRuntime.ps1' 'AI runtime installer'
Require-PackageItem 'workers\ai\neve_ai\__main__.py' 'AI worker entry point'
Require-PackageItem 'workers\ai\neve_ai\cuemerge.py' 'short-cue merge before translation'
Require-PackageItem 'workers\ai\neve_ai\warmup.py' 'worker warmup command'
Require-PackageItem 'workers\ai\neve_ai\live.py' 'live subtitle worker'
$requiredChecked++
if (-not (Get-ChildItem $ai -Filter 'requirements*.txt' -File -ErrorAction SilentlyContinue)) {
    $missing.Add('workers\ai\requirements*.txt  (python packages incl. jinja2 for Qwen)')
}
$requiredChecked++
if (-not (Select-String -Path (Join-Path $ai 'requirements*.txt') -Pattern '^jinja2' -Quiet -ErrorAction SilentlyContinue)) {
    $missing.Add('workers\ai\requirements*.txt has no jinja2 entry  (Qwen translation fails at runtime)')
}
if (Test-Path (Join-Path $app 'workers\ai\tessdata')) {
    Write-Warning 'workers\ai\tessdata is present; it should not be packaged (downloaded on first use).'
}
if ($missing.Count) {
    Write-Host 'Package verification FAILED. Missing:' -ForegroundColor Red
    $missing | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}
Write-Host ("Package verification passed: {0} required checks present." -f $requiredChecked)

$size = (Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Portable folder: {0} ({1:N0} MB)" -f $app, ($size / 1MB))
if (-not $SkipZip) {
    $zip = Join-Path $out "NeveMedia-portable-$Version.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $app '*') -DestinationPath $zip -CompressionLevel Optimal
    Write-Host ("Zip: {0} ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
}
