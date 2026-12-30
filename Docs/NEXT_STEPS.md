# NEXT_STEPS

Cap nhat: 2026-12-03 (sau M4). Lich su cac dot nam o PROJECT_STATE.md; file nay chi liet ke viec CON LAI.

## Phu de truc tiep (1.0.18, phat hanh 2026-12-30)
- Chu du an xem thu mot phim that voi phu de truc tiep (am thanh he thong), nhat la canh thoai nhanh.
- Chu du an cap nhat 1.0.17 -> 1.0.18, roi bam Ctrl+Alt+L khi xem video toan man hinh tren trinh duyet: phai thay khung bao "Dang bat...", "dang nghe" de len video.
- Co the lam: loi "Worker AI gap loi" khong noi ly do that (vi du thieu DLL CUDA); nen dua ma loi cua worker vao thong bao.
- Chua do: engine dam may (Google: worker chi dich cau da chot, chua dich cau dang noi), tieng Nhat/Han, phim tieng Trung that, luc GPU ban (game).
- Tuy chon sau do: engine Gemini Live Translate (gui am thanh ra ngoai; chua goi that).
## UU TIEN (2026-12-23)
- Nhieu man hinh, con chua thu: hai man hinh khac DPI, 3 man hinh tro len, quay lau, rut man hinh khi dang quay ca hai.
- Do lai thoi gian bat dau quay tat ca man hinh luc may ranh (luc may ban 2-8 s, mot man hinh 1,6-5,8 s); neu van cham thi tim cach khoi tao san nguon thu.
- Khoi dong lai Windows, thu menu chuot phai cua khay va phim nong (1.0.15 da cap nhat tu dong xong).
- Con chua xac nhan rieng tren 1.0.12: keo tha, Unikey, man hinh 150%.
- Sau giai doan 2: xem lai co dang lam giai doan 3-5 khong (RUST_MIGRATION_PLAN muc 5).
- Repo va app da ve lai o E: (SSD moi, 2026-12-30): E:\02_NEVE-studio\01_Projects_and_Software\NeveMedia va E:\SOFTWARE\NeveMedia. Ban tren F: khong con.
## Sau v1.0.11
- Chu du an cap nhat 1.0.10 -> 1.0.11 roi quay thu ngay trong app do bo cai mo lai (khong tu mo lai), hop thoai video phai hien va khong co canh bao 80%.
- Chap chon khi may tai nang: SubtitleJobTests.ProgressAndCancellationKeepReceivedCues (doc Status luc con 'Dang huy...'); testhost cua bo Windows sap 1 lan (01:06, chua ro ly do). Luu y: dotnet test van in 'Passed!' khi testhost sap => phai xem tong so test va 'Aborted'.
- Test Windows chay song song luc may ban se hong 1 test ngau nhien (SharingTests.BusyRetries..., PhaseTwoCaptureTests.Closing_translation..., NativeClipboardTests...), ban cu cung vay. Chay tuan tu: dotnet test ... -- xUnit.MaxParallelThreads=1 xUnit.ParallelizeTestCollections=false.
## Sau v1.0.10
- Chu du an cap nhat 1.0.9 -> 1.0.10 roi xem: bang Quay, o tick trong Cai dat, quay vung + quay toan man hinh (vi tri, kich thuoc, keo hop, tam dung/dung).
## Hy-MT3-1.8B-GGUF (2026-12-16) - TAM HOAN theo chu du an; chi giu ghi chu danh gia, thu muc thu nghiem da don sach
- Model: tencent/Hy-MT3-1.8B-GGUF, Apache-2.0, kien truc hunyuan-dense, co tieng Viet (102 ngon ngu). Commit 02969629feae5b30a9c084179517a5de188f8862. Hy-MT3-1.8B-Q4_K_M.gguf 1348432160 B sha256 bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942 (da tai that va doi chieu khop); Q8_0 1908528448 B sha256 03e246991a57d31fe01ac203331e032eabd327ffd0098e570411b811f6119af8. Context khuyen nghi 8192; goi y: temperature 0.7, top_p 0.6, top_k 20, repetition_penalty 1.05.
- May chu du an (RTX 2060 6 GB, i5-8600K AVX2 khong AVX-512, 32 GB RAM): thu that voi llama-cpp-python tu abetlen.github.io/llama-cpp-python/whl: ban cu124 (0.3.37) va ban cpu (0.3.38) CRASH 0xc000001d (lenh CPU khong hop le, dung AVX-512) ngay ca khi n_gpu_layers=0; ban VULKAN 0.3.38 CHAY: nap 1.2 s, VRAM +1.7 GB (1.4->3.1 GB), ~28 token/s trung binh (cau thuong 0.2-0.3 s; 2 cau cham 1.6 s va 3.7 s, nghi la bien dich shader lan dau - chua xac minh), che do CPU cua cung ban cai ~15 token/s (1-2 s/cau). Dich thu 5 cau en->vi va 3 cau zh->vi: tu nhien, giu dung so/ten/phim tat (Ctrl+C, 25%, 31/12/2026).
- Worker hien chi chay CTranslate2 (NLLB, Qwen), KHONG chay GGUF => them muc vao model-manifest.json ma khong co engine la vo ich. Can: engine llama.cpp trong worker (kind moi), cai llama-cpp-python (ban Vulkan, pip --extra-index-url, can mo rong bo doc requirements + AiRuntimeInstaller), thu tu thu ban GPU->CPU vi wheel dung san co the crash tren CPU khac, prompt Hy-MT3 (+thuat ngu), engine id moi + UI chon engine, test. Chua so sanh chat luong voi NLLB/Qwen.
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
