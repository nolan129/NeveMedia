param([string]$ExistingFile, [string]$FfmpegPath = 'ffmpeg')
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$clip = Join-Path $out 'sample-1080p.mp4'
if ($ExistingFile) {
    $clip = (Resolve-Path -LiteralPath $ExistingFile).Path
} else {
    if (Test-Path -LiteralPath $clip) { throw 'Sample exists; do not overwrite.' }
    & $FfmpegPath -hide_banner -nostdin -n -f lavfi -i 'testsrc2=size=1920x1080:rate=30' -f lavfi -i 'sine=frequency=440:sample_rate=48000' -f lavfi -i 'sine=frequency=880:sample_rate=48000' -t 45 -map 0:v -map 1:a -map 2:a -c:v libx264 -preset ultrafast -crf 26 -pix_fmt yuv420p -c:a aac -b:a 96k -metadata:s:a:0 language=eng -metadata:s:a:0 title=Tone440 -metadata:s:a:1 language=vie -metadata:s:a:1 title=Tone880 -movflags +faststart $clip
    if ($LASTEXITCODE -ne 0) { throw "FFmpeg failed: $LASTEXITCODE" }
}
$srt = Join-Path $out 'sample.srt'
if (Test-Path -LiteralPath $srt) { throw 'SRT exists; do not overwrite.' }
@'
1
00:00:00,000 --> 00:00:44,000
SRT: Xin chào — phụ đề tiếng Việt (trắng).
'@ | Set-Content -LiteralPath $srt -Encoding utf8
[pscustomobject]@{ Video = $clip; Subtitle = $srt }
