# NeveMedia AI worker v1 — M3a / M3b-0 / M3b-1

Worker Python tùy chọn cho phụ đề offline. Chỉ thay đổi `workers/ai/**`;
không thay chữ ký M3a, C#, solution, PoC hay bộ tài liệu trạng thái của orchestrator.
Hợp đồng: [AI v1](../../contracts/Ai/README.md),
[AiContracts.cs](../../src/Application/Ai/AiContracts.cs).

## Chạy và kiểm tra

Từ root repo, dùng Python 3.12 venv dev đã có; không cần cài thêm package để chạy test:

```powershell
./workers/ai/run_tests.ps1
# Hoặc chọn runtime khác đã có các dependency:
./workers/ai/run_tests.ps1 -Python 'C:/path/to/python.exe'
```

Lệnh script thực thi, với cwd `workers/ai`:

```powershell
python -B -m unittest discover -s tests -p 'test_*.py' -v
```

Host tạo pipe Windows byte-mode với ACL current-user trước, sinh token 32 byte ngẫu nhiên,
khởi chạy bằng argv riêng (không ghép shell), cwd `workers/ai`:

```powershell
python -B -m neve_ai --pipe NeveMedia.Ai.<random-id> --token <64-hex>
```

Token là giá trị thực do host tạo, không phải literal ví dụ phía trên. Không chạy worker
một mình để tạo phụ đề: file/job/model đi qua pipe host đã xác thực. Worker không mở cổng mạng.
Inference chỉ dùng model local; chỉ `DownloadModel` mới gọi Hugging Face theo yêu cầu host.
`requirements.txt` ghim đúng phiên bản đã đọc trực tiếp từ venv ngày 2026-11-27,
đặc biệt **giữ av==16.0.1**. Không có thao tác pip install, tải model hay gọi GPU thật trong đợt G1.

## Cấu trúc

| File | Vai trò |
| --- | --- |
| `neve_ai/__main__.py` | CLI, mở `\\.\pipe\<name>` bằng FileIO nhị phân unbuffered |
| `neve_ai/protocol.py` | NDJSON, envelope/token/session/sequence, reader/writer riêng, command controller, model process |
| `neve_ai/runtime.py` | Phiên bản package, CUDA DLL wheel, CUDA count, nvidia-smi argv + timeout |
| `neve_ai/models.py` | Snapshot theo revision, tiến độ byte, SHA-256, giới hạn một ASR + một translator, unload/gc |
| `neve_ai/asr.py` | PyAV PTS → PCM 16 kHz mono, faster-whisper adapter, cue rules |
| `neve_ai/mt.py` | NLLB/Qwen CT2, tokenizer local, LRU cache, kiểm số/tên |
| `neve_ai/job.py` | Pipeline trên một thread, engine Protocol, progress/RTF, streaming CueFinal |
| `neve_ai/live.py` | MTA1 reader, queue drop-oldest, VAD, partial/final/gap, dịch final và trạng thái live |
| `neve_ai/errors.py` | Lỗi công khai đã loại nội dung nhạy cảm, OOM/CUDA/computeType |
| `tests/test_*.py` | unittest, fake engine/decoder/transport/model/download; process con giả không hợp tác |

## Quyết định tích hợp với G2

- Theo bảng command AI v1 và host C# hiện tại: **host gửi Hello trước**, sequence 0,
  session thật; worker echo token + correlation bằng messageId Hello, sau đó WorkerReady sequence 1.
  Hai chiều tăng sequence độc lập từ 1. Lớp Session cũng kiểm được handshake worker-first kiểu Recorder,
  nhưng executable AI chỉ chạy host-first, tránh race giữa hai phía.
- **Mọi event của tác vụ**, gồm CueFinal/JobProgress/DownloadProgress/Warning, dùng
  `correlationId=command.messageId`. Đây là cách host AI định tuyến callback streaming.
  Worker không sửa hợp đồng hoặc code G2.
