# NEXT_STEPS

1. Anh kiểm tay các mục trong PROJECT_STATE ("Chờ anh kiểm tay"), báo lỗi/lệch UI.
2. Claude sửa lỗi theo phản hồi (giao Codex việc lớn).
3. Đợt C: nghiệm thu ACC-01..18 + MED-01..08, compatibility matrix (Explorer + app chat anh dùng), đóng gói portable (self-contained x64), README người dùng.
4. Hoàn thiện màn 09 File gần đây (dữ liệu thật, lọc, Thùng rác khi xóa file thật), meter âm thanh native, AudioGap.
5. M2: màn 07 (nén/cắt/chuyển đổi), H.265, process audio, hiệu ứng click, player nâng cao. M3: AI (ADR-5).

## Phản hồi của anh sau M1 (2026-11-26 tối) — Claude đã tự làm trong lúc Codex hết credit
- Đã xong: quay vùng chọn ra toàn màn hình (worker dùng source.SourceRect).
- Đã xong: giảm độ trễ bắt đầu quay — Prepare/CancelPrepare (làm nóng worker + storage khi đếm ngược), warm-up thiết bị trong worker, thanh nổi hiện ngay 'Đang khởi động…'. Còn ~0,7-0,9s do thư viện (Record() -> status Recording: khởi tạo encoder/audio). Phương án nếu cần ~0: PrepareCapture ở worker gọi Record() rồi Pause ngay, StartCapture chỉ Resume (đổi lại có thể có vài frame tiền cuộn).
- Đã xong: viền khi quay (click-through, loại khỏi capture bằng WDA_EXCLUDEFROMCAPTURE; chưa có tùy chọn bật/tắt trong Cài đặt), chọn vùng kiểu chọn-trước/chỉnh-sau (8 tay nắm, di chuyển, phím mũi tên, nhập W/H/X/Y).
- Chưa làm: tùy chọn 'Hiện viền khi quay' trong Cài đặt; lưu vùng gần nhất qua lần mở lại app (mới nhớ trong phiên); test render overlay chỉnh vùng.
- Codex reset 23:17 +07:00 (đã đặt hẹn giờ): giao Codex rà soát/test, đợt C (nghiệm thu ACC/MED), màn 09 File gần đây.

## Đợt D (2026-11-26 23:19-00:xx, Codex sau reset)
- D1 xong: màn 09 File gần đây dữ liệu thật (tab/đếm/phân trang/tìm kiếm, Hết hạn, Missing, xóa khỏi danh sách, Thùng rác, ImportedReference). 39 test logic.
- D2 xong: công tắc 'Hiện viền khi quay', nhớ vùng quay qua lần mở lại app, test/render overlay, sửa lỗi overlay (hủy trước Show, Close lặp, DPI, kéo nhanh, ô số), viền dự phòng nằm ngoài vùng quay.
- D3 (rà soát chỉ-đọc) 6 phát hiện: Claude đã sửa 1-4 (RecordingController: Prepare chồng nhau/Start lỗi/hủy handshake; 'Xong' ở chọn vùng) và 6 (resize làm chẵn); 5 do D2 sửa. Chưa có test tự động cho vòng đời Prepare/Start (cần worker/Dispatcher giả) — việc cho đợt sau.
- Tồn: người kiểm tay: quay video không chứa viền, kéo nhanh/phím thật, đổi màn hình khác DPI, Thùng rác/Explorer của màn 09.
- Tiếp: đợt C nghiệm thu ACC/MED + compatibility matrix + đóng gói portable; M2 (nén/cắt, H.265, process audio).

