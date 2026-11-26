# NEXT_STEPS

1. Anh kiểm tay các mục "Chờ người kiểm tay" trong PROJECT_STATE.
2. M1 đợt A (song song): Domain+Storage (state machine, SQLite, lease, test) | Recorder worker .NET (ScreenRecorderLib, fMP4, IPC) | màn 01-04 nối ViewModel (từ PoC4).
3. M1 đợt B: Share manager (Copy/Save/kéo thả/TTL/quota/cleanup/recovery, dựa PoC3) | Player (dựa PoC2) | màn 08/09 | tray, hotkey, single instance.
4. M1 đợt C: nghiệm thu ACC-01..18, MED-01..08.
5. Việc kỹ thuật tồn: finalize chậm, FPS ~26, adapter PTS PCM, benchmark whisper.cpp/M2M/Qwen (M3), polish UI (logo, căn nút).

## Hoãn vì Codex hết credit (2026-11-26)
- M1 đợt A: A2 (Recorder worker+IPC) dừng giữa chừng; A1 (Domain+Storage), A3 (UI 01-04) trạng thái xem PROJECT_STATE. Đã ghi file một phần trong src/ (chưa commit). Khi có credit: kiểm build/test phần đã ghi rồi resume session Codex (không giao lại mù).
- Brief gốc: %TEMP%\delegate\nevemedia-dotA\a1.md, a2.md, a3.md (có thể mất khi dọn temp).

- Codex hồi hạn mức lúc 18:14 +07:00 (theo người dùng). Sau mốc: resume 3 session Codex đợt A (A1 01a21773-b4be-76a1-a104-f508ac3bb9a6, A2 01a21773-c00f-7573-bdda-16df255665fe, A3 01a21773-d226-71f3-a1cc-0a7bb19e00e2) với brief delta.
