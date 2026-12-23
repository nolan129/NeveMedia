# Đóng gói và phát hành — ghi chú cho người build

NeveMedia được phát hành dưới dạng **bộ cài Windows (Inno Setup)** trên [GitHub Releases](https://github.com/nolan129/NeveMedia/releases). Không còn bản portable.

## Yêu cầu
- Windows, .NET 10 SDK, PowerShell 7.
- Rust (toolchain MSVC, `cargo`) để build `NeveMediaPlayer.exe`; đặt `CARGO_TARGET_DIR` nếu muốn build ở ổ khác.
- [Inno Setup 6.5+](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`); `ISCC.exe` được tìm trong PATH, `%LOCALAPPDATA%\Programs` và Program Files.
- `libmpv-2.dll` (x64) tại `poc/PoC2-Mpv/deps/` (xem `src/Desktop/Services/Player/README.md`).
- ffmpeg + ffprobe (khuyến nghị bản *essentials* của gyan.dev: nhỏ hơn bản full ~230 MB, có NVENC và libass): truyền bằng `-FfmpegSource <thư mục bin>`.

## Phiên bản
Nguồn duy nhất: `<Version>` trong `Directory.Build.props`; `version` trong `rust/Cargo.toml` phải trùng (script dừng nếu lệch). Bản cập nhật so sánh phiên bản này với tag `v<Version>` của GitHub Release mới nhất.

## Bộ cài
```powershell
pwsh packaging/Build-Installer.ps1 -FfmpegSource <thư mục chứa ffmpeg.exe và ffprobe.exe>
```
- Kết quả: `packaging/out/NeveMedia-Setup-<version>.exe` (thư mục dàn dựng ở `packaging/out/staging`). `-SkipInstaller` chỉ dựng và kiểm thư mục dàn dựng.
- Script kiểm gói (file bắt buộc có mặt; không có khóa, model, runtime Python, `.pyc`) trước khi biên dịch bộ cài.
- Bộ cài (`packaging/installer/NeveMedia.iss`) cho phép **chọn thư mục cài**, cài riêng người dùng (không cần quyền quản trị) hoặc mọi người dùng, có shortcut Start Menu/Desktop tùy chọn, tiếng Việt/Anh (`Languages/Vietnamese.isl` là bản dịch không chính thức của dự án Inno Setup). Khi gỡ cài sẽ hỏi có xóa dữ liệu trong `%LOCALAPPDATA%\NeveMedia` (cài đặt, lịch sử, model/runtime AI) hay không (mặc định giữ lại).
- Tham số dòng lệnh dùng cho cập nhật tự động: `/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1` (`/RELAUNCH=1` khiến bộ cài chạy lại app sau khi cài). Cài lại cùng `AppId` sẽ dùng lại thư mục cài trước đó.
- `AppId` trong `.iss` **không bao giờ được đổi** (nhận diện bản cài để nâng cấp/gỡ).

## Biểu tượng
`pwsh packaging/Make-Icon.ps1` sinh lại `src/Desktop/Assets/NeveMedia.ico` (16–256 px) và `NeveMedia-256.png` (nút play trắng trên nền tím). Chỉ cần chạy khi đổi thiết kế; hai file đã được commit.

## Khóa ký bản phát hành (một lần)
1. `pwsh packaging/Make-UpdateKey.ps1 -PrivateKeyPath <đường dẫn NGOÀI repo>` — khóa riêng chỉ tài khoản Windows hiện tại đọc được; **hãy sao lưu**. Ai giữ khóa riêng có thể phát hành bản cập nhật mà mọi app đã cài đều chấp nhận.
2. Dán khóa công khai (SPKI PEM) in ra vào `src/Desktop/Services/Update/ReleasePublicKey.cs` (`Pem`), commit, build lại. Khi `Pem` rỗng app từ chối cài mọi bản cập nhật.
3. Mất khóa riêng = không thể phát hành bản cập nhật tự động cho các app đã cài; phải phát hành bản mới kèm khóa công khai mới để người dùng cài thủ công.

## Phát hành một phiên bản
1. Tăng `<Version>` trong `Directory.Build.props` và `version` trong `rust/Cargo.toml` (chạy `cargo build` để cập nhật `Cargo.lock`), commit và đẩy lên `main`.
2. `pwsh packaging/Publish-Release.ps1 -PrivateKeyPath <khóa riêng> -FfmpegSource <bin ffmpeg> -NotesFile <ghi chú.md>` (thêm `-DryRun` để chỉ build và ký, không đăng).
3. Script build bộ cài, ký `update-manifest.json`, rồi `gh release create v<version>` với đúng hai tệp: `NeveMedia-Setup-<version>.exe` và `update-manifest.json`. App đọc `releases/latest`, kiểm chữ ký ECDSA P-256 của manifest và SHA-256/kích thước của bộ cài trước khi chạy nó.
4. Bộ cài **chưa có chữ ký Authenticode** (cần chứng chỉ trả phí), nên Windows SmartScreen có thể cảnh báo lần đầu; chữ ký của manifest bảo vệ đường cập nhật tự động chứ không thay thế Authenticode.

## Giấy phép
Mã nguồn MIT (`LICENSE`). Bộ cài kèm FFmpeg và libmpv (GPL); xem `THIRD_PARTY_NOTICES.md` (cũng được cài vào thư mục ứng dụng).
