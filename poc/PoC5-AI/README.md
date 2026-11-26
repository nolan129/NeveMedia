# PoC5-AI — benchmark ASR + dịch (máy tham chiếu i5-8600K / RTX 2060 6GB, 2026-11-26)

Chạy bằng venv Python 3.12 (`venv/`, không commit), faster-whisper 1.2.1, CTranslate2 4.9.1, av 16.0.1 (av 19 làm faster-whisper lỗi `metadata_errors`). Chạy lại: `venv\Scripts\python bench_asr.py`, `bench_mt.py` (đặt `PYTHONUTF8=1`, `HF_HUB_OFFLINE=1`). Audio mẫu `out/en.wav`, `out/zh.wav` do Windows SAPI TTS đọc (giọng sạch, lặp 6 lần ~2 phút/ngôn ngữ) — **không đại diện cho tiếng thật có nhiễu/nhạc nền**. Đây là xử lý cả file, beam 1, VAD bật, không phải streaming live.

| Model | Thiết bị / compute | VRAM tăng | RTF en | RTF zh | Nạp |
|---|---|---|---|---|---|
| small | GPU int8_float16 | ~0,4 GiB | 0,039 | 0,039 | 1,7 s |
| large-v3-turbo | GPU int8_float16 | ~1,0-1,1 GiB | 0,026 | 0,032 | 4,1 s |
| large-v3-turbo | GPU float16 | ~2,0-2,1 GiB | 0,065 | 0,027 | 2,4 s |
| small | CPU int8 | - (RSS ~0,9 GiB) | 0,100 | 0,129 | 1,2 s |

- Chất lượng: turbo chép đúng "录制屏幕"; small sai thành "入址屏幕" (zh). Cả hai giữ đúng số "2026"/tên riêng trên giọng TTS sạch.
- Dịch NLLB-200 distilled 600M CT2 int8 (CPU, 4 thread): nạp 1,0 s, độ trễ mỗi câu p50 0,52 s / max 0,76 s, RSS ~0,9 GiB. Bản dịch en→vi và zh→vi đọc được; lỗi: "二零二六年" → "năm 226". Cần đánh giá bởi người hiểu ngôn ngữ trên dữ liệu thật.
- Chưa đo: whisper.cpp, M2M-100, Qwen3-1.7B, streaming live, ghi hình + AI đồng thời, p95 độ trễ đầu-cuối.
