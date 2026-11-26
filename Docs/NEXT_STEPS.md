# NEXT_STEPS

1. M0 — 5 PoC song song, mỗi PoC một thư mục riêng dưới `poc/`:
   - PoC1 capture → H.264/AAC (ScreenRecorderLib vs C++), pause/resume, fMP4→MP4, recovery.
   - PoC2 libmpv trong WPF (resize/fullscreen/DPI, `osd-overlay`).
   - PoC3 clipboard CF_HDROP + loại khỏi history, paste Explorer sau khi thoát app.
   - PoC4 khung UI WPF-UI theo 9 mockup (màn tĩnh).
   - PoC5 benchmark AI: faster-whisper vs whisper.cpp; NLLB / M2M-100 / Qwen3-1.7B.
2. Viết ADR vào DECISIONS.md: backend capture, AI runtime, model dịch.
3. M1 theo đợt A/B/C (xem kế hoạch trong hội thoại: Domain+Storage │ Recorder IPC │ màn 01–04 → Share manager │ Player │ màn 08/09 │ tray/hotkey → nghiệm thu ACC/MED).
