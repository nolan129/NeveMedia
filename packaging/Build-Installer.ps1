#requires -Version 7
<#
  Builds the NeveMedia Windows installer (self-contained win-x64; no .NET runtime needed on the target PC).

  Output (default): packaging/out/NeveMedia-Setup-<version>.exe   (staging folder: packaging/out/staging)

  What goes into the installer:
    - Desktop publish (self-contained, incl. NAudio.Wasapi and the x64 Tesseract/Leptonica OCR DLLs; tessdata is NOT bundled).
    - NeveMediaPlayer.exe (Rust video player from rust/, built with cargo) + licenses\rust-crates.txt.
    - Recorder\ (self-contained Recorder worker) + libmpv-2.dll from poc/PoC2-Mpv/deps.
    - Tools\ffmpeg.exe + Tools\ffprobe.exe (-FfmpegSource <dir>, e.g. the bin\ of a gyan.dev "essentials" build; else PATH/WinGet).
    - workers\ai\ Python sources only (the Python runtime and AI models are created/downloaded on demand, never bundled).
    - LICENSE, README.md, THIRD_PARTY_NOTICES.md.
  The installer lets the user pick the install folder (see packaging/installer/NeveMedia.iss).

  Requirements: .NET 10 SDK, Rust (stable, MSVC toolchain), Inno Setup 6.5+ (ISCC.exe; searched in -IsccPath, PATH, %LOCALAPPDATA%\Programs and Program Files).
  Uses --artifacts-path so it never fights with a running IDE/test build over src/**/bin|obj.
  Packaging notes: packaging/README-build.md
#>
param(
    # Defaults to <Version> from Directory.Build.props (the single source of truth the updater compares against).
    [string]$Version,
    # Where the staging folder and the setup exe are written.
    [string]$OutDir,
    # Folder containing ffmpeg.exe + ffprobe.exe.
    [string]$FfmpegSource,
    [string]$IsccPath,
    # Build and verify the staging folder only (no installer).
    [switch]$SkipInstaller
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Version) {
    $props = [xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)
    $Version = [string]($props.Project.PropertyGroup.Version | Select-Object -First 1)
    if (-not $Version) { throw 'Version not found in Directory.Build.props; pass -Version.' }
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must be x.y.z (got '$Version')." }
if (-not $OutDir) { $OutDir = Join-Path $PSScriptRoot 'out' }
$out = $OutDir
$app = Join-Path $out 'staging'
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

Write-Host "== Version $Version"
Write-Host '== Publish Desktop (self-contained win-x64)'
dotnet publish "$root/src/Desktop/NeveMedia.Desktop.csproj" -c Release -r win-x64 --self-contained true `
    --artifacts-path "$art/desktop" -o $app -p:DebugType=none -p:DebugSymbols=false -p:SkipRecorderWorkerCopy=true -p:PublishReadyToRun=true -p:Version=$Version
if ($LASTEXITCODE) { throw 'Desktop publish failed' }

Write-Host '== Publish Recorder worker (self-contained, next to the app in Recorder\)'
dotnet publish "$root/src/Recorder.Worker/NeveMedia.Recorder.Worker.csproj" -c Release -r win-x64 --self-contained true `
    -p:Platform=x64 --artifacts-path "$art/worker" -o (Join-Path $app 'Recorder') -p:DebugType=none -p:DebugSymbols=false -p:Version=$Version
if ($LASTEXITCODE) { throw 'Worker publish failed' }

Write-Host '== Build the Rust player'
$cargo = (Get-Command cargo -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
if (-not $cargo) { $cargo = Join-Path $env:USERPROFILE '.cargo\bin\cargo.exe' }
if (-not (Test-Path -LiteralPath $cargo)) { throw 'cargo not found. Install Rust (winget install Rustlang.Rustup).' }
$rust = Join-Path $root 'rust'
$rustTarget = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $art 'rust' }
$rustVersion = [regex]::Match((Get-Content -LiteralPath (Join-Path $rust 'Cargo.toml') -Raw), '(?m)^version\s*=\s*"([^"]+)"').Groups[1].Value
if ($rustVersion -ne $Version) { throw "rust/Cargo.toml has version $rustVersion, expected $Version." }
Push-Location $rust   # cargo reads the toolchain and lock file from here
try {
    & $cargo build --release --locked -p nm-app --target-dir $rustTarget
    if ($LASTEXITCODE) { throw 'Rust player build failed' }
    $metadata = & $cargo metadata --format-version 1 --locked --filter-platform x86_64-pc-windows-msvc | ConvertFrom-Json -AsHashtable
    if ($LASTEXITCODE) { throw 'cargo metadata failed' }
} finally { Pop-Location }
Copy-Item -LiteralPath (Join-Path $rustTarget 'release/NeveMediaPlayer.exe') $app -Force
& (Join-Path $PSScriptRoot 'Write-RustNotices.ps1') -Metadata $metadata -OutputPath (Join-Path $app 'licenses\rust-crates.txt')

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
        if (Test-Path -LiteralPath $candidate) { $mpv = $candidate; Write-Host "libmpv source: $mpv (main checkout)" }
    }
}
if (-not (Test-Path (Join-Path $app 'libmpv-2.dll'))) {
    if (Test-Path -LiteralPath $mpv) { Copy-Item -LiteralPath $mpv $app } else { Write-Warning 'libmpv-2.dll missing: the player will not work (see Player README).' }
}

