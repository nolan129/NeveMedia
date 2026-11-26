# PROJECT_STATE

Cập nhật: 2026-11-26 (cuối phiên)

## Đã xong
- Đặc tả v1.1, git, AGENTS.md, file trạng thái, khung solution .NET 10.
- M0 (PoC1-5) + ADR (DECISIONS.md). PoC ở `poc/`, ngoài sln. Anh đã kiểm tay 3 mục: đạt.
- M1 đợt A (Codex, bị ngắt giữa chừng vì hết credit, chưa có báo cáo cuối; Claude đã build/test phần ghi được):
  - A1 Domain+Storage: build sạch, 167 test (sau khi sửa 1 test sai fixture: pass; chạy cả bộ mất ~3m38s - cần tìm test chậm).
  - A2 Recorder worker + IPC: contracts/, Infrastructure.Media, Recorder.Tests 36 pass. Program.cs worker: chưa kiểm capture thật; chưa chạy thật ngoài sandbox.
  - A3 UI 01-04: src/Desktop build 0 lỗi, 6 warning; chưa kiểm GUI bằng mắt; Desktop chưa nối Infrastructure (đã gỡ ProjectReference tạm, còn dùng service giả).

## Bị chặn
- Codex hết credit workspace (không có mốc reset; cần chủ workspace nạp). Xem ghi chú trong ~/.claude/codex-delegation-notes.md.

## Chưa làm
- Tích hợp A1+A2+A3 (nối lại ProjectReference Desktop), chạy worker capture thật, Đợt B (Share manager, Player, màn 05-09, tray/hotkey kiểm), Đợt C nghiệm thu.
