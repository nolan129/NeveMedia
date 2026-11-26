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
| `StartCapture` | `sessionDirectory`, `partialPath`, `outputPath`, `artifactId`, `source`, `audio`; tùy chọn `preset`, `customProfile`, `includeCursor`. Trả `CaptureStarted`. |
| `PauseCapture` | `{}` → `CapturePaused`; pause loại khoảng dừng khỏi clock monotonic và timeline native. |
| `ResumeCapture` | `{}` → `CaptureResumed`. |
| `StopCapture` | `{}` → `ArtifactFinalizing`, `Progress`, `CaptureStopped`, Warning nếu có, `ArtifactReady`. |
| `CancelJob` | `{}` → `CaptureStopped` với state `Cancelled`; ngắt finalize/remux đang chờ, flush native có deadline, giữ recovery. Khi đã Ready, trả lại ArtifactReady. |
| `ProbeSources` | `{}` → `WorkerReady` kèm `sources.monitors/windows/systemDevices/microphoneDevices`; cùng session, không bắt đầu quay. |

Nguồn: `kind: monitor/window/region`. Monitor/region cần `monitorDeviceName` từ ProbeSources; window cần `windowHandle` nguyên dương. Region `{x,y,width,height}` dùng **pixel vật lý trên desktop**, cho phép origin âm; phải nằm trọn trong monitor đã chọn. Worker chuyển sang tọa độ crop tương đối của monitor; không quay vùng xuyên monitor.

Âm thanh: `mode: off/system/microphone/systemAndMicrophone`; tùy chọn `systemDeviceId`, `microphoneDeviceId` lấy từ ProbeSources. Không chỉ định ID thì chọn thiết bị mặc định lúc Start; ID không tồn tại làm lỗi, không âm thầm đổi sang thiết bị khác. Meter chưa cung cấp: `audioMeterAvailable: false`, `audioPeak: null`. `AudioGap` có schema cho sourceId/startUs/durationUs/reason; A2 chưa suy đoán gap từ callback PCM không có PTS.

| Preset ID | Khung tối đa | FPS | Video bit/s | Audio bit/s | Byte/phút, có audio |
| --- | --- | ---: | ---: | ---: | ---: |
| `verySmall` | 854×480 | 15 | 500000 | 64000 | 4230000 |
| `quickSend` (mặc định) | 1280×720 | 30 | 1000000 | 64000 | 7980000 |
| `readableText` | 1920×1080 | 15 | 1600000 | 64000 | 12480000 |
| `motion` | 1920×1080 | 30 | 3000000 | 96000 | 23220000 |

Khung giữ tỷ lệ, không upscale, làm tròn xuống số chẵn. `customProfile` thay toàn bộ profile, không suy đoán từ tên preset. Ước tính không gồm overhead; tắt audio loại bitrate audio khỏi ước tính.

## Events và vòng đời

`WorkerReady`, `CaptureStarted`, `CapturePaused`, `CaptureResumed`, `CaptureStopped`, `ArtifactFinalizing`, `ArtifactReady`, `Progress`, `Warning`, `AudioGap`, `JobFailed` đều có schema payload riêng.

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
- Test offline: `dotnet test tests/NeveMedia.Recorder.Tests --no-restore`. Sandbox cần `-p:NuGetPackageRoot=C:/Users/sonnt/.nuget/packages/` để trỏ cache đã restore; không thêm package.
- Kiểm chứng A2 ngày 2026-11-26: hai project build thành công, 0 warning/0 error; **46/46 test pass**, 0 skipped. Test SDK in cảnh báo môi trường `VSTEST_ARTIFACTS_DIRECTORY` ở cuối run, không làm fail test.
- Test dùng in-process fake pipe/backend và BMFF fixture metadata, không chứng minh capture/decode/native audio. Capture thật chưa chạy trong sandbox.
- Claude kiểm ngoài sandbox: cả 3 nguồn (monitor phụ có origin âm, window, region), 4 preset, nguồn nhỏ không upscale, bốn audio mode và thiết bị cụ thể; cursor/border; pause/resume; Stop lặp, Cancel; kill worker khi đang quay và recovery. Kiểm H.264/AAC, 64 kbps, thời lượng loại pause, fMP4 → MP4 faststart, đầu/cuối giải mã được; đối chiếu từng stage finalize và native Finishing trên clip 10s.