- Frame tối đa 262144 byte **trước LF**, tính cả CR nếu có. Từ chối BOM, UTF-8 lỗi,
  duplicate JSON key, NaN/Infinity, EOF giữa frame, version/session/sequence sai.
  Một reader và một writer riêng; queue hữu hạn (64 command, 256 event).
  Host ngừng đọc lâu khiến queue đầy thì đóng phiên, không giữ buffer vô hạn.
- Lệnh lạ trả `JobFailed UnknownCommand terminal=false`. Cùng messageId không thực thi lại;
  trả `DuplicateCommand` (không replay các event transcript). Tối đa 4096 command/session.
- Runtime model là **process con tồn tại qua các job**, chỉ chạy pipeline trên một thread.
  CancelJob ngắt process native bằng terminate/kill có deadline dưới khoảng 1 giây;
  cue đã gửi vẫn hợp lệ. Đổi lại **model bị unload**, phát Warning `ModelsUnloadedAfterCancel`;
  phải LoadModels lại trước job sau. Không chạy nhiều job đồng thời (`Busy`).
- CancelJob nhắm `jobId` của TranscribeFile; với DownloadModel dùng `jobId=modelId`.
  Host G2 hiện lấy jobId từ payload gốc khi hủy; DownloadModel không có trường này nên
  **Claude cần đối chiếu nhánh hủy download** (gửi modelId hoặc đóng/kết thúc cả process tree).
- Shutdown thử unload/thoát child khi rảnh, sau đó terminate/kill có giới hạn nếu cần.
  Mất control pipe thì dừng model child và thoát; không để native inference giữ pipe reader.

## Làm nóng worker khi mở tab phụ đề

Sau `Hello`/`WorkerReady`, host có thể gửi `Warmup` với payload `{}` ngay khi mở tab phụ đề,
trước khi người dùng bấm Bắt đầu. Đây là lệnh bổ sung; các lệnh và trường phản hồi cũ giữ nguyên.
Phần nối sự kiện mở tab ở C# do host tích hợp riêng; thay đổi này chỉ ở worker.

- Lần đầu khởi chạy process model nếu cần, rồi import bằng một thread nền **trong process đó**:
  `ctranslate2`, `faster_whisper`, `faster_whisper.vad`, `onnxruntime`, `tokenizers`, `av`, `numpy`.
  Gọi `configure_cuda()` trước các import để đăng ký DLL; tạo `SileroGate` chỉ để chuẩn bị options/hàm,
  không chạy VAD, tạo ONNX session hay nạp weights ASR/MT. Không mở model/GPU hoặc cấp VRAM chủ động.
- Trả `WarmedUp {"seconds": <thời gian thực hiện>}` theo correlation của lệnh `Warmup`.
  Nhiều lệnh đến khi đang làm nóng cùng chờ một lượt; mỗi lệnh nhận một phản hồi.
  Gọi lại sau khi xong trả ngay kết quả đã lưu (seconds của lượt đầu), không import lại.
  Kết quả lưu chỉ có hiệu lực trong vòng đời process model; cancel/crash tạo lại process thì làm nóng lại.
- Import lỗi vẫn thử các thư viện còn lại, phát `Warning` với code `WarmupFailed`, sau đó
  `WarmedUp {"seconds": ..., "failed": true}`. Không phát `JobFailed` cho warmup.
  Lỗi làm nóng không ngăn host thử `LoadModels`.
- Warmup không chiếm `Controller.active`, không đặt worker thành bận, không giữ hoặc reset idle timeout.
  Worker Python hiện không sở hữu bộ đếm idle; host tiếp tục dùng timeout rảnh hiện có.
  `LoadModels` đến trong lúc này được nhận bình thường và chờ Event trong process model;
  vòng lệnh control vẫn nhận Shutdown/CancelJob, handshake không phụ thuộc import nặng.
- `ModelsLoaded` giữ `asrLoadSeconds`, `translatorLoadSeconds`, `vramMiB` ở cấp payload và bổ sung
  `timings: {"asrLoadSeconds": ..., "translatorLoadSeconds": ...}` với cùng giá trị.
  Thời gian nạp không tính khoảng chờ warmup; chưa tách `importSeconds` khỏi constructor.

