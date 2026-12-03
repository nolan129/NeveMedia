# Nghiệm thu truy vết ACC / MED / AI — M1 (E2)

Ngày đối chiếu: 2026-11-27. Nguồn: [đặc tả v1.1](Local_Media_Toolkit_App_Design.md), mục 18 và Nhật ký thay đổi v1.1; mốc M1/M2/M3 theo mục 17. Phạm vi E2 chỉ bổ sung tài liệu và test acceptance, không sửa sản phẩm.

## Cách đọc bằng chứng

- `Đạt tự động` chỉ chứng minh contract logic M1 được nêu trong dòng, sau khi test thực sự chạy đạt; không thay thế nghiệm thu toàn luồng Windows. `Cần kiểm tay` nghĩa là bằng chứng tự động chưa đủ cho kết quả đầy đủ của ID.
- `Chưa có test` nghĩa là còn thiếu bài tự động cho phần được nêu rõ, dù có thể đã có test thành phần. `Chưa áp dụng M1` không có nghĩa là đạt; phần đó thuộc M2/M3.
- Test lõi nằm ở `tests/NeveMedia.Tests/`; test chia sẻ/Windows ở `tests/NeveMedia.Windows.Tests/`; IPC/finalizer ở `tests/NeveMedia.Recorder.Tests/`. Tên `Class.Method` bên dưới lấy từ mã test thật, không phải tên đề xuất. Bộ Recorder chỉ được đối chiếu mã, không thuộc hai lệnh test E2.
- `StorageFixture` dùng SQLite/file thật + clock/clipboard/probe giả. `SharingFixture` dùng SQLite/file thật + clipboard/save dialog giả; nội dung fixture không phải MP4 phát được. Không suy ra capture, decoder, UI responsiveness hay clipboard liên tiến trình từ các fixture này.
- `STAB-01..11` là mã truy vết cục bộ theo đúng thứ tự 11 gạch đầu dòng mục 18.4; đặc tả chưa đặt ID cho chúng. Mỗi yêu cầu chỉ được đếm một lần, kể cả có nhiều test hoặc nhiều ca theory.

## 18.1. Luồng bắt buộc

