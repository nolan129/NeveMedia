# Thiết kế: Shell kiểu video player + Bộ công cụ chụp/quay (Ctrl+Shift+A)

Phiên bản 1 (2026-12-02). Thay thế điều hướng 6 mục (D7). Tham chiếu hành vi: bộ công cụ Ctrl+Shift+A của Feishu
(đã khảo sát trực tiếp trên máy tham chiếu). Mục nào ghi "Đợt 2" thì chưa làm ở đợt 1.

## 1. Cửa sổ chính = video player (SH)

- SH-01 Bỏ `NavigationView` (cột trái), trang Chủ (`Home.xaml`, `HomeViewModel`) và cơ chế chuyển trang trong cửa sổ chính.
  Cửa sổ chính chỉ còn: TitleBar → **menu bar** → vùng video (`PlayerSurface`, chiếm hết chỗ còn lại) → thanh trạng thái
  (`Notice` + `SubtitleNotices` như hiện tại). Không có file: vùng video hiện gợi ý "Kéo thả video vào đây hoặc Tệp > Mở file… (Ctrl+O)".
- SH-02 Menu bar (WPF `Menu`, theo theme tối hiện có). Phím tắt ghi bên phải mục (`InputGestureText`) và hoạt động khi cửa sổ chính có focus:
  - **Tệp**: Mở file… (Ctrl+O) · Mở gần đây ▸ (10 file mới nhất từ thư viện + "Xem tất cả file gần đây…") · Đóng file (Ctrl+W) ·
    ─ · Chụp / quay màn hình (hiện phím tắt đang cấu hình, mặc định Ctrl+Shift+A) · ─ · Thoát (thoát hẳn, như mục tray "Thoát").
  - **Phát lại**: Phát/Tạm dừng (Space) · Dừng · Tua lui 5 giây (←) · Tua tới 5 giây (→) · Khung hình trước (,) · Khung hình sau (.) ·
    Tốc độ ▸ (0.5× 0.75× 1× 1.25× 1.5× 2×, có dấu chọn) · Lặp lại (bật/tắt) · ─ · Chụp khung hình.
  - **Âm thanh**: Tăng âm lượng (↑) · Giảm âm lượng (↓) · Tắt tiếng (M) · Track âm thanh ▸ (danh sách động, có dấu chọn).
  - **Video**: Toàn màn hình (F, Enter, double-click vùng video; Esc thoát) · Luôn ở trên cùng (bật/tắt) · Tỉ lệ khung hình ▸ (Mặc định, 16:9, 4:3, 21:9).
  - **Phụ đề**: Track phụ đề ▸ (động) · Tải phụ đề từ file… · ─ · Tạo phụ đề AI cho video này… · Chỉnh sửa phụ đề… ·
    Xuất video có phụ đề… · ─ · Phụ đề trực tiếp (bật/tắt, Ctrl+Alt+L) · Bảng phụ đề trực tiếp… · Tạo phụ đề cho file khác…
  - **Công cụ**: Nén / Cắt / Chuyển đổi… · File gần đây… · Model & Tài nguyên AI…
  - **Cài đặt…** (Ctrl+,) — mục cấp cao nhất.
  - **Trợ giúp**: Phím tắt · Giới thiệu.
  Mục không áp dụng (chưa mở file, đang bận) phải bị vô hiệu (CanExecute), không ẩn.
- SH-03 Các màn cũ chuyển thành **cửa sổ riêng** (non-modal, Owner = cửa sổ chính, mỗi loại một instance: mở lại thì Activate):
  File gần đây (`Recent.xaml`), Nén/Cắt/Chuyển đổi (`Editor`/`MediaEditorView`), Phụ đề cho file khác + Trực tiếp (`SubtitlePage`/`LiveSubtitleView`),
  Phụ đề AI của video đang phát (nội dung panel "Phụ đề & Dịch" + track/độ trễ/cỡ chữ đang nằm cạnh player).
  Tái sử dụng DataTemplate/UserControl và ViewModel hiện có; không viết lại logic.
