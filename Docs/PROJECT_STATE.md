# PROJECT_STATE

Cập nhật: 2026-11-27 00:xx (sau đợt D)

## Đã xong
- Đặc tả v1.1, git, AGENTS.md, file trạng thái, khung solution .NET 10. M0 (PoC1-5) + ADR; anh đã kiểm tay PoC2/3/4: đạt.
- M1 đợt A + B + tích hợp (Codex làm, Claude tự build/test): solution build 0 lỗi 0 cảnh báo; test: lõi 214, recorder 46, Windows 110 (gồm 4 clipboard thật), Desktop 54 logic + 102 render checks.
- Ứng dụng NeveMedia.Desktop chạy thật: khởi động ổn (~183 MB), tạo %LOCALAPPDATA%\NeveMedia\metadata.sqlite; worker quay + libmpv được copy cạnh exe.
- Đã có: ghi hình thật qua worker (đo riêng: quay 10s + pause -> MP4 H.264/AAC, finalize ~0,4s), Copy/Save/Copy+Save/kéo/giữ thêm/xóa/dọn nền, Player libmpv (màn 05 + preview màn 04), màn Cài đặt nối thật, SYS-05, single instance + mở file.

## Chờ anh kiểm tay (chưa ai kiểm GUI thật)
- Quay thật từ UI (3 nguồn: màn hình/cửa sổ/vùng), pause, stop -> màn Kết quả.
- Sao chép để gửi -> Ctrl+V trong Explorer; Lưu vào máy; Vừa sao chép vừa lưu; kéo file sang ứng dụng khác.
- Phát video (hiển thị, fullscreen+Esc, kéo thả), preview ở màn Kết quả.
- Tray, hotkey Ctrl+Alt+R/P, overlay chọn vùng/đếm ngược, Cài đặt (thư mục tự lưu, Dọn ngay, khởi động cùng Windows).

## Chưa làm
- Màn 09 File gần đây dữ liệu thật đầy đủ (LibraryViewModel mới có khung), màn 06/07 là M2/M3.
- Đợt C: nghiệm thu ACC-01..18, MED-01..08 trên máy thật, đóng gói portable, compatibility matrix.
- Tồn: AudioMeter/AudioGap native, DPI/đa màn hình, polish UI.

## Cập nhật sau đợt D
- Test hiện tại (Claude tự chạy): lõi 214, recorder 46, Windows 195, Desktop 99 checks + 192 render checks; build 0 lỗi 0 cảnh báo.
- Đã có thêm: Prepare khi đếm ngược, viền khi quay, chọn vùng trước/chỉnh sau, nhớ vùng, tùy chọn viền, màn 09 dữ liệu thật.

## Sau đợt C (2026-11-27)
- M1 hoàn tất về mặt tự động: portable build + zip, ACCEPTANCE/COMPATIBILITY, lõi 219 / recorder 46 / Windows 218 test, build sạch. Còn nghiệm thu bằng tay (ACCEPTANCE.md 14 bước) và điền bảng tương thích.
