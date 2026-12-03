# B1 — Recording integration

`RecordingController` implements the existing desktop contract; `RecorderBackend` maps the UI request
to the authenticated `RecorderProcessHost` protocol. `Application/Recording/RecordingService` owns
admission, session/artifact/job persistence, capture lease, capacity monitoring and final publication.
No AI, clipboard, Save or player operations belong to this pipeline.

## Storage / B2 integration

- `await RecordingStorage.Current` exposes the shared `Store`, `Roots`, `Clock`, `Leases`, and `Quota`.
  Database: `%LOCALAPPDATA%/NeveMedia/metadata.sqlite`; current cache: `%LOCALAPPDATA%/NeveMedia/Cache`.
  `CacheRootRegistry` preserves previously registered roots.
- Each capture uses `Cache/Sessions/{sessionId}/capture.partial`, `video.mp4`, and `manifest.json`.
  Paths and file ownership are committed before the worker starts. Existing session directories are refused.
- Stop is single-flight and waits for worker `ArtifactReady`; an independent bounded `Mp4Probe` plus
  video track dimensions check precedes Ready. The output's byte count is its actual file size.
  A retained capture source has a separate Recoverable artifact, so quota accounts for both files.
  Both have the Ready +24h deadline after successful finalization.
- Cancel/failure closes the writer before releasing the lease/reservation, preserves both known paths,
  and grants recovery +7d retention. Recovery is never returned as a ready desktop result.
- Assign the clipboard-aware B2 cleanup implementation to `RecordingStorage.Cleanup` when composing B2.
  Until then the real A1 cleanup service defers deletion because clipboard inspection is unavailable.
  The sharing registration in `CompositionRoot` is intentionally untouched.
- Admission reserves source and output capacity simultaneously, including a stop/flush runway.
  A one-second watchdog persists growing bytes, renews the lease and stops before exhaustion.
  Reserved capacity can limit a recording's duration; there is no unlimited-disk promise.

## UI handoff boundary

`RecordingController.Changed` is marshalled to the dispatcher. `AudioMeterAvailable` reflects nullable
per-source worker peaks from the optional `AudioMeter` event; no peak is fabricated. Meter notifications
are coalesced before dispatch, bypass storage updates, and are cleared outside Recording. `AudioGap`
is routed to the yellow platform notice without changing capture state. Native gap detection is stopped
because SRL 7.0.1 does not expose trustworthy per-source continuity evidence; see `contracts/README.md`.
`Notice` carries warnings and recovery paths; `AutomaticResult`
publishes a quota-triggered successful stop. CompositionRoot injects dispatcher callbacks for the shell's
platform notice and automatic result navigation. MainViewModel, Record/FloatingRecorderWindow and the
region recording toolbar bind measured source peaks and dBFS labels (dw/meter, 2026-12-02).
Manual Stop already uses the existing contract and ResultViewModel loads persisted retention even while
the sharing controller is fake. Fake sharing actions remain disabled for a real recording.

`WorkerCaptureSourceProvider.RefreshAsync` probes supported monitor/window/audio IDs through a separate
short-lived worker, then merges physical Win32 bounds and monitor/window DPI. Refresh failures surface
in the existing shell error notice. Device IDs are preserved; invalid source/device selection is rejected.

## Build / verification

`dotnet build src/Desktop/NeveMedia.Desktop.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/`
builds the x64 worker offline and copies its entire output under `Recorder/` beside the desktop executable.

`dotnet test tests/NeveMedia.Tests/NeveMedia.Tests.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/ --filter FullyQualifiedName~RecordingTests`
tests the coordinator with a simulated backend and real SQLite/manifests. Existing Recorder.Tests cover
the process host's authenticated in-process pipe peer separately. These are not real capture acceptance.

**Claude cần kiểm thật:** monitor/window/region recording, audio modes/devices, cursor, pause exclusion,
negative coordinates and mixed DPI, floating-window capture exclusion, worker crash during capture/finalize,
real low-disk stop, result display, worker shutdown and repeat recording sessions.
