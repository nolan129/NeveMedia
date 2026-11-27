param([string]$Python = (Join-Path $PSScriptRoot '../../poc/PoC5-AI/venv/Scripts/python.exe'))
$ErrorActionPreference = 'Stop'
$previousEnvironment = @{}
foreach ($key in @('PYTHONDONTWRITEBYTECODE', 'PYTHONUTF8', 'HF_HUB_OFFLINE')) {
    $previousEnvironment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
}
Push-Location $PSScriptRoot
try {
    $env:PYTHONDONTWRITEBYTECODE = '1'
    $env:PYTHONUTF8 = '1'
    $env:HF_HUB_OFFLINE = '1'
    & $Python -B -m unittest discover -s tests -p 'test_*.py' -v
    if ($LASTEXITCODE -ne 0) { throw "AI unittest failed (exit $LASTEXITCODE)." }
} finally {
    foreach ($key in $previousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previousEnvironment[$key], 'Process')
    }
    Pop-Location
}