Test startup gồm fake import/model, tokenizer.json tối giản thật nếu runtime có `tokenizers`,
và subprocess dùng các import native thật để bắt mọi import `transformers` trên đường NLLB/ASR/live/warmup
(bỏ qua kiểm native nếu runtime thiếu thư viện). Không nạp weights, không tải model hay cài package.
Test NLLB cũ chỉ đổi fake encode sang `.tokens` và ánh xạ `token_to_id`; test Qwen giữ nguyên.
So sánh token với `AutoTokenizer` trên model NLLB thật và benchmark cold start cần Claude kiểm riêng;
tokenizer.json tối giản chỉ xác nhận hợp đồng API và cách ghép/bỏ special token.

## ASR, thời gian và dịch

- `TranscribeFile` mặc định gộp cue ngắn **trước khi dịch và phát CueFinal** (NLLB inline và Qwen hai pha).
  Cue ngắn: dưới 1 giây hoặc dưới 3 ký tự nội dung zh/ja/ko/th, dưới 2 từ với ngôn ngữ khác.
  Giữ tối đa một cue chờ; ưu tiên gộp vào cue trước, rồi cue sau, cùng ngôn ngữ,
  gap ≤0,6 giây và tổng thời lượng ≤8 giây (cue riêng vẫn theo giới hạn 12 giây của CueRules).
  Giữ id/start của cue đầu, end của cue cuối; nối zh/ja/ko/th không thêm khoảng trắng,
  ngôn ngữ khác bằng một khoảng trắng, bỏ dấu câu lặp tại chỗ nối.
  Xả cue chờ khi hết audio hoặc hủy; có yêu cầu dịch thì cue xả khi hủy giữ `translationPending`.
  Khóa boolean tùy chọn `mergeShortCues=false` giữ cách phát/dịch từng cue cũ. Live không dùng bộ gộp này.
- PyAV mở file **chỉ đọc**, audioStreamIndex là index stream tuyệt đối; mặc định audio đầu tiên.
  Chỉ nhận path là file local tồn tại. PTS được trừ container start_time (fallback stream start_time
  nếu container không có), giữ độ trễ audio tương đối với video; không gán timestamp từ thời gian seek yêu cầu.
  Decode tuần tự để bỏ preroll chính xác; range gần cuối file lớn sẽ phải đọc phần đầu.
  PCM được cắt startUs/endUs theo sample; PTS thiếu → lỗi, PTS gap → chia chunk.
  Giữ tối đa 30 giây PCM/chunk, không decode cả video vào RAM. Cue phát từng segment sau khi model trả,
  không đợi hết file; thời gian có cue đầu vẫn phụ thuộc cửa sổ decode/ASR.
- Whisper dùng task `transcribe`, VAD min_silence_duration_ms=500, beam 1,
  condition_on_previous_text=False, word_timestamps=True. Cue trim, không âm,
  tăng theo start, tối đa 12 giây, chia tại dấu câu/khoảng lặng/từ; loại trùng overlap
  theo text và timestamp, giữ lặp thật ở thời gian khác. Ngưỡng lọc bảo thủ:
  no_speech_prob > 0.6 **hoặc** avg_logprob < -1.0 → bỏ; cần tune trên tiếng thật.
- JobProgress gộp toàn pipeline tối đa 10 Hz, có processedUs, stage, cueCount và RTF.
  JobDone mang detectedLanguage (null nếu không xác định được) và RTF tính theo media đã xử lý.