## Phản hồi vòng 2 của anh (2026-11-27) — đã sửa
- 'Xóa file khỏi máy' không chạy: nút bị tắt với bản tạm. Giờ bật cho mọi file còn trên đĩa (đã lưu/đã mở -> Thùng rác; bản tạm -> xóa qua cleanup, tôn trọng lease/clipboard); thêm nút 'Xóa file khỏi máy…' ở thanh dưới tác động lên các dòng đã tick.
- Ô chọn tất cả: chuyển thành ô kiểm ở đầu cột tên file (tick chọn hết, bỏ tick bỏ hết); bỏ nút 'Chọn tất cả trang này'.
- Công tắc viền: có ở Cài đặt > Quay màn hình và thêm ngay trên màn Quay.
- Tab Cài đặt dàn ngang phía trên.
- Tồn: NativeClipboardTests.ImmediateFileClipboardSurvivesPublisherProcessExit chập chờn (~1/3 lần, NullReferenceException) — test clipboard thật liên tiến trình, không liên quan thay đổi này; cần điều tra.

## Đợt C (2026-11-27)
- Đã có: đóng gói portable (packaging/Build-Portable.ps1 -> packaging/out/NeveMedia-portable-*.zip, 163 MB, self-contained x64), README portable, Docs/COMPATIBILITY.md (khung), Docs/ACCEPTANCE.md (55 tiêu chí: 11 đạt tự động, 2 thiếu test, 24 cần kiểm tay, 18 chưa áp dụng M1; 14 bước kiểm tay ưu tiên).
- Đã sửa: E2-F01 (hủy Start ngắt handshake đã Prepare); test clipboard chập chờn (nguyên nhân: nhiều tiến trình test cùng chạm clipboard hệ thống; không chạy test song song nhiều worker); 13 test vòng đời RecordingController.
- Test hiện tại: lõi 219, recorder 46, Windows 218, Desktop 99 checks + render; build 0 lỗi 0 cảnh báo.
- Tiếp: anh kiểm tay theo ACCEPTANCE.md (14 bước) + điền COMPATIBILITY.md; M2 (nén/cắt video màn 07, H.265, process audio, hiệu ứng click, player nâng cao); M3 AI; M4.
- Lưu ý vận hành: không chạy nhiều worker/tiến trình test cùng lúc khi test dùng clipboard thật.

## M2 (2026-11-27) — đã làm
- Dịch vụ nén/cắt/chuyển đổi/chụp frame bằng ffmpeg (Infrastructure.Media/Ffmpeg, Application/Media): target-size NVENC CBR + tinh chỉnh khi hụt, tối đa 3 lần, chỉ báo đạt khi byte thật <= mục tiêu. Đo thật (90s 1080p60 -> 720p30): H.264 10 MB -> 9,86 MB (98,6%, 28s), 20 MB -> 19,56 MB (97,8%, 22s); H.265 10 MB -> 8,84 MB (88,4%, 3 lần thử, 68s).
- Lỗi đã sửa: probe NVENC dùng 128x128 (dưới tối thiểu NVENC) nên luôn rơi về CPU (chậm gấp 3); đổi 256x256.
- Màn 07 Nén/Cắt/Chuyển đổi (3 tab, ước tính dung lượng, tiến độ, hủy, chia sẻ output mới); nút Nén thêm/Cắt đoạn ở Kết quả; Cắt / Nén + đánh dấu điểm vào/ra + chụp frame ở Player; menu 'Nén / Cắt…' ở File gần đây.
- REC-09 hiệu ứng click chuột; REC-07 thu âm theo ứng dụng (Windows build >= 20348).
- Portable: kèm Tools\ffmpeg.exe + ffprobe.exe (830 MB thư mục, zip 340 MB).
- Test: lõi 320 (4 skip = ffmpeg thật opt-in NM_FFMPEG_TESTS=1, NM_FFMPEG_SOURCE=<video>), recorder 86, Windows 271, Desktop 192 checks.
- Chưa kiểm thật bằng GUI: màn 07 end-to-end, hiệu ứng click, thu âm theo ứng dụng (cần người kiểm); H.265 MKV; cắt nhanh lệch keyframe; hủy giữa chừng.
- Tồn: giảm dung lượng portable (ffmpeg essentials thay full build); 3 lần thử H.265 vẫn hụt 88% — cân nhắc tinh chỉnh; process audio isolation chưa kiểm.

