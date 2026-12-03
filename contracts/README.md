# Recorder worker / control pipe v1 — A2

Nguồn sự thật: đặc tả v1.1, mục 7, 8.1–8.2, 11.3, 12.3–12.4 và ADR-1 trong `../Docs/DECISIONS.md`.
Schema: [`recorder-control-v1.schema.json`](recorder-control-v1.schema.json).
Mã hợp đồng trong `Recorder/*.cs` được link vào hai project; không cần package hay restore mới.

## Framing và tương thích

- Named pipe duplex, byte mode, một JSON object UTF-8 mỗi dòng, kết thúc LF; không BOM.
- Tối đa **262144 byte trước LF**, kể cả khoảng trắng/CR nếu có. Kiểm giới hạn trước khi parse; EOF giữa dòng, UTF-8 lỗi và key JSON trùng đều bị từ chối.
- Envelope bắt buộc: `protocolVersion: 1`, `messageId`, `correlationId`, `sessionId`, `sequence`, `type`, `payload` (object).
- ID là UUID dạng D hoặc chuỗi ULID; thời gian media và diagnostics là microsecond nguyên; kích thước là byte nguyên.
- Mỗi chiều có sequence tăng độc lập, bắt đầu 1 sau handshake; ID message không thay thế sequence.
- Event trả lời dùng `correlationId = command.messageId`. Progress tự phát dùng `correlationId = sessionId`.
- Unknown command trả `JobFailed` với `code: UnknownCommand, terminal: false`; bản quay tiếp tục.
- Unknown event có envelope hợp lệ được host bỏ qua; event đã biết phải đúng schema. Version không tương thích, schema sai, session sai hoặc sequence lùi làm đóng phiên và host báo Failed.
- `RecorderSchema` kiểm offline đúng vocabulary dùng trong schema này (`$ref`, `if/then`, `anyOf/allOf`, object, enum/const, pattern và giới hạn số). Không phải engine JSON Schema tổng quát; khi thêm keyword phải mở rộng validator và test cùng lúc.

## Handshake và quyền pipe

1. Host tạo tên ngẫu nhiên `NeveMedia.Recorder.<guid>` và token ngẫu nhiên 32 byte (64 ký tự hex).
2. ACL bảo vệ, không kế thừa, chỉ cấp FullControl cho SID user hiện tại; chỉ một server instance (`FirstPipeInstance`).
3. Host chạy **đúng process con** bằng `ProcessStartInfo.ArgumentList`: `--pipe <name> --token <token>`; không dùng shell, không ghép command string.
4. Worker gửi `Hello {token}`, sequence 0, sessionId UUID rỗng. Host kiểm token constant-time rồi gửi `Hello` xác nhận, sessionId thật, sequence 0, correlationId bằng messageId Hello của worker.
5. Worker kiểm token/correlation, gửi `WorkerReady`, sequence 1, correlationId bằng messageId Hello của host. Chỉ sau bước này host mới gửi command.

Không ghi token vào log. Worker dùng event loop trên thread đã khởi tạo WinRT/MTA và bật per-monitor DPI awareness trước khi probe/capture.

## Commands

| Type | Payload / kết quả |
| --- | --- |
| `StartCapture` | `sessionDirectory`, `partialPath`, `outputPath`, `artifactId`, `source`, `audio`; tùy chọn `preset`, `customProfile`, `includeCursor`, `includeClickEffect`, `camera`. Trả `CaptureStarted`. |
| `PauseCapture` | `{}` → `CapturePaused`; pause loại khoảng dừng khỏi clock monotonic và timeline native. |
| `ResumeCapture` | `{}` → `CaptureResumed`. |
| `StopCapture` | `{}` → `ArtifactFinalizing`, `Progress`, `CaptureStopped`, Warning nếu có, `ArtifactReady`. |
| `CancelJob` | `{}` → `CaptureStopped` với state `Cancelled`; ngắt finalize/remux đang chờ, flush native có deadline, giữ recovery. Khi đã Ready, trả lại ArtifactReady. |
| `ProbeSources` | `{}` → `WorkerReady` kèm `sources.monitors/windows/systemDevices/microphoneDevices/cameraDevices`; cùng session, không bắt đầu quay. |

