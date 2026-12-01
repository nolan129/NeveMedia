# OCR backend (CAP-41)

`OcrService` implements `IOcrService` without WPF. Input is top-down straight-alpha BGRA32;
the caller keeps the buffer unchanged until the task completes. `Lines` preserves recognition line breaks.
Windows confidence is null; Tesseract confidence is 0..1. Auto/Tesseract returns `vi` for the `vie+eng` model
(configured recognition language, not a claim of detected language).

Default routing: English -> Windows en-US (Tesseract eng if unavailable), Chinese -> Windows simplified
then traditional, Vietnamese -> Tesseract vie+eng. Auto runs both engines and applies the pure 30% CJK rule.
`OcrEnginePreference` can force an engine for supported languages. Data installation is verified before
each Tesseract invocation. `IsLanguageReady` verifies local hashes synchronously; for startup/preparation,
use `EnsureDataAsync` on its background task. Downloads use byte progress, cancellation and a verified
same-directory atomic rename. They never publish partial content or require network after installation.

Images below 600px height or containing short high-contrast text bands are enlarged 2x using WinRT cubic
interpolation. Alpha is composited over white. Tesseract receives an 8-bit grayscale BMP. Each call owns
its native engine; cancellation is cooperative around the native call, not an immediate native abort.
Default PSM is Auto to retain screenshot block layout; the opt-in test compares Auto and SingleBlock.
The choice is provisional until that comparison has actually run.

## Verification pending outside sandbox (2026-12-02)

Network sockets to GitHub/NuGet are denied in this session. Tesseract 5.2.0 is not cached, so normal solution
build/test cannot restore it. Pins are from LM-Kit's tessdata-fast mirror, not a locally hashed upstream
download. Before release, download the two upstream URLs in `TesseractData.cs`, calculate SHA-256, and
compare with the pins. Do not replace pins automatically or commit traineddata.

Observed validation: baseline solution build succeeded (0 errors, 16 existing NU1900 network warnings).
After adding OCR, solution build, filtered OCR tests, full Windows tests and the NM_OCR_TESTS=1 attempt
all stopped at restore with NU1301; no actual OCR text/timing or native DLL deployment was verified.
An ignored, temporary check project under `obj/OfflineChecks` linked the actual contracts, text helpers,
data installer, WinRT preprocessor and their actual tests, using the existing read-only SDK/NuGet cache:
25/25 passed in 5.52 seconds, with no compile warnings. This does not validate OcrService/Tesseract or
replace the required solution/full-suite/opt-in checks.

Run serially from repo root:

```powershell
dotnet build NeveMedia.sln
dotnet test tests/NeveMedia.Windows.Tests --filter FullyQualifiedName~Ocr
dotnet test tests/NeveMedia.Windows.Tests
$env:NM_OCR_TESTS = '1'
dotnet test tests/NeveMedia.Windows.Tests --filter FullyQualifiedName~OcrIntegrationTests --logger 'console;verbosity=detailed'
Remove-Item Env:NM_OCR_TESTS
```

`OcrDeploymentTests` verifies Desktop output contains both x64 native DLLs. Opt-in integration renders
Vietnamese/Chinese/English on STA, runs actual engines and Auto, checks keywords and logs text/timings.
The existing helpers `LiveUiDesktop.cs` and `SubtitleTests.cs` hard-code Desktop's former
`net10.0-windows` output path; a clean full-suite run needs their owner to update those paths to
`net10.0-windows10.0.19041.0`. They are outside this task's authorized edit scope. Old baseline build
artifacts at the former path are not proof that tests exercised the new Desktop build.
