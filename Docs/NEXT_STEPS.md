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
- SYS-03 (dw/update): can khoa cong khai phat hanh P-256 SPKI PEM tai `src/Desktop/Services/Update/ReleasePublicKey.cs` (hien rong -> tu choi verify/tai/cai). Sau khi co khoa: build lai, chay lai build 0/0 voi NuGet truy cap duoc va kiem GUI portable that (Cai dat > Gioi thieu, busy/idle, restart). Code + test/script da co; bang chung o PROJECT_STATE muc SYS-03.
- AudioGap native: ScreenRecorderLib 7.0.1 khong du tin hieu phan biet im lang va dut luong. Duong canh bao da noi san; can nguon tin hieu tin cay hoac doi thu vien quay.
- Dong goi portable: tai ffmpeg essentials roi chay `packaging/Build-Portable.ps1 -FfmpegSource <thu muc>` (goi mau hien 352 MB voi ffmpeg full), sau do chay lai ACCEPTANCE.
- Nut Dich voi Google/Gemini: chua thu that (can key cua anh).
- Test chap chon `FailedStartDisposesHostAndAllowsAnotherStart`/test meter lifecycle: thinh thoang timeout 20 s khi may ban (50/50 pass rieng le, 1/700 timeout khi chay ca nhom); khong phai deadlock da chung minh, 1.3-18.2 s theo tai may. Neu gap lai khi may nhan roi: dieu tra tiep (khong tang watchdog de che).

## 3. Viec lon de sau (M4)
Phu de truc tiep theo tung ung dung (process loopback), xuat soft subtitle theo doan, glossary/LLM + them model thay the, nen/cat batch queue (SYS-04). SYS-03 da co implementation; dieu kien phat hanh o muc 2.
