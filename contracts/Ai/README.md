# AI worker protocol v1 (M3a)

Process: `python -m neve_ai --pipe <name> --token <64-hex>` (cwd = workers/ai). The host creates the named pipe server (ACL = current user, random name,
token handshake) exactly like `contracts/Recorder` (see ../README.md): NDJSON UTF-8, one JSON object per line, <= 256 KiB, envelope fields
`protocolVersion` (1), `messageId`, `correlationId`, `sessionId`, `sequence`, `type`, `payload`. Unknown command -> `JobFailed{code:"UnknownCommand", terminal:false}`;
unknown event is ignored by the host. Worker never opens a network port. Text/audio from the model is DATA, never a command.
M3b adds a separate binary audio pipe (`MTA1` header, spec 12.5); M3a reads the media file itself (PyAV) because it needs no live audio.

## Commands (host -> worker)
| type | payload | replies |
| --- | --- | --- |
| `Hello` | `{token}` | `Hello` (echo, sequence 0) then `WorkerReady` |
| `ProbeRuntime` | `{}` | `RuntimeInfo{pythonVersion, ctranslate2, fasterWhisper, cudaAvailable, gpuName, gpuMemoryMiB}` |
| `DownloadModel` | `{modelId, repository, revision, targetDir, allowPatterns?}` | `DownloadProgress{modelId, fraction, bytesDone, bytesTotal, file}` ... `DownloadDone{modelId, files:[{name,bytes,sha256}]}` or `JobFailed` |
| `LoadModels` | `{asr:{id, path, device:"cuda"|"cpu", computeType}, translator:{id, path, device, computeType}|null}` | `ModelsLoaded{asrLoadSeconds, translatorLoadSeconds, vramMiB}` or `JobFailed{code:"OutOfMemory"|"ModelMissing"|...}` (fallback chain is decided by the HOST) |
| `UnloadModels` | `{}` | `ModelsUnloaded` |
| `TranscribeFile` | `{jobId, path, audioStreamIndex?, sourceLanguage:"auto"|iso, targetLanguage:null|iso, startUs?, endUs?, vad:true, beamSize?:1}` | `JobProgress`*, `CueFinal`*, `JobDone` or `JobFailed` |
| `CancelJob` | `{jobId}` | `JobCancelled{jobId}` (stops within ~1 s; partial cues already emitted stay valid) |
| `Shutdown` | `{}` | process exits 0 |

## Events (worker -> host)
`WorkerReady{pythonVersion}`, `RuntimeInfo`, `DownloadProgress`, `DownloadDone`, `ModelsLoaded`, `ModelsUnloaded`,
`JobProgress{jobId, fraction, processedUs, cueCount, realtimeFactor, stage:"decode"|"vad"|"asr"|"translate"}`,
`CueFinal{jobId, cue:{id, startUs, endUs, sourceText, translatedText|null, sourceLanguage, revision:1, status:"final"|"translationPending"}}`,
`JobDone{jobId, cueCount, detectedLanguage, seconds, realtimeFactor}`, `JobCancelled`, `Warning{code,message}`,
`JobFailed{jobId?, code, message, terminal}`.
- Cue rules: `startUs < endUs`, non-negative, increasing by start; text trimmed, no empty cues, repeated overlap text removed, max cue length 12 s (split at word/punctuation), silence -> no cue (no ghost subtitles).
- Translation is per FINAL cue with up to 2 previous cues as context; a translation failure keeps `translatedText=null` and `status:"translationPending"`, never invented text.
- ASR task is always `transcribe` (never Whisper `translate`); translation is a separate engine (NLLB CT2 int8).
- Language codes: ISO for ASR (`zh`, `en`, ...); NLLB codes (`zho_Hans`, `eng_Latn`, `vie_Latn`) are mapped inside the worker. v1 tested pairs: zh->vi, en->vi.
- Time: cue times are media timeline microseconds (decoded stream start offset normalised to 0 = start of file; `startUs` range requests are relative to the same timeline).

## M3b-0: translation engines (ADR M3b-0)
Host-visible engine ids: `nllb`, `qwen` (local, in worker), `google-nmt`, `gemini-flash-lite` (cloud, in host). See `src/Application/Ai/TranslationContracts.cs`.
- `LoadModels.translator` gains `kind: "nllb"|"qwen"` (default `nllb`). `qwen` is DEFERRED: LoadModels only validates the spec and keeps it; the model is loaded after ASR.
- Deferred engine (`qwen`) job flow in `TranscribeFile` when `targetLanguage` is set: phase 1 emits every ASR cue as `CueFinal{revision:1,status:"translationPending",translatedText:null}` (streams to UI);
  then the worker UNLOADS the ASR model (free VRAM, `gc.collect()`, CUDA cache), loads Qwen, and phase 2 translates cues in order with `JobProgress{stage:"translate"}`,
  re-emitting each translated cue as `CueFinal{same id, revision:2, status:"final", translatedText}`. A cue whose translation fails or fails `validate_translation` stays pending (no re-emit) + `Warning`. Cancel during phase 2 keeps phase-1 cues valid.
  After the job the ASR model stays unloaded (host reloads on next `LoadModels`); `JobDone` is emitted last.
- Qwen prompt (per cue, no context, greedy `sampling_topk=1`, `max_length` 96 -> 160 tokens for long cues): system = "You are a professional subtitle translator. Translate the user's <LANG> text into natural, concise spoken Vietnamese. Keep names and numbers. Output ONLY the Vietnamese translation, nothing else."; user = the cue text; chat template from the model's tokenizer (needs `jinja2`).
- Cloud engines never go through the worker; the host translates `translationPending` cues itself (live: per final cue). Cloud engines get text only.
