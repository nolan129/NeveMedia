#requires -Version 7
<#
  Creates the optional AI runtime (Python venv + faster-whisper/CTranslate2 + jinja2 + CUDA wheels, ~2.3 GB) in
  %LOCALAPPDATA%\NeveMedia\Runtimes\ai. Nothing here runs at app start; run it once when you want subtitles.
  Needs Python 3.12 (py -3.12) and internet. Models are installed separately from Settings > Model & Tai nguyen.
#>
param([string]$Python = 'py', [string[]]$PythonArgs = @('-3.12'))
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:LOCALAPPDATA 'NeveMedia\Runtimes\ai'
if (Test-Path (Join-Path $target 'Scripts\python.exe')) { Write-Host "Runtime already exists: $target"; exit 0 }
New-Item -ItemType Directory -Force $target | Out-Null
& $Python @PythonArgs -m venv $target
if ($LASTEXITCODE) { throw 'Cannot create venv (is Python 3.12 installed?)' }
$py = Join-Path $target 'Scripts\python.exe'
& $py -m pip install --upgrade pip
& $py -m pip install -r (Join-Path $PSScriptRoot 'requirements.txt')
if ($LASTEXITCODE) { throw 'pip install failed' }
& $py -c "import faster_whisper, ctranslate2, jinja2; print('OK ctranslate2', ctranslate2.__version__)"
Write-Host "AI runtime ready: $target"
