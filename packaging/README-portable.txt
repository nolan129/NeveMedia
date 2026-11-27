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

Nén / cắt / chuyển đổi video: dùng ffmpeg trong thư mục Tools\ (bản GPL, dùng cá nhân). Phụ đề AI (tạo phụ đề từ file, dịch sang tiếng Việt): chạy workers\ai\Install-AiRuntime.ps1 một lần (cần Python 3.12 + mạng, ~2,3 GB), rồi vào Cài đặt > Model & Tài nguyên để tải model. Phụ đề trực tiếp / ghi hình kèm phụ đề / gắn chữ vào hình: chưa có (M3b). Một số cửa sổ/ứng dụng được bảo vệ nội dung
có thể không quay được. Dán video bằng Ctrl+V phụ thuộc ứng dụng nhận; nếu không dán được hãy kéo thả hoặc dùng
nút Đính kèm rồi chọn bản tạm ("Sao chép đường dẫn" trong menu ⋯).

Giấy phép bên thứ ba: ffmpeg (GPL, bản build gyan.dev), libmpv (GPL/LGPL, bản build shinchiro), ScreenRecorderLib (MIT), WPF-UI (MIT).
Bản này dùng cá nhân.