| ID | Mô tả ngắn | Cách kiểm và giới hạn bằng chứng | Trạng thái |
| --- | --- | --- | --- |
| ACC-01 | Quay 30 giây → Stop → Copy → dán Explorer | Test tự động thành phần: `RecordingTests.StartStopPublishesVerifiedReady`, `SharingTests.CopyCommitsPublishingBeforeNativeAndPublishesOneFile`. Cần người kiểm tay: quay thật 30 giây, Stop/Copy và Ctrl+V vào Explorer; MP4 phát được, không hiện Save dialog. | Cần kiểm tay |
| ACC-02 | Save As tạo bản lâu dài phát được | Test tự động thành phần: `SharingTests.SaveCreatesIndependentVerifiedUserSavedArtifact`. Cần người kiểm tay: quay và Save As ra ngoài cache; mở file đích bằng player, xác nhận hình/tiếng. | Cần kiểm tay |
| ACC-03 | Clipboard còn dùng sau thoát tiến trình | Có test native `NativeClipboardTests.ImmediateFileClipboardSurvivesPublisherProcessExit` (không mô phỏng bằng fake). Cần người kiểm tay: Copy, thoát hoàn toàn qua tray, dán Explorer trước TTL và phát; xem kết quả native thực chạy ở phần xác minh. | Cần kiểm tay |
| ACC-04 | AutoCopy sau Ready, lỗi không mất video | Test thành phần: `RecordingTests.StopWaitsForArtifactReadyAndCannotShareFinalizing`, `SharingTests.CopyAndSaveRejectNonReady`, `SharingTests.AfterRecordingActionsHaveExpectedEffects`, `SharingTests.BusyRetriesAtMostFiveAndPreservesSource`, `DesktopIntegrationTests.ManualAndAutomaticReadyDeliveryRunAfterActionOnce`. Cần người kiểm tay: bật AutoCopy, quay/Stop; giữ clipboard bận để xác nhận UI báo lỗi và video vẫn còn. | Cần kiểm tay |
| ACC-05 | Copy + Save trỏ bản công bố, cleanup giữ Save | Test tự động: `SharingTests.CopyAndSaveControllerPublishesSavedArtifactNotTemporarySource`, `DesktopIntegrationTests.CopyAndSavePublishesSavedIdentityInOrder`; xác nhận path/identity bản Save và tồn tại sau cleanup. | Đạt tự động |
| ACC-06 | Copy B/text không rút hạn clip A | Test tự động: `SharingFailureTests.SharingBLeavesAPromisedDeadlineUnchanged`, `CleanupSharingTests.ReplacingClipboardDoesNotShortenOldClipDuringSlowUpload`; clock giả kiểm retention, không suy ra ứng dụng upload đã đọc xong. | Đạt tự động |
| ACC-07 | Clipboard bận/đổi không treo UI, không clear bên khác | Test thành phần: `SharingTests.BusyRetriesAtMostFiveAndPreservesSource`, `CleanupSharingTests.RevokeChecksAndClearsInOneClipboardOpen`, `CleanupSharingTests.ForeignOrMixedPacketIsNeverCleared`, `CleanupSharingTests.BusyClipboardDefersInOneAttempt`. Cần người kiểm tay: gây contention khi Copy/cleanup, thao tác UI và thay clipboard bên khác; nội dung mới còn nguyên. | Cần kiểm tay |
| ACC-08 | Nén/cắt tạo output mới, giữ path đã Copy | Ngoài phạm vi M1: nén/cắt thuộc M2. Contract nền đã có `StorageTests.Shared_content_and_manifest_are_immutable`, `StorageTests.Derived_output_cannot_reuse_parent_path` và mới `AcceptanceStorageTests.ACC_08_DerivedArtifactKeepsPublishedParentBytesPathAndPacket`; chưa chạy pipeline nén/cắt. | Chưa áp dụng M1 |
| ACC-09 | Từ chối Save vào managed cache | Test tự động: `SharingTests.SaveRejectsCacheDestination`, `CleanupTests.Save_destination_cannot_be_inside_cache`, `SharingFailureTests.AutoSaveCannotBeConfiguredInsideManagedCache`; không tạo file đích, source còn nguyên. | Đạt tự động |
| ACC-10 | Hủy Save giữ input và clipboard | Test tự động M1: `SharingTests.CancelSavePreservesSourceAndPreviousClipboard`, `SharingFailureTests.CancellingSaveInProgressKeepsSourceAndReleasesLease`, `SharingFailureTests.StreamingStageCancellationRemovesOnlyOwnedPartial`, `DesktopIntegrationTests.CancelSaveLeavesClipboardUntouched`. Hủy nén thuộc M2, chưa áp dụng. | Đạt tự động |
| ACC-11 | TTL khi ở tray, không lease | Test thành phần: `AcceptanceSharingTests.ACC_11_PeriodicCleanupRevokesPublishedPacketOnlyAfterExpiry`, `CleanupSharingTests.HostedPeriodicTickCleansWithoutManualRequest`; kiểm host định kỳ và revoke packet. Cần người kiểm tay: đóng cửa sổ vào tray, chờ TTL + chu kỳ dọn; packet của app và cache được dọn. | Cần kiểm tay |
| ACC-12 | Đã thoát: chỉ dọn lúc chạy lại | Test thành phần: `AcceptanceSharingTests.ACC_12_StoppedHostKeepsFileUntilRestartAndHonorsPersistedDeadline` (hai phía mốc TTL, dispose host/store rồi dựng lại từ DB), `CleanupSharingTests.HostedStartupAndResumePerformCleanup`. Cần người kiểm tay: thoát hoàn toàn, qua TTL file còn trên đĩa; mở lại và kiểm cleanup. Test không phải kill tiến trình desktop thật. | Cần kiểm tay |
| ACC-13 | Cache đầy không xóa file còn hạn/lease, từ chối job | Test tự động: `AcceptanceStorageTests.ACC_13_FullCacheAdmissionPreservesRetainedAndExpiredLeasedFiles`, `RecordingTests.QuotaRefusalNeverLaunchesWorker`, `RecordingTests.DiskReserveRefusalNeverLaunchesWorker`; kiểm cả file còn hạn lẫn file hết hạn có lease, không tạo job khi từ chối. | Đạt tự động |
| ACC-14 | Cleanup không xóa import/bản Save | Test tự động: `CleanupTests.Protected_files_survive_manual_and_automatic_cleanup`, `CleanupSharingTests.CleanupAndManualDeleteProtectNonTemporary`, `SharingTests.CopyAndSaveControllerPublishesSavedArtifactNotTemporarySource`; cả tự động và xóa bản tạm thủ công đều tôn trọng ownership. | Đạt tự động |
| ACC-15 | Bị xóa ngoài → Missing, Copy không báo thành công | Test tự động: `AcceptanceSharingTests.ACC_15_ExternalDeleteRejectsCopyAndShowsMissingWithoutReplacingClipboard`, `SharingTests.MissingSourceIsPersistedAndNeverPublished`, `LibraryTests.MissingFileIsPersistedAndUnavailableWithoutCreatingAFile`; kiểm trạng thái/dòng thư viện, exception và không thay clipboard cũ. | Đạt tự động |
| ACC-16 | Lease chặn xóa thủ công | Test tự động: `CleanupSharingTests.ManualDeletionStillHonorsPlaybackLease`, mới `AcceptanceStorageTests.ACC_16_ManualDeleteWaitsForOutputOperationLease` (Export/Remux/Transcode), `DesktopIntegrationTests.ConfirmedDeleteClosesDecoderAndLeaseBeforeCleanup`; release lease mới xóa được. Pipeline export thực thuộc M2/M3. | Đạt tự động |
| ACC-17 | Foreign/mixed → hoãn, có lý do, không sửa clipboard | Test tự động: `CleanupSharingTests.ForeignOrMixedPacketIsNeverCleared`, `CleanupSharingTests.CleanupRestoresReadyAndExposesDeferralReason`, `SharingFailureTests.ManualDeletionReportsForeignReferenceInsteadOfSuccess`, `CleanupTests.Mixed_list_or_replaced_marker_never_revokes`. | Đạt tự động |
| ACC-18 | Unicode, dấu cách, đường dẫn dài | Test thành phần: `SharingFailureTests.SaveAllowsLongUnicodePathOutsideCache` (assert >260 ký tự và Copy bản Save qua fake), `CleanupTests.Unicode_spaces_and_long_paths_are_supported`. Cần người kiểm tay: đặt cache/Save path Unicode có dấu cách và >260 ký tự, quay/Copy/paste/Save/phát trên Windows; ghi giới hạn thực hỗ trợ. | Cần kiểm tay |

