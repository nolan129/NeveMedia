# B3 — libmpv player và preview

`MpvPlayer` thực thi `IPlayerService`. Một thread riêng sở hữu toàn bộ P/Invoke,
command queue (tối đa 128), event loop và `mpv_terminate_destroy`. `Changed` chạy
trên thread này; `PlayerPlaybackViewModel` chuyển về dispatcher và bỏ event từ
instance đã đóng. API thời gian dùng `long` microsecond; chỉ adapter native đổi
sang giây thập phân. Seek/open/chọn audio tăng generation cho điểm nối AI sau này.
Không đọc video vào RAM, không chạy FFmpeg, không sửa/xóa video nguồn.

`PlayerSurface` dùng chung cho màn 05 và preview 04. Preview nhận `PreviewPath`
chỉ khi artifact thật đã Ready và chưa bị xóa, mở paused để hiện frame đầu; không
cho drop file khác vào preview. Unloaded đóng decoder trước khi HWND bị hủy.
Fullscreen chuyển cùng surface sang cửa sổ riêng, giữ decoder; controls ở hàng
riêng ngoài HWND, ẩn sau 3 giây và hiện khi di chuột/phím. Esc cục bộ thoát.
Vị trí fullscreen lấy bounds pixel vật lý của monitor chứa cửa sổ chủ, bao gồm
monitor có tọa độ âm; không quy đổi bằng DPI giả định cố định.
AI live được vô hiệu hóa rõ ràng cho M3, không có độ trễ giả.

## Dependency offline

Không thêm NuGet. Desktop chỉ copy `poc/PoC2-Mpv/deps/libmpv-2.dll` khi có sẵn;
thiếu/sai kiến trúc sẽ báo lỗi ngay trên màn Phát, các phần khác vẫn chạy.
Để cài ngoài sandbox: lấy archive **mpv-dev x86_64** từ
https://github.com/shinchiro/mpv-winbuild-cmake/releases, giải nén bằng 7-Zip,
đặt `libmpv-2.dll` vào thư mục deps nói trên và build lại. Không dùng DLL x86.
Hướng dẫn tải/kiểm hash đầy đủ: `poc/PoC2-Mpv/README.md`; không tự tải lúc build.
Bản đã có của PoC: `20261111 git-bcde6b93cc`, SHA-256 DLL
`88504EE5560942A955405E99DFB5971368E4CF851321F36565BF2A667271DB1B`.
Không ghi đè DLL hiện hữu khi chưa đối chiếu nguồn/hash.

## Điểm nối activation

SingleInstance hiện chỉ có payload cố định `activate`, không có đường dẫn.
Từ coordinator trên UI dispatcher gọi `PlayerActivation.Open(shell, absolutePath)`:
nó điều hướng màn 05, giữ yêu cầu đến khi view load, và mở file cả khi view đã mở.
Chưa nối command line hoặc truyền path qua pipe vì các file đó ngoài phạm vi B3.
Lớp `PlayerViewModel` cũ nằm trong `MainViewModel.cs` giữ vai trò marker điều hướng;
view sở hữu `PlayerPlaybackViewModel`, không cần sửa file chung đó.

## Kiểm offline

Chạy từ root, với cache/PoC2 đã restore sẵn:

```powershell
dotnet build src/Desktop --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/
dotnet test src/Desktop/Services/Player/Checks/Player.Checks.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/
dotnet test src/Desktop/Services/Player/Checks/Player.Checks.csproj --no-restore -p:NuGetPackageRoot=C:/Users/<user>/.nuget/packages/ -p:PlayerCheckMode=--render
```

Đây là harness STA opt-in, **không phải xUnit**. Nó dùng framework assets không
package đã restore của PoC2 qua `ProjectAssetsFile`, tham chiếu DLL Desktop vừa
build, không restore/network hoặc sửa PoC. Source `.cs.txt` tránh bị Desktop
compile như entry point; intermediate nằm trong `.build/` để không lọt vào glob
compile của Desktop. Evidence mỗi lần chạy nằm trong thư mục mới
`src/Desktop/artifacts/b3-yyyyMMdd-HHmmss-fff/`; chỉ sao chép fixture của PoC.
Các bản sao media/evidence được giữ lại để review, không xóa dữ liệu.

Headless dùng `vo=null/ao=null`, đo playback thực cho cả 6 tốc độ sau khi time-pos
đã tiến; kiểm pause/seek/generation, tracks, SRT/ASS/VTT, input lỗi, concurrency,
chống overwrite và Dispose → mở exclusive → rename bản sao. GUI dùng HWND thật
trong cửa sổ ngoài màn hình, kiểm screenshot native, fullscreen/Esc, resize,
preview Ready/paused và rời màn giải phóng file, binding errors.
PNG WPF `05-player*.png`/`04-result.png` chỉ render layout; vùng HWND đen là giới
hạn `RenderTargetBitmap`, không phải bằng chứng video bị đen. `decoded-frame.png`
được libmpv xuất riêng từ frame thật, không ghép vào ảnh giao diện.

Kết quả 26/11/2026: solution build offline **0 warning / 0 error**; native
headless **38 checks PASS** (`artifacts/b3-20261126-190116-118/results.log`),
WPF/GUI bản cuối **19 checks PASS**, binding log rỗng
(`artifacts/b3-20261126-190856-361/`). GUI gồm Ready-gate, activation khi view
chưa/đã mở, seek qua transport, fullscreen tự ẩn/hiện và Esc, resize 820/1280,
preview frame đầu, đóng cả hai màn rồi mở exclusive/rename fixture. Bộ Desktop
STA regression cũ **54 checks PASS** (`artifacts/logic-tests.log`).

**Claude cần kiểm thật:** video/audio nghe-nhìn, dialog mở/nạp/lưu, kéo thả từ
Explorer cả khi trỏ trên HWND, seek kéo liên tục/bàn phím, Esc khi focus native,
controls fullscreen tự ẩn/hiện, màn hình phụ và DPI 100/150/200%, nhiều audio
track/codec khác nhau. Không suy ra các mục này đã nghiệm thu từ test tự động.
Player hiện chưa nối operation lease với storage; orchestrator cần nối/kiểm
cleanup TTL với preview đang mở trước khi nghiệm thu retention toàn ứng dụng.