# ffmpeg/ffprobe for compress / cut / convert / subtitle burn-in (GPL build; see THIRD_PARTY_NOTICES.md).
$tools = Join-Path $app 'Tools'
New-Item -ItemType Directory -Force $tools | Out-Null
$ffmpegCopied = $false
if ($FfmpegSource) {
    $sourceDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($FfmpegSource)
    $srcFfmpeg = Join-Path $sourceDir 'ffmpeg.exe'
    $srcFfprobe = Join-Path $sourceDir 'ffprobe.exe'
    if (-not (Test-Path -LiteralPath $sourceDir -PathType Container)) {
        throw "-FfmpegSource not found: $sourceDir. Refusing to fall back to a different ffmpeg build; fix the path or omit -FfmpegSource."
    } elseif (-not (Test-Path -LiteralPath $srcFfmpeg) -or -not (Test-Path -LiteralPath $srcFfprobe)) {
        throw "-FfmpegSource needs both ffmpeg.exe and ffprobe.exe: $sourceDir. Refusing to fall back to a different ffmpeg build."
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
        if ($found -and (Test-Path -LiteralPath $found)) { Copy-Item -LiteralPath $found $tools -Force }
        else { Write-Warning "$name not found: compress/cut/subtitles will be unavailable in this package." }
    }
}

# AI worker (Python sources only; the heavy runtime is created later by workers\ai\Install-AiRuntime.ps1).
$ai = Join-Path $app 'workers\ai'
New-Item -ItemType Directory -Force $ai | Out-Null
Copy-Item (Join-Path $root 'workers\ai\neve_ai') $ai -Recurse -Force
Copy-Item (Join-Path $root 'workers\ai\Install-AiRuntime.ps1') $ai -Force
Copy-Item (Join-Path $root 'workers\ai\README.md') $ai -Force
Get-ChildItem (Join-Path $root 'workers\ai') -Filter 'requirements*.txt' -File | ForEach-Object { Copy-Item $_.FullName $ai -Force }
Get-ChildItem $ai -Recurse -Directory -Filter '__pycache__' | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
foreach ($doc in 'LICENSE', 'README.md', 'THIRD_PARTY_NOTICES.md') { Copy-Item (Join-Path $root $doc) $app -Force }

Write-Host '== Verify required package contents'
$missing = [System.Collections.Generic.List[string]]::new()
$requiredChecked = 0
function Require-PackageItem([string]$relative, [string]$why) {
    $script:requiredChecked++
    if (-not (Test-Path -LiteralPath (Join-Path $app $relative))) { $missing.Add("$relative  ($why)") }
}
Require-PackageItem 'NeveMedia.Desktop.exe' 'app entry point'
Require-PackageItem 'NeveMediaPlayer.exe' 'video player'
Require-PackageItem 'licenses\rust-crates.txt' 'licenses of the Rust libraries in the player'
Require-PackageItem 'LICENSE' 'MIT license'
Require-PackageItem 'THIRD_PARTY_NOTICES.md' 'third-party notices (GPL components)'
Require-PackageItem 'README.md' 'readme'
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
Require-PackageItem 'workers\ai\neve_ai\glossary.py' 'glossary support'
$requiredChecked++
if (-not (Get-ChildItem $ai -Filter 'requirements*.txt' -File -ErrorAction SilentlyContinue)) {
    $missing.Add('workers\ai\requirements*.txt  (python packages incl. jinja2 for Qwen)')
}
$requiredChecked++
if (-not (Select-String -Path (Join-Path $ai 'requirements*.txt') -Pattern '^jinja2' -Quiet -ErrorAction SilentlyContinue)) {
    $missing.Add('workers\ai\requirements*.txt has no jinja2 entry  (Qwen translation fails at runtime)')
}
# The installer must never carry secrets, models or the Python runtime.
foreach ($pattern in '*.pem', '*.key', '*.pfx', '*.traineddata', '*.safetensors', 'model.bin', '*.pyc') {
    $hit = Get-ChildItem $app -Recurse -Force -Filter $pattern -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($hit) { $missing.Add("forbidden file in package: $($hit.FullName.Substring($app.Length))") }
}
if ($missing.Count) {
    Write-Host 'Package verification FAILED. Problems:' -ForegroundColor Red
    $missing | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}
Write-Host ("Package verification passed: {0} required checks present." -f $requiredChecked)
$size = (Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Staging folder: {0} ({1:N0} MB)" -f $app, ($size / 1MB))
if ($SkipInstaller) { return }

$iscc = $IsccPath
if (-not $iscc) {
    $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
}
if (-not $iscc) {
    foreach ($candidate in "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") {
        if (Test-Path -LiteralPath $candidate) { $iscc = $candidate; break }
    }
}
if (-not $iscc -or -not (Test-Path -LiteralPath $iscc)) { throw 'Inno Setup 6 (ISCC.exe) not found. Install it (winget install JRSoftware.InnoSetup) or pass -IsccPath.' }
Write-Host "== Compile installer with $iscc"
$setup = Join-Path $out "NeveMedia-Setup-$Version.exe"
if (Test-Path $setup) { Remove-Item $setup -Force }
& $iscc "/DAppVersion=$Version" "/DSourceDir=$app" "/DOutputDir=$out" "/DRepoRoot=$root" (Join-Path $PSScriptRoot 'installer\NeveMedia.iss')
if ($LASTEXITCODE) { throw "ISCC failed with exit code $LASTEXITCODE" }
if (-not (Test-Path -LiteralPath $setup)) { throw "Installer was not produced: $setup" }
Write-Host ("Installer: {0} ({1:N0} MB)" -f $setup, ((Get-Item $setup).Length / 1MB))
Write-Host ("SHA-256: " + (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant())
