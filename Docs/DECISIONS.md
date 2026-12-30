# DECISIONS

## D-REL1 (2026-12-03) Phat hanh open source
- MIT; chi phat hanh bo cai Inno (bo portable); cap nhat co dinh nolan129/NeveMedia qua GitHub Releases, manifest ky ECDSA P-256, app fail-closed khi khoa rong; kiem khi mo app (toi da 1 gio/lan, cho bo qua phien ban) + Cai dat > Gioi thieu. AppId bo cai khong bao gio doi. Lich su git viet lai sang email an truoc khi public.
## ADR SYS-03 GitHub Releases + installer (2026-12-03, dw/ghupdate; thay ADR SYS-03 portable)
- Nguon co dinh nolan129/NeveMedia, stable release v<SemVer>; pin asset/URL/tag, giu canonical ECDSA P-256 v1, them packages[].kind=installer tuy chon. Pem rong van kiem release nhung khong tai/cai; khong tao khoa phat hanh.
- Khong unzip/helper/portable rollback: khoa file exe sau kiem lai SHA-256/size, UseShellExecute voi /SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1, kiem busy ngay truoc launch, dung ExitCommand hien co. Inno Setup so huu cai de/relaunch; can UAT rieng.
- Startup check nen <=15 s, 1 lan moi session, setting mac dinh bat + moc 1 gio + bo qua version; CLI dac biet khong kiem, ban/chua co main thi hoan. Khong tao lich kiem dinh ky. Cleanup >=7 ngay/ban cu, giu marker launch moi 7 ngay (Inno co the tach tien trinh con), sau do van giu neu PID con song.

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

## ADR M3b-0: Benchmark model dich lon (2026-11-27, RTX 2060 6GB, 16 cau en/zh->vi, chrF tu tao + doc tay)
- NLLB-600M (dang dung): chrF en 69-71 / zh 68-70, ~140-210ms/cau GPU, +1.0GB VRAM.
- NLLB-1.3B: khong tot hon (en 58-63), +1.9GB. Loai.
- NLLB-3.3B beam4: en 66 / zh 64.5, ~360ms, +4.4GB VRAM. Muot hon nhung dat VRAM, khong hon ro ve diem.
- MADLAD-3B: en 62-65 / zh 56-64, 1s/cau, +3.5GB. Loai.
- Qwen3-4B-Instruct-2507 (CT2 int8, apache-2.0): en 70.6 / zh 63.9, ~0.9-1.0s/cau, +4.4GB VRAM. Van phong tu nhien nhat (giu ten/so, khong lan chu Anh), nhung vai loi nghia ('Hoi nghi', '15 gio').
- Ket luan: khong model lon nao thang ro rang 600M ve diem; chat luong cam tinh tot nhat la Qwen3-4B va NLLB-3.3B. Huong: giu NLLB-600M cho live (nhanh), them tuy chon 'chat luong cao' (Qwen3-4B, offline, can ~4.4GB VRAM -> chay khi Whisper da giai phong) vao M3b.

## ADR M3b-1: live
- Audio capture o host (NAudio.Wasapi), worker Python nhan qua pipe MTA1; 1 phien live, loai tru voi job file (AiActivityGate). Loopback im lang = nhay timestamp voi sequence lien tuc (khong phai AudioGap). Overlay mac dinh an khoi video dang quay (WDA_EXCLUDEFROMCAPTURE). Qwen khong dung cho live (VRAM, ~1 s/cue).