## M3a (2026-11-27) — phụ đề AI cho file (đã làm)
- Worker Python workers/ai (127 test unittest), host C# src/Infrastructure.Ai (AiWorkerHost, ModelManager, SubtitleService, SubtitleExporter/Timeline), UI màn 06 (tab Từ file), Cài đặt > Model & Tài nguyên, panel 'Phụ đề & Dịch' ở Player; nối CompositionRoot (worker khởi chạy lười, tự đóng sau 60s rảnh; không tải gì lúc khởi động).
- Kiểm thật trên máy tham chiếu: tải model small qua worker thật (hash đạt); tạo phụ đề en->vi và zh->vi bằng worker thật + model turbo GPU (profile balanced) và small CPU: cue có mốc thời gian, dịch không rỗng.
- Lỗi thật tìm ra khi chạy thật (test giả không bắt được) và đã sửa: worker Python mở named pipe đồng bộ nên ReadFile đang chờ chặn WriteFile -> handshake treo, host báo WorkerConnectTimeout. Sửa bằng PollingPipe (PeekNamedPipe rồi ReadFile). Cũng sửa: hủy tải model thiếu jobId (host gửi jobId=modelId).
- Chất lượng quan sát (giọng TTS sạch): cue ngắn < ~1s ('请注意,') bị NLLB dịch ra câu dài bịa; một số câu zh dịch lệch ('字幕全部在本地生成'). Cần: gộp cue ngắn với cue kề trước khi dịch, thử NLLB 1.3B/M2M/Qwen ở M3b+; đánh giá bởi người hiểu tiếng Trung trên dữ liệu thật.
- Cài runtime: workers/ai/Install-AiRuntime.ps1 (venv ở %LOCALAPPDATA%\NeveMedia\Runtimes\ai); portable chép mã worker nhưng KHÔNG kèm runtime/model.
- Chưa làm (M3b): phụ đề trực tiếp (audio pipe MTA1, overlay), ghi hình kèm phụ đề, soft subtitle track, burn-in, trình sửa cue, glossary/LLM. Chưa kiểm GUI thật cho màn 06/Cài đặt model/panel Player (cần người kiểm).
- Test: lõi 475 (6 skip = opt-in thật: NM_FFMPEG_TESTS, NM_AI_TESTS, NM_AI_DOWNLOAD, NM_AI_PROFILE, NM_AI_DUMP), recorder 86, Windows 317, Python 127, Desktop 192 checks.

## Phản hồi vòng 3 (2026-11-27) — Phụ đề AI/Model (đã sửa)
- 'Chưa cài model cho lựa chọn hiện tại' dù đã tải 2 model: thực ra thiếu NLLB (model DỊCH). Thông báo giờ nêu đúng model còn thiếu + dung lượng, model đã cài, và gợi ý 'Không dịch' (chỉ chép lời).
- Chọn thư mục lưu model: Cài đặt > Model & Tài nguyên > 'Đổi thư mục…' (lưu bền vững ở setting ai.modelsRoot; không tự chuyển model cũ; từ chối khi model đang dùng/đường dẫn tương đối/gốc ổ đĩa/không ghi được). 3 test mới.
- Danh sách model cao hơn (hiện 5 model cùng lúc).
- Tồn: NativeClipboardTests/Windows suite thỉnh thoảng 1 lỗi khi chạy toàn bộ (lần này 316/317 rồi 317/317) — chập chờn, cần tìm tiến trình tranh clipboard; ListAsync của ModelManager khởi chạy worker chỉ để liệt kê (lãng phí, nên chỉ kiểm file); cột danh sách model còn thanh cuộn ngang.

## Tiep theo (sau M3b-0)
1. Anh nhap key Google Translate (Cai dat > Dich phu de) va bam 'Thu ket noi'; thu Gemini neu muon.
2. M3b con lai: audio pipe MTA1 + live ASR + overlay, ghi hinh kem phu de (remap SubtitleTimeline), soft track + burn-in, editor cue; live dung engine trong ai.engine.live (fallback NLLB khi thieu key).
3. Gop cue ngan (<~1s) truoc khi dich; ModelManager.ListAsync khong nen khoi dong worker chi de liet ke.