Nguồn: `kind: monitor/window/region`. Monitor/region cần `monitorDeviceName` từ ProbeSources; window cần `windowHandle` nguyên dương. Region `{x,y,width,height}` dùng **pixel vật lý trên desktop**, cho phép origin âm; phải nằm trọn trong monitor đã chọn. Worker chuyển sang tọa độ crop tương đối của monitor; không quay vùng xuyên monitor.

Camera (đợt 4): `camera` có thể thiếu/null (tắt) hoặc `{enabled, deviceId, corner, size}`. Bật cần ID từ `cameraDevices: [{deviceId, friendlyName}]`;
`corner`: `topLeft/topRight/bottomLeft/bottomRight` (mặc định bottomRight), `size`: `small/medium/large` (mặc định medium).
Thiết bị mất/lỗi dựng hoặc khởi động được SRL báo/quá 8s → thử màn hình một lần và phát `Warning(CameraUnavailable)` sau Start; hủy không thử lại.
Retry chỉ trước CaptureStarted: dispose attempt lỗi, tua/xóa nội dung stream `.partial` do chính worker vừa CreateNew; không ghi đè artifact sẵn có.
Không phát hiện mất hình giữa lúc quay hoặc lỗi native SRL không báo; không track/preview camera riêng. Xem thiết kế mục 2.7.

Âm thanh: `mode: off/system/microphone/systemAndMicrophone/application/applicationAndMicrophone`; tùy chọn `systemDeviceId`, `microphoneDeviceId` lấy từ ProbeSources. Hai mode ứng dụng bắt buộc `processId` nguyên dương (Int32). Không chỉ định device ID thì chọn thiết bị mặc định lúc Start; ID không tồn tại làm lỗi, không âm thầm đổi sang thiết bị khác. Meter native dùng sự kiện tùy chọn `AudioMeter` bên dưới; `audioPeak` cũ vẫn null.

## AudioMeter / AudioGap (đợt 5, dw/meter)

