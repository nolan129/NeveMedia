# Đóng gói portable — ghi chú cho người build

## Phát hành cập nhật SYS-03

Nhúng khóa công khai phát hành tại `src/Desktop/Services/Update/ReleasePublicKey.cs` trước khi build.
Nếu khóa rỗng, ứng dụng từ chối mọi manifest. Khóa riêng luôn ngoài repo.
Luồng cập nhật hiện tại dùng bộ cài Windows qua GitHub Releases; xem `contracts/Update/README.md` (hướng dẫn portable bên dưới là lịch sử).
Phiên bản manifest phải cùng SemVer precedence với `AssemblyInformationalVersion` của binary (bỏ build metadata). Tên zip `-Version` của
Build-Portable hiện chỉ là tên tệp; đặt thuộc tính `Version` khi build/publish (ví dụ qua
MSBuild environment `Version=1.2.3`) để binary mang cùng SemVer; kiểm binary trước khi phát hành.

```powershell
pwsh -NoProfile -File packaging/Make-UpdateManifest.ps1 -PackagePath <zip> -PackageUrl https://example.org/app.zip -Version 1.2.3 -PrivateKeyPath <key-private.pem> -OutputPath <manifest.json> -Notes 'Mô tả ngắn'
```

Đăng zip và manifest tĩnh ở HTTPS bất kỳ; nhập URL manifest tại Cài đặt > Giới thiệu.
Không nhập khóa riêng vào app. Hợp đồng byte ký và giới hạn: `contracts/Update/README.md`.
Helper chạy bằng Windows PowerShell có sẵn, không cần admin; thư mục app và thư mục cha phải ghi được.
Trước phát hành: kiểm tra thủ công bản portable, cập nhật khi rảnh, từ chối khi bận và rollback.

Script: `packaging/Build-Portable.ps1` (PowerShell 7). Kết quả mặc định: `packaging/out/NeveMedia/`
và `packaging/out/NeveMedia-portable-<version>.zip`.

```powershell
pwsh -NoProfile -File packaging/Build-Portable.ps1
```

## Tham số

| Tham số | Ý nghĩa |
|---|---|
| `-Version <chuỗi>` | Tên file zip (mặc định `yyyy.MM.dd`). |
| `-OutDir <thư mục>` | Nơi ghi gói (mặc định `packaging/out`). Dùng đường dẫn tạm để thử mà không đè gói cũ. |
| `-FfmpegSource <thư mục>` | Thư mục chứa `ffmpeg.exe` + `ffprobe.exe` để chép vào `Tools\`. |
| `-SkipZip` | Chỉ tạo thư mục, không nén zip. |

## ffmpeg: bản full vs essentials

Mặc định (không truyền `-FfmpegSource`) script giữ hành vi cũ: lấy ffmpeg từ PATH hoặc gói WinGet,
thường là bản **full** của gyan.dev — riêng `ffmpeg.exe` + `ffprobe.exe` đã ~220 MB mỗi file.

Muốn gói nhỏ hơn, tải sẵn bản **essentials** của gyan.dev (hoặc dùng bản đã có trên máy) rồi trỏ vào
thư mục `bin`:

```powershell
pwsh -NoProfile -File packaging/Build-Portable.ps1 -FfmpegSource 'D:\ffmpeg-9.1-essentials_build\bin'
```

Script chỉ chép `ffmpeg.exe` và `ffprobe.exe`, không tự tải gì từ mạng. Nếu đường dẫn sai/thiếu một
trong hai file, script cảnh báo rồi quay lại tìm ffmpeg trên máy như mặc định.

## Trong gói có gì

- `NeveMedia.Desktop.exe` (self-contained win-x64), `NAudio.Wasapi.dll`, thư mục `x64\` chứa
  `tesseract50.dll` + `leptonica-1.82.0.dll` cho OCR.
- `Recorder\` (Recorder.Worker self-contained) và `libmpv-2.dll`. Nếu `poc/PoC2-Mpv/deps/` trống (thư mục
  này bị gitignore nên worktree `NeveMedia.wt/*` không có), script tự lấy từ checkout chính qua
  `git rev-parse --git-common-dir`.
- `Tools\ffmpeg.exe`, `Tools\ffprobe.exe`.
- `workers\ai\` — chỉ mã Python: `neve_ai\` (gồm `cuemerge.py`, `warmup.py`), toàn bộ
  `requirements*.txt` (có `jinja2` cho Qwen), `Install-AiRuntime.ps1`, `README.md`.
  **Không** kèm Python runtime, model AI hay `tessdata` — những thứ này tải/cài lần đầu khi dùng.

## Bước kiểm sau đóng gói

Script kiểm các thành phần bắt buộc ở trên (exe, Recorder worker, libmpv, Tools\ffmpeg,
`workers\ai\neve_ai\*.py`, `requirements*.txt` có jinja2, DLL OCR/NAudio). Thiếu mục nào thì in danh
sách thiếu và thoát với mã lỗi 1 (không tạo zip).

## Release signing key (app updates, SYS-03)
1. Generate the key pair once, with the private key OUTSIDE this repo: `pwsh packaging/Make-UpdateKey.ps1 -PrivateKeyPath D:\Secrets\nevemedia-release.pem`.
   The private key file is locked to your Windows user; keep a backup somewhere safe. Whoever holds it can publish updates every installed app accepts.
2. Paste the printed public key (SPKI PEM) into `src/Desktop/Services/Update/ReleasePublicKey.cs` (`Pem`) and rebuild. While `Pem` is empty the app rejects every manifest (fail closed).
3. To publish an installer update: `pwsh packaging/Make-UpdateManifest.ps1 -InstallerPath <NeveMedia-Setup-x.y.z.exe> -Version <x.y.z> -PrivateKeyPath <private key> -OutputPath <update-manifest.json>`.
   Upload the installer and update-manifest.json to release v<x.y.z> in nolan129/NeveMedia. The updater uses this fixed repository; there is no source URL setting. See `contracts/Update/README.md`.