- SH-04 **Cửa sổ Cài đặt riêng** (`SettingsWindow`, non-modal, Owner = cửa sổ chính, một instance, không đè/thay nội dung cửa sổ chính).
  Tab: Chung · Quay màn hình · Chụp màn hình · Player · Phụ đề AI · Model & Tài nguyên · Lưu trữ · Phím tắt · Giới thiệu.
  - "Quay màn hình" = toàn bộ cấu hình của trang Quay cũ trừ chọn nguồn và nút Bắt đầu/Hủy (preset, độ phân giải, FPS, chất lượng, ước tính,
    loa/micro + thiết bị, chế độ thu âm ứng dụng, con trỏ, hiệu ứng click, viền khi quay, đếm ngược, tự tạo phụ đề sau khi quay,
    hành động sau khi quay, thư mục lưu). Nguồn quay giờ do bộ công cụ chụp/quay chọn.
  - "Chụp màn hình" (mới): phím tắt mở bộ công cụ (ô ghi phím, mặc định Ctrl+Shift+A, báo khi trùng), ngôn ngữ OCR
    (Tự động / Tiếng Việt / English / 中文), thư mục lưu ảnh (mặc định `Pictures\NeveMedia`), định dạng ảnh (PNG/JPG).
  - "Phụ đề AI" = cài đặt phụ đề cũ + "Phụ đề trực tiếp" (overlay) + "Dịch phụ đề".
  Menu "Công cụ > Model & Tài nguyên AI…" mở cửa sổ Cài đặt ở đúng tab đó (các chỗ đang `Navigate("settings")` + chọn tab cũng vậy).
- SH-05 Sau khi quay xong: đợt 1 mở cửa sổ Kết quả (host `Result` view hiện có) thay cho `Navigate("result")`;
  đợt 2 thay bằng hộp thoại "Chỉnh sửa bản quay" (mục 2.6). Thông báo "Xem phụ đề" ở thanh trạng thái mở cửa sổ đó.
- SH-06 Giữ nguyên: tray, single instance + mở file từ dòng lệnh, Ctrl+Alt+R/P/L, đóng cửa sổ khi đang bận → ẩn xuống tray.

## 2. Bộ công cụ chụp/quay (CAP)

### 2.1 Gọi bộ công cụ
- CAP-01 Phím tắt toàn cục cấu hình được (setting `capture.hotkey`, mặc định `Ctrl+Shift+A`, chuỗi dạng `Ctrl+Shift+A`/`Alt+A`).
  `RegisterHotKey` thất bại → thông báo nền tảng: "Phím tắt {0} đang bị ứng dụng khác dùng (ví dụ Feishu). Đổi trong Cài đặt > Chụp màn hình."
  Đổi phím trong Cài đặt có hiệu lực ngay (gỡ đăng ký cũ, đăng ký mới; thất bại thì giữ phím cũ và báo).
- CAP-02 Cũng mở được từ: menu Tệp > Chụp / quay màn hình, menu tray "Chụp / quay màn hình". Đang mở rồi thì bỏ qua lần gọi mới.
  Đang quay video → không mở (báo "Đang quay").

### 2.2 Lớp phủ chọn vùng (dùng chung cho 4 chế độ)
- CAP-10 Ngay khi gọi: chụp **ảnh tĩnh** từng màn hình (pixel vật lý) TRƯỚC khi hiện bất cứ thứ gì, đồng thời chụp danh sách cửa sổ
  hiện có theo thứ tự z (để nhận diện). Mỗi màn hình một cửa sổ phủ borderless, topmost, phủ kín màn hình đó, hiện ảnh tĩnh tối đi
  (đen ~45%); vùng chọn/vùng nhận diện hiện ảnh gốc không tối. Lớp phủ đặt `WDA_EXCLUDEFROMCAPTURE`. Phải khớp pixel vật lý trên mọi màn
  hình, kể cả hai màn hình khác DPI (máy tham chiếu: 2 màn hình 1920×1200 cạnh nhau, màn trái tọa độ âm).
- CAP-11 Thanh chọn chế độ: viên thuốc tối bo góc ở giữa phía trên màn hình đang chứa con trỏ (cách mép trên ~120 px vật lý ở 100%),
  có tay nắm ⋮⋮ để kéo di chuyển, 4 mục: **Chụp màn hình · Chụp cuộn · Quay màn hình · Ảnh thành văn bản**; mục đang chọn nền trắng chữ đen,
  mục khác chữ trắng. Có từ hai màn hình thì thêm nút **Tất cả màn hình** (Ctrl+A): chọn một vùng phủ mọi màn hình cho chế độ đang bật.
  Mặc định "Chụp màn hình". Đổi chế độ được cho tới khi chế độ đó bắt đầu (chụp cuộn đã bấm Bắt đầu, quay đã bấm Quay).
