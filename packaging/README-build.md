# Đóng gói portable — ghi chú cho người build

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
