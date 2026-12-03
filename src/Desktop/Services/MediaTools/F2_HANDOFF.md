# F2 — màn 07 / điểm vào / vùng cắt Player

Ngày: 2026-11-27. Phạm vi F2; giữ nguyên CompositionRoot.cs, MainViewModel.cs, Library*, Recorder/Record*, Sharing, Settings, solution và hợp đồng IMediaToolsService. Thay đổi đồng thời F1/F3 không thuộc báo cáo này.

## Kết quả

- Màn 07: ba tab Nén/Cắt/Chuyển đổi, preview PlayerSurface có lease, thông tin nguồn, target 10/20/25/50 MB hoặc nhập MB thành byte nguyên, ba quality preset, MP4/MKV H.264/H.265, giữ nguyên/1080p/720p/480p.
- Estimate debounce 300 ms, bỏ phản hồi cũ; cảnh báo sàn chất lượng tiếng Việt. Job có progress, thời gian, hủy và lỗi thân thiện.
- Chỉ báo đạt target khi Succeeded + TargetMet + ActualBytes <= target; kiểm thêm byte thật trên đĩa, identity/path mới, ParentId, ManagedTemporary, Ready/Verified, retention ít nhất 24 giờ trước khi cho chia sẻ. Copy/Save/Location chỉ nhận RecordingArtifact của output.
- Result: bật Nén thêm/Cắt đoạn và nạp artifact thật; Player: Cắt/Nén, phím I/O, nút đánh dấu, dải vùng chọn và mở tab Cắt đúng range; SnapshotAsync qua IMediaToolsService + Save dialog PNG.
- Busy của Editor đi qua Result.IsWorking để shell/tray bảo vệ job mà không sửa MainViewModel/DesktopHost. Đóng cửa sổ khi bận hỏi hủy; không thoát trước khi tác vụ settle. Thoát qua tray giữ cơ chế ConfirmExit hiện có: khi job chưa xong thì chưa thoát, cần hủy trong Editor trước.
- EditorViewModel placeholder vẫn ở MainViewModel.cs (ngoài phạm vi); template chuyển sang MediaEditorView, dùng MediaEditorViewModel được giữ theo shell.
- Logic không phụ thuộc WPF nằm cuối ResultActions.cs vì project Windows.Tests hiện đã link file này; không thêm/sửa csproj test hoặc package.

## Claude cần nối (chưa làm trong F2)

1. Sau khi có shell + IMediaToolsService thật: gọi MediaEditorGateway.For(shell).Configure với service thật và ISharingController thật. Mặc định luôn là FakeMediaToolsService ở trạng thái chưa kết nối, không tạo hoặc công bố file giả.
2. Tham số resolveSource: dùng MediaEditorSourceReader.Read (reader nhận IArtifactStore + Ffprobe của F1). Reader chỉ probe/đọc, không sửa metadata/nguồn; cung cấp codec/duration/resolution thật cho ImportedReference. Không cấp reader thì fallback đọc store và hiển thị rõ những thông tin chưa có.
3. acquirePreview: dùng MainIntegration.AcquirePreviewLease. Result đã tự đăng ký sharing/preview khi được tạo, nên composition thông thường không cần đăng ký hai lần.
4. Menu ⋯ File gần đây chưa sửa vì Library* bị cấm. Chủ phần Library thêm Nén / Cắt… rồi gọi MediaEditorGateway.Open(shell, artifactId); có thể truyền tab=1 và startUs/endUs. Gateway tự nạp nguồn, không dùng lại artifact màn Result.
5. Hợp nhất kết quả này vào Docs/PROJECT_STATE.md/NEXT_STEPS.md khi tích hợp. F2 không ghi các file ngoài danh sách cho phép, không tạo bản trạng thái ở root.

## File F2

- Views/Editor.xaml, MediaEditorView.xaml(.cs): màn thật thay khung, responsive qua ScrollViewer hiện có.
- ViewModels/MediaEditorViewModel.cs: state/requests/jobs/preview/output commands.
- ViewModels/ResultActions.cs: EditorTime, EditorOptions, EditorOutcome, EditorEstimateDebouncer, EditorJobSession (WPF-free).
- Services/MediaTools/FakeMediaToolsService.cs, MediaEditorGateway.cs, MediaEditorSourceReader.cs: disconnected fake, composition/navigation/output guard, adapter metadata.
- Views/Result.xaml + ViewModels/ResultViewModel.cs: hai nút và busy bridge.
- Views/PlayerPage.xaml(.cs), PlayerSurface.xaml(.cs), ViewModels/PlayerPlaybackViewModel.cs, Services/Player/VideoHostControl.cs: điểm vào/range/snapshot.
- Resources/Strings.vi.xaml: chỉ bổ sung khóa Editor*/Media*.
- tests/NeveMedia.Windows.Tests/EditorTests.cs: bốn bộ logic (53 ca).
- Services/MediaTools/Checks/: runner STA/render offline, project dùng framework assets sẵn có của PoC2; .gitignore loại .build/bin/obj.

## Kiểm chứng

Mọi lệnh dùng --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/. Không chạy nguyên bộ Windows/clipboard, không chạy ffmpeg/ffprobe thật, không quay hoặc GUI tương tác.

- dotnet build NeveMedia.sln: đạt, 0 lỗi / 0 cảnh báo.
- dotnet test tests/NeveMedia.Windows.Tests --filter FullyQualifiedName~EditorTimeTests: 18/18.
- dotnet test tests/NeveMedia.Windows.Tests --filter FullyQualifiedName~EditorRequestTests: 20/20.
- dotnet test tests/NeveMedia.Windows.Tests --filter FullyQualifiedName~EditorJobTests: 11/11.
- dotnet test tests/NeveMedia.Windows.Tests --filter FullyQualifiedName~EditorEstimateTests: 4/4.
- dotnet test src/Desktop/Services/MediaTools/Checks/Editor.Checks.csproj: 41 STA checks, 0 binding warning. Fake runner/sharing/player, input/output byte fixtures không phải video phát được. Kiểm tham số SnapshotAsync, không coi đó là bằng chứng PNG thật.
- dotnet test src/Desktop -p:RunDesktopChecks=true -p:RenderDesktopChecks=true: đạt 192 checks (bộ Desktop hiện có).
- Ảnh đã mở xem: src/Desktop/artifacts/07-editor-1000x760-tab{0,1,2}.png và 07-editor-820x620-tab{0,1,2}.png. Preview đen ở fake là có chủ ý, chưa có decoder/file video thật. Tab Cắt cửa sổ nhỏ dùng cuộn cho thông tin/kết quả phía dưới.
- Log: artifacts/Editor{Time,Request,Job,Estimate}Tests.log; editor-sta.log; editor-binding.log; ui-verification.log.

## Claude cần kiểm thật

- Nối service + reader rồi nén 10/20/25/50 MB và quality; kiểm byte, retry/target unmet, khả năng phát và nguồn/clipboard đang dùng không đổi.
- Cắt nhanh lệch keyframe/chính xác, H.265 MP4/MKV, preview/lease; kiểm số liệu imported file và đổi nguồn.
- I/O khi focus HWND/fullscreen, range trên seekbar, SnapshotAsync tạo PNG thật, Save dialog hủy/file đã tồn tại.
- Hủy giữa encode và đóng/thoát qua tray; output dở được F1 dọn, input không bị đụng; Copy/Save/Explorer với output mới.
- Bố cục/DPI, cuộn/keyboard/screen reader và preview native thật ở cả hai kích thước.

