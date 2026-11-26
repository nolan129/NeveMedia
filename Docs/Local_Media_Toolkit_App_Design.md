# Local Media Toolkit — Thiết kế ứng dụng Windows và đặc tả bàn giao

**Phiên bản:** 1.1 (xem mục "Nhật ký thay đổi v1.1" ở cuối tài liệu)  
**Ngày rà soát:** 26/11/2026  
**Đối tượng thực hiện:** Coding agent hoặc đội phát triển bất kỳ  
**Trạng thái:** Đặc tả để triển khai; chưa phải phần mềm đã xây dựng hoặc kết quả benchmark  
**Tên sản phẩm:** **NeveMedia** (chốt; hiển thị trên UI là "Media Toolkit" theo mockup, namespace `NeveMedia`, thư mục dữ liệu `%LOCALAPPDATA%/NeveMedia/`). "Local Media Toolkit" trong tài liệu là tên cũ.  
**Phạm vi phân phối:** chỉ dùng cá nhân (chốt). Cho phép dùng NLLB (CC-BY-NC) và binary FFmpeg/mpv bản GPL; nếu sau này phát hành rộng phải xét lại mục 16.2.

> Tài liệu này tự chứa toàn bộ yêu cầu cần thiết. Không yêu cầu người triển khai đọc lại hội thoại. Những giá trị về thời gian lưu tạm, preset, ngân sách tài nguyên và ngưỡng kiểm thử là quyết định thiết kế ban đầu; các khả năng nền tảng có nguồn tham khảo ở cuối tài liệu.

## Mục lục

