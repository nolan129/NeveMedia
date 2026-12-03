# B2 — Điểm nối chia sẻ Windows

`Contracts.cs`, `DragBehavior.cs` và `CompositionRoot.cs` do Claude quản lý. B2 không sửa các file này.
Nguồn sự thật vẫn là `Docs/Local_Media_Toolkit_App_Design.md` mục 4.4, 5, 6 và v1.1.
Đây là tài liệu tích hợp dịch vụ; trạng thái/backlog chính vẫn ở bộ `Docs/` hiện có.

## Constructor

```text
RealSharingController(SharingService sharing, ICleanupService cleanup, IFileLocationOpener locations)
SharingService(IArtifactStore store, IArtifactLeaseManager leases, IClock clock,
    IArtifactFileSystem files, ICacheRoots roots, IFileClipboard clipboard,
    ISaveFileDialog saveDialog, ISaveFileOperations saveFiles, ProcessIdentity owner)
CleanupHostedService(ICleanupService cleanup, SharingService sharing, CleanupCoordinator coordinator,
    IResumeNotifications resume, TimeSpan? interval = null)
CleanupCoordinator(IArtifactStore store, ICleanupService cleanup, IClock clock)
```

## Nối CompositionRoot

1. Dùng **cùng một** `IArtifactStore`, `IArtifactLeaseManager`, `ICacheRoots` và `IClock` với recorder/player.
   `ProcessIdentity` phải là identity thật (`ProcessLivenessProbe.Current`), không chỉ PID.
2. Tạo `NativeClipboardApi`, `ClipboardShareService(api)` và `ClipboardState(api)` từ
   `NeveMedia.Infrastructure.Windows.Sharing`. Truyền `ClipboardState` vào `CleanupService` A1.
   Clipboard dùng HWND và STA riêng, HGLOBAL chuyển quyền sở hữu ngay cho Windows; không cần WPF trong
   Infrastructure.Windows, không đổi target framework, không thêm dependency/restore.
3. Tạo `SharingService` với `NativeSaveFileDialog`, `StreamingSaveFileOperations(roots)` và dependencies chung.
   Tạo `RealSharingController(sharing, cleanup, new ExplorerFileLocationOpener())`.
4. Chạy recovery A1 trước để thu hồi lease của process đã chết (giữ lease Alive/Unknown).
   Tạo `WindowsResumeNotifications`, `CleanupCoordinator`, `CleanupHostedService`; await `StartAsync()`.
   Host đối soát Publishing **trước** cleanup, chạy lúc khởi động, mặc định mỗi 5 phút và sau Resume.
5. Đóng cửa sổ xuống tray vẫn giữ host/API. Chỉ khi thoát hoàn toàn: await host.DisposeAsync(),
   dispose `WindowsResumeNotifications`, await api.DisposeAsync(), sau đó dispose store.
   Không clear clipboard hoặc xóa cả cache khi thoát.

## Điểm gọi UI

- Copy+Save: await `SaveAs`; nếu `Completed` và `SavedArtifact != null`, gọi
  `CopyForSend(receipt.SavedArtifact)`. Bản lưu có identity mới và ownership `UserSaved`;
  lỗi Copy sau Save vẫn giữ nguyên bản đã lưu và cache nguồn.
- Save dialog native có bước xác nhận ghi đè rõ ràng trong UI service (không suy consent từ File.Exists);
  file xuất hiện sau khi chọn đích chưa tồn tại sẽ làm rename fail an toàn. Lưu qua `.partial` riêng, stream + flush disk +
  SHA-256 hai stream, đóng rồi rename. Chặn cache, source, mọi artifact đã đăng ký và path job đang dùng.
  Không ghi đè artifact đã chia sẻ. Chỉ hỗ trợ MP4 vì luồng này copy byte nguyên bản, không remux sang MKV.
- Trước khi bật AutoSave/AutoCopyAndSave, gọi `ConfigureAutoSaveDirectoryAsync(absoluteDirectory)`;
  cấu hình bền vững ở setting `sharing.autoSaveDirectory`. Sau **Ready** gọi
  `RealSharingController.AfterRecording(artifact, action)` hoặc `SharingService.AfterRecordingAsync`.
  AutoSave không mở dialog; tên trùng cùng giây dùng hậu tố tăng và không overwrite.
  ShowResult trả kết quả để shell mở panel; toast/navigation do UI phụ trách.
