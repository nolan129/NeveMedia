# DECISIONS

- D1 (2026-11-26) Tên sản phẩm: NeveMedia; UI hiển thị "Media Toolkit".
- D2 Chỉ dùng cá nhân → cho phép NLLB, FFmpeg/mpv GPL.
- D3 Capture: PoC ScreenRecorderLib (worker .NET) trước; C++ chỉ khi không đạt.
- D4 Nút ✏️ vẽ chú thích → M4 (REC-10).
- D5 UI: WPF-UI (lepoco), accent tím, theo mockup; theme Sáng làm sau bằng ResourceDictionary.
- D6 Máy hiện tại là máy tham chiếu cho mọi benchmark/nghiệm thu.
- D7 Điều hướng 6 mục theo mockup; chi tiết sửa đặc tả ở mục "Nhật ký thay đổi v1.1".

## ADR M0 (2026-11-26)
- ADR-1 Capture: **chấp nhận ScreenRecorderLib 7.0.1** làm backend M1 (worker .NET riêng). PoC1: H.264/AAC OK, pause loại khoảng dừng, RAM ~150 MB, fMP4 sống sót khi kill (MP4 thường mất hết → bắt buộc fMP4). Việc cần làm: điều tra finalize chậm (8-12s/clip 10s), FPS thực ~26/30, adapter PTS cho PCM nuôi AI, thử process loopback. C++ chỉ khi các điểm này không giải quyết được. Lưu ý: Codex sandbox không chạy được capture/WGC; kiểm capture phải chạy ngoài sandbox.
- ADR-2 Player: **libmpv + HwndHost khả thi** (PoC2, build OK, smoke phần lớn đạt, RAM ~320 MiB 1080p). Còn chờ người kiểm hiển thị/fullscreen/DPI; smoke test đo tốc độ phải chờ playback tiến.
- ADR-3 Clipboard: **CF_HDROP + STA + revoke trong một lần OpenClipboard** (PoC3, 9/9 test, publish 200 MiB ~31 ms). Còn chờ người kiểm paste Explorer.
- ADR-4 UI: WPF-UI, khung 9 màn dựng được (PoC4); dùng làm nền src/Desktop.
- ADR-5 AI: **faster-whisper (CTranslate2) mặc định**: turbo int8_float16 (~1 GiB VRAM, RTF ~0,03) cho GPU; small CPU int8 (RTF ~0,1) làm dự phòng. Dịch **NLLB-600M CT2 int8 trên CPU** (0,5 s/câu). whisper.cpp/M2M/Qwen chưa benchmark; hoãn sang M3 (không chặn M1/M2). Python runtime tải khi bật AI lần đầu (venv ~2,3 GB gồm CUDA wheels).
