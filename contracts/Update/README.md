# Manifest cập nhật Windows — SYS-03

Nguồn cố định: GET https://api.github.com/repos/nolan129/NeveMedia/releases/latest.
Chỉ nhận release ổn định, tag v<SemVer>, hai asset update-manifest.json và
NeveMedia-Setup-<version>.exe. Version manifest phải khớp chính xác tag (bỏ v) và mới
hơn bản đang chạy. URL package phải khớp asset của tag trong
https://github.com/nolan129/NeveMedia/releases/download/.
Chuyển hướng tải chỉ HTTPS trong GitHub Releases hoặc *.githubusercontent.com, tối đa 5 lần.
Không token/cookie/dữ liệu người dùng. API headers: Accept application/vnd.github+json,
X-GitHub-Api-Version 2022-11-28, User-Agent NeveMedia-Updater/<version>.

Schema v1 giữ **ECDSA P-256 / SHA-256**, chữ ký 64 byte IEEE P1363 (r || s), base64.
schema = nevemedia.update.ecdsa-p256.v1. Không thêm NuGet.
Chuẩn hóa phần thân trước khi ký/xác minh:

- JSON UTF-8, không BOM/whitespace; bỏ duy nhất trường signature ở gốc.
- Sắp xếp khóa object ordinal, cả gốc và từng package; giữ nguyên thứ tự array.
- Utf8JsonWriter mặc định của System.Text.Json (escape Unicode/HTML); số Int64 thập phân.
- Không normalize Unicode; không cho trường trùng/lạ, null/boolean.
- minimumVersion và packages[].kind vắng mặt thì bỏ hẳn; kind nếu có phải là installer.
- Ngày UTC yyyy-MM-ddTHH:mm:ssZ; SemVer 2, build metadata không ảnh hưởng so sánh.

Manifest tối đa 256 KiB; bộ cài tối đa 1 GiB; quota Updates 4 GiB, dự phòng ổ đĩa 1 GiB.
Tải vào %LOCALAPPDATA%/NeveMedia/Updates/<version>/<attempt>/; kiểm size/SHA-256 trước khi
chạy và kiểm lại với file khóa ghi khi bàn giao. Từ chối reparse/link.
Không giải nén hay sửa thư mục cài đặt. Inno Setup chịu trách nhiệm nâng cấp và chạy lại.
Tham số: /SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1.
Kiểm tác vụ bận trước bàn giao; lỗi launch giữ app chạy; gọi đường Thoát hiện có sau launch.
Dọn staging từ 7 ngày hoặc version cũ hơn, bảo vệ installer đang chạy bằng marker PID.

Khóa công khai SPKI PEM do chủ dự án cung cấp ở src/Desktop/Services/Update/ReleasePublicKey.cs.
Pem rỗng: vẫn kiểm tra release, báo "Bản này chưa cấu hình khóa phát hành", chặn tải/cài.
Không sinh khóa phát hành; test dùng khóa ngẫu nhiên. Khóa riêng chỉ đọc từ PrivateKeyPath.
Tạo manifest bằng packaging/Make-UpdateManifest.ps1 -InstallerPath <exe> -Version <SemVer>
-PrivateKeyPath <PEM bên ngoài repo> -OutputPath <update-manifest.json> [-Repo nolan129/NeveMedia].
Đăng cả manifest và exe lên cùng release v<version>.

Setting update.github.preferences.v1 lưu CheckOnStartup (mặc định true), LastCheckedAt UTC,
SkippedVersion. Setting URL cũ được bỏ qua khi đọc, không còn UI URL.
Mở app: một lần mỗi session, cách lần kiểm trước ít nhất 1 giờ; kiểm thủ công bỏ giới hạn.
Cờ dòng lệnh đặc biệt tắt startup check; bận hoặc chưa có cửa sổ chính thì hoãn.
Timeout kiểm toàn bộ <=15 giây; lỗi mạng tự động im lặng; không có kiểm nền định kỳ.
