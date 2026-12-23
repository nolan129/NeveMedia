# AGENTS.md — NeveMedia

Ứng dụng desktop Windows (WPF, .NET 10): quay màn hình, phát video, phụ đề/dịch AI local, nén/cắt. Chỉ dùng cá nhân.

- Đặc tả (nguồn sự thật): `Docs/Local_Media_Toolkit_App_Design.md` (v1.1, mục "Nhật ký thay đổi v1.1" thắng nội dung cũ).
- Giao diện: bám 9 mockup trong `Docs/mockups/`, trừ shell/điều hướng và bộ công cụ chụp/quay theo `Docs/CAPTURE_SHELL_DESIGN.md` (thắng mockup cũ).
- File trạng thái: `Docs/PROJECT_STATE.md`, `Docs/NEXT_STEPS.md`, `Docs/DECISIONS.md` — đọc đầu session, cập nhật cuối session.
- Cấu trúc mã: theo mục 11.5 đặc tả (`src/`, `native/`, `workers/`, `contracts/`, `tests/`, `packaging/`).
- Quy ước: UI/ViewModel không gọi trực tiếp FFmpeg, xóa cache hay sửa clipboard; không xóa file `UserSaved`/`ImportedReference`; không ghi đè artifact đã chia sẻ; AI không được block recorder.
- Build: `dotnet build NeveMedia.sln` (SDK 10.0.x, Windows).
- Rust (`rust/`, trình phát mới, theo `Docs/RUST_MIGRATION_PLAN.md`): chạy `cargo test` / `cargo build --release -p nm-app` trong `rust/`, đặt `CARGO_TARGET_DIR` trên ổ C:. Test phát thật cần `NM_LIBMPV` và `NM_FFMPEG`, thiếu thì tự bỏ qua. Rust chỉ đọc `metadata.sqlite`; mọi ghi đi qua C#. Khay hệ thống và phím nóng khi rảnh nằm ở `NeveMediaPlayer.exe --tray`; C# chỉ chạy khi cần. Chạy thử cạnh bản đang cài: xem "(GD 2)" trong `Docs/DECISIONS.md`.