## Tiep theo (sau live)
1. Anh thu tab 'Truc tiep' + overlay tren GUI that; nhap key Google de thu live cloud.
2. M3b con lai: ghi hinh kem phu de (remap SubtitleTimeline), soft track + burn-in, editor cue, audio theo tung ung dung cho live.

## Con lai cua M3
1. AI-04 ghi hinh kem phu de: bat cue live trong luc quay, remap qua pause (SubtitleTimeline.RemapPauses), luu cues.json + nut 'Xuat video co phu de' sau quay; video khong cho AI.
2. Live theo tung ung dung (process loopback), gop cue ngan truoc khi dich, nut 'Kiem tra toan ven' model, glossary/LLM (M4).
3. Anh kiem GUI that: overlay, tab Truc tiep, editor cue, hop thoai xuat; chay lai NativeClipboardTests khi clipboard binh thuong.

## Sau AI-04
1. Anh thu quay that bat 'Phu de khi quay' (co tam dung) va do lech cue so voi loi thoai; neu lech > 0,3 s bao em de chinh neo.
2. Con lai: live theo tung ung dung, gop cue ngan truoc dich, 'Kiem tra toan ven' model, chay bo sung offline vá doan thieu, glossary/LLM (M4), soft subtitle theo doan.

## Viec con lai sau AI-04 (doi thiet ke)
1. Anh thu quay that + bam 'Tao phu de' tren man ket qua (engine file: Qwen can model da cai trong Cai dat > Model; neu chua cai dung NLLB).
2. Runtime AI: them kiem tra phien ban requirements/goi thieu o muc app (hien chi Qwen kiem jinja2/transformers khi nap); sua AiIntegrationTests (cache model theo manifest co Qwen).
3. Live theo tung ung dung, gop cue ngan truoc dich, 'Kiem tra toan ven' model, xuat soft theo doan, glossary/LLM (M4).

## Shell player + bo cong cu chup/quay (2026-12-02)
0. (2026-12-02) Bo cong cu chup/quay + thanh dieu khien player: XONG het cac dot (xem PROJECT_STATE 'Dot 3').
1. Anh kiem bang mat toan bo: player, Cai dat, 4 che do chup/quay, cac nut chu thich; nhap key Google/Gemini neu muon dung nut Dich.
   Viec co the lam tiep: dich van ban bang NLLB local cho nut Dich (khong can key).
2. Claude kiem + gop tung nhanh, chay lai toan bo test khi khong con worker (tranh test UI chap chon), kiem GUI that (UIA + clipboard + so pixel).
3. Anh kiem bang mat: menu player, cua so Cai dat, lop phu Ctrl+Shift+A (can tat Ctrl+Shift+A ben Feishu hoac doi phim trong Cai dat > Chup man hinh).
4. Sau do: polish (bieu tuong, toc do hien '1' -> '1x').

## Con lai (2026-12-02)
1. Live theo tung ung dung (process loopback), xuat soft subtitle theo doan, glossary/LLM + nhieu model thay the (M4), nen/cat batch queue (SYS-04), cap nhat app (SYS-03).
2. Anh kiem GUI that: khoi 'Phu de' sau quay, tab Truc tiep/overlay, editor cue, hop thoai xuat, nut 'Kiem tra toan ven', trang thai runtime.
3. Portable: cap nhat Build-Portable (NAudio, jinja2, warmup) va chay lai ACCEPTANCE khi anh muon dong goi.

## Camera dot 4 (2026-12-02, dw/cam)
1. Claude kiem webcam/capture that: chon giua hai camera, 4 goc/3 co, nguon monitor/window/region, MP4/GIF, pause/resume va nho tuy chon khi mo app lai.
2. Kiem thiet bi mat truoc Start/loi khoi dong duoc SRL bao: man hinh van quay, canh bao vang. Mat hinh giua luc quay khong can phat hien (muc 2.7).
3. Desktop --self-test can libmpv-2.dll/dependency; sandbox chua co. Build dung cac co da ghi trong PROJECT_STATE neu bi chan quyen ghi.