## 18.2. Media và đồng bộ

| ID | Mô tả ngắn | Cách kiểm và giới hạn bằng chứng | Trạng thái |
| --- | --- | --- | --- |
| MED-01 | 720p30/1080p30 + audio 10 phút | Cần người kiểm tay: quay mỗi profile 10 phút với tín hiệu hình/âm đồng thời, đo đầu/giữa/cuối; drift ≤150 ms theo mục 14.3, lưu cấu hình và số đo. Chưa có test tích hợp đo drift. | Cần kiểm tay |
| MED-02 | Quay không audio | Cần người kiểm tay: tắt audio, quay rồi Stop; duration đúng và không chờ callback audio. Không lấy fake output probe làm bằng chứng timing native. | Cần kiểm tay |
| MED-03 | Pause/resume 3 lần | Test thành phần `RecordingTests.PauseResumeUsesWorkerAndPersistsState` chỉ kiểm state/call. Cần người kiểm tay: nói cả khi Pause, lặp ba lần; output loại phần Pause. Cue phụ đề kiểm ở M3. | Cần kiểm tay |
| MED-04 | Region/DPI/màn tọa độ âm | Test hình học `RegionGeometryTests.Restore_remains_physical_pixels_independently_of_dpi`, `RegionGeometryTests.Resize_clamps_to_monitor_with_negative_origin`. Cần người kiểm tay: quay vùng ở DPI 100/150/200% và màn tọa độ âm; đối chiếu output với vùng đã chọn. | Cần kiểm tay |
| MED-05 | Resize/minimize/đóng nguồn, rút màn | Cần người kiểm tay: lần lượt đổi trạng thái cửa sổ đang quay/rút màn hình; app báo trạng thái rõ và không tự chuyển sang nguồn khác. Chưa có test capture topology thật. | Cần kiểm tay |
| MED-06 | Ngắt mic/output device | Cần người kiểm tay: ngắt từng thiết bị khi đang quay có audio, Stop và phát; không treo/co timeline ngoài ý muốn. Chưa có test device-loss native. | Cần kiểm tay |
| MED-07 | Kill worker lúc ghi/finalize | Test thành phần `RecordingTests.WorkerDiesDuringCaptureKeepsRecoverable`, `RecordingTests.WorkerDiesWhileStoppingKeepsRecovery`, `RecordingTests.ProbeFailureNeverPublishesReady`, `FragmentProbeTests.Real_structure_probe_drives_recovery_to_new_unverified_artifact`. Cần người kiểm tay: kill worker capture thật ở hai pha, mở lại/recovery; không có file hỏng Ready. | Cần kiểm tay |
| MED-08 | Hết đĩa/lỗi ghi giữa chừng | Test thành phần `RecordingTests.LowDiskStopsEarlyAndCompletes`, `RecordingTests.StartFailureKeepsFragmentsAndReleasesLease`, `SharingFailureTests.DiskFullDuringStagingPreservesInputAndClipboardAndReleasesLease`. Cần người kiểm tay: dùng ổ thử hạn dung lượng hoặc fault injection I/O an toàn, kiểm dừng và recovery; không làm đầy ổ hệ thống. | Cần kiểm tay |
| MED-09 | Nén target 10/20/50 MB | Ngoài phạm vi M1: target-size compression thuộc M2; chưa có test output thật/byte cap. | Chưa áp dụng M1 |
| MED-10 | Cắt nhanh/chính xác và remap cue | Ngoài phạm vi M1: trim thuộc M2, cue/remap thuộc M3. | Chưa áp dụng M1 |
| MED-11 | Tua/tốc độ/đổi track đúng timeline | Ngoài phạm vi M1: bài đầy đủ đổi tốc độ/track thuộc M2, subtitle timeline thuộc M3. Phát/tua cơ bản M1 vẫn phải kiểm trong checklist phát. | Chưa áp dụng M1 |
| MED-12 | Audio offset/edit list, seek giữa câu | Ngoài phạm vi M1: đường PCM/cue AI và mapping source PTS thuộc M3. | Chưa áp dụng M1 |
| MED-13 | HDR/nội dung chặn capture | Cần người kiểm tay: thử nguồn HDR và nội dung chặn capture; output theo profile hỗ trợ hoặc báo giới hạn rõ, không báo thành công sai. Chưa có test native/profile này. | Cần kiểm tay |
| MED-14 | Player đổi màn/fullscreen/resize | Cần người kiểm tay: phát thật, kéo giữa màn, resize, fullscreen/Esc; controls không bị Win32 airspace che. Subtitle overlay kiểm bổ sung M3; chưa có test decoder/render end-to-end ở hai suite này. | Cần kiểm tay |