- NLLB CT2 int8 CPU là baseline ADR-5. `tokenizers.Tokenizer.from_file` đọc `tokenizer.json` local;
  thiếu file → `ModelMissing` tiếng Việt, không tải hay chạy Python từ repo model.
  Input chính xác: `[src_code] + tokenizer.encode(text, add_special_tokens=False).tokens + ["</s>"]`.
  Output bỏ tiền tố ngôn ngữ đích, đổi từng token bằng `token_to_id`, rồi `decode(ids, skip_special_tokens=True)`.
  Constructor vẫn cho tiêm `tokenizer` và `model_factory`; test cũ tiêm qua thuộc tính cũng tiếp tục dùng được.
  Chỉ Qwen import `transformers.AutoTokenizer`, lazy trong constructor để giữ `apply_chat_template`.
  Source token map có zh/en/vi/ja/ko/fr/de/es/ru/th/id; đích Việt dùng `vie_Latn`.
- NLLB không phải model instruction: dịch từng cue độc lập, target_prefix chỉ chứa mã ngôn ngữ đích.
  Không đưa cue trước vào model; pipeline vẫn truyền tối đa 2 cue context theo chữ ký hiện có.
  Câu hiện tại tối đa 384 token, input ≤512, decode ≤256, beam 1.
- Cache LRU tối đa 2048 theo `(source ISO, target ISO, sourceText)`; không cache lỗi, xóa khi unload.
  Cache cố ý bỏ qua context theo khóa v1 được yêu cầu. Số dạng chữ số được so multiset, và acronym/
  tên mixed-case/tên Latin nhiều từ được bảo vệ theo heuristic. Sai/thiếu/thêm số, tên được bảo vệ
  bị mất, dịch rỗng hoặc quá dài → translatedText=null, translationPending, Warning.
  Những lỗi dịch khác cũng giữ pending; OOM trả JobFailed OutOfMemory, giải phóng model, không crash controller.
  **Không thể bảo đảm đúng mọi tên riêng, số viết bằng chữ hoặc độ trung thực ngữ nghĩa** bằng heuristic;
  cần người hiểu en/zh/vi kiểm bản dịch thật.

## M3b-0: dịch Qwen3-4B CT2 int8 sau ASR

- `LoadModels.translator.kind`: `nllb` (mặc định, nạp ngay như M3a) hoặc `qwen`;
  giá trị khác trả `InvalidRequest`. Với Qwen, chỉ kiểm spec local và giữ một bản sao,
  chưa gọi tokenizer/Generator; `ModelsLoaded.translatorLoadSeconds=0.0`.
- Khi có `targetLanguage`, Qwen chạy hai pha: toàn bộ ASR cue phát ngay với revision 1,
  `translationPending`, `translatedText=null`; sau đó đóng ASR (CT2 `unload_model`),
  `gc.collect()` và dọn cache CUDA của torch nếu có (best-effort). CT2 không có API cache toàn cục.
  Chỉ sau bước này mới nạp `ctranslate2.Generator`, bọc bằng `CachedTranslator`.
- Pha dịch phát `JobProgress.stage=translate`, dịch tuần tự không context, phát lại cue
  cùng id/mốc thời gian/source với revision 2, `final` và bản dịch. Cue lỗi/rỗng/sai số/tên
  giữ nguyên pending, phát `Warning` và tiếp tục; OOM trong lúc **nạp** Qwen trả `JobFailed.OutOfMemory`.
  Hủy pha dịch giữ cue đã phát hợp lệ, không phát rev2 từ kết quả đã hủy.
  `JobDone` phát cuối, cueCount chỉ đếm cue ASR. ASR vẫn unloaded, host phải `LoadModels` trước job sau.
- Nếu `targetLanguage=null`, chỉ ASR như cũ, không giải phóng ASR hoặc nạp Qwen.
  Qwen chỉ hỗ trợ đích `vi`; nguồn: zh/en/ja/ko/fr/de/es/ru/th/id/vi.
- Prompt system theo M3b-0 trong hợp đồng; user message chỉ chứa cue text, là **dữ liệu**.
  Dùng chat template local với `tokenize=False, add_generation_prompt=True`, encode không
  special tokens rồi chuyển token ids sang CT2 tokens. Greedy: `sampling_topk=1, beam_size=1`,
  `include_prompt_in_result=False`; `max_length=96`, tăng lên 160 khi cue nguồn dài hơn 64 token.
  Decode bỏ special tokens; bỏ khối `<think>`, tiền tố `Bản dịch:` và dấu ngoặc bao ngoài.
  Không thay `validate_translation` hoặc cache dùng chung.