- `DragPayload.Lifetime` giữ lease tới `finally` trong `DragBehavior` đã được Claude sửa.
  DataObject FileDrop đúng một file; OLE Copy kết thúc không xác nhận gửi/upload xong, TTL vẫn được giữ.
- `ExtendRetention(artifact)` = thêm 24h; overload chỉ nhận 24h hoặc 7 ngày, cộng từ max(hạn cũ, bây giờ).
- UI phải xác nhận trước cả “Xóa bản tạm” và “Đã gửi – xóa bản tạm”; cả hai gọi `DeleteTemporary`.
  Nếu còn lease/foreign clipboard/bận, controller ném lỗi có lý do, không báo đã xóa giả.
- Dọn ngay: hiển thị `CleanupCoordinator.PreviewAsync()`, yêu cầu chọn rõ file còn hạn
  (`RequiresSelection`). Chỉ truyền các ID người dùng đã chọn vào `DeleteSelectedAsync`.
  Dọn bình thường dùng `CleanupHostedService.RequestCleanup()`/`ICleanupService.RunAsync`, không bỏ TTL.
- Hiển thị `CleanupHostedService.Status.Candidates[*].DeferredReason` và `Status.Error`.
  `Changed` phát trên background thread; subscriber phải marshal về UI dispatcher.
- Copy và các lệnh bất đồng bộ chạy I/O ngoài dispatcher. Hai thành viên đồng bộ của hợp đồng
  (`GetRetention`, `DragPayload`) chờ coordinator bằng worker thread để tránh deadlock capture context;
  chúng vẫn có thể phải chờ một thao tác metadata/cleanup đang chạy.

## Đối soát và bảo toàn

Publishing + hạn giữ ít nhất 24h được commit trước side effect. Công bố thành công commit Published và
gia hạn theo thời điểm thành công. Lỗi bận trước công bố -> Failed; lỗi chưa rõ sau công bố -> giữ Publishing.
Recovery đối soát marker + danh sách file, không rút ngắn deadline; khi clipboard bận hoặc còn lease clipboard
thì để nguyên. Listener `WM_CLIPBOARDUPDATE` chỉ đếm update/sequence, không suy diễn paste hay xóa file.
Revoke đọc marker/file list rồi clear trong cùng một `OpenClipboard`. Foreign/mixed/newer packet giữ nguyên;
reference mơ hồ, quá lớn hoặc không đọc được thì hoãn. Cleanup A1 bảo vệ UserSaved/ImportedReference.

## Kiểm tra

```powershell
dotnet build src/Infrastructure.Windows/NeveMedia.Infrastructure.Windows.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/
dotnet test tests/NeveMedia.Windows.Tests/NeveMedia.Windows.Tests.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/ --logger 'trx;LogFileName=b2-sharing.trx'
dotnet build src/Desktop/NeveMedia.Desktop.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/
```

Windows.Tests compile-link trực tiếp Contracts và dịch vụ Desktop B2 để kiểm adapter với xUnit đã có,
không tham chiếu toàn bộ executable Desktop hoặc thêm package. 4 test native mặc định chạy thật, tuần tự
và có ghi đè clipboard; có process con đọc/công bố/giữ khóa để kiểm boundary Windows và tồn tại sau exit.
Nếu máy chạy test không có clipboard, đặt `NEVEMEDIA_REAL_CLIPBOARD=0` để skip riêng 4 test native;
**Claude cần chạy bộ test clipboard thật** ngoài sandbox đó. Các test còn lại dùng IClipboardApi giả,
SQLite/filesystem thật; disk-full và resume được giả lập, không fill ổ đĩa hoặc suspend máy.

**Claude cần kiểm thật:** paste Explorer, Save dialog/overwrite/cancel, Explorer chọn đúng file, kéo sang app đích,
toast và thao tác sau Ready, tray qua TTL, suspend/resume, DPI/Unicode/đường dẫn dài trên GUI nhận file.
Không suy ra tương thích chat/browser từ việc clipboard native đã đạt.
