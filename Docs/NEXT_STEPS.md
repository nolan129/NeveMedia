# NEXT_STEPS

1. Anh kiểm tay các mục trong PROJECT_STATE ("Chờ anh kiểm tay"), báo lỗi/lệch UI.
2. Claude sửa lỗi theo phản hồi (giao Codex việc lớn).
3. Đợt C: nghiệm thu ACC-01..18 + MED-01..08, compatibility matrix (Explorer + app chat anh dùng), đóng gói portable (self-contained x64), README người dùng.
4. Hoàn thiện màn 09 File gần đây (dữ liệu thật, lọc, Thùng rác khi xóa file thật), meter âm thanh native, AudioGap.
5. M2: màn 07 (nén/cắt/chuyển đổi), H.265, process audio, hiệu ứng click, player nâng cao. M3: AI (ADR-5).

## Phản hồi của anh sau M1 (2026-11-26 tối) — Claude đã tự làm trong lúc Codex hết credit
- Đã xong: quay vùng chọn ra toàn màn hình (worker dùng source.SourceRect).
- Đã xong: giảm độ trễ bắt đầu quay — Prepare/CancelPrepare (làm nóng worker + storage khi đếm ngược), warm-up thiết bị trong worker, thanh nổi hiện ngay 'Đang khởi động…'. Còn ~0,7-0,9s do thư viện (Record() -> status Recording: khởi tạo encoder/audio). Phương án nếu cần ~0: PrepareCapture ở worker gọi Record() rồi Pause ngay, StartCapture chỉ Resume (đổi lại có thể có vài frame tiền cuộn).
- Đã xong: viền khi quay (click-through, loại khỏi capture bằng WDA_EXCLUDEFROMCAPTURE; chưa có tùy chọn bật/tắt trong Cài đặt), chọn vùng kiểu chọn-trước/chỉnh-sau (8 tay nắm, di chuyển, phím mũi tên, nhập W/H/X/Y).
- Chưa làm: tùy chọn 'Hiện viền khi quay' trong Cài đặt; lưu vùng gần nhất qua lần mở lại app (mới nhớ trong phiên); test render overlay chỉnh vùng.
- Codex reset 23:17 +07:00 (đã đặt hẹn giờ): giao Codex rà soát/test, đợt C (nghiệm thu ACC/MED), màn 09 File gần đây.

## Đợt D (2026-11-26 23:19-00:xx, Codex sau reset)
- D1 xong: màn 09 File gần đây dữ liệu thật (tab/đếm/phân trang/tìm kiếm, Hết hạn, Missing, xóa khỏi danh sách, Thùng rác, ImportedReference). 39 test logic.
- D2 xong: công tắc 'Hiện viền khi quay', nhớ vùng quay qua lần mở lại app, test/render overlay, sửa lỗi overlay (hủy trước Show, Close lặp, DPI, kéo nhanh, ô số), viền dự phòng nằm ngoài vùng quay.
- D3 (rà soát chỉ-đọc) 6 phát hiện: Claude đã sửa 1-4 (RecordingController: Prepare chồng nhau/Start lỗi/hủy handshake; 'Xong' ở chọn vùng) và 6 (resize làm chẵn); 5 do D2 sửa. Chưa có test tự động cho vòng đời Prepare/Start (cần worker/Dispatcher giả) — việc cho đợt sau.
- Tồn: người kiểm tay: quay video không chứa viền, kéo nhanh/phím thật, đổi màn hình khác DPI, Thùng rác/Explorer của màn 09.
- Tiếp: đợt C nghiệm thu ACC/MED + compatibility matrix + đóng gói portable; M2 (nén/cắt, H.265, process audio).