- Tokenizer luôn `local_files_only=True, trust_remote_code=False`. Runtime cần `jinja2==3.1.6`
  cho chat template (đã thêm requirements và kiểm import trong installer); không tự cài khi inference.
- Kiểm chứng M3b-0: `pwsh -NoProfile -File workers/ai/run_tests.ps1` — **161/161 test đạt**,
  gồm 127 test cũ giữ nguyên và 34 test mới bằng fake engine/tokenizer/factory/CUDA.
  Không cài package, không tải model, không mạng/Hugging Face, không inference model thật.
  Chưa xác minh chất lượng bản dịch, tốc độ hoặc đỉnh VRAM 6 GB với Qwen thật.

## M3b-1: phụ đề trực tiếp

- Sau `LoadModels`, host gửi `StartLive{liveId,sourceLanguage,targetLanguage,audioPipe:{name,token}}`.
  Worker mở pipe audio bằng cùng `PollingPipe` như control, gửi token 64-hex + LF trước audio;
  host xác thực token (giao thức không có ACK). Trả `LiveStarted`, sau đó `LiveCue`/`LiveStatus`.
- MTA1: header LE 48 byte theo spec 12.5; PCM16 mono 16000 Hz, tối đa 32000 byte/block.
  EOF giữa header/payload hoặc header sai → `JobFailed AudioProtocol`; EOF sạch kết thúc utterance.
- Reader và inference chạy riêng trong model process. Queue ≤8 giây và ≤512 block;
  quá giới hạn bỏ block cũ nhất, gộp khoảng bỏ thành cue `gap`, Warning `LiveBacklog`, state `degraded`.
  Sequence/PTS gián đoạn đóng utterance, phát gap + `AudioGap`. Audio không ghi xuống đĩa.
- Silero VAD dùng asset đã cài của faster-whisper; thiếu runtime/asset thì dùng RMS gate.
  Live ASR không chạy lại VAD bên trong Whisper; beam 1, task `transcribe`, cố định ngôn ngữ sau lần nhận diện đầu.
  VAD xét từng 100 ms kèm 1,5 giây trước đó; khi bắt đầu có tiếng, ghép thêm tối đa 0,6 giây âm thanh ngay trước.
  Partial chỉ khi text đổi, cách nhau ≥700 ms; cùng id/tăng revision. Im lặng ≥500 ms hoặc đủ 10 giây → final.
  Hai lần nhận dạng liền nhau cùng thấy hết câu tại một thời điểm → chốt câu đó ngay, phần còn lại mang id mới; quá 7 giây
  không nghỉ thì cắt ở dấu câu hoặc giữa hai từ. Câu kiểu "Thank you" khi hầu như không có tiếng nói (<0,5 giây) bị bỏ.
  Buffer utterance ≤10 giây, partial window ≤8 giây; thời gian lấy từ header, bỏ phần im lặng cuối khỏi cue.
- Có target thì dịch mọi final; partial kèm bản dịch xem trước nếu máy dịch nhanh (≤0,5 giây) và backlog ≤1,5 giây; backlog >3 giây
  thì ngừng partial. NLLB dịch từng câu một (đưa nhiều câu cùng lúc model bỏ bớt câu). Live vẫn nhận bản dịch bị kiểm tra
  tên/số của file từ chối, trừ khi chữ số trái với câu gốc. Lỗi dịch hoặc thiếu translator → `translationPending`,
  `translatedText=null`, Warning. Qwen bị từ chối cho live (`InvalidRequest`).