## 18.3. AI

| ID | Mô tả ngắn | Cách kiểm | Trạng thái |
| --- | --- | --- | --- |
| AI-T01 | Core dùng được khi chưa tải model | Cần người kiểm tay: dùng cấu hình sạch chưa có model, quay/Copy/paste/phát; không buộc tải AI. Suite lõi không dựng model nhưng không thay thế kiểm app thật. | Cần kiểm tay |
| AI-T02 | Offline sau cài model | Ngoài phạm vi M1: inference/download model thuộc M3; chưa có test offline tích hợp. | Chưa áp dụng M1 |
| AI-T03 | Trung/Anh mỗi ngôn ngữ ≥15 phút | Ngoài phạm vi M1: benchmark ASR/dịch, latency và queue thuộc M3. | Chưa áp dụng M1 |
| AI-T04 | Im lặng/nhạc/tên riêng/số | Ngoài phạm vi M1: đánh giá chất lượng và subtitle ma thuộc M3, cần bộ mẫu + người hiểu ngôn ngữ. | Chưa áp dụng M1 |
| AI-T05 | Độc thoại >2 phút, ring buffer hữu hạn | Ngoài phạm vi M1: segmentation và buffer live AI thuộc M3. | Chưa áp dụng M1 |
| AI-T06 | AI trả muộn, display/export PTS | Ngoài phạm vi M1: overlay readability và export timestamp thuộc M3. | Chưa áp dụng M1 |
| AI-T07 | Seek loại generation cue cũ | Ngoài phạm vi M1: worker AI/cue generation tích hợp player thuộc M3. | Chưa áp dụng M1 |
| AI-T08 | Ghi hình + AI + playback | Ngoài phạm vi M1: điều phối tải tích hợp AI thuộc M3; core recorder vẫn cần nghiệm thu riêng. | Chưa áp dụng M1 |
| AI-T09 | AI OOM/crash không hỏng ghi hình | Ngoài phạm vi M1: worker AI, OOM/recovery thuộc M3. | Chưa áp dụng M1 |
| AI-T10 | MP4/SRT riêng và burn-in thật | Ngoài phạm vi M1: subtitle export/burn-in thuộc M3. | Chưa áp dụng M1 |
| AI-T11 | Chạy AI lại giữ sửa cue | Ngoài phạm vi M1: editor và version cue thuộc M3. | Chưa áp dụng M1 |
| AI-T12 | Tắt AI, worker idle thoát | Ngoài phạm vi M1: vòng đời worker/model và đo tài nguyên thuộc M3; mục tiêu timeout 60 giây theo mục 14.3. | Chưa áp dụng M1 |

