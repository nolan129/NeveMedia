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
| `LoadTextTranslator` | `{translator:{id,path,kind:"nllb",device:"cpu",computeType:"int8"}}` | `ModelsLoaded` or `JobFailed`; unloads previous models, loads only installed NLLB-600M (no ASR, no download) |
| `TranslateText` | `{jobId,texts:[string,...],sourceLanguage:"auto"\|iso,targetLanguage:iso}` | `TextTranslated{translations:[string,...]}` (same order), or `JobFailed` / `JobCancelled` |
| `TranscribeFile` | `{jobId, path, audioStreamIndex?, sourceLanguage:"auto"|iso, targetLanguage:null|iso, startUs?, endUs?, vad:true, beamSize?:1}` | `JobProgress`*, `CueFinal`*, `JobDone` or `JobFailed` |
| `CancelJob` | `{jobId}` | `JobCancelled{jobId}` (stops within ~1 s; partial cues already emitted stay valid) |
| `Shutdown` | `{}` | process exits 0 |

### Runtime package health (optional v1 fields)

`RuntimeInfo` also returns `packages: {distribution: installedVersion}` (from
`importlib.metadata`, absent distributions omitted), `missingPackages: [distribution]`,
`packageRequirements: {distribution: "==version"|">=version"}`, and
`outdatedPackages: [{name, requiredVersion, installedVersion}]`. Missing and outdated
lists are disjoint. `missingPackages` remains a string array for older hosts.
All added fields are optional: older workers without them retain their existing
capability checks; older hosts ignore unknown fields. No protocol version change.

The worker reads the **current app's shipped** `workers/ai/requirements*.txt` on
each probe. These manifests use stable numeric `==` or `>=` pins, comments, and
the `sys_platform == 'win32'` marker; other syntax fails explicitly. Comparisons
are numeric, accept release zero padding/local wheel suffixes, reject pre/dev
releases for stable pins, and allow post releases for `>=`. No weights are loaded
and no package installation, repair or download occurs in a probe.

Settings > Model & Resources shows every applicable missing/outdated distribution
with its required/installed version. Subtitle Start blocks only required packages:
`jinja2`/`transformers` for Qwen translation, `sentencepiece` for NLLB translation,
other non-NVIDIA requirements for all subtitle engines. NVIDIA wheel mismatches
remain visible in Settings but do not block CPU fallback. No translation means
no translation-only requirement blocks Start.

The update instruction is `workers\ai\Install-AiRuntime.ps1` (run from the app/repo
directory in PowerShell 7). Only when explicitly run by the user, the installer
creates a missing venv or synchronizes an existing venv to the shipped requirements.
The app never executes the installer. Recheck runtime in Settings after updating.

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
Standalone text translation accepts 1–64 nonblank paragraphs (total <=32768 characters); the existing NLLB per-paragraph token limit fails with `TranslationTooLong`, never silently truncates. `auto` uses CJK -> zh, Vietnamese characters -> vi, otherwise en; callers should provide a known ISO source. Requires `LoadTextTranslator` first. Existing NLLB language mapping, cache and number/name validation apply; any paragraph failure fails the whole request (no partial list). Missing local model/tokenizer returns `ModelMissing`; inference never installs/downloads. `CancelJob{jobId}` uses the existing process cancellation path. The host reserves `AiActivityGate` exclusively against live/file/verification work and uses the existing 60-second idle shutdown. Screenshot Translate keeps Google/Gemini with a saved key; missing key or either local selection uses NLLB-600M CPU, including vi->en. Qwen text translation is not implemented.