- `StopLive{liveId}` đóng pipe và hủy buffer; `LiveStopped.cueCount` đếm final/pending/gap, không đếm partial.
  EOF audio tự phát `LiveStopped`; StopLive lặp cho phiên vừa dừng trả lại kết quả. File/live và load/unload loại trừ nhau (`LiveBusy`).
  Native inference không chịu dừng sẽ bị terminate trong khoảng 1 giây; cần `LoadModels` lại sau Warning `ModelsUnloadedAfterCancel`.
  Shutdown/EOF control cũng dừng live và đóng process/pipe. Test dùng fake engine/PCM/pipe, không model/mạng;
  chất lượng tiếng thật, độ trễ GPU và tích hợp named pipe với host vẫn cần nghiệm thu thực tế.

## Tải model và quyền sở hữu output

DownloadModel chỉ nhận repo `owner/name`, commit/tag cố định do host quản lý; từ chối alias
main/master/HEAD/latest/dev/develop/stable và revision chứa path. Host nên dùng SHA commit trong manifest;
worker không thể chứng minh một tag trên server sẽ không bị chủ repo di chuyển về sau.
Target phải mới hoặc rỗng, không ghi đè model đã cài. Snapshot nhận revision/local_dir/allow_patterns;
tqdm tùy biến đếm byte reconstruction (không cộng trùng transfer), cập nhật ≤10 Hz,
hash SHA-256 từng file theo block có check hủy, bỏ metadata `.cache` khỏi danh sách.
DownloadDone chỉ phát sau khi hash xong toàn bộ; host phải đối chiếu manifest size/hash trước Installed.
Hủy giữ staging dở dang cho host quản lý; worker không xóa file để cleanup.

Worker **không ghi file transcript, không sửa nguồn, không tạo metadata artifact hay chạm clipboard**.
Cue chỉ đi qua pipe; host G2 chịu trách nhiệm tạo artifact mới, ParentId=nguồn,
ManagedTemporary, retain 24 giờ, và không ghi đè output đã chia sẻ. Không ghi transcript/token vào stdout/log;
lỗi native chỉ trả mã và thông báo cố định. nvidia-smi dùng argv list + timeout + CREATE_NO_WINDOW,
không shell; mất nvidia-smi vẫn probe CPU được. Handle os.add_dll_directory giữ sống suốt process.

## Kết quả kiểm chứng G1 và bàn giao

- Python dev đã chạy được trong sandbox: 3.12.4; phiên bản dependency được đọc live từ metadata.
- `./workers/ai/run_tests.ps1`: **127/127 unittest đạt, 0 skip (1,390 s)**, không model/GPU/mạng/FFmpeg/GUI/capture;
  fake transport kiểm partial reads/writes, handshake, framing 256 KiB, unknown, cancel và pipe loss.
  Spawn process thật chỉ chạy engine giả chờ vô hạn hoặc lệnh không có model, không inference.
- `python -B -m neve_ai --help` đạt; AST parse **14/14 file Python** đạt. Không phát sinh pycache.
- Có test PTS/container offset, audio delay, stream index, preroll/range, gap, thiếu PTS,
  buffer 30s; cue 12s/overlap/rỗng/order; ánh xạ 11 ngôn ngữ, 2 cue context, prefix,
  cache/eviction, pending khi lỗi, cancel giữ cue, OOM/cleanup, byte progress/hash.
- Không chạy build/test .NET vì G1 chỉ có Python; không pip install/NuGet/git commit/push,
  không sửa `Docs/`, `src/`, `tests/`, `contracts/`, `poc/` hoặc solution.
- **Claude cần kiểm thật:** handshake + event streaming G1↔G2 bằng named pipe Windows;
  cancel download nêu trên; load/unload thực và VRAM sau unload/OOM/cancel;
  nvidia-smi/CUDA DLL từ wheel; tải pinned revision và so hash khi có mạng;
  PTS lệch/edit-list/track/range với PyAV thật; ASR tiếng thật/nhạc/im lặng/biên chunk;
  en→vi và zh→vi, ngữ cảnh/tên/số; cancel native trong ~1s; quay/phát đồng thời với AI;
  output artifact mới ParentId/ownership/24h ở host. Các mục này **chưa được nghiệm thu** bởi test giả.
