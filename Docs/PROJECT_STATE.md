# PROJECT_STATE

## Phat hanh v1.0.18 (2026-12-30) - bat phu de truc tiep ro rang
- main = ee89c35; chi tiet o muc duoi. Bo cai (NeveMedia.iss) khong doi so voi 1.0.16 nen khong thu lai cai de/go.
- Release da xac minh: nhap truoc, tai nguoc ve va tai cong khai, SHA-256 c6f54bff..., chu ky bang khoa cong khai trong app; dung ban phat hanh: render-check 512, --screens-only 19, mo video.
- Chay that ban phat hanh tren desktop an (runtime + model that, NLLB): bat -> "dang nghe" sau 8-9 s, co phu de tu am thanh he thong that, tat duoc.
- Chua thu: tu cap nhat 1.0.17 -> 1.0.18 tren may that; dich live qua Google voi phim that.

## Bat phu de truc tiep: het im lang khi khong chay (2026-12-30) - XONG, nam trong 1.0.18
- Nguyen nhan: app chi hoi runtime AI mot lan luc mo; cai runtime xong thi Ctrl+Alt+L van bi bo qua, thong bao nam trong cua so app bi video toan man hinh che.
- Da sua: moi lan bat deu hoi lai runtime (LiveSubtitleViewModel.ToggleAsync), cai runtime xong thi trang Truc tiep tu lam moi; khung phu de bao dang bat (so giay), dang nghe, da tat, hoac ly do khong bat duoc; menu "Bang phu de truc tiep..." o ca app C# va trinh phat Rust; bo dong chu sai "chua ket noi".
- Kiem: C# 130 + 933 + 935 dat, Rust 23, self-test 227, render-check 512, --screens-only 19. Chay app that tren desktop an: thieu runtime -> bao ly do; runtime xuat hien khi app dang mo -> bam lai la chay, worker len, tat duoc.
- Chua thu: khung bao de tren trinh duyet toan man hinh that.

## Phat hanh v1.0.17 (2026-12-30) - phu de truc tiep khong mat cau dich, nhanh hon
- main = 7f66e8b; chi tiet o muc duoi. Bo cai (NeveMedia.iss) khong doi so voi 1.0.16 nen khong thu lai cai de/go.
- Release da xac minh: nhap truoc, tai nguoc ve va tai cong khai, SHA-256 92ec51a4..., chu ky bang khoa cong khai trong app; dung ban phat hanh: render-check 510, --screens-only 17, mo video, chay that worker AI trong goi (turbo + NLLB, GPU). C# 130 + 933 + 931 dat.
- May chu du an (2026-12-30): da len 1.0.17, cai lai runtime AI, model turbo + NLLB chep tu thu muc du an; chay thu worker + runtime + model da cai voi en.wav: 4/4 cau co ban dich, moi luot nhan dang <= 0,33 s.
- Chua thu: phim dang phat that qua am thanh he thong.

## Phu de truc tiep: het mat cau dich, nhanh hon (2026-12-30) - XONG, nam trong 1.0.17
- Worker (live.py, mt.py, asr.py): VAD co 1,5 s ngu canh + ghep 0,6 s truoc luc bat tieng; tach tung cau roi moi dich NLLB; dich ca cau dang noi; chot cau ngay khi hai lan nhan dang cung thay het cau; live khong bo ban dich vi nghi sai ten/so; gioi han thu lai cua Whisper.
- Khung phu de: cau moi day cau truoc len (2 dong, tam 3 dong khi cau cu nhat chua kip doc), chu dai thi khung cao dan len, khong cat "…".
- Do cung cach truoc/sau: LiveSession that + turbo + NLLB tren GPU, 3 doan phim tieng Anh, 14 phut, dung toc do that, bom PCM truc tiep (khong qua WASAPI); phan "doc kip" la mo phong khung phu de tu log:

| | His Girl Friday | Charade | Tears of Steel |
|---|---|---|---|
| Giu duoc so tu (so voi chay ca file) | 81,0 -> 91,7% | 94,1 -> 96,9% | 83,7 -> 92,2% |
| Cau chot thieu ban dich | 4/85 -> 0/102 | 7/93 -> 0/84 | 1/63 -> 0/40 |
| Noi xong -> co ban dich, p50 / p90 (s) | 2,20/4,21 -> 1,16/1,98 | 2,19/4,91 -> 0,86/1,30 | 1,58/3,52 -> 1,08/1,66 |
| Doc kip (17 ky tu/s) | 46 -> 97% | 34 -> 96% | 85 -> 100% |
| Cau bia kieu "Thank you" | 1 -> 1 | 3 -> 2 | 21 -> 1 |

- Khong rot audio, hang doi cao nhat 2,0 s. Test: Python 320; C# 130 + 933 + 931 dat, 12 bo qua, self-test 225, render-check 510, --screens-only 17; chay that host C# + worker + model (NM_AI_TESTS=1): 6 dat, gom test live moi en/zh.
- Danh gia vuilabsai/luna-translator: khong nhung (khong co model, chi chuyen am thanh len dam may, chua co ban Windows).

## Phat hanh v1.0.16 (2026-12-26) - chup va quay tat ca man hinh, vung tran qua nhieu man hinh
- main = cb5c09a; chi tiet tinh nang o muc duoi. Bo cai (NeveMedia.iss) khong doi so voi 1.0.15 nen khong thu lai cai de/go.
- Release da xac minh: nhap truoc, tai nguoc ve va tai cong khai, SHA-256 6c40e172..., chu ky bang khoa cong khai trong app; dung ban phat hanh: render-check 510, --screens-only 12, mo video, quay that ca hai man hinh va vung tran bang worker trong goi (SSIM 0,991-0,994).
- May chu du an da chay 1.0.16; chu du an xac nhan keo vung bang chuot qua hai man hinh chay tot (2026-12-26).

## Chup / quay tat ca man hinh, vung tran qua nhieu man hinh (2026-12-26) - XONG, nam trong 1.0.16
- Lop phu chup: nut "Tat ca man hinh" (Ctrl+A, chi hien khi co >=2 man hinh), vung keo/doi co/di chuyen qua man hinh khac, chu thich ve vat qua cho noi. Trang Quay: nguon "Tat ca man hinh" cuoi danh sach; cua so chon vung phu moi man hinh va tu chon nguon theo vung.
- Hinh hoc o Services/Capture/DesktopArea.cs (ham thuan); worker: DesktopCapturePlan.cs chia hinh chu nhat thanh tung manh DisplayRecordingSource; giao thuc them nguon Desktop.
- Test: C# 932 + 130 + 927 dat, 11 bo qua; self-test 225, render-check 510. Rust khong doi, khong chay lai.
- Thu them: `--self-test --screens-only` mo lop phu, cua so chon vung va vien quay that tren desktop an (12 kiem tra, anh o src/Desktop/artifacts/screens-*.png). Quay that qua worker cua app tren 2 man hinh: ca hai 3456x1080, vung tran 1500x900, vung co cho trong 900x500; khung hinh khop anh chup cung luc (SSIM 0,97-0,998), tam dung/tiep tuc dat.
- Thoi gian bat dau quay khi may tai 60-100%: mot man hinh 1,6-5,8 s (6 lan), nhieu man hinh 2,0-8,1 s (9 lan); chua do duoc luc may ranh.
- CHUA: hai man hinh khac DPI, 3 man hinh tro len, quay lau, rut man hinh khi dang quay ca hai.

## Phat hanh v1.0.15 (2026-12-24) - bo go cai dat dong app va khay truoc khi xoa
- NeveMedia.iss (CloseRunningApp, Restart Manager): go cai dat khong con sot NeveMediaPlayer.exe khi khay dang chay. main = 1f2bd0b, ma ung dung giong 1.0.14.
- Thu voi AppId rieng: cai bang kich ban 1.0.14, cap nhat len 1.0.15 khi app + khay dang chay, go ra sach; ban NeveMedia khac dang mo khong bi dong.
- Release da xac minh: nhap truoc, tai nguoc ve va tai cong khai, SHA-256 0132709c..., chu ky bang khoa cong khai trong app, render-check va mo video bang dung ban phat hanh.
- May chu du an da len 1.0.15 bang tu cap nhat (tu 1.0.13). Chua thu: go khi dang quay.

## Phat hanh v1.0.14 (2026-12-24) - khay va phim nong nhe, luon san sang, cong tac khong doi mau
- Gom Rust giai doan 2 (muc duoi), sua mau cong tac, bo tuy chon CloseToTray. main = 10d82ab.
- Thu bo cai voi AppId rieng (file dung ban phat hanh): 1.0.13 -> 1.0.14 khi khong chay; cai de khi C# + khay cung chay va khi chi co khay: Restart Manager tu dong ca hai, exit 0, khong doi khoi dong lai may, mo lai chay. Chua thu: ban 1.0.13 DANG CHAY tu cap nhat len 1.0.14, bo cai tu mo lai app (/RELAUNCH=1), UAC.
- Release da xac minh: nhap truoc, tai nguoc ve va tai cong khai, SHA-256 01540d21..., chu ky bang khoa cong khai trong app, render-check va mo video bang dung ban phat hanh.
- Loi nho cua 1.0.14: go cai dat khi khay dang chay thi con sot NeveMediaPlayer.exe va khay van chay; da sua o 1.0.15.