### Delta dw/liveapp (2026-12-03, cho noi composition/nghiem thu)
- Process loopback P/Invoke rieng trong Infrastructure.Ai/Live, Windows build >=20348, chi INCLUDE_TARGET_PROCESS_TREE, khong fallback endpoint. PCM16 stereo 44.1 kHz -> adapter Desktop dung lai PcmNormalizer -> mono PCM16/16 kHz; MTA1/worker/gate khong doi. Giu original process handle, poll thoat 100 ms ca khi im lang, timeout activation 8 s, cleanup COM tren luong MTA; callback muon se release ket qua da bi abandon.
- Endpoint system/micro giu NAudio hien co. Router co tuy chon micro mac dinh cho system/app; mixer theo sample position, grace 300 ms, bo dem huu han, clip PCM16. Loi bat ky nguon nao dung ca live, khong chuyen sang am thanh he thong. Backend cu tu choi Application request de tranh coi enum moi la micro.
- Danh sach ung dung = cua so hoac session audio active, bo NeveMedia; khong tu chon PID. Setting `ai.live.sourceKind` chi luu enum; PID/deviceId khong luu. Source kind enum giu gia tri system=0/micro=1, them Application=2 de tuong thich.
- Chua noi vao CompositionRoot vi brief chi cho phep Services/Ai/**; dang cho xac nhan mo rong 3 cho noi live. Chua kiem P/Invoke/cach ly PCM/quyen/thoat tien trinh tren audio that. Khong xem fake tests hay layout/COM ABI tests la nghiem thu capture that.

## ADR: shell player + bo cong cu chup/quay (2026-12-02)
- Thay D7: cua so chinh chi la video player co menu bar; Cai dat la cua so rieng; man cu thanh cua so rieng mo tu menu. Nguon quay chon bang bo cong cu (Ctrl+Shift+A).
- Phim tat bo cong cu cau hinh duoc, mac dinh Ctrl+Shift+A (trung Feishu -> bao trung, nguoi dung tu doi). Dang ky tren cua so message rieng, khong qua GlobalHotkeys.
- OCR: Windows OCR (en/zh, co san) + Tesseract tessdata_fast (vie+eng, tai lan dau, SHA-256 ghim); auto = chay ca hai, >=30% ky tu CJK thi lay Windows.
- Camera trong bang quay: hoan o dot 1; dot 4 trien khai theo delta ben duoi. Giao dien chup cuon tu thiet ke (Feishu an giao dien khoi anh chup). Cong cu chu thich chia 2 dot.
- Sau moi lan quay (ca Ctrl+Alt+R) mo cua so 'Chinh sua ban quay' thay man Ket qua; Ket qua cu van mo duoc qua 'Tuy chon khac...' va thong bao phu de.
- GIF: 12.5 fps (25/2, chinh xac 8/100 s), rong <= 960, palettegen/paletteuse; chia se/luu giu dung dinh dang nguon (MP4 hoac GIF).
- Lop phu chup: anh tinh tung man hinh, mot cua so moi man hinh (PMv2, pixel vat ly), WDA_EXCLUDEFROMCAPTURE; kiem GUI bang hanh vi (clipboard/pixel) vi khong chup duoc lop phu.

## ADR: tin cay model khi liet ke
- SHA-256 day du chi o InstallAsync (marker ghi sau verify). ListAsync/khoi dong chi kiem marker + descriptor + kich thuoc file. Doi noi dung giu nguyen kich thuoc khong bi phat hien luc liet ke (danh doi lay toc do); co the them nut 'Kiem tra toan ven' sau.

## ADR Camera dot 4 (2026-12-02, delta cua Claude)
- Dung overlay PiP SRL 7.0.1; chi canh bao/fallback khi kiem thiet bi, dung overlay hoac khoi dong bao loi. Chap nhan khong phat hien mat hinh giua luc quay.
- Luu cung recording.captureOptions, khong migration/dependency moi, khong preview UI hay track rieng; chi tiet CAPTURE_SHELL_DESIGN.md muc 2.7.

## ADR Dot 4 (2026-12-02)
- Nut Dich: engine cloud co key -> cloud; thieu key hoac chon local -> NLLB-600M local qua worker AI (khong gui van ban di dau); fallback tu dong khi key bi go giua chung.
- H.265 NVENC nham 98% muc tieu, noi suy tuyen tinh tu hai lan do, bat dau dung khi >=95% va <= muc tieu; toi da 3 lan thu. TargetMet van chi dung khi byte that <= muc tieu.
- Moi worker song song chay trong git worktree rieng (NeveMedia.wt\<viec>, nhanh dw/<viec>); gop bang merge --no-ff; test UI/clipboard chay sau khi het worker.
## ADR Audio dot 5 (2026-12-02, dw/meter)
- Dung peak Gain tung source cua SRL 7.0.1 (da reflection DLL + doi chieu source cung tag), map bang AudioSourceBase.ID; tat PCM preview. Event AudioMeter v1 tuy chon, max 10 Hz, coalesce ca worker va UI, khong storage update/NAudio/thu audio rieng.
- Dung detector AudioGap theo brief khi API khong du tin cay: managed packet khong co PTS/QPC/discontinuity/trang thai WASAPI rieng nguon; native pad zeros nen absence/gain=0 khong chung minh gap. Khong dung bo thu song song de khang dinh luong SRL bi dut. Can thay doi backend lo evidence truoc khi lam detector.
- AudioGap nhan qua IPC chi di toi canh bao vang, khong Failed/pause/stop. Test fake chi xac nhan isolation; capture va audio that chua kiem trong sandbox. Chi tiet va dinh nghia gap: contracts/README.md.
## ADR DPI dot 5 (2026-12-02, dw/dpi)
- Giu PMv2, physical pixels, mot HWND moi man hinh; DIP chi dung cho layout noi bo cua WPF. Input Round(AwayFromZero), kich thuoc panel Ceiling; origin desktop khong chia DPI. Move HWND sang man dich truoc khi lay scale, roi reassert native bounds.
- Anh tinh khong the tai su dung sau khi map monitor/bounds/DPI doi: huy phien chup/chup cuon va yeu cau chon lai. Poll 250 ms de thay ca DPI-only/change tren man khong co HWND; thao tac quan trong kiem dong bo. Controls/scrim quay dong khi map doi, khong tu stop/restart recorder; pin la anh doc lap nen giu va dua ve man con lai.
- Manifest KHONG doi o dot nay: DPI van di qua PhysicalDpiScope (PMv2 theo luong) cho lop phu chup. De xuat khai dpiAwareness=PerMonitorV2 toan tien trinh (WPF App.g.cs khong goi WinForms ApplicationConfiguration.Initialize; chi can dpiAwareness vi app yeu cau Windows >= 10.0.19041, legacy dpiAware gay WFO0003) bi Claude go ra vi doi che do DPI cua ca player libmpv/Cai dat; chi them khi anh kiem GUI tren may nhieu DPI. Tham chieu: Microsoft application manifests.
- Khong coi pure tests la nghiem thu HWND/GUI/WDA. Khong suppress NU1900 de dat 0/0; giu trang thai chua nghiem thu cho den khi build voi NuGet binh thuong va Claude kiem may that.

## ADR xem truoc camera luc quay (2026-12-03)
- Xem truoc tren man hinh la cua so rieng cua host (WinRT MediaCapture SharedReadOnly), KHONG phai noi dung ghi; WDA_EXCLUDEFROMCAPTURE de video chi co PiP do SRL ghep. Mo sau khi worker giu camera; loi chi mat xem truoc. Khong doi cach worker ghi camera.
- Cua so Chinh sua ban quay dung ui:TitleBar (FluentWindow khong tu ve nut dong neu thieu TitleBar).

## ADR dot 6 (2026-12-03)
- Vien khi quay chi gan voi man hinh co that (khop theo thiet bi); nguon mat thi dong vien, khong thay bang man hinh khac, khong dung recorder. Test cua vien khai man hinh gia qua RecordingBorderLayout.Displays.
- Xem truoc camera: cong tac nam o phia Desktop (OverlayPreferences), khong dua vao hop dong worker; camera trong video van do SRL ghep.
- Test timeout chap chon do tai may: khong tang watchdog; dieu tra tiep chi khi tai hien duoc.

## ADR cua so (2026-12-03)
- Quay tu bo cong cu = vung co dinh; khong theo cua so nguon, khong dung recorder khi cua so nguon dong. Giu nguyen theo yeu cau cua anh.
- Quy uoc: moi cua so thuong (khong phai lop phu/ghim/thanh noi) phai co thu nho/phong to/dong; FluentWindow bat buoc kem ui:TitleBar; render-check kiem bang HasWindowButtons.

## ADR SYS-03 (2026-12-03, dw/update)
- Dung ECDSA P-256/SHA-256 (BCL System.Security.Cryptography), chu ky IEEE P1363 64 byte, thay Ed25519 theo phuong an du phong duoc brief cho phep: ref pack .NET 10 tren may khong co Ed25519 API. Khong NuGet moi/tu cai thuat toan. Schema xac dinh ro `nevemedia.update.ecdsa-p256.v1`, canonical byte v1 mo ta tai `contracts/Update/README.md`; test key sinh ngau nhien.
- Khoa cong khai tin cay phai do chu du an cung cap va nhung trong `ReleasePublicKey.cs`; hien rong -> fail closed. Khong tao khoa phat hanh thay chu du an, khong commit/private key trong setting hay lay khoa tu manifest. Make-UpdateManifest nhan duong dan PEM ben ngoai repo; smoke test xoa khoa private trong finally.
- Khong server co dinh/auto-check. URL SQLite `update.manifestUrl.v1`, rong = tat; chi GET HTTPS, redirect HTTPS toi da 5, khong cookies/proxy/auth, User-Agent chung. Manifest 256 KiB, zip 1 GiB, extract 2 GiB/30000 entry, quota Updates 4 GiB + disk reserve 1 GiB; khong dong bo quota nay voi cache video.
- Storage/Update so huu tai/hash/unzip; Application/Update so huu hop dong/SemVer/activity policy; Desktop so huu UI, snapshot busy + SQLite jobs va handoff. Verify chu ky truoc GET package; hash/size truoc unzip; verify lai zip va tao payload moi khi apply. Tu choi absolute/traversal, Windows devices/ADS/control chars, case collisions va reparse/symlink.
- Apply chi portable, kiem lai shell/editor/AI/live/model/queue sau async preparation va ngay truoc launch/shutdown; editor dang mo thi yeu cau luu/dong. Helper trusted cua app hien tai duoc embed/copy ra staging, chay Windows PowerShell 5.1, cho parent thoat toi da 60 s. Thu muc app va cha phai ghi duoc; khong admin. CSProj copy helper vao publish, giu nguyen Build-Portable.ps1.
- Helper tao ban thay the o thu muc anh em, copy ca ban cu roi chep goi moi de giu file nguoi dung khong nam trong goi; rename ban cu sang .bak, giu mot backup co marker so huu. Khong xoa .bak khong co marker. Loi copy/rename/launch hoac exit loi trong 2 s -> restore ban cu; log o staging. Khong phai health check toan app/rollback migration; can UAT voi app that. Khong cham LocalAppData/video/model/runtime AI.
- Build 0/0 chua nghiem thu: co du phong common.md loai CS2012 nhung con NU1900 do sandbox offline. Khong tat/suppress audit de tao 0 canh bao.
## ADR SYS-04 batch queue (2026-12-03, dw/queue)
- Chi nen va tao phu de file; khong batch cat. Queue thuoc Application/Batch, toi da 100 muc hien thi (gom ca muc da ket thuc), hai lane FIFO doc lap, moi lane 1 job. Retry muc loi dua ve cuoi lane; pause chi ngan bat dau job moi, van cho them file.
- BatchAiAdmission cho cong AI bang reservation TryEnter(false) co huy; giu reservation den khi SubtitleService ket thuc de live khong chen giua buoc kiem tra va chay. Trong luc cho, muc van Queued va khong chiem lane nen. Khong doi hanh vi AiActivityGate/SubtitleService cu.
- ServiceBatchJobRunner goi lai IMediaToolsService/ISubtitleService; admission, quota, lease, publication, retention va bao ve artifact van do dich vu don le quan ly. Khong chon duong dan output, khong ghi de nguon/artifact. Dang ky file nguon qua LibraryService sau khi ffprobe doc thanh cong; giu ownership da co.
- Queue chi song trong session, khoi dong lai rong; job/artifact metadata do dich vu cu luu khong phai persistence cua danh sach batch. Xoa muc da xong bo ca Done/Failed/Canceled khoi danh sach, khong xoa file; giai phong slot khi ca 100 muc deu loi.
- BatchViewModel rieng, cua so cong cu WPF-UI mo tu Cong cu, footer co dinh va danh sach cuon. DesktopHost tinh queue vao busy khi dong/thoat, huy va doi job khi da xac nhan; khong dua queue vao MainViewModel.IsBusy vi AI khong duoc chan recorder. Huy de thoat khong vo hieu queue neu recorder/editor khac con ban va app chua thoat.

## ADR AI-07 glossary (2026-12-03, dw/glossary)
- Dung IArtifactStore mot setting JSON ai.translation.glossary, lazy va snapshot bat bien; thieu/hong ve rong, bat mac dinh. Matching NFC, uu tien term dai, word boundary Unicode cho Latin/Viet va cho phep Han lien ke; source case-sensitive tuy chon, target giu dung cach viet.
- NLLB placeholder ASCII rieng tung occurrence, collision-free; mat/bien dang/lap token thi bo ket qua, dich source goc roi thay source term con nguyen. Khong doan synonym/chen term de tang retention. Optional glossary tren lenh cu; danh sach lon staging SetGlossary 64 muc/khoi + glossaryRef trong exclusive session, khong tang frame limit 256 KiB.
- Qwen giu prompt goc voi cac cap khop cau; canonicalize CHI case cua target da hien dien, kiem du occurrence, thieu thi pending/loi. Do doi chung raw 76%/72%, canonical 100%/100%; moi cau 1 inference. Prompt ep verbatim khong tang raw retention va dao nghia truoc/sau o cau zh cuoi -> khong chon. Khong doi bo benchmark, khong noi long cham chuoi dich. So lieu/outputs o tests/glossary-benchmark.json.
- Cloud chi gui muc khop: Google HTML-encode va span translate=no bao ve TARGET; Gemini cap khop trong prompt + kiem du dich. Khoi UI nam trong Cai dat > Phu de AI > Dich phu de, khong cua so moi. Chua goi cloud that, chua nghiem thu build 0/0 vi NuGet audit offline; khong suppress audit.

## ADR M4 (2026-12-03)
- Glossary: khop thuat ngu o host/worker chi gui cac cap khop cau len cloud; NLLB bao ve bang placeholder (fallback dich lai + thay co kiem soat), Qwen qua prompt (1 lan goi/cau, chuan hoa cach viet thuat ngu dich); chu hoa dau cau cua thuat ngu dich chu thuong duoc giu va tinh la giu thuat ngu.
- Soft subtitle theo doan: cat nhanh dua tren keyframe that + bu PTS do duoc (khong tin mốc nguoi dung); cat chinh xac ma hoa lai.
- Nen H.265 theo dung luong dung preset p1 (NVENC p4 hut CBR tren noi dung tinh); doi lai chat luong hinh/bit co the thap hon, chua do VMAF.
- Dong goi portable dung ffmpeg essentials (gyan.dev, hash doi chieu); khong kem runtime/model/tessdata/khoa.

## Hop dieu khien khi quay (2026-12-23, chu du an chot)
- Mac dinh luon o goc tren ben phai WorkingArea cua man hinh dang quay (khong bam theo vung quay); keo duoc nhung bi kep trong man hinh, khong luu vi tri giua cac lan quay.
- O tick/nut tron chi co 2 trang thai mau: khong hieu ung re chuot (Theme/Dark.xaml).
- `new Window` thuan nho hon 460x320 phai dat MinWidth/MinHeight = 0 (style ngam dinh cua WPF-UI).

## Goi FFmpeg va mo lai app sau khi cai (2026-12-23)
- Moi noi tim FFmpeg/ffprobe dung MediaToolLocator (Tools\ kem app truoc, PATH sau, luon tra ve file that chu khong phai symlink).
- Khong duoc de loi cong cu ngoai lam mat ban quay: FFmpeg khong chay duoc thi xuat thang ban da quay.
- Bo cai mo app qua explorer.exe, khong mo truc tiep (tranh ke thua RedirectionGuard). Khong tat RedirectionGuard cua bo cai.


## Chuyen sang Rust tung phan (2026-12-23, chu du an duyet)
- Theo Docs/RUST_MIGRATION_PLAN.md: trinh phat truoc, giu C# cho quay/AI/bien tap. Giao dien Slint, renderer software (nhe, khong can GPU cho UI); se xem lai neu lop phu/DPI khong dat.
- Trinh phat Rust noi voi C# bang lenh "shellcmd" tren pipe single-instance san co (khong tao kenh moi); C# chi nhan danh sach action co dinh va kiem lai duong dan file. App C# van la noi duy nhat ghi metadata.sqlite.
- Cua so video la HWND con bi vo hieu hoa (WS_DISABLED) de chuot/keo tha ve Slint; goi y nut va menu toc do dung loai goc cua Windows vi popup cua Slint bi video che.
- Menu gan day cua Rust chi lay artifact Ready: khong bao gio phat capture.partial tu cache.
- (1.0.12) Khong dang ky lai loai file: NeveMedia.Desktop.exe nhan file roi chuyen cho trinh phat; bo cai chi them NeveMediaPlayer.exe vao danh sach "Mo bang".
- (1.0.12) Slint dung theo GPL-3.0: ban nhi phan NeveMediaPlayer.exe phan phoi theo GPL-3.0 (cung nap libmpv GPL), ma nguon trong rust/ van MIT.
- (1.0.12) Phien ban trong Directory.Build.props va rust/Cargo.toml phai trung, bo cai dung lai neu lech.
- (GD 2) Khay va phim nong nam trong tien trinh rieng cung file exe voi trinh phat (`--tray`), khong nap Slint/libmpv. Chi mot ben giu phim nong tai mot thoi diem.
- (GD 2) Khoa Run cua Windows van tro NeveMedia.Desktop.exe --tray (C# bat khay roi thoat, ~0,5 s): khong phai sua khoa cu, ha cap van chay.
- (GD 2) C# thoat khi ranh 5 phut; dieu kien ranh dung lai BusyReason cua bo cap nhat + khong con cua so nao nhin thay duoc. Dang nghi ngo thi khong thoat.
- (GD 2) Thu ban moi canh ban dang cai: dat NEVEMEDIA_DESKTOP_SCOPE va NEVEMEDIA_PLAYER_SCOPE, doi USERPROFILE + LOCALAPPDATA o tien trinh cha. Co SCOPE thi app khong dung toi khoa Run va lien ket file cua nguoi dung.
- (GD 2, chu du an chot 2026-12-23) Co cong tac giu C# trong RAM de chup tuc thi; mac dinh tat (uu tien RAM thap).
- (Chu du an chot 2026-12-24) Dong cua so chinh luon thu ve khay, khong con la tuy chon trong Cai dat.
- Mau khi re/nhan chuot cua control WPF-UI phai ghim trong Theme/Dark.xaml (mac dinh cua thu vien ra trong suot hoac den); them control moi thi ghim luon va kiem trong render-check.

## Nhieu man hinh (2026-12-26, chu du an yeu cau)
- "Tat ca man hinh" la mot CaptureSource voi NativeTarget "*" va Bounds = hinh chu nhat bao; quay luon gui kem vung, worker tu chia theo man hinh. Khong tao CaptureKind moi.
- Vung chi cham mot man hinh thi giu tron trong man hinh do; cham tu hai man hinh thi duoc phu ca cho trong (ra mau den).
- Vung nam tren nhieu man hinh thuoc ve cua so lop phu noi bat dau keo; cac cua so khac chi chuyen chuot va ve phan cua minh. Van moi man hinh mot HWND de dung DPI.
- Do phan giai chon trong Cai dat tinh cho MOT man hinh; video nhieu man hinh lon theo, tran 4096x2304, bitrate x1-4 theo dien tich. Kich thuoc luon chan (le thi thu vien co gian lam mo chu).
- Vung da nho cua "tat ca man hinh" bi bo khi cach sap man hinh doi. Chup cuon chi lam trong mot man hinh.
- Kiem lop phu that ma khong chiem man hinh nguoi dung: `--self-test --screens-only` tren desktop rieng (CreateDesktop).

## Phu de truc tiep (2026-12-30, chu du an yeu cau sua)
- Live uu tien "co ban dich ngay" hon "ban dich da kiem": chi bo ban dich khi chu so trai voi cau goc. Phu de file van kiem chat nhu cu.
- NLLB chi nhan tung cau mot; dua nhieu cau cung luc model bo bot cau ma khong bao loi (ap dung ca phu de file va dich van ban).
- Cau dang noi chi dich bang model tai may, khi may dich nhanh va hang doi ngan; khong gui cau do dang len dam may (ton luot goi).
- So sanh hai lan nhan dang theo THOI DIEM het cau, khong theo chu: mot ten viet khac nhau khong duoc giu ca doan lai.
- Khung phu de khong bao gio thay ngay cau chua doc kip; no cao len tren, canh duoi dung yen.
- Bat/tat live (phim nong, menu, khay) luon bao ket qua ngay o cho phu de, vi nguoi dung dang nhin phim chu khong nhin app. Bam them trong luc dang khoi dong thi bo qua, khong huy.
- Khong nho lau trang thai "thieu runtime": hoi lai moi lan bat.
