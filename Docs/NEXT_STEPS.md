# NEXT_STEPS

1. Anh kiểm tay các mục trong PROJECT_STATE ("Chờ anh kiểm tay"), báo lỗi/lệch UI.
2. Claude sửa lỗi theo phản hồi (giao Codex việc lớn).
3. Đợt C: nghiệm thu ACC-01..18 + MED-01..08, compatibility matrix (Explorer + app chat anh dùng), đóng gói portable (self-contained x64), README người dùng.
4. Hoàn thiện màn 09 File gần đây (dữ liệu thật, lọc, Thùng rác khi xóa file thật), meter âm thanh native, AudioGap.
5. M2: màn 07 (nén/cắt/chuyển đổi), H.265, process audio, hiệu ứng click, player nâng cao. M3: AI (ADR-5).

## Hoãn vì Codex hết credit (2026-11-26 21:58)
Phản hồi của anh sau M1 (3 mục), brief sẵn ở %TEMP%\delegate\nevemedia-dotC\c1.md, c2.md:
- Đã sửa: quay vùng chọn ra toàn màn hình (worker dùng source.SourceRect; commit d48df07).
- C2 (chưa làm): giảm độ trễ khởi động quay — Prepare/CancelPrepare thật (làm nóng khi đếm ngược), lệnh worker PrepareCapture; mục tiêu <=0,5s từ hết đếm ngược đến CaptureStarted.
- C1 (chưa làm): viền vùng đang quay (loại khỏi capture), chọn vùng trước rồi chỉnh/di chuyển mới quay, gọi Prepare khi đếm ngược, thanh nổi hiện ngay 'Đang khởi động…'.

- Codex reset lúc 23:17 +07:00 (2026-11-26, theo anh). Claude đang tự làm C1/C2 trước mốc; qua mốc giao Codex phần còn lại (kiểm tra review/test, mở rộng, đợt C).
