# PoC4 — Khung giao diện NeveMedia

WPF .NET 10 + WPF-UI 4.3.0 đã restore sẵn. Chỉ dùng dữ liệu mẫu; không kết nối recorder, clipboard, mpv, FFmpeg hay worker AI. Không sửa solution hoặc các PoC khác.

## Chạy và kiểm tra

Từ root repo:

```powershell
dotnet build poc/PoC4-UI/PoC4-UI.csproj --no-restore
& './poc/PoC4-UI/bin/Debug/net10.0-windows/PoC4-UI.exe'
```

Kiểm tra WPF trên STA, tạo cửa sổ trong suốt, chạy layout và xuất ảnh nội dung thực của control:

```powershell
pwsh -NoProfile -STA -File poc/PoC4-UI/Verification/Inspect-Ui.ps1 -Render
```

Ảnh và log nằm trong `artifacts/ui-check/`. Lệnh này kiểm tra 8 màn trong cửa sổ chính tại 1000×640, 820×560, 1280×800; cửa sổ nổi; 6 lệnh sidebar qua đường click native; tab con; bộ lọc; chọn nguồn; Nâng cao; menu Kết quả; pause/resume mẫu. Log binding phải rỗng. Đây là kiểm tra layout/command, chưa thay thế thao tác trên desktop và kiểm tra DPI.

## Các màn

| Mockup | Template / cách mở |
| --- | --- |
| 01 Trang chủ | `Views/Home.xaml` — 3 thẻ điều hướng |
| 02 Thiết lập quay | `Views/Record.xaml` — sidebar Quay màn hình |
| 03 Đang quay | `Views/FloatingRecorderWindow.xaml` — nút Xem thử từ màn 02 |
| 04 Kết quả | `Views/Result.xaml` — nút xem kết quả hoặc Dừng trên thanh nổi |
| 05 Phát video | `Views/Player.xaml` — sidebar Phát video |
| 06 Tạo phụ đề AI | `Views/Subtitles.xaml` — sidebar Phụ đề (AI), tab Từ file / Trực tiếp |
| 07 Nén/cắt video | `Views/Editor.xaml` — từ màn Phát hoặc Kết quả; lối tắt Cắt mở đúng tab |
| 08 Cài đặt | `Views/Settings.xaml` — 8 nhóm tùy chọn trong cùng màn |
| 09 File gần đây | `Views/Recent.xaml` — bảng có Hết hạn, bộ lọc mẫu, nút ⋯ mở màn phát mẫu |

## Cấu trúc và giới hạn

- `MainWindow.xaml`: shell 1000×640, sidebar `NavigationView` 6 mục; content co giãn và cuộn khi thiếu chiều cao.
- `ViewModels/`: điều hướng, state UI và command; code-behind của hai Window chỉ gọi `InitializeComponent()`.
- `Services/PreviewWindowService.cs`: lifetime của cửa sổ nổi, chống mở trùng; Pause đổi icon, Dừng mở Kết quả, Hủy đóng preview, nút mở app đưa cửa sổ chính lên.
- `Mock/SampleData.cs`: danh sách file, metadata, phụ đề, tiến trình và số ước tính giả; footer luôn ghi **dữ liệu mẫu**.
- `Theme/Dark.xaml`: màu, accent tím, font, cỡ chữ và bo góc; giữ các template WPF-UI. Header tab dùng template ToggleButton có sẵn của WPF-UI trong RadioButton, không tự vẽ control.
- `Resources/Strings.vi.xaml`: chuỗi giao diện. `Strings.en.xaml` và `Theme/Light.xaml` là khung dự phòng, chưa được bật trong UI.
- Các nút nghiệp vụ chỉ thông báo PoC, không hiển thị thành công giả. Nút “Đã gửi – xóa bản tạm” và vẽ chú thích được vô hiệu hóa; không xóa file và chưa có hộp thoại xác nhận xóa.
- Đã mở xem đủ 9 mockup. Bám bố cục chính và cập nhật v1.1; không cam kết trùng từng pixel. Icon, tab và thanh nổi dùng hình thức của control native; thanh nổi có title bar để kéo. Preview màn 02 dùng icon màn hình, video màn 04/05/07 là placeholder.
- Màn Kết quả/Phụ đề/Nén có thêm nội dung v1.1; ở kích thước nhỏ cần cuộn. Overlay chọn vùng/đếm ngược không thuộc bản này.
- Cần kiểm tra bằng tay: kéo/Topmost trên desktop, DPI 125–200%, bàn phím và cảm nhận spacing trên màn hình thật. Không có kiểm thử media hay nghiệp vụ trong PoC này.

Nguồn tham chiếu chỉ đọc: `../../Docs/mockups/`, mục 4 và Nhật ký thay đổi v1.1 của đặc tả. Tài liệu trạng thái chuẩn trong `../../Docs/` được giữ nguyên theo giới hạn phạm vi.
