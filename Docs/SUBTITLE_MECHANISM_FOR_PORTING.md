# Cơ chế tạo, dịch và chỉnh sửa phụ đề của NeveMedia — tài liệu bàn giao để port sang dự án khác

> Dành cho agent/kỹ sư xây dựng tính năng phụ đề trong một ứng dụng khác. Mô tả **cách NeveMedia đang làm** (phiên bản 1.0.7, 2026-12-10),
> kèm số liệu cụ thể và vị trí mã nguồn để đối chiếu. Mã nguồn gốc: <https://github.com/nolan129/NeveMedia> (MIT).
> Mọi đường dẫn bên dưới tính từ gốc repo. Mọi thời gian là **micro giây (µs) trên trục thời gian của media nguồn** (`long`).
>
> **Cách dùng:** đọc mục 1–2 để nắm kiến trúc, mục 13 để chọn lộ trình port, mục 14 để tránh các bẫy đã gặp. Các hằng số ở mục 12 là
> giá trị đang chạy ổn định, đừng tự đổi nếu chưa đo lại.
>
> **Độ tin cậy:** số liệu và đường dẫn trong tài liệu được đối chiếu với mã nguồn. Phần chất lượng nhận dạng/dịch thực tế (độ chính xác
> tiếng thật, độ trễ GPU, VRAM đỉnh) **chưa được nghiệm thu đầy đủ** trong NeveMedia; xem mục 15.

---

## 1. Tổng quan và các quyết định thiết kế cốt lõi

Tính năng gồm 4 phần: (a) tạo phụ đề từ file video/audio, (b) dịch phụ đề, (c) phụ đề trực tiếp (live) từ âm thanh hệ thống/ứng dụng/micro,
(d) chỉnh sửa và xuất (SRT/VTT/TXT, hoặc gắn vào video mềm/cứng). Toàn bộ suy luận AI chạy **cục bộ**; chỉ dịch đám mây (tùy chọn) và tải model
mới dùng mạng.

```
┌────────────────────────── App chính (C#/.NET, WPF) ──────────────────────────┐
│  UI ── SubtitleSession / CueEditor / Live overlay                            │
│        │                                                                      │
│  SubtitleService (job file) ─┐   LiveSubtitleService (live) ─┐   ModelManager │
│        │                     │            │                  │       │        │
│        └────── AiWorkerHost (1 worker, hàng đợi lệnh, handshake, timeout) ────┘
│                   │ control pipe (NDJSON)         │ audio pipe (MTA1 nhị phân, chỉ live)
└───────────────────┼───────────────────────────────┼──────────────────────────┘
                    ▼                               ▼
        ┌──── Python venv: `python -m neve_ai` ────────────────────────────┐
        │  tiến trình điều khiển (protocol.py, không nạp model)             │
        │      └─ tiến trình "model" con (spawn): faster-whisper, NLLB/Qwen │
        │         (CTranslate2), PyAV, Silero VAD, onnxruntime              │
        └───────────────────────────────────────────────────────────────────┘
        Dịch đám mây (Google NMT / Gemini): chạy trong host C#, không qua worker.
```

Quyết định thiết kế quan trọng (mỗi cái đều có lý do trong mã):

1. **Worker Python tách tiến trình**, host nói chuyện qua *named pipe* Windows (NDJSON). Worker không mở cổng mạng, host tạo pipe với ACL chỉ
   người dùng hiện tại (`CurrentUserOnly | FirstPipeInstance`), có token ngẫu nhiên 32 byte.
2. **Tiến trình điều khiển ≠ tiến trình model.** Suy luận native (CTranslate2/ONNX) không ngắt được từ Python, nên *hủy = giết tiến trình model con*
   (đồng thời giải phóng VRAM). Điều khiển luôn phản hồi được `CancelJob`/`Shutdown`. Hệ quả: sau hủy model bị gỡ, phải `LoadModels` lại.
3. **Windows Job Object (`KILL_ON_JOB_CLOSE`)** bọc cả cây tiến trình Python, nên host chết thì engine con cũng chết (`src/Infrastructure.Ai/AiProcessJob.cs`).
4. **Một worker, một phiên độc quyền tại một thời điểm**: file job, live, dịch văn bản và xác minh model loại trừ nhau (`AiActivityGate`).
5. **Dữ liệu từ model luôn là dữ liệu, không phải lệnh**; worker không ghi transcript ra đĩa/log; lỗi chỉ trả mã đã lọc.
6. **Kết quả là artifact bất biến, ghi nguyên tử**: sửa phụ đề luôn tạo bản mới, không ghi đè bản cũ.
7. **ASR luôn `transcribe`, không bao giờ dùng `translate` của Whisper.** Dịch là bước riêng, engine riêng (NLLB/Qwen/đám mây).
8. **Không bịa**: dịch lỗi thì để `translatedText=null` + trạng thái `translationPending`, tuyệt đối không điền chữ đoán.

---

## 2. Bản đồ mã nguồn (nơi đọc khi cần chi tiết)