- CAP-12 **Tự nhận diện** khi chưa kéo: di chuột → tô viền xanh (#3B82F6, 2 px) quanh cửa sổ cấp cao nhất đang hiển thị dưới con trỏ
  (dùng `DWMWA_EXTENDED_FRAME_BOUNDS`, bỏ qua cửa sổ của mình, cửa sổ cloaked/minimized/vô hình/kích thước 0; cắt theo màn hình);
  con trỏ ở desktop/nền → cả màn hình. Click (nhấn-thả, di chuyển < 4 px) = lấy vùng đang nhận diện. Kéo ≥ 4 px = vùng tự do.
  Vùng được **tràn qua nhiều màn hình** (kéo, đổi cỡ, di chuyển, cửa sổ nằm vắt qua chỗ nối); vùng chỉ chạm một màn hình thì không vượt ra
  khỏi màn hình đó. Kéo gần chỗ nối (16 px) thì bám vào mép. Chỗ không có màn hình nào (hai màn hình lệch cao thấp) ra màu đen.
  Thanh công cụ và bảng chế độ nằm ở màn hình có con trỏ; viền và nhãn kích thước chỉ vẽ một lần.
- CAP-13 Kính lúp theo con trỏ khi đang chọn/kéo/chỉnh tay nắm (lệch phải-dưới, lật khi sát mép): phóng ~8× vùng ~17×13 px có chữ thập,
  bên dưới: "Tọa độ: x,y" · ô màu + "RGB: r,g,b" (Shift đổi sang "HEX: #RRGGBB") · "Ctrl+C để sao chép màu" · "Shift để đổi RGB/HEX".
  Ctrl+C sao chép giá trị màu đang hiện.
- CAP-14 Nhãn kích thước "W x H" (pixel vật lý) phía trên góc trái vùng chọn. Sau khi có vùng: 8 tay nắm + kéo bên trong để di chuyển
  (khi chưa chọn công cụ vẽ), phím mũi tên dịch 1 px (Shift 10 px). Chuột phải: đang có vùng → quay về chọn lại; chưa có → thoát.
  Esc → thoát toàn bộ, không để lại gì.

### 2.3 Chế độ Chụp màn hình
- CAP-20 Có vùng → thanh chú thích ngay dưới vùng, căn mép phải theo mép phải vùng (không đủ chỗ thì đặt phía trên, rồi bên trong).
  Thứ tự (tooltip tiếng Việt): Hình chữ nhật · Oval · Đường thẳng · Mũi tên · Vẽ tay · Chữ · Tag đánh số │ Làm mờ (mosaic) · Bút dạ quang* ·
  Watermark* · Ghim lên màn hình* · Dịch* · Ảnh thành văn bản* · Đọc mã QR* · Chụp cuộn* │ Hoàn tác · Tải về · Hủy (✕ đỏ) · Lưu vào clipboard (✓ xanh).
  (*) = Đợt 2: đợt 1 vẫn hiện nút nhưng vô hiệu, tooltip "Sắp có".
- CAP-21 Công cụ vẽ có bảng phụ: 6 màu (đỏ mặc định, vàng, xanh lá, xanh dương, trắng, đen) + 3 cỡ nét. Chữ: cỡ chữ + màu, gõ trực tiếp,
  Enter/xuống dòng bằng Shift+Enter, click ra ngoài để chốt. Tag: hình tròn đánh số tự tăng 1,2,3… Mosaic: cỡ cọ, làm vỡ điểm ảnh của ảnh gốc.
  Hoàn tác (Ctrl+Z) gỡ thao tác cuối. Đợt 1 không cần chọn/sửa lại hình đã vẽ.
- CAP-22 Lưu vào clipboard (✓, Enter, double-click trong vùng): ghép ảnh vùng + chú thích ở độ phân giải vật lý → clipboard (CF_DIB + "PNG"),
  đóng lớp phủ. Tải về: hộp thoại lưu (thư mục `capture.saveFolder`, tên `NeveMedia_yyyyMMdd_HHmmss.png|jpg`), đóng sau khi lưu.
- CAP-23 Đợt 2: Bút dạ quang (nét rộng bán trong suốt); Watermark (chữ lặp chéo, nội dung trong Cài đặt); Ghim lên màn hình (cửa sổ nổi
  topmost chứa ảnh, kéo di chuyển, cuộn chuột thu phóng, double-click/Esc đóng, menu chuột phải: sao chép/lưu/đóng); Dịch (OCR → dịch bằng
  engine dịch đã có → bảng như 2.5); Ảnh thành văn bản (bảng 2.5); Đọc mã QR (ZXing.Net, bảng kết quả + Sao chép / Mở liên kết);
  Chụp cuộn (chuyển sang 2.4 với vùng hiện tại).

### 2.4 Chế độ Chụp cuộn (giao diện tự thiết kế; Feishu ẩn giao diện này khỏi ảnh chụp)
- CAP-30 Có vùng → nút "Bắt đầu chụp cuộn" dưới vùng (kèm dòng gợi ý "Cuộn chuột trong vùng chọn để chụp dài thêm").
  Chụp cuộn chỉ làm trong một màn hình: vùng nằm trên nhiều màn hình thì hiện lời nhắc thay cho nút.
- CAP-31 Bấm Bắt đầu: bỏ lớp phủ ảnh tĩnh; hiện viền xanh quanh vùng bằng các cửa sổ mảnh click-through (không che vùng, để lăn chuột đi
  thẳng xuống ứng dụng bên dưới), `WDA_EXCLUDEFROMCAPTURE`; bảng xem trước bên phải vùng (hoặc bên trái nếu thiếu chỗ): ảnh dài thu nhỏ lớn dần,
  "Cao: N px", nút "Xong" / "Hủy". Ảnh đầu tiên = vùng lúc bấm Bắt đầu.
- CAP-32 Mỗi lần lăn chuột (hook `WH_MOUSE_LL`) và theo nhịp ~150 ms khi đang có lăn: chụp vùng (BitBlt màn hình), tìm độ dịch dọc so với khung
  trước bằng so khớp hàng (bỏ dải đầu/cuối giống hệt nhau, ví dụ header cố định), nối phần mới vào đáy. Cuộn lên/không đổi → không nối.
  Trần 30000 px (đạt trần thì tự dừng và báo). Thuật toán ghép là hàm thuần, có test.
- CAP-33 Xong → mở cửa sổ thường "Ảnh chụp cuộn" hiển thị ảnh dài (cuộn được) với cùng thanh chú thích (2.3); Hủy/Esc → bỏ.

### 2.5 Chế độ Ảnh thành văn bản (OCR)
- CAP-40 Thả chuột/click xong vùng → chạy OCR ngay; bảng dưới vùng: tiêu đề "Ảnh thành văn bản", nút ✕, vòng xoay khi đang nhận dạng,
  sau đó ô văn bản chỉ đọc (cuộn được), nút "Chỉnh sửa" (cho sửa) và "Sao chép" (sao chép văn bản, giữ bảng mở). Lỗi → thông báo trong bảng.
- CAP-41 Engine: tiếng Anh/Trung dùng Windows OCR (`Windows.Media.Ocr`, có sẵn trên máy: en-US, zh-Hans-CN, zh-Hant); tiếng Việt dùng
  Tesseract offline (dữ liệu `vie` + `eng` từ tessdata_fast, tải lần đầu vào `%LOCALAPPDATA%\NeveMedia\Ocr\tessdata`, kiểm SHA-256 cố định).
  Setting `capture.ocrLanguage`: `auto` (mặc định) | `vi` | `en` | `zh`. `auto`: chạy song song Tesseract `vie+eng` và Windows OCR `zh-Hans-CN`
  (nếu có); kết quả Windows có ≥ 30% ký tự CJK → lấy Windows, ngược lại lấy Tesseract. Ảnh nhỏ phóng 2× trước khi nhận dạng.
  Chưa có dữ liệu Tesseract → tải (hiện tiến độ trong bảng); không tải được → báo lỗi, gợi ý chọn English/中文.

### 2.6 Chế độ Quay màn hình (đợt 2)
- CAP-50 Có vùng → bảng giữa vùng: nút lớn "Quay" (xanh); "Định dạng: ● MP4 ○ GIF"; công tắc biểu tượng: Loa, Micro (▾ thiết bị),
  Hiệu ứng chuột (▾ con trỏ / hiệu ứng click), Camera (thiết bị/góc/cỡ, mục 2.7). Mặc định lấy từ Cài đặt > Quay màn hình; thay đổi ở đây được nhớ.
- CAP-51 Bấm Quay → đóng lớp phủ ảnh tĩnh → (đếm ngược theo Cài đặt) → quay vùng qua pipeline hiện có (`CaptureKind.Region` trên màn hình
  chứa vùng, `RecordingController`). Trong khi quay: tối ngoài vùng (click-through, không ghi vào video), viền vùng, thanh một hàng (44 DIP)
  luôn mở ở góc trên bên phải vùng làm việc của màn hình đang quay: ⋮⋮ · "00:00:23 / 01:00:00" · mức âm · nút biểu tượng Tạm dừng/Tiếp tục ·
  nút đỏ Dừng. Kéo được nhưng không ra khỏi màn hình; lần quay sau về lại góc. Đủ 1 giờ → tự dừng.
  Vùng tràn nhiều màn hình hoặc "Tất cả màn hình": worker nhận nguồn `Desktop` + hình chữ nhật trên desktop, ghép từng màn hình thành một video.
  Độ phân giải trong Cài đặt tính cho một màn hình, video chung lớn theo (trần 4096×2304), bitrate tăng theo diện tích (tối đa 4 lần).
  Viền quay vẽ theo từng màn hình, không có vạch ở chỗ nối; đếm ngược hiện ở màn hình chính.
- CAP-52 Dừng → cửa sổ "Chỉnh sửa bản quay": xem lại (mpv), dòng thời gian có 2 tay nắm cắt đầu/đuôi, nút phát, "00:00:00 / 00:00:24",
  nút "Tải về", "Sao chép vào clipboard", "Mở trong player". Có cắt → ffmpeg tạo bản mới trước khi lưu/sao chép. GIF → ffmpeg chuyển
  (palettegen, ≤ 15 fps, rộng ≤ 960) trước khi lưu/sao chép. Sao chép = clipboard file (CF_HDROP) như cơ chế chia sẻ hiện có.

### 2.7 Camera PiP (đợt 4, delta của Claude)
- Công tắc Camera mặc định tắt; chọn thiết bị, 4 góc, cỡ Nhỏ/Vừa/Lớn (20/28/36% chiều rộng video, khung 4:3 giới hạn trong hình).
  Dùng chung với Cài đặt > Quay màn hình; nhớ bật/tắt, ID thiết bị, góc và cỡ qua lần mở app. Không có camera → công tắc tắt, bị vô hiệu kèm chú thích/làm mới.
- Worker kiểm tra lại `Recorder.GetSystemVideoCaptureDevices()` trước Start; ghép bằng `VideoCaptureOverlay.DeviceName`, `Size/Offset/AnchorPoint`.
  Thiết bị mất, dựng overlay lỗi hoặc lần khởi động có camera báo lỗi/quá 8 giây → bỏ camera, thử màn hình một lần, phát `Warning(CameraUnavailable)` màu vàng.
  Hủy từ người dùng không kích hoạt thử lại. Không preview UI, track camera riêng, hiệu ứng nền hoặc phụ đề.
- Giới hạn chấp nhận: không phát hiện camera mất hình giữa lúc quay; lỗi camera mà SRL không báo ra API managed cũng không có cảnh báo.
  Webcam/capture và vị trí PiP trên video thật cần Claude kiểm ngoài sandbox; test fake không thay nghiệm thu này.

## 3. Kiến trúc & quy ước
- Mã chụp/quay mới ở `src/Desktop/Services/Capture/` (lớp phủ, nhận diện cửa sổ, kính lúp, chú thích, ghép ảnh, xuất ảnh) và ViewModel ở
  `src/Desktop/ViewModels/Capture/`. OCR ở project mới `src/Infrastructure.Ocr` (TFM `net10.0-windows10.0.19041.0`, gói `Tesseract`);
  Desktop nâng TFM tương ứng để tham chiếu được.
- Logic thuần phải có test trong `tests/NeveMedia.Windows.Tests` (hoặc `tests/NeveMedia.Tests` nếu không phụ thuộc Windows): parse/format phím tắt,
  hình học vùng chọn (clamp, tay nắm, nhận diện cửa sổ theo z-order), ghép ảnh cuộn, ngăn xếp hoàn tác, chọn engine OCR.
- Giữ quy ước AGENTS.md: UI/ViewModel không gọi FFmpeg trực tiếp; AI không block recorder; chuỗi giao diện tiếng Việt.
