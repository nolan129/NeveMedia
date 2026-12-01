# AGENTS.md — NeveMedia

Ứng dụng desktop Windows (WPF, .NET 10): quay màn hình, phát video, phụ đề/dịch AI local, nén/cắt. Chỉ dùng cá nhân.

- Đặc tả (nguồn sự thật): `Docs/Local_Media_Toolkit_App_Design.md` (v1.1, mục "Nhật ký thay đổi v1.1" thắng nội dung cũ).
- Giao diện: bám 9 mockup trong `Docs/mockups/`, trừ shell/điều hướng và bộ công cụ chụp/quay theo `Docs/CAPTURE_SHELL_DESIGN.md` (thắng mockup cũ).
- File trạng thái: `Docs/PROJECT_STATE.md`, `Docs/NEXT_STEPS.md`, `Docs/DECISIONS.md` — đọc đầu session, cập nhật cuối session.
- Cấu trúc mã: theo mục 11.5 đặc tả (`src/`, `native/`, `workers/`, `contracts/`, `tests/`, `packaging/`).
- Quy ước: UI/ViewModel không gọi trực tiếp FFmpeg, xóa cache hay sửa clipboard; không xóa file `UserSaved`/`ImportedReference`; không ghi đè artifact đã chia sẻ; AI không được block recorder.
- Build: `dotnet build NeveMedia.sln` (SDK 10.0.x, Windows).
