#requires -Version 7
<#
  Writes the names, licenses and license texts of every crate linked into NeveMediaPlayer.exe (called by Build-Installer.ps1).
  -Metadata: parsed output of "cargo metadata --filter-platform x86_64-pc-windows-msvc". Build-time and test-only crates are left out.
#>
param([Parameter(Mandatory)][hashtable]$Metadata, [Parameter(Mandatory)][string]$OutputPath)
$ErrorActionPreference = 'Stop'
$packages = @{}; foreach ($p in $Metadata.packages) { $packages[$p.id] = $p }
$nodes = @{}; foreach ($n in $Metadata.resolve.nodes) { $nodes[$n.id] = $n }
$seen = [System.Collections.Generic.HashSet[string]]::new()
$queue = [System.Collections.Generic.Queue[string]]::new()
$queue.Enqueue(($Metadata.packages | Where-Object name -eq 'nm-app').id)
while ($queue.Count) {
    $id = $queue.Dequeue()
    if (-not $seen.Add($id)) { continue }
    foreach ($dep in $nodes[$id].deps) {
        if ($dep.dep_kinds | Where-Object { $null -eq $_.kind }) { $queue.Enqueue($dep.pkg) }   # kind null = normal dependency
    }
}
$crates = $seen | ForEach-Object { $packages[$_] } | Where-Object { $_.source } | Sort-Object name, version
if ($crates.Count -lt 20) { throw "Only $($crates.Count) crates found: cargo metadata was not understood." }
$text = [System.Text.StringBuilder]::new()
[void]$text.AppendLine("Rust libraries in NeveMediaPlayer.exe ($($crates.Count) crates)").AppendLine()
$bodies = [ordered]@{}
foreach ($crate in $crates) {
    $license = if ($crate.license) { $crate.license } else { 'see license file' }
    [void]$text.AppendLine("$($crate.name) $($crate.version) - $license - $($crate.repository)")
    $folder = Split-Path -Parent $crate.manifest_path
    foreach ($item in Get-ChildItem -LiteralPath $folder -File | Where-Object Name -match '^(LICEN[SC]E|COPYING|NOTICE|UNLICENSE)') {
        $body = (Get-Content -LiteralPath $item.FullName -Raw)
        if (-not $body) { continue }
        $body = $body.Replace("`r`n", "`n").Trim()
        if (-not $bodies.Contains($body)) { $bodies[$body] = [System.Collections.Generic.List[string]]::new() }
        $bodies[$body].Add("$($crate.name) $($crate.version)")
    }
}
foreach ($entry in $bodies.GetEnumerator()) {
    [void]$text.AppendLine().AppendLine('=' * 100).AppendLine(($entry.Value | Select-Object -Unique) -join ', ').AppendLine('-' * 100).AppendLine($entry.Key)
}
New-Item -ItemType Directory -Force (Split-Path -Parent $OutputPath) | Out-Null
[System.IO.File]::WriteAllText($OutputPath, $text.ToString())
Write-Host "Rust notices: $($crates.Count) crates, $($bodies.Count) license texts"