| Mảng | Vị trí chính |
| --- | --- |
| Hợp đồng worker (đọc đầu tiên) | `contracts/Ai/README.md`, `workers/ai/README.md` |
| Kiểu dữ liệu hợp đồng (C#) | `src/Application/Ai/AiContracts.cs`, `LiveContracts.cs`, `TranslationContracts.cs`, `AiRuntimeHealth.cs` |
| Worker Python | `workers/ai/neve_ai/` — `protocol.py`, `asr.py`, `job.py`, `models.py`, `mt.py`, `glossary.py`, `cuemerge.py`, `live.py`, `runtime.py`, `warmup.py`, `text.py`, `errors.py` |
| Host: khởi chạy/pipe/giao thức | `src/Infrastructure.Ai/AiWorkerHost.cs`, `AiProtocol.cs`, `AiProcessJob.cs`, `AiRuntimeLocator.cs` |
| Host: model | `src/Infrastructure.Ai/ModelManager.cs`, `ModelManifest.cs`, `model-manifest.json` |
| Host: tạo phụ đề file | `src/Infrastructure.Ai/SubtitleService.cs`, `TextTranslationService.cs`, `BatchAiAdmission.cs` |
| Cổng độc quyền | `src/Infrastructure.Ai/Live/AiActivityGate.cs` |
| Live (host) | `src/Infrastructure.Ai/Live/` (`LiveSubtitleService`, `MtaWriter`, `LiveAudioPipe`, `LivePcmMixer`, `LiveAudioCaptureRouter`, `ProcessLoopbackSource`) |
| Bắt âm thanh | `src/Infrastructure.Windows/Audio/` (`WasapiLiveAudioCapture`, `PcmNormalizer`), `src/Desktop/Services/Ai/LiveAudioDevices.cs` |
| Dịch đám mây + thuật ngữ (host) | `src/Infrastructure.Ai/Translation/` (`CloudTranslationClient`, `GoogleNmtTranslator`, `GeminiTranslator`, `CloudGlossary`, `GlossaryStore`, `WorkerGlossary`, `TranslationUsageMeter`) |
| Lưu khóa API | `src/Infrastructure.Windows/Translation/DpapiTranslationKeyStore.cs` |
| Timeline/chỉnh sửa/xuất | `src/Application/Ai/SubtitleTimeline.cs`, `SubtitleExporter.cs`, `ISubtitleEditService.cs`, `Glossary.cs`, `GlossaryCsv.cs` |
| Xuất video có phụ đề | `src/Application/Media/` (`SubtitleMediaPolicy.cs`, `SubtitleAssWriter.cs`, `MediaToolsContracts.cs`, `MediaCommandBuilder.cs`), `src/Infrastructure.Media/Ffmpeg/` (`FfmpegMediaToolsService.cs`, `EncoderSelector.cs`) |
| UI chỉnh sửa | `src/Desktop/ViewModels/CueEditorViewModel.cs`, `src/Desktop/Views/CueEditorWindow.xaml(.cs)`, `src/Desktop/Services/Ai/CueEditor*.cs` |
| Phụ đề tự động sau khi quay | `src/Desktop/Services/Ai/RecordedSubtitleJobs.cs`, `SubtitleSession.cs`, `SubtitleGateway.cs` |
| Test nên đọc/port | `tests/NeveMedia.Tests/Ai*Tests.cs`, `Live*Tests.cs`, `Glossary*Tests.cs`, `CueEditor*Tests.cs`, `SubtitledCommandTests.cs`; `workers/ai/tests/test_*.py` |

---

## 3. Worker Python

### 3.1 Runtime và cài đặt

- Python **3.12**, venv riêng tại `%LOCALAPPDATA%\NeveMedia\Runtimes\ai` (khoảng 2,3 GB gồm wheel CUDA). Script cài: `workers/ai/Install-AiRuntime.ps1`
  (PowerShell 7; `py -3.12 -m venv`, `pip install --upgrade pip`, `pip install -r requirements.txt`, rồi thử import `faster_whisper, ctranslate2, jinja2`).
  Không có index URL tùy chỉnh (PyPI mặc định). **App không bao giờ tự chạy script cài**; người dùng chạy khi muốn có phụ đề.
- `workers/ai/requirements.txt` (ghim chính xác, kiểm ngày 2026-11-27; **giữ `av==16.0.1`, không nâng cấp**):
  `faster-whisper==1.2.1`, `ctranslate2==4.9.1`, `av==16.0.1`, `huggingface_hub==2.4.0`, `transformers==5.24.1`, `tokenizers==0.23.3`,
  `numpy==2.5.5`, `nvidia-cublas-cu12==12.9.2.10` và `nvidia-cudnn-cu12==9.28.1.4` (chỉ `sys_platform == 'win32'`), `sentencepiece==0.2.3`, `jinja2==3.1.6`.
- Host tìm Python theo thứ tự: biến môi trường `NM_AI_PYTHON` → `%LOCALAPPDATA%\NeveMedia\Runtimes\ai\Scripts\python.exe` → (dev) `poc\PoC5-AI\venv`.
  Thư mục worker là thư mục tổ tiên `workers\ai` có `neve_ai\__main__.py` (`AiRuntimeLocator.cs`).
- DLL CUDA đến từ wheel pip: `configure_cuda()` (`runtime.py`) đăng ký `os.add_dll_directory` cho mọi `site-packages\nvidia\*\bin` và thêm vào `PATH`;
  giữ handle sống suốt vòng đời tiến trình. Phát hiện GPU bằng `ctranslate2.get_cuda_device_count()` + `nvidia-smi` (argv list, timeout 3 s,
  `CREATE_NO_WINDOW`; thiếu `nvidia-smi` vẫn chạy CPU).
- Khởi chạy (host, `AiWorkerHost.cs:366`): `python -m neve_ai --pipe NeveMedia.Ai.<guid> --token <64 hex>` (argv riêng, không qua shell; README thêm `-B` khi chạy test), cwd = `workers/ai`, env thêm `PYTHONUTF8=1`, `HF_HUB_DISABLE_TELEMETRY=1`.
  stdout/stderr bị chuyển hướng và **bỏ đi** (không bao giờ chuyển tiếp: lỗi thư viện thứ ba có thể chứa nội dung phụ đề).

### 3.2 Giao thức điều khiển (NDJSON qua named pipe)

Host là **server** pipe (byte mode, 1 instance, ACL người dùng hiện tại), worker là **client**. Một JSON object mỗi dòng, UTF-8 chặt, kết thúc `\n`.

Phong bì (7 trường bắt buộc): `protocolVersion` (=1), `messageId`, `correlationId`, `sessionId`, `sequence`, `type`, `payload` (object).
ID là UUID hoặc ULID 26 ký tự. **Từ chối:** BOM, UTF-8 lỗi, khóa JSON trùng ở mọi tầng, NaN/Infinity, thiếu trường, `type` > 100 ký tự.

Giới hạn khung: **256 KiB mỗi dòng** (tính cả CR trước LF), cả hai chiều. Hàng đợi: lệnh 64, sự kiện 256 (phía worker); tối đa **4096 command/phiên**.
Host dừng đọc lâu làm hàng đợi đầy thì phiên đóng (không giữ bộ đệm vô hạn).

Bắt tay (host-first, tránh race):

1. Host khởi chạy tiến trình, chờ worker kết nối pipe (kèm theo dõi tiến trình thoát sớm → `WorkerExited`).
2. Host gửi `Hello{token}` sequence 0, `sessionId` thật.
3. Worker echo `Hello{token}` sequence 0, `correlationId` = `messageId` của Hello (host so sánh token bằng so sánh thời gian hằng).
4. Worker gửi `WorkerReady{pythonVersion}` sequence ≥ 1.
5. Toàn bộ bắt tay có hạn **15 s** (`WorkerConnectTimeout`).

Quy tắc dãy số: mỗi chiều tăng độc lập từ 1; host chỉ chấp nhận sequence **tăng chặt** (`InvalidSequence`), `sessionId` phải khớp (`WrongSession`);
`messageId` lặp lại trả `JobFailed{DuplicateCommand}` và **không chạy lại** (không replay sự kiện); cùng `messageId` khác nội dung → `MessageIdConflict`.

**Mọi sự kiện của một tác vụ có `correlationId = messageId` của lệnh gốc** — đây là cách host định tuyến callback streaming.

#### Lệnh (host → worker)

| Lệnh | Payload chính | Phản hồi |
| --- | --- | --- |
| `Hello` | `{token}` | `Hello` (echo) rồi `WorkerReady` |
| `ProbeRuntime` | `{}` | `RuntimeInfo{pythonVersion, ctranslate2, fasterWhisper, cudaAvailable, gpuName, gpuMemoryMiB, packages, missingPackages, packageRequirements, outdatedPackages}` |
| `Warmup` | `{}` | `WarmedUp{seconds, failed?}` (+ `Warning WarmupFailed` nếu lỗi) |
| `DownloadModel` | `{modelId, repository, revision, targetDir, allowPatterns?}` | `DownloadProgress{modelId,fraction,bytesDone,bytesTotal,file}`… rồi `DownloadDone{modelId, files:[{name,bytes,sha256}]}` |
| `LoadModels` | `{asr:{id,path,device:"cuda"|"cpu",computeType}, translator:{id,path,kind:"nllb"|"qwen",device,computeType}|null}` | `ModelsLoaded{asrLoadSeconds, translatorLoadSeconds, vramMiB, timings}` |
| `UnloadModels` | `{}` | `ModelsUnloaded` |
| `LoadTextTranslator` | `{translator:{id,path,kind:"nllb",device:"cpu",computeType:"int8"}}` | `ModelsLoaded` (gỡ model cũ, chỉ NLLB, không ASR) |
| `TranslateText` | `{jobId, texts[1..64], sourceLanguage:"auto"|iso, targetLanguage, glossary?}` | `TextTranslated{translations[]}` (cùng thứ tự) |
| `TranscribeFile` | `{jobId, path, audioStreamIndex?, sourceLanguage, targetLanguage:null|iso, startUs?, endUs?, vad:true, beamSize:1, mergeShortCues?, glossary?, glossaryRef?}` | `JobProgress`*, `CueFinal`*, rồi `JobDone` hoặc `JobFailed` |
| `StartLive` / `StopLive` | `{liveId, sourceLanguage, targetLanguage, audioPipe:{name,token}, glossary?}` / `{liveId}` | `LiveStarted` … `LiveCue`/`LiveStatus` … `LiveStopped{cueCount}` |
| `SetGlossary` | `{entries[≤64], reset}` | `GlossarySet{count}` |
| `CancelJob` | `{jobId}` (với download: `jobId = modelId`) | `JobCancelled` |
| `Shutdown` | `{}` | tiến trình thoát mã 0 |

Lệnh lạ → `JobFailed{UnknownCommand, terminal:false}`; một tác vụ đang chạy mà có lệnh tác vụ khác → `Busy` (hoặc `LiveBusy`).

#### Sự kiện (worker → host)

`WorkerReady`, `RuntimeInfo`, `WarmedUp`, `DownloadProgress`, `DownloadDone`, `ModelsLoaded`, `ModelsUnloaded`, `TextTranslated`, `GlossarySet`,
`JobProgress{jobId,fraction,processedUs,cueCount,realtimeFactor,stage:"decode"|"vad"|"asr"|"translate"}`,
`CueFinal{jobId,cue}`, `JobDone{jobId,cueCount,detectedLanguage,seconds,realtimeFactor,glossaryStats}`, `JobCancelled`,
`Warning{code,message}`, `JobFailed{jobId?,liveId?,code,message,terminal}`, `LiveStarted`, `LiveCue`, `LiveStatus{state,backlogSeconds}`, `LiveStopped`.

Cue: `{id, startUs, endUs, sourceText, translatedText|null, sourceLanguage, revision, status}`, `status` ∈ `final | translationPending | partial | gap`.

### 3.3 Vòng đời tiến trình model con (`protocol.py`)

- Tiến trình điều khiển chỉ chuyển lệnh/sự kiện; **model chạy trong tiến trình con** (`multiprocessing`, ngữ cảnh `spawn`, daemon), một luồng thực thi lệnh.
- Hủy tác vụ file/download: `terminate` (join 0,35 s) rồi `kill`; phát `JobCancelled` + `Warning ModelsUnloadedAfterCancel`. Cue đã phát vẫn hợp lệ.
- Hủy live: gửi `StopLive` nội bộ với hạn **0,65 s**, nếu native không dừng thì ép giết và phát `LiveStopped` + `JobCancelled`.
- Mất control pipe → dừng model con và thoát. `OutOfMemory` → gỡ model, trả `JobFailed{OutOfMemory}`, controller không sập.
- **Không có bộ đếm rảnh trong worker**; host tự tắt worker sau 60 s rảnh bằng `Shutdown`.
- `Warmup`: lệnh bổ sung, host **có thể** gửi trước khi người dùng bấm Bắt đầu (hiện chỉ `LiveSubtitleService.cs:35` gọi `WarmUpAsync`; job file không gọi). Worker import trước các thư viện nặng (`ctranslate2, faster_whisper, faster_whisper.vad,
  onnxruntime, tokenizers, av, numpy`) trong luồng nền của tiến trình model; **không nạp trọng số, không chiếm VRAM**. Lỗi warmup không chặn `LoadModels`.

---

## 4. Pipeline tạo phụ đề từ file (`asr.py`, `job.py`)

1. **Giải mã** (PyAV, mở file **chỉ đọc**, chỉ nhận file local tồn tại): chọn `audioStreamIndex` (mặc định luồng audio đầu), bộ lấy mẫu lại
   `AudioResampler(format="s16", layout="mono", rate=16000)`. Giải mã **tuần tự**, không seek.
   - **Gốc thời gian:** `container.start_time` (fallback `stream.start_time`), mọi PTS = `round(pts × time_base × 1e6) − origin`. Nhờ vậy độ trễ audio so với video được giữ đúng.
     Frame thiếu PTS → lỗi `TimestampMissing`. Khoảng nhảy PTS > 2000 µs → cắt chunk (không chèn âm thanh giả).
   - Cắt theo `[startUs, endUs]`; dừng giải mã khi PTS ≥ `endUs`. Chunk tối đa **30 s** (float32 = int16/32768). Không nạp cả video vào RAM.
2. **faster-whisper**: `WhisperModel(path, device, compute_type, local_files_only=True, cpu_threads=4, num_workers=1)`;
   `transcribe(task="transcribe", language=None nếu auto, beam_size=1, vad_filter=True, vad_parameters={"min_silence_duration_ms":500},
   condition_on_previous_text=False, word_timestamps=True)`. `computeType` hợp lệ: `int8, int8_float16, float16, float32, int8_float32`.
3. **Quy tắc cue** (`CueRules`):
   - Loại segment rỗng, hoặc `no_speech_prob > 0.6`, hoặc `avg_logprob < -1.0` (ngưỡng bảo thủ, cần tinh chỉnh bằng tiếng thật).
   - Cue tối đa **12 s** (`MAX_CUE_US = 12_000_000`); tách theo từ: đóng nhóm khi vượt 12 s, khoảng lặng ≥ 0,5 s, hoặc từ kết thúc bằng `.!?。！？;；`.
     Thiếu word timestamp → chia đều (CJK: tách từng ký tự khi quá 12 s).
   - Cue không âm, tăng theo `start`, bỏ rỗng; khử trùng lặp chồng thời gian theo văn bản chuẩn hóa (giữ lặp thật ở thời điểm khác).
4. **Gộp cue ngắn** (`cuemerge.py`, mặc định bật, tắt bằng `mergeShortCues=false`; **chỉ job file, không áp cho live**): xem mục 5.5.
5. **Tiến độ**: gộp tối đa 10 Hz; `fraction = min(0.999, processed/total)`; `realtimeFactor = thời gian thực / media đã xử lý`.
6. **Hủy**: xả cue đang chờ, phát `JobCancelled`; cue đã phát còn hợp lệ; bản dịch dở được đánh `translationPending`.

Mã lỗi công khai (`errors.py`): `OutOfMemory`, `ModelMissing`, `UnsupportedComputeType`, `CudaError`, `RuntimeError`, `TimestampMissing`, `AudioStreamMissing`, `InvalidRequest`, …
Thông điệp lỗi native bị loại nội dung nhạy cảm.

---

## 5. Dịch

### 5.1 Các engine

| Id | Chạy ở | Dùng cho | Ghi chú |
| --- | --- | --- | --- |
| `nllb` | worker (CPU int8) | file, live, văn bản/ảnh chụp | NLLB-200 distilled 600M CTranslate2; **CC-BY-NC-4.0, chỉ cá nhân** |
| `qwen` | worker (GPU `int8_float16` nếu có CUDA, ngược lại CPU `int8`) | **chỉ file**, đích chỉ `vi` | Qwen3-4B-Instruct-2507 CT2 int8, cần ≈ 4,4–4,5 GB VRAM, chạy **sau** ASR |
| `google-nmt` | host C# | live, văn bản/ảnh chụp | REST Google Translate v2 |
| `gemini-flash-lite` | host C# | live, văn bản/ảnh chụp | model `gemini-3.5-flash-lite` |

- Mặc định: file → `qwen`, live → `google-nmt` (`TranslationEngineChoice.Default`). UI file chỉ cho chọn Qwen/NLLB; live cho Google/NLLB/Gemini.
- **Job file chỉ nhận engine local** và đích `null` hoặc `vi` (`SubtitleService.Validate`). Engine đám mây ở job file bị từ chối. Dịch đám mây áp dụng cho live và văn bản chụp màn hình.
- Live: nếu engine đám mây nhưng chưa có khóa (hoặc không có translator) → chuyển sang NLLB offline nếu đã cài; chưa cài thì chỉ chép lời.

### 5.2 NLLB (`mt.py`)

- CTranslate2 `Translator`, `inter_threads=1, intra_threads=4`; tokenizer HF `tokenizers` đọc `tokenizer.json` cục bộ (thiếu → `ModelMissing`).
- Chuỗi vào: `[mã_nguồn] + tokens(text, add_special_tokens=False) + ["</s>"]`; `target_prefix=[mã_đích]`; `beam_size=1`; `max_input_length=512`; `max_decoding_length=256`.
- Từ chối: câu > **384** token (`TranslationTooLong`), kết quả ≥ 256 token (`TranslationTruncated`), kết quả không bắt đầu bằng mã đích (`TranslationContextMismatch`).
- Bản đồ mã: zh→`zho_Hans`, en→`eng_Latn`, vi→`vie_Latn`, ja→`jpn_Jpan`, ko→`kor_Hang`, fr→`fra_Latn`, de→`deu_Latn`, es→`spa_Latn`, ru→`rus_Cyrl`, th→`tha_Thai`, id→`ind_Latn`.
- **Mỗi cue dịch độc lập** (không đưa ngữ cảnh vào model: ép prefix bằng bản dịch trước làm hỏng đầu câu). Pipeline vẫn truyền tối đa 2 cue ngữ cảnh theo chữ ký nhưng NLLB bỏ qua.
- Cache LRU **2048** mục, khóa `(source, target, text)` (+ các thay thế glossary khớp); không cache lỗi; xóa khi unload. Nguồn trùng đích → trả nguyên văn.
- Cặp đã kiểm: **zh→vi, en→vi**. Vi→en dùng cho dịch ảnh chụp.

### 5.3 Qwen — dịch hai pha (chỉ file, đích `vi`)

- `LoadModels.translator.kind="qwen"` chỉ **ghi nhớ spec** (hoãn nạp); `translatorLoadSeconds=0.0`.
- **Pha 1:** ASR phát *mọi* cue ngay với `revision=1, status=translationPending, translatedText=null` (UI thấy ngay).
- Giải phóng ASR (`unload_model`, `gc.collect()`, `torch.cuda.empty_cache()` nếu có) **rồi mới** nạp `ctranslate2.Generator` — để nhường VRAM.
- **Pha 2:** `JobProgress.stage="translate"`, dịch tuần tự từng cue (không ngữ cảnh), phát lại cùng `id/thời gian/nguồn` với `revision=2, status=final`. Cue lỗi/rỗng/sai số-tên giữ `translationPending` + `Warning`.
- OOM khi nạp Qwen → host giữ nguyên cue gốc, đánh dấu `translationIncomplete`, **không chạy lại ASR**.
- Sau job, ASR đã gỡ; host phải `LoadModels` lại cho job kế tiếp.
- Prompt hệ thống (cố định): *"You are a professional subtitle translator. Translate the user's <LANG> text into natural, concise spoken Vietnamese. Keep names and numbers. Output ONLY the Vietnamese translation, nothing else."*; tin nhắn `user` chỉ chứa văn bản cue (là **dữ liệu**).
- Sinh: chat template của tokenizer (`add_generation_prompt=True`, `tokenize=False`), `sampling_topk=1`, `beam_size=1`, `include_prompt_in_result=False`,
  `max_length=96`, nâng lên **160** nếu cue nguồn dài hơn 64 token. Hậu xử lý: bỏ khối `<think>`, tiền tố `Bản dịch:`, ngoặc/nháy bọc ngoài; rỗng → `TranslationEmpty`.
  Tokenizer luôn `local_files_only=True, trust_remote_code=False`. Cần `jinja2` và `transformers`.

### 5.4 Dịch đám mây (chạy trong host)

- Một `HttpClient` dùng chung: `UseProxy=false, UseCookies=false, AllowAutoRedirect=false`, timeout 15 s; mỗi request lại có timeout riêng **10 s**.
- Xác thực: header `X-Goog-Api-Key: <khóa>` (không bao giờ đặt trong URL). Hai endpoint:
  - Google: `https://translation.googleapis.com/language/translate/v2` — body `{q, source, target, format}` (`format="html"` khi có thuật ngữ, ngược lại `"text"`); đọc `data.translations[0].translatedText`. Nguồn `zh` đổi thành `zh-CN`.
  - Gemini: `https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent` — `systemInstruction` (prompt như Qwen), `contents[0]={role:"user", parts:[{text}]}`, `generationConfig.temperature=0`;
    bỏ các part `thought:true`; `finishReason` khác `STOP` → `BadResponse`. Có ngữ cảnh thì user = `"Context lines (do NOT translate, only for reference):\n<2 dòng trước>\n\n<text>"`.
- **Không gộp lô**: mỗi lần gọi dịch một cue/chuỗi. **Thử lại**: tối đa 2 lần, chờ 300 ms; chỉ thử lại khi timeout nội bộ, lỗi mạng hoặc HTTP ≥ 500. HTTP 4xx không thử lại.
- Phân loại lỗi (đọc `error` trong body, không bao giờ đưa nội dung body vào exception): có `ratelimit/rate limit/per minute` → `RateLimited`; `quota/dailylimit` → `QuotaExceeded`;
  nếu không khớp: 429 → `RateLimited`; 400/401/403 → `InvalidKey`; còn lại → `BadResponse`. Mã khác: `NoKey, Network, UnsupportedLanguage, GlossaryNotRetained`.
- Live: **3 s mỗi cue**, ngữ cảnh 2 cue trước; lỗi hoặc quá hạn thì cue giữ nguyên chữ gốc + `translationPending`. `QuotaExceeded/NoKey/InvalidKey` **tắt dịch đám mây cho cả phiên**; lỗi khác chỉ báo `degraded`.
  Bản dịch rỗng hoặc > 16384 ký tự coi là `BadResponse`.
- **Lưu khóa:** `%LOCALAPPDATA%\NeveMedia\translation-keys.json` = `{engineId: base64(DPAPI)}`; `ProtectedData.Protect`, `DataProtectionScope.CurrentUser`, entropy `NeveMedia.TranslationKeys.v1`;
  khóa hợp lệ 20–256 ký tự không có khoảng trắng; ghi nguyên tử (file tạm + `File.Replace`); xóa bộ nhớ sau khi dùng. UI chỉ có `PasswordBox`, không property nào chứa khóa; khóa không bao giờ vào log/URL/UI.
- **Đo mức dùng:** đếm ký tự theo tháng UTC, file `translation-usage.json`; hạn mức miễn phí **500.000 ký tự/tháng chỉ cho Google**; cảnh báo ở ≥ 80%.
  Gemini tính phí theo token nên không có hạn mức hiển thị. Chỉ tăng bộ đếm sau khi dịch thành công và hợp lệ.

### 5.5 Gộp cue ngắn trước khi dịch (`cuemerge.py`)

- Cue **ngắn**: thời lượng < 1 s (`SHORT_US=1_000_000`), hoặc (zh/ja/ko/th) < 3 ký tự chữ-số, hoặc (ngôn ngữ khác) < 2 từ.
- Điều kiện gộp: cùng `sourceLanguage`, khoảng hở ≤ 0,6 s (`MAX_GAP_US=600_000`), tổng ≤ 8 s (`MAX_MERGED_US=8_000_000`).
- Giữ tối đa **một** cue chờ; ưu tiên gộp vào cue trước, rồi cue sau. Ngoại lệ không gộp khi cue chờ kết thúc bằng `。！？.!?…` hoặc cue mới kết thúc bằng `,，、:：;；` (thuộc câu sau).
- Giữ `id/start` của cue đầu, `end` của cue cuối. Nối text: zh/ja/ko/th không thêm khoảng trắng, ngôn ngữ khác một dấu cách; bỏ dấu câu lặp ở chỗ nối.
- Xả cue chờ khi hết audio hoặc khi hủy.

### 5.6 Thuật ngữ (glossary)

- Mô hình: `GlossaryEntry{Source, Target, SourceLang="*", TargetLang="*", CaseSensitive=false, WholeWord=true}`; `GlossaryDocument{Enabled, Entries}`.
  Giới hạn: tối đa **2000** mục; source/target 1–80 ký tự (đếm rune); mã ngôn ngữ ISO hoặc `*`; trùng `(source, sourceLang, targetLang)` không phân biệt hoa thường → từ chối (`InvalidGlossary`).
- Lưu: một setting `ai.translation.glossary` (JSON); JSON hỏng = glossary rỗng, bật.
- Khớp (NFC): lọc theo cặp ngôn ngữ; `WholeWord` cấm khớp khi cả hai ký tự hai bên biên đều là ký tự chữ/số/gạch dưới/dấu kết hợp, **trừ khi một bên là Han** (nhờ đó tiếng Trung không cần dấu cách).
  Khi chồng lấn: thuật ngữ **dài hơn thắng**, rồi vị trí đầu nhỏ hơn, rồi thứ tự khai báo.
- Áp dụng theo engine:
  - **NLLB:** thay mỗi lần khớp bằng placeholder ASCII không va chạm (dạng `ZXQGLOSS<chữ>QXZ`), dịch, rồi thay ngược. Nếu placeholder mất/nhân đôi/hỏng hoặc câu quá dài → **dịch lại câu gốc** và chỉ thay các source còn sót bằng target đã khai báo. Không đoán từ đồng nghĩa.
  - **Qwen/Gemini:** nối vào prompt hệ thống một mảng JSON `[{source,target}]` chỉ gồm các cặp **khớp** ("Mandatory glossary… use EXACT target terms… data"); sau đó chuẩn hóa chữ hoa đầu câu của target đã có trong kết quả (không chèn target thiếu).
  - **Google:** chuyển câu thành HTML, bọc target trong `<span translate="no" class="notranslate">`, gửi `format:"html"`, rồi bỏ thẻ và HtmlDecode.
  - Mọi engine kiểm cuối: thiếu target → `GlossaryNotRetained`, cue giữ nguyên chờ dịch. Thuật ngữ không khớp **không bao giờ rời máy**.
- Gửi sang worker: ≤ 128 KiB JSON thì gửi nguyên mảng; lớn hơn thì `SetGlossary` từng chunk **64 mục** (`reset=true` ở chunk đầu) rồi dùng `glossaryRef:true`. Không có `glossaryRef:true` thì snapshot đã stage **không bao giờ** được dùng lại.
- CSV nhập/xuất: header `source,target,sourceLang,targetLang,caseSensitive,wholeWord`; xuất bọc mọi ô trong `"` (nháy kép nhân đôi), xuống dòng `\r\n`; nhập bỏ BOM, mỗi dòng đi qua `Validate`, dòng lỗi/trùng đếm vào `SkippedRows`.
- Số liệu không chứa nội dung: `glossaryStats{occurrences, retained, fallbacks}` trong `JobDone`/`TextTranslated`.

### 5.7 Kiểm tra bản dịch (khi nào cue ở lại `translationPending`)

Một bản dịch bị loại (cue giữ `translatedText=null`, phát `Warning`) nếu:
- rỗng; hoặc multiset **số** `\d+(?:[.,:/-]\d+)*` khác nguồn (`TranslationNumbersChanged`);
- **tên riêng** dạng mixed-case/viết tắt/cụm Latin viết hoa trong nguồn không còn nguyên văn trong bản dịch (`TranslationNamesChanged`);
- lỗi độ dài/cắt cụt/lệch ngôn ngữ đích (NLLB), `finishReason≠STOP` (Gemini), thiếu thuật ngữ bắt buộc.
Đây là heuristic: **không đảm bảo** đúng mọi tên riêng, số viết bằng chữ hay độ trung thực ngữ nghĩa; cần người đọc kiểm.
Khi có glossary, nguồn dùng để so là câu đã thay target.

Dịch văn bản độc lập: 1–64 đoạn không rỗng, tổng ≤ 32768 ký tự; kết quả ≤ 240 KiB; `auto` đoán nguồn (có CJK → zh, có ký tự tiếng Việt → vi, còn lại en).
Mọi lỗi một đoạn làm hỏng cả yêu cầu (không trả danh sách một phần).

---

## 6. Phụ đề trực tiếp (live)

### 6.1 Nguồn âm thanh (host, Windows)

- `SystemLoopback` và `Microphone`: NAudio WASAPI (`WasapiLoopbackCapture`/`WasapiCapture`, endpoint mặc định `Role.Multimedia`), đóng dấu thời gian bằng `Stopwatch` (µs).
- `Application` (từng ứng dụng): **process loopback** — `ActivateAudioInterfaceAsync("VAD\\Process_Loopback")`, cần Windows build ≥ **20348**, loại trừ chính PID của app,
  chạy trên luồng MTA riêng, định dạng ép PCM16 2 kênh 44100 Hz, cờ `0x00020000|0x00040000|0x80000000`, chờ sự kiện 100 ms, hết hạn kích hoạt 8 s.
  Ứng dụng đóng → lỗi "Ứng dụng đã đóng". **Không có dự phòng sang âm thanh hệ thống.**
- Trộn mic + (hệ thống hoặc ứng dụng): `LiveAudioCaptureRouter` + `LivePcmMixer` (đồng hồ chung, khe 200 ms, phát khe khi > 300 ms hoặc > 12 khe chờ, kẹp int16).
- **Chuẩn hóa** (`PcmNormalizer`): trung bình các kênh về mono, nội suy tuyến tính streaming về **16 kHz PCM16 LE**, khối mặc định **200 ms = 3200 frame = 6400 byte** (cho phép 100–500 ms).
  Neo lại đoạn khi `startSample − OutputSamples > 800` (50 ms) — cần cho loopback ngừng phát khi không có tiếng.

### 6.2 Định dạng khối âm thanh MTA1 (48 byte, little-endian, `<4sHHQIIqIHHII`)

| Offset | Byte | Trường | Giá trị |
| --- | --- | --- | --- |
| 0 | 4 | magic | `"MTA1"` |
| 4 | 2 | version | 1 |
| 6 | 2 | headerBytes | 48 |
| 8 | 8 | sequence (u64) | từ 0, +1 mỗi khối |
| 16 | 4 | sourceId | 1 |
| 20 | 4 | generationId | 1 |
| 24 | 8 | startUs (i64) | thời gian phiên, ≥ 0 |
| 32 | 4 | sampleRate | 16000 |
| 36 | 2 | channels | 1 |
| 38 | 2 | format | 1 = PCM16 |
| 40 | 4 | sampleFrames | = payload/2 |
| 44 | 4 | payloadBytes | = frames × 2 |

Payload nối ngay sau header, không đệm. Worker chấp nhận 0 < payload ≤ **32000** byte; host chỉ gửi 3200–16000 byte, chẵn. Header sai/EOF giữa khối → `JobFailed{AudioProtocol}`; EOF sạch ở biên khối = hết âm thanh.

### 6.3 Đường ống âm thanh riêng

Host tạo **pipe thứ hai** mỗi phiên live: tên `NeveMedia.Live.<guid>`, ACL người dùng hiện tại, token 32 byte hex. Worker kết nối (thử lại 50 ms khi winerror 2/231), ghi `token + "\n"` (65 byte) trước khi gửi âm thanh;
host đọc đúng 65 byte và so sánh thời gian hằng; **giao thức không có ACK**. Thứ tự (`LiveSubtitleService.cs`): bắt đầu xác thực → gửi `StartLive` → chờ `LiveStarted` → chờ xác thực xong → **chỉ sau đó** mới bật bơm âm thanh và capture (không bao giờ bắt âm thanh cho peer chưa xác thực).
Pipe này một chiều host→worker; sự kiện đi trên control pipe. Dừng: đóng pipe âm thanh (EOF), gửi `StopLive` (hạn 3 s, dự phòng `UnloadModels`).

### 6.4 Hàng đợi và bỏ khối

- Host: hàng đợi âm thanh **320.000 byte (10 s)**; tràn → bỏ khối **cũ nhất**, ghi một cue `gap` (`host-gap-<guid>`, ngôn ngữ `und`, rỗng) và trạng thái `degraded`.
  Callback âm thanh chỉ enqueue; một task bơm duy nhất ghi `MtaWriter`. Kênh dịch 256, kênh sự kiện 512 (tràn = phiên lỗi), ngân sách bộ nhớ cue 16 MiB. Recorder không bao giờ chờ live.
- Worker (`live.py`): luồng **reader** chỉ phân tích khối MTA1 và enqueue; luồng **suy luận** là luồng duy nhất đụng VAD/ASR/dịch/phát sự kiện.
  Hàng đợi ≤ **8 s** và ≤ **512** khối; vượt thì bỏ khối cũ nhất, gộp vùng bỏ thành một cue `gap`, `Warning LiveBacklog`, trạng thái `degraded`.
  Gián đoạn `sequence` → đóng utterance, `Warning AudioGap` + cue `gap`. Lệch `startUs` > 125 µs với sequence liên tục được coi là im lặng (đóng utterance, không cảnh báo). **Âm thanh không ghi xuống đĩa.**

### 6.5 Quy tắc nhận dạng live

- Cắt mỗi khối thành lát ≤ 1600 mẫu (100 ms), VAD theo lát. **Silero VAD** qua `faster_whisper.vad.get_speech_timestamps` (`min_speech_duration_ms=0, min_silence_duration_ms=100, speech_pad_ms=0`);
  lỗi VAD (không phải OOM) → rơi vĩnh viễn sang **cổng năng lượng RMS ≥ 300** (int16). Whisper live chạy `vad_filter=False`.
  VAD nhìn kèm 1,5 s trước lát đang xét (Silero có trạng thái: xét riêng 100 ms thì mất đầu câu và lọt nhạc). Khi bắt đầu có tiếng, ghép thêm ≤ 0,6 s ngay trước đó. Live giới hạn `temperature=[0, 0.4]`, `max_new_tokens=200`.
- Bộ đệm utterance ≤ **10 s**. Kết thúc utterance khi im lặng ≥ **500 ms** (8000 frame) hoặc đủ 10 s → `final`. Hai lần nhận dạng liền nhau cùng thấy hết câu tại một thời điểm (lệch ≤ 0,3 s) → chốt câu ngay, phần còn lại mang id mới; quá 7 s không nghỉ → cắt ở dấu câu hoặc giữa hai từ.
- `partial`: chỉ trong lúc có tiếng, khi đã có ≥ 0,7 s âm thanh mới **và** ≥ 0,7 s đồng hồ thực từ lần trước, chỉ nhận dạng **8 s cuối**, chỉ phát khi chữ đổi; cùng `id`, `revision+1`. Partial kèm bản dịch xem trước khi máy dịch nhanh (≤ 0,5 s) và backlog ≤ 1,5 s; backlog > 3 s thì ngừng partial để đuổi kịp.
- Ngôn ngữ **khóa** sau lần nhận diện đầu (nguồn `auto` mà có chữ nhưng chưa biết ngôn ngữ → `LanguageNotDetected`). Beam 1, `task=transcribe`. Segment lọc như file: `no_speech_prob ≤ 0.6`, `avg_logprob ≥ -1.0`.
  Thời gian cue lấy từ header khối; phần im lặng cuối không kéo dài cue.
- **NLLB phải dịch từng câu một** (đưa nhiều câu cùng lúc, model lặng lẽ bỏ bớt câu). Live vẫn hiện bản dịch bị kiểm tra tên/số của file từ chối, trừ khi chữ số trái với câu gốc.
- Dịch mọi `final` bằng NLLB local (host chỉ gửi `targetLanguage:"vi"` khi dịch offline; engine đám mây thì gửi `null` và host tự dịch). Qwen bị từ chối cho live (`InvalidRequest`). Lỗi dịch → `translationPending` + `Warning`.
  Với đám mây: cue publish ngay `translationPending`, rồi publish lại `final` với `revision+1` kèm bản dịch.
- Trạng thái worker: `listening | speech | degraded` (phát khi đổi trạng thái, hoặc ≥ 1 s và backlog đổi ≥ 0,25 s). Host thêm `starting/stopping/stopped/failed`.
- Host kiểm cue live: văn bản ≤ 16384 ký tự, thời lượng ≤ 12 s (trừ gap), ngôn ngữ ≤ 12 ký tự, id ≤ 128 ký tự, revision cũ bị bỏ; vi phạm = phiên lỗi.
- Hồ sơ model live giống file (mục 7.4); NLLB live: `kind=nllb`, `int8`.

### 6.6 Lớp phủ hiển thị (overlay)

- Cửa sổ WPF không viền, trong suốt, luôn trên cùng, không vào taskbar, `ShowActivated=false`, style mở rộng `LAYERED|TOOLWINDOW|NOACTIVATE`, `WM_MOUSEACTIVATE → MA_NOACTIVATE`,
  **click-through** (`WS_EX_TRANSPARENT`) trừ lúc người dùng đang chỉnh vị trí.
- **Ẩn khỏi ảnh chụp/quay:** `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE=0x11)` (Windows ≥ 10.0.19041), đọc lại để xác nhận; nếu thất bại hoặc người dùng tắt thì báo "Overlay có thể xuất hiện trong video đang quay".
- Mặc định: chữ 32 (16–64), nền đen 50% (0–80), vị trí/kích thước theo tỉ lệ vùng làm việc màn hình `x=.15,y=.78,w=.7,h=.18`, chữ phụ = `max(12, 0.65×cỡ chữ)`.
- Nội dung: dòng chính = bản dịch nếu có, ngược lại chữ gốc; dòng phụ = chữ gốc của câu mới nhất, chỉ khi phiên có bản dịch; gap hiện "— bỏ qua đoạn do quá tải —". Câu mới **đẩy câu trước lên trên** (2 dòng, tạm 3 dòng khi câu cũ nhất chưa kịp đọc ở 17 ký tự/s), không thay ngay. Mỗi dòng tự ẩn 4–8 s sau lần đổi chữ cuối tùy độ dài. Chữ tự xuống dòng, khung cao dần lên trên (tối đa 60% màn hình), không cắt bằng "…".
  Danh sách transcript giữ tối đa 2000 dòng, partial ở cuối, sắp theo `StartUs`.

---

## 7. Host: quản lý worker, model và phiên

### 7.1 `AiWorkerHost` (`src/Infrastructure.Ai/AiWorkerHost.cs`)

- **Khởi tạo lười**: chỉ kết nối khi có lệnh đầu tiên trong một phạm vi độc quyền (`RunExclusiveAsync`, semaphore 1). Một phạm vi bao cả `LoadModels` + `TranscribeFile`.
- Hết hạn: lệnh thường **2 phút** (`CommandTimeout`, áp cho cả `LoadModels`, `TranslateText`…), `TranscribeFile`/`DownloadModel` **24 giờ** (`JobTimeout`); hết hạn → `WorkerTimeout` và giết worker.
- Rảnh **60 s** sau phạm vi cuối → `Shutdown` lịch sự (chờ ≤ 2 s) rồi đóng pipe, giết Job Object.
- Hủy: host gửi `CancelJob{jobId}` ngoài luồng, chờ `JobCancelled` ≤ **2 s**, rồi **luôn giết worker**. Thực tế: hủy = kết thúc tiến trình.
- Sự cố (EOF pipe, tiến trình thoát, lỗi giao thức, `JobFailed terminal:true`): hoàn tất mọi lệnh đang chờ với lỗi, phát `JobFailed{WorkerUnavailable}` cho live, giết cây tiến trình. **Không tự thử lại**; lệnh kế tiếp khởi tạo worker mới (pipe/token/session mới, sequence 0).
- Lỗi worker `JobFailed{code}` thành `AiWorkerException(code, "Tác vụ AI thất bại (<code>).")`; code chỉ giữ chữ-số-`_`, ≤ 64 ký tự. **Không bao giờ hiển thị văn bản do worker gửi.**
- `Warmup` (`WarmUpAsync`): hiện do `LiveSubtitleService` gọi khi chuẩn bị live; tối đa 30 s; lỗi thì nghỉ 60 s mới thử lại; **bị bỏ nếu worker bận, cổng không rảnh hoặc có job vừa tới** (tác vụ tương tác luôn thắng).

### 7.2 `AiActivityGate` (loại trừ lẫn nhau)

Trạng thái: số job file, live, xác minh model, dịch văn bản. Job file vào được trừ khi có verification/text/live (nhiều job file cùng tồn tại vì đếm cả hàng đợi).
Live chỉ vào khi không có job file, live, verification, text. Verification/text yêu cầu không có gì khác. Mọi `TryEnter*` trả `null` khi từ chối (không chặn); `BatchAiAdmission` là biến thể chờ (thăm dò 200 ms).
`ModelManager.ListAsync` và `SaveEditsAsync` **không** qua cổng (live giữ phiên hàng giờ; sửa phụ đề phải làm được lúc AI chạy).

### 7.3 Model (`ModelManager`, `model-manifest.json`)

Manifest nhúng gồm: `descriptor{id,name,kind,repository,revision,downloadBytes,installedBytes,license,languages,purpose}` + `files[{name,bytes,sha256}]`.
Kiểm hợp lệ: id duy nhất, `revision` là **commit 40 hex**, `bytes>0`, sha256 64 hex, `installedBytes` = tổng file, tên file chỉ `[A-Za-z0-9._-]`.

| id | repo (Hugging Face) | revision | kích thước cài |
| --- | --- | --- | --- |
| `large-v3-turbo` (ASR, MIT) | `mobiuslabsgmbh/faster-whisper-large-v3-turbo` | `0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf` | 1.621.665.983 B |
| `small` (ASR, MIT) | `Systran/faster-whisper-small` | `536b0662742c02347bc0e980a01041f333bce120` | 486.212.372 B |
| `nllb-200-distilled-600M-ct2-int8` (dịch, **CC-BY-NC-4.0**) | `JustFrederik/nllb-200-distilled-600M-ct2-int8` | `302d78f00e6fdb50a1064059df7c392b735e9d05` | 647.351.590 B |
| `qwen3-4b-instruct-2507-ct2-int8` (dịch, Apache-2.0) | `jncraton/Qwen3-4B-Instruct-2507-ct2-int8` | `ab26c167dd687295980bbfc9f6b696f455b794c4` | 4.043.029.177 B |

(Danh sách file và SHA-256 từng file nằm trong `src/Infrastructure.Ai/model-manifest.json`; **sao chép nguyên file này** thay vì gõ lại.)

- Vị trí: `<gốc>\<modelId>\<revision>\`; gốc mặc định `%LOCALAPPDATA%\NeveMedia\Models`, người dùng đổi được (setting `ai.modelsRoot`, chỉ nhận đường dẫn tuyệt đối; từ chối gốc ổ đĩa, đường dẫn có reparse point/symlink/junction, thư mục không ghi thử được, model đang nạp; **đổi gốc không di chuyển file**).
- **Cài đặt** (host điều phối, worker tải): kiểm chưa cài; từ chối nếu model đang dùng hoặc đường dẫn có liên kết; cần trống đĩa ≥ `InstalledBytes + 256 MiB`; trong phạm vi độc quyền xóa `<target>.installing` cũ,
  tạo thư mục staging `<target>.installing`; gửi `DownloadModel{allowPatterns=[tên file manifest]}` (worker dùng `snapshot_download(repo_id, revision, local_dir, allow_patterns, max_workers=1, token=False)`);
  **`DownloadDone.files` phải khớp manifest đúng từng file**; **host băm lại SHA-256 từng file** (worker chỉ tính băm, không so với giá trị mong đợi); ghi `installation.json`; `Directory.Move(staging→target)` là điểm commit nguyên tử. Lỗi/hủy → xóa staging.
- Worker từ chối `revision` là alias động (`main, master, head, latest, dev, develop, stable`) hoặc chứa đường dẫn; `targetDir` phải mới/rỗng (không ghi đè model đã cài); đếm byte theo thanh "reconstructed" (không cộng trùng transfer), báo tối đa 10 Hz, hủy giữ staging cho host dọn.
- "Đã cài" = có `installation.json` khớp manifest **và** mọi file đúng kích thước. **Không băm lại khi liệt kê** (băm vài GB tốn phút, từng làm live trông như treo). `VerifyAsync` mới băm đầy đủ (khối 1 MiB, qua cổng xác minh, không khởi động Python).
- Gỡ cài: từ chối nếu đang dùng; xóa `<target>` và `<target>.installing`, không đi qua liên kết.

### 7.4 Chọn thiết bị và hồ sơ dự phòng — **host quyết định**, worker chỉ thi hành

Chuỗi hồ sơ ASR (`SubtitleService.Profiles`, giống live): `balanced`+CUDA → turbo `cuda int8_float16`, turbo `cuda int8`; mọi hồ sơ khác `cpu` + CUDA → small `cuda int8_float16`, small `cuda int8`; **luôn cuối cùng** small `cpu int8`.
Bỏ hồ sơ có model chưa cài (hết → `ModelMissing`). Chuyển sang hồ sơ kế khi gặp `OutOfMemory, ModelMissing, ModelLoadFailed, LoadFailed, CudaError, UnsupportedComputeType, RuntimeError`
(trước đó gửi `UnloadModels`, cảnh báo "AI chuyển sang model/thiết bị nhẹ hơn"); hết chuỗi → `ProfilesExhausted`.
Dịch: NLLB luôn `cpu int8`; Qwen `cuda int8_float16` nếu có CUDA, ngược lại `cpu int8`. **Host không đo VRAM**; chỉ có gợi ý UI (turbo ≈ 1,1 GiB, small ≈ 0,4 GiB, Qwen ≈ 4,5 GB) và dựa vào mã `OutOfMemory` của worker.
`ModelsLoaded.vramMiB` là `memory.used` của GPU đầu tiên sau khi nạp (không phải mức dùng riêng tiến trình).

### 7.5 Sức khỏe runtime

`ProbeRuntime` trả phiên bản gói đã cài; worker đọc `workers/ai/requirements*.txt` mỗi lần thăm dò (chỉ ghim `==`/`>=` số, dấu `#`, và marker `sys_platform == 'win32'`; cú pháp khác = lỗi), so sánh theo số, bỏ qua padding 0, chấp nhận hậu tố `+local`, chấp nhận `.postN` với `>=`, từ chối pre/dev với ghim ổn định.
Chặn nút Bắt đầu chỉ với gói **cần thiết**: `jinja2`/`transformers` khi dịch bằng Qwen, `sentencepiece` khi dịch bằng NLLB, các gói khác không-NVIDIA luôn cần; gói `nvidia-*` chỉ hiển thị (có CPU dự phòng); không dịch thì không gói dịch nào chặn.
Thiếu CUDA là thông tin chứ không phải lỗi chặn (host nhận biết bằng tiền tố thông điệp — **mong manh**, nên dùng cờ có kiểu khi port).

---

## 8. Dịch vụ tạo phụ đề cho file (`SubtitleService`)

Yêu cầu: `SubtitleRequest(SourceArtifactId, SourceLanguage "auto"|iso, TargetLanguage null|"vi", Profile balanced|light|cpu, ExportSrt=true, ExportVtt, ExportTxt, StartUs?, EndUs?, TranslationEngine=nllb)`.

Luồng:
1. Giữ chỗ `AiActivityGate` (job file); từ chối nếu live đang chạy ("AI đang bận phụ đề trực tiếp").
2. Nguồn phải Ready; giữ **lease** `LeaseKind.Ai` trên (id, revision), gia hạn 5 s một lần; mất lease → hủy (`LeaseLost`).
3. Thư mục ra `<ManagedRoot>\Ai\<jobId>\` (không được tồn tại sẵn): `cues.json` và `subtitles.{srt|vtt|txt}`. Dự trù đĩa/quota `OutputBudgetBytes = 16 MiB`.
4. Job `AiSubtitles`: Queued → Running. Đọc bản sửa cũ của người dùng; thăm dò runtime; liệt kê model; chọn chuỗi hồ sơ.
5. `LoadModels` → chuẩn bị glossary → `TranscribeFile`; nhận `CueFinal`/`JobProgress` streaming.
6. Xuất bản artifact (mục 8.2).

### 8.1 Kiểm tra cue nhận từ worker (`SubtitleService.cs:150-155`)

Bị từ chối (`InvalidCue`) nếu: sai `jobId`; id/`sourceText` rỗng; `startUs<0` hoặc `endUs ≤ startUs`; dài > **12.000.000 µs**; `revision<1`; `sourceLanguage` rỗng; status ngoài `Final|TranslationPending`; nằm ngoài `[StartUs,EndUs]` đã yêu cầu.
Cùng id mà `revision` không mới hơn → bỏ. Cue được kẹp bằng `SubtitleTimeline.Clamp`. Giới hạn: tổng byte cue ≤ `OutputBudget/4` = 4 MiB, ≤ 100.000 cue (`OutputLimit` → dừng AI). Phát cue đơn điệu theo `StartUs`.

### 8.2 Xuất bản artifact

- `cues.json` = `SubtitleDocument{schemaVersion:1, sourceArtifactId, partial, cues[]}`; mỗi định dạng yêu cầu là một file riêng. Mỗi file là artifact `Kind=Subtitle`, `ParentId=media nguồn`, `Ownership=ManagedTemporary`, lưu tối thiểu **24 giờ**.
- Ghi: lưu tất cả artifact ở trạng thái Writing (nguyên tử) → lease `Finalize` → ghi file bằng `FileMode.CreateNew` + `Flush(true)` → **một giao dịch** chuyển Finalizing → Ready. Thất bại trước commit: xóa file đã tạo, đánh dấu Missing.
- **Hủy giữa chừng có cue**: xuất bản bản **một phần** (`partial=true`) rồi job Cancelled; thông báo "Đã hủy; đã giữ phụ đề một phần". Sau hủy worker bị giết nên job kế phải nạp lại model (không có "resume").
- Tiến trình: `decode → vad → asr → translate`; fraction kẹp 0–1.
- Bảng SQLite `subtitle_cues` tồn tại (cho quay/live) nhưng **luồng file offline ghi `cues.json`, không dùng bảng này**.

### 8.3 Phụ đề tự động sau khi quay (`RecordedSubtitleJobs`)

Khi bản quay Ready và có âm thanh (hệ thống/mic/ứng dụng) và setting `ai.recording.autoSubtitles` bật: tạo job phụ đề tự động với nguồn `auto`, đích `vi`, engine file đang chọn,
hồ sơ `balanced` nếu có CUDA ngược lại `cpu`, xuất cả SRT/VTT/TXT; chạy qua cùng `SubtitleSession` (có kiểm tra tiền đề). Trạng thái: NotCreated, Running, Completed, Cancelled, Failed, NoAudio.
Bị từ chối (không lỗi) nếu AI đang bận.

---

## 9. Mô hình cue, lưu trữ và chỉnh sửa

### 9.1 Dữ liệu

`SubtitleCue{Id (Guid), StartUs, EndUs, SourceText, TranslatedText?, SourceLanguage ("auto"|ISO ≤ 12 ký tự), Revision (≥1), Status (Partial|Final|TranslationPending|Gap), EditedByUser}`.
Khi lưu chỉ nhận `Final|TranslationPending|Gap`.

### 9.2 Lưu phiên bản (bất biến)

Mỗi lần "Lưu bản mới" tạo artifact mới (cùng cách ghi nguyên tử như 8.2), **giữ nguyên bản cũ**. Editor giữ `BaseCuesArtifactId` và trỏ sang bản mới sau khi lưu; service trả cùng id cũ hoặc không có id = thất bại.
Ghi setting `ai.subtitleEditSnapshot.<sourceId>` = id bản mới: đây là "snapshot chính thức" nên cue đã bị gộp/xóa không tái xuất hiện khi AI chạy lại.
Khi AI chạy lại, `PreserveEdits` loại cue do AI sinh nếu trùng `Id` **hoặc giao khoảng thời gian** với cue `EditedByUser` — **cue người sửa luôn thắng**.
Lưu sửa không qua `AiActivityGate` (sửa được khi AI đang chạy); ngân sách: ≤ `MaximumCues` (mặc định 100.000), tổng JSON ≤ `OutputBudget/4`, vẫn cần chỗ trống đĩa.

Kiểm tra phía service khi lưu (`SubtitleEdits.Prepare`) — **ném lỗi chứ không tự sửa**: `Id` duy nhất & không rỗng; `SourceText`, `SourceLanguage` không rỗng (≤ 12 ký tự); `Revision≥1`; `0 ≤ Start < End ≤ thời lượng nguồn`; status hợp lệ.
Cue đã có và `SameContent` → giữ nguyên; khác → `Revision = cũ+1`, `EditedByUser=true`; cue mới → `EditedByUser=true`.

### 9.3 Thao tác timeline (`SubtitleTimeline.cs`)

- **Normalize** (gọi trước mọi thao tác): bỏ cue rỗng/không id; cùng Id giữ cue `EditedByUser` rồi `Revision` cao nhất; `Clamp` (Start ≥ 0, `End = max(Start+1, End)`, trim chữ);
  sắp theo `(Start, End, Id ordinal)`; khử trùng cue **chưa sửa** có cùng (ngôn ngữ, nguồn, dịch) mà bắt đầu trước khi cue trùng trước đó kết thúc (cùng câu ở thời điểm sau là hợp lệ).
- **Split(cue, atUs, srcIdx, trIdx)**: yêu cầu `Start < at < End`, `0 < srcIdx < len(nguồn)`; nếu có bản dịch **bắt buộc** `trIdx` hợp lệ (không đoán). Trái giữ Id cũ, phải Guid mới; cả hai `EditedByUser`, `Revision+1`.
  UI: nếu bỏ trống thời điểm tách thì `at = Start + duration × srcIdx/len(nguồn)`.
- **Merge**: cue phải liên tiếp trong lưới, cùng `SourceLanguage`; kết quả `Start` của đầu, `End = max(End)`; nguồn nối bằng `" "`; dịch nối bằng `" "` **chỉ khi mọi cue đều có dịch**, ngược lại `null`;
  `Final` nếu dịch đủ hoặc không cue nào đang chờ, ngược lại `TranslationPending`; `Revision = max+1`.
- **Offset(ms)**: dịch cả danh sách; từ chối **toàn bộ** nếu bất kỳ cue nào `start+delta<0`, `end+delta<1` hoặc `> thời lượng`.
- **RemapPauses**: gộp các khoảng tạm dừng chồng nhau, **cắt cue ở chỗ có pause**, phần sau lấy Id `"<id>:<n>"` và trừ tổng pause đã qua (dùng cho video quay có tạm dừng).
- **Xóa**: lọc khỏi danh sách (vào undo); chỉ lưu khi lưu bản mới.

### 9.4 UI chỉnh sửa (`CueEditorViewModel`, `CueEditorWindow`)

- Lưới: Bắt đầu, Kết thúc (`mm:ss.mmm`, phút có thể > 59, giây 2 chữ số, ms 3 chữ số, kiểm ngay), Chữ gốc, Bản dịch (nhiều dòng), Trạng thái ("Đã sửa/Chưa sửa", "· Chờ dịch", "· Khoảng trống"), Cảnh báo.
- **Lỗi chặn lưu**: giờ sai định dạng; `End ≤ Start`; `End > thời lượng`; chữ gốc rỗng. **Chỉ cảnh báo (vẫn lưu được)**: cue < **0,3 s**, > **12 s**, hoặc chồng lấn (không bị chặn).
  Chuỗi giờ chưa sửa thì giữ nguyên µs gốc (không mất độ chính xác dưới ms). Bản dịch trắng → `null`; cue đang `TranslationPending` mà có dịch → `Final`.
- Undo/redo: chụp toàn bộ danh sách nháp, tối đa **100** bước (cấu hình 1–200); thao tác mới xóa stack redo; `HasUnsavedChanges` so với bản đã lưu.
- Đồng bộ player: bấm một dòng → tua player tới `StartUs` (chỉ khi player đang mở **đúng file**, so đường dẫn không phân biệt hoa thường); nút "Mở trong player"; đoạn In/Out của player dùng lại để xuất video.
- Thanh dưới: "Xuất video có phụ đề…", ba hộp SRT/VTT/TXT (mặc định chỉ SRT), "Xuất…", "Lưu bản mới"; đóng khi chưa lưu → hộp thoại Lưu/Bỏ/Hủy.
- **Không có phím tắt riêng** cho undo/redo/lưu trong bản hiện tại — nên bổ sung ở app mới.

---

## 10. Xuất file và video có phụ đề

### 10.1 SRT / VTT / TXT (`SubtitleExporter.cs`)

- Mỗi cue đi qua `Normalize`; văn bản làm sạch: `\r`,`\n` → dấu cách, bỏ `\0`, trim ⇒ **mỗi ngôn ngữ một dòng** (không tự xuống dòng).
- Mỗi cue gồm dòng nguồn rồi dòng dịch (dịch chỉ in khi có). Cue chưa dịch chỉ có dòng nguồn. **Xuất SRT/VTT/TXT luôn gồm cả hai ngôn ngữ**; chế độ Nguồn/Dịch/Song ngữ chỉ có khi gắn vào video.
- Thời gian: `ms = µs/1000` (cắt bỏ), `end = max(start+1, endMs)`.
  - SRT: đánh số `1..n`, `HH:MM:SS,mmm --> HH:MM:SS,mmm`, dòng trống sau mỗi cue.
  - VTT: bắt đầu `WEBVTT\n\n`, dùng `.`, không đánh số, escape `&`→`&amp;`, `<`→`&lt;`, `>`→`&gt;`.
  - TXT: chỉ chữ, không giờ, không dòng trống.
- Xuống dòng `\n`; mã hóa **UTF-8 không BOM** (`UTF8Encoding(false, true)`, ném lỗi byte sai).
- Lưu cho người dùng (`CueEditorExportService`): tên gợi ý `Subtitles_{UTC yyyyMMdd-HHmmss}.{fmt}`; đường dẫn tuyệt đối, đuôi khớp định dạng; ghi qua staging rồi commit; **từ chối ghi đè** file trùng đường dẫn với artifact/file/clipboard đã đăng ký hoặc đích đang thuộc job chạy;
  ghi đè chỉ khi người dùng xác nhận. Xuất nhiều file: nếu hủy một file thì các file còn lại dừng.

### 10.2 Chuẩn bị dữ liệu cho video (`SubtitleMediaPolicy.Prepare`)

Tối đa **50.000** cue; khoảng chọn `0 ≤ start < end ≤ thời lượng`; gộp cùng Id (ưu tiên `EditedByUser`, rồi `Revision`); bỏ `Gap` và cue nguồn rỗng; cắt vào khoảng chọn rồi **dịch gốc về 0** (trừ `start`); bỏ cue dài 0; rỗng → "Không có phụ đề để gắn" (trừ `allowEmpty`).
Chế độ chữ: `Source` → [nguồn]; `Translation` → [dịch] (rỗng thì lùi về nguồn); `Bilingual` → **[dịch, nguồn]** (dịch trên), thiếu dịch thì chỉ [nguồn].
Mọi thao tác ghi artifact **mới** (`ManagedTemporary`, 24 giờ); không sửa nguồn.

### 10.3 Phụ đề mềm (mux)

Ghi `subtitles.srt` tạm (đã áp chế độ chữ), rồi ffmpeg (tiền tố chung `-hide_banner -nostdin -n -loglevel error -progress pipe:1 -stats_period 0.1`):
`-i <video> -i <srt> -map 0:V -map 0:a? -map 1:s:0 -c:v copy -c:a copy -c:s <mov_text|srt> -metadata:s:s:0 language=<3 chữ ASCII, mặc định vie> -metadata:s:s:0 title=Phụ đề -disposition:s:0 default [-movflags +faststart] -f <mp4|matroska> <out>`.
MP4 dùng `mov_text` (cảnh báo không hiển thị ở mọi trình phát), MKV dùng `srt`; UI mặc định MKV khi chọn mềm. `-map 0:V` chỉ lấy video thật (không lấy ảnh bìa).
Có khoảng chọn: **cắt nhanh** (`-ss/-to -c copy -avoid_negative_ts make_zero`, lùi về keyframe thực qua ffprobe, đo PTS keyframe đầu làm offset cho cue, cảnh báo lệch keyframe) rồi mux với `-copyts -avoid_negative_ts disabled`;
hoặc **cắt chính xác** (mã hóa lại H.264, chỉ nguồn SDR). Không có cue trong đoạn → xuất không track phụ đề kèm thông báo.
Xác minh đầu ra: đúng 1 stream phụ đề (`mov_text`/`subrip`), video/audio khớp nguồn, container khớp, lệch thời lượng ≤ max(250 ms, 2 khung hình).

### 10.4 Phụ đề cứng (burn-in) — chỉ nguồn SDR

- Sinh `subtitles.ass` (UTF-8 không BOM) trong thư mục job và chạy ffmpeg với **thư mục làm việc = thư mục job** nên bộ lọc chỉ cần tên file tương đối (tên chỉ `[A-Za-z0-9._-]`, đuôi `.ass`), tránh phải escape đường dẫn ổ đĩa.
- Chuỗi lọc: `scale=<w>:<h>,setsar=1,subtitles=filename=subtitles.ass:fontsdir=<escape(%WINDIR%\Fonts)>` — phụ đề vẽ **sau** scale nên cỡ chữ khớp độ phân giải ra. Escape hai lớp (option của filter: `\ ' : <space>`; filtergraph: `\ ' [ ] , ; <space>`); đối số truyền qua `ArgumentList`, không qua shell.
- **File ASS** (`src/Application/Media/SubtitleAssWriter.cs`): `ScriptType: v4.00+`, `PlayResX/Y` = kích thước ra, `WrapStyle: 2`, `ScaledBorderAndShadow: yes`; Style `Default` cỡ chữ `round(h×%/100)`, lề dưới `round(h×%/100)`, lề trái/phải `w/20`,
  `Alignment=2`, `BorderStyle=3` (hộp) hoặc `1` (viền), `Outline=2`, `Shadow=0`, `BackColour=&H80000000`; màu `RRGGBB → &H00BBGGRR`; thời gian `H:MM:SS.cc`; mỗi cue một `Dialogue: 0,<start>,<end>,Default,,0,0,0,,<text>`, các dòng nối `\N`.
  Escape: `\` → `\`+U+2060 (word joiner, để không thành mã ASS), `{` `}` thêm `\`.
  Ngắt dòng: ước lượng bề rộng Latin 0,55 em, CJK (≥ U+2E80) 1 em, dấu kết hợp 0; tối đa `width×0,9/fontSize` em mỗi dòng; dài hơn thì tách **tối đa 2 dòng** gần giữa (ưu tiên ranh giới từ nếu cách giữa ≤ `max(3, n/5)`). Song ngữ: mỗi ngôn ngữ ngắt riêng (dịch trước, nguồn sau). Không cắt bớt chữ.
- Kiểu chữ mặc định: font `Segoe UI`, **5%** chiều cao, trắng `FFFFFF`, hộp nền bật, lề dưới **6%**; kiểm: tên font chỉ chữ/số/dấu cách/`-` (≤ 100 ký tự), màu 6 hex, cỡ 1–15% (UI 3–8%), lề 0–30%.
  Font lấy từ `%WINDIR%\Fonts` (không có cơ chế dự phòng khác).
- Mã hóa: `-ss` (nếu > 0) **trước** `-i`, `-t`, `-map 0:V:0 -map 0:a:0? -sn -dn`, `-pix_fmt yuv420p`; `-map_metadata -1 -metadata:s:v:0 rotate=0`; HEVC MP4 thêm `-tag:v hvc1`; MP4 thêm `-movflags +faststart`.
  CRF/CQ theo bảng (Nhỏ/Cân bằng/Cao): `h264_nvenc` 31/25/19, `hevc_nvenc` 34/28/22, `libx264` 29/23/18, `libx265` 32/26/20 (NVENC `-rc vbr -b:v 0 -cq`, CPU `-crf`; preset `p4` NVENC, `medium` CPU).
  Âm thanh AAC 96 kbps (nếu nguồn 90–100 kbps) hoặc 64 kbps; burn-in **copy** audio nếu nguồn đã là AAC. Kích thước: không bao giờ phóng to, giữ tỉ lệ, làm chẵn, tối thiểu 2.
- Chọn encoder (`EncoderSelector`): H.264 → `h264_nvenc` rồi `libx264`; H.265 → `hevc_nvenc` rồi `libx265`. Mỗi ứng viên có trong `ffmpeg -encoders` được **thử thật** bằng
  `-f lavfi -i color=c=black:s=256x256:r=30 -frames:v 2 -an -pix_fmt yuv420p -c:v <enc> -f null -` (timeout 15 s; **256×256** vì NVENC từ chối khung nhỏ hơn ~145×49). **Không có dự phòng giữa chừng**: NVENC đã chọn mà lỗi lúc chạy thật thì job thất bại.
- Tiến độ: đọc `-progress pipe:1` (`out_time_us`, `speed`), báo ≤ 10 Hz, `fraction = clamp(processed/duration, 0, 0.99)`; **1.0 chỉ phát sau khi ffprobe xác minh đầu ra**.
  Ghi ra `attempt-N.partial` (N=1..3) → ffprobe (rộng/cao ≥ 2, thời lượng > 0, size > 0) → `File.Move(→ video.mp4|mkv, overwrite:false)` → mới đánh dấu Ready. Vòng giám sát 100 ms dừng ffmpeg nếu vượt hạn mức đĩa. Hủy: xóa file dở, nguồn giữ nguyên.
- Bản ffmpeg đi kèm: bản **GPL** đầy đủ (có NVENC, libx264/265, libass); xem `THIRD_PARTY_NOTICES.md`.

---

## 11. Bảo mật và riêng tư (mọi thứ đều có chủ đích)

- Pipe chỉ người dùng hiện tại, tên ngẫu nhiên, `FirstPipeInstance` (chống chiếm), token 32 byte so sánh thời gian hằng; không cổng mạng; token truyền qua argv chứ không qua môi trường.
- Worker/host **không log transcript hoặc khóa**, không chuyển tiếp stdout/stderr, lỗi hiển thị chỉ là mã đã lọc + thông điệp cố định.
- Khóa API: DPAPI `CurrentUser`, UI không giữ khóa, không có trong URL; dịch đám mây **chỉ gửi văn bản** (không âm thanh, không thuật ngữ không khớp).
- Chống đường dẫn nguy hiểm: model/đích ghi qua liên kết/junction bị từ chối; tên file model whitelist; revision/repo/allowPatterns được kiểm; ghi file luôn `CreateNew` + staging + commit nguyên tử, không ghi đè artifact đã chia sẻ.
- Nội dung do model sinh ra luôn là **dữ liệu** (cue), không bao giờ được thực thi/diễn giải thành lệnh.

---

## 12. Bảng hằng số (đã đối chiếu mã)

| Hạng mục | Giá trị | Vị trí |
| --- | --- | --- |
| Khung tối đa | 256 KiB | `AiProtocol.cs:27`, `protocol.py` |
| Hàng đợi worker | lệnh 64 / sự kiện 256; ≤ 4096 command/phiên | `protocol.py` |
| Kết nối/bắt tay | 15 s | `AiWorkerHost.cs:31` |
| Rảnh → tắt worker | 60 s | `AiWorkerHost.cs:35` |
| Timeout lệnh thường / job | 2 phút / 24 giờ | `AiWorkerHost.cs:32-33` |
| Chờ `JobCancelled` rồi giết | 2 s | `AiWorkerHost.cs:34` |
| Job Object | `KILL_ON_JOB_CLOSE` (0x2000) | `AiProcessJob.cs:20` |
| Cue tối đa | 12 s (12.000.000 µs) | `asr.py:11`, `SubtitleService.cs:151` |
| Lọc segment | `no_speech_prob>0.6` hoặc `avg_logprob<-1.0` | `asr.py:50` |
| Whisper VAD (file) | `min_silence_duration_ms=500` | `asr.py:199` |
| Chunk giải mã | ≤ 30 s, 16 kHz mono | `asr.py` |
| Gộp cue ngắn | <1 s; hở ≤ 0,6 s; tổng ≤ 8 s | `cuemerge.py:7-9` |
| NLLB | câu ≤ 384 token; cache LRU 2048 | `mt.py:35,86` |
| Qwen | `max_length` 96 → 160 nếu > 64 token | `mt.py:154` |
| Thuật ngữ | ≤ 2000 mục; 80 ký tự; 128 KiB/ chunk 64 | `Glossary.cs:23`, `WorkerGlossary.cs` |
| Dịch đám mây | timeout 10 s; 2 lần; nghỉ 300 ms | `CloudTranslationClient.cs` |
| Dịch live | 3 s/cue | `LiveSubtitleService.cs:13` |
| Hạn mức Google miễn phí | 500.000 ký tự/tháng | `TranslationUsageMeter.cs:31` |
| Live: hàng đợi host | 320.000 byte (10 s) | `LiveSubtitleService.cs:9` |
| Live: backlog worker | 8 s hoặc 512 khối | `live.py:26` |
| Live: partial | ≥ 0,7 s; cửa sổ 8 s cuối | `live.py:256` |
| Live: kết thúc utterance | im lặng ≥ 500 ms, chốt sớm khi hết câu, tối đa 10 s | `live.py` |
| Live: RMS dự phòng | ≥ 300 | `live.py:103` |
| Ngân sách đầu ra job file | 16 MiB (cue ≤ 4 MiB, ≤ 100.000) | `SubtitleService.cs:12` |
| Lưu giữ artifact | ≥ 24 giờ | `SubtitleService.PublishAsync`, `Policies.cs` |
| Cảnh báo cue (editor) | < 0,3 s hoặc > 12 s hoặc chồng lấn | `CueEditorViewModel.cs` |
| Undo | 100 bước (1–200) | `CueEditorViewModel.cs` |
| Video: số cue tối đa | 50.000 | `SubtitleMediaPolicy.cs` |

---

## 13. Lộ trình port đề xuất

**Giữ nguyên (giá trị cao, ít phụ thuộc UI):**
1. Thư mục `workers/ai/neve_ai/` + `requirements.txt` + `Install-AiRuntime.ps1` (worker độc lập, đã có test `workers/ai/tests`, chạy bằng `run_tests.ps1`, không cần model/GPU/mạng).
2. Hợp đồng `contracts/Ai/README.md` và các kiểu `AiContracts/LiveContracts/TranslationContracts` — là giao diện cố định giữa host và worker.
3. `AiProtocol`, `AiWorkerHost`, `AiProcessJob`, `AiRuntimeLocator`, `ModelManager` + `model-manifest.json` — có thể tái dùng nguyên khối (phụ thuộc `IArtifactStore`/`EntityId` chỉ ở rìa).
4. `SubtitleTimeline`, `SubtitleExporter`, `Glossary*`, `SubtitleMediaPolicy`, `SubtitleAssWriter`, `MediaCommandBuilder` — logic thuần, kiểm thử được độc lập.

**Thay thế/điều chỉnh tùy app đích:**
- Kho artifact SQLite + lease + admission/quota (`IArtifactStore`, `JobAdmissionService`, `ManagedRoots`): app đích có thể dùng cơ chế riêng; giữ *nguyên tắc* (ghi `CreateNew` + staging + commit nguyên tử, bản bất biến, không ghi đè).
- WPF UI (editor, overlay, cài đặt model/khóa): viết lại theo framework đích; giữ các quy tắc ở mục 9.4 và 6.6.
- Bắt âm thanh Windows (NAudio/WASAPI/process loopback): chỉ cần nếu có live; phần còn lại độc lập nền tảng ngoại trừ worker (Windows named pipe, `os.add_dll_directory`, Job Object).
  Port sang Linux/macOS cần thay: named pipe (→ Unix domain socket), Job Object (→ process group/cgroup), DPAPI (→ keyring), DLL CUDA (→ wheel/driver tương ứng).

**Thứ tự triển khai khuyến nghị:** (1) worker + host + tạo phụ đề file NLLB/Whisper small CPU (mục 3, 4, 7, 8) → (2) quản lý model + hồ sơ GPU/CPU (7.3–7.4) → (3) editor + xuất SRT/VTT (9, 10.1) →
(4) dịch Qwen hai pha + thuật ngữ (5.3, 5.6) → (5) video mềm/cứng (10.2–10.4) → (6) dịch đám mây (5.4) → (7) live (6) → (8) tự động sau quay (8.3).

---

## 14. Bẫy và lưu ý đã gặp (đọc kỹ trước khi sửa)

1. **Hủy = giết tiến trình model**; sau hủy luôn phải nạp lại model. Đừng thiết kế UI giả định "tạm dừng/tiếp tục" cho job file.
2. **Đừng nạp thư viện nặng ở tiến trình điều khiển**; để `CancelJob`/`Shutdown` luôn phản hồi.
3. **`PollingPipe`** (thăm dò `PeekNamedPipe` mỗi 3 ms) tồn tại vì đọc chặn trên handle đồng bộ làm tắc ghi từ luồng khác trên Windows; đừng đổi sang đọc chặn.
4. **Không băm lại model nhiều GB mỗi lần liệt kê/khởi động** (đã từng làm live trông như treo). Chỉ băm khi cài và khi người dùng chọn xác minh.
5. **Gán tiến trình vào Job Object trước khi gửi lệnh có thể sinh tiến trình engine**; thất bại gán = hủy khởi chạy.
6. **Đừng chuyển tiếp stdout/stderr** của worker (có thể chứa nội dung phụ đề).
7. **`LoadModels` chịu timeout 2 phút** như lệnh thường: đĩa chậm + model lớn có thể bị hết hạn — cân nhắc tăng khi port.
8. **Thiếu CUDA được nhận biết bằng tiền tố thông điệp** trong host — mong manh; nên tách cờ có kiểu.
9. **PyAV phải giữ `av==16.0.1`** (ghi trong `requirements.txt`).
10. **NVENC từ chối khung rất nhỏ**: thử encoder bằng khung ≥ 256×256, và không có dự phòng nếu NVENC hỏng giữa chừng.
11. **Liên kết (junction/symlink)** trên đường dẫn model/đầu ra phải bị từ chối ở mọi tổ tiên trước khi ghi/xóa.
12. **Cue do người sửa phải luôn thắng** cue do AI sinh khi chạy lại; nếu không người dùng mất công sửa.
13. **Qwen cần VRAM sau khi giải phóng ASR** — nếu OOM ở pha 2, giữ cue gốc, đừng chạy lại ASR.
14. **Live trên loopback hệ thống**: WASAPI ngừng gửi dữ liệu khi không phát tiếng — neo lại timeline khi khoảng cách > 50 ms (đã xử lý trong `PcmNormalizer`).
15. **Overlay live phải loại khỏi ảnh chụp/quay** (`WDA_EXCLUDEFROMCAPTURE`) nếu app cũng có chức năng quay, nếu không phụ đề sẽ lọt vào video.
16. Khi đã dùng **Controlled Folder Access** của Windows Defender, ghi vào `Pictures` có thể bị chặn: luôn cho người dùng chọn thư mục khác và báo lỗi rõ (bài học từ hộp thoại lưu ảnh).

---

## 15. Những gì chưa được nghiệm thu (đừng coi là đã đảm bảo)

Theo `workers/ai/README.md` và quá trình phát triển, các hạng mục sau **chỉ được kiểm bằng engine/fake giả**, chưa nghiệm thu bằng dữ liệu thật:
- Chất lượng nhận dạng tiếng thật (nhạc, im lặng, biên chunk), ngưỡng lọc `no_speech/avg_logprob` cần tinh chỉnh.
- Chất lượng dịch en→vi, zh→vi (ngữ cảnh, tên riêng, số viết bằng chữ); đỉnh VRAM Qwen trên GPU 6 GB; tốc độ thực.
- Độ trễ GPU của live; tích hợp named pipe đầy đủ trong mọi tình huống; hủy native trong ~1 s trên máy thật.
- Tải model từ Hugging Face thật (revision ghim, đối chiếu băm) khi có mạng; PTS lệch/edit-list với PyAV thật.
Bộ test đã có: Python 307 test (không cần model/GPU/mạng), C# `tests/NeveMedia.Tests` (Ai*, Live*, Glossary*, CueEditor*, SubtitledCommand*) — nên port theo từng mô-đun để giữ nguyên hành vi.

---

*Tài liệu được tạo từ khảo sát mã nguồn NeveMedia 1.0.7 ngày 2026-12-10; nếu mã nguồn đổi, mã nguồn là nguồn sự thật.*
