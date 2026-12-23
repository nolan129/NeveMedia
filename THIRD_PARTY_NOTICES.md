# Third-party notices

NeveMedia's own source code is released under the [MIT License](LICENSE). It uses, bundles, or downloads the following
third-party components, each under its own license. Binary distributions (the Windows installer) include some components
under the GPL; see below.

## Bundled with the installer

| Component | Use | License | Source |
|---|---|---|---|
| FFmpeg (gyan.dev "essentials" build) | compress / cut / convert / subtitle burn-in, run as a separate process | **GPL-3.0** (build is configured with `--enable-gpl`) | <https://www.gyan.dev/ffmpeg/builds/> · source: <https://ffmpeg.org/download.html> |
| libmpv (shinchiro mpv-winbuild) | video player engine, loaded as `libmpv-2.dll` | **GPL-2.0-or-later** (the published dev builds link GPL components) | <https://github.com/shinchiro/mpv-winbuild-cmake> · source: <https://github.com/mpv-player/mpv> |
| Slint 1.19.1 | user interface of the video player `NeveMediaPlayer.exe` | **GPL-3.0-only** (one of the licenses Slint offers) | <https://github.com/slint-ui/slint> |
| Other Rust crates in `NeveMediaPlayer.exe` | windowing, storage, system calls | MIT / Apache-2.0 / BSD / Zlib and similar; full list with texts in `licenses\rust-crates.txt` of the installation | <https://crates.io> |
| ScreenRecorderLib 7.0.1 | screen/audio capture and encoding | MIT | <https://github.com/sskodje/ScreenRecorderLib> |
| WPF-UI 4.3.0 | user interface controls | MIT | <https://github.com/lepoco/wpfui> |
| NAudio (NAudio.Wasapi 2.2.1) | WASAPI audio capture for live subtitles | MIT | <https://github.com/naudio/NAudio> |
| Tesseract 5.2.0 (.NET wrapper + native libraries) | offline OCR (Vietnamese/English) | Apache-2.0 | <https://github.com/charlesw/tesseract> · <https://github.com/tesseract-ocr/tesseract> |
| ZXing.Net 0.16.11 | QR code reading | Apache-2.0 | <https://github.com/micjahn/ZXing.Net> |
| Microsoft.Data.Sqlite, System.Security.Cryptography.ProtectedData, .NET runtime | storage, key protection, runtime | MIT | <https://github.com/dotnet> |

Because the installer ships the GPL components above unmodified, the corresponding source code is available from the
upstream links in the table. `NeveMediaPlayer.exe` as a binary is distributed under GPL-3.0 because it links Slint and loads
libmpv; its complete source is in [`rust/`](https://github.com/nolan129/NeveMedia/tree/main/rust) (MIT). The other MIT-licensed NeveMedia code is combined with them as separate programs/libraries;
redistribution of the installer must keep these notices and honour the GPL for those components.

## Downloaded on demand (not bundled)

| Component | Use | License | Note |
|---|---|---|---|
| Whisper large-v3-turbo / small (faster-whisper / CTranslate2 conversions) | speech recognition | MIT | downloaded from the Hugging Face Hub when the user installs the model |
| **NLLB-200 distilled 600M (CTranslate2 int8)** | offline translation | **CC-BY-NC-4.0 (non-commercial)** | Meta AI. Using this model for commercial purposes is **not** permitted. Choose another translation engine or model for commercial use. |
| Qwen3-4B-Instruct-2507 (CTranslate2 int8) | optional higher-quality local translation | Apache-2.0 | <https://huggingface.co/Qwen> |
| Silero VAD | voice activity detection (live subtitles) | MIT | <https://github.com/snakers4/silero-vad> |
| tessdata_fast (vie, eng) | OCR language data | Apache-2.0 | <https://github.com/tesseract-ocr/tessdata_fast> |
| Python packages (faster-whisper, ctranslate2, av, huggingface_hub, transformers, tokenizers, numpy, sentencepiece, jinja2, NVIDIA CUDA runtime wheels) | AI runtime created by `workers/ai/Install-AiRuntime.ps1` | MIT / BSD / Apache-2.0 / NVIDIA CUDA EULA (see each package) | installed into `%LOCALAPPDATA%\NeveMedia\Runtimes\ai`, not part of the installer |

Model and package downloads happen only when the user asks for them in *Settings > Models & Resources* or runs the runtime
installer. Cloud translation (Google Cloud Translation, Gemini) is optional, uses the user's own API key, and sends only the
text to translate.

## Windows OCR

Windows built-in OCR (Windows.Media.Ocr) is used when available; it is part of the operating system.
