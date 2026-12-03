# Manifest cập nhật portable — SYS-03

Schema v1 dùng **ECDSA P-256 / SHA-256**, chữ ký 64 byte IEEE P1363 (r || s), base64.
.NET 10 BCL không cung cấp API Ed25519; không thêm NuGet và không tự triển khai thuật toán.
Không trộn thuật toán: `schema = nevemedia.update.ecdsa-p256.v1` xác định rõ thuật toán.

Chuẩn hóa phần thân trước khi ký/xác minh:

- JSON UTF-8, không BOM/whitespace; bỏ duy nhất trường `signature` ở gốc.
- Sắp xếp khóa object bằng ordinal, cả gốc và từng package; giữ nguyên thứ tự array.
- `Utf8JsonWriter` mặc định của System.Text.Json (bao gồm cách escape Unicode/HTML); số nguyên Int64 thập phân, không exponent.
- Không normalize Unicode; không cho trường trùng tên, trường lạ, null/boolean. `minimumVersion` vắng mặt thì bỏ hẳn.
- Ngày phát hành UTC chính xác `yyyy-MM-ddTHH:mm:ssZ`; version theo SemVer 2, build metadata không ảnh hưởng so sánh.

Manifest tối đa 256 KiB, zip tối đa 1 GiB, giải nén tối đa 2 GiB/30000 entry; quota Updates 4 GiB,
giữ tối thiểu 1 GiB trống. Nếu hết quota, người dùng dọn các lần tải cũ trong Updates khi không tải/cài.
Zip phải chứa nội dung portable trực tiếp ở gốc, gồm `NeveMedia.Desktop.exe`, `Apply-Update.ps1`.
Không gói thêm thư mục bọc bên ngoài. Không chứa symlink/junction/đường dẫn đặc biệt Windows.

Khóa tin cậy: đặt **khóa công khai SPKI PEM** do chủ dự án cung cấp tại
`src/Desktop/Services/Update/ReleasePublicKey.cs`, build lại app rồi mới phát hành.
Hiện giá trị rỗng: xác minh luôn từ chối, không thể tải/cài; không dùng khóa mẫu cho bản phát hành.
Khóa riêng PEM PKCS#8/SEC1 chỉ nằm ngoài repo, chủ dự án giữ; không lưu trong setting hoặc tải từ manifest.
Chủ dự án tự tạo/giữ cặp khóa một lần bằng ECDsa.Create(ECCurve.NamedCurves.nistP256), xuất riêng
ExportPkcs8PrivateKeyPem() và ExportSubjectPublicKeyInfoPem(). Không đổi khóa mỗi bản phát hành.

Lỗi helper ghi `apply-result.log` trong staging, hiện thông báo và thử mở lại bản cũ khi rollback.
Rollback bao phủ lỗi copy/rename/khởi chạy và exit lỗi trong 2 giây đầu; không chứng minh sức khỏe toàn app
hoặc đảo migration dữ liệu. Giữ `.bak` có marker sở hữu; không tự xóa `.bak` của người dùng.
Mặc định URL rỗng, không auto-check; mạng chỉ GET với UA chung, redirect HTTPS tối đa 5 lần.
