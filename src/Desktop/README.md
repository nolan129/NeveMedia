# NeveMedia Desktop — A3

WPF / .NET 10 / WPF-UI 4.3.0. Mặc định dùng controller **mô phỏng**: không capture,
không ghi video, không sửa clipboard và không chuyển file giả sang ứng dụng khác.
Các màn 05–09 giữ bản trình bày PoC4. Không thêm ProjectReference hoặc package mới.

| Mục brief | Trạng thái triển khai | File chính |
| --- | --- | --- |
| 1. Chuyển PoC4, logo, 6 mục, căn nút | Xong | `MainWindow.xaml`, `Views/`, `Theme/`, `Resources/Strings.vi.xaml` |
| 2. Contract và fake độc lập | Xong | `Services/Contracts.cs`, `FakeControllers.cs`, `CaptureSourceProvider.cs`, `CompositionRoot.cs` |
| 3. Thiết lập, preset, ước tính, overlay | Xong | `ViewModels/RecordViewModel.cs`, `Views/Record.xaml`, `Services/RecordingMath.cs`, `RecordingOverlays.cs` |
| 4. Thanh nổi, affinity, hotkey | Xong | `Views/FloatingRecorderWindow.xaml`, `Services/FloatingRecorderInterop.cs`, `GlobalHotkeys.cs` |
| 5. Kết quả, drag, retention, xác nhận | Xong | `ViewModels/ResultViewModel.cs`, `Views/Result.xaml`, `Services/DragBehavior.cs` |
| 6. Tray, single instance, activation | Xong | `Services/DesktopHost.cs`, `SingleInstance.cs` |
| 7. MVVM, chuỗi, theme | Xong | `ViewModels/`, `Resources/Strings.vi.xaml`, `Theme/Dark.xaml`; code-behind chỉ khởi tạo/composition |

## Chạy và kiểm tra

Từ root repo, với dependency đã restore:

```powershell
dotnet build src/Desktop --no-restore
dotnet test src/Desktop --no-restore -p:RunDesktopChecks=true
dotnet test src/Desktop --no-restore -p:RunDesktopChecks=true -p:RenderDesktopChecks=true
.\src\Desktop\bin\Debug\net10.0-windows\NeveMedia.Desktop.exe
```

Đây là bộ kiểm tra STA tự chứa, opt-in qua MSBuild; **không phải xUnit**.
Kết quả ngày 26/11/2026: build 0 lỗi / 0 warning; chế độ thường 54 checks pass;
chế độ render 102 checks pass tổng cộng (bao gồm 54 checks thường), binding log rỗng.
Native affinity đọc lại được `0x11`; không suy ra đã kiểm capture thật từ kết quả này.
`Verification/DesktopVerification.cs` kiểm clock/pause, preset, byte/microsecond,
crop pixel âm và số chẵn, giữ tỷ lệ, hủy/xóa có xác nhận, chia sẻ fake và activation pipe.
Chế độ render kiểm binding/layout ở 1000×760, 820×620, 1280×800, menu kết quả,
Win32 affinity/no-activate, xung đột hotkey và WM_HOTKEY, đóng xuống tray,
kích thước overlay theo monitor thật và hủy overlay không rò cửa sổ.

Kết quả và ảnh WPF RenderTargetBitmap: `artifacts/logic-tests.log`, `ui-verification.log`,
`native-check.log`, `binding.log`, `home.png` (01), `record.png` (02),
`floating.png` (03), `result.png` (04). Thư mục artifacts đang được gitignore.
Ảnh là render từ WPF thật, không phải ảnh chụp toàn desktop hay bằng chứng capture video.

## Điểm nối cho đợt tích hợp

- Thay đăng ký fake trong `Services/CompositionRoot.cs`. Controller phải phát event trên UI dispatcher;
  media time là `long` microsecond, dung lượng là `long` byte, application ID là chuỗi GUID.
  `CaptureSource.NativeTarget` và device key là định danh native, tách khỏi application ID.
- `IRecordingController` không phụ thuộc AI. `ISharingController` thật chịu trách nhiệm validation,
  operation lease, retention, ownership và bảo vệ đường dẫn đã chia sẻ. UI không xóa file hay sửa clipboard.
- `DragPayload` thật phải cấp quyền giữ file đủ lâu trước khi trả path; kết thúc OLE drag không xác nhận gửi xong.
- Region chỉ nằm trong monitor đã chọn; dùng pixel vật lý và `PointFromScreen` để vẽ theo DPI.
  DPI được cấu hình qua `ApplicationHighDpiMode=PerMonitorV2` và `ApplicationConfiguration.Initialize()` trước HWND đầu tiên.
- Hotkey dùng `MOD_NOREPEAT`, báo xung đột, không đăng ký Esc toàn cục. Esc ở overlay chỉ xử lý khi có focus.
- Mutex theo user/session; pipe `CurrentUserOnly`, command cố định 8 byte, timeout, ACK và cấp foreground permission
  cho PID của pipe server. Thoát hoàn toàn hoàn tất phiên trước khi shutdown; đóng khi đang quay chỉ ẩn xuống tray.

## Chưa nghiệm thu trực tiếp

Chưa quay WGC/video thật, thử capture để chứng minh thanh nổi bị loại, hoặc kéo/paste file thật.
Chưa kiểm tay kéo vùng và Esc trên nhiều monitor DPI 100/150/200% có tọa độ âm;
chưa kiểm thao tác bàn phím vật lý, menu tray và mở hai process bằng người dùng trong phiên desktop thật.
Preview/player, thu âm/thiết bị thật và chia sẻ thật thuộc các đợt nối backend tiếp theo.