## Sau dot 4 (2026-12-02 toi)
1. Dot 5 da xong va gop main. Con lai cho anh kiem tay: Camera PiP (webcam that), thanh muc am thanh khi quay, DPI/nhieu man hinh (checklist trong muc DPI dot 5), RecordingBorderWindow can sua rect khi layout doi (chua lam).
2. Da chay toan bo test tren main sau dot 5: tat ca pass (xem PROJECT_STATE).
3. Anh kiem bang mat: Camera PiP bang webcam that (2 camera, 4 goc/3 co, fallback khi camera bi chiem); nut Dich khong key (NLLB local); thanh dieu khien player moi/icon; bang quay Ctrl+Shift+A.
4. Con lai: ffmpeg essentials de giam portable (chua co ban essentials tren may), thu H.265 tren MKV/clip khac, test clipboard chap chon (nguyen nhan: nhieu tien trinh cung cham clipboard).
5. Sau do: live theo tung ung dung, soft subtitle theo doan, glossary/LLM (M4), nen/cat batch queue (SYS-04), cap nhat app (SYS-03).
## Audio dot 5 (2026-12-02, dw/meter)
1. Kiem ngoai sandbox: meter loa/mic/process+mic va endpoint khac mac dinh, peak/dBFS, silence, pause/resume/stop/cancel; GUI thanh dieu khien vung/cua so noi, CPU/pipe khi quay dai.
2. AudioGap detector DUNG: can lo du lieu continuity/loi rieng nguon tu backend (PTS, discontinuity/underrun, trang thai capture). Khong dung gain=0/timeout callback hoac NAudio thu song song de suy doan. Xem contracts/README.md; duong warning UI da co test fake.
3. Theo doi test cu FailedStartDisposesHostAndAllowsAnotherStart (timeout 20 s o luot dau khi chay cung loi, sau do nhom lifecycle 14/14). Chua quy nguyen nhan cho thay doi meter; khong tang watchdog de che loi.
## DPI dot 5 (2026-12-02, dw/dpi) - cho Claude tiep nhan
1. Chay lai `dotnet build NeveMedia.sln -m:1 -nr:false` khi NuGet truy cap duoc; hien build du phong 0 loi/10 NU1900, CHUA dat 0/0. Sau build chay Windows filter `FullyQualifiedName~Capture` (hien 184/184), khong NativeClipboardTests khi worker khac dang chay.
2. GUI that: man trai/toa do Y am va lech, cac cap DPI 100/125/150/175/200%; kiem crop odd pixels, keo qua seam (vung phai o man bat dau), 4 mep thanh cong cu/quay, kinh lup mau/pixel, vien cuon tach qua seam va WDA khong lot vao anh/video.
3. Dang chon/chup cuon/quay thi doi scale/resolution/vi tri man hinh/rut man: chup phai dong va bao chon lai; controls/scrim quay dong trong ~250 ms, recorder tiep tuc, Ctrl+Alt+R van dung duoc. Thu doi layout trong hop thoai Luu va luc chuyen tu overlay sang chup cuon/quay.
4. Ghim: anh giu kich thuoc pixel tai zoom 100%, dung vi tri tren man khac DPI; keo qua seam, zoom 10-400%, doi DPI/rut man thi van co the keo/dong. Kiem WPF suggested rectangle khong ghi de kich thuoc sau DpiChanged.
5. Ra/sua `src/Desktop/Services/Overlays/RecordingBorderWindow.cs` trong scope tiep theo: rect monitor/region khong theo layout change; dot dpi nay chi doc file do. Desktop self-test/render-check chay ngoai sandbox (co bai Show overlay), ket qua tu dong hien tai khong thay GUI UAT.

## Sau phan hoi 2026-12-03
1. Anh thu lai: Ctrl+Shift+A (thanh che do sat mep tren), quay co bat Camera (thay hinh camera tren man hinh o goc da chon; video ra dung 1 PiP, khong bi 2 hinh), man 'Chinh sua ban quay' co nut dong.
2. Neu muon: xem truoc camera theo cua so duoc keo; tuy chon an xem truoc camera trong Cai dat.