## 18.4. Stability và tài nguyên

| ID | Mô tả ngắn | Cách kiểm và giới hạn bằng chứng | Trạng thái |
| --- | --- | --- | --- |
| STAB-01 | 20 chu kỳ quay/stop/copy/đóng preview | Cần người kiểm tay: lặp 20 vòng trên app thật; ghi RAM/VRAM/handle theo vòng và sau idle, kiểm không tăng vô hạn. Chưa có stress test đo tài nguyên. | Cần kiểm tay |
| STAB-02 | 30 phút recorder + AI, queue hữu hạn | Ngoài phạm vi M1: workload AI và queue telemetry thuộc M3. | Chưa áp dụng M1 |
| STAB-03 | Crash publish/Save/cleanup, recovery idempotent | Test thành phần `SharingTests.UncertainCopyRecoversPublishedPacketAndIsIdempotent`, `RecoveryTests.Crash_after_intent_or_after_file_deletion_recovers_idempotently`, `RecoveryTests.Unexpected_crash_during_delete_leaves_durable_retry_journal`. Chưa có test crash Save sau rename/trước commit metadata rồi khởi động lại; không suy từ cancel Save. | Chưa có test |
| STAB-04 | Fuzz/validate IPC và length header | Có test mã nguồn `ProtocolTests.Exact_byte_limit_is_accepted_but_one_extra_byte_is_rejected`, `ProtocolTests.Duplicate_properties_truncated_lines_and_bad_utf8_are_rejected`, `ProtocolTests.Unknown_command_is_rejected_but_event_is_forward_compatible`; `DesktopIntegrationTests.ActivationRejectsUnboundedPayloadBeforeReadingIt`, `DesktopIntegrationTests.ActivationRejectsInvalidUtf8`, `DesktopIntegrationTests.ActivationRejectsUnknownCommand`. Chưa có fuzz corpus cho mọi kênh/length header; bộ Recorder chưa chạy trong E2. | Chưa có test |
| STAB-05 | Junction/reparse không xóa ngoài cache | Test tự động `CleanupTests.Junction_escape_is_rejected_and_target_survives`, `CleanupTests.Managed_root_prefix_collision_is_not_inside_root`, `A1RegressionTests.Windows_path_aliases_cannot_disguise_protected_files`; junction thật trong workspace và kiểm target còn. | Đạt tự động |
| STAB-06 | Hotkey conflict, screen reader, keyboard focus | Cần người kiểm tay: chiếm hotkey trước khi mở app, điều hướng bằng Tab/Shift+Tab/Enter/Esc và screen reader; kiểm thông báo conflict, nhãn và focus. Chưa có test accessibility toàn luồng. | Cần kiểm tay |
| STAB-07 | Không network ngoài update/download, không upload inference | Ngoài phạm vi M1: nghiệm thu inference network thuộc M3; cần firewall/traffic capture khi AI thật được tích hợp, không suy từ core unit test. | Chưa áp dụng M1 |
| STAB-08 | Quota/reservation nguồn và đích hai ổ | Test tự động policy `DomainPolicyTests.Separate_output_disk_must_also_have_reserve`, `DomainPolicyTests.Quota_accounts_for_source_output_and_existing_reservations`, `DomainPolicyTests.Unaccounted_volume_output_is_rejected`; ledger `StorageTests.Concurrent_job_admission_cannot_overbook_quota`. Hai volume logic, chưa phải đo I/O hai ổ vật lý. | Đạt tự động |
| STAB-09 | Thoát không còn capture/AI mồ côi | Test thành phần `RecordingTests.DisposeRetainsUnfinishedRecording`, `RecordingTests.StopReleasesLeaseAndReservationJob` kiểm backend giả. Cần người kiểm tay: đóng app khi ghi và sau Stop; kiểm process capture còn/mất và recovery; AI bổ sung M3. | Cần kiểm tay |
| STAB-10 | Hai instance chỉ một coordinator/cleanup | Test thành phần `DesktopIntegrationTests.SecondInstanceForwardsPathAfterMalformedClient`, `StorageTests.Cross_instance_coordinators_serialize_read_modify_write`. Cần người kiểm tay: mở hai exe đồng thời rồi mở MP4; chỉ một app nhận file, không có hai cleanup độc lập. | Cần kiểm tay |
| STAB-11 | Đổi cache root sau Copy giữ đường dẫn cũ | Test thành phần `StorageTests.Cache_root_change_retains_registry_and_old_files` chỉ kiểm registry/path cũ. Cần người kiểm tay: Copy ở root cũ, đổi root, quay clip mới; dán clip cũ trước TTL và kiểm cleanup quản lý cả hai root. | Cần kiểm tay |

