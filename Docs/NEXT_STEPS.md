# NEXT_STEPS

Cap nhat: 2026-12-03 (sau M4). Lich su cac dot nam o PROJECT_STATE.md; file nay chi liet ke viec CON LAI.

## Sau v1.0.9
- Chu du an: cap nhat 1.0.9 -> Cai dat > Model & Tai nguyen -> Cai / sua runtime AI (xong thi Kiem tra runtime) -> tick model -> Tai model da chon. Bao ket qua (thoi gian, loi pip, CUDA).
- Co the lam: tai model song song that (worker cho nhieu DownloadModel), tim nguyen nhan Runtimes\ai/Models mat (khong nghi do app: ModelManager chi xoa thu muc model cua no), them canh bao khi Runtimes bi mat luc khoi dong.
## Sau v1.0.8
- Chu du an thu lai chup cuon pop-up 'The le' (playerduo.net). Neu van loi: ghi thoi gian moi lan Append tren giao dien that va luu khung dau vao de phan tich (cong cu: probe doc PNG + ScrollStitcher.Append).
- Co the lam: ghep nen dung yen khong co duong noi (lay mot lop nen tu khung dau, chi ghep lop cuon).
## Sau v1.0.7
- Chu du an: cap nhat len 1.0.7, mo app 1 lan (Run key tu them --tray: kiem tra bang Get-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run), khoi dong lai Windows, xem app chi o khay.
- Neu van hien cua so: xem Task Manager > Startup apps co nhieu muc NeveMedia khong (Startup folder, Task Scheduler, ban cai khac).
## Sau v1.0.6
- Chu du an: thoat NeveMedia o khay (ban cu chay quyen Administrator) roi cap nhat len 1.0.6; sau cap nhat kiem tra Task Manager cot 'Elevated' khong bat (xac nhan runasoriginaluser), thu mo video khi app dang chay.
- Neu van chay quyen cao: doi sang Run key / cach mo lai khac (explorer.exe de ha quyen), hoac cho phep pipe cho cung user moi muc toan ven.
## Sau v1.0.5
- Tim test Windows chap chon (gap o lan chay dau day du khi 1.0.4 va 1.0.5): chay bo Windows nhieu lan voi --logger trx de bat ten.
- Can nhac: thu muc luu mac dinh khong nam trong thu muc bi CFA bao ve (vi du Downloads), hoac kiem tra ghi truoc khi hien hop thoai de goi y som.
## Sau v1.0.4
- Chu du an thu chup cuon 1.0.4 so voi Feishu; neu van giat: do tren giao dien that (log thoi gian moi lan Update), can nhac xem truoc tang dan thay vi dung lai ca anh, hoac chup bang Windows.Graphics.Capture thay GDI BitBlt.
## Sau v1.0.3
- Chu du an: cap nhat 1.0.2 -> 1.0.3 (tu dong hoac tay), bat/tat cong tat 'chay an o khay' 1 lan neu da bat khoi dong cung Windows. Thu thuc te: khoi dong lai may, dang xuat/tat may khi app o khay.
- Co the them: tuy chon 'hoi truoc khi an' lan dau, bieu tuong khay khi dang quay.
## Sau v1.0.2
- Chu du an: End task tien trinh NeveMedia cu, chay tay NeveMedia-Setup-1.0.2.exe; sau do thu cap nhat tu dong bang ban 1.0.3 (E2E that tren ban cai moi nguoi dung, kem UAC).
- Can nhac: bo cai im lang cho cai dat HKLM can UAC, khong hien neu tien trinh cap nhat chay nen - theo doi phan hoi.
## Sau phat hanh v1.0.0
- Chu du an: sao luu ~/NeveMedia-Secrets/release-signing.pem. Cap nhat 1.0.1+: doi <Version> trong Directory.Build.props, viet packaging/release-notes/<ver>.md, chay packaging/Publish-Release.ps1 (-DryRun truoc).
- Tuy chon: ky Authenticode cho bo cai (tranh SmartScreen); nghiem thu tay installer che do moi nguoi dung (UAC); GPL (ffmpeg/libmpv) va NLLB CC-BY-NC da ghi o THIRD_PARTY_NOTICES.md.
## 1. Anh kiem bang mat / may that (Claude chi kiem duoc bang hanh vi + pixel + do that tren may nay)
- Quay that co bat Camera: hinh camera hien tren man hinh o goc da chon VA video ra dung 1 PiP; 4 goc x 3 co, 2 camera, camera bi app khac chiem (fallback + canh bao vang), tat 'Hien xem truoc camera khi quay'.
- Hang doi hang loat (menu Cong cu): them nhieu file (ten tieng Viet), nen + phu de chay cung luc, huy/thu lai, thoat app khi dang chay (xac nhan), live dang chay -> job phu de cho.
- Phu de truc tiep theo ung dung (tab Truc tiep > nguon 'Ung dung'): thu voi ung dung that (trinh duyet, trinh phat), ung dung dong giua chung.
- Thuat ngu (Cai dat > Phu de AI > Dich phu de): them/sua/xoa, nhap/xuat CSV (hop thoai file), xoa nhieu; dich file voi NLLB va Qwen xem thuat ngu co dung va cau khong bi hong.
- Xuat video co phu de: soft subtitle theo doan (cat nhanh/chinh xac) - mo file ket qua trong player/VLC, kiem phu de khop hinh.
- Nen H.265 theo dung luong (preset p1): xem chat luong hinh co chap nhan duoc khong (chua do VMAF).
- Thanh muc am thanh khi quay; DPI/nhieu man hinh (checklist trong PROJECT_STATE muc 'Dot 5 DPI'); phim tat Ctrl+Shift+A trung Feishu.
- Moi cua so moi co thu nho/phong to/dong (da kiem bang render-check; anh nhin lai).
- Nghiem thu: 14 buoc trong ACCEPTANCE.md + dien COMPATIBILITY.md.

## 2. Bi chan / can dieu kien
- Cap nhat app (SYS-03, dw/ghupdate): chu du an cung cap khoa cong khai vao ReleasePublicKey.Pem (hien rong, van kiem release nhung chan cai); tao installer + manifest ky cho tag v<version> tren nolan129/NeveMedia theo contracts/Update/README.md. Can UAT Inno Setup/UAC/cai de/tu mo lai va build lai co NuGet de dat 0/0; khong con cap nhat portable.
- AudioGap native: ScreenRecorderLib 7.0.1 khong du tin hieu phan biet im lang va dut luong; can nguon tin hieu tin cay hoac doi thu vien quay.
- Google NMT/Gemini (dich + thuat ngu): chua thu that (can key cua anh).
- Test chap chon FailedStartDisposesHostAndAllowsAnotherStart/meter lifecycle: thinh thoang timeout 20 s khi may ban (khong phai deadlock da chung minh); render-check 'text input preserves player key' phu thuoc focus ban phim (loi neu cua so khac lay focus luc dang chay).

## 3. Viec co the lam them
- Them model dich thay the (chua lam: ADR M3b-0 cho thay khong model lon nao thang ro rang NLLB-600M/Qwen3-4B; can bang chung moi truoc khi them).
- Phu de khi quay live (da bo, dung phu de offline sau quay).
