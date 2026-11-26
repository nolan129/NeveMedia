# PROJECT_STATE

Cập nhật: 2026-11-26 (cuối phiên)

## Đã xong
- Đặc tả v1.1, git, AGENTS.md, file trạng thái, khung solution .NET 10.
- M0 (PoC1-5) + ADR. Anh đã kiểm tay PoC2/3/4: đạt.
- M1 đợt A hoàn chỉnh (Codex A1/A2/A3, Claude đã tự build/test): Domain+Storage 188 test pass (~25s); Recorder worker+IPC 46 test pass; UI màn 01-04 (controller là fake, 102 check STA pass theo báo cáo Codex).
- Capture thật qua RecorderProcessHost (poc/RecorderDriver, ngoài sln): quay 10s + pause 3s -> MP4 10,07s H.264+AAC, 1152x720 (giữ tỉ lệ, không upscale), finalize+remux faststart ~0,4s (poc cũ 8-12s: đã cải thiện). Audio meter chưa có (audioPeak null).
- Desktop đã nối lại ProjectReference sang Application/Infrastructure.*.

## Chưa làm
- Controller thật cho Desktop (IRecordingController/ISharingController/ICaptureSourceProvider) dùng RecorderProcessHost + Storage.
- Đợt B: Share manager (Clipboard/Save/Drag/TTL/cleanup chạy nền), Player (libmpv), màn 05-09, tray/hotkey kiểm tay.
- Đợt C: nghiệm thu ACC/MED, đóng gói portable. Tồn: meter âm thanh, AudioGap, kiểm DPI/đa màn hình, kiểm GUI A3 bằng mắt.