## Xác minh E2

Các lệnh chạy trực tiếp trong workspace Windows; không restore, không thêm package. E2 không sửa/skip test hiện có và không bật biến môi trường bỏ test native. Các thay đổi đồng thời của worker khác được giữ nguyên.

| Lệnh | Kết quả thực chạy |
| --- | --- |
| `dotnet build NeveMedia.sln --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/` | Đạt; 0 lỗi, 0 cảnh báo; 15,57 giây. |
| `dotnet test tests/NeveMedia.Tests --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/` | Đạt 219/219; failed 0, skipped 0; 57 giây. |
| `dotnet test tests/NeveMedia.Windows.Tests --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/` | Lượt đầu đạt 199/199, skipped 0 (1 phút 50 giây). Sau cập nhật đồng thời của worker khác: **217 đạt / 1 fail / 0 skip / 218 tổng**, exit 1 (2 phút 13 giây); lỗi `RecordingControllerLifecycleTests.CancelledStartInterruptsPreparedHandshakeBeforeReady`, xem E2-F01. Cả 4 ca acceptance Windows mới và 4 test native clipboard đều đạt ở lượt cuối. |

E2 thêm **6 phương thức / 9 ca**, tất cả đạt, không skip: lõi 5 ca (ACC-08, ACC-13, ACC-16 × 3 lease), Windows 4 ca (ACC-11, ACC-12 × 2 mốc TTL, ACC-15). Các ACC còn lại tái sử dụng test hiện có, không nhân bản test chỉ để đổi tên. Đã đối chiếu 55 ID duy nhất, 76 tên test có trong mã và 14 bước kiểm tay. Không chạy capture/kiểm UI bằng mắt; các test native clipboard chạy đạt không chứng minh Explorer đã paste thành công. Dừng ở báo cáo lỗi E2-F01, không mở rộng sửa ngoài phạm vi hay làm yếu test để xanh toàn bộ suite.

