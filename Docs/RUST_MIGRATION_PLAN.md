# Phương án chuyển NeveMedia sang Rust

> Trạng thái: **ĐÃ DUYỆT** (2026-12-23). Giai đoạn 1 xong, trình phát đã phát hành trong 1.0.12; chi tiết ở `PROJECT_STATE.md`. Giai đoạn 2 xong mã, chưa phát hành (cập nhật và cài đặt vẫn do C# làm, khay gọi khi cần). Giai đoạn 0 còn lớp phủ trong suốt, chuyển sang đầu giai đoạn 4.

## 1. Kết luận ngắn

- Nên làm, nhưng **làm từng phần**: viết trước trình phát video bằng Rust, giữ phần quay màn hình / AI / biên tập bằng C# chạy như hiện tại, rồi chuyển dần. Không viết lại toàn bộ một lần.
- Lý do: thứ anh thấy chậm là mở video. Phần này chỉ chiếm một góc nhỏ của mã nguồn nhưng quyết định gần hết cảm giác "nhẹ và mượt".
- Rust **không** chữa được ổ đĩa chậm/hỏng, và **không** làm phần dịch AI, nén hay quay nhanh hơn (các phần đó vốn do Python, FFmpeg, mã native làm).

## 2. Số đo làm căn cứ

Thời gian từ lúc mở file tới khung hình đầu tiên, video 1080p H.264, i5-8600K + RTX 2060. CPU máy bận trong lúc đo nên số có dao động.

| Bản | SSD (C:), mở lại | SSD (C:), nguội | HDD (E:), lần chạy đầu tiên | RAM (working set) |
|---|---|---|---|---|
| 1.0.11 hiện tại | 3,1–3,9 s (lúc máy bận: 4,6–6,0 s) | 4,2–5,8 s | 46 s | ~300 MB |
| C# đã tối ưu (bản thử) | 2,1–2,2 s (lúc máy bận: 2,4–3,7 s) | 2,6–3,1 s | 49 s | ~290 MB |
| Rust tối giản: cửa sổ + libmpv | 0,8–0,9 s (lúc máy bận) | 1,1–1,6 s | 3,8 s | ~150 MB |

- Bản Rust tối giản **chưa có** giao diện, cơ sở dữ liệu, khay hệ thống. Đó là mức sàn; mục tiêu thực tế là khoảng 1–1,5 s trên SSD.
- Cột HDD: mỗi bản chỉ đo một lần, gồm cả lúc Windows quét file mới chép. Dùng để so độ lớn, không phải số chính xác.
- Dung lượng cài 877 MB thì FFmpeg/ffprobe chiếm 440 MB và libmpv 116 MB. Rust chỉ bỏ được phần .NET (tối đa khoảng 300 MB), và chỉ khi đã bỏ hết C#.

## 3. Ba cách làm

| | A. Tối ưu C# hiện có | B. Rust từng phần (đề xuất) | C. Viết lại toàn bộ |
|---|---|---|---|
| Mở video | ~2 s | ~1–1,5 s sau giai đoạn 1 | ~1–1,5 s, nhưng chỉ khi xong hết |
| Rủi ro | Thấp | Vừa, dừng được sau mỗi giai đoạn | Cao: ~27.700 dòng C#, ~2.000 dòng XAML, ~15.700 dòng test |
| Mất tính năng tạm thời | Không | Không | Có, hoặc phải nuôi song song hai bản |

A và B không loại trừ nhau: nên làm A ngay, vì phần C# còn được dùng lâu.

## 4. Kiến trúc đích

```
rust/                     (Cargo workspace mới trong repo này)
  nm-player   libmpv: phát, tua, track, phụ đề
  nm-storage  đọc/ghi metadata.sqlite, giữ nguyên schema
  nm-ipc      nói chuyện với phần C# (named pipe)
  nm-media    gọi ffmpeg/ffprobe
  nm-capture  chụp, chụp cuộn, vẽ chú thích
  nm-app      cửa sổ chính, menu, khay, single-instance
```

- **Giữ nguyên:** worker AI Python (2.385 dòng, đã tách tiến trình và có giao thức riêng), FFmpeg, libmpv, định dạng dữ liệu và thư mục người dùng.
- **Giữ tới cuối:** `Recorder.Worker`. Nó đã là tiến trình riêng, chỉ chạy khi quay nên không làm chậm lúc mở app; có hợp đồng ở `contracts/` nên thay sau được.
- **Giao diện: đề xuất Slint**, phải qua cổng kiểm ở giai đoạn 0.

| Thư viện | Nhận xét |
|---|---|
| Slint | Có menu, và biểu tượng khay từ bản 1.17 (6/2026). Có giấy phép miễn phí bản quyền. Chưa tìm được tài liệu về nhúng video và cửa sổ trong suốt: phải tự thử |
| GPUI | Có app thương mại dùng; theo tài liệu một bản fork thì vẫn trước 1.0, dễ vỡ khi nâng cấp |
| Tauri | Có plugin libmpv đã thử trên Windows, nhưng phải dùng WebView2 trong suốt, đi ngược mục tiêu nhẹ |
| egui | Chưa xác nhận được gõ tiếng Việt và khả năng truy cập |

Lớp phủ chụp/quay (trong suốt, luôn trên cùng, nhiều DPI) dự kiến viết thẳng bằng Win32/Direct2D.

## 5. Các giai đoạn

Ước lượng là thời gian máy làm (Claude/Codex), rất thô; chưa tính thời gian anh thử thật, phần thường quyết định lịch.

| GĐ | Việc | Xong khi | Ước lượng |
|---|---|---|---|
| 0. Thử rủi ro | Cửa sổ Slint nhúng libmpv; gõ Telex bằng Unikey; lớp phủ trong suốt ở 100/150% DPI | Cả 3 đạt. Không đạt thì đổi thư viện trước khi viết tiếp | 1–2 giờ |
| 1. Trình phát | Exe Rust nhận file video: phát, tua, tốc độ, track, phụ đề, toàn màn hình, phím tắt, chụp khung, file gần đây. Cắt/nén/AI/cài đặt thì gọi app C# | Khung hình đầu ≤ 1,5 s trên SSD; đủ tính năng phát hiện có; anh dùng hằng ngày không phải quay lại bản cũ | 4–8 giờ |
| 2. Vỏ và khay | Khay, khởi động cùng Windows, phím nóng, cập nhật, cài đặt; C# chỉ bật khi cần | RAM khi nằm khay < 50 MB; cập nhật từ bản C# lên không mất dữ liệu | 4–6 giờ |
| 3. Biên tập, thư viện, AI | Cắt/nén/chuyển đổi, hàng đợi, phụ đề, model, phụ đề trực tiếp | Cùng đầu vào cho kết quả tương đương bản C# | 6–10 giờ |
| 4. Chụp màn hình | Vùng, cửa sổ, cuộn, OCR, chú thích, ghim | Bộ khung mẫu chụp cuộn cho ảnh giống bản C# | 5–8 giờ |
| 5. Quay | Thay ScreenRecorderLib (ứng viên: `windows-capture` 2.0), rồi gỡ .NET | Quay 60 phút không lệch tiếng; ngắt giữa chừng vẫn cứu được file | 5–10 giờ, rủi ro cao nhất |

Có thể dừng sau bất kỳ giai đoạn nào mà app vẫn đầy đủ. Hết giai đoạn 2 nên xem lại có đáng làm 3–5 không: tới đó phần "nhẹ và mượt" đã đạt gần hết.

## 6. Rủi ro chính

1. **Hai app cùng ghi một cơ sở dữ liệu** (GĐ 1–4). Rust chỉ đọc ở GĐ 1; mọi ghi đi qua C#. Chỉ một bên được chạy dọn dẹp/khôi phục, để không xóa nhầm bản quay.
2. **Quay màn hình:** trộn mic với âm thanh máy, âm thanh theo ứng dụng, tạm dừng, camera, cứu file hỏng đều do thư viện hiện tại lo. Chưa xác nhận thư viện Rust làm đủ.
3. **Giao diện lệch so với bản cũ:** đối chiếu bằng ảnh chụp với 9 mockup trong `Docs/mockups/`.
4. **Mất lưới an toàn:** test C# không chạy cho Rust. Mỗi giai đoạn phải chuyển test của phần đó trước khi gỡ mã cũ.

## 7. Việc trước khi bắt đầu

1. Chuyển app và mã nguồn khỏi ổ E: (Windows báo ổ sắp hỏng, xem PROJECT_STATE).
2. Làm phương án A trong bản 1.0.12.
3. Anh duyệt phương án B và cho làm giai đoạn 0.