## Rust giai doan 2 (2026-12-23) - khay, phim nong, khoi dong cung Windows: XONG, nam trong 1.0.14
- Khay la tien trinh rieng `NeveMediaPlayer.exe --tray` (rust/nm-app/src/tray.rs, hotkey.rs): bieu tuong, menu, phim nong, ~12 MB RAM (C# ~190-230 MB). C# (Services/TrayAgent.cs) noi vao qua pipe NeveMedia.Tray.<suffix>: khi C# chay thi C# giu phim nong, C# ket thuc thi khay lay lai. Khong co trinh phat ben canh (ban dev) thi C# tu hien khay nhu cu.
- C# tu thoat sau 5 phut khong co cua so va khong co viec (Services/IdleExit.cs); khay mo lai khi can. `--tray` chi bat khay roi thoat; `--background` chay an cho lenh; `--maintenance` (khay goi 2 phut sau khi bat va moi 24 h) khoi phuc/don dep roi thoat.
- Cong tac "Luon san sang de chup, quay tuc thi" (Cai dat > tab dau; khoa app.keepReady, mac dinh TAT): bat thi C# khong tu thoat va khay nap san C# khi khoi dong cung Windows. Thu that: bat -> khong thoat sau 330 s, chup lan dau 0,6 s, ~140-200 MB RAM; tat lai -> thoat sau 299 s.
- Cong tac (ToggleSwitch) khong con doi mau khi re/nhan chuot: Theme/Dark.xaml ghim ca mau PointerOver/Pressed; render-check gia lap re chuot va so mau.
- Bo tuy chon CloseToTray: dong cua so chinh luon thu ve khay, thoat han bang "Thoat" o khay. Gia tri app.closeToTray cu trong DB bi bo qua (da thu voi gia tri "false").
- Cua so cong cu (Cat, Cai dat, Phu de, Hang doi, sua ban quay...) mo rieng khi cua so chinh dang an hoac thu nho (ShellWindows.Open).
- Cap nhat, Cai dat van la phan C#; khay dong duoc boi Restart Manager cua bo cai (thu truc tiep: 0,14 s).
- Da thu that voi ban dong goi, du lieu rieng: phim that, chup, quay va mo cua so sua, mo Cat rieng, Thoat, mo dung luc C# dang thoat, tu thoat 299 s. Chup khi C# chua chay: 1,4-1,9 s (may tai 100%; co lan 6,7 s), khi dang chay 0,2 s; anh man hinh duoc chup som, truoc khi C# khoi dong xong.
- Test: Rust 23; C# 932 + 127 + 910 dat, 11 bo qua (RecordingBorderWindowTests chap chon nhu o 1.0.13: co lan hong trong bo day du); self-test 217, render-check 502.
- CHUA: khoi dong lai Windows, menu chuot phai cua khay bam tay, phu de truc tiep tu khay voi model that.

## Chuyen repo E: -> F: (2026-12-23) - XONG
- Chep du 24.402 file (31,9 GB, ca model, bo cai cu, nhanh backup/pre-publish chua day), so SHA-256 tung file khop, git fsck sach. 11 symlink trong poc/PoC5-AI/models thay bang hardlink (symlink can quyen quan tri).
- Build va test tu F: dat: C# 1.963, Rust 19. SubtitleJobTests.ProgressAndCancellationKeepReceivedCues hong 1 lan, chay lai dat (test theo thoi gian).
- poc/PoC5-AI/venv van tro Python o E:\SOFTWARE\Python; can dung lai thi tao venv moi.

## Phat hanh v1.0.13 (2026-12-23) - tu sua lien ket mo file khi doi thu muc cai
- FileOpenRegistration (Infrastructure.Windows/Sharing), goi khi C# khoi dong: khoa HKCU ...\Applications\NeveMedia.Desktop.exe hoac NeveMediaPlayer.exe tro toi file khong con thi tro lai NeveMediaPlayer.exe cua ban dang chay. Khong tao khoa moi, khong chiem khoa cua ban khac con ton tai, bo qua ban dev (khong co trinh phat ben canh).
- Ly do: chu du an cai lai tu E: sang F:, khoa cu van tro E: nen bam dup .mp4 hong.
- Test: C# 1.963 dat, 11 bo qua (RecordingBorderWindowTests hong 1 lan, chay lai dat); ghi registry that da thu tren nhanh tam cach ly.
- Chu du an bao bam dup video mo duoc (2026-12-23), nhung may van cai 1.0.12: .mp4 va .mov da gan sang NeveMediaPlayer.exe (chon lai trong Windows); .webm van qua khoa cu tro E:. Phan tu sua cua 1.0.13 CHUA duoc xac nhan tren may that.
- Release da xac minh: nhap truoc, tai nguoc ve, SHA-256 ac30789b..., chu ky bang khoa cong khai trong app, render-check va mo video bang dung ban phat hanh, tai cong khai.
## Phat hanh v1.0.12 (2026-12-23) - trinh phat Rust trong bo cai, khoi dong C# nhanh hon
- Bo cai kem NeveMediaPlayer.exe (cargo trong Build-Installer.ps1, giay phep o licenses\rust-crates.txt), ReadyToRun cho Desktop; 257 MB. Da gop main (393c913); release da xac minh: nhap truoc, tai nguoc ve, SHA-256 c81d8a1e..., chu ky bang khoa cong khai trong app, render-check va mo video bang dung ban phat hanh, tai cong khai.
- File gan voi NeveMedia.Desktop.exe (HKCU Applications\NeveMedia.Desktop.exe, vi du .mp4 tren may chu du an) van dung: Program.Main chuyen file sang trinh phat truoc khi nap WPF (PlayerHandoff), them ~0,3 s. Khong co trinh phat ben canh thi C# mo nhu cu.
- Khoi dong C#: tao khay o ContextIdle, quet thiet bi am thanh o ApplicationIdle, lenh tu trinh phat o Input (chay truoc hai viec kia). SSD: cua so chinh 1,4-1,8 s (truoc 3,0-4,8), CPU ~3,2 s (truoc ~5), bam Cat khi C# chua chay ~3 s (truoc 4-6).
- Thu bo cai that voi AppId rieng: cai, mo qua ca hai exe, cap nhat de khi trinh phat dang chay (WM_ENDSESSION -> tu dong), go sach va giu du lieu.
- Test: Rust 19 dat; C# 1.962 dat, 11 bo qua (chay tuan tu); render-check 500, self-test 217.
- Chu du an da cai 1.0.12 vao F:\SOFTWARE\NeveMedia (chuyen khoi E:) va bao chay tot (2026-12-23). Chua co ket qua rieng cho keo tha, Unikey, DPI 150%.
## Rust giai doan 1 (2026-12-23) - trinh phat DA VIET, nam trong 1.0.12 (xem tren)
- rust/: nm-player (libmpv nap dong, 1 luong giu moi lenh mpv), nm-storage (chi doc metadata.sqlite + player-recent.txt rieng), nm-app = NeveMediaPlayer.exe (17 MB; Slint 1.19.1 renderer software, video trong HWND con, menu that cua Windows).
- Du: mo/keo tha/gan day, phat, tua, tung khung, toc do, lap, track tieng/phu de, tai phu de, ti le, luon tren cung, chup khung, toan man hinh tu an thanh dieu khien, chon doan vao/ra, phim tat nhu ban C#, 1 cua so duy nhat.
- Noi voi C#: lenh "shellcmd" (JSON) tren pipe SingleInstance (ShellRequest.cs, ShellRequestRunner.cs): capture, live, settings, models, recent, batch, editor, subtitles, export-subtitled, opened. App C# chua chay thi mo bang --tray. Ban C# cu (<=1.0.11) khong hieu lenh => chi mo file/dua cua so len.
- Sua loi co san cua C#: lan dau mo cua so Cat bi mat doan da chon (MediaEditorGateway.Open doc PendingRange sau khi view moi da xoa).
- Do tren SSD, video 1080p: khung hinh dau 0,74-0,78 s (may ban 0,8-1,0; lan chay dau 1,4); RAM ~170 MB (C# ~300), khong mo video 38 MB; CPU 10 s phat 0,8-1,1 s (C# 1,5).
- Test: Rust 19 dat; C# 1.961 dat, 0 loi, 11 bo qua (opt-in). Da chay that noi 2 app bang ban C# rieng (du lieu rieng): Cat dung doan, Cai dat, Phu de, Hang doi, Xuat phu de deu mo.
- CHUA thu: keo tha that, luu khung qua hop thoai that, man hinh that o DPI 150% (chi gia lap 1,5), Unikey that, lop phu trong suot (chuyen sang dau giai doan 4), noi voi app 1.0.11 that dang chay (chi gia lap).
- Da biet: chuc nang goi sang C# van hien ca cua so chinh C#; phu de AI tao xong phai tu tai vao trinh phat Rust.
## Kiem tra khoi dong cham + phuong an Rust (2026-12-23) - CHUA sua ma nguon
- NGUY CO: o E: (Hitachi HTS543225A7A384, chua ca ban cai lan repo nay) bi Windows bao Predictive Failure; 15 canh bao disk event 52 trong 30 ngay. Can sao luu va chuyen khoi o nay.
- Nguyen nhan mo video lan dau cham, theo thu tu anh huong: (1) app cai tren o E: la HDD cu: lan chay dau 46 s, cung ban do tren SSD C: ~4-8 s. (2) Ma khoi dong lam tuan tu truoc khi hien cua so: tao ContextMenuStrip/NotifyIcon ~0,55 s (DesktopHost), quet thiet bi am thanh + tien trinh cho phu de live ~0,75 s (CompositionRoot, live.RefreshAsync). (3) Ban phat hanh khong bat ReadyToRun: JIT ~5.000 phuong thuc, ~1 s CPU. (4) libmpv 116 MB nap lan dau: 2-3 s tren HDD.
- Ban thu (thu muc tam, da bo): hoan (2) toi sau khi hien cua so, bat ReadyToRun, kiem single-instance truoc khi nap WPF, nap truoc libmpv => SSD 3,1 -> 2,1 s, CPU 3,9 -> 2,6 s. Khong cai thien lan chay dau tren HDD. Chua chay bo test voi ban thu.
- Phuong an Rust: Docs/RUST_MIGRATION_PLAN.md (de xuat, cho duyet). Rust toi gian + libmpv: ~0,8 s, RAM ~150 MB (ban hien tai ~300 MB).
## Phat hanh v1.0.11 (2026-12-23) - quay xong khong mo duoc video, bao 'untrusted mount point' + canh bao 80% sai
- Nguyen nhan (tai hien duoc): Inno Setup 6.7 bat Windows RedirectionGuard cho chinh no, app do bo cai mo lai ke thua co nay (PID cua chu du an: flags=1) => khong di qua duoc symlink WinGet\Links\ffmpeg.exe (loi 448). RecordingFinalizer (Recorder.Worker) chi tim FFmpeg trong PATH, bo qua ban kem app o Tools\.
- Sua: MediaToolLocator (moi, chung cho worker va FfmpegLocator): Tools\ cua app truoc (worker chay tu <app>\Recorder), roi PATH; symlink duoc giai tung nac thanh file that. FFmpeg/ffprobe khong khoi dong duoc => van xuat MP4 (fragmented) thay vi mat ban quay. NeveMedia.iss mo app qua explorer.exe (khong ke thua co).
- Canh bao 80%: admission luon giu cho ca phan dung luong con lai nen Warn bat ca khi cache gan trong. Nay chi tinh dung luong that (usedBefore + dang quay).
- Kiem: chuong trinh thu bat RedirectionGuard: cach cu loi y het, cach moi OK voi 3 ban quay hong cua chu du an; bo cai gia lap (AppId rieng): cu flags=1, moi flags=0. Test: loi 932, recorder 127, Windows 892 (dat o 1 lan chay rieng; 2 lan chay khi may tai nang: 1 lan testhost sap khong ro ly do, 1 lan SubtitleJobTests chap chon), render-check 500.
- 3 ban quay hong (00:55:01, 00:55:54, 00:57:35) da xuat MP4 vao Downloads\NeveMedia - khoi phuc 2026-12-23; capture.partial goc giu nguyen.
- Release v1.0.11 da xac minh (draft truoc, SHA-256, chu ky bang khoa cong khai trong app, ban Release render-check OK, tai cong khai).
- CHUA: quay that bang tay tren 1.0.11; cap nhat that kieu moi nguoi dung (UAC) qua bo cai moi.
## Phat hanh v1.0.10 (2026-12-23) - icon bang quay, o tick, hop tam dung/dung
- Icon loa/mic/chuot/mui ten trong bang Quay bi den: SymbolIcon tao bang C# gan thang vao Content khong ke thua Foreground. Sua: RecordingBar.Icon boc trong Border (khong Measure som: se cat net).
- O tick mat vien khi re chuot: brush hover/pressed cua WPF-UI trong suot. Sua o Theme/Dark.xaml (hover/pressed = mau binh thuong), gom ca nut tron. Do pixel: truoc 396 diem doi, sau 0 (o tick).
- Hop quay vung qua to va tran man hinh: style Window mac dinh cua WPF-UI ep MinWidth/MinHeight 460x320. Sua: MinWidth/MinHeight = 0; hop 1 hang 312x44 DIP; hop noi (quay toan man hinh/cua so) 340x44. Ca hai mo o goc tren phai WorkingArea cua man hinh dang quay, keo khong ra ngoai duoc.
- Ma: Services/Capture/RecordingBar.cs (moi), RegionRecordingWindows, FloatingRecorderInterop, FloatingRecorderWindow.xaml. Test: loi 930, recorder 124, Windows 892, render-check 500, 0 loi; ban Release (staging) render-check OK. Release v1.0.10 da xac minh (tao draft truoc, SHA-256, chu ky bang khoa cong khai trong app, tai cong khai).
- CHUA: quay that bang tay voi hop moi; man hinh DPI khac 100% (chi co test tinh toan); cap nhat tu dong 1.0.9 -> 1.0.10 tren may chu du an.
## Phat hanh v1.0.9 (2026-12-16) - khong tai duoc model (loi runtime) + tick chon nhieu model
- Hien trang may chu du an: %LOCALAPPDATA%\NeveMedia\Runtimes\ai va Models khong con (nguyen nhan mat CHUA xac dinh; da loai tru Defender - chi co 1 .bat khong lien quan). Python 3.12 van co o E:\SOFTWARE\Python\Python312.
- Loi thiet ke: thong bao 'Mo Cai dat > Model & Tai nguyen de cai runtime' nhung trang do khong co nut cai runtime (chi hien lenh PowerShell khi thieu goi).
- Them: IAiRuntimeInstaller + AiRuntimeInstaller (Infrastructure.Ai): tim Python 3.12 (py -3.12, Registry PythonCore\3.12, thu muc mac dinh; bo qua alias WindowsApps; kiem venv+ensurepip), tao venv %LOCALAPPDATA%\NeveMedia\Runtimes\ai, pip upgrade, pip install -r workers\ai\requirements.txt, kiem import; tien do 4 buoc; huy giet cay tien trinh; khoa AiActivityGate.TryEnterVerification; 1 lan cai tai 1 thoi diem. AiModelsState: ModelRow (o tick), Rows, InstallCheckedAsync (tai LAN LUOT - worker chi 1 tac vu tai; loi 1 model khong dung ca loat, tru RuntimeMissing), InstallRuntimeAsync, CheckedLabel. UI: cot Chon, nut Chon tat ca chua cai / Bo chon / Tai N model da chon / Cai-sua runtime AI. Thong bao loi tro dung nut.
- Test: loi 930 (10 test bo cai), recorder 124, Windows 886 (11 test trang model), render 495, self-test OK; test that opt-in NM_AI_TESTS=1 tao venv that + pip jinja2 trong 53 s. Release v1.0.9 da xac minh.
- CHUA: bam nut tren app that voi bo goi day du 2.3 GB; tai song song that (can doi worker); xem giao dien trang model khi AI da ket noi (render-check chay khong ket noi AI).
## Phat hanh v1.0.8 (2026-12-11) - chup cuon tren pop-up co nen co dinh
- Nguyen nhan (tai hien bang khung that cua playerduo.net, pop-up 'The le'): .rules-content cuon tren anh nen dialog dung yen (rules-panel-desktop.webp) + vai bong tuyet tu troi, thanh cuon an. ScrollStitcher tim dung do lech (60 px, sai so 1.3-1.9) nhung Verify chat loai khung (186/409 hang sai, cho phep 8) => khong bao gio Append.
- Sua: VerifyLayered (chay khi Verify nghiem ngat that bai): diem anh hop le neu khop theo do lech cuon HOAC khop tai cho (lop dung yen); can bang chung da cuon (>=1% diem chi khop khi dich), <=3% diem khong giai thich duoc, <=40% hang sai. So do that: do lech dung 3-12% hang sai/<0.8% diem sai; lech 1 px >53% hang sai/>6.8% diem sai. 5 test hoi quy (lop dung yen + hat troi o 3 muc cuon, chi nen dung yen khong tinh la cuon, noi dung khong lien quan khong ghep). Test: loi 920, recorder 124, Windows 875, render 495, self-test OK. Release v1.0.8 da xac minh.
- Gioi han da biet: anh ghep co duong noi o phan nen trang tri (nen dung yen duoc lay lai moi lan cuon); chua thu chup cuon that bang chuot tren man hinh (chi thu thuat toan tren khung that).
- Run key cua chu du an da tu co --tray sau khi mo 1.0.7 (xac nhan tu lanh).
## Phat hanh v1.0.7 (2026-12-10) - khoi dong cung Windows van hien cua so
- Nguyen nhan: Run key cua chu du an chi la duong dan tran (khong --tray); lenh chi duoc ghi lai khi bat/tat cong tat StartInTray, nen nguoi da bat startup tu truoc 1.0.3 khong bao gio nhan --tray.
- Sua: IStartupRegistration.Refresh() + MainRecordingPreferences.InitializeStorage goi moi lan mo app: chi ghi lai khi entry da ton tai VA (tro dung exe nay HOAC target khong con ton tai); khong bao gio tao entry moi, khong chiem entry tro vao ban khac con ton tai (tranh ban dev/portable cuop startup); loi IO/quyen duoc nuot. 3 test moi. Test: loi 920, recorder 124, Windows 870, render 495, self-test OK; Run key that cua chu du an khong bi dung khi chay test. Release v1.0.7 (255 MB, ffmpeg full) da xac minh asset/SHA-256/chu ky.
- Chua kiem chung: khoi dong lai Windows that de thay app len an o khay; chu du an can mo 1.0.7 mot lan de Run key duoc ghi lai.
## Phat hanh v1.0.6 (2026-12-10) - mo video bao Access denied
- Nguyen nhan: ban dang chay (PID 32724, bat 9/12 9:51) chay quyen Administrator (duong dan tien trinh khong doc duoc tu shell thuong) - nhieu kha nang do bo cai Inno cai kieu moi nguoi dung (UAC) mo lai app bang quyen cao. Lan mo moi (quyen thuong, kem file) ket noi pipe SingleInstance (CurrentUserOnly) bi UnauthorizedAccessException -> catch trong CompositionRoot.Start hien 'Khong thuc hien duoc: Access to the path is denied' (failure.log: NamedPipeClientStream.TryConnect). Chua kiem chung chinh xac ai da khoi dong ban cao quyen.
- Sua: NeveMedia.iss them runasoriginaluser cho 2 muc [Run] (postinstall va RELAUNCH); CompositionRoot bat UnauthorizedAccessException tu ActivateExisting -> thong bao ActivationElevated va thoat gon (code 2), khong ghi failure.log. Tai hien bang ban build moi voi dung file video: thong bao hien dung. Chua thu runasoriginaluser tren may that (can UAC). Test: loi 920, recorder 124, Windows 867, render 495, self-test OK. Release v1.0.6 (bo cai day du ffmpeg ban full, 255 MB, theo yeu cau chu du an); da xac minh asset, SHA-256.
## Ghi chu build 1.0.5 (2026-12-09)
- Bo cai 1.0.5 nang 255 MB (1.0.4: 187 MB) vi thu muc ffmpeg essentials trong %TEMP% da bi don, Build-Installer lang le lay ffmpeg ban full tu WinGet (van GPL v3, co NVENC + libass, chuc nang day du). Da sua: -FfmpegSource khong dung duoc thi build DUNG (throw) thay vi thay the.
- Muon ban gon: tai lai gyan.dev ffmpeg-release-essentials, tro -FfmpegSource vao bin, phat hanh lai.

## Phat hanh v1.0.5 (2026-12-09) - nut luu anh khong hien hop thoai
- Nguyen nhan: Windows Defender Controlled Folder Access chan NeveMedia.Desktop.exe tao Pictures\NeveMedia (Defender event 1123, 2026-12-08 12:43); CreateDirectory nem UnauthorizedAccess truoc khi mo SaveFileDialog, loi chi vao status bar cua cua so chinh dang an o khay => khong thay gi. Hop thoai tren overlay topmost mo dung (da dung chuong trinh thu C# mo phong).
- Sua: CaptureImageOutput.TryPrepareFolder (khong chan hop thoai) + DescribeSaveError (goi y CFA) dung cho chup thuong, chup cuon, anh ghim; loi luu hien MessageBox; MainViewModel.PlatformNoticeRaised -> DesktopHost hien balloon khay khi cua so an. 5 test moi (CaptureSaveFolderTests). Test: loi 920, recorder 124, Windows 867 (1 lan chap chon 1 test, lan 2 cung gap, chay lai dat; chua xac dinh ten test), render 495. Release v1.0.5 da xac minh.
- Luu y: voi CFA bat, luu vao Pictures van bi chan khi ghi file; nguoi dung chon thu muc khac hoac cho phep app trong Windows Security.
## Phat hanh v1.0.4 (2026-12-04) - chup cuon muot hon
- Do (Release): ghep ~30 ms, Preview ~5 ms (1000x800) -> khong phai nut co chai; giat do thiet ke: lay mau toi thieu 150 ms (preview nhay tung buoc lon), ScrollToEnd nhay, Preview copy 4 byte/diem.
- Sua: ScrollCaptureSession lay mau 30 ms (timer 15 ms), ScrollPreviewPanel truot mem bang CompositionTarget.Rendering (easing ~90 ms), ScrollStitcher.Preview copy int + ban do cot (nhanh 2-4x). Test moi: Preview == tham chieu tung diem; buoc nho lien tuc tren noi dung giong van ban van chinh xac tung pixel. Test: loi 920, recorder 124, Windows 862 (1 lan chap chon 1 test, chay lai dat), render 495. Release v1.0.4 da xac minh.
- Chua do do muot tren giao dien that (chi do tinh toan); can chu du an thu va so voi Feishu.
## Phat hanh v1.0.3 (2026-12-04) - chay nen o khay he thong
- Dong cua so = thu ve khay (DesktopHost.HideToTrayAsync: Hide, tam dung phat video, balloon 1 lan/phien, stopLive(false)); thoat that: menu khay 'Thoat' hoac Tep > Thoat. SessionEnding dat exiting=true (Windows tat may / Restart Manager cua bo cai khong bi chan).
- Cai dat: 2 cong tat moi (mac dinh bat): CloseToTray (app.closeToTray; da bo o GD 2, luon thu ve khay), StartInTray (app.startInTray). Run key them ' --tray' khi StartInTray; doi cong tat se ghi lai Run key neu dang bat. --tray: tao HWND (EnsureHandle) khong Show; ban chay thu hai voi --tray thoat im lang; kiem tra cap nhat luc khoi dong cho den khi cua so hien lan dau. Ban cai cu da bat startup chua co --tray (can bat/tat cong tat 1 lan).
- Kiem: test loi 920, recorder 124, Windows 860, render 495, self-test OK; tay: khoi dong --tray khong cua so, ban 2 im lang, mo lai kich hoat, dong -> an, Tep>Thoat tat sach 1 s; bo cai 1.0.3 chay lai im lang /CLOSEAPPLICATIONS khi app dang an o khay: RM 10002 thanh cong, app mo lai. Release v1.0.3 da xac minh (asset, SHA-256, chu ky).
## Phat hanh v1.0.2 (2026-12-03) - sua deadlock khi thoat
- Su co: cap nhat 1.0.0->1.0.1 tren may chu du an (cai moi nguoi dung, E:\SOFTWARE\NeveMedia) khong cai duoc: App.OnExit -> CompositionRoot.Dispose chan UI thread bang Task.Run(...).GetResult() tren cac tac vu tiep tuc tren Dispatcher => deadlock, tien trinh an khong cua so, Restart Manager bao 'could not be shut down', bo cai im lang bo cuoc (dotnet-stack xac nhan UI thread cho trong Dispose).
- Sua: CompositionRoot.WaitWhilePumping (PushFrame + timeout 6/3/3 s) thay GetResult; App.OnExit co watchdog 15 s Kill() (process con AI nam trong job KILL_ON_JOB_CLOSE). Them 2 check render-check (bom Dispatcher, bo qua tac vu ket). Test: loi 920, recorder 124, Windows 859, render 495, self-test OK. Release v1.0.2 da xac minh (asset, SHA-256, chu ky).
- Ban 1.0.0/1.0.1 dang cai van co loi thoat cu: nguoi dung phai End task NeveMedia roi chay tay NeveMedia-Setup-1.0.2.exe mot lan (UAC). Chua E2E cap nhat tu dong 1.0.2 -> ban sau.
## Phat hanh v1.0.1 (2026-12-03)
- Sua: logo thanh tieu de bi cat (PART_Icon cua WPF-UI cao co dinh 16px -> logo 16x16); chup man hinh nhan cua so NeveMedia (DesktopSnapshot chi bo lop phu tool-window/WDA_EXCLUDEFROMCAPTURE cua app); lop phu chup anh tinh khong con WDA_EXCLUDEFROMCAPTURE nen hien trong Win+Shift+S (lop phu quay/cuon van loai khoi anh); bo thong bao 'Hoan don ban tam'.
- Test: loi 920, recorder 124, Windows 859, render-check 493 (them 2 check logo + nhan dien cua so), self-test OK. Release v1.0.1: 2 asset, SHA-256/chu ky khop, manifest bi sua deu bi tu choi.
- Chua thu E2E 1.0.0 -> 1.0.1 (app chi cho 1 ban chay moi phien Windows va app chinh cua chu du an dang mo; kiem tra khoi dong bi gioi han 1 gio/lan). Co so: duong cap nhat da thu that 0.9.0 -> 1.0.0.
## Phat hanh v1.0.0 (2026-12-03) - DA PHAT HANH
- Open source MIT tai https://github.com/nolan129/NeveMedia (public); lich su 114 commit da doi tac gia sang email an cua GitHub (nhanh backup/pre-publish giu ban cu, chi o may nay).
- Release v1.0.0: NeveMedia-Setup-1.0.0.exe (178 MB, Inno Setup, chon thu muc cai) + update-manifest.json (ky ECDSA P-256). Da kiem: tai an danh, SHA-256/size khop, chu ky khop khoa trong app, manifest bi sua (size/sha/url/version/notes/chu ky) deu bi tu choi.
- E2E that: cai 0.9.0 vao thu muc tuy chon -> mo app -> hop thoai cap nhat hien -> Cap nhat ngay -> tai 1.0.0 tu GitHub, cai im lang (~27 s), app tu mo lai 1.0.0; go cai sach. Test: loi 920, recorder 124, Windows 859, Python OK, render-check 488, self-test OK.
- Portable build da bo (Build-Portable/README-portable xoa); icon moi la nut play.
- Khoa ky rieng: ~/NeveMedia-Secrets/release-signing.pem (ngoai repo). MAT = khong phat hanh duoc cap nhat tu dong cho app da cai. Quy trinh: packaging/README-build.md.
## SYS-03 GitHub Releases + Windows installer (2026-12-03, dw/ghupdate)
- Thay cap nhat portable bang nguon nolan129/NeveMedia/releases/latest co dinh, manifest ECDSA P-256 + exe cung tag; go zip/helper va setting URL. Khoa cong khai VAN RONG: kiem duoc release, chan tai/cai.
- Cai dat > Gioi thieu + UpdatePromptWindow Fluent/TitleBar: kiem thu cong, startup mac dinh bat/1 gio/1 lan moi phien/hoan khi ban, bo qua phien ban, ghi chu cuon, tai/huy/tien do. Launch Inno silent + UAC qua shell, kiem lai busy/hash/size, goi ExitCommand cu; cleanup staging bao ve installer da launch.
- Build du phong `dotnet build NeveMedia.sln --no-restore -m:1 -nr:false -p:UseSharedCompilation=false`: 0 loi/10 NU1900 (NuGet audit offline). DUNG nghiem thu 0/0, khong suppress audit. Khong chay toan bo Windows/NativeClipboardTests.
- `dotnet test tests/NeveMedia.Tests/NeveMedia.Tests.csproj --no-build --no-restore --filter FullyQualifiedName~Update`: 52/52; Windows cung lenh/filter: 12/12. HTTP gia, chu ky/hash/size/quota/cancel/junction/startup/ViewModel; khong goi GitHub that.
- `pwsh -NoProfile -NonInteractive -File tests/Update-Scripts.Smoke.ps1`: 6/6; `NeveMedia.Desktop.exe --render-check --update-only`: 24/24, HasWindowButtons va zero binding warning. Bon PNG `src/Desktop/artifacts/update-{prompt,about}-*.png` (prompt 640x560/480x420, About 820/1000); da xem anh, copy libmpv-2.dll tu bin repo chinh, khong commit.
- Chua nghiem thu installer/UAC/cai de/tu mo lai that; chu du an can cap khoa + installer. Hop dong va lenh ky: contracts/Update/README.md. Cac muc portable ben duoi la lich su, ADR GitHub SYS-03 thay quyet dinh portable cu.

Cập nhật: 2026-11-27 00:xx (sau đợt D)

## Đã xong
- Đặc tả v1.1, git, AGENTS.md, file trạng thái, khung solution .NET 10. M0 (PoC1-5) + ADR; anh đã kiểm tay PoC2/3/4: đạt.
- M1 đợt A + B + tích hợp (Codex làm, Claude tự build/test): solution build 0 lỗi 0 cảnh báo; test: lõi 214, recorder 46, Windows 110 (gồm 4 clipboard thật), Desktop 54 logic + 102 render checks.
- Ứng dụng NeveMedia.Desktop chạy thật: khởi động ổn (~183 MB), tạo %LOCALAPPDATA%\NeveMedia\metadata.sqlite; worker quay + libmpv được copy cạnh exe.
- Đã có: ghi hình thật qua worker (đo riêng: quay 10s + pause -> MP4 H.264/AAC, finalize ~0,4s), Copy/Save/Copy+Save/kéo/giữ thêm/xóa/dọn nền, Player libmpv (màn 05 + preview màn 04), màn Cài đặt nối thật, SYS-05, single instance + mở file.

## Chờ anh kiểm tay (chưa ai kiểm GUI thật)
- Quay thật từ UI (3 nguồn: màn hình/cửa sổ/vùng), pause, stop -> màn Kết quả.
- Sao chép để gửi -> Ctrl+V trong Explorer; Lưu vào máy; Vừa sao chép vừa lưu; kéo file sang ứng dụng khác.
- Phát video (hiển thị, fullscreen+Esc, kéo thả), preview ở màn Kết quả.
- Tray, hotkey Ctrl+Alt+R/P, overlay chọn vùng/đếm ngược, Cài đặt (thư mục tự lưu, Dọn ngay, khởi động cùng Windows).

## Chưa làm
- Màn 09 File gần đây dữ liệu thật đầy đủ (LibraryViewModel mới có khung), màn 06/07 là M2/M3.
- Đợt C: nghiệm thu ACC-01..18, MED-01..08 trên máy thật, đóng gói portable, compatibility matrix.
- Tồn: AudioMeter/AudioGap native, DPI/đa màn hình, polish UI.

## Cập nhật sau đợt D
- Test hiện tại (Claude tự chạy): lõi 214, recorder 46, Windows 195, Desktop 99 checks + 192 render checks; build 0 lỗi 0 cảnh báo.
- Đã có thêm: Prepare khi đếm ngược, viền khi quay, chọn vùng trước/chỉnh sau, nhớ vùng, tùy chọn viền, màn 09 dữ liệu thật.

## Sau đợt C (2026-11-27)
- M1 hoàn tất về mặt tự động: portable build + zip, ACCEPTANCE/COMPATIBILITY, lõi 219 / recorder 46 / Windows 218 test, build sạch. Còn nghiệm thu bằng tay (ACCEPTANCE.md 14 bước) và điền bảng tương thích.

## M3b-0 (2026-11-27): engine dich
- Xong + commit: Qwen3-4B local (worker 2 pha: ASR -> giai phong VRAM -> Qwen, cue rev1 pending -> rev2), Google NMT + Gemini 3.5 Flash-Lite (host, chi gui van ban), key DPAPI, meter ky tu thang, UI Cai dat 'Dich phu de' + chon engine o man phu de file, hop dong contracts/Ai/README.md (M3b-0).
- Chay that (RTX 2060): Qwen sau Whisper turbo dinh VRAM ~5,6 GB/6,1 GB (sat tran); clip en 17,6s -> 17 s ca ASR+dich (RTF ~0,78); 19 cue file nguoi dung (vi) 83 s. Qwen doi khi de nguyen tu nuoc ngoai ('Subtitles').
- Test: Tests 548 (6 skip), Recorder 86, Windows 369, Python 161, Desktop --self-test/--render-check OK.
- CHUA lam: live (audio pipe MTA1, overlay) nen engine live moi chi la cai dat; chua thu Google/Gemini that (can key cua anh).

## M3b-1 (2026-11-28): phu de truc tiep (AI-01) - xong ban dau
- Xong + commit: worker live (MTA1, VAD Silero, partial/final, backlog>8s -> Gap, dich NLLB cho final), host LiveSubtitleService + WASAPI loopback/mic (NAudio.Wasapi 2.2.1), dich cloud Google/Gemini o host (thieu key -> NLLB + thong bao), khoa ban hai chieu live<->job file, UI tab 'Truc tiep', overlay xuyen chuot + cai dat, phim tat Ctrl+Alt+L.
- Chay that (RTX 2060, loopback phat en/zh, NLLB): chu tam sau ~0,5 s; chu chot + dich sau ~1,1-1,8 s tinh tu het cau. Da sua loi gia 'AudioGap/degraded' khi loopback im lang (nhay timestamp != mat audio).
- Test: Tests 588 (6 skip), Recorder 86, Windows 416, Python 223, Desktop self-test/render-check OK.
- CHUA: thu live voi Google NMT that (can key), thu GUI overlay that (DPI/da man hinh/WDA), audio theo tung ung dung, ghi hinh kem phu de, burn-in/soft track, editor cue.

## Khoi dong live nhanh (2026-11-28)
- Nguyen nhan 'khoi dong vai phut': ModelManager.ListAsync bam lai SHA-256 ~6,7 GB model moi lan (+ cho worker). Da sua: SHA-256 chi luc cai; list chi kiem marker + kich thuoc, khong cho worker.
- NLLB dung tokenizers (khong import transformers; token/decode trung khop 100% voi AutoTokenizer tren model that); lenh worker Warmup; host warm khi mo tab Truc tiep/Tu file; trang thai tung buoc + dem giay + goi y >60 s; nut Dung bam duoc khi dang khoi dong.
- Do (runtime that, o dia nong): Start 23 s -> 9,6-15,6 s (khoi dong lanh), 6,5 s sau Prepare. Chua do duoc truong hop cache dia lanh hoan toan.
- Test: Tests 609 (6 skip), Recorder 86, Windows 422, Python 243, Desktop self-test/render-check OK.

## M3b (2026-11-28): sua cue + xuat video co phu de - xong
- Xong + commit: trinh sua cue (gop/tach/offset/undo-redo, luu phien ban moi, xuat SRT/VTT/TXT, tua player, bao ve cue da sua khi AI chay lai); soft track (MKV srt / MP4 mov_text) + burn-in (ASS, working dir tuong doi) qua ffmpeg; hop thoai 'Xuat video co phu de' (tien trinh/huy/Mo player/Sao chep/Luu) noi tu man phu de file, cua so sua cue, panel phu de player.
- Chay that ffmpeg: burn-in chu Viet day du dau + CJK, song ngu dich tren/goc duoi; soft MKV/MP4 co subtitle track; file xuat giai ma sach. Soft subtitle UI chi xuat ca video.
- Test: Tests 724 (8 skip), Recorder 86, Windows 486 (tru NativeClipboardTests), Python 243, Desktop self-test/render-check OK.
- LOI MOI TRUONG: 5 test NativeClipboardTests fail vi clipboard khong doc lai duoc trong phien nay (Set-Clipboard -> Get-Clipboard rong, moi tien trinh); SangforCSClient (VPN) khoi dong 14:10 truoc do cac test pass. Chua chung minh nguyen nhan; chay lai khi tat VPN/co lap clipboard.
- CHUA: ghi hinh kem phu de (AI-04), live theo tung ung dung, xuat soft theo doan, thu live Google that, kiem GUI overlay/editor/export bang mat.

## AI-04 ghi hinh kem phu de (2026-11-28) - xong ban dau
- Xong + commit: cong tac 'Phu de khi quay (AI)' (man Thiet lap quay, mac dinh tat), RecordingSubtitleCoordinator (bat live o nen sau khi quay bat dau, mot dong ho don dieu chung, remap qua pause + clamp theo thoi luong video), IRecordedSubtitleService.SaveRecordedCuesAsync (artifact cues.json + SRT/VTT/TXT gan video, khong cue -> khong artifact), khoi 'Phu de' o man ket qua (Luu SRT/VTT/TXT, Chinh sua, Xuat video co phu de). AI loi/ban/thieu model chi canh bao vang, video van Copy/Save ngay.
- Test: Tests 737 (8 skip), Recorder 86, Windows 511 + NativeClipboardTests 5 (da pass tro lai khi VPN Sangfor khong con chay -> loi clipboard truoc do la moi truong), Python 243, Desktop self-test/render-check OK.
- CHUA: quay that kem live tren may (sai so neo thuc te chua do, thiet ke <= ~200 ms), kiem GUI bang mat, chay bo sung offline de va doan thieu.

## AI-04 doi thiet ke (2026-11-28): phu de SAU khi quay (offline), bo live luc quay
- Ly do: live luc quay mat loi thoai (khoi dong live 7-25 s > thoi luong ban quay; thong bao 'khong co thoai' sai). Da go RecordingSubtitle*, IRecordedSubtitleService, cong tac cu. Moi: khoi 'Phu de' o man ket qua (Tao phu de / dang tao + huy / da tao xong N cau + thong bao / loi), RecordedSubtitleJobs (registry theo artifact), tuy chon 'Tu tao phu de sau khi quay' (ai.recording.autoSubtitles, mac dinh tat).
- Kiem tren ban quay that cua anh (22 s, tieng Trung, 1 pause): job offline ra 5 cau, RTF 0,2 (NLLB) / ~37 s ca nap (Qwen). Qwen dich tu nhien hon NLLB.
- LOI TIM RA khi chay that: runtime AI cua may (Runtimes\ai) thieu jinja2 (cai truoc khi them vao requirements) -> Qwen that bai tung cue voi RuntimeError chung. Da cai jinja2==3.1.6 vao runtime; worker nay bao som 'RuntimeMissing' (thieu jinja2/transformers, chay Install-AiRuntime.ps1) truoc khi nhan dang. render-check bat loi XAML Result (ProgressBar TwoWay vao thuoc tinh chi doc) -> da sua Mode=OneWay.
- Test: Tests 724 (8 skip), Recorder 86, Windows 506, Python 244, Desktop self-test/render-check OK. AiIntegrationTests (opt-in) hong do cache model Qwen khong khop manifest (ha tang test, chua sua).

## Do tin cay AI + gop cue ngan (2026-12-02)
- Xong + commit: runtime health (ProbeRuntime tra packages/missingPackages, AiRuntimeStatus.MissingPackages, trang thai runtime o Model & Tai nguyen, thong bao thieu goi khi Start), nut 'Kiem tra toan ven' model (SHA-256 day du nen, huy duoc, khong cho worker), sua AiIntegrationTests (bo Qwen khoi doi chieu cache), gop cue ngan truoc dich cho phu de offline (cuemerge.py, mac dinh bat, mergeShortCues=false de tat, live khong doi).
- Loi chat luong tim ra khi chay that (clip zh): cue ngan '请注意,' bi dan vao cau TRUOC (mat nghia khi dich). Da sua quy tac: cue ngan sau cau da ket thuc (。！？.!?) hoac ket thuc bang dau ngat (,，、:) di theo cue SAU. Sau sua: 'Xin luu y rang, viec viet lai phai giu dung ten va con so...'.
- Test: Tests 739 (8 skip), Recorder 86, Windows 514, Python 281, Desktop self-test/render-check OK; AiIntegrationTests opt-in 4/4 pass tren worker + model that.

## Shell kieu video player + bo cong cu chup/quay (2026-12-02) - dot 1 xong
- Thiet ke: `Docs/CAPTURE_SHELL_DESIGN.md` (SH-01..06, CAP-01..52), tham chieu bo cong cu Ctrl+Shift+A cua Feishu (da khao sat tren may).
- Xong + gop main: cua so chinh = player co menu bar (Tep/Phat lai/Am thanh/Video/Phu de/Cong cu/Cai dat/Tro giup), bo trang chu + sidebar; Cai dat la cua so rieng
  (tab Quay man hinh chua cau hinh trang Quay cu, tab Chup man hinh); cac man cu (File gan day, Nen/Cat, Phu de, Ket qua) thanh cua so rieng.
- Xong + gop main: bo cong cu chup (phim tat cau hinh duoc, mac dinh Ctrl+Shift+A, bao trung phim; lop phu moi man hinh, tu nhan dien cua so/man hinh, kinh lup RGB/HEX,
  thanh 4 che do, chup man hinh + chu thich dot 1: chu nhat/oval/duong/mui ten/ve tay/chu/tag/mosaic/hoan tac/tai ve/clipboard). Noi menu Tep, tray, tab Cai dat.
- Xong + gop main: OCR offline `src/Infrastructure.Ocr` (Windows OCR en/zh + Tesseract vie, tessdata_fast tai lan dau, SHA-256 da doi chieu file goc). TFM Desktop/test -> net10.0-windows10.0.19041.0.
- Kiem GUI that (Claude, bang hanh vi vi lop phu WDA_EXCLUDEFROMCAPTURE): tu nhan dien cua so 500x400 va keo vung 250x220 tren man trai (toa do am) khop tung pixel; Esc khong dung clipboard; clipboard co DIB + PNG.
  Feishu dang giu Ctrl+Shift+A -> app bao trung phim dung cau (anh can doi phim o Feishu hoac trong Cai dat).
- Test: build 0 loi 0 canh bao; OCR 27/27 (co test that opt-in NM_OCR_TESTS=1); Desktop self-test 160 + render-check 297 pass; Windows suite chay chong voi worker co 1 test UI chap chon (chay le pass).
- Chua kiem bang mat: giao dien thanh cong cu/kinh lup/chu thich tren lop phu (khong chup duoc), menu player khi phat video that.

## Dot 2 (2026-12-02 sang)
- Xong + gop main: che do Quay man hinh (bang MP4/GIF, loa/micro/hieu ung chuot; toi ngoai vung + vien + thanh dieu khien deu excluded; tu dung 1 gio) va cua so
  'Chinh sua ban quay' (xem lai, cat dau/duoi, Tai ve, Sao chep vao clipboard, Mo trong player, Tuy chon khac -> cua so Ket qua cu); thay Ket qua sau moi lan quay.
  Chia se (SharingService/clipboard/hop thoai luu) cho phep GIF; GIF 12.5 fps (do tre GIF tinh bang 1/100 s, 15 fps bi lam tron thanh 16.67).
- Xong + gop main: che do Anh thanh van ban (bang OCR duoi vung, Chinh sua/Sao chep, tien do tai tessdata, huy khi chon lai).
- LOI CU DA SUA: worker quay vung truyen right/bottom vao ScreenRect(left, top, width, height) -> quay vung lon hon vung chon khi vung khong o goc tren-trai (tu M1).
- Kiem GUI that (Claude): quay vung 500x400 -> video 500x400 khop noi dung (sai khac 3.5); Sao chep MP4/GIF -> clipboard CF_HDROP dung file; GIF 500x400 12.5 fps;
  OCR trong app: 'Xin chao the gioi, phu de tieng Viet' + 'Hello OCR world 2026' dung, Sao chep dung (UI Automation doc duoc lop phu du bi an khoi anh chup).
- Test: build 0/0; Tests 747 (9 skip), Windows 625 (1 skip), Recorder 86, ffmpeg that opt-in 20/20 (sua test burn-in khong chay lai duoc), self-test 181, render-check 325.

## Dot 3 (2026-12-02 chieu) - bo cong cu chup/quay day du
- Xong + gop main: thanh dieu khien player 1 hang icon kieu YouTube (loa hover mo thanh am luong, click tat tieng; diem vao/ra/cat, toc do, toan man hinh + tooltip).
- Xong + gop main: Chup cuon (hook lan chuot, ghep anh thuan loai header/footer, tran 30000 px, vien + xem truoc excluded, cua so chu thich anh dai).
- Xong + gop main: chu thich dot 2 (but da quang, watermark - noi dung o Cai dat > Chup man hinh, ghim len man hinh, anh thanh van ban, dich, doc QR, nut chup cuon).
- Kiem GUI that (Claude): chup cuon cua so thu 5 lan lan chuot -> anh 400x1000 khop anh goc tung pixel; QR doc dung 'https://example.com/nevemedia-qr' va Sao chep dung; Ghim mo cua so dung vi tri.
- Test: build 0/0; Tests 747 (9 skip), Windows 677 (1 skip), Recorder 86, self-test 202, render-check 377.
- Gioi han: Dich chi chay voi engine cloud Google/Gemini (can key, chua thu that); NLLB/Qwen chua co lenh dich van ban doc lap -> bang bao khong kha dung.
- Su co moi truong: lsass ro ~43 GB lam Codex het bo nho (2 worker chet); khoi dong lai may la het.

## Dot 4 Camera (2026-12-02, dw/cam)
- Them Camera o bang quay Ctrl+Shift+A va Cai dat > Quay man hinh: bat/tat, thiet bi, 4 goc/3 co; luu qua lan mo app.
- Worker dung VideoCaptureOverlay cua SRL 7.0.1; kiem thiet bi/dung overlay/khoi dong, loi thi canh bao vang va thu man hinh mot lan.
  Delta: mat hinh camera giua luc quay duoc chap nhan khong phat hien; chi tiet CAPTURE_SHELL_DESIGN.md muc 2.7.
- Chua kiem webcam/capture that. Desktop --self-test bo qua theo delta (lan truoc thieu libmpv-2.dll/dependency).
- Build sandbox: `dotnet build NeveMedia.sln --no-restore -m:1 -nr:false -p:UseSharedCompilation=false`.
- Kiem tra: build 0 loi/0 canh bao; Recorder 110/110; loi RecordingTests 26/26; Windows CameraPreferencesTests + RecordingCaptureTests + RecordingControllerLifecycleTests 27/27.
  Test fake + render WPF trong bo nho (`src/Desktop/artifacts/camera-recording-panel.png`), khong NativeClipboardTests/ca Windows suite.

## Dot 4 (2026-12-02 toi) - gop main
- Xong + gop main: nut Dich dung NLLB-600M local khi cloud thieu key/chon local (lenh worker LoadTextTranslator/TranslateText, TextTranslationService, khoa AiActivityGate; chay that en->vi, zh->vi dung).
- Xong + gop main: nen H.265 theo dung luong dat >=95% (do that RTX 2060, clip 90s 720p30: 10 MB -> 96,83%, 20 MB -> 98,46%, 3 lan thu); H.264 giu 97-98%.
- Xong + gop main: polish player (nhan toc do '1x', icon SymbolIcon); Build-Portable (-FfmpegSource, -OutDir, chep workers/ai day du, buoc kiem 16 muc; chua thu ffmpeg essentials that, goi mau 352 MB voi ffmpeg full); Camera PiP (xem muc tren).
- Sua khi gop: kiem render CAP-50 cu khang dinh bang quay KHONG co 'Camera' -> doi thanh co Camera.
- Test sau dot 4 (da thay bang dong cuoi muc Dot 5): build 0/0; Recorder 110; loi RecordingTests 26; Windows camera/capture 154; self-test exit 0; render-check 378 pass/0 fail.
- Dot 5 XONG + gop main (3 Codex chay lai sau khi workspace het credit luc 20:47, reset 21:28): aihealth (ProbeRuntime doc requirements, outdatedPackages, thong bao thieu/sai phien ban + lenh Install-AiRuntime.ps1; probe runtime that: 11 goi dung pin), meter (AudioMeter native peak loa/micro 10 Hz + thanh muc; AudioGap native DUNG: SRL 7.0.1 khong du tin hieu phan biet im lang/dut luong, da noi duong canh bao), dpi (HWND theo DPI man dich, scrim scale X/Y, huy phien chup khi DPI/bo cuc doi, pin ve man con lai, 30 case test; Claude go dong manifest PerMonitorV2 cua worker vi doi che do DPI toan tien trinh).
## Dot 5 AudioMeter / AudioGap (2026-12-02, dw/meter)
- AudioMeter: SRL 7.0.1 OnAudioPacketRecorded/Sources.Id/Gain da kiem reflection; lay peak rieng loa/process va mic, gop max, toi da 10 Hz qua event AudioMeter tuy chon. PCM preview tat, khong them NAudio/dependency, khong thu them audio.
- UI: meter + dBFS o man Quay va thanh dieu khien vung/cua so noi; coalesce UI dispatcher, khong ghi storage theo meter. Pause/stop/cancel/dispose xoa peak; khong tu tao peak cho nguon khong co du lieu.
- DUNG detector AudioGap native: managed API khong lo PTS/QPC/discontinuity/trang thai rieng nguon; native pad silence. Khong the phan biet silence voi dut luong/underrun bang Gain hay timeout callback. Chan doan, dinh nghia gap va nguon SRL v7.0.1 o contracts/README.md.
- Duong nhan AudioGap -> canh bao vang da noi, test fake xac nhan video van Recording; khong co detector native phat su kien nay.
- Kiem tra: solution build 0 loi/0 canh bao voi `-m:1 -nr:false -p:UseSharedCompilation=false -p:NuGetAudit=false`; Recorder 124/124, loi RecordingTests 26/26; Windows chi RecordingControllerLifecycleTests 14/14. Luu y: lan Windows dau 13/14 (test cu FailedStartDisposesHostAndAllowsAnotherStart timeout 20 s), chay lai rieng nhom 14/14. Khong NativeClipboardTests/ca Windows suite.
- Build thuong ban dau bi CS2012 (shared compiler khong ghi duoc DLL) + NU1900 (khong truy cap api.nuget.org); co du phong tren xu ly compiler/audit mang trong sandbox offline, khong doi project config.
- CHUA: capture/audio thiet bi that, GUI bang mat, CPU/pipe stress khi quay dai; AudioGap detector dung theo rang buoc, can backend lo continuity tin cay.
## Dot 5 DPI (2026-12-02, dw/dpi) - patch co test, CHUA nghiem thu 0/0
- Ra CaptureGeometry (khong co symbol CaptureLayout tren nhanh nay), CaptureRecordingLayout, CaptureNative/PhysicalDpiScope, snapshot/BitBlt, lop phu chon vung/kinh lup, thanh quay/scrim, vien/xem truoc chup cuon va anh ghim.
- Bang chung doc ma: ScrollChromeWindow/RegionRecordingWindows doc DPI truoc khi move HWND sang man dich; scrim dung DPI request co dinh; PinnedImageWindow lay DPI truoc khi move va Resize ngay trong DpiChanged (truoc suggested rectangle cua WPF); cac phien chup giu map man hinh cu khong kiem tra thay doi. PlacePanels lam tron gan nhat co the thieu duoi 0,5 px khi can mep.
- Patch: CaptureWindowPlacement move truoc, doi physical size sang DIP theo DPI cua WPF roi reassert native bounds; scrim dung scale X/Y hien tai; panel dung Ceiling, input giu Round(AwayFromZero), origin am khong chia scale. Kinh lup clamp/clip khi man hinh nho hon chrome. Pin tinh chrome theo DPI dich, resize sau DpiChanged, dua cua so ve man hinh con lai khi layout doi.
- CaptureDisplayWatch kiem map monitor/bounds/DPI moi 250 ms; kiem dong bo truoc input/xuat anh, truoc Show va quanh snapshot; thay doi -> huy chup tinh/chup cuon, dong controls/scrim quay va bao hotkey (khong dung recorder). ScrollScreenCapture kiem monitor truoc/sau BitBlt; vien cuon tach thanh HWND theo moi man hinh. WDA_EXCLUDEFROMCAPTURE va chon vung gioi han tren man bat dau duoc giu nguyen.
- Manifest KHONG doi (Claude go dong dpiAwareness=PerMonitorV2 cua worker khi gop: doi che do DPI toan tien trinh, chua kiem player libmpv/Cai dat tren man khac DPI). Lop phu chup van dung PhysicalDpiScope.
- `CaptureDpiTests.cs`: 30 case thuan tinh toan (100/125/150/175/200%, odd pixels, origin am/lech, X/Y scale, 4 mep panel, keo xuyen man hinh, seam vien cuon, pin/kinh lup va display-map changes).
- `dotnet test tests/NeveMedia.Windows.Tests/NeveMedia.Windows.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~Capture" --logger "trx;LogFileName=dpi-capture.trx"`: **184/184 pass, 0 skip**; bao gom 30 case DPI moi. Khong NativeClipboardTests/ca Windows suite. TRX: `tests/NeveMedia.Windows.Tests/TestResults/dpi-capture.trx` (ignored).
- Build thuong `dotnet build NeveMedia.sln -m:1 -nr:false`: 3 CS2012 Access denied + 16 NU1900. Co du phong `--no-restore -p:UseSharedCompilation=false` khac phuc quyen ghi; build cuoi **0 loi, 10 canh bao NU1900** vi sandbox khong truy cap https://api.nuget.org/v3/index.json. DUNG o dieu kien 0/0 theo common.md; khong tat NuGet audit hay suppress canh bao. Log build: `%TEMP%/nevemedia-dpi-build.log`.
- CHUA kiem GUI that/clipboard/pixel/video/WDA/WM_DPICHANGED; khong chay Desktop self-test/render-check vi co bai mo overlay that ngoai pham vi sandbox. Manifest/placement va callback native moi chi co bang chung doc ma + test tinh toan.
- Gioi han pham vi: `Services/Overlays/RecordingBorderWindow.cs` chi doc, khong sua (ngoai Services/Capture). No co DpiChanged nhung giu rect cu cho monitor/region khi doi layout; Claude can xu ly/tiep tuc ra rieng. Khong tu nhan vien quay nay da duoc sua.

- Test toan bo tren main sau dot 5 (khong con worker, 2026-12-02 21:5x): build 0/0; Tests 791 (9 skip); Recorder 124; Windows 726 (1 skip, gom ca NativeClipboardTests); Python 296 (runtime that); self-test exit 0; render-check 378 pass/0 fail.
- CHUA kiem bang mat/may that: Camera (webcam), meter am thanh khi quay that, DPI nhieu man hinh khac DPI, RecordingBorderWindow chua sua rect khi layout doi.

## Sua theo phan hoi cua anh (2026-12-03)
- Thanh 4 che do (Ctrl+Shift+A) dan sat mep tren cung man hinh (truoc: cach 120 px).
- Camera hien tren man hinh LUC DANG QUAY: cua so xem truoc nho (CameraPreviewWindow, Services/Overlays) o dung goc/co cua PiP trong video; xuyen chuot, khong kich hoat, WDA_EXCLUDEFROMCAPTURE (khong lot vao video; video van chi co PiP do recorder ghep). Mo camera bang WinRT MediaCapture SharedReadOnly SAU khi worker da giu camera; that bai chi la khong co xem truoc, khong anh huong ban quay. An khi tam dung -> van hien, khi dung/huy/worker fallback (PlatformNotice co 'camera') -> dong.
- Cua so 'Chinh sua ban quay' co thanh tieu de WPF-UI (nut thu nho + dong) va Esc dong (Esc khi focus trong player libmpv khong toi WPF, dung nut X).
- Kiem THAT tren may: webcam CyberTrack H3 mo chia se duoc, 5-6 khung vao cua so, cua so bi loai khoi anh quay; ghi ScreenRecorderLib co overlay camera song song voi xem truoc o TIEN TRINH KHAC 3/3 lan deu ghi thanh cong (mot lan loi 'Unspecified error' la do file dich da ton tai trong PoC, tai hien khi khong co xem truoc). Opt-in: NM_CAMERA_TESTS=1 voi --self-test/--render-check (CAM-PREVIEW).
- Test: build 0/0; Tests 791 (9 skip); Recorder 124; Windows 726 (1 skip); self-test + render-check 386 pass/0 fail (co camera that).
- Gioi han: xem truoc theo vung/man hinh luc bat dau quay; nguon cua so khong di theo khi cua so duoc keo; chua kiem bang mat toan bo luong quay trong app that (can anh thu).

## Dot 6 (2026-12-03) - 4 viec cua anh, gop main
- A1 Vien khi quay theo layout man hinh: vung/man hinh tinh theo bounds+DPI man nguon (vung giu offset vat ly), nguon mat -> chi dong vien (recorder van chay), Follow cua so dung DPI man chua cua so (RecordingBorderLayout). Hook test RecordingBorderLayout.Displays (mac dinh DesktopSnapshot.GetMonitors) de render-check khai man hinh gia.
- A2 Xem truoc camera theo cua so nguon (Follow 100 ms, an khi thu nho) + cong tac 'Hien xem truoc camera khi quay' (Cai dat > Quay man hinh, mac dinh bat, luu o OverlayPreferences phia Desktop, doi trong luc quay co hieu luc ngay).
- A3 NEXT_STEPS viet lai gon (chi viec con lai).
- A4 Test chap chon: Codex chay 50 luot, FailedStartDisposesHostAndAllowsAnotherStart 50/50 pass (1.3-18.2 s), nhom lifecycle 1/700 timeout o test meter khac; khong tai hien duoc nguyen nhan goc, khong doi code/timeout. Nghi do tai may (thoi gian lech rat lon, gan 20 s watchdog). Ghi nhan trong NEXT_STEPS.
- Sua khi gop (Claude): render-check cu dung man hinh gia cho vien -> theo hanh vi moi (vien chi tao cho man hinh co that) nen them hook Displays + man hinh gia trong OverlayVerification; render-check 389 pass.
- Test toan bo tren main (2026-12-03 01:5x): build 0/0; Tests 791 (9 skip); Recorder 124; Windows 832 (1 skip); Python 296 (runtime that); self-test exit 0; render-check 389 pass/0 fail (NM_CAMERA_TESTS=1 voi webcam that).

## Phan hoi 2026-12-03 (lan 2): camera/vien theo nguon + nut cua so
- Xem truoc camera va vien: quay tu bo cong cu luon la nguon kieu VUNG (MainViewModel.StartRegionRecording gan CaptureKind.Region) nen hinh chu nhat CO DINH; cua so nguon bi keo di/tat thi xem truoc camera va vien dung yen, recorder van chay. Anh xac nhan DAY LA hanh vi mong muon -> giu nguyen. Co che 'bam theo cua so' (Follow) chi con cho nguon loai Cua so cua trang Quay cu, bo cong cu khong dung.
- Moi cua so thuong deu co thu nho / phong to / dong: them ui:TitleBar cho SettingsWindow, cac cua so cong cu (ShellWindows.CreateTool: File gan day, Nen/Cat, Phu de, Ket qua), ScrollAnnotationWindow; RecordingEditWindow bat nut phong to. Cua so Window thuong (xuat phu de, sua cue, hop thoai don dep) co chrome goc; hop thoai xac nhan nho CueEditorCloseDialog chi co nut dong (co chu y: khong de phong to). Lop phu/ghim/thanh noi/ban xem truoc camera la overlay khong vien theo thiet ke.
- Kiem tra: DesktopVerification.HasWindowButtons (render-check): moi cua so cong cu, Cai dat (11 tab), cuon, chinh sua ban quay deu co du 3 nut; render-check 404 pass/0 fail (build artifacts rieng vi app dang chay khoa DLL). Chua chay lai bo test Windows day du sau thay doi nay.

## SYS-03 portable update (2026-12-03, dw/update) — implementation co test, CHUA du dieu kien phat hanh
- Da co: manifest HTTPS cau hinh SQLite (mac dinh rong), manual check SemVer + signature, tai huy duoc/timeout/size limit/quota, SHA-256 + size, unzip an toan, prepare lai tu zip da verify, busy guard shell/editor/AI/live/model + DB jobs Queued/Running/Cancelling, Cai dat > Gioi thieu (URL/current/new notes/progress/huy/install).
- ECDSA P-256/SHA-256 thay Ed25519 theo fallback brief; khong NuGet moi. **Thieu khoa cong khai phat hanh**: `ReleasePublicKey.Pem` rong, tu choi tat ca manifest truoc GET package. Chu du an can cung cap SPKI PEM va build lai; khong commit khoa rieng. Hop dong canonical byte + huong dan phat hanh o `contracts/Update/README.md`, `packaging/README-build.md`.
- Helper trusted embed va ship cung publish; cho parent exit, backup app .bak co marker, merge payload giu file nguoi dung, restart/rollback khi loi. Test xac nhan app folder co file user-saved ngoai package van con qua 2 lan update. Khong sua Build-Portable.ps1/Recorder.Worker/workers/ai/Services-Capture/Overlays/Infrastructure.Media/compress-queue ViewModels.
- File moi (lich su dot portable, da thay bo tai dw/ghupdate): Application/Update, Infrastructure.Storage/Update, Desktop/Services/Update, UpdateViewModel, contracts/Update, script ky manifest va helper portable; test loi/Windows/script.
- File noi: Desktop/Storage csproj (helper resource/content), CompositionRoot, MainSettingsViewModel, SettingsWindow.xaml/.cs, Windows test csproj (link VM); README-build va 3 file tien do. Khong them project/doi solution/dependency/migration/cua so thuong moi.
- Build: thuong `dotnet build NeveMedia.sln -m:1 -nr:false` -> 3 CS2012 access denied + 16 NU1900. Cuoi `dotnet build NeveMedia.sln --no-restore -m:1 -nr:false -p:UseSharedCompilation=false` -> **0 loi, 10 canh bao NU1900** (khong truy cap api.nuget.org). DUNG o yeu cau nghiem thu 0/0; khong suppress audit.
- Test cuoi (khong mang that): `dotnet test tests/NeveMedia.Tests/NeveMedia.Tests.csproj --no-build --no-restore --filter FullyQualifiedName~Update --logger "trx;LogFileName=update-final.trx"` -> **37/37 pass**, 0 skip. Tuong tu Windows.Tests -> **8/8 pass** (4 test ViewModel moi + 4 test cu khop filter). TRX trong tung TestResults (ignored). Khong NativeClipboardTests/ca Windows suite/self-test/render-check.
- `pwsh -NoProfile -NonInteractive -File tests/Update-Scripts.Smoke.ps1` -> **16/16 checks pass**: Make ky Unicode -> production C# verify; timeout khi parent song; cho parent thoat; apply; nested file overwrite; giu 1 backup; giu user-saved; rollback invalid executable; tu choi xoa .bak cua nguoi dung. Dung whoami.exe doi ten lam app gia, chi trong TEMP. Bang chung: `%TEMP%/NeveMedia-UpdateSmoke-57a5825dad874a4eb439bfab9e7ace85/` (apply-result.log, manifest, fake payloads); private key da xoa. PowerShell 7 khoi dong treo telemetry trong sandbox -> chay lai voi `POWERSHELL_TELEMETRY_OPTOUT=1` trong process, khong sua config may.
- CHUA: GUI/UAT app that/restart single-instance that; release key; build 0/0 co mang NuGet. Rollback chi bao phu loi helper/startup exit loi trong 2 s, khong bao dam suc khoe toan app hay migration. Semble bi auto-approval tu choi, da doc file truc tiep.
## Dot 7 dw/liveapp (2026-12-03): live theo ung dung - CHUA noi composition, CHUA nghiem thu
- Da viet process loopback raw (ActivateAudioInterfaceAsync, INCLUDE_TARGET_PROCESS_TREE, >=20348), adapter dung lai PcmNormalizer, router system/app/micro + tuy chon micro mac dinh, mixer PCM16 mono/16 kHz huu han, giu nguyen MTA1 va khoa AiActivityGate. Process dong -> dung ca nguon/worker, notice vang `Ung dung da dong` (UI co dau), khong tu fallback. Source cu tu choi request Application; khong dua enum moi vao nhanh micro cu.
- UI: nguon Ung dung bi vo hieu khi OS khong ho tro; list cua so/session audio active, ten + title + PID, loai NeveMedia, Lam moi; khong tu chon PID, refresh loai lua chon da mat. Setting `ai.live.sourceKind` chi nho loai nguon, khong nho PID/deviceId. Loi startup giu thong bao nguon cu the ke ca router huy startup sau fault.
- CHUA BAT tinh nang trong app: `CompositionRoot.cs` van tao WasapiLiveAudioCapture/WasapiLiveAudioDevices, chua gan SourcePreferences. File nay nam ngoai allowlist brief, da hoi mo rong pham vi va chua co tra loi; khong tu sua. Can dung 3 thay doi sau, cac using can thiet da co san:

```diff
-                liveCapture = new WasapiLiveAudioCapture();
+                liveCapture = LiveAudioServices.CreateCapture();
                 var liveService = new LiveSubtitleService(aiProbe, aiModels, aiWorker, liveCapture, translators, translationKeys);
                 var subtitleGateway = SubtitleGateway.For(model);
-                live = new(liveService, new WasapiLiveAudioDevices(), DispatchLive,
+                live = new(liveService, new LiveAudioDevices(), DispatchLive,
                     () => Task.FromResult(aiLocator.Locate().Error), subtitleGateway.OpenModels, subtitleGateway.OpenTranslation);
+                live.SourcePreferences = new LiveSourcePreferences(storage.Store);
```

### File da sua/tao
- `src/Application/Ai/LiveContracts.cs`: them Application, request micro, capability/preference contract va overload capture fail-closed.
- `src/Infrastructure.Ai/Live/ProcessLoopbackSource.cs`: P/Invoke/COM, luong MTA, timeout, poll process, cleanup va callback muon.
- `src/Infrastructure.Ai/Live/LiveAudioCaptureRouter.cs`: chon chinh xac factory nguon, rollback/huy/stop tat ca input, khong fallback.
- `src/Infrastructure.Ai/Live/LivePcmMixer.cs`: can sample, grace 300 ms, clip, bo dem gioi han.
- `src/Infrastructure.Ai/Live/LiveSubtitleService.cs`: chuyen day du lua chon capture, validate PID, giu thong bao nguon; gate/worker protocol khong doi.
- `src/Desktop/Services/Ai/ProcessLiveAudioCapture.cs`: raw stereo 44.1 kHz -> PcmNormalizer hien co.
- `src/Desktop/Services/Ai/LiveAudioDevices.cs`: liet ke process cua so/audio session va endpoint.
- `src/Desktop/Services/Ai/LiveAudioServices.cs`: factory de composition noi live.
- `src/Desktop/Services/Ai/LiveSourcePreferences.cs`: setting loai nguon qua IArtifactStore hien co.
- `src/Desktop/ViewModels/LiveSubtitleViewModel.cs`: capability, chon PID ro rang, refresh, micro, nho loai, xoa PID khi app dong.
- `src/Desktop/Views/LiveSubtitleView.xaml`: nguon/ghi chu OS, list app, micro checkbox; khong tao cua so moi.
- `src/Desktop/Verification/LiveUiVerification.cs` + `DesktopVerification.cs`: them render-check view live bang nguon gia, 820/1000 px x supported/unsupported, xuat log rieng + 4 PNG.
- `tests/NeveMedia.Tests/LiveAudioSourceTests.cs`: routing/rollback/stop/unsupported/mixer/fail-closed voi fake.
- `tests/NeveMedia.Tests/LiveSubtitleServiceTests.cs` + `LiveTestSupport.cs`: forward request, loi activation/thoat luc start, EOF/StopLive/release gate.
- `tests/NeveMedia.Windows.Tests/LiveApplicationTests.cs` + csproj: resample, fault, VM/PID/capability/settings, COM ABI va callback GUID; them project reference Ai, khong them NuGet.
- `Docs/PROJECT_STATE.md`, `NEXT_STEPS.md`, `DECISIONS.md`: trang thai, phan noi con thieu va checklist may that.

### Kiem chung va gioi han
- Build thuong loi quyen ghi obj khi shared compiler + NU1900; `dotnet build NeveMedia.sln --no-restore -m:1 -nr:false -p:UseSharedCompilation=false` tren code cuoi: 0 error, 10 warning (tat ca NU1900 do khong truy cap api.nuget.org). CHUA DAT 0/0. Da tung restore cache voi NuGetAudit=false va build 0/0, nhung ket qua do KHONG tinh nghiem thu theo ADR DPI; da restore lai NuGetAudit=true, khong them suppress/config vao repo.
- Lenh test: `dotnet test tests/NeveMedia.Tests/NeveMedia.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~Live|FullyQualifiedName~Ai" -m:1 -nr:false`; tuong tu cho `tests/NeveMedia.Windows.Tests/NeveMedia.Windows.Tests.csproj`. Ket qua code cuoi: Tests 422 pass/2 skip opt-in/0 fail (424 total, 1m56s); Windows 141 pass/0 skip/0 fail (55s). Chi nhom Live/Ai, khong NativeClipboardTests/khong ca bo Windows. PowerShell moi bi ket ca Get-Date, da dung cmd.exe cho lenh build/test cuoi; khong doi filter/timeout de che loi. `git diff --check` pass.
- `NeveMedia.Desktop.exe --render-check`: phan live 13 checks PASS, 4 PNG da xem (820/1000, OS ho tro/khong ho tro), `src/Desktop/artifacts/live-application-checks.log`; sau do toan runner DUNG o PlayerNativeVerification vi thieu `libmpv-2.dll` trong worktree. Khong sua/skip player de lam xanh. HasWindowButtons khong ap dung vi khong tao cua so moi.
- P/Invoke CHUA duoc kich hoat voi audio that trong sandbox. COM ABI/GUID + fake PCM/worker/VM chi xac nhan logic. Claude can chay 2 app phat tieng khac nhau de xac nhan khong lot PCM; app+micro; quyen bi chan; process dong khi startup/dang nghe/im lang; stop/restart lap lai va job file sau live; cap nhat build 0/0/render-check tren may co NuGet/libmpv.
- Khong sua Recorder.Worker/contracts/Recorder/workers/ai/Services/Capture/packaging/hang doi/nen; khong doi MTA1, ASR, overlay hay phu de khi quay. Khong commit/push/merge; worktree van dw/liveapp.

## SYS-04 batch queue (2026-12-03, dw/queue)
- Da trien khai: Application/Batch (contracts, scheduler, adapter dich vu), BatchAiAdmission, BatchViewModel/BatchView; menu Cong cu > Hang doi hang loat; ShellWindows key batch, TitleBar du 3 nut, footer co dinh + danh sach cuon. Chi nen/phu de file, khong batch cat, khong persistence.
- Toi da 100 muc hien thi; FIFO rieng cho moi lane, 1 nen + 1 phu de co the chay song song. Phu de cho AiActivityGate khi live/text/verify ban, van Queued va huy duoc. Pause khong dung job dang chay; retry loi ve cuoi lane; huy tung muc/tat ca; xoa Done/Failed/Canceled khoi danh sach khong xoa file.
- Tai dung dich vu nen/phu de hien co nguyen hanh vi (admission/quota/disk/source lease/artifact/retention); khong sua FfmpegMediaToolsService, SubtitleService hay AiActivityGate. Thoat can xac nhan va doi huy queue; dong cua so ve tray van xu ly; queue khong chan recorder.
- File moi: src/Application/Batch/{BatchContracts,BatchQueue,ServiceBatchJobRunner}.cs; src/Infrastructure.Ai/BatchAiAdmission.cs; src/Desktop/ViewModels/BatchViewModel.cs; src/Desktop/Views/BatchView.xaml(.cs); src/Desktop/Verification/BatchVerification.cs; tests/NeveMedia.Tests/{BatchQueueTests,BatchJobRunnerTests}.cs; tests/NeveMedia.Windows.Tests/BatchViewModelTests.cs.
- Noi toi thieu tai src/Desktop/{MainWindow.xaml,Services/{CompositionRoot,DesktopHost,ShellWindows}.cs,ViewModels/{MainShellCommands,MainViewModel}.cs,Verification/{DesktopVerification,ShellVerification}.cs}; cap nhat 3 file tien do Docs. Khong doi recorder, workers/ai, Capture/Overlays, packaging, schema hay dependency.
- Build: `dotnet build NeveMedia.sln -m:1 -nr:false` gap NU1900; ban cuoi chay `dotnet build NeveMedia.sln --no-restore -m:1 -nr:false -p:UseSharedCompilation=false` thanh cong 0 loi / 10 canh bao NU1900 (nuget.org khong truy cap duoc). Khong suppress audit; DUNG nghiem thu 0/0, can chay lai voi mang NuGet binh thuong.
- Test ban cuoi: `dotnet test tests/NeveMedia.Tests/NeveMedia.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~Batch|FullyQualifiedName~Queue"`: 18 pass/0 fail; lenh tuong tu voi tests/NeveMedia.Windows.Tests/NeveMedia.Windows.Tests.csproj: 10 pass/0 fail. Khong chay NativeClipboardTests hay ca bo Windows.
- `src/Desktop/bin/Debug/net10.0-windows10.0.19041.0/NeveMedia.Desktop.exe --render-check`: exit 0, 414 pass/0 fail, zero WPF binding warnings; HasWindowButtons cho batch, xac nhan thoat/refuse, ve tray, khong chan recorder, footer fit 1000/820. Da copy libmpv-2.dll tu PoC2 cua repo chinh sang thu muc bin worktree. Anh da xem: src/Desktop/artifacts/batch-820.png; them batch-1000.png, batch-subtitle.png; bao cao ui-verification.log.
- `git diff --check` pass. Chua chay FFmpeg/AI that (khong bat NM_FFMPEG_TESTS); fake tests/render khong thay the nghiem thu GUI/VRAM/quota/disk that. Viec con lai nam o NEXT_STEPS muc 2.

## Dot 7 M4 (2026-12-03) - gop main
- Gop (lich su M4): SYS-03 cap nhat app (ky ECDSA P-256 vi .NET 10 khong co Ed25519; khoa cong khai phat hanh DE TRONG; Cai dat > Gioi thieu; helper portable cu co rollback, da go tai dw/ghupdate; thu script cu 16/16), phu de truc tiep theo ung dung (process loopback), SYS-04 hang doi nen/phu de hang loat (toi da 100 muc, 2 lan FIFO, cua so rieng), sua ffmpeg (H.265 target-size p1, loi gia burn-in do proxy test).
- KIEM THAT live theo ung dung (may nay, Windows build moi): tien trinh dang phat -> 495 goi, 873.180 B (dung 5 s PCM 44,1 kHz stereo), dinh 9.103-11.641; tien trinh khong phat trong luc tien trinh khac phat -> dinh 1 (khong lot am thanh app khac); tien trinh da thoat -> bao 'Ung dung da dong'.
- Sua khi gop (Claude): CompositionRoot noi live theo patch Codex (ngoai allowlist, Codex xin phep); bo kiem 'dang ban' cua cap nhat app them hang doi hang loat; hook ky thuat khong doi hanh vi.
- ffmpeg essentials 9.1 (gyan.dev, sha256 khop file hash cong bo) co NVENC + libass; ffmpeg+ffprobe ~211 MB (full ~440 MB); test ffmpeg that 24/24 pass voi ca full va essentials.
- Test toan bo tren main @724f033 (khong con worker, 2026-12-03 11:0x): build 0/0; Tests 867 (9 skip); Recorder 124; Windows 852 (1 skip); Python OK (runtime that); self-test OK; render-check 430 pass/0 fail (lan dau 1 loi 'text input preserves player key' do cua so khac lay focus ban phim luc anh dung may; chay lai 2/2 pass - kiem nay phu thuoc focus).
- DA XONG sau khi Codex reset 13:10: soft subtitle theo doan (Claude hoan thien: cat nhanh bam keyframe + bu PTS, cat chinh xac; 4 to hop ffmpeg that pass) va glossary (Codex + Claude: NLLB placeholder, Qwen prompt, Google HTML no-translate, Gemini chi cac cap khop; bang Thuat ngu + CSV trong Cai dat; do that NLLB 25/25 en+zh, Qwen 25/25 en+zh, 1 lan LLM/cau). Cloud (Google/Gemini) chi test bang HTTP gia, CHUA thu that (thieu key).
## Glossary (2026-12-03, dw/glossary) — code/benchmark/render xong; build 0/0 con bi chan
- Them cap thuat ngu, validation/Unicode/longest overlap/CSV, setting JSON lazy qua IArtifactStore, UI trong tab Dich phu de; noi NLLB/Qwen file/sau quay, live final va Dich van ban. Khong doi ASR, media, recorder, queue, update hay dependency.
- NLLB bao ve placeholder rieng tung lan xuat hien, kiem round-trip, fallback dich goc + thay source con nguyen; Qwen prompt chi muc khop, chuan hoa case TARGET da xuat hien, kiem du so lan; khong them tu/cong them ky hieu. Cache bao gom mapping thuc te. Glossary lon chia khoi de giu gioi han giao thuc 256 KiB.
- Chay that bo CU 20 cau/25 lan xuat hien/5 thuat ngu moi cap: NLLB en/zh 25/25 (100%); Qwen truoc 19/25 (76%)/18/25 (72%), sau 25/25 (100%)/25/25 (100%). Qwen 10,53/10,38 s moi 20 cau, 1 lan goi/cau, artifacts=0. Prompt manh hon + canonical cung 100% nhung dao nghia truoc/sau cau zh cuoi -> loai; chon prompt goc + canonical, cau cuoi giu dung nghia. JSON luu doi chung raw/canonical va comparisonRuns; khong doi corpus/tieu chi. Nap Qwen 41,58 s tinh rieng.
- Google: HTML/span translate=no tren term dich khop; Gemini: prompt chi cap khop + chuan hoa case dich. Chua goi cloud that (thieu key); fake HTTP tests xac nhan privacy, escaping, missing target, no extra request; thieu key giu fallback local kem glossary.
- Python runtime unittest 306 pass; C# filter Glossary/Translat/Ai: loi 465 pass/2 opt-in skip, Windows 162 pass/0 skip. Khong NativeClipboardTests/ca Windows suite. Build thuong 0 loi/18 NU1900; du phong --no-restore -m:1 -nr:false -p:UseSharedCompilation=false 0 loi/9 NU1900 (NuGet offline). Khong suppress audit; DUNG nghiem thu 0/0 cho den khi chay lai co NuGet.
- Render-check ban cuoi exit 0, 464 pass/0 fail, 37 kiem rieng glossary, zero binding warning; 6 PNG 820/1000 px trong src/Desktop/artifacts/glossary-settings-*.png, da xem 820-editor/1000-import. Copy libmpv-2.dll tu bin repo chinh dung brief, khong commit dependency nay. Khong tao cua so moi (render dung SettingsWindow hien co).
- Bang so lieu/so sanh/lenh day du/gioi han: `tests/glossary-report.md`, `tests/glossary-benchmark.json`; hop dong tuy chon tai `contracts/Ai/README.md`. Con GUI dialog CSV/xac nhan xoa nhieu, live/record that, cloud that va build 0/0; xem NEXT_STEPS. `git diff --check` pass; khong push/merge.

## Chot M4 + dong goi (2026-12-03 14:4x)
- Glossary: hieu dinh Claude - tieu chi cham ban dau (dem chuoi dich chinh xac, phan biet hoa/thuong) tinh chu hoa dau cau la 'mat thuat ngu' nen Qwen 76%/72% la artifact; buoc chuan hoa cu ep chu thuong ca dau cau lam xau phu de. Nay thuat ngu dich chu thuong GIU chu hoa dau cau (dau van ban/sau .!?/xuong dong/sau ngoac kep), noi khac ep dung cach viet khai bao; dem 'giu thuat ngu' (count_term / CountTerm) chap nhan chuoi dich hoac chi o dau cau dang viet hoa chu cai dau. Test: test_glossary.py, CloudGlossaryCaseTests.cs; do lai that 100% (xem tests/glossary-report.md, glossary-benchmark-rerun.json).
- Soft subtitle theo doan: SoftSubtitleRequest.StartUs/EndUs/Exact; cat nhanh tu keyframe thuc (probe), do PTS cue dau de bu; cat chinh xac ma hoa lai H.264; UI dung chung o 'Chi xuat doan dang chon' voi burn-in.
- Make-UpdateKey.ps1 (sinh cap khoa ECDSA P-256, khoa rieng ngoai repo, ACL chi nguoi dung) + huong dan o packaging/README-build.md; ReleasePublicKey.Pem van TRONG -> app tu choi moi manifest cho den khi anh cap khoa.
- Test toan bo tren main (khong con worker, 2026-12-03 14:3x-14:4x): build 0/0; Tests 905 (10 skip); Recorder 124; Windows 855 (1 skip); Python 307 (runtime that); self-test OK; render-check 467 pass/0 fail x2 (NM_CAMERA_TESTS=1, webcam that).
- Portable cuoi: packaging/out/NeveMedia-portable-2026.12.03.zip 255 MB (thu muc 639 MB; ban cu 340 MB) voi ffmpeg essentials 9.1 (NVENC + libass); Build-Portable verify 16/16; self-test chay TU TRONG goi exit 0; khong kem runtime AI/model/tessdata/khoa; sha256 3890280ac0c78d258d7e712d6716d38aca72464b9eb355c8657a8959d2c9b379.
- Con co the giam them dung luong: bo thu muc x86 (Tesseract x86, ~5 MB) va cac thu muc ngon ngu ve tinh WPF-UI (cs, de, ... ~12 MB); chua lam (rui ro nho, loi it).
