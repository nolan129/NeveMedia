# NEXT_STEPS

Cap nhat: 2026-12-03. Lich su cac dot nam o PROJECT_STATE.md; file nay chi liet ke viec CON LAI.

## 1. Anh kiem bang mat / may that (Claude chi kiem duoc bang hanh vi + pixel)
- Quay that co bat Camera: hinh camera hien tren man hinh o dung goc/co da chon VA video ra dung 1 PiP; thu 4 goc x 3 co, 2 camera (chon dung cai), camera bi app khac chiem (fallback + canh bao vang), nguon cua so keo di/thu nho (xem truoc di theo/an), tat 'Hien xem truoc camera khi quay' trong Cai dat > Quay man hinh.
- Thanh muc am thanh khi quay (loa, micro, loa+micro, thiet bi khac mac dinh), vien khi quay khi doi bo cuc/DPI.
- DPI/nhieu man hinh: 100-200%, man toa do am/lech, doi DPI giua luc chon vung, ghim anh keo qua seam; checklist chi tiet trong PROJECT_STATE muc 'Dot 5 DPI'.
- Phim tat bo cong cu: Ctrl+Shift+A trung Feishu (tat o Feishu hoac doi phim trong Cai dat > Chup man hinh).
- Nut Dich khong key (NLLB local); thanh dieu khien player moi/icon; bang quay.
- Phu de AI: khoi 'Phu de' sau quay, tab Truc tiep + overlay, trinh sua cue, hop thoai xuat, nut 'Kiem tra toan ven', trang thai runtime.
- Man 07 nen/cat end-to-end, hieu ung click, thu am theo ung dung, H.265 voi MKV/clip khac, cat lech keyframe, huy giua chung.
- Nghiem thu: 14 buoc trong ACCEPTANCE.md + dien COMPATIBILITY.md.

## 2. Bi chan / can dieu kien
- Glossary (dw/glossary): NLLB/Qwen da dat 25/25 (100%) ca en/zh tren bo benchmark co dinh; render 464 pass, rieng glossary 37. Con chay lai build 0/0 khi NuGet audit truy cap duoc (du phong hien 0 loi/9 NU1900, khong suppress); thu cloud Google/Gemini voi key that va GUI dialog CSV/xoa nhieu/live final tren may. Bang so lieu/lenh/PNG: `tests/glossary-report.md`.
- SYS-03 (dw/update): can khoa cong khai phat hanh P-256 SPKI PEM tai `src/Desktop/Services/Update/ReleasePublicKey.cs` (hien rong -> tu choi verify/tai/cai). Sau khi co khoa: build lai, chay lai build 0/0 voi NuGet truy cap duoc va kiem GUI portable that (Cai dat > Gioi thieu, busy/idle, restart). Code + test/script da co; bang chung o PROJECT_STATE muc SYS-03.
- Live theo ung dung (dw/liveapp): capture/adapter/UI/tests da viet, CHUA noi vao app. Cho phep sua 3 cho trong `src/Desktop/Services/CompositionRoot.cs` (ngoai allowlist brief): `liveCapture = LiveAudioServices.CreateCapture();`, doi `new WasapiLiveAudioDevices()` thanh `new LiveAudioDevices()`, them `live.SourcePreferences = new LiveSourcePreferences(storage.Store);` truoc `await live.RefreshAsync()`. Khong doi cho nao khac cua composition. Chi sau do moi kiem may that: hai app phat audio rieng -> chi nghe app dich + tien trinh con; app+micro; app dong giua startup/dang nghe/im lang -> thong bao vang + dung, job file vao lai duoc; refresh loai PID cu; khoi dong lai chi nho loai nguon. Build audit mac dinh van NU1900 (NuGet bi chan), render-check toan app thieu libmpv-2.dll; can Claude chay lai truoc nghiem thu. Chi tiet o PROJECT_STATE muc dw/liveapp.
- SYS-04 (dw/queue): chay lai build voi NuGet truy cap duoc de xac nhan 0/0 (sandbox van NU1900 voi --no-restore; khong suppress audit). Kiem GUI/FFmpeg/AI that: nhieu file, ten Viet, live dang ban -> job cho, huy hai lane, quota day, ket qua khong ghi de nguon/ban da chia se, dong ve tray va xac nhan thoat. Queue khong luu qua lan mo app. Ket qua tu dong nam o PROJECT_STATE.
- AudioGap native: ScreenRecorderLib 7.0.1 khong du tin hieu phan biet im lang va dut luong. Duong canh bao da noi san; can nguon tin hieu tin cay hoac doi thu vien quay.
- Dong goi portable: tai ffmpeg essentials roi chay `packaging/Build-Portable.ps1 -FfmpegSource <thu muc>` (goi mau hien 352 MB voi ffmpeg full), sau do chay lai ACCEPTANCE.
- Nut Dich voi Google/Gemini: chua thu that (can key cua anh).
- Test chap chon `FailedStartDisposesHostAndAllowsAnotherStart`/test meter lifecycle: thinh thoang timeout 20 s khi may ban (50/50 pass rieng le, 1/700 timeout khi chay ca nhom); khong phai deadlock da chung minh, 1.3-18.2 s theo tai may. Neu gap lai khi may nhan roi: dieu tra tiep (khong tang watchdog de che).

## 3. Viec lon de sau (M4)
Phu de truc tiep theo tung ung dung (process loopback), xuat soft subtitle theo doan, glossary/LLM + them model thay the, nen/cat batch queue (SYS-04). SYS-03 da co implementation; dieu kien phat hanh o muc 2.
Xuat soft subtitle theo doan, glossary/LLM + them model thay the, nen/cat batch queue (SYS-04), cap nhat app (SYS-03). Phu de live theo ung dung dang cho noi composition/nghiem thu o muc 2.
Phu de truc tiep theo tung ung dung (process loopback), xuat soft subtitle theo doan, glossary/LLM + them model thay the, cap nhat app (SYS-03). SYS-04 da trien khai tren dw/queue, con nghiem thu nhu muc 2; cat khong thuoc batch.

## Cap nhat 2026-12-03 (M4)
1. Dang cho Codex reset (13:10:57): glossary + soft subtitle theo doan -> kiem + gop (da hen 13:15).
2. Dong goi portable voi ffmpeg essentials (packaging/Build-Portable.ps1 -FfmpegSource <bin essentials>) + chay lai ACCEPTANCE tu dong sau khi ma chot.
3. Anh: cap khoa cong khai phat hanh (SYS-03) khi muon dung cap nhat app; kiem tay: hang doi hang loat, live theo ung dung (ung dung that), cua so moi co du 3 nut.
