# PoC2 — libmpv / WPF .NET 10 x64

2026-11-26: **build offline PASS; bản cuối run-03 PASS 16 kiểm tra runtime; visual/DPI cần người kiểm**.
Không dùng NuGet package, không thêm vào solution. P/Invoke Cdecl/UTF-8 tự viết theo `deps/include/mpv/client.h`; `SafeHandle` gọi `mpv_terminate_destroy` trước khi hủy HWND. Controls WPF nằm ở hàng riêng ngoài `HwndHost`; ASS/SRT do mpv render.

## Dependency và nguồn

- [shinchiro releases](https://github.com/shinchiro/mpv-winbuild-cmake/releases), build `20261111 git-bcde6b93cc`; runtime báo `mpv v0.42.0-38-gbcde6b93c`.
- Archive `mpv-dev-x86_64-20261111-git-bcde6b93cc.7z`: SHA-256 `273C079B11EA5575822F972756F4C9A71149A5C10130353ABEB8586738938452` — đã kiểm tra khớp.
- `deps/libmpv-2.dll`: 121789952 bytes, SHA-256 `88504EE5560942A955405E99DFB5971368E4CF851321F36565BF2A667271DB1B`; PE machine `0x8664`.
- DLL do chủ dự án tải ngoài sandbox. Post-build copy vào output đã kiểm tra cùng hash; `deps/`, `bin/`, `obj/`, `out/` đều ignore. Không commit binary.

Script tải để tái hiện ngoài sandbox (không chạy trong phiên này): lấy URL đúng asset ở trang release trên, dùng PowerShell + 7-Zip có sẵn. Dừng nếu hash sai; không ghi đè DLL hiện hữu.

```powershell
$ErrorActionPreference = 'Stop'
Set-Location poc/PoC2-Mpv
New-Item -ItemType Directory -Force deps | Out-Null
$archive = 'deps/mpv-dev-x86_64-20261111-git-bcde6b93cc.7z'
if (Test-Path $archive) { throw 'Archive đã tồn tại; dùng bản có sẵn và kiểm hash.' }
$url = Read-Host 'URL asset mpv-dev-x86_64-20261111-git-bcde6b93cc.7z từ shinchiro releases'
Invoke-WebRequest $url -OutFile $archive
if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne '273C079B11EA5575822F972756F4C9A71149A5C10130353ABEB8586738938452') { throw 'Sai hash' }
& 'C:/Program Files/7-Zip/7z.exe' x $archive '-odeps' -aos
if ($LASTEXITCODE -ne 0) { throw 'Giải nén thất bại' }
Get-FileHash deps/libmpv-2.dll -Algorithm SHA256
```

## Chạy (từ root repo)

```powershell
dotnet build poc/PoC2-Mpv/PoC2-Mpv.csproj
$video = 'C:/Users/<user>/Videos/2026-10-01 22-32-34.mp4'
# Chỉ chạy khi out/sample.srt chưa tồn tại; không sửa/copy file gốc tại bước này.
# ./poc/PoC2-Mpv/Make-Sample.ps1 -ExistingFile $video
# Máy có FFmpeg hoạt động: ./poc/PoC2-Mpv/Make-Sample.ps1 tạo clip 1080p30/2 audio + SRT.
dotnet poc/PoC2-Mpv/bin/Debug/net10.0-windows/PoC2-Mpv.dll $video
# Dùng thư mục evidence mới mỗi lần.
dotnet poc/PoC2-Mpv/bin/Debug/net10.0-windows/PoC2-Mpv.dll --smoke $video poc/PoC2-Mpv/out/sample.srt poc/PoC2-Mpv/out/my-run
```

`NuGet.Config` clear package sources; chỉ dùng reference packs SDK đã cài. Có thể dùng `dotnet build ... --no-restore` sau restore offline lần đầu.
Smoke test tự copy MP4 vào file tên GUID trong thư mục evidence, rồi chỉ đổi tên/xóa bản sao này sau dispose. Cần dung lượng trống bằng kích thước clip; file lớn có thể mất vài phút copy. Nếu test thất bại, bản sao được giữ trong thư mục run để chẩn đoán. JSON/log có thể chứa đường dẫn local.

## Kết quả thực

Lệnh đã chạy: `dotnet build ... --configfile poc/PoC2-Mpv/NuGet.Config -v minimal`, `dotnet build ... --no-restore -v minimal`, và `dotnet build ... -v minimal`: **PASS, 0 warning / 0 error**. Restore offline 84–106 ms. Runtime `.NET 10.0.15`, SDK `10.0.404`, Windows build `26300`, x64.
`Make-Sample.ps1` qua FFmpeg WinGet **FAIL**: shortcut không chạy được, thư mục executable đích bị từ chối truy cập. Không tải thêm phần mềm hoặc đổi ACL. Đã dùng `Make-Sample.ps1 -ExistingFile 'C:/Users/<user>/Videos/2026-10-01 22-32-34.mp4'` **PASS** để tạo SRT; sau đó chạy `--smoke` trên MP4 này.
Fixture thực: MP4 H.264 1920×1080, 59.940060 fps, 2773333973 bytes, một audio track; file gốc giữ nguyên. GPU log: RTX 2060, `d3d11va`; audio `wasapi`; DPI quan sát `96`.

| Mục | Kết quả tự động / giới hạn |
| --- | --- |
| HwndHost + playback/time-pos | PASS: child có đúng parent WPF, VO configured, time-pos tiến khi play |
| Pause / seek / volume | PASS: pause drift 0 s; seek absolute tới 8 s; volume readback 37 |
| Speed 0.5/0.75/1/1.25/1.5/2x | PASS run-03: đợi time-pos tiến sau resume/đổi speed rồi đo trong khoảng 1 s mỗi mức, sai số cho phép 0.25 s; số liệu trong JSON |
| Resize / fullscreen / Esc | PASS hình học: video không chồng controls; WPF routed Esc khôi phục viền. Cần người kiểm hiển thị và phím thật khi focus ở video |
| DPI | Manifest PerMonitorV2; chỉ đo 96 DPI. Kéo sang monitor DPI khác: cần người kiểm |
| SRT `sub-add` | PASS lệnh trả success, track xuất hiện, `sub-text` trả cue tiếng Việt. Hiển thị: cần người kiểm |
| ASS `osd-overlay` | PASS lệnh add/update/remove hai cue động. Hiển thị: cần người kiểm |
| Audio/subtitle selection | PASS `aid` no→1; `sid` no→1. Chưa kiểm audio 1→2 hoặc subtitle 1→2 vì fixture chỉ có một track mỗi loại |
| Dispose / handle file | PASS: sau dispose mở exclusive ReadWrite/FileShare.None, rename rồi delete bản sao MP4 thành công |
| RAM 1080p | Run-03: 12 mẫu, 1 mẫu/s sau warm-up 3 s; min **320.89**, median **321.02**, max **388.67 MiB**; time-pos 12.91→24.97 s, dropped frame counter 1 (tích lũy phiên, không chỉ đoạn đo RAM) |

Evidence bản cuối: [run-03.json](evidence/run-03.json), [runtime-summary-run-03.txt](evidence/runtime-summary-run-03.txt); smoke exit code **0**. Log đầy đủ tại `out/run-03/mpv.log` (ignore); bản sao MP4 của run-03 đã được rename/delete thành công. Working set là toàn process WPF + libmpv, không gồm VRAM; mẫu ngắn, không kết luận soak/ổn định dài hạn hoặc audio nghe đúng.
Lịch sử: [run-01 PASS](evidence/run-01.json), median 313.85 MiB; [run-02 FAIL](evidence/run-02.json), tốc độ 0.5x chưa tiến trong cửa sổ đo 1 s ngay sau pause/seek. Bản cuối thêm điều kiện chờ playback tiến trước khi đo, không nới tolerance; run-03 PASS. Run-02 chưa đến bước đo RAM/dispose-rename, bản sao test còn trong `out/run-02/` để chẩn đoán.

## Cần người kiểm (mỗi mục hai bước)

- Video/SRT/ASS: mở app và MP4; Load SRT `out/sample.srt`, seek tới 2 s.
  Nhấn Live cue, sửa text rồi nhấn lại; xác nhận SRT trắng và cue vàng hiển thị/cập nhật, cue vàng tự hết sau 4 s; lưu ảnh nếu cần nghiệm thu.
- Resize/fullscreen: đổi kích thước nhỏ/lớn, nhấn F11 hoặc nút Fullscreen; thử click video rồi nhấn Esc.
  Xác nhận hình không lỗi, controls vẫn thấy/bấm được, Esc khôi phục cửa sổ; JSON chỉ chứng minh hình học và routed event.
- DPI: nếu có hai monitor scale khác nhau, kéo app đang phát qua lại và vào/thoát fullscreen trên từng màn.
  Quan sát số DPI ở status thay đổi, video/controls đúng kích thước, không crop/che; nếu chỉ có một DPI thì ghi chưa kiểm.

## Khuyến nghị ADR

P/Invoke nhỏ + HwndHost/controls tách vùng là ứng viên khả thi: build offline, playback D3D11VA, API phụ đề và giải phóng file đã có bằng chứng runtime. Giữ quyết định ở trạng thái **chấp nhận có điều kiện**, chờ visual QA và chuyển DPI khác; bổ sung fixture nhiều audio/subtitle track và soak trước khi coi hoàn tất M0. Không dùng kết quả ASS trả success để khẳng định đã nhìn thấy phụ đề. Không sửa `src/`, `Docs/`, solution hoặc PoC khác; không commit.