Test runner có thông báo `VSTEST_ARTIFACTS_DIRECTORY environment variable was not found` và tự dùng thư mục tạm riêng; không làm test thất bại. E2 không đổi dependency/config ngoài phạm vi.

## Phát hiện

> **Cập nhật 2026-11-27:** E2-F01 (hủy Start không ngắt handshake đã Prepare) đã sửa trong RecordingController.TakePreparedHostAsync (truyền token của Start, hủy là dừng handshake ngay); 13/13 test vòng đời đạt. Test clipboard thật chập chờn do nhiều tiến trình test chạy song song cùng chạm một clipboard hệ thống (và NRE khi OpenClipboard bận — đã thêm retry có giới hạn); khi chạy tuần tự: 15/15 và 2 lượt toàn bộ đạt.
- **E2-F01 — Hủy Start chưa ngắt handshake được Prepare trước đó.** Vị trí: `src/Desktop/Services/Recording/RecordingController.cs:62` gọi `TakePreparedHostAsync(request)` không truyền token của Start; `src/Desktop/Services/Recording/RecordingController.cs:110` chờ `warm.Connect` trực tiếp. Token ở `Prepare` (dòng 87) là token khác. Cách tái hiện: Prepare với worker đã launch nhưng chưa trả WorkerReady, gọi Start cùng request, hủy token của Start; handshake chưa bị hủy và Start có thể còn chờ tới connect timeout. Test worker khác bổ sung trong lúc E2 chạy đã **FAIL thực tế** tại `tests/NeveMedia.Windows.Tests/RecordingControllerLifecycleTests.cs:167`: `CancelledStartInterruptsPreparedHandshakeBeforeReady`, thông báo `Start cancellation must reach the prepared handshake before WorkerReady; otherwise it waits for the connect timeout.` Có thể tái hiện riêng bằng `dotnet test tests/NeveMedia.Windows.Tests --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/ --filter FullyQualifiedName~CancelledStartInterruptsPreparedHandshakeBeforeReady`. E2 không sửa production code, không sửa/skip test của worker khác; lỗi giữ nguyên để chủ phần việc xử lý. Đây không phải test acceptance mới của E2.
- Không phát hiện lỗi sản phẩm được tái hiện bởi 9 ca acceptance mới; không có test E2 bị skip vì BUG. Không sửa code sản phẩm.
- Lượt lõi đầu có một lỗi thiết lập test ACC-08: gán `ParentId` sau khi lưu artifact trái contract bất biến (`src/Infrastructure.Storage/SqliteArtifactStore.cs:209`). Đã sửa **test** để khởi tạo artifact con cùng `ParentId` ngay lần lưu đầu; lượt lõi cuối 219/219 đạt. Đây không phải phát hiện lỗi sản phẩm.
- Khoảng trống STAB-03/STAB-04 là thiếu bằng chứng kiểm thử, chưa đủ để kết luận lỗi sản phẩm. Các kết quả cần GUI/capture và paste thực vẫn giữ trạng thái kiểm tay.

