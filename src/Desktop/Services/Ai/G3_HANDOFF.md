# G3 — UI phụ đề M3a

## Tích hợp do Claude thực hiện
- Không sửa `CompositionRoot.cs` trong G3. Khi chưa cấu hình, `SubtitleGateway.For(shell)` dùng dịch vụ unavailable, hiện **AI chưa kết nối**, không tự chọn Fake.
- Cấu hình `SubtitleGateway.Configure` với `ISubtitleService`, `IModelManager`, `IAiRuntimeProbe`, `ISharingController`, thư mục model. Hai callback tùy chọn: `resolveSource(artifactId)` trả metadata artifact; `resolveFile(path, durationUs)` đăng ký ImportedReference rồi đọc metadata video/âm thanh.
- Callback `resolveSource` phải đọc được cả nguồn và artifact Subtitle SRT/VTT/TXT, không chỉ video. Có thể lấy metadata từ store và dùng `MediaEditorGateway.Map`. Không bắt output SRT đi qua bộ lọc chỉ nhận video.
- Từ File gần đây / Kết quả, gọi `SubtitleGateway.For(shell).Open(artifactId)`. Đường dẫn từ Player được đăng ký qua `ResolvePath`; màn 06 hỗ trợ chọn file và kéo thả một file.
- Panel Player dùng cùng job UI với màn 06, hủy khi đổi clip, giữ lựa chọn ngôn ngữ/model/định dạng. Nạp các SRT do dịch vụ trả về qua `AddSubtitle` (`sub-add`), giữ selector track B3 và trạng thái phát/tạm dừng. Chỉ có track gốc/dịch/hai dòng khi backend cung cấp file tương ứng; không tự bịa bản dịch hoặc ghi file không có artifact.
- `OpenModels` chọn đúng tab Model & Tài nguyên, kể cả khi Settings chưa được tạo. Tải chỉ bắt đầu do người dùng bấm; xóa có xác nhận; backend tiếp tục chịu trách nhiệm verify/checksum, quota và từ chối model đang dùng.
- Trước mọi thao tác chia sẻ, kiểm lại artifact mới: khác ID/path nguồn, Kind Subtitle, ParentId nguồn, ManagedTemporary, Ready/Verified, giữ >=24h, path/bytes đúng file thực.
- Live, soft subtitles và burn-in vô hiệu, ghi rõ M3b. Không đưa job AI vào `MainViewModel.IsBusy`; quay/phát tiếp tục độc lập.

## Kiểm tra tái lập (Debug, không restore)
- `dotnet build src/Desktop --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/`
- `dotnet test tests/NeveMedia.Windows.Tests --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/ --filter FullyQualifiedName~Subtitle` — 4 lớp, 46 test; nạp assembly Desktop đã build để không sửa csproj test ngoài phạm vi G3.
- `dotnet test src/Desktop/Services/Ai/Checks/Subtitle.Checks.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/` — kiểm tra tích hợp Fake + render WPF offscreen, không mpv/GPU/capture/ffmpeg thật; báo cáo `src/Desktop/artifacts/subtitle-sta.log`, `subtitle-binding.log` và 4 PNG.
- `dotnet test src/Desktop --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/ -p:RunDesktopChecks=true -p:RenderDesktopChecks=true` — bộ Desktop hiện có; không tự đăng ký G3 vào CompositionRoot.
- Python venv chạy được `--version`: Python 3.12.4. Không tải model, pip install hoặc nâng av.

## Claude cần kiểm thật
- Nối G2 qua gateway; đăng ký file âm thanh/video, probe thời lượng/độ phân giải; điều hướng từ Recent/Result; runtime thiếu, CUDA/OOM và fallback.
- Model download/hủy/xóa khi worker dùng model; quota/dung lượng thật; license; không tải âm thầm.
- AI trên dữ liệu en/zh thật, tên riêng/số; mpv sub-add sau file-loaded, đổi track, đổi clip/hủy giữa chừng; clipboard/SaveAs/Explorer và DPI/resize bằng GUI thật.
- Cập nhật bộ Docs trạng thái chính sau tích hợp; G3 giữ phạm vi ghi file do người dùng phân công.