Host-visible engine ids: `nllb`, `qwen` (local, in worker), `google-nmt`, `gemini-flash-lite` (cloud, in host). See `src/Application/Ai/TranslationContracts.cs`.
- `LoadModels.translator` gains `kind: "nllb"|"qwen"` (default `nllb`). `qwen` is DEFERRED: LoadModels only validates the spec and keeps it; the model is loaded after ASR.
- Deferred engine (`qwen`) job flow in `TranscribeFile` when `targetLanguage` is set: phase 1 emits every ASR cue as `CueFinal{revision:1,status:"translationPending",translatedText:null}` (streams to UI);
  then the worker UNLOADS the ASR model (free VRAM, `gc.collect()`, CUDA cache), loads Qwen, and phase 2 translates cues in order with `JobProgress{stage:"translate"}`,
  re-emitting each translated cue as `CueFinal{same id, revision:2, status:"final", translatedText}`. A cue whose translation fails or fails `validate_translation` stays pending (no re-emit) + `Warning`. Cancel during phase 2 keeps phase-1 cues valid.
  After the job the ASR model stays unloaded (host reloads on next `LoadModels`); `JobDone` is emitted last.
- Qwen prompt (per cue, no context, greedy `sampling_topk=1`, `max_length` 96 -> 160 tokens for long cues): system = "You are a professional subtitle translator. Translate the user's <LANG> text into natural, concise spoken Vietnamese. Keep names and numbers. Output ONLY the Vietnamese translation, nothing else."; user = the cue text; chat template from the model's tokenizer (needs `jinja2`).
- Cloud engines never go through the worker; the host translates `translationPending` cues itself (live: per final cue). Cloud engines get text only.

## M3b-1: live subtitles (AI-01) - audio pipe MTA1 + live commands
Host types: `src/Application/Ai/LiveContracts.cs`. Worker is a pipe CLIENT of TWO host-created pipes: control (existing) and audio (new, one per live session).
**Commands** (host -> worker): `StartLive{liveId, sourceLanguage:"auto"|iso, targetLanguage:null|"vi", audioPipe:{name, token}}` -> `LiveStarted{liveId}` (or `JobFailed{code:"ModelsNotLoaded"|"LiveBusy"|...}`); `StopLive{liveId}` -> `LiveStopped{liveId, cueCount}`. Models are loaded first with `LoadModels` (NLLB loaded when the worker must translate; `qwen` is not allowed for live -> `InvalidRequest`). If `targetLanguage` is null the worker never translates (cloud engines are translated by the host from final cues).
**Events** (worker -> host): `LiveCue{liveId, cue:{id, startUs, endUs, sourceText, translatedText|null, sourceLanguage, revision, status:"partial"|"final"|"translationPending"|"gap"}}`; `LiveStatus{liveId, state:"listening"|"speech"|"degraded", backlogSeconds}`; `Warning{code,message}`; `JobFailed{liveId?, code, message, terminal}`.
**Audio pipe**: host creates the server (ACL = current user, random name). Worker connects, writes the 64-hex token + `\n` first; host closes the pipe on stop (EOF = end of audio). Then host writes MTA1 blocks (48-byte LE header per spec 12.5: magic `MTA1`, version 1, headerBytes 48, sequence from 0, sourceId 1, generationId 1, startUs session time, sampleRate 16000, channels 1, format 1 = PCM16, sampleFrames, payloadBytes = frames*2) with <= 1 s of audio per block (host sends 100-500 ms). Worker must handle partial reads, EOF, oversize/invalid headers (-> `JobFailed{code:"AudioProtocol"}`) and sequence gaps (-> `Warning{code:"AudioGap"}`, utterance in progress is closed, a Gap cue is emitted).
**Streaming ASR rules**: VAD gate (silence -> no cue, no ghost subtitle). While speech is active emit `partial` cues (same cue id for the whole utterance, `revision` +1, text changed only, at most every ~700 ms). Utterance ends at >= 500 ms silence or at 10 s -> `final` (revision +1). A sentence end that two recognitions in a row place at the same time closes the cue early; the remaining audio continues under a new id. If the worker translates, finals are always translated and partials carry a preview `translatedText` when the translator is fast and backlog <= 1.5 s (else null; preview errors are not reported). Backlog > 3 s pauses partials. Live accepts translations the file checks would reject for changed names/number words, but not digits that contradict the source; translation failure -> status `translationPending` with null text (never invented). Cue times are session time from the block headers. Beam 1. Backlog = audio received - audio processed; > 8 s -> drop the OLDEST unprocessed audio to catch up, emit a `gap` cue for the dropped range (empty text), `LiveStatus{state:"degraded"}` and `Warning{code:"LiveBacklog"}`; never block the pipe reader (reading and inference on different threads, bounded queue).
**Host rules**: capture queue bounded (drop-oldest, count drops -> Gap + status degraded); one live session at a time; file jobs fail fast with "AI đang bận phụ đề trực tiếp" while live runs and vice-versa; stop closes audio pipe, sends `StopLive`, releases the exclusive worker session; recorder never waits on live.