## Tổng hợp trạng thái

| Nhóm | Đạt tự động | Chưa có test | Cần kiểm tay | Chưa áp dụng M1 | Tổng |
| --- | ---: | ---: | ---: | ---: | ---: |
| ACC | 9 | 0 | 8 | 1 | 18 |
| MED | 0 | 0 | 10 | 4 | 14 |
| AI | 0 | 0 | 1 | 11 | 12 |
| Stability | 2 | 2 | 5 | 2 | 11 |
| **Tổng** | **11** | **2** | **24** | **18** | **55** |

## Người dùng kiểm thật — ưu tiên theo luồng (14 mục)

1. **Quay:** cấu hình sạch chưa model, quay 30 giây ở màn hình/cửa sổ/vùng; Pause/Resume ba lần rồi Stop. Xem kết quả và không yêu cầu AI (ACC-01/04, AI-T01, MED-02/03).
2. **Quay dài:** lần lượt 720p30/1080p30 có audio 10 phút; đo drift đầu/giữa/cuối ≤150 ms, thử không audio và ghi duration (MED-01/02).
3. **Nguồn quay:** DPI 100/150/200%, màn tọa độ âm; resize/minimize/đóng nguồn, ngắt mic/output/rút màn; kiểm giới hạn HDR/nội dung bị chặn (MED-04/05/06/13).
4. **Quay lỗi:** trên dữ liệu thử, kill worker lúc ghi/finalize và giả lập disk-full an toàn; mở lại/recovery, không công bố file hỏng (MED-07/08).
5. **Quay và vận hành:** lặp 20 vòng quay/stop/copy/đóng preview, theo dõi tài nguyên; thử hotkey conflict, bàn phím/screen reader và hai instance; khi thoát kiểm worker mồ côi (STAB-01/06/09/10).
6. **Copy:** Copy khi Ready và AutoCopy; gây clipboard bận rồi thay nội dung từ app khác trong lúc cleanup; UI phản hồi, không mất clip/clear nội dung mới (ACC-04/07).
7. **Dán:** Ctrl+V Explorer, phát MP4 vừa dán; lặp sau thoát hoàn toàn app trong TTL. Copy B/text khi upload A chậm để xác nhận A vẫn còn trong hạn (ACC-01/03/06).
8. **Dán và TTL:** với dữ liệu thử/retention cấu hình, để app ở tray tới hết hạn; thử thoát qua TTL rồi mở lại; hết lease mới được dọn (ACC-11/12/16).
9. **Dán và đổi cache:** Copy A, đổi cache root, quay B; dán A trong TTL, kiểm B ở root mới và cleanup biết cả hai root (STAB-11).
10. **Save:** Save As và Copy + Save ra ngoài cache; hủy Save, chọn đích trong cache, thử ghi đè path đã chia sẻ; xác nhận input/clipboard/bản Save an toàn (ACC-02/05/08/09/10/14; nén/cắt thực kiểm ở M2).
11. **Save đường dẫn:** dùng Unicode/dấu cách/>260 ký tự cho cache và đích Save; quay/Copy/dán/Save/phát, ghi rõ giới hạn Windows thực tế (ACC-18).
12. **Phát preview:** phát clip gốc, bản dán và bản Save; tua cơ bản, fullscreen/Esc, đổi màn/resize; controls không bị che (MED-14; tốc độ/track đầy đủ M2).
13. **Phát và xóa:** đang preview thì yêu cầu xóa; thử file bị xóa ngoài và clipboard foreign/mixed tham chiếu file hết hạn; hiển thị Missing/hoãn rõ, không Copy thành công sai (ACC-15/16/17).
14. **Đích chia sẻ:** ghi phiên bản Explorer/app chat/browser và kết quả paste/drag/attach/preview theo mục 18.5; chỉ thử ở vùng soạn thảo, không tự gửi tin nhắn. Chưa thử thì ghi “Chưa kiểm thử”.
