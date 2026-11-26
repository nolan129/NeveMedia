# PoC3 — Windows file clipboard

**Kết quả: PASS phần tự động, 9/9 test.** Đọc lại bằng process mới sau publisher thoát đã PASS; paste thật Explorer còn chờ xác nhận tay. Người dùng đã restore ngoài sandbox; phiên tiếp tục chỉ build/test `--no-restore`, không thêm package.

**Test ghi đè clipboard hiện tại (đã chấp thuận).** Chạy một bộ test clipboard mỗi lần, tránh Copy từ app khác trong lúc đo. Giữ nguồn trong `artifacts/files/` để còn paste; không tự clear clipboard hoặc xóa nguồn sau test.

## File và cách chạy

- `Clipboard.Core/`: WPF DataObject trên STA riêng có Dispatcher/message loop; publish bằng `OleSetClipboard` + `OleFlushClipboard`, tương đương mục đích lưu bền của `copy: true`. Không dùng retry ẩn của WPF trong production publish.
- Packet: đúng một đường dẫn MP4 tuyệt đối qua CF_HDROP; Copy DWORD=1; registered marker `NeveMedia.PoC3.PacketId.v1` chứa GUID 16 byte; Exclude có payload; history/cloud là DWORD=0. Không kèm plain text; OLE bổ sung FileName/FileNameW và format nội bộ.
- Retry tối đa 5 attempt, deadline 1.500 ms; backoff 50/100/200/400 ms + jitter 0–15 ms bằng `Task.Delay`. Nếu set thành công nhưng flush bận, kiểm tra `OleIsCurrentClipboard` trước khi flush tiếp; không giành lại packet bị thay. Deadline giới hạn retry, không ngắt native call đang chạy.
- Revoke dùng đúng một `OpenClipboard(HWND)` để kiểm tra marker + danh sách đúng một file rồi `EmptyClipboard` trong cùng khóa. Foreign/unreadable/busy giữ nguyên; không xóa file.
- Listener `WM_CLIPBOARDUPDATE` chỉ ghi số thông báo/sequence; không suy ra đã paste hoặc publish/clear/delete. Reader chỉ đọc HGLOBAL metadata giới hạn (marker ≤64 byte, file list ≤128 KiB/64 path), không deserialize OLE object không tin cậy.
- `Clipboard.Probe/`: console STA + WPF service; `read`/`diagnose` chỉ đọc, `test-*` là lệnh test có ghi/giữ khóa. `Clipboard.Tests/` dùng xUnit hiện có, tắt parallel.
- `Read-Clipboard.ps1`: process reader mới, liệt kê formats/files và đối chiếu file/packet tùy chọn. `Test-AfterExit.ps1`: publish, chờ process thoát hoàn toàn rồi gọi script reader.

Chạy PowerShell từ thư mục này (SDK 10.0.404, runtime test 10.0.15, Windows session 1):

```powershell
$env:DOTNET_CLI_HOME = Join-Path $PWD '.dotnet'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build Clipboard.Tests/Clipboard.Tests.csproj --no-restore
dotnet test Clipboard.Tests/Clipboard.Tests.csproj --no-restore --logger 'console;verbosity=detailed' --logger 'trx;LogFileName=clipboard.trx' --results-directory TestResults
./Test-AfterExit.ps1
```

Không restore trong sandbox; cần các package đã restore sẵn, phiên bản `.csproj` giữ nguyên.

## Kết quả đo

| Kiểm tra | Kết quả |
| --- | --- |
| Build cuối | PASS, 0 warning/error; [build.log](build.log) |
| xUnit cuối | PASS **9/9**, **11,62 s**; [test.log](test.log), [TRX](TestResults/clipboard.trx) |
| Của app | Đúng marker/file → Revoked, OpenAttempts=1 |
| Foreign (6 case) | Text; file khác; cùng file không marker; cùng file marker khác; mixed list cùng marker; file khác cùng marker → Foreign; snapshot và sequence không đổi |
| Bận (process riêng + HWND riêng) | Revoke Busy, Win32=5, OpenAttempts=1; publish Busy, HRESULT=0x800401D0, **5 attempt / 797,56 ms**; clipboard không đổi |
| Dispatcher khi retry | ReadStatus trên STA hoàn thành trong timeout 300 ms khi publish vẫn pending |
| 200 MiB giả, 5 process mới | **209.715.200 byte**; total service-call min/median/max **30,64 / 31,33 / 31,48 ms**; mỗi lần 1 attempt, đều <500 ms |
| Sau publisher thoát, 5/5 | Reader process khác thấy đúng 1 file, GUID, Copy=1, History=0, Cloud=0, Exclude; không có CF_TEXT/CF_UNICODETEXT |
| Listener | 10 thông báo / 5 lần publish; đọc trạng thái không đổi sequence |
| Script sau thoát | PASS, total publish **38,46 ms**; [after-exit.log](after-exit.log) |
| Truy cập sandbox | OpenClipboard thành công lần đầu, Win32=0, session 1; [access.log](access.log) |

Đo gồm validation metadata, xếp lịch STA, tạo DataObject, set và flush; loại trừ startup process/service và tạo file. Tạo file bằng `FileStream.SetLength`, không đọc video vào `byte[]`; chỉ xử lý byte đường dẫn/metadata. [Chi tiết 200 MiB](artifacts/publish-200MiB.json). File `.mp4` giả không có container/media phát được.

Lịch sử: lượt mở rộng từng FAIL 2/9 do holder HWND NULL không tạo tranh chấp ổn định và reader gặp khóa ngắn hạn ([log cũ](test-initial-flaky.log)); đã đổi holder/reader sang HWND riêng và reader retry hữu hạn. Không tính lượt đó là PASS. [restore.log](restore.log) là lỗi mạng phiên trước, đã được người dùng xử lý.

## Explorer: xác nhận tay (chưa chạy)

1. Chạy `./Test-AfterExit.ps1` (hoặc thêm `-FilePath 'C:\path\real-video.mp4'`), đợi PASS; publisher đã thoát, giữ nguồn tồn tại.
2. Mở thư mục đích trống trong Explorer, nhấn Ctrl+V trước khi Copy nội dung khác.
3. Xác nhận đúng một file được tạo, so kích thước/hash với nguồn rồi ghi PASS/FAIL; dùng video thật nếu cần kiểm tra phát.

## Khuyến nghị ADR và giới hạn

Chọn CF_HDROP + metadata nhỏ, STA có message loop và OLE flush cho MVP; revoke nguyên tử bằng Win32 với HWND riêng. [Microsoft: OleFlushClipboard](https://learn.microsoft.com/en-us/windows/win32/api/ole2/nf-ole2-oleflushclipboard) mô tả paste sau shutdown; [clipboard formats](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats) mô tả cờ history/cloud.

Chỉ chốt nghiệm thu Explorer sau bước tay. Đã kiểm giá trị opt-out native; chưa xác nhận Win+V/cloud trên giao diện, clipboard manager bên thứ ba, chat/browser hoặc video thật. GUID là nhận dạng packet, không phải ranh giới bảo mật. Production còn cần Ready/lease/TTL, registry Publishing/Published và recovery theo đặc tả; file vẫn phải giữ trên đĩa. Chỉ thay đổi `poc/PoC3-Clipboard/`; không thêm vào solution, không sửa `src/`/`Docs/`, không commit.
