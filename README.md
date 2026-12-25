<p align="center"><img src="src/Desktop/Assets/NeveMedia-256.png" width="96" alt="NeveMedia"></p>

# NeveMedia (Media Toolkit)

Ứng dụng desktop **Windows** mã nguồn mở: chụp/quay màn hình, phát video, tạo phụ đề và dịch bằng AI chạy trên máy, nén/cắt video. Dữ liệu xử lý ngay trên máy của bạn; chỉ khi bạn chủ động bật dịch qua Google/Gemini thì văn bản cần dịch mới được gửi đi.

> English: NeveMedia is an open-source Windows desktop toolkit (screen capture & recording, video player, local AI subtitles & translation, video compress/cut). MIT licensed. Download the installer from [Releases](https://github.com/nolan129/NeveMedia/releases).

## Tính năng

- **Chụp / quay màn hình** (phím tắt mặc định `Ctrl+Shift+A`): chụp vùng/cửa sổ/màn hình hoặc tất cả màn hình (vùng chọn được tràn qua nhiều màn hình), **chụp cuộn**, quay MP4/GIF (loa, micro, ứng dụng riêng, con trỏ, camera hình-trong-hình), chú thích (hình, mũi tên, chữ, mosaic, dạ quang, watermark), ghim ảnh lên màn hình, ảnh thành văn bản (OCR), dịch văn bản trong ảnh, đọc mã QR.
- **Phát video** (libmpv): trình phát riêng viết bằng Rust, mở nhanh và nhẹ; chọn điểm vào/ra, cắt nhanh, chụp khung hình, điều khiển gọn kiểu trình phát hiện đại.
- **Nén / cắt / chuyển đổi** (FFmpeg, NVENC nếu có GPU NVIDIA): nén theo dung lượng mục tiêu (H.264/H.265), cắt nhanh hoặc chính xác, hàng đợi xử lý hàng loạt.
- **Phụ đề AI chạy cục bộ**: nhận dạng giọng nói (Whisper), dịch (NLLB / Qwen), phụ đề **trực tiếp** từ âm thanh hệ thống, một ứng dụng cụ thể hoặc micro (có lớp phủ nổi), trình sửa phụ đề, **thuật ngữ** tùy chỉnh, xuất SRT/VTT/TXT, nhúng track phụ đề hoặc gắn chữ vào hình (cả đoạn đã chọn).
- **Tự cập nhật qua GitHub**: kiểm tra phiên bản trong *Cài đặt > Giới thiệu* và khi mở app; bản cập nhật được kiểm chữ ký số trước khi cài.

## Yêu cầu

- Windows 10 (2004 trở lên) hoặc Windows 11, 64-bit.
- Tính năng AI: khuyến nghị GPU NVIDIA (CUDA); không có GPU vẫn chạy được bằng CPU (chậm hơn). Cần Python 3.12 (`py -3.12`) để tạo runtime AI một lần (xem bên dưới).
- Dung lượng: ~0,6 GB cho app; model AI tải thêm khi bạn yêu cầu (vài GB).

## Cài đặt

1. Tải `NeveMedia-Setup-<phiên bản>.exe` ở trang [Releases](https://github.com/nolan129/NeveMedia/releases).
2. Chạy bộ cài. **Bạn chọn được thư mục cài đặt** và cài cho riêng người dùng hiện tại (không cần quyền quản trị) hoặc cho mọi người dùng.
3. Windows SmartScreen có thể cảnh báo vì bộ cài chưa có chữ ký Authenticode (dự án mã nguồn mở không có chứng chỉ trả phí). Chọn *More info > Run anyway* nếu bạn tin nguồn tải.

Model AI **không** kèm bộ cài. Vào *Cài đặt > Model & Tài nguyên* để cài runtime và tải model (hiển thị sẵn lệnh `Install-AiRuntime.ps1` trong thư mục cài, thư mục `workers\ai`).

## Cập nhật

App tự kiểm tra bản mới khi mở (có thể tắt trong *Cài đặt > Giới thiệu*) và hiện hộp thoại nếu có bản mới hơn. Bạn cũng có thể bấm *Kiểm tra cập nhật* bất cứ lúc nào. Bản cập nhật chỉ cài khi chữ ký ECDSA của manifest và SHA-256 của bộ cài khớp.

## Build từ mã nguồn

Cần .NET 10 SDK và Windows. Trình phát video nằm trong `rust/` và cần thêm Rust (toolchain MSVC): `cargo build --release -p nm-app`.

```powershell
dotnet build NeveMedia.sln
dotnet test tests/NeveMedia.Tests
dotnet test tests/NeveMedia.Recorder.Tests
dotnet test tests/NeveMedia.Windows.Tests
```

- `libmpv-2.dll` (x64) cần đặt ở `poc/PoC2-Mpv/deps/` trước khi build để trình phát chạy (xem `src/Desktop/Services/Player/README.md`).
- Tạo bộ cài: cài [Inno Setup 6](https://jrsoftware.org/isinfo.php) rồi `pwsh packaging/Build-Installer.ps1` (xem `packaging/README-build.md`).
- Tài liệu thiết kế và trạng thái dự án nằm trong thư mục `Docs/`.

## Giấy phép

Mã nguồn NeveMedia: [MIT](LICENSE). Bộ cài kèm FFmpeg, libmpv và trình phát dùng Slint (GPL) và có thể tải các model theo giấy phép riêng, trong đó **NLLB-200 chỉ dùng phi thương mại (CC-BY-NC-4.0)**. Xem [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