## Optional glossary (v1, backward-compatible)

`TranscribeFile`, `TranslateText` and `StartLive` accept an optional `glossary` array (absent/null/empty = existing behavior).
Each entry is `{source, target, sourceLang?:"*", targetLang?:"*", caseSensitive?:false, wholeWord?:true}`.
Source/target are nonblank, at most 80 Unicode characters; at most 2000 entries. Duplicate normalized source + language pair
(case-insensitive identity) returns `InvalidGlossary`. Language codes are the application's ISO codes or `*`.
Matching uses NFC text, longest non-overlapping source terms first, Unicode letter/number boundaries; adjoining Han characters
do not create a false word-boundary exclusion. Source case sensitivity is configurable; targets retain their declared spelling.

NLLB replaces each matched occurrence with a collision-free ASCII identifier before inference and restores the exact target
afterward. Missing/duplicated/damaged identifiers discard that result: translate the ORIGINAL text once, then replace only
surviving source terms with the declared targets. Never guess synonyms or append missing terms. Qwen receives only matching
pairs as JSON data in its existing system prompt. Its output canonicalizes the case of already present target terms; this does
not infer synonyms, change accents/punctuation, or insert terms. Both paths validate names/numbers against the source with
explicit glossary substitutions. Missing required targets yield `GlossaryNotRetained` and keep the cue pending; text requests fail
without returning a partial list. Cache identity includes the matched substitutions, so edits cannot reuse an old glossary result.
Live applies this logic only during final-cue translation, with no added cloud requests or changes to ASR/partials/audio.

For snapshots whose serialized array exceeds 128 KiB, the exclusive host session stages bounded chunks:
`SetGlossary{entries:[...],reset:boolean}` -> `GlossarySet{count}`. Each chunk has at most 64 entries; the first sets reset=true,
subsequent chunks append, with validation of the entire accumulated list. The following translation command uses
`glossaryRef:true` to reference that local session snapshot. Without `glossaryRef:true`, a previous staged snapshot is NEVER used.
This preserves the existing 256 KiB envelope even for 2000 long Unicode entries. Small/disabled glossaries need no staging command.
Existing commands without these optional fields continue to work; older hosts ignore the additional events/fields.

Content-free counters (`occurrences`, `retained`, `fallbacks`) are returned in `JobDone.glossaryStats` and, when glossary is present,
`TextTranslated.glossaryStats`; live emits optional `GlossaryStats{liveId,...counters}` on completion. No subtitle/glossary text is logged.
The host persists one lazily loaded JSON setting `ai.translation.glossary` via `IArtifactStore`; missing/corrupt JSON is an empty,
enabled glossary. Cloud stays in the host: Google uses HTML-encoded segments with `<span translate="no" class="notranslate">`
around matched TARGET terms; Gemini receives only matching pairs in its prompt and canonicalizes already present target case.
Unmatched entries never leave the device. No key retains existing NLLB fallback with the same local glossary snapshot.

Opt-in installed-model benchmark: `NM_AI_TESTS=1`, run `tests/benchmark_glossary.py` from `workers/ai` with `--nllb <installed path>`
`--qwen <installed path>` `--out <report.json>`. It downloads nothing. The fixed corpus has 20 sentences/25 occurrences and five
terms for EACH of en→vi and zh→vi; raw/canonical variants share identical inference calls and use exact case-sensitive target counts.
