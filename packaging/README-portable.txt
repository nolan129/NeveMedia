NeveMedia (Media Toolkit) — bản chạy độc lập (portable)
=========================================================

Chạy: bấm đúp NeveMedia.Desktop.exe. Không cần cài .NET, không cần quyền Administrator.
Yêu cầu: Windows 11 x64 (Windows 10 20H1+ có thể chạy, chưa được kiểm thử). Quay GPU cần driver đồ họa mới.

Dữ liệu của app nằm ở %LOCALAPPDATA%\NeveMedia\ (cơ sở dữ liệu, cache bản tạm, log). Xóa thư mục Recorder\
hoặc libmpv-2.dll sẽ làm mất chức năng quay / phát video.

Cách dùng nhanh
1. Quay màn hình: chọn Màn hình / Cửa sổ / Vùng chọn -> Bắt đầu quay (hoặc Ctrl+Alt+R). Tạm dừng: Ctrl+Alt+P.
2. Quay xong: "Sao chép để gửi" rồi Ctrl+V vào nơi nhận (Explorer, chat...). Hoặc "Lưu vào máy…".
3. Bản tạm tự giữ 24 giờ rồi được dọn (chỉnh trong Cài đặt). Lưu vào máy nếu muốn giữ lâu dài.
4. File gần đây: xem lại bản tạm / đã lưu / đã mở; xóa khỏi danh sách hoặc xóa file (vào Thùng rác).

Bộ công cụ chụp (mặc định Ctrl+Shift+A, đổi trong Cài đặt > Chụp màn hình): chụp màn hình/cửa sổ/vùng,
chụp cuộn, quay màn hình, ảnh thành văn bản (OCR), chú thích, ghim ảnh, đọc QR. OCR chạy offline:
tiếng Việt dùng Tesseract (tessdata_fast tải lần đầu, vài chục MB), tiếng Anh/Trung dùng Windows OCR
(không tải gì). Gói này KHÔNG kèm tessdata.

Nén / cắt / chuyển đổi video và xuất video kèm phụ đề: dùng ffmpeg trong thư mục Tools\ (bản GPL,
dùng cá nhân). Bản đóng gói mặc định lấy ffmpeg full từ máy build; nếu muốn gói nhỏ hơn, đóng gói lại
bằng bản "essentials" (xem packaging/README-build.md trong repo).

Phụ đề AI (tạo phụ đề từ file, dịch sang tiếng Việt, phụ đề trực tiếp, xuất video kèm phụ đề): chạy
workers\ai\Install-AiRuntime.ps1 một lần (cần Python 3.12 + mạng, ~2,3 GB), rồi vào Cài đặt > Model &
Tài nguyên để tải model. Gói này chỉ chứa mã Python của worker (workers\ai), không kèm runtime/model.
Dịch offline dùng Qwen3-4B hoặc NLLB; dịch cloud dùng Google/Gemini (cần key trong Cài đặt).
Chưa có: phụ đề trực tiếp theo từng ứng dụng.

Một số cửa sổ/ứng dụng được bảo vệ nội dung có thể không quay được. Dán video bằng Ctrl+V phụ thuộc
ứng dụng nhận; nếu không dán được hãy kéo thả hoặc dùng nút Đính kèm rồi chọn bản tạm
("Sao chép đường dẫn" trong menu ⋯).

Giấy phép bên thứ ba: ffmpeg (GPL, bản build gyan.dev), libmpv (GPL/LGPL, bản build shinchiro),
Tesseract/Leptonica (Apache-2.0/BSD-2), NAudio (MIT), ScreenRecorderLib (MIT), WPF-UI (MIT).
Bản này dùng cá nhân.