1. [Mục tiêu và nguyên tắc sản phẩm](#1-mục-tiêu-và-nguyên-tắc-sản-phẩm)
2. [Các quyết định sau khi rà soát](#2-các-quyết-định-sau-khi-rà-soát)
3. [Phạm vi tính năng và thứ tự triển khai](#3-phạm-vi-tính-năng-và-thứ-tự-triển-khai)
4. [Giao diện và luồng sử dụng](#4-giao-diện-và-luồng-sử-dụng)
5. [Hợp đồng chức năng sao chép và lưu video](#5-hợp-đồng-chức-năng-sao-chép-và-lưu-video)
6. [Vòng đời file tạm và tự giải phóng tài nguyên](#6-vòng-đời-file-tạm-và-tự-giải-phóng-tài-nguyên)
7. [Ghi màn hình và âm thanh](#7-ghi-màn-hình-và-âm-thanh)
8. [Mã hóa và nén theo dung lượng](#8-mã-hóa-và-nén-theo-dung-lượng)
9. [Trình phát video](#9-trình-phát-video)
10. [Phụ đề và dịch bằng AI local](#10-phụ-đề-và-dịch-bằng-ai-local)
11. [Kiến trúc và ranh giới module](#11-kiến-trúc-và-ranh-giới-module)
12. [Hợp đồng dữ liệu và IPC](#12-hợp-đồng-dữ-liệu-và-ipc)
13. [Lưu trữ và cấu hình](#13-lưu-trữ-và-cấu-hình)
14. [Hiệu năng và điều phối tài nguyên](#14-hiệu-năng-và-điều-phối-tài-nguyên)
15. [Xử lý lỗi và khôi phục](#15-xử-lý-lỗi-và-khôi-phục)
16. [Đóng gói, cập nhật và phụ thuộc](#16-đóng-gói-cập-nhật-và-phụ-thuộc)
17. [Kế hoạch triển khai](#17-kế-hoạch-triển-khai)
18. [Tiêu chí nghiệm thu](#18-tiêu-chí-nghiệm-thu)
19. [Chỉ dẫn bàn giao cho coding agent](#19-chỉ-dẫn-bàn-giao-cho-coding-agent)
20. [Nguồn kỹ thuật](#20-nguồn-kỹ-thuật)

## 1. Mục tiêu và nguyên tắc sản phẩm

### 1.1. Nhu cầu chính

Xây dựng một ứng dụng desktop Windows gọn, dễ dùng, kết hợp:

- Quay toàn màn hình, một cửa sổ hoặc vùng được chọn.
- Chọn độ phân giải, FPS, âm thanh và mức nén.
- Sau khi quay: xem nhanh, **sao chép video để dán/gửi**, hoặc **lưu file lâu dài vào máy**.
- Tự quản lý và dọn bản tạm, tránh tạo nhiều file người dùng phải tìm và xóa thủ công.
- Phát video có sẵn trên máy.
- Tạo, dịch và hiển thị phụ đề bằng model chạy local.
- Nén video về dung lượng mục tiêu và cắt đoạn ngắn để gửi.
- Hoạt động không cần extension trình duyệt, tài khoản cloud hoặc API trả phí cho các chức năng cốt lõi.

Ưu tiên sản phẩm theo thứ tự: **bản quay không mất dữ liệu → thao tác gửi thuận tiện → tài nguyên ổn định → file nhỏ ở chất lượng chấp nhận được → tính năng mở rộng**.

“Dung lượng thấp nhất” được hiểu là tối ưu trong giới hạn chất lượng người dùng chấp nhận; không có một bitrate thấp nhất phù hợp mọi nội dung.

### 1.2. Máy tham chiếu và môi trường

| Hạng mục | Định hướng |
| --- | --- |
| Máy tham chiếu | Intel Core i5-8600K, RAM 32 GB, NVIDIA RTX 2060 6 GB |
| Nền tảng chính | Windows 11 x64; nghiệm thu trên phiên bản Windows đang được hỗ trợ tại thời điểm phát hành |
| Tương thích bổ sung | Windows 10 x64 nếu runtime và edition thực tế đáp ứng; kiểm thử và công bố bảng hạn chế riêng |
| Ngôn ngữ giao diện | Tiếng Việt mặc định, chuẩn bị resource để thêm tiếng Anh |
| Giao diện | WPF, Light/Dark/System theme, ưu tiên control native |
| Internet | Chỉ cần khi tải model/runtime tùy chọn hoặc kiểm tra cập nhật |
| Quyền chạy | Tài khoản người dùng thường; không yêu cầu chạy Administrator cho tác vụ thông thường |

Không suy ra khả năng từ tên “Windows 10/11” hoặc tên GPU. Phải kiểm tra API, driver, encoder và thiết bị thực tế trước khi bật chức năng. Process audio loopback có yêu cầu build riêng, xem mục 7. [S06] [S07]

### 1.3. Định nghĩa “gọn nhẹ”

- Quay, Copy, lưu và phát video vẫn hoạt động khi chưa cài AI.
- Không nạp Python, model ASR hoặc model dịch khi app khởi động.
- Không giữ toàn bộ video hay các frame raw của cả phiên trong RAM.
- Không cài browser engine chỉ để dựng giao diện.
- Ghi mã hóa liên tục xuống vùng tạm; queue âm thanh/hình ảnh luôn có giới hạn.
- Đóng capture/encoder ngay khi hoàn tất; đóng decoder khi rời preview; giải phóng worker AI sau thời gian không dùng.
- Tách bộ cài nền, runtime AI và model để người dùng chỉ tải phần cần thiết.
- Giao diện chính chỉ trình bày thao tác phổ biến; tham số kỹ thuật nằm trong phần Nâng cao.

### 1.4. Ngoài phạm vi ban đầu

Không xây trình dựng phim nhiều layer, livestream server, cloud upload tự động, mạng xã hội, remote desktop, webcam compositing phức tạp hoặc tự động điều khiển ứng dụng chat. App chuẩn bị video để người dùng gửi; không tự gửi tin nhắn.

Việc tích hợp clipboard không yêu cầu quyền đọc tài khoản của ứng dụng nhận.

## 2. Các quyết định sau khi rà soát

| Chủ đề | Quyết định chốt |
| --- | --- |
| Copy video | Công bố một file MP4 tạm bằng Windows file clipboard; không mặc định đưa toàn bộ byte video vào RAM. |
| Lưu file | Tạo bản lâu dài ở vị trí người dùng chọn; bộ dọn cache không được xóa bản này. |
| Không phải lưu thủ công mỗi lần | Đạt được bằng cache do app quản lý, không phải bằng cam kết “không ghi gì xuống ổ đĩa”. |
| Tự xóa sau gửi | Dùng thời hạn lưu tạm minh bạch. Không suy đoán ứng dụng ngoài đã upload/gửi xong. |
| Codec mặc định gửi nhanh | MP4 + H.264, 8-bit 4:2:0 + AAC. H.265 là tùy chọn khi nơi nhận phù hợp. |
| AV1 trên máy tham chiếu | Không dùng cho ghi hình mặc định; RTX 2060 không có NVENC AV1. [S09] |
| Hoàn tất quay | Stop → đóng luồng ghi → hoàn thiện file → kiểm tra → mới cho Copy/Save. |
| File đã Copy | Bất biến. Nén, cắt hoặc gắn phụ đề tạo artifact mới, không ghi đè đường dẫn đang được chia sẻ. |
| AI | Module tùy chọn; không được làm recorder chờ model hoặc mất frame. |
| Whisper | Dùng để nhận diện tiếng gốc; dịch sang tiếng Việt bằng engine riêng. [S12] |
| NLLB | Adapter tùy chọn cho cấu hình cá nhân/nghiên cứu; không mặc định coi là model phù hợp phát hành thương mại. [S14] |
| Đồng bộ web | Audio hệ thống cho timeline phiên thu; không tự biết vị trí tua của video trên website. |
| Hiệu năng | Các ngưỡng trong tài liệu là mục tiêu nghiệm thu, không phải benchmark đã đo trên máy người dùng. |
| Quy mô giao diện | 6 mục điều hướng theo mockup: Trang chủ, Quay màn hình, Phát video, Phụ đề (AI), File gần đây, Cài đặt. Nén/Cắt/Chuyển đổi là màn "Chỉnh sửa & Xử lý video" mở từ Phát video hoặc panel kết quả. |
| Backend capture | PoC ScreenRecorderLib (worker .NET riêng) trước; chỉ viết media worker C++ nếu không đạt nghiệm thu M0. Ghi ADR. |
| AI runtime | M0 benchmark faster-whisper và whisper.cpp; chốt bằng ADR theo kích thước runtime, tốc độ, VRAM. |
| Model dịch | Vì dùng cá nhân: NLLB-200 600M được phép. Vẫn benchmark thêm M2M-100 và Qwen3-1.7B. |

H.264 được chọn làm mặc định vì mục tiêu chia sẻ thuận tiện. Điều này không bảo đảm mọi website nhận file bằng Ctrl+V; khả năng dán, giới hạn file và preview phải được nghiệm thu ở ứng dụng đích cụ thể.

## 3. Phạm vi tính năng và thứ tự triển khai

Các mốc M1–M4 là thứ tự phát triển, không phải loại bỏ các yêu cầu ở mốc sau. M1 là bản hữu dụng đầu tiên; M3 mới đáp ứng đầy đủ bộ chức năng tích hợp chính.

| ID | Nhóm | Chức năng | Mốc |
| --- | --- | --- | --- |
| REC-01 | Ghi hình | Chọn màn hình, cửa sổ, vùng chữ nhật | M1 |
| REC-02 | Ghi hình | Chọn độ phân giải, FPS, preset nén | M1 |
| REC-03 | Ghi hình | System audio, microphone, trộn hai nguồn, không âm thanh | M1 |
| REC-04 | Ghi hình | Pause/resume, stop, hủy, đếm ngược, con trỏ | M1 |
| REC-05 | Ghi hình | Chọn một trong nhiều màn hình; đúng DPI | M1 |
| REC-06 | Ghi hình | Phím tắt toàn cục, thanh điều khiển nhỏ | M1 |
| REC-07 | Ghi hình | Thu âm theo process/process tree nếu hỗ trợ | M2 |
| REC-08 | Ghi hình | Tự chia đoạn theo thời lượng hoặc gần ngưỡng dung lượng | M4 |
| REC-09 | Ghi hình | Hiệu ứng click chuột (vẽ vào frame), bật/tắt trên màn Quay | M2 |
| REC-10 | Ghi hình | Vẽ chú thích khi quay (nút ✏️ trên thanh điều khiển) | M4 |
| REC-11 | Ghi hình | Preset điền sẵn Độ phân giải/FPS/Chất lượng; sửa một ô thì thành "Tùy chỉnh"; hiển thị dung lượng ước tính/phút | M1 |
| SYS-05 | Hệ thống | Khởi động cùng Windows (mặc định Tắt) | M1 |
| SHR-01 | Chia sẻ | Preview sau quay, Copy video bằng file clipboard | M1 |
| SHR-02 | Chia sẻ | Save As, Copy và Save, auto-copy tùy chọn | M1 |
| SHR-03 | Chia sẻ | Kéo file từ preview sang ứng dụng nhận | M1 |
| SHR-04 | Chia sẻ | Lấy đường dẫn bản tạm cho hộp thoại đính kèm | M1 |
| SHR-05 | Chia sẻ | TTL, gia hạn, dọn cache, bảo vệ clipboard và bản lưu | M1 |
| PLY-01 | Phát video | Mở file, kéo thả, phát/dừng, tua, âm lượng, fullscreen | M1 |
| PLY-02 | Phát video | Tốc độ, chọn audio/subtitle track, nạp SRT/ASS/VTT | M2 |
| PLY-03 | Phát video | Tạo/dịch phụ đề khi xem; đọc trước audio file | M3 |
| PLY-04 | Tiện ích | Chụp frame, cắt đầu/cuối, xuất đoạn đang chọn | M2 |
| CMP-01 | Nén | Chọn preset hoặc dung lượng mục tiêu | M2 |
| CMP-02 | Nén | Ước tính dung lượng, xem kết quả, Copy/Save bản nén | M2 |
| CMP-03 | Nén | H.265 tùy chọn, chuyển đổi container/codec | M2 |
| AI-01 | Phụ đề | Live system/app/microphone subtitle và overlay | M3 |
| AI-02 | Phụ đề | Nhận diện + dịch sang tiếng Việt, tùy chọn ngôn ngữ | M3 |
| AI-03 | Phụ đề | Tạo phụ đề offline từ video không cần phát | M3 |
| AI-04 | Phụ đề | Ghi hình cùng transcript/phụ đề đồng bộ | M3 |
| AI-05 | Phụ đề | Xuất SRT/VTT/TXT, sửa câu và offset cơ bản | M3 |
| AI-06 | Phụ đề | Xuất video đã gắn chữ vào hình; soft subtitle track | M3 |
| AI-07 | Phụ đề | Nhiều model thay thế, glossary, dịch theo ngữ cảnh bằng LLM | M4 |
| LIB-01 | File gần đây | Phân biệt Bản tạm, Đã lưu, File đã mở | M1 |
| LIB-02 | File gần đây | Tìm kiếm/lọc cơ bản và trạng thái file thiếu | M2 |
| SYS-01 | Hệ thống | Lazy load, hủy job, logging, recovery | M1 trở đi |
| SYS-02 | Hệ thống | Quản lý tải/xóa model và kiểm tra dung lượng | M3 |
| SYS-03 | Hệ thống | Cập nhật app có kiểm tra phiên bản/chữ ký | M4 |
| SYS-04 | Hệ thống | Batch tạo phụ đề/nén với queue giới hạn | M4 |

Không thêm nhiều màn hình chỉ vì có nhiều module. Nén video có thể mở dưới dạng panel từ preview hoặc trình phát; quản lý model nằm trong Cài đặt và Phụ đề.

## 4. Giao diện và luồng sử dụng

### 4.1. Bố cục chính

| Khu vực | Nội dung hiển thị |
| --- | --- |
| Quay | Nguồn hình, nguồn âm, preset, nút Bắt đầu, file gần đây |
| Trang chủ | 3 thẻ lối tắt: Quay màn hình, Phát video, Phụ đề (AI); không ghi "real-time" |
| Phát | Vùng video, transport controls, audio/subtitle selector, Cắt/Nén/Phụ đề |
| Phụ đề | Nguồn nghe, ngôn ngữ, model đang dùng, bật overlay, mở file để tạo phụ đề |
| File gần đây | Bản tạm/Đã lưu/File đã mở; dung lượng, thời hạn, hành động theo trạng thái |
| Cài đặt | Theme, hotkey, cache, thư mục lưu, model, thiết bị, cập nhật |

Không để thông tin như codec API, CUDA context hay IPC vào thao tác quay cơ bản. Chỉ báo “Tăng tốc phần cứng” và lý do khi không sử dụng được.

### 4.2. Luồng quay nhanh để gửi

1. Người dùng chọn Màn hình/Cửa sổ/Vùng; app nhớ cấu hình hợp lệ gần nhất.
2. Chọn preset **Gửi nhanh** và nguồn âm.
3. Bấm Bắt đầu hoặc hotkey; đếm ngược theo cài đặt.
4. Trong lúc quay, hiển thị thời lượng, trạng thái âm thanh, Pause và Stop.
5. Stop chuyển sang “Đang hoàn tất video”; không khóa toàn bộ UI.
6. Sau khi file đã hợp lệ, mở panel kết quả.
7. **Sao chép để gửi** là hành động chính; **Lưu vào máy…** là hành động phụ.
8. Người dùng chuyển sang ứng dụng nhận và dán, kéo thả hoặc đính kèm file.
9. App tự giải phóng tài nguyên xử lý; bản tạm được giữ và dọn theo chính sách.

### 4.3. Panel kết quả

Bắt buộc có:

- Preview phát/tạm dừng, thanh tua, thumbnail.
- Thời lượng, độ phân giải, dung lượng thực tế.
- **Sao chép để gửi**.
- **Lưu vào máy…**.
- **Nén thêm** và **Cắt đoạn** khi module tương ứng đã hoàn tất.
- **Kéo để gửi** với vùng drag rõ ràng.
- Menu: Sao chép đường dẫn bản tạm, Mở vị trí bản tạm, Giữ thêm, Xóa bản tạm.
- Thông tin tự dọn bằng ngôn ngữ dễ hiểu, ví dụ: “Bản tạm được giữ đến 14:30 ngày 27/11. Lưu vào máy nếu muốn giữ lâu dài.”

Không ghi “Đã gửi” khi mới Copy. Sau Copy thành công dùng: **“Đã sao chép video. Dán vào nơi hỗ trợ nhận file.”**

Khi Copy lỗi, giữ nguyên video và cho thử lại. Khi app nhận không hỗ trợ dán, hướng dẫn ngay trong menu trợ giúp: dùng kéo thả hoặc nút Đính kèm rồi chọn bản tạm.

### 4.4. Hành vi sau quay có thể cấu hình

| Giá trị | Hành vi |
| --- | --- |
| `ShowResult` | Mặc định: mở panel kết quả, người dùng chọn Copy hoặc Save |
| `AutoCopy` | Hoàn tất xong tự Copy video; toast kết quả, không mở Save dialog |
| `AutoSave` | Lưu vào thư mục đã chọn; phải cấu hình thư mục trước khi bật |
| `AutoCopyAndSave` | Lưu thành công rồi sao chép file đã lưu bằng file clipboard (`CF_HDROP`), không dán đường dẫn dạng text; nếu Save lỗi, không báo hoàn thành giả |

Nếu auto-copy cần chuyển đổi/nén thêm, phải hiện tiến trình và chỉ Copy khi output thật sự sẵn sàng. Không tự thay nội dung clipboard khi người dùng chưa bật chế độ này.

### 4.5. Hotkey và tray

Đề xuất mặc định, cho phép đổi khi bị xung đột:

| Hotkey | Hành động |
| --- | --- |
| Ctrl + Alt + R | Bắt đầu/dừng quay |
| Ctrl + Alt + P | Pause/resume khi đang quay |
| Ctrl + Alt + S | Bật/tắt overlay phụ đề |
| Esc | Hủy chọn vùng hoặc hủy đếm ngược; không tự xóa bản quay đang có |

Đóng cửa sổ khi còn tác vụ có thể thu nhỏ xuống tray, có chỉ báo rõ. Lệnh **Thoát hoàn toàn** phải khác với đóng cửa sổ. Không để AI tiếp tục chạy chỉ vì app còn ở tray.

## 5. Hợp đồng chức năng sao chép và lưu video

### 5.1. Clipboard chứa gì?

MVP sử dụng Windows file clipboard:

- Một MP4 đã hoàn tất, có đường dẫn tuyệt đối.
- Format `CF_HDROP`/`DataFormats.FileDrop`.
- Preferred drop effect là Copy.
- Một marker riêng xác định packet do app công bố.
- Các format hạn chế Windows clipboard history/cloud cho bản tạm.

Microsoft mô tả `CF_HDROP` là danh sách vị trí của các file hiện hữu. Thiết kế này giữ video trên đĩa tạm; clipboard không phải kho chứa byte của cả video. [S01]

Không kèm đường dẫn như plain text trong cùng lệnh Copy video mặc định. **Sao chép đường dẫn** là thao tác riêng để tránh ứng dụng đích chọn dán text thay vì file.

### 5.2. Quy trình Copy

1. Xin operation lease cho artifact.
2. Kiểm tra `Ready`, file còn tồn tại, không `.partial`, metadata khớp.
3. Nếu người dùng chọn bản có phụ đề gắn vào hình, chờ artifact đó hoàn tất.
4. Tạo packet ID mới; ghi trạng thái `Publishing` bền vững trước khi công bố clipboard.
5. Tạo data object với một file MP4 và marker.
6. Công bố trên STA thread. Với WPF có thể dùng `Clipboard.SetDataObject(dataObject, copy: true)` hoặc Win32/OLE tương đương đã kiểm thử.
7. Sau thành công, ghi `Published` và gia hạn thời gian giữ.
8. Hiển thị thành công; nếu clipboard bị app khác thay ngay sau đó, thông báo trạng thái hiện tại khi cần, không cố giành lại clipboard.
9. Kết thúc operation lease.

Tham số `copy: true` giữ dữ liệu clipboard sau khi app thoát; nó không giữ file được đường dẫn tham chiếu nếu file đó bị xóa. [S02] [S03]

Retry clipboard bận: tối đa 5 lần trong khoảng 1,5 giây với backoff/jitter; không sleep trên UI thread. Sau đó báo có thể thử lại, không xóa output.

Nếu app crash giữa công bố clipboard và ghi nhận thành công, recovery phải đối chiếu packet đang công bố. Một trạng thái chưa chắc chắn phải bảo toàn file, không được coi là chưa Copy để xóa sớm.

### 5.3. Không có tín hiệu gửi xong phổ quát

Không dùng các sự kiện sau làm bằng chứng cho phép xóa sớm:

- Nhấn Ctrl+V.
- Chuyển focus sang ứng dụng khác.
- Clipboard thay đổi.
- App nhận đã mở file một lần.
- Drop operation trả về Copy.
- Nhận callback Shell mà không có hợp đồng xác nhận cụ thể với app đích.

Các format Shell như `CFSTR_PASTESUCCEEDED` và giao thức data object cần sự hợp tác của bên nhận. Chúng không xác nhận upload hoặc gửi tin nhắn hoàn tất trên mọi dịch vụ. Đây là giới hạn được rút ra từ phạm vi của API. [S04]

MVP dùng TTL có hiển thị rõ. Nút **“Đã gửi — xóa bản tạm”** chỉ là lối tắt người dùng chủ động chọn, không phải bước bắt buộc của mọi lần gửi.

### 5.4. Tương thích nơi nhận

| Nơi nhận | Cam kết thiết kế |
| --- | --- |
| File Explorer | Dán tạo bản sao MP4; đây là smoke test bắt buộc |
| Ứng dụng chat desktop | Kiểm thử từng app/phiên bản; có thể nhận thành video hoặc file đính kèm |
| Website trong Edge/Chrome | Phụ thuộc website có xử lý paste file và định dạng video |
| Nơi không hỗ trợ Ctrl+V file | Dùng kéo thả hoặc chọn file bằng đường dẫn bản tạm |
| Clipboard history/manager | Không coi là phương án giữ video lâu dài |
| Máy khác qua clipboard sync/remote | Ngoài bảo đảm MVP; local path không tự trở thành file có trên máy khác |

Không tự động truy cập tài khoản chat để kiểm thử gửi. Người dùng thực hiện thao tác gửi trong app đích.

### 5.5. Save As và Copy + Save

Save As phải:

- Dùng file dialog native; gợi ý tên dựa trên thời gian local và tên nguồn đã làm sạch.
- Cho chọn MP4 mặc định hoặc MKV nếu cấu hình xuất cho phép.
- Copy/remux vào file `.partial` ở thư mục đích.
- Flush, đóng, kiểm tra output rồi đổi tên hoàn tất.
- Chỉ báo “Đã lưu” sau khi file đích thật sự hợp lệ.
- Không move/xóa cache nguồn đang được clipboard tham chiếu.
- Không tự ghi đè file có sẵn nếu người dùng chưa đồng ý.
- Từ chối đích nằm trong managed cache root, trùng source hoặc trùng artifact đang chia sẻ; bản lưu lâu dài phải nằm ngoài vùng tự dọn.
- Hủy Save dialog hoặc lỗi hết dung lượng không làm mất bản tạm.

Bản đã Save có ownership `UserSaved`, không thuộc chính sách tự dọn. Khi chọn **Copy + Save**, mặc định sao chép file đã lưu bằng file clipboard sau khi Save thành công; bản đó tồn tại cho tới khi người dùng tự xóa. Lệnh này không phải sao chép đường dẫn dạng text.

### 5.6. Phụ đề khi gửi

| Cách xuất | Hành vi khi Copy một MP4 |
| --- | --- |
| Video không phụ đề | Copy chính file video |
| Video + SRT/VTT riêng | Copy MP4 không tự mang file phụ đề đi kèm |
| Soft subtitle track | Bật/tắt được trên player hỗ trợ; app chat có thể không hiển thị |
| Chữ gắn vào hình | Copy bản MP4 đã render phụ đề; cần encode lại |

Nút **“Sao chép video có phụ đề”** phải tạo bản dẫn xuất có chữ gắn vào hình nếu người dùng muốn phụ đề luôn nhìn thấy trong video được gửi. Không mặc định đính thêm nhiều file vì một số nơi nhận xử lý khác nhau.

### 5.7. Clipboard history và virtual files

Đối với bản tạm, dùng các registered format của Windows để loại packet khỏi history/cloud, ví dụ `ExcludeClipboardContentFromMonitorProcessing`, hoặc đặt `CanIncludeInClipboardHistory` và `CanUploadToCloudClipboard` bằng DWORD 0. Không hứa kiểm soát được mọi clipboard manager bên thứ ba. [S05]

`CFSTR_FILEDESCRIPTOR` + `CFSTR_FILECONTENTS`/`IStream` chỉ là hướng thử nghiệm M4. Virtual file không mặc nhiên tương thích mọi app và vẫn cần nơi giữ dữ liệu. Không dùng hướng này làm điều kiện cho MVP.

## 6. Vòng đời file tạm và tự giải phóng tài nguyên

### 6.1. Phân biệt ba loại tài nguyên

| Loại | Ví dụ | Cách quản lý |
| --- | --- | --- |
| RAM/VRAM | Queue frame, texture, encoder, decoder, model | Giới hạn queue, Dispose/close, ngừng worker không dùng |
| Dữ liệu tạm trên ổ đĩa | Bản quay, output nén, thumbnail, transcript tạm | Manifest, ownership, retention, quota, cleanup |
| Nội dung clipboard | Packet file-drop và marker | Chỉ thay/xóa packet đúng do app quản lý |

Xóa clipboard không tự xóa file; xóa file cũng không bảo đảm đường dẫn đã biến mất khỏi clipboard.

### 6.2. Mặc định retention

| Tình huống | Chính sách |
| --- | --- |
| Bản quay hoàn tất chưa lưu | Giữ 24 giờ kể từ Ready |
| Copy/kéo file để gửi thành công | Giữ ít nhất 24 giờ từ lần công bố/bắt đầu chia sẻ gần nhất |
| Clipboard bị thay | Không rút ngắn thời hạn đã thông báo |
| Chọn đường dẫn để đính kèm | Gia hạn cùng thời hạn 24 giờ |
| Gia hạn thủ công | Thêm 24 giờ hoặc 7 ngày; hiển thị thời hạn mới |
| Muốn giữ vô thời hạn | Dùng Lưu vào máy; MVP không có pin vô thời hạn trong cache |
| Preview/export/AI đang đọc | Có operation lease; không xóa khi lease còn sống |
| App chạy hoặc ở tray | Cleanup định kỳ 5 phút và khi bắt đầu job mới |
| App đã thoát hoàn toàn | Không dọn đúng giờ được; kiểm tra lại ở lần chạy tiếp theo |
| Sleep | Dọn sau khi resume; không giả báo đã dọn trong lúc máy ngủ |
| File import/đã lưu | Không tự xóa |
| File hết hạn nhưng bị khóa | Chuyển DeletePending, retry; không force-delete |
| File recovery chưa rõ trạng thái | Giữ để khôi phục tối đa 7 ngày; thông báo trong File gần đây |

TTL là khoảng thời gian lưu tạm, không phải tín hiệu đã gửi. Sau hạn, một ứng dụng ngoài cố đọc lại đường dẫn cũ có thể thất bại. UI phải cho lưu/gia hạn trước hạn.

Thời hạn là mốc sớm nhất đủ điều kiện dọn, không bảo đảm xóa đúng giờ. Lease, file lock hoặc clipboard của bên khác còn tham chiếu có thể làm việc dọn muộn hơn; UI phải hiển thị lý do trì hoãn. Packet còn thuộc app có thể được thu hồi sau hạn, không mặc định bảo vệ vô thời hạn.

Thay đổi cài đặt retention áp dụng cho file mới; không tự rút ngắn các thời hạn đã cấp. Lệnh **Dọn ngay** phải cho biết bản tạm nào sẽ mất và yêu cầu người dùng chọn nếu còn trong thời hạn.

### 6.3. Quota

Giá trị bắt đầu:

- Cache video và artifact tạm: 2 GiB, có thể đổi.
- Dự trữ ổ đĩa: tối thiểu 1 GiB, cộng kiểm tra không gian phục vụ finalize/export.
- Model và runtime có ngân sách riêng, không tính vào quota video.
- Cảnh báo khi tổng dữ liệu tạm cộng reservation vượt 80% quota.

Phải dự trù file nguồn + output remux/nén đồng thời. Không lấy toàn bộ phần còn trống để ghi rồi thiếu chỗ hoàn tất.

Khi không đủ:

1. Dọn file đã hết hạn và không có lease.
2. Ước tính lại chỗ cần cho job.
3. Nếu vẫn thiếu, không nhận job mới; cho chọn tăng quota, lưu/dọn clip cũ hoặc đổi ổ cache.
4. Khi đang quay sắp chạm ngưỡng an toàn, dừng và hoàn tất phần đã quay trước khi hết đĩa.
5. Không xóa sớm file đã được hứa giữ chỉ để đạt quota.

Quay không giới hạn thời lượng vẫn bị giới hạn bởi dung lượng an toàn. UI phải thể hiện điều này.

### 6.4. Mô hình trạng thái

Tách trạng thái bản quay, artifact và clipboard; không gộp thành một enum lớn.

| Đối tượng | Trạng thái |
| --- | --- |
| RecordingSession | Idle, Preparing, Recording, Paused, Stopping, Finalizing, Completed, Cancelled, Failed |
| Artifact | Writing, Finalizing, Ready, Recoverable, Expiring, DeletePending, Deleted, Missing |
| ClipboardPacket | Publishing, Published, Superseded, Revoked, Failed |
| Job | Queued, Running, Cancelling, Succeeded, Cancelled, Failed |
| AI worker | Stopped, Starting, LoadingModels, Ready, Busy, Unloading, Failed |

`Ready` là điều kiện duy nhất để Copy/Save/phát artifact hoàn chỉnh. Một file recovery chưa kiểm tra không được hiển thị như video sẵn sàng.

```mermaid
flowchart TD
    A["Đang quay"] --> B["Hoàn tất và kiểm tra"]
    B --> C["Bản tạm sẵn sàng"]
    B --> R["Cần khôi phục"]
    C --> D["Copy hoặc kéo để gửi"]
    C --> E["Lưu file lâu dài"]
    D --> F["Giữ tới thời hạn"]
    C --> F
    E --> G["Bản lưu của người dùng"]
    F --> H{"Còn tác vụ sử dụng?"}
    H -->|Có| F
    H -->|Không| I["Thu hồi clipboard của app nếu cần"]
    I --> J["Dọn bản tạm"]
```

Lưu lâu dài tạo một artifact riêng; bản tạm nguồn vẫn tuân thủ retention nếu clipboard cũ còn tham chiếu.

### 6.5. Operation lease

Mỗi thao tác đọc/ghi artifact phải giữ lease theo `artifactId + revision`:

- Capture/finalize.
- Playback/preview.
- Save/export/remux/transcode.
- AI xử lý file.
- Drag đang thực hiện.
- Công bố clipboard.

Lease tác vụ khác với hạn giữ clipboard. Clipboard retention có thời hạn hữu hạn; không giữ clip vô thời hạn chỉ vì clipboard chưa đổi.

Lease có owner process ID, process start identity và job ID. Khi recovery, chỉ gỡ lease thuộc tiến trình đã chết; không dựa riêng vào PID vì PID có thể được tái sử dụng.

### 6.6. Thuật toán cleanup bắt buộc

```text
Với mỗi artifact tạm thuộc quyền quản lý của app:
  Khóa record artifact trong coordinator.
  Nếu chưa hết hạn hoặc còn lease hoạt động: bỏ qua.
  Chuyển sang Expiring, ngăn nhận Copy/Save mới trong thời gian quyết định.
  Xác minh đường dẫn nằm trong cache root và không thoát qua reparse point.
  Nếu clipboard không đọc được do bận: hoãn artifact, retry sau.
  Nếu clipboard còn tham chiếu artifact:
    Nếu đúng packet marker và đúng danh sách file của app:
      Trong cùng một lần OpenClipboard, kiểm tra lại rồi thu hồi packet.
    Nếu là packet khác/mixed list không thuộc app:
      Hoãn xóa; không xóa hoặc sửa clipboard của bên khác.
  Kết thúc truy cập clipboard.
  Xóa những file tạm thuộc artifact đã được cho phép.
  Nếu bị sharing violation: DeletePending và retry.
  Nếu file đã thực sự không còn: Deleted, dọn metadata/phụ thuộc.
```

Yêu cầu bổ sung:

- Không “kiểm tra clipboard” rồi gọi Clear trong một thao tác không khóa tách rời; có race với việc người dùng Copy nội dung khác.
- Không deserialize object clipboard không tin cậy; chỉ đọc format/file list/marker có kích thước giới hạn.
- Lắng nghe `WM_CLIPBOARDUPDATE` để cập nhật trạng thái, không dùng nó làm sự kiện đã dán. [S17]
- Không dò/đóng handle của ứng dụng khác để ép xóa.
- Không xóa file ngoài manifest chỉ vì đuôi giống video.
- File không có manifest trong thư mục phiên app phải được đánh dấu orphan để kiểm tra, không quét xóa rộng ổ đĩa.
- Các thao tác Copy và cleanup phải được điều phối để không công bố một đường dẫn đang bị xóa.
- Nếu hoãn trước khi bắt đầu xóa, trả `Expiring` về `Ready` kèm `cleanupDeferredReason`; không để Copy/Save bị khóa vĩnh viễn. Gia hạn được hủy expiry dưới cùng coordinator lock khi deletion chưa bắt đầu.
- Sau khi đã bắt đầu xóa, `DeletePending` tiếp tục retry; không tự phục hồi thành `Ready` trừ khi xác minh toàn bộ artifact còn nguyên và giao dịch xóa đã được hủy an toàn.
- Lệnh xóa thủ công chỉ bỏ qua TTL theo lựa chọn của người dùng; vẫn tuân thủ ownership, operation lease, khóa trạng thái và quy tắc không sửa clipboard của bên khác.
- Việc xóa không bị khóa không chứng minh bên nhận đã đọc/upload xong; TTL vẫn là quy tắc sản phẩm.
- Xóa thông thường không phải secure erase trên SSD; không đưa cam kết xóa vật lý.

### 6.7. Khi thoát hoặc crash

Đóng cửa sổ và còn ở tray: dừng preview không cần thiết, đóng worker AI khi hết idle timeout, tiếp tục cleanup nhẹ.

Thoát hoàn toàn:

- Nếu đang ghi, hỏi Dừng và hoàn tất hoặc Tiếp tục chạy; không kill encoder ngay.
- Nếu không có job, không bắt người dùng chọn lưu mỗi lần chỉ vì còn bản tạm.
- Dữ liệu clipboard đã công bố bền vững và file còn TTL được giữ nguyên.
- Lưu manifest trước khi thoát; không xóa cả thư mục temp.
- Cleanup thực hiện ở lần mở tiếp theo.

Crash/reboot: rà phiên chưa hoàn tất, thử phục hồi fragment đã ghi, hiển thị clip phục hồi trước khi cho Copy. Không hứa giữ được frame cuối chưa flush.

### 6.8. Giải phóng RAM/VRAM

- Sau Stop: đóng nguồn hình/âm và encoder khi finalize không còn dùng.
- Preview chỉ giữ decoder trong thời gian mở.
- Copy chỉ giữ đường dẫn/metadata; không đọc video vào `byte[]`.
- Buffer âm thanh AI dùng ring buffer có giới hạn.
- Tắt AI: ngừng đăng ký audio, hủy job, unload; sau 60 giây không còn job thì đóng worker.
- `GC.Collect()` không phải giải pháp quản lý tài nguyên native. Cần Dispose/close rõ ràng và kiểm tra worker thật sự đã dừng.


## 7. Ghi màn hình và âm thanh

### 7.1. Nguồn hình

| Chế độ | Yêu cầu |
| --- | --- |
| Màn hình | Chọn một monitor; hiển thị tên, kích thước và preview nhỏ |
| Cửa sổ | Chọn cửa sổ cụ thể; không tự chuyển sang cả desktop khi cửa sổ mất |
| Vùng | Kéo chọn vùng chữ nhật trên một monitor; có kích thước pixel và tay nắm chỉnh |
| Nhiều monitor | MVP chọn một monitor; ghép nhiều monitor thành một khung là M4 |
| Con trỏ | Bật/tắt; không tự ghi các hiệu ứng click chưa được hỗ trợ |
| Đếm ngược | 0/3/5 giây |

Windows Graphics Capture là backend chính; DXGI Desktop Duplication là adapter dự phòng cho những tình huống đã kiểm thử. WGC có API lấy frame từ màn hình/cửa sổ, nhưng vẫn cần code nối frame với encoder. [S06]

Không dùng vòng lặp screenshot/bitmap trên UI thread làm pipeline ghi hình chính. Không coi FFmpeg CLI là có sẵn input WGC nếu bản build thực tế chưa cung cấp.

### 7.2. Quy tắc kích thước

- Preset là khung giới hạn, ví dụ 1280 × 720; giữ nguyên tỷ lệ nguồn.
- Mặc định không upscale nguồn nhỏ.
- Không kéo giãn hình để lấp đầy 16:9.
- Làm tròn kích thước về giá trị hợp lệ cho pixel format/encoder; với 4:2:0 thường cần số chẵn.
- Vùng dọc hoặc vuông vẫn giữ đúng tỷ lệ, không mặc định crop mất nội dung.
- Cấu hình nâng cao: Original, 480p, 720p, 1080p, 1440p, 2160p, custom hợp lệ.
- Output giữ kích thước cố định trong một clip. Nếu cửa sổ nguồn đổi kích thước, fit vào output hiện tại; tạo lại capture surface khi cần.
- M1 không cho vùng ghi đi xuyên hai monitor khác DPI; giao diện giới hạn rõ.

Tọa độ chọn vùng phải chuyển đúng giữa WPF device-independent units, pixel vật lý và tọa độ màn hình có thể âm.

### 7.3. Nguồn âm thanh

| Chế độ | Hành vi |
| --- | --- |
| Tắt âm thanh | Không tạo audio track |
| Hệ thống | WASAPI loopback của output device được chọn |
| Microphone | Capture input device được chọn |
| Hệ thống + microphone | Hai nguồn được căn clock, trộn và giới hạn peak |
| Ứng dụng | Process loopback theo process tree, chỉ khi khả năng nền tảng đạt |
| Ứng dụng + microphone | Tương tự nhưng loopback giới hạn theo ứng dụng |

System loopback và process loopback không tương đương. Tài liệu Microsoft đặt yêu cầu process loopback ở build 20348 trở lên. Windows 10 phổ thông không được mặc định coi là hỗ trợ chỉ vì có WASAPI. [S07]

Các quy tắc bắt buộc:

- Không âm thầm đổi từ thu một ứng dụng sang toàn hệ thống khi lỗi.
- Process tree của Edge có thể bao gồm nhiều tab; không quảng bá “chọn riêng một tab” bằng process loopback.
- Có meter cho từng nguồn, mute và gain cơ bản.
- Nếu chọn cả loa và mic, có thể thu tiếng loa lọt vào mic; MVP khuyến nghị tai nghe, không hứa tự có echo cancellation.
- Mic monitoring tắt mặc định để tránh feedback.
- Phát hiện thiết bị bị tháo/đổi; báo trạng thái, không tự thu nhầm thiết bị riêng tư.
- Mặc định AAC 48 kHz; mono cho preset lời nói khi phù hợp, stereo cho nội dung cần stereo.
- Tín hiệu chuyển cho AI được resample riêng thành mono 16 kHz; không ép audio video thành 16 kHz.

### 7.4. Clock và pause/resume

Dùng monotonic clock làm nền cho capture. Không dùng DateTime của hệ thống để tính độ dài video.

Mỗi sample/frame có PTS. Với phiên ghi có pause:

```text
recording_time = monotonic_capture_time - session_start - total_paused_duration
```

Đây là mô tả quy tắc; triển khai phải xử lý mẫu giao cắt điểm pause và audio resampling cụ thể.

- Khi Pause, loại khoảng dừng khỏi video, audio và subtitle timeline.
- Không để frame đầu sau resume giữ khoảng nhảy lớn do thời gian pause.
- Giữ mapping các span capture-time → recording-time để remap cue AI trả chậm.
- QPC/monotonic session clock luôn là trục thời gian, kể cả khi không có audio. Audio clock dùng để căn sample và đo drift; video có thể bỏ/lặp frame theo chính sách CFR khi cần.
- Theo dõi độ lệch clock giữa mic và loopback; điều chỉnh resample từ từ.
- Dừng nguồn âm không đồng nghĩa rút ngắn timeline; nếu thiết bị lỗi giữa phiên, phải có trạng thái/gap rõ ràng.
- Ngày giờ tên file dùng thời gian local; thời gian media dùng PTS.
- Nếu nguồn âm mất nhưng video vẫn ghi, chèn silence đúng khoảng bị mất khi giữ audio track và báo lỗi; không để thời gian video phụ thuộc audio callback còn chạy hay không.
- Pause tạo ranh giới segment/discontinuity cho nhánh AI của recorder. Nhánh này chỉ nhận audio thực sự được ghi; cue giao cắt ranh giới phải split/clip theo span hợp lệ, không ghép lời nói xảy ra lúc Pause vào bản quay.

### 7.5. Pipeline recording

1. Probe nguồn hình, âm thanh, encoder và nơi ghi.
2. Đặt reservation dung lượng.
3. Mở session folder và manifest.
4. Capture WGC/D3D11 → crop/scale/color conversion → bounded video queue → encoder.
5. WASAPI → căn timestamp/resample/mix → bounded audio queue → audio encoder.
6. Mux thành file fragmented MP4 tạm, có fragment/keyframe định kỳ.
7. Stop ngừng nguồn mới, drain queue có giới hạn, flush encoder và muxer.
8. Remux sang MP4 thông thường có faststart nếu codec phù hợp.
9. Probe stream/duration/kích thước và decode kiểm tra các vùng đầu/cuối.
10. Atomic publish artifact `Ready`; mở panel kết quả.

Không cần encode lại ở bước remux khi video/audio đã đúng codec đích. Fragmented MP4 tăng khả năng đọc phần đã hoàn tất khi tiến trình bị ngắt; không bảo đảm cứu được fragment chưa ghi xong. [S08]

File output chưa xong mang đuôi `.partial`; job phải chỉ rõ container cho muxer, không trông chờ suy ra container từ đuôi này.

### 7.6. Giới hạn capture phải hiện rõ

- Nội dung được hệ điều hành/ứng dụng bảo vệ có thể không thu được.
- Cửa sổ thu nhỏ, màn hình bị rút, driver reset, sleep/lock có thể làm nguồn ngừng cập nhật.
- Không hứa overlay luôn nổi trên exclusive fullscreen hoặc secure desktop.
- Mặc định cố loại thanh recorder và overlay khỏi bản quay bằng API trên cửa sổ của app; phải kiểm tra kết quả và có fallback ẩn/di chuyển control.
- `WDA_EXCLUDEFROMCAPTURE` chỉ áp dụng đúng điều kiện nền tảng và cửa sổ thuộc app; không coi là biện pháp bảo mật tổng quát. [S16]
- Nếu không loại được overlay, thông báo hoặc yêu cầu di chuyển nó ra ngoài vùng quay trước khi bật chế độ lưu phụ đề riêng.

## 8. Mã hóa và nén theo dung lượng

### 8.1. Profile đầu ra

| Profile | Container/video/audio | Mục đích |
| --- | --- | --- |
| Dễ gửi | MP4 / H.264 8-bit 4:2:0 / AAC | Mặc định Copy và Save |
| Nén tiết kiệm | MP4 / H.265 8-bit 4:2:0 / AAC | Khi biết nơi nhận phát được |
| Lưu với subtitle track | MKV hoặc MP4 theo loại subtitle hỗ trợ | Giữ phụ đề bật/tắt |
| AV1 | Chỉ trong tiện ích nén nâng cao nếu runtime có encoder phù hợp | Không nằm trong baseline máy tham chiếu |

RTX 2060 có NVENC H.264/HEVC nhưng không NVENC AV1. App vẫn phải probe encoder thực tế vì driver hoặc bản build có thể khác. [S09]

Thứ tự lựa chọn encoder khi bắt đầu job: NVENC trên máy tham chiếu → encoder phần cứng phù hợp khác nếu có → CPU profile được đóng gói. Không đổi codec/encoder giữa một stream đang chạy mà không tạo ranh giới file hợp lệ.

### 8.2. Preset ban đầu

Các bitrate dưới đây là điểm khởi đầu để thử chất lượng, không là bảo đảm mọi loại nội dung đọc được rõ.

| Preset | Khung tối đa | FPS | Video mục tiêu | Audio | MB/phút ước tính |
| --- | --- | ---: | ---: | ---: | ---: |
| Rất nhỏ | 854 × 480 | 15 | 500 kbps | 64 kbps | 4,23 |
| Gửi nhanh — mặc định | 1280 × 720 | 30 | 1.000 kbps | 64 kbps | 7,98 |
| Rõ chữ | 1920 × 1080 | 15 | 1.600 kbps | 64 kbps | 12,48 |
| Chuyển động | 1920 × 1080 | 30 | 3.000 kbps | 96 kbps | 23,22 |

Ước tính dùng MB thập phân và bitrate trung bình danh nghĩa, chưa cộng overhead. VBR thực tế có thể khác. Các lựa chọn 24/60 FPS nằm trong Nâng cao, chỉ bật sau khi kiểm tra encoder.

Đối với ghi thao tác có chữ nhỏ, ưu tiên crop đúng vùng và giữ độ phân giải chữ trước khi giảm bitrate mạnh. 15 FPS phù hợp màn hình ít chuyển động hơn là game hoặc video hành động.

### 8.3. Nguyên tắc rate control

- Chế độ ghi nhanh dùng VBR có giới hạn/bộ đệm phù hợp; UI hiển thị dung lượng ước tính.
- Chế độ chất lượng dùng quality target của encoder; dung lượng không cố định.
- Chế độ dung lượng mục tiêu là bước nén sau khi biết duration thật.
- Không dùng cùng một trị số CRF/CQ cho mọi encoder rồi gọi là cùng chất lượng.
- Không coi “H.265” là tự giảm kích thước ở cùng bitrate: bitrate và thời lượng quyết định lượng dữ liệu; codec tác động chất lượng ở mức đó.
- GOP ban đầu khoảng 2 giây, thử nghiệm với pause/recovery/seek.
- SDR 8-bit là baseline. Nguồn HDR cần tone mapping được kiểm thử hoặc thông báo chưa hỗ trợ đúng màu; không xuất hình bạc màu rồi báo thành công.

### 8.4. Công cụ ước tính dung lượng

```text
estimated_MB = (video_kbps + audio_kbps) * duration_seconds / 8000
```

Hiển thị “ước tính” trước khi quay; sau quay hiển thị byte thực tế. Không gắn giới hạn một ứng dụng chat cụ thể vào preset nếu chưa xác minh.

Người dùng được nhập giới hạn tùy ý, ví dụ 10 MB, 20 MB, 25 MB hoặc 50 MB. Các giá trị này là lựa chọn sản phẩm, không phải khẳng định giới hạn của dịch vụ nào.

### 8.5. Nén về dung lượng mục tiêu

Input: artifact/file, khoảng thời gian được chọn, target bytes, codec profile, mức ưu tiên chất lượng.

```text
effective_target_bytes = floor(target_bytes * 0.97)
video_bps = floor(effective_target_bytes * 8 / duration_seconds) - audio_bps
```

Hệ số 0,97 là dự phòng thiết kế ban đầu cho overhead và sai số. Dùng số nguyên byte trong core, không dùng chuỗi “20 MB” làm tham số xử lý.

Ví dụ 20 MB cho 5 phút, audio 64 kbps: ngân sách video khởi đầu khoảng 453 kbps sau dự phòng. Đây là phép tính dung lượng, không bảo đảm 720p/1080p sẽ đủ rõ ở bitrate đó.

Quy trình:

1. Probe duration, tracks, rotation, kích thước và input còn tồn tại.
2. Nếu output đã đáp ứng định dạng và giới hạn, cho dùng ngay; không nén lại vô ích.
3. Tính bitrate, kiểm tra mức sàn chất lượng theo preset.
4. Đề xuất giảm FPS/độ phân giải hoặc cắt ngắn nếu ngân sách quá thấp.
5. Encode vào artifact mới; tác vụ nền có priority thấp hơn recording.
6. Kiểm tra dung lượng byte thật, tính hợp lệ và phát được.
7. Nếu vượt target, điều chỉnh bitrate và thử lại tối đa 2 lần.
8. Chỉ ghi “Đạt dung lượng” khi `actualBytes <= targetBytes`.
9. Nếu không đạt trong số lần cho phép, giữ bản nguồn và đưa lựa chọn cụ thể; không lặp vô hạn.

NVENC multipass không được gọi nhầm là hai lượt encode toàn bộ file giống phương pháp two-pass của encoder phần mềm. Chọn cách nén phù hợp sau benchmark.

Nút Hủy chỉ bỏ output chưa hoàn tất và giải phóng job; không xóa input hoặc thay clipboard cũ.

### 8.6. Cắt và chia đoạn

- Cắt nhanh không re-encode có giới hạn tại keyframe; UI phải nêu khả năng chênh điểm cắt.
- Cắt chính xác dùng decode/encode cần thiết, cập nhật PTS và cue subtitle.
- Kết quả cắt luôn là artifact mới.
- Chia đoạn theo dung lượng khi đang quay chỉ là gần ngưỡng; không hứa từng segment đúng số byte vì keyframe/container.
- Nếu phải bảo đảm từng đoạn dưới cap, xử lý và kiểm tra sau quay.
- Khi chia nhiều đoạn, Copy mặc định đoạn đang chọn; Copy nhiều file là lựa chọn riêng.

## 9. Trình phát video

### 9.1. Chức năng

- Mở file qua dialog, drag/drop hoặc danh sách gần đây.
- MP4/MKV/MOV/AVI/WebM và codec trong bản libmpv được đóng gói; probe từng file thay vì hứa mọi biến thể.
- Play/pause, stop, seek, volume, mute, fullscreen.
- Tốc độ 0,5×/0,75×/1×/1,25×/1,5×/2×.
- Chọn audio track và subtitle track.
- Nạp SRT/ASS/VTT từ file; chọn encoding nếu cần.
- Subtitle delay, cỡ chữ, màu/nền cơ bản.
- Chụp frame, chọn đoạn, nén và Copy/Save kết quả.
- Tạo phụ đề đang xem hoặc toàn bộ file khi module AI được cài.

libmpv đảm nhiệm playback, decoding và subtitle renderer; app cung cấp UI và quản lý trạng thái. Phạm vi codec thực tế phụ thuộc bản build. [S10]

### 9.2. Tích hợp trong WPF

Nếu dùng child HWND/`HwndHost`:

- Chừa vùng playback riêng và đặt control WPF ngoài vùng đó.
- Subtitle trong player ưu tiên renderer của mpv.
- Không giả định control WPF sẽ phủ lên vùng video native đúng trên mọi DPI/fullscreen.
- Desktop overlay là cửa sổ top-level riêng.
- Bắt buộc kiểm thử resize, chuyển màn hình, DPI và fullscreen.

WPF/Win32 có giới hạn vùng hiển thị riêng, thường gọi là airspace. [S18]

### 9.3. Audio cho AI khi xem file

Baseline: dùng FFmpeg/libav worker đọc đúng audio track của file thành PCM 16 kHz mono, không thu lại loa hệ thống.

Lý do thiết kế:

- Tạo subtitle khi video tắt tiếng hoặc chưa phát.
- Có thể xử lý trước vùng đang xem.
- Tránh lẫn âm thanh ứng dụng khác.
- Duy trì PTS theo file.

Không yêu cầu libmpv cung cấp PCM callback nếu chưa có PoC chỉ rõ API khả dụng.

Mỗi block PCM phải kèm PTS thực sau decode, time base, sample count, track ID và generation ID. Decoder chuẩn hóa audio start offset/edit list theo timeline player, bỏ preroll sau seek; không lấy thời điểm `-ss` được yêu cầu làm PTS thực của mẫu đầu một cách mặc định.

### 9.4. Tua, pause và thay đổi tốc độ

- `time-pos`/media PTS là thời gian hiển thị subtitle. [S10]
- Seek, đổi file hoặc đổi audio track phải tăng `generationId`.
- Kết quả AI từ generation cũ không được hiển thị lên vùng mới.
- Cue đã tạo hợp lệ có thể giữ trong cache theo fingerprint file/track/model.
- Pause dừng tiến trình hiển thị theo video, nhưng job offline được phép tiếp tục nếu người dùng đang yêu cầu tạo toàn file.
- Phát 2× không đổi timestamp gốc của cue.
- Khi cần đợi AI, cho chọn tiếp tục xem không subtitle tạm thời hoặc pause để đợi; không âm thầm tua video.

### 9.5. Quyền sở hữu file

Mở file ngoài app không tạo quyền xóa tự động. `ImportedReference` chỉ là tham chiếu tới file của người dùng. Thumbnail, transcript hoặc proxy do app sinh có thể tự dọn; video gốc không bị thay đổi.

Đóng player phải giải phóng handle khi không còn tác vụ AI/export, để người dùng có thể đổi tên hoặc xóa file bằng Explorer.

## 10. Phụ đề và dịch bằng AI local

### 10.1. Bốn chế độ

| Chế độ | Nguồn audio | Clock | Kết quả |
| --- | --- | --- | --- |
| Live ngoài app | System/process/microphone | Timeline phiên nghe | Overlay và transcript phiên |
| Ghi hình + phụ đề | Nhánh audio đang ghi | Recording timeline bỏ pause | Cue gắn với bản quay |
| Video trong player | Audio track từ file | Media PTS | Subtitle trong player |
| Tạo offline | Audio track từ file | Media PTS | SRT/VTT/TXT và video có subtitle tùy chọn |

Live trên web không cần extension, nhưng chỉ với audio capture thì không biết `currentTime`, tab đang xem hoặc thao tác tua của website. SRT của chế độ này phải ghi rõ là timeline phiên nghe; nếu có recorder thì dùng timeline bản quay.

### 10.2. Pipeline

1. Audio input được timestamp.
2. Resample/downmix riêng cho AI.
3. VAD phát hiện vùng có tiếng nói.
4. ASR nhận diện tiếng gốc.
5. Ổn định đoạn chữ, loại trùng do chunk chồng lấn.
6. Dịch đoạn đã đủ ổn định sang ngôn ngữ đích.
7. Subtitle manager giữ cue ID, timestamp nguồn, revision và trạng thái.
8. Render overlay/player, hoặc xuất file.

ASR và translation là hai adapter độc lập. Whisper Turbo không được huấn luyện để làm nhiệm vụ dịch; sử dụng ASR `transcribe`, không lấy `task=translate` làm cách tạo tiếng Việt. [S12]

### 10.3. Model và profile ban đầu

| Thành phần | Cấu hình đề xuất | Điều kiện |
| --- | --- | --- |
| VAD | Silero VAD hoặc VAD đi kèm runtime đã kiểm tra | Đo chất lượng với lời nói ngắn/nhạc nền |
| ASR cân bằng | Whisper large-v3-turbo qua faster-whisper/CTranslate2, GPU INT8_FLOAT16 nếu hỗ trợ | Benchmark trên máy tham chiếu trước khi đặt mặc định |
| ASR nhẹ | Whisper Small đa ngôn ngữ, INT8 | Fallback khi VRAM hoặc tốc độ không đủ |
| ASR CPU | Small/base đa ngôn ngữ, INT8 | Không hứa real-time; báo hiệu năng đo được |
| Dịch nhẹ | NLLB-200 distilled 600M, CPU INT8 qua adapter | Gói cá nhân/nghiên cứu tùy chọn |
| Dịch có ngữ cảnh | Qwen3-4B lượng tử hóa qua llama.cpp | M4; cân nhắc CPU/offload, giới hạn context |
| Engine khác | Adapter thay thế | Chỉ thêm sau khi có kiểm thử ngôn ngữ, license, tài nguyên |

faster-whisper hỗ trợ CTranslate2, lượng tử hóa và timestamp; benchmark upstream không phải benchmark của RTX 2060/i5-8600K. [S13]

NLLB model card ghi CC-BY-NC và hướng nghiên cứu, không phát hành cho production deployment. Không đặt model này thành phụ thuộc bắt buộc của bản phân phối rộng mà không giải quyết điều kiện sử dụng. [S14]

Qwen3-4B là lựa chọn mở rộng có model card Apache-2.0; chất lượng zh→vi và mức tài nguyên vẫn phải được thử. Không đặt Qwen 4B và Whisper Turbo cùng chiếm toàn bộ GPU 6 GB làm baseline. [S15]

V1 hỗ trợ chọn ngôn ngữ nguồn hoặc Auto, ngôn ngữ đích mặc định tiếng Việt. Kiểm thử ưu tiên Trung giản thể → Việt và Anh → Việt; không tuyên bố mọi cặp ngôn ngữ đã đạt chất lượng.

### 10.4. Streaming và độ trễ

Whisper trong thiết kế này dùng xử lý chunk kết hợp cập nhật phần chữ ổn định, không phải engine streaming tùy ý miễn phí độ trễ.

Tham số thử nghiệm ban đầu:

| Tham số | Giá trị bắt đầu |
| --- | --- |
| Audio AI | 16 kHz, mono |
| Nhịp cập nhật ASR | Khoảng 1 giây, tùy model và tải |
| Cửa sổ audio cho decode | Khoảng 6–12 giây, có context chồng lấn |
| Ring buffer tối đa | 30 giây |
| VAD silence để chốt câu | 400–800 ms, cần tune |
| Beam mặc định live | 1, tăng khi chế độ chất lượng đủ tài nguyên |
| Translation context | 2–3 câu ổn định gần nhất, giới hạn token |
| Ngưỡng backlog live | 8 giây để phát cảnh báo/giảm tải |
| Độ dài segment tối đa | 12 giây; chia bắt buộc với overlap khoảng 1–2 giây |

Độc thoại liên tục phải chốt prefix ổn định và chia segment theo giới hạn, không chờ vô hạn dấu câu hoặc VAD silence. Ring buffer không được âm thầm ghi đè audio chưa xử lý; nếu bắt buộc bỏ đoạn vì quá tải, phát sự kiện Gap có timestamp.

Phân biệt:

- **Partial:** được phép sửa khi có thêm âm thanh.
- **Stable/Final:** đã đủ ổn định cho hiển thị/lưu; bản final vẫn có thể được sửa khi người dùng chỉnh thủ công.
- **Translation pending:** nhận diện đã có, dịch chưa xong.
- **Gap:** phần bị bỏ lỡ do quá tải hoặc mất nguồn.

Không dịch lại mỗi token partial để tránh nhấp nháy và lãng phí CPU. Dịch theo cụm ổn định; dùng cue ID/revision để thay đúng câu.

### 10.5. Đồng bộ cue

Cue phải giữ start/end theo audio nguồn. **Thời điểm model trả kết quả không phải timestamp bắt đầu câu.**

- Recorder: remap cue qua các span đã loại pause.
- Player/offline: dùng timestamp media track và offset decode chunk.
- Live system: timestamp tương đối phiên nghe.
- Kết quả đến sai thứ tự phải được sắp theo thời gian và revision.
- Không gắn bản dịch của cue cũ lên cue mới chỉ vì văn bản giống nhau.
- Thời gian xuất SRT/VTT phải không âm, end > start.
- Khi có overlap speech, giữ quy tắc rõ; MVP ưu tiên cue đơn giản, không hứa diarization nhiều người.

Live overlay giữ thêm lịch hiển thị riêng: `displayReceivedAt` và `displayUntil`. Câu trả chậm được hiển thị từ lúc nhận trong khoảng đủ đọc, khởi điểm 2–6 giây tùy độ dài; không bị bỏ chỉ vì source end đã qua. Queue hiển thị có giới hạn, gộp/thay khi quá trễ và báo trạng thái. Timestamp xuất file vẫn giữ theo nguồn, không bị đổi theo lịch hiển thị này. Player với cue xử lý trước tiếp tục dùng media PTS.

### 10.6. Overlay

Bắt buộc:

- Topmost, nền tùy chỉnh, click-through.
- Chuyển sang chế độ chỉnh vị trí bằng hotkey hoặc nút khóa.
- Kéo thả, thay đổi chiều rộng, cỡ chữ.
- Tiếng gốc/bản dịch/song ngữ.
- Tối đa khoảng 2 dòng mỗi ngôn ngữ trong preset mặc định; giới hạn theo chiều rộng và cỡ chữ.
- Ẩn sau khoảng im lặng có thể cấu hình.
- Không giành focus khi cập nhật.
- Hiện trạng thái đang nghe/đang tải model/đang trễ ở mức vừa đủ.
- Nhớ vị trí theo monitor và clamp vào vùng nhìn thấy khi đổi màn hình.

Overlay bên ngoài có độ trễ thực tế; không hứa luôn đồng bộ sát khẩu hình. Các model và preset được chọn theo số đo.

### 10.7. Ghi hình cùng phụ đề

Mặc định lưu video sạch và cue riêng. Overlay dùng để xem trong lúc ghi cần được loại khỏi khung quay khi có thể.

Sau quay, có các hành động độc lập:

- Copy video ngay.
- Lưu SRT/VTT/TXT.
- Chờ hoàn thiện phần AI còn lại.
- Tạo video có phụ đề gắn vào hình rồi Copy/Save.

Không bắt video chờ AI mới được lưu/copy. Nếu AI lỗi, bản quay vẫn hoàn tất bình thường. Nếu app không loại được overlay khỏi capture, phải báo trước để tránh vừa quay sẵn chữ trễ vừa burn-in thêm lần nữa.

Burn-in sau quay dùng cue theo timestamp nguồn, giúp chữ không lệch chỉ vì ASR trả chậm. Đó là job encode mới và có progress/cancel.

### 10.8. Subtitle editor và xuất

Editor cơ bản ở M3:

- Danh sách cue có start/end, tiếng gốc và bản dịch.
- Sửa chữ, gộp/tách câu đơn giản, đổi offset toàn bộ.
- Click cue để tua tới vị trí.
- Giữ phiên bản trước khi AI chạy lại ghi đè chỉnh sửa; mặc định không overwrite cue đã sửa.
- Xuất UTF-8 SRT, WebVTT và TXT.
- Soft subtitle: map sang loại track phù hợp container; không giả định nhúng raw SRT vào MP4 sẽ hiển thị mọi nơi.
- Burn-in: render chữ trước khi encode; lưu font cần thiết có quyền phân phối.

### 10.9. Quản lý model

- Danh sách model có tên, ngôn ngữ, mục đích, dung lượng download/on-disk và điều kiện sử dụng.
- Tải có progress, pause/resume nếu backend hỗ trợ, checksum và phiên bản cố định.
- Chỉ đánh dấu Installed sau khi đủ file và kiểm tra.
- Cho đổi thư mục model; không tải lại âm thầm khi mạng bị tắt.
- Xóa model chỉ sau khi không có worker sử dụng.
- Không chạy mã tùy ý từ model repository; không tự bật chế độ trust remote code.
- Có kiểm tra nhanh audio mẫu cục bộ để đo RTF và bộ nhớ.
- Khi thiếu model, các chức năng quay/phát vẫn dùng được.

### 10.10. Chất lượng và lỗi AI

- VAD/im lặng: không để subtitle “ma” kéo dài.
- Loại câu lặp do overlap; giới hạn context.
- Giữ tên riêng, số và thuật ngữ; glossary là lựa chọn nâng cao.
- Với LLM, prompt chỉ trả bản dịch, không bổ sung lời giải thích; giới hạn output.
- Bản dịch thiếu hoặc lỗi phải có trạng thái, không tự chế nội dung.
- Tắt/gỡ AI phải ngừng capture audio mà module này sở hữu.
- Khi live backlog quá lớn, giảm cập nhật, chuyển profile nhẹ hoặc dừng dịch; ghi rõ gap nếu bỏ đoạn, không block recorder.
- Nếu video vẫn được ghi, có thể cho chạy bổ sung offline để sửa những đoạn bị thiếu.


## 11. Kiến trúc và ranh giới module

### 11.1. Stack chốt

| Thành phần | Lựa chọn baseline | Trách nhiệm |
| --- | --- | --- |
| Desktop host | C# + .NET 10 LTS + WPF, MVVM | UI, điều phối, settings, clipboard, lifecycle |
| Media worker | Tiến trình C++ x64 nhỏ | WGC/D3D11, WASAPI, clock, encoder/muxer |
| Codec/container | FFmpeg/libav phiên bản cố định | Encode, mux, remux, decode audio, nén |
| Playback | libmpv phiên bản cố định | Decode/render/phát và subtitle trong player |
| AI worker | Python runtime đóng gói riêng | VAD, faster-whisper, adapter dịch |
| LLM tùy chọn | llama.cpp qua adapter worker [S21] | Dịch có context ở M4 |
| Metadata | SQLite | Asset/job/lease/settings/model manifest |
| IPC | Named pipes cục bộ, control và audio tách riêng | Không mở server ra mạng |
| Bộ cài | Installer Windows + bản portable nếu cần | Cài core và phụ thuộc nền |
| Cập nhật | Manifest phiên bản và gói phát hành | Chỉ áp dụng lúc không có tác vụ cần bảo vệ |

.NET 10 được chọn vì nhánh LTS; pin SDK/runtime và cập nhật bản vá phù hợp khi phát hành. Không buộc dùng major mới nhất nếu không có lợi ích cụ thể. [S11]

Media worker là ranh giới triển khai thật, không phải tên gọi cho tính năng chưa xây. Coding agent phải chứng minh WGC → frame có timestamp → hardware encoder → file đọc được trong M0.

Có thể giảm native code nếu tìm được thư viện phù hợp có PoC đạt nghiệm thu, nhưng không đổi công nghệ cốt lõi chỉ để dựng UI nhanh rồi bỏ trống capture.

### 11.2. Sơ đồ thành phần

```mermaid
flowchart TD
    U["WPF UI"] --> C["Application Coordinator"]
    C --> R["Recorder và Media Worker"]
    C --> P["Player Adapter"]
    C --> A["AI Worker"]
    C --> S["Asset và Share Manager"]
    R --> V["Video artifact"]
    R --> B["Audio có timestamp"]
    B --> A
    A --> T["Subtitle Manager"]
    T --> O["Desktop Overlay"]
    T --> P
    T --> X["Xuất phụ đề hoặc burn-in"]
    V --> S
    X --> S
    S --> D["SQLite và cache manifest"]
    S --> K["Clipboard hoặc file người dùng"]
```

Diagram mô tả luồng trách nhiệm, không yêu cầu các component dùng chung một process hoặc cùng một instance FFmpeg.

### 11.3. Ranh giới process/thread

Chỉ có một Desktop host sở hữu một data root cho cùng Windows user. Dùng named mutex có ACL và activation pipe: lần mở thứ hai gửi yêu cầu mở file/focus tới instance hiện có rồi thoát, không tạo coordinator/cleanup thứ hai. Nếu instance hiện có không phản hồi, kiểm tra process identity và phục hồi có kiểm soát trước khi giành quyền; không phá mutex rồi chạy song song. V1 không cho hai phiên đăng nhập cùng thao tác một data root đồng thời.

**Desktop host**

- UI thread chỉ cập nhật trạng thái/render control.
- Clipboard thực thi trên STA thread có message loop.
- Coordinator quản lý trạng thái bằng một luồng sự kiện/khóa rõ ràng.
- SQLite writes có transaction và serialization phù hợp.
- Player native handle được đóng đúng vòng đời.

**Media worker**

- Sở hữu capture/audio/encoder buffers.
- Frame không đi qua UI dưới dạng JSON hoặc WPF bitmap từng frame.
- UI preview nhận thumbnail/texture chia sẻ đã giới hạn tần suất.
- Nếu zero-copy không khả thi trên adapter thực tế, cho copy có kiểm soát và đo chi phí; không hứa zero-copy tuyệt đối.
- Worker chỉ được ghi vào session paths do host cấp.
- Worker crash không làm host mất khả năng báo lỗi/khôi phục file.

**AI worker**

- Chỉ khởi động khi người dùng bật tính năng AI.
- Nhận PCM có timestamp qua pipe, không đọc audio từ clipboard.
- Chạy inference ngoài UI.
- Thoát sau idle timeout để thu hồi runtime/model.
- Có thể cùng dùng CTranslate2 cho ASR/dịch nhưng adapter và queue phải độc lập.

### 11.4. Component contract

| Interface/dịch vụ | Input | Output/trách nhiệm |
| --- | --- | --- |
| `ICapabilityProbe` | OS, device, runtime | Danh sách tính năng khả dụng kèm lý do |
| `ICaptureController` | CaptureRequest | Start/Pause/Resume/Stop; trạng thái và metrics |
| `IAudioRouter` | AudioSelection | Source ID, audio blocks, drift/gap |
| `IEncoderProfileResolver` | Preset + capabilities | Codec, pixel format, rate control đã xác minh |
| `IArtifactStore` | Artifact metadata/path | Tạo, publish, ownership, integrity |
| `IArtifactLeaseManager` | Artifact + operation | Lease/renew/release; chặn race với cleanup |
| `IClipboardShareService` | Ready artifact | Publish/revoke packet đúng phạm vi |
| `IExportService` | Source + ExportRequest | Remux, Save, burn-in, kết quả Ready mới |
| `ICompressionService` | Source + target bytes | Output có dung lượng được kiểm tra |
| `IPlayerService` | File + commands | Playback state, media time, track metadata |
| `IAsrEngine` | PCM blocks + language | Cue gốc/partial/final/gap |
| `ITranslationEngine` | Cue + context/glossary | Bản dịch theo cue ID/revision |
| `ISubtitleTimeline` | Cue + clock mapping | Cue hiển thị, chỉnh sửa, export |
| `IModelManager` | Model descriptor | Tải, verify, load/unload, remove |
| `ICleanupService` | Policy + manifest | Thu hồi/xóa an toàn, số byte đã dọn |
| `IJobScheduler` | Job + resource budget | Priority, cancel, progress, retry |
| `IUpdateService` | Version manifest | Check/download/apply theo trạng thái app |

Không để ViewModel gọi trực tiếp FFmpeg, xóa cache hoặc sửa clipboard. UI gửi command tới service có quyền sở hữu tương ứng.

### 11.5. Cấu trúc mã nguồn đề xuất

| Đường dẫn | Nội dung |
| --- | --- |
| `src/Desktop/` | WPF views, viewmodels, resources, tray, bootstrap |
| `src/Application/` | Use cases, coordinator, scheduler, policies |
| `src/Domain/` | Artifact/session/cue/lease types và state transitions |
| `src/Infrastructure.Windows/` | Clipboard, native dialogs, capabilities, platform integration |
| `src/Infrastructure.Storage/` | SQLite, manifest, filesystem operations |
| `src/Infrastructure.Media/` | Media worker protocol, player adapter, export jobs |
| `native/MediaWorker/` | WGC/WASAPI/D3D11/FFmpeg integration |
| `workers/ai/` | VAD/ASR/translation adapters, pinned runtime |
| `contracts/` | JSON schema, binary audio protocol, compatibility versions |
| `tests/` | State/retention/timeline/integration tests và fixtures |
| `packaging/` | Installer, dependency manifest, release checks |
| `docs/` | Build/run, architecture decisions, compatibility, benchmark |

Không cần tạo một project cho mọi interface nếu làm tăng độ phức tạp không cần thiết. Giữ dependency direction: UI/infrastructure phụ thuộc application/domain, không đảo ngược.

## 12. Hợp đồng dữ liệu và IPC

### 12.1. Quy ước chung

- ID là opaque UUID/ULID; không suy diễn đường dẫn từ tên file người dùng.
- Thời gian hệ thống lưu UTC, UI đổi sang timezone local.
- Thời gian media lưu số nguyên microsecond; chỉ đổi sang ms khi xuất SRT/VTT.
- Dung lượng lưu byte nguyên; UI phân biệt MB và MiB.
- Model/version/encoder profile là ID cố định trong manifest.
- Event có `protocolVersion`, `messageId`, `correlationId`, `sessionId`, `sequence`.
- Không xử lý lại command có cùng ID theo cách tạo thêm recording/export.
- Timeout/disconnect phải đưa job về trạng thái rõ và giữ input.

### 12.2. Các record chính

| Record | Trường bắt buộc |
| --- | --- |
| RecordingSession | id, state, sources, preset, startedUtc, monotonicOrigin, pauseSpans, outputArtifactId |
| MediaArtifact | id, revision, parentId, kind, ownership, state, path, bytes, durationUs, streams, createdUtc, retainUntilUtc, integrityStatus |
| OperationLease | id, artifactId, revision, kind, ownerProcessIdentity, jobId, acquiredUtc, heartbeatUtc |
| ClipboardPacket | id, artifactId, revision, filePaths, marker, state, publishingUtc, publishedUtc, retainUntilUtc |
| SubtitleCue | id, artifactId/sessionId, generationId, sourceStartUs, sourceEndUs, sourceText, translatedText, language, revision, status, editedByUser |
| LiveCueDisplay | cueId, displayReceivedAtMonoUs, displayUntilMonoUs, replacementPolicy |
| Job | id, type, state, inputIds, outputId, priority, progress, cancelRequested, errorCode |
| ModelInstallation | id, modelRevision, runtimeVersion, paths, hashes, licenseId, state, installedBytes |
| CapabilitySnapshot | OS/build, adapters, encoders, captureAPIs, audioModes, modelComputeTypes, probeErrors |

`MediaArtifact.ownership` có ít nhất:

- `ManagedTemporary`: app tạo, có thể tự dọn theo policy.
- `UserSaved`: file người dùng yêu cầu lưu lâu dài.
- `ImportedReference`: file mở từ bên ngoài.
- Model/runtime không dùng chung loại ownership với video cache.

Tách artifact nguồn và artifact dẫn xuất. Ví dụ quay → MP4 → nén → burn-in là các node có parent ID, không phải cùng một file bị ghi đè liên tục.

### 12.3. Command/event

Command cốt lõi:

`StartCapture`, `PauseCapture`, `ResumeCapture`, `StopCapture`, `CancelJob`, `ProbeFile`, `ExportArtifact`, `StartLiveAsr`, `LoadModel`, `UnloadModels`.

Event cốt lõi:

`WorkerReady`, `CaptureStarted`, `CapturePaused`, `CaptureStopped`, `ArtifactFinalizing`, `ArtifactReady`, `CueUpdated`, `AudioGap`, `Progress`, `Warning`, `JobFailed`.

Ví dụ minh họa event cue:

```json
{
  "protocolVersion": 1,
  "messageId": "event-example-001",
  "correlationId": "job-example-001",
  "sessionId": "session-example-001",
  "sequence": 42,
  "type": "CueUpdated",
  "payload": {
    "cueId": "cue-example-008",
    "generationId": 3,
    "sourceStartUs": 12500000,
    "sourceEndUs": 15300000,
    "sourceLanguage": "zh",
    "targetLanguage": "vi",
    "sourceText": "我们先检查一下。",
    "translatedText": "Chúng ta kiểm tra trước một chút.",
    "revision": 2,
    "status": "final"
  }
}
```

Các ID chứa “example” chỉ phục vụ minh họa; code thật dùng ID được sinh hợp lệ.

### 12.4. Control pipe

- Named pipe theo user/session với ACL cho user hiện tại; tên ngẫu nhiên và handshake token cho process con.
- NDJSON UTF-8, mỗi message tối đa 256 KiB.
- Không gửi video frame hoặc model weights qua control pipe.
- Validate schema và protocol version.
- Unknown event mới có thể bỏ qua nếu compatibility cho phép; unknown command phải trả lỗi.
- Host giữ registry process con; không kill một process chỉ vì trùng tên exe.
- Dữ liệu text/audio từ model là dữ liệu, không được diễn giải thành command hệ điều hành.

### 12.5. Audio pipe

Binary stream riêng cho audio AI, không dùng base64 trong JSON cho mỗi block.

Đề xuất header cố định 48 byte, little-endian, không padding:

| Offset | Kiểu | Trường |
| ---: | --- | --- |
| 0 | 4 byte ASCII | Magic `MTA1` |
| 4 | uint16 | Protocol version |
| 6 | uint16 | Header bytes, bằng 48 ở version 1 |
| 8 | uint64 | Sequence |
| 16 | uint32 | Source ID |
| 20 | uint32 | Generation ID |
| 24 | int64 | Start timestamp chuẩn hóa, microsecond |
| 32 | uint32 | Sample rate |
| 36 | uint16 | Channels |
| 38 | uint16 | Sample format ID; 1 = signed PCM16 LE |
| 40 | uint32 | Sample frames, mỗi frame chứa đủ channels |
| 44 | uint32 | Payload bytes |

Sau header là payload. Với format 1: `payloadBytes = sampleFrames * channels * 2`.

Control metadata đăng ký source phải gồm clock domain, audio track ID, time base gốc và quy tắc chuẩn hóa PTS. Với file, decoder chuyển PTS thực sang microsecond cùng timeline player trước khi gửi; không chỉ thêm thời gian yêu cầu seek vào số sample.

Đọc pipe phải xử lý partial reads, đóng bất ngờ, độ dài vượt giới hạn và sequence gap. Giới hạn mỗi block tối đa 1 giây audio ở profile AI; queue đầy không được chặn recorder.

### 12.6. Idempotency và atomicity

- Stop nhận lặp chỉ tạo một quá trình finalize.
- Retry Copy cùng artifact có thể tạo packet mới nhưng không tạo bản video trùng trên đĩa.
- Save/export có job ID riêng; nếu retry sau crash phải xác định output hoàn tất hay chưa.
- Output chỉ chuyển Ready sau khi close/verify/rename thành công.
- Thao tác filesystem và SQLite không chung transaction nguyên tử: dùng intent record trước thao tác, completion record sau, recovery đối soát.
- Cleanup có journal; crash giữa xóa file và cập nhật DB được xử lý idempotent.
- Đừng dùng việc “job trả exit code 0” thay cho kiểm tra output cần thiết.

## 13. Lưu trữ và cấu hình

### 13.1. Bố trí dữ liệu

Ví dụ đường dẫn Windows; dùng API lấy thư mục Known Folder phù hợp, không hardcode username:

| Vùng | Đường dẫn minh họa | Quy tắc |
| --- | --- | --- |
| App data | `%LOCALAPPDATA%/LocalMediaToolkit/` | Settings, DB, logs |
| Cache phiên | `.../Cache/Sessions/{sessionId}/` | Chỉ artifact do app quản lý |
| Cache dẫn xuất | `.../Cache/Artifacts/{artifactId}/` | Mỗi revision có đường dẫn bất biến |
| Models | `.../Models/{modelId}/{revision}/` | Tải theo nhu cầu; cho đổi ổ |
| AI runtimes | `.../Runtimes/{runtimeVersion}/` | Gói độc lập, không lẫn cache video |
| Saved mặc định | Videos/LocalMediaToolkit hoặc thư mục người dùng chọn | Không tự dọn |
| Logs | `.../Logs/` | Rotate, giới hạn kích thước |

Không đặt cache mặc định trong Downloads. Không đặt file đã Save trong session folder.

Tên file người dùng có thể là `Recording_2026-11-26_143000.mp4`; đường dẫn nội bộ dùng ID để tránh va chạm và phụ thuộc ngôn ngữ.

### 13.2. SQLite và manifest

Các bảng đề xuất: `recording_sessions`, `artifacts`, `artifact_files`, `operation_leases`, `clipboard_packets`, `jobs`, `subtitle_cues`, `model_installations`, `settings`.

- SQLite là nguồn metadata chính; mỗi session có manifest phục hồi tối thiểu.
- Schema có version và migration.
- Bật foreign key; thiết kế cascade cho dữ liệu tạm nhưng không cascade xóa file người dùng.
- Thumbnail, transcript và waveform tạm gắn với artifact để cleanup theo ownership.
- Khi bản tạm bị dọn, cue text tạm cũng được dọn nếu không được người dùng lưu riêng.
- Chỉ giữ metadata lịch sử tối thiểu khi cần; không hiển thị nút Play cho artifact đã xóa.
- Bảng gần đây dùng lazy loading/pagination.
- Crash làm DB thiếu record không được kích hoạt xóa hàng loạt file không rõ ownership.

### 13.3. Cấu hình mặc định minh họa

Các giá trị dưới đây là baseline sản phẩm và phải tương ứng với UI:

```json
{
  "schemaVersion": 1,
  "ui": {
    "language": "vi-VN",
    "theme": "system",
    "minimizeToTrayWhenActive": true
  },
  "recording": {
    "presetId": "quick-share",
    "maxWidth": 1280,
    "maxHeight": 720,
    "fps": 30,
    "videoCodec": "h264",
    "audioCodec": "aac",
    "videoBitrateKbps": 1000,
    "audioBitrateKbps": 64,
    "audioMode": "system",
    "microphoneEnabled": false,
    "captureCursor": true,
    "countdownSeconds": 3,
    "afterRecordingAction": "showResult"
  },
  "sharing": {
    "temporaryRetentionHours": 24,
    "extendOnShareHours": 24,
    "excludeTemporaryFilesFromClipboardHistory": true,
    "copyOnlySelectedVideo": true
  },
  "storage": {
    "temporaryQuotaBytes": 2147483648,
    "minimumFreeDiskBytes": 1073741824,
    "cleanupIntervalSeconds": 300,
    "recoverableRetentionDays": 7
  },
  "ai": {
    "enabledAtStartup": false,
    "profile": "balanced",
    "sourceLanguage": "auto",
    "targetLanguage": "vi",
    "unloadAfterIdleSeconds": 60,
    "maxAudioBufferSeconds": 30,
    "maxLiveBacklogSeconds": 8,
    "maxSegmentSeconds": 12
  },
  "scheduler": {
    "maxRecordingJobs": 1,
    "maxLiveAiSessions": 1,
    "maxBackgroundHeavyJobs": 1,
    "pauseBackgroundHeavyJobsWhileRecording": true
  }
}
```

Tên engine cụ thể không phải settings mặc định không đổi: profile được resolve theo model đã cài và capability. Chưa cài model thì Phụ đề hiển thị hướng dẫn cài, không tự download ở startup.

### 13.4. Bảo vệ dữ liệu và đường dẫn

- Cấu hình quota/thư mục phải validate và apply có transaction.
- Đổi thư mục cache chỉ áp dụng cho artifact mới. Giữ registry các managed root cũ để tiếp tục đọc/dọn clip còn hạn; không move file đang có clipboard/lease. Chỉ bỏ root cũ khỏi registry khi mọi artifact đã được xử lý. Thư mục mới phải là vùng riêng của app, không nhận cả ổ đĩa hay thư mục chứa dữ liệu người dùng làm managed root.
- Không đi theo junction/symlink/reparse point ra ngoài managed root khi cleanup.
- Không gọi shell bằng chuỗi ghép từ tên file. Dùng argv/ProcessStartInfo.ArgumentList hoặc native API.
- Log không chứa audio, transcript đầy đủ hoặc đường dẫn riêng tư nếu không cần cho chẩn đoán.
- Model download dùng endpoint được cấu hình, version và hash xác định; file chưa verify không được load.
- Không mở port ra LAN; không gửi audio/video/transcript ra ngoài cho inference.
- Network check/update có thể tắt; app vẫn dùng được offline sau khi tài nguyên đã cài.


## 14. Hiệu năng và điều phối tài nguyên

### 14.1. Thứ tự ưu tiên

1. Capture/audio/encode của bản quay đang chạy.
2. Playback mà người dùng đang xem.
3. Live subtitle.
4. Finalize/Save do người dùng vừa yêu cầu, tránh tranh GPU không cần thiết.
5. Nén, burn-in và tạo subtitle offline nền.
6. Thumbnail, indexing và cleanup.

Không đồng thời chạy nhiều job nặng mặc định. Khi recording bắt đầu, hoãn job nén/offline mới. Job đang chạy chỉ pause tại điểm an toàn được engine hỗ trợ; nếu không hỗ trợ, báo lựa chọn hoặc hạ priority, không giả vờ pause một process đang encode.

### 14.2. Queue và giới hạn

| Queue | Chính sách |
| --- | --- |
| Video capture → encoder | Ít surface hữu hạn, khởi điểm 3–6; xử lý overload rõ ràng |
| Audio → recorder | Không bỏ âm thầm; ưu tiên phục hồi/chèn gap được ghi nhận hoặc dừng an toàn |
| Audio → live AI | Queue độc lập; được giảm tải/bỏ đoạn có Gap khi không theo kịp |
| Translation | Gộp partial cùng cue; giữ thứ tự/revision, không tăng vô hạn |
| UI progress | Coalesce, cập nhật khoảng 5–10 lần/giây |
| Preview thumbnail | Giới hạn FPS, dừng khi không nhìn thấy |
| Background jobs | Tối đa một job nặng, có cancel và resource reservation |

Không để AI consumer giữ chung buffer khiến capture không tái sử dụng được. Quyền sở hữu buffer và ref-count phải rõ.

### 14.3. Mục tiêu ban đầu để đo

**Các số dưới đây là mục tiêu kỹ thuật, chưa được benchmark.** Đo lại trên máy tham chiếu và ghi rõ cấu hình.

| Hạng mục | Mục tiêu |
| --- | --- |
| RAM core idle, không model, không preview | Khoảng dưới 250 MiB private working set toàn bộ process core |
| RAM quay cơ bản, không AI | Mục tiêu dưới 700 MiB tổng UI + media worker |
| Trả capture/encoder sau finalize | Không còn worker/tài nguyên xử lý không cần thiết sau khoảng 5 giây |
| Tắt AI khi idle | Worker thoát sau cấu hình 60 giây; không giữ model nền vô hạn |
| A/V drift | Không quá 150 ms ở đầu/giữa/cuối clip 10 phút trong bài chuẩn |
| Frame deadline bị lỡ | Dưới 1% ở 720p30 trên máy tham chiếu trong workload chuẩn |
| Live queue | Không tăng liên tục trong bài 30 phút |
| Subtitle latency mục tiêu | p50 khoảng 3 giây, p95 khoảng 6 giây từ cuối đoạn tiếng nguồn đến bản dịch đầu ổn định |
| Copy metadata sau file Ready | Mục tiêu phản hồi dưới 500 ms khi clipboard không bị tranh chấp |
| Video đủ nhỏ | Chỉ xác nhận đạt cap sau khi đo số byte output |

Không tính việc source desktop đứng yên và chủ động lặp frame thành lỗi drop frame. Phải ghi metric deadline/queue thật, không dùng số frame source thay đổi làm mẫu số sai.

Với AI, nếu profile cân bằng không đạt tốc độ hoặc bộ nhớ, chuyển profile nhẹ và ghi lại chất lượng/độ trễ tương ứng. Không giữ mặc định “Turbo” chỉ vì tên model nếu máy thực tế không chạy ổn.

### 14.4. RAM/VRAM và CPU budget

- Giới hạn inference batch cho live, khởi điểm batch 1.
- Model dịch ưu tiên CPU ở profile nhẹ để dành VRAM cho capture/ASR.
- Không nạp hai ASR model hoặc ASR + LLM GPU lớn cùng lúc mặc định.
- Probe memory trước load; xử lý OOM bằng unload/retry profile nhẹ, không làm recorder crash.
- Giới hạn thread CPU tổng của tác vụ nền phù hợp CPU 6 nhân; tránh mỗi thư viện tự chiếm toàn bộ CPU.
- Một phiên AI live tại một thời điểm trong V1; recorder có thể dùng chung kết quả nếu cùng nguồn/clock.
- Khi hai chức năng yêu cầu nguồn khác nhau, không tự trộn để tiết kiệm tài nguyên; báo giới hạn hoặc xếp hàng.

### 14.5. Quy trình benchmark

Bộ dữ liệu gồm màn hình tĩnh có chữ nhỏ, cuộn web, video chuyển động, hai nguồn âm thanh, tiếng Trung, tiếng Anh, im lặng và nhiễu nền.

Ghi cho từng lần chạy:

- OS/build, GPU/driver, SDK và runtime/model revision.
- Codec/preset, kích thước/FPS, audio mode.
- Duration, output bytes, bitrate thực.
- CPU, RAM, GPU compute/video encode, VRAM theo thời gian.
- A/V drift, frame deadline miss, queue depth.
- ASR RTF và độ trễ đầu-cuối p50/p95.
- Lỗi tên riêng/số/thuật ngữ và hiện tượng lặp/hallucination.
- Kết quả solo và khi recording + playback + live subtitle.

Không lấy benchmark upstream trên GPU khác để điền số đo cho máy tham chiếu.

## 15. Xử lý lỗi và khôi phục

### 15.1. Ma trận hành vi

| Tình huống | Hành vi bắt buộc |
| --- | --- |
| Encoder phần cứng không khởi tạo | Thử fallback trước khi quay; thông báo profile thực tế |
| Encoder lỗi giữa phiên | Dừng an toàn, giữ fragment đã ghi, tạo lỗi có thể khôi phục |
| Clipboard bận | Retry hữu hạn; giữ file, không báo Copy thành công |
| Clipboard đổi ngay sau Copy | Giữ TTL; không giành clipboard lại |
| Target không hỗ trợ paste | Cho kéo thả/đính kèm; không cài extension tự động |
| Save thất bại hoặc bị hủy | Bản tạm và clipboard cũ vẫn còn |
| Hết quota trước quay | Không bắt đầu; chỉ rõ cách giải phóng |
| Sắp hết đĩa khi quay | Dừng sớm và finalize nếu còn đủ reservation |
| Mất nguồn hình | Báo rõ, pause/dừng theo policy; không tự quay nguồn khác |
| Mất nguồn âm | Báo nguồn lỗi; giữ timeline với silence nếu tiếp tục |
| Model/CUDA không load được | Các chức năng media vẫn hoạt động; cho fallback profile |
| AI backlog/OOM | Giảm hoặc tắt AI trước; không làm hỏng bản quay |
| Nén vượt dung lượng | Retry có giới hạn hoặc thông báo chưa đạt |
| App/worker crash | Recovery theo manifest và file tồn tại |
| File được xóa ngoài app | Đánh dấu Missing; không tạo lại file rỗng |
| Clip hết TTL nhưng đang dùng | Hoãn dọn và hiển thị lý do |
| Sleep/lock | Mặc định dừng an toàn khi có thể; nếu đột ngột thì recovery, không hứa ghi liên tục |

### 15.2. Recovery lúc khởi động

1. Xác minh schema/manifest; không tự xóa dữ liệu nếu DB migration lỗi.
2. Kiểm tra job/lease còn thuộc process sống hay không.
3. Đối soát intent/completion records với filesystem.
4. Video tạm có fragment hợp lệ được đề nghị khôi phục thành artifact mới.
5. File đã có Ready path nhưng transaction chưa hoàn tất được kiểm tra trước khi nhập lại.
6. File `.partial` không có nội dung hợp lệ chỉ dọn sau khi xác định không còn job sở hữu.
7. Packet clipboard còn tham chiếu cache được đối soát trước cleanup.
8. Mở File gần đây với trạng thái Khôi phục được/Cần kiểm tra; không tự phát hoặc tự gửi.

### 15.3. Logging và chẩn đoán

- Log có session/job ID, error code, stage, thời gian và số đo.
- Không log toàn bộ transcript hoặc raw audio mặc định.
- Giới hạn tổng log, ví dụ 20 MiB và 7 ngày.
- Cho xuất diagnostic bundle có bản xem trước nội dung; không tự upload.
- Lỗi native có exit code/hresult và tên component; UI dịch ra lời nhắc dễ hiểu.
- Lỗi thực hiện phải kèm hành động khôi phục nếu có: Thử lại, Đổi nguồn, Lưu bản phục hồi, Dọn file hết hạn.

## 16. Đóng gói, cập nhật và phụ thuộc

### 16.1. Các gói

| Gói | Nội dung | Tải lúc nào |
| --- | --- | --- |
| Core | WPF app, media worker, FFmpeg/libav cần thiết, libmpv, SQLite | Cài ban đầu |
| AI runtime | Python cô lập, CTranslate2 và phụ thuộc đã pin | Khi bật AI lần đầu |
| Model ASR | Một model/profile người dùng chọn | Theo nhu cầu |
| Model dịch | Engine/model người dùng chọn | Theo nhu cầu |
| LLM tùy chọn | Runtime/model bổ sung | M4, không tự tải |

Không ấn định dung lượng bộ cài bằng một con số nhỏ chưa đo. Báo kích thước download và installed size theo package thật. Nếu dùng self-contained .NET, tính runtime vào kích thước; nếu framework-dependent, installer phải phát hiện runtime còn thiếu.

Không bắt người dùng cài VS Code, SDK, Python hệ thống hoặc CUDA Toolkit để sử dụng app nếu runtime cần thiết có thể đóng gói hợp lệ. NVIDIA driver vẫn là phụ thuộc hệ thống cần kiểm tra.

### 16.2. Pin dependency và license

Manifest phụ thuộc phải ghi version/revision, nguồn tải/build, checksum, build flags, kiến trúc, license và notice.

FFmpeg có cấu hình LGPL/GPL tùy thành phần; libmpv cũng phụ thuộc cấu hình build và thư viện liên kết. Không dùng một binary bất kỳ rồi giả định tất cả điều kiện phân phối giống nhau. [S19] [S20]

MVP có thể phục vụ cá nhân trước. Khi chuẩn bị phân phối, lựa chọn model và binary phải phù hợp cách phát hành; adapter cho phép thay model dịch hoặc encoder mà không viết lại app. Không coi chạy thành process riêng là tự động xóa mọi nghĩa vụ license.

### 16.3. Cập nhật

- Có thể dùng GitHub Releases hoặc endpoint manifest do dự án quản lý.
- Manifest/gói có version, architecture, checksum; checksum phải đến từ nguồn được xác thực.
- Cài đặt có thể kiểm tra thủ công; auto-check tùy chọn.
- Không cập nhật giữa recording/finalize/export quan trọng.
- Tải vào vùng update riêng, verify trước khi apply.
- Giữ khả năng rollback app/migration thích hợp.
- Không xóa video đã lưu, cache còn hạn hoặc model khi update.
- Không hardcode token tài khoản vào app.
- Chỉ bật auto-update sau khi đã nghiệm thu luồng rollback và package signing.

### 16.4. Gỡ cài đặt

Tách tùy chọn xóa core, runtime/model và dữ liệu tạm. Không mặc định xóa file đã lưu trong Videos hoặc thư mục người dùng. Nếu xóa cache đang được clipboard tham chiếu, xử lý đúng packet do app sở hữu và thông báo mất khả năng dán bản tạm.

## 17. Kế hoạch triển khai

Không chốt số tuần cố định trước khi có PoC native media và benchmark. Chia theo đầu ra chạy được và điều kiện qua mốc.

### M0 — Kiểm chứng nền tảng

Đầu ra:

- Probe OS/API/GPU/encoder.
- WGC + WASAPI → encode H.264/AAC thành clip ngắn.
- Pause/resume có PTS đúng.
- fMP4 → MP4 hoàn tất và phục hồi thử.
- libmpv trong WPF, resize/fullscreen/subtitle không bị lỗi lớp hiển thị.
- Copy MP4 tạm → Explorer; đóng app vẫn paste được khi file còn.
- Benchmark sơ bộ Turbo/Small + dịch trên máy tham chiếu.
- ADR ngắn ghi phương án được chọn và bản dependency.

Qua mốc khi mọi thành phần khó có bằng chứng chạy. Không dựng hàng loạt màn hình rồi mới phát hiện pipeline capture chưa tồn tại.

### M1 — Bản quay và gửi dùng được

Bao gồm REC-01..06, SHR-01..05, PLY-01, LIB-01 và nền SYS-01.

Đầu ra thực tế:

- Bật app, chọn nguồn, quay, pause/resume, stop.
- Preview, Copy, Save As và drag file.
- Cache TTL/lease/quota/cleanup/recovery.
- Trình phát cơ bản, settings và tray.
- Build Windows cài hoặc chạy được; không cần AI.

Qua mốc khi bộ test clipboard/ownership và recorder cơ bản đạt. Đây là bản người dùng có thể sử dụng hằng ngày.

### M2 — Nén và playback hoàn chỉnh

- Target-size compression.
- Cắt đoạn, snapshot, đổi tốc độ, chọn track.
- Process audio capture khi hỗ trợ.
- Profile H.265 và compatibility matrix.
- UI file gần đây và thống kê dung lượng.
- Stress test nhiều vòng quay/copy/save.

### M3 — AI và phụ đề tích hợp

- Model manager, worker theo nhu cầu.
- Live overlay không extension.
- File/offline subtitles, timeline/generation.
- Recording + subtitle không block recorder.
- Editor cue cơ bản, SRT/VTT/TXT, soft subtitle và burn-in.
- Benchmark thực trên máy tham chiếu và chọn profile mặc định phù hợp.

Qua mốc khi đầy đủ luồng tích hợp chính đạt nghiệm thu. Nếu chỉ M1 hoặc M2 hoàn thành, báo đúng phạm vi, không gọi là đã xong toàn bộ app.

### M4 — Hoàn thiện và mở rộng

- Batch queue, chia đoạn, glossary/LLM.
- Cải thiện codec/capture fallback theo dữ liệu sử dụng.
- Auto-update, package hardening và compatibility mở rộng.
- Virtual file clipboard chỉ nếu có lợi ích đo được và matrix tương thích.
- Các tối ưu không được đổi ownership/retention contract đã nghiệm thu.

## 18. Tiêu chí nghiệm thu

### 18.1. Luồng bắt buộc của người dùng

| ID | Thao tác kiểm thử | Kết quả đạt |
| --- | --- | --- |
| ACC-01 | Quay 30 giây → Stop → Copy → dán vào Explorer | Có MP4 thật, phát được, không hỏi thư mục Save |
| ACC-02 | Quay → Save As | File đích lâu dài tồn tại và phát được |
| ACC-03 | Copy → thoát app hoàn toàn → paste trong thời hạn | File còn dán được nếu clipboard chưa bị thay |
| ACC-04 | AutoCopy sau quay | Chỉ Copy sau Ready; lỗi clipboard được báo, không mất video |
| ACC-05 | Copy + Save | Bản Save không bị cleanup; clipboard trỏ đúng bản được công bố |
| ACC-06 | Copy clip A → bắt đầu upload chậm → Copy text/clip B | A không bị xóa sớm hơn thời hạn đã cấp |
| ACC-07 | Clipboard bận hoặc thay đồng thời cleanup | UI không treo; không clear nội dung bên khác |
| ACC-08 | Nén/cắt clip đã Copy | Path cũ còn nguyên; output mới có revision/path riêng |
| ACC-09 | Chọn Save As trong managed cache | App từ chối đích không hợp lệ |
| ACC-10 | Hủy Save dialog/nén | Input và clipboard cũ còn nguyên |
| ACC-11 | Hết TTL lúc app ở tray, không còn lease | Packet của app được xử lý đúng, cache được dọn |
| ACC-12 | Hết TTL khi app đã thoát | Không hứa dọn trước khi chạy lại; startup dọn khi đủ điều kiện |
| ACC-13 | Cache đầy nhưng các file còn hạn/lease | Không cưỡng bức xóa; không bắt đầu job thiếu chỗ |
| ACC-14 | Dọn cache có file import/bản Save | Không xóa video gốc hay bản lâu dài |
| ACC-15 | File tạm bị xóa bên ngoài | Hiển thị Missing; không Copy đường dẫn lỗi rồi báo thành công |
| ACC-16 | Xóa thủ công khi đang preview/export | Đóng/đợi tác vụ hoặc trì hoãn rõ; không bypass lease |
| ACC-17 | Clipboard foreign/mixed tham chiếu clip hết hạn | Hoãn và báo lý do; không sửa clipboard bên khác |
| ACC-18 | Unicode, dấu cách và đường dẫn dài | Quay/Copy/Save hoạt động trong giới hạn Windows được công bố |

### 18.2. Media và đồng bộ

| ID | Tình huống | Kết quả đạt |
| --- | --- | --- |
| MED-01 | 720p30 và 1080p30, 10 phút có audio | File hợp lệ; đo A/V drift theo ngưỡng mục 14 |
| MED-02 | Quay không âm thanh | Video duration đúng, không chờ audio callback |
| MED-03 | Pause/resume 3 lần, nói cả trong lúc Pause | Output loại phần Pause; cue không chứa lời nói bị loại |
| MED-04 | Region ở DPI 100/150/200%, monitor tọa độ âm | Vùng output khớp lựa chọn |
| MED-05 | Cửa sổ resize/minimize/đóng, monitor bị rút | Trạng thái rõ; không tự quay nguồn khác |
| MED-06 | Mic/output device bị ngắt | Không treo; timeline không bị co ngắn ngoài ý muốn |
| MED-07 | Kill worker khi đang ghi/finalize | Khôi phục được phần hợp lệ nếu có; không công bố file hỏng Ready |
| MED-08 | Hết đĩa và lỗi ghi giữa chừng | Dừng an toàn; giữ input/recovery có thể dùng |
| MED-09 | Nén target 10/20/50 MB | Output đạt số byte hoặc báo không đạt; không xác nhận sai |
| MED-10 | Cắt nhanh và cắt chính xác | UI thể hiện khác biệt điểm cắt; cue được remap |
| MED-11 | Tua/0,5×/2×/đổi track trong player | Audio/video/subtitle dùng đúng media timeline |
| MED-12 | File có audio offset/edit list, seek giữa câu | PCM và cue không lệch vì giả định start bằng 0 |
| MED-13 | Nguồn HDR, nội dung bị chặn capture | Xuất đúng profile hỗ trợ hoặc báo giới hạn, không báo thành công sai |
| MED-14 | Chuyển màn hình/fullscreen/resizing player | Không lỗi airspace che mất controls/subtitle |

### 18.3. AI

| ID | Tình huống | Kết quả đạt |
| --- | --- | --- |
| AI-T01 | Chưa tải model | Quay, Copy và phát video vẫn dùng được |
| AI-T02 | Tắt mạng sau khi đã cài model | Inference local chạy; không download âm thầm |
| AI-T03 | Ít nhất 15 phút tiếng Trung và 15 phút tiếng Anh | Có thống kê lỗi và latency; không queue tăng vô hạn |
| AI-T04 | Im lặng, nhạc nền, tiếng ngắn, tên riêng/số | Ghi rõ chất lượng; không subtitle ma kéo dài |
| AI-T05 | Độc thoại liên tục trên 2 phút | Segment vẫn chốt, không tràn ring buffer vô hạn |
| AI-T06 | ASR/dịch trả chậm hơn end time của câu | Overlay vẫn hiện câu đủ đọc; export giữ source PTS |
| AI-T07 | Seek trong lúc AI đang trả kết quả | Cue generation cũ không xuất hiện ở vị trí mới |
| AI-T08 | Ghi hình + AI + playback | Recorder ổn định; quá tải giảm AI/background trước |
| AI-T09 | OOM/worker AI crash | Video vẫn ghi/hoàn tất; UI cho phục hồi AI |
| AI-T10 | Video + SRT riêng và video burn-in | UI/clipboard không hứa SRT đi kèm MP4; bản burn-in hiện chữ thật |
| AI-T11 | Sửa cue rồi chạy AI lại | Không âm thầm mất chỉnh sửa người dùng |
| AI-T12 | Tắt AI, chờ idle timeout | Worker đóng và tài nguyên không tăng lũy tiến |

Đánh giá dịch dùng các câu mẫu tiếng Trung/Anh có bản tham chiếu tiếng Việt do người hiểu ngôn ngữ kiểm tra. Không lấy một chỉ số ASR tự động làm đại diện duy nhất cho chất lượng bản dịch.

### 18.4. Stability và tài nguyên

- Lặp 20 chu kỳ quay → stop → copy → đóng preview; theo dõi RAM/VRAM/handle không tăng không giới hạn.
- Chạy 30 phút với recorder + AI; queue không tăng liên tục.
- Crash ở các điểm publish, Save, cleanup; recovery idempotent và đúng ownership.
- Fuzz/validate IPC message và length header; payload hỏng không làm host thực thi command ngoài ý muốn.
- Cleanup thử với junction/reparse point; không xóa ngoài cache.
- Hotkey conflict, screen reader labels và keyboard focus được kiểm tra.
- Chặn network ngoài update/download; không có inference upload.
- Quota và reservation được kiểm tra với nguồn và đích trên hai ổ khác nhau.
- Tắt app không để lại process capture/AI mồ côi.
- Mở hai instance đồng thời hoặc mở file khi app đang chạy: chỉ một coordinator nhận việc, không có hai cleanup cùng xóa cache.
- Đổi ổ cache sau Copy: đường dẫn cũ còn dán được trong retention; clip mới nằm ở root mới, cleanup biết cả hai root.

### 18.5. Compatibility matrix cho chia sẻ

Coding agent phải bàn giao bảng có các cột:

`Ứng dụng/website | Phiên bản | Browser/OS | Paste file | Drag/drop | Attach qua path | Preview H.264 | Preview HEVC | Phụ đề burn-in | Ghi chú`.

Baseline bắt buộc kiểm thử Explorer. Các đích chat ưu tiên được chọn theo cách người dùng thực sự gửi video; khi chưa thử, ghi **Chưa kiểm thử**, không điền Có theo suy đoán.

Kiểm thử nhận file/paste có thể làm ở giao diện soạn thảo; không tự gửi tin nhắn cho người khác để hoàn thành test.

## 19. Chỉ dẫn bàn giao cho coding agent

### 19.1. Cách bắt đầu

1. Đọc toàn bộ tài liệu, lập requirement map từ ID tính năng tới module và acceptance test.
2. Kiểm tra repo hiện có, môi trường Windows build/test và phụ thuộc; bảo toàn thay đổi sẵn có của người dùng.
3. Ghi những chỗ môi trường chưa xác minh thành giả định có thể kiểm chứng.
4. Thực hiện M0 trước, sau đó triển khai các vertical slice M1.
5. Báo rõ kết quả chạy thực, mô phỏng, hoặc chưa kiểm thử; không dùng screenshot mock thay cho app chạy.
6. Tiếp tục M2/M3 theo thứ tự khi phạm vi triển khai được giao là toàn bộ thiết kế.
7. Nếu thiếu Windows/GPU ở môi trường agent, vẫn có thể viết core/tests/build nhưng phải ghi rõ phần chưa chạy trên máy thật; không khẳng định đã nghiệm thu native capture.

### 19.2. Các quyết định không được tự thay đổi

- App desktop Windows, không thay bằng website/Electron chỉ để làm demo.
- Record/Play hoạt động độc lập với AI.
- Copy video có file nguồn hợp lệ và retention rõ.
- Không xóa sau Ctrl+V hoặc sau clipboard change như thể đã biết gửi xong.
- Không tự xóa file Save hoặc file import.
- Không ghi đè artifact đã chia sẻ.
- Không để AI block recording.
- Không tuyên bố real-time hoặc dung lượng nhỏ bằng số chưa đo.
- Không yêu cầu extension trình duyệt cho live audio overlay.
- Không tự gửi video lên cloud hoặc tự gửi tin nhắn.

Nếu thay một dependency vì API/build thực tế không đáp ứng, ghi ADR ngắn gồm lý do, phương án thay và ảnh hưởng nghiệm thu. Giữ nguyên mục tiêu và contract sản phẩm.

### 19.3. Đầu ra phải bàn giao khi triển khai

| Deliverable | Nội dung |
| --- | --- |
| Source code | Build được, module có trách nhiệm rõ |
| Windows build | Installer hoặc portable package có hướng dẫn chạy |
| README | Điều kiện chạy, cài core/AI, thao tác quay/Copy/Save |
| Build instructions | SDK/toolchain, build flags và cách tái tạo binary |
| Dependency manifest | Version, hash, nguồn và notices |
| Test report | Test đạt/chưa đạt/chưa chạy, môi trường tương ứng |
| Benchmark report | Số đo máy tham chiếu, profile mặc định được chọn |
| Compatibility matrix | Các nơi đã thử paste/playback và giới hạn |
| Architecture decisions | Lựa chọn bridge capture, encoder, player, AI |
| Known issues | Giới hạn thực tế và cách khắc phục |
| Migration/recovery notes | Quy tắc cập nhật schema, cache và clipboard |

### 19.4. Definition of Done

Một tính năng chỉ hoàn tất khi:

- Có hành vi thực tế chạy được và lỗi được xử lý.
- Đúng ownership/timestamp/retention/resource contract.
- Tiêu chí liên quan đã kiểm tra hoặc phần chưa kiểm tra được nêu rõ.
- Không có nút giả, data mẫu hoặc TODO nằm trên đường đi chính mà vẫn trình bày như đã hoạt động.
- Thao tác hủy, crash và cleanup không gây mất video ngoài lựa chọn của người dùng.
- Có tài liệu đủ để coding agent khác tiếp tục mà không cần đọc hội thoại gốc.

### 19.5. Brief triển khai có thể dùng nguyên văn

> Hãy xây dựng Local Media Toolkit theo tài liệu này. Bắt đầu bằng kiểm chứng pipeline media/clipboard ở M0, sau đó hoàn thành luồng quay → preview → Copy hoặc Save và quản lý file tạm ở M1. Triển khai tiếp nén, player và phụ đề AI theo các mốc đã định. Ưu tiên bảo toàn bản quay, file nhỏ dễ gửi và tài nguyên ổn định. Không thay desktop app bằng web demo, không giả lập chức năng chính, không tự xóa file đã lưu và không khẳng định đã kiểm thử khi chưa chạy trong môi trường tương ứng. Khi có thay đổi kỹ thuật cần thiết, ghi rõ quyết định và ảnh hưởng nghiệm thu.

## 20. Nguồn kỹ thuật

Nguồn được rà soát ngày 26/11/2026. Các nguồn này xác nhận khả năng/giới hạn nền tảng; những quyết định UX, TTL, quota, queue, milestone và ngưỡng benchmark trong tài liệu là đề xuất thiết kế riêng.

| Mã | Nguồn | Nội dung đối chiếu |
| --- | --- | --- |
| S01 | [Microsoft — Shell Clipboard Formats](https://learn.microsoft.com/en-us/windows/win32/shell/clipboard) | CF_HDROP, file descriptors, preferred drop effect |
| S02 | [Microsoft — WPF Clipboard.SetDataObject](https://learn.microsoft.com/en-us/dotnet/api/system.windows.clipboard.setdataobject?view=windowsdesktop-10.0) | Dữ liệu clipboard tồn tại sau khi app thoát |
| S03 | [Microsoft — OleFlushClipboard](https://learn.microsoft.com/en-us/windows/win32/api/ole2/nf-ole2-oleflushclipboard) | Flush data object, không đồng nghĩa bảo toàn file tham chiếu |
| S04 | [Microsoft — Handling Shell Data Transfer Scenarios](https://learn.microsoft.com/en-us/windows/win32/shell/datascenarios) | Giao thức file transfer và delete-on-paste |
| S05 | [Microsoft — Clipboard Formats](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats) | History/cloud clipboard opt-out formats |
| S06 | [Microsoft — Screen capture](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture) | Windows Graphics Capture và kiểm tra hỗ trợ |
| S07 | [Microsoft — Application loopback audio capture](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/) | Thu âm process tree và yêu cầu build |
| S08 | [FFmpeg — Formats documentation](https://ffmpeg.org/ffmpeg-formats.html) | Fragmented MP4, muxer và faststart |
| S09 | [NVIDIA — Video Encode and Decode Support Matrix](https://developer.nvidia.com/video-encode-decode-support-matrix) | Khả năng codec của RTX 2060/Turing |
| S10 | [mpv — Stable manual](https://mpv.io/manual/stable/) | Playback, track, subtitle, time-pos |
| S11 | [Microsoft — .NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy) | Lựa chọn .NET 10 LTS |
| S12 | [OpenAI — Whisper repository](https://github.com/openai/whisper) | ASR, translate và giới hạn Turbo |
| S13 | [SYSTRAN — faster-whisper](https://github.com/SYSTRAN/faster-whisper) | CTranslate2, compute type, VAD và timestamp |
| S14 | [Meta — NLLB-200 distilled 600M model card](https://huggingface.co/facebook/nllb-200-distilled-600M) | License, intended use và giới hạn model |
| S15 | [Qwen — Qwen3-4B model card](https://huggingface.co/Qwen/Qwen3-4B) | Model tùy chọn và license |
| S16 | [Microsoft — SetWindowDisplayAffinity](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity) | Loại cửa sổ app khỏi capture trong điều kiện hỗ trợ |
| S17 | [Microsoft — AddClipboardFormatListener](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-addclipboardformatlistener) | WM_CLIPBOARDUPDATE báo thay đổi clipboard |
| S18 | [Microsoft — Technology Regions Overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/technology-regions-overview) | WPF/Win32 airspace |
| S19 | [FFmpeg — License and legal considerations](https://ffmpeg.org/legal.html) | License phụ thuộc cấu hình build |
| S20 | [mpv — Copyright](https://github.com/mpv-player/mpv/blob/master/Copyright) | GPL/LGPL mode và các thành phần |
| S21 | [ggml-org — llama.cpp](https://github.com/ggml-org/llama.cpp) | Runtime LLM local tùy chọn |

[S01]: https://learn.microsoft.com/en-us/windows/win32/shell/clipboard
[S02]: https://learn.microsoft.com/en-us/dotnet/api/system.windows.clipboard.setdataobject?view=windowsdesktop-10.0
[S03]: https://learn.microsoft.com/en-us/windows/win32/api/ole2/nf-ole2-oleflushclipboard
[S04]: https://learn.microsoft.com/en-us/windows/win32/shell/datascenarios
[S05]: https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats
[S06]: https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture
[S07]: https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/
[S08]: https://ffmpeg.org/ffmpeg-formats.html
[S09]: https://developer.nvidia.com/video-encode-decode-support-matrix
[S10]: https://mpv.io/manual/stable/
[S11]: https://dotnet.microsoft.com/en-us/platform/support/policy
[S12]: https://github.com/openai/whisper
[S13]: https://github.com/SYSTRAN/faster-whisper
[S14]: https://huggingface.co/facebook/nllb-200-distilled-600M
[S15]: https://huggingface.co/Qwen/Qwen3-4B
[S16]: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity
[S17]: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-addclipboardformatlistener
[S18]: https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/technology-regions-overview
[S19]: https://ffmpeg.org/legal.html
[S20]: https://github.com/mpv-player/mpv/blob/master/Copyright
[S21]: https://github.com/ggml-org/llama.cpp


## Nhật ký thay đổi v1.1 (rà soát với 9 mockup)

Đây là phần bổ sung/ghi đè; khi mâu thuẫn với nội dung cũ ở trên thì **mục này thắng**.

**UI theo mockup (`Docs/mockups/`)**
- Điều hướng 6 mục; bỏ mục "Cài thiệu" (lỗi mockup 08). Trang chủ bỏ chữ "real-time".
- Màn Quay: Độ phân giải / FPS / Chất lượng điền sẵn theo preset; thêm dòng dung lượng ước tính/phút; đếm ngược, chọn thiết bị âm thanh, meter, chế độ "Ứng dụng" nằm trong "Nâng cao ▾".
- Thanh điều khiển khi quay: thêm chỉ báo âm thanh và nút Hủy; ⛶ = mở cửa sổ app; ✏️ = REC-10 (M4).
- Màn Kết quả: thêm dòng "Giữ đến …" và menu ⋯ (sao chép đường dẫn, mở vị trí, giữ thêm, xóa bản tạm). Nút "Đã gửi – xóa bản tạm" luôn hỏi xác nhận.
- Màn Phát: độ trễ phụ đề chỉ hiển thị số đo thực, không ghi sẵn giá trị.
- Màn Phụ đề: hai tab "Từ file" / "Trực tiếp"; tùy chọn xuất đổi thành *Xuất file (SRT/VTT/TXT)* / *Nhúng phụ đề bật-tắt được* / *Gắn chữ vào hình*; thêm chọn model và tiến trình.
- Cài đặt: bỏ công tắc "Tự dọn file tạm khi mở ứng dụng" (dọn luôn bật theo mục 6); thêm "Khởi động cùng Windows" (SYS-05).
- File gần đây: thêm cột "Hết hạn". "Xóa đã chọn" với Đã lưu/Đã mở mặc định chỉ xóa khỏi danh sách; xóa file thật cần xác nhận riêng và đưa vào Thùng rác.
- Màn chưa có mockup, phải thiết kế cùng phong cách: overlay chọn vùng, đếm ngược, "Đang hoàn tất", overlay phụ đề desktop, trình sửa cue, quản lý model, menu tray, hộp thoại khôi phục, theme Sáng.

**Kỹ thuật**
- Esc chỉ có hiệu lực khi overlay chọn vùng/đếm ngược đang hoạt động; không đăng ký Esc toàn cục.
- Tắt viền vàng WGC (`IsBorderRequired = false`) khi nền tảng cho phép; báo rõ nếu không tắt được.
- Phụ đề live trong player: đẩy cue qua `osd-overlay` (ASS) của mpv; file phụ đề có sẵn dùng `sub-add`.
- Ứng viên model dịch bổ sung benchmark ở M0: M2M-100, Qwen3-1.7B.
- Thư mục tài liệu giữ tên `Docs/`.