- Reflection trên DLL x64 **7.0.1** đã cài xác nhận `Recorder.OnAudioPacketRecorded`, `AudioDataRecordedEventArgs.AudioData`, `AudioPacketData.Sources`, `AudioPacketSource.Id/Gain/Data`; không có event mức âm lượng riêng hay event lỗi/discontinuity từng nguồn. `RecordableAudioCaptureDevice` kế thừa `CaptureAudioSource`.
- Nguồn cùng phiên bản: [AudioManager.cpp v7.0.1](https://github.com/sskodje/ScreenRecorderLib/blob/v7.0.1/ScreenRecorderLibNative/AudioManager.cpp) (`MixAudioSamples`, `GrabAudioSamples`, `PadAudio`) và [Recorder.cpp v7.0.1](https://github.com/sskodje/ScreenRecorderLib/blob/v7.0.1/ScreenRecorderLib/Recorder.cpp) (`AudioDataChanged`). `Gain` là peak amplitude do native tính trên PCM16 từng nguồn, sau source volume/silence threshold của SRL; không phải RMS hay độ lớn âm học. Gain vẫn được cung cấp khi `IsAudioPacketPreviewEnabled=false`: không copy buffer PCM, không thu thêm bằng NAudio, không file audio riêng/dependency mới.
- `WorkerReady.audioMeterAvailable=true` cho biết backend hỗ trợ telemetry; UI chỉ bật meter sau khi nhận giá trị thực. `AudioMeter {systemPeak: number|null, microphonePeak: number|null}` có schema riêng, peak clamp 0..1. `systemPeak` là nguồn process khi dùng mode ứng dụng. Map bằng `AudioSourceBase.ID` của chính nguồn được thêm vào recorder, không theo thứ tự callback, không tách giả từ master peak.
- Native callback chỉ gộp max vào hai ô dưới lock ngắn, không ghi pipe/chờ UI. Vòng report gửi tối đa 1 meter/100 ms, chỉ trong `Recording`; Progress vẫn khoảng 500 ms. Một writer được await, không queue telemetry; pipe chậm thì peak tiếp tục được gộp. UI cũng chỉ giữ một bản cập nhật đang chờ dispatcher. Pause/finalize/cancel/dispose xóa peak; resume chờ mẫu mới. `off` không phát meter. Event mới tương thích v1: host cũ bỏ qua event lạ; không thêm trường vào snapshot cũ.
- Peak 0 là silence đo được; null là nguồn không bật/không có giá trị trong kỳ gộp. UI thanh 0..100 tuyến tính và nhãn `20*log10(peak)` dBFS; peak 0 hiện `−∞`, null hiện `—`. Meter chỉ phục vụ quan sát, không can thiệp thu/volume.
- **Định nghĩa AudioGap yêu cầu:** đoạn trong thời gian đang quay mà có bằng chứng nguồn thu mất thiết bị/luồng, discontinuity hoặc underrun; `sourceId` là nguồn lỗi, `startUs`/`durationUs` theo media clock không gồm pause, `reason` mô tả bằng chứng. Im lặng, gain=0, thiếu packet/nhảy timestamp đơn lẻ không phải bằng chứng gap. Không áp ngưỡng N ms suy đoán khi chưa có heartbeat đáng tin cậy.
- **DỪNG phát hiện AudioGap native:** managed API 7.0.1 không lộ QPC/PTS, số mẫu gốc, `PaddedBytes`, trạng thái WASAPI/discontinuity hoặc lỗi riêng nguồn; native có thể pad zeros khi thiếu dữ liệu, trong khi loopback im lặng cũng có thể không có mẫu. Poll endpoint hoặc mở NAudio song song không chứng minh luồng SRL đang thu bị đứt/underrun. Không phát gap từ meter hay timeout callback. Cần sửa/đổi backend để cung cấp tín hiệu nguồn gốc trước khi triển khai detector; chưa nghiệm thu phần này.
- Đường nhận `AudioGap` hiện có đã nối tới cảnh báo vàng qua `RecordingController.Notice`/`PlatformNotice`, không biến thành `Failed`, không pause/stop video. Test gửi sự kiện giả chỉ xác nhận đường hiển thị/cách ly trạng thái, không chứng minh native phát hiện gap.
- Sandbox không có thiết bị audio/capture thật. Cần kiểm ngoài sandbox: system/mic/cả hai/process+mic, chọn endpoint khác mặc định, tiếng lớn/nhỏ/im lặng, peak/dB và pause/resume/stop/cancel, UI vùng/cửa sổ nổi; đo CPU và độ trễ pipe khi quay dài. Rút thiết bị/đứt luồng/underrun vẫn là phần detector đã dừng, không được báo là hoàn thành.

## F3 — REC-07 / REC-09 (2026-11-27)

- Tương thích lệnh cũ: thiếu `includeClickEffect` → `false`, thiếu `includeCursor` → `true`; bốn audio mode cũ không cần `processId`. Version vẫn là 1, các trường mới là tùy chọn. Schema kiểm kiểu Boolean và Int32 dương, bắt buộc PID chỉ cho mode ứng dụng; không bỏ qua trường lạ. `default` trong schema chỉ là annotation; C# constructor áp dụng giá trị mặc định.
- Desktop `RecordingRequest` chỉ nối thêm `ClickEffect = true`, `ApplicationAudio = false`, `ProcessId = null` ở cuối. Công tắc **Hiệu ứng click chuột** mặc định Bật theo mockup 02; tắt con trỏ thì vô hiệu công tắc và mapper/worker cùng chặn hiệu ứng. Giữ lựa chọn click để bật lại khi bật con trỏ.
- ScreenRecorderLib 7.0.1: `MouseOptions.IsMouseClicksDetected`, polling; click trái `#FFD54F`, phải `#64B5F6`, bán kính 18 px, thời lượng 250 ms. API kiểm bằng `poc/PoC1-Capture/out/api-final.txt` và XML docs trong package đã cài. Polling có thể bỏ sót click tạo bằng phần mềm. WGC upstream có xử lý vị trí click cho cửa sổ/màn hình ([WindowsGraphicsCapture.cpp](https://github.com/sskodje/ScreenRecorderLib/blob/master/ScreenRecorderLibNative/WindowsGraphicsCapture.cpp)); chưa có bằng chứng capture thật của binary hiện tại, đặc biệt cửa sổ/crop/DPI.
- Nâng cao có mode **Ứng dụng** và **Ứng dụng + microphone**, danh sách lấy từ `ProbeSources.windows` (HWND/PID/title), gom theo PID và loại PID của Desktop. Đây là cây tiến trình, trình duyệt có thể gồm mọi tab; không chọn riêng một tab. Nút Làm mới nguồn tải lại danh sách, PID đang chọn biến mất thì giữ mode và báo cần chọn lại; không tự chọn ứng dụng khác hay thu toàn hệ thống.
- UI và worker kiểm Windows build bằng `Environment.OSVersion.Version.Build`, ngưỡng **20348** theo [Microsoft Application Loopback](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/). ComboBox mode chỉ bật khi build đủ và có ứng dụng; khi vô hiệu có tooltip lý do. Nếu đang chọn ứng dụng mà danh sách hết, nút **Dùng công tắc hệ thống / microphone** cho phép người dùng chủ động trở về mode thường.
- `ApplicationAudio` quyết định nguồn thực tại mapper: thêm duy nhất `ProcessAudioSource(processId)`, thêm microphone chỉ cho `applicationAndMicrophone`; không thêm loopback toàn hệ thống. `SystemAudio` của request Desktop vẫn đánh dấu có loopback để bộ reservation hiện hữu tính đủ bitrate audio; không có nghĩa thu toàn hệ thống khi `ApplicationAudio = true`. Các công tắc âm thanh phản ánh mode đang dùng và bị khóa trong mode ứng dụng.
- Trước mọi tài nguyên native/file output, worker kiểm PID còn sống/có thể truy cập; báo `ApplicationProcessUnavailable` hoặc `ApplicationAudioUnsupported`, không fallback. Lỗi Start từ backend kết thúc session (`Failed`) thay vì mắc ở `Starting`; host nhận đúng code/message. Nếu ứng dụng thoát ngay sau preflight, lỗi native vẫn được báo qua đường lỗi capture hiện hữu; không tự đổi nguồn.
- Test mới dùng production mapper, protocol/schema, inventory và preflight được link vào project Recorder.Tests; fake backend/pipe kiểm lỗi qua IPC. Không nạp recorder native, chạy FFmpeg, chạm clipboard thật hoặc giả lập kết quả capture thành công.
- **Claude cần kiểm thật:** click trái/phải bật/tắt, tắt con trỏ, màn hình/cửa sổ/vùng, crop + scale + DPI 100/150/200%, pause/resume; process-only chỉ chứa ứng dụng được chọn, mode +mic chứa đúng hai nguồn, hai ứng dụng phát tiếng cùng lúc, trình duyệt nhiều tab/tiến trình con, đóng ứng dụng trước Start/giữa capture, build thấp và lỗi process loopback. Kiểm video/audio đầu-cuối và A/V drift; chưa coi REC-07/09 được nghiệm thu native.
- Docs trạng thái/ACCEPTANCE thuộc phạm vi orchestrator; F3 không sửa chúng, không sửa hợp đồng `src/Application/Media/MediaToolsContracts.cs`, solution hoặc NuGet.
- Xác minh F3: `dotnet build NeveMedia.sln` đạt 0 lỗi/0 cảnh báo; `dotnet test tests/NeveMedia.Recorder.Tests` đạt **86/86**, gồm **40 ca mới**; `dotnet test tests/NeveMedia.Tests --filter Recording` đạt **34/34**; `dotnet test src/Desktop -p:RunDesktopChecks=true` đạt **99/99** STA logic checks. Mọi lệnh đều dùng `--no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/`, không skip test. Hai lượt build đầu gặp file F2 đang viết (`MediaEditorView.xaml.cs` thiếu generated members); lượt cuối solution và Desktop checks đều đạt sau khi file F2 hoàn tất, F3 không sửa các file đó. Không chạy bộ Windows.Tests/clipboard thật, render checks hoặc capture thật.

| Preset ID | Khung tối đa | FPS | Video bit/s | Audio bit/s | Byte/phút, có audio |
| --- | --- | ---: | ---: | ---: | ---: |
| `verySmall` | 854×480 | 15 | 500000 | 64000 | 4230000 |
| `quickSend` (mặc định) | 1280×720 | 30 | 1000000 | 64000 | 7980000 |
| `readableText` | 1920×1080 | 15 | 1600000 | 64000 | 12480000 |
| `motion` | 1920×1080 | 30 | 3000000 | 96000 | 23220000 |

Khung giữ tỷ lệ, không upscale, làm tròn xuống số chẵn. `customProfile` thay toàn bộ profile, không suy đoán từ tên preset. Ước tính không gồm overhead; tắt audio loại bitrate audio khỏi ước tính.

## Events và vòng đời

`WorkerReady`, `CaptureStarted`, `CapturePaused`, `CaptureResumed`, `CaptureStopped`, `ArtifactFinalizing`, `ArtifactReady`, `Progress`, `Warning`, `AudioMeter`, `AudioGap`, `JobFailed` đều có schema payload riêng.

- Snapshot: `state`, `durationUs`, `audioPeak` nullable, `finalize` nullable. Duration đang quay là ước tính monotonic không gồm pause; ArtifactReady dùng duration đã probe từ file.
- ArtifactReady: `artifactId`, `path`, `durationUs`, `sizeBytes`, `fragmented`. Chỉ phát sau khi file mở đọc được và metadata MP4 hợp lệ.
- JobFailed: `code`, `message`, `recoveryPath`, `terminal`. Lỗi command không hợp lệ là nonterminal; native failure/timeout/disconnect/worker exit là terminal.
- Một worker/host cho một session. Host không khởi động lại worker tự động trên cùng path; recovery thuộc tầng quản lý artifact/storage.
- Command cùng messageId + cùng type/payload chỉ thực hiện một lần, replay reply; dùng cùng ID cho payload khác trả MessageIdConflict và không có tác dụng phụ. Replay dùng sequence/event messageId mới. Giới hạn 4096 ID/session, 64 command chờ ở worker.
- Pause/Resume đã ở trạng thái đích là no-op có reply. Stop với ID mới khi đã Ready trả artifact cũ; host cũng dùng chung một finalize task cho mọi StopAsync đồng thời. CancellationToken của caller chỉ hủy việc chờ; muốn hủy job phải gọi CancelAsync.
- Connect timeout mặc định 15s; command host 30s; native command worker 25s; finalize worker 120s, host 130s; flush khi hủy/disconnect tối đa 15s. Timeout/kết nối chết → Failed, giữ `.partial` và mọi candidate đã tạo.
- Host event stream là queue có giới hạn 256, DropOldest, dành cho một consumer điều phối; subscriber chậm có thể mất Progress cũ. Snapshot và task reply giữ kết quả hiện tại độc lập queue. Gọi DisposeAsync khi session kết thúc để đóng pipe/process.

## Ghi file và finalize

- Host tạo session directory trước, cấp đúng hai path mới nằm trực tiếp trong directory: `.partial` và `.mp4`; worker từ chối path qua reparse point và file đã tồn tại.
- SRL ghi **fMP4 luôn bật**, H.264 Main, CFR, CBR theo bitrate profile, hardware encoding nếu có; không tuyên bố encoder thực tế là NVENC. CBR được chọn để giữ bitrate danh nghĩa của preset với API SRL hiện có.
- Ghi qua FileStream `CreateNew`; RecorderMode.Video chỉ định container MP4, không suy từ đuôi `.partial`. Không bật snapshot/native file log. Cursor theo request, `IsBorderRequired=false` cho WGC.
- Audio bitrate SRL dùng byte/s; enum không đặt tên 64 kbps, adapter truyền `(AudioBitrate)8000`. Nguồn upstream cho thấy giá trị enum được chuyển thẳng thành audio bitrate native: [Options.h](https://github.com/sskodje/ScreenRecorderLib/blob/master/ScreenRecorderLib/Options.h), [Recorder.cpp](https://github.com/sskodje/ScreenRecorderLib/blob/master/ScreenRecorderLib/Recorder.cpp). Cần Claude kiểm codec/bitrate thực trên máy.
- Stop chỉ gọi native Stop một lần, chờ complete, Dispose recorder rồi flush/đóng stream. FFmpeg trong PATH được gọi `-n -c copy -movflags +faststart -f mp4` vào output host cấp; không encode lại.
- Thiếu FFmpeg: copy nguyên fMP4 sang output `.mp4` mới và phát Warning. Giữ nguyên `.partial` cả khi thành công để tầng storage quyết định cleanup có lease.
- Có ffprobe thì probe duration/video stream; luôn kiểm BMFF metadata/byte size bằng parser có giới hạn bộ nhớ. Không có ffprobe thì dùng duration từ mdhd/tfdt/tfhd/trun. Parser này chỉ phục vụ MP4/fMP4, không thay decoder. Tool tồn tại nhưng chạy lỗi → JobFailed, không xuất Ready giả.
- Không xóa file media; không ghi đè artifact; không có AI, clipboard hoặc UI trong pipeline này.

## Diagnostics finalize (delta A2)

Progress có `finalize: {stage, elapsedUs, totalElapsedUs, completed, succeeded}`. Khi một bước đang chờ, Progress định kỳ 500ms báo elapsed; các bước hoàn tất được drain trước ArtifactReady. Mỗi bước hoàn tất cũng ghi một dòng JSON `FinalizeTiming` ra stderr, không tạo thêm file ngoài path được cấp.

Các stage: `nativeStopCall`, `nativeFinishing` (từ callback Finishing đến Complete), `nativeFinalize` (Stop + chờ Complete), `nativeDispose`, `fileFlush`, `inputProbe`, `remuxFaststart` hoặc `copyFragmented`, `outputProbe`, `ffprobe` nếu có, `openArtifact`, `totalFinalize`. Các bước nativeStopCall/nativeFinishing nằm trong nativeFinalize, **không cộng chúng lần nữa**. Deadline không bị reset bởi Progress. Không khẳng định đã giảm độ trễ native 8–12s khi chưa chạy ngoài sandbox.

## Bàn giao và kiểm chứng

- Mã A2 triển khai đủ brief 1–4; không đổi solution, Desktop/Domain/Application/Storage hoặc PoC. Bộ Docs trạng thái chính vẫn do orchestrator cập nhật vì ngoài phạm vi A2.
- Worker executable debug: `src/Recorder.Worker/bin/x64/Debug/net10.0-windows/win-x64/NeveMedia.Recorder.Worker.exe`.
- Build offline: `dotnet build src/Recorder.Worker --no-restore`; `dotnet build src/Infrastructure.Media --no-restore`.
- Test offline: `dotnet test tests/NeveMedia.Recorder.Tests --no-restore`. Sandbox cần `-p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/` để trỏ cache đã restore; không thêm package.
- Kiểm chứng A2 ngày 2026-11-26: hai project build thành công, 0 warning/0 error; **46/46 test pass**, 0 skipped. Test SDK in cảnh báo môi trường `VSTEST_ARTIFACTS_DIRECTORY` ở cuối run, không làm fail test.
- Test dùng in-process fake pipe/backend và BMFF fixture metadata, không chứng minh capture/decode/native audio. Capture thật chưa chạy trong sandbox.
- Claude kiểm ngoài sandbox: cả 3 nguồn (monitor phụ có origin âm, window, region), 4 preset, nguồn nhỏ không upscale, bốn audio mode và thiết bị cụ thể; cursor/border; pause/resume; Stop lặp, Cancel; kill worker khi đang quay và recovery. Kiểm H.264/AAC, 64 kbps, thời lượng loại pause, fMP4 → MP4 faststart, đầu/cuối giải mã được; đối chiếu từng stage finalize và native Finishing trên clip 10s.
