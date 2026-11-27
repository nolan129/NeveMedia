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

## Phản hồi vòng 2 của anh (2026-11-27) — đã sửa
- 'Xóa file khỏi máy' không chạy: nút bị tắt với bản tạm. Giờ bật cho mọi file còn trên đĩa (đã lưu/đã mở -> Thùng rác; bản tạm -> xóa qua cleanup, tôn trọng lease/clipboard); thêm nút 'Xóa file khỏi máy…' ở thanh dưới tác động lên các dòng đã tick.
- Ô chọn tất cả: chuyển thành ô kiểm ở đầu cột tên file (tick chọn hết, bỏ tick bỏ hết); bỏ nút 'Chọn tất cả trang này'.
- Công tắc viền: có ở Cài đặt > Quay màn hình và thêm ngay trên màn Quay.
- Tab Cài đặt dàn ngang phía trên.
- Tồn: NativeClipboardTests.ImmediateFileClipboardSurvivesPublisherProcessExit chập chờn (~1/3 lần, NullReferenceException) — test clipboard thật liên tiến trình, không liên quan thay đổi này; cần điều tra.

## Đợt C (2026-11-27)
- Đã có: đóng gói portable (packaging/Build-Portable.ps1 -> packaging/out/NeveMedia-portable-*.zip, 163 MB, self-contained x64), README portable, Docs/COMPATIBILITY.md (khung), Docs/ACCEPTANCE.md (55 tiêu chí: 11 đạt tự động, 2 thiếu test, 24 cần kiểm tay, 18 chưa áp dụng M1; 14 bước kiểm tay ưu tiên).
- Đã sửa: E2-F01 (hủy Start ngắt handshake đã Prepare); test clipboard chập chờn (nguyên nhân: nhiều tiến trình test cùng chạm clipboard hệ thống; không chạy test song song nhiều worker); 13 test vòng đời RecordingController.
- Test hiện tại: lõi 219, recorder 46, Windows 218, Desktop 99 checks + render; build 0 lỗi 0 cảnh báo.
- Tiếp: anh kiểm tay theo ACCEPTANCE.md (14 bước) + điền COMPATIBILITY.md; M2 (nén/cắt video màn 07, H.265, process audio, hiệu ứng click, player nâng cao); M3 AI; M4.
- Lưu ý vận hành: không chạy nhiều worker/tiến trình test cùng lúc khi test dùng clipboard thật.
