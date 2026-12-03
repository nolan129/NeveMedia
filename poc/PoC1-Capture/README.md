# PoC1-Capture — KHÔNG ĐẠT M0 trong môi trường hiện tại; DỪNG tại WGC

2026-11-26: console worker đã build/load được; chưa có bản quay. Chưa đủ bằng chứng chọn hoặc loại ScreenRecorderLib làm backend sản phẩm.

- Môi trường: Windows 10.0.26300, SDK 10.0.404, runtime 10.0.15 x64; ScreenRecorderLib 7.0.1 (MIT). Không restore/thêm package trong phiên tiếp tục.
- File: `Program.cs` (CLI/capture/diagnostics), `PoC1-Capture.csproj` (thêm `Platform=x64` theo package targets), `.gitignore` (bỏ qua output/cache), README này.
- Build từ thư mục PoC: `$env:DOTNET_CLI_HOME="$PWD/.dotnet"`; `dotnet build PoC1-Capture.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/ -v:minimal` → PASS, 0 warnings/errors; lần cuối 1,20 s. Override package root trỏ đúng cache người dùng đã restore.
- Đặt `$worker='./bin/x64/Debug/net10.0-windows/win-x64/PoC1-Capture.exe'`; `& $worker --inspect`, `--list`, `--help` → PASS; native/mixed-mode assembly load được trên net10, không cần fallback net8.
- `& $worker --diagnose` → chẩn đoán hoàn tất (exit 0): COM/WinRT khởi tạo được; factory activation và mở input desktop thành công; **`GraphicsCaptureSession.IsSupported()` trả HRESULT `0x80070424`**: “The specified service does not exist as an installed service.” Đây không phải lỗi load .NET.
- `& $worker --out out/main-10s.mp4 --seconds 10` → FAIL exit 1; thử lại sau explicit `RoInitialize` bằng `--out out/main-winrt-10s.mp4` → FAIL exit 1. Đã cấu hình H.264 3 Mbps/30 FPS, system audio + mic mặc định, border-off.
- `& $worker --out out/main-border-noaudio.mp4 --seconds 10 --border --no-audio` → FAIL exit 1, cùng lỗi; không phải chỉ lỗi audio hoặc tắt viền. Cả ba lần đều chưa vào trạng thái Recording.
- Thông báo thư viện: `Windows Graphics Capture requires Windows 10 version 1903 or greater. : Unspecified error`; không suy ra Windows quá cũ: [upstream kiểm tra WGC và gộp các lỗi thành false](https://github.com/sskodje/ScreenRecorderLib/blob/master/ScreenRecorderLibNative/WindowsGraphicsCapture.util.h).
- Số đo: từ log config đến callback lỗi 23,098 ms (audio+mic sau WinRT init), 25,086 ms (border-on/no-audio); 0 file MP4; duration/codec/working set khi Recording không có số đo.
- Nguồn đã liệt kê: 2 màn hình, 4 loopback devices, 2 mic, 0 cửa sổ; mặc định `PA248QV (NVIDIA High Definition Audio)` và `Microphone (Usb Audio Device)`. Liệt kê thiết bị chưa chứng minh thu được tiếng.
- (1) 10 s H.264/AAC MP4: FAIL ở khởi tạo WGC; `ffprobe -version`/`ffmpeg -version` trong PATH cũng bị Access denied khi launch; không có media để probe bằng cách khác.
- (2) Pause/resume: BLOCKED, chưa chạy pause/resume vì chưa ghi được. CLI sẵn: `& $worker --out out/pause.mp4 --seconds 10 --pause-at 5 --pause-seconds 3`; kỳ vọng media khoảng 10 s, thời gian thực khoảng 13 s, chưa đo.
- (3) fMP4/kill/recovery/remux: BLOCKED, chưa chạy và không có fragment. CLI sẵn `--fragmented`; không kill process đã thất bại trước Recording rồi gọi đó là thử recovery.
- (4) API rectangle/window/border-off có trong assembly; CLI `--rect 100,100,640,360` hoặc `--window HWND` (thay bằng handle thật từ `--list`), mặc định `IsBorderRequired=false`; vùng/cửa sổ/border-off thực tế chưa nghiệm thu. Không có window handle khả dụng trong phiên.
- (5) Process riêng/CLI: PASS khởi chạy nhiều PID độc lập từ shell; đo working set mỗi 250 ms đã có trong code nhưng chưa tới Recording nên RAM capture là BLOCKED.
- (6) API khảo sát bằng reflection có `ProcessAudioSource` và PCM preview theo nguồn (`OnAudioPacketRecorded`, `Data`, `Sources`); **không được ghi chúng là tính năng thư viện thiếu**. Chưa chạy thử delivery/isolation/định dạng PCM.
- Thiếu so với contract AI: `AudioDataRecordedEventArgs`/`AudioPacketData`/`AudioPacketSource` không expose PTS, time base hay sample count; API Recorder đã khảo sát không có setter PTS/inject frame. Timestamp video chỉ đọc được. Cần adapter/fork hoặc pipeline khác để bảo đảm clock mapping và PCM đúng timeline.
- Chưa chứng minh drift/resampling, queue/backpressure AI, chọn chính xác NVENC, chu kỳ keyframe/fragment, recovery; app vẫn cần quản lý session/artifact, remux/faststart và probe như đặc tả. Không coi cờ hardware=true là bằng chứng NVENC.
- Bằng chứng: [build](out/build-net10-final.log), [API](out/api-final.txt), [devices](out/devices-final.jsonl), [WGC HRESULT](out/diagnose-final.jsonl), [capture](out/main-winrt-10s.jsonl), [control](out/main-border-noaudio.jsonl), [summary](out/result-summary.json), [tool limits](out/tool-limitations.txt); `out/` bị gitignore.
- Lịch sử: lượt đầu restore bị NU1301 sau 7,444 s/5 retries ([log](out/restore.log)); người dùng đã restore ngoài sandbox. Lỗi hiện tại đã chuyển sang WGC; chưa xác định thiếu service ở OS hay khác biệt môi trường/token sandbox. Không đổi service, nâng quyền hay đổi backend để vượt chặn.
- ADR: giữ D3 chờ nghiệm thu; ghi net10 x64 load/build PASS, capture gate FAIL/BLOCKED. Xác minh WGC/HRESULT trong phiên desktop người dùng trước khi quyết định C++; tiếp tục đủ capture/pause/recovery/RAM và giải quyết thiếu metadata PCM. Không sửa solution, `src/`, `Docs/` hoặc commit.

## Kết quả chạy ngoài sandbox (Claude, 2026-11-26, máy tham chiếu, phiên desktop thật)
Lỗi WGC 0x80070424 ở trên là do **sandbox của Codex**, không phải OS: ngoài sandbox `--diagnose` cho `wgc-supported=true`.
- Quay 10s 1920x1200 (system audio + mic): MP4 hợp lệ, H.264 + AAC (ffprobe). PASS.
- Pause 3s giữa chừng (--pause-at 5): duration media 10,29s trong khi thời gian thực ~13s => khoảng Pause bị loại. PASS.
- RAM worker khi quay: working set trung bình ~137-148 MB, max ~151 MB. PASS (mục tiêu <700 MiB UI+worker).
- Fragmented MP4 + kill process lúc đang quay: file đọc được, 7,1s dữ liệu. MP4 thường + kill: "moov atom not found" (mất hết). => fMP4 là bắt buộc cho recovery. PASS.
- Chậm bất thường: trạng thái Finishing mất ~8-12s cho clip 10s (cần điều tra: flush/finalize hay do ScreenRecorderLib).
- Frame rate trung bình ~26 fps (VFR) với cấu hình 30 fps; cần đo kỹ hơn (deadline miss) ở M1.
- Còn thiếu: PTS/time base/sample count trong callback PCM => cần adapter để nuôi AI; process loopback có API nhưng chưa thử.
