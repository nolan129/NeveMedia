# Glossary — nghiệm thu dw/glossary, 2026-12-03

Đạt mục tiêu giữ thuật ngữ cho NLLB/Qwen trên bộ câu cố định và kiểm render khối Cài đặt.
**Chưa nghiệm thu build 0/0**: sandbox không truy cập được NuGet audit, còn NU1900.

## Các biến thể chạy thật

Bộ câu không đổi: **20 câu / 25 lần xuất hiện / 5 thuật ngữ cho mỗi cặp en→vi và zh→vi**.
Chấm số lần xuất hiện đúng chuỗi đích, phân biệt hoa/thường; không đổi tiêu chí khi model viết hoa đầu câu.
Python của runtime AI, CT2 CUDA int8_float16, model NLLB-600M và Qwen3-4B đã cài; không tải model/gói mới.

| Biến thể | en→vi | giây/20 câu en | zh→vi | giây/20 câu zh | Kết luận |
|---|---:|---:|---:|---:|---|
| Qwen ban đầu, prompt liệt kê | 19/25 (76%) | 22,53 | 18/25 (72%) | 15,30 | Chưa đạt |
| Prompt nhấn mạnh verbatim, đầu ra thô | 19/25 (76%) | 10,84 | 18/25 (72%) | 10,76 | Không tăng retention |
| Prompt nhấn mạnh + chuẩn hóa chữ hoa/thường đích | 25/25 (100%) | 10,84 | 25/25 (100%) | 10,76 | Loại: đảo nghĩa trước/sau ở câu zh cuối |
| Prompt gốc, đầu ra thô đo lại | 19/25 (76%) | 10,53 | 18/25 (72%) | 10,38 | Đối chứng cùng inference |
| **Prompt gốc + chuẩn hóa chữ hoa/thường đích — chọn** | **25/25 (100%)** | **10,53** | **25/25 (100%)** | **10,38** | Đạt, mỗi câu 1 lần gọi LLM |
| NLLB placeholder, đo lại | 25/25 (100%) | 4,11 | 25/25 (100%) | 3,72 | Đạt; ban đầu cũng 100%/100% |

Raw/canonical trong mỗi lần chạy dùng **cùng đầu ra inference**, cùng thời gian tổng (gồm xử lý chuỗi).
Chỉ sửa cách viết của thuật ngữ ĐÍCH đã có trong bản dịch; không thêm thuật ngữ thiếu, không đoán từ đồng nghĩa.
Ví dụ `Mạng nơ ron` → `mạng nơ ron` đúng khai báo, kể cả đầu câu. Kiểm đủ số lần xuất hiện; thiếu thì pending/lỗi rõ.
Đã đọc 40 bản dịch sau cùng. Câu zh cuối giữ đúng thứ tự: `Trước khi bắt đầu học máy, hãy mở Ngân Hà.`
Tất cả hàng chạy thật có `placeholderArtifacts=0`, failures=0; NLLB không cần fallback ở bộ này.
Qwen sau cùng 0,53/0,52 giây/câu, dưới ngưỡng ~1,6× 22,53 giây/20 câu en (36,05 giây).
Không suy ra tăng tốc do prompt: các lần chạy khác tải máy/cache. **Thời gian nạp Qwen 41,58 giây** ở lần cuối,
137,12 giây ở biến thể trước, tách khỏi thời gian dịch; không phải số đo live end-to-end.
Số liệu và đầu ra tổng hợp nằm trong [glossary-benchmark.json](glossary-benchmark.json), gồm baselineRows, variants và comparisonRuns.

## Render và test

- `GlossaryUiVerification` mở SettingsWindow thật với dịch vụ giả, chọn Phụ đề AI > Dịch phụ đề, ở 820/1000 × 780 DIP.
- 37 kiểm riêng: bảng 6 cột, chọn nhiều; thêm/sửa/xóa một mục qua nút thật; công tắc; nhập/xuất CSV qua ViewModel;
  nút nhập/xuất file hiện đủ; bảng/form/nút vừa chiều ngang; cuộn tới khối; binding trạng thái lỗi CSV.
- Render toàn bộ: **exit 0, 464 pass / 0 fail**; `glossary-bindings.log` và `binding.log` rỗng.
- 6 PNG: `src/Desktop/artifacts/glossary-settings-{820,1000}-{table,editor,import}.png`.
  Đã xem ảnh 820-editor và 1000-import; bảng dài cuộn bên trong, khối cài đặt dùng cuộn dọc sẵn có.
- `libmpv-2.dll` copy từ bin repo chính đúng đường dẫn brief vào bin worktree; chỉ dependency chạy, không commit.
- Python **306 pass**; C# lõi **465 pass / 2 skip opt-in**; Windows **162 pass / 0 skip** đúng filter dưới đây.
  Không chạy NativeClipboardTests hay cả Windows suite. Hai integration skip trong suite C# không thay số đo thật Python ở trên.
- Build thường: 0 lỗi / 18 cảnh báo NU1900; dự phòng: **0 lỗi / 9 cảnh báo NU1900**. Không tắt/suppress audit,
  không đổi dependency/config để tạo 0/0. Cần chạy lại khi NuGet truy cập được. `git diff --check` pass.

```powershell
dotnet build NeveMedia.sln -m:1 -nr:false
dotnet build NeveMedia.sln --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
dotnet test tests/NeveMedia.Tests/NeveMedia.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~Glossary|FullyQualifiedName~Translat|FullyQualifiedName~Ai' -m:1 -nr:false
dotnet test tests/NeveMedia.Windows.Tests/NeveMedia.Windows.Tests.csproj --no-build --no-restore --filter 'FullyQualifiedName~Glossary|FullyQualifiedName~Translat|FullyQualifiedName~Ai' -m:1 -nr:false
$python = 'C:\Users\<user>\AppData\Local\NeveMedia\Runtimes\ai\Scripts\python.exe'
$env:PYTHONPATH = (Join-Path (Get-Location) 'workers/ai')
$env:PYTHONIOENCODING = 'utf-8'
& $python -m unittest discover -s workers/ai/tests
$env:NM_AI_TESTS = '1'
& $python workers/ai/tests/benchmark_glossary.py --nllb 'C:\Users\<user>\AppData\Local\NeveMedia\Models\nllb-200-distilled-600M-ct2-int8\302d78f00e6fdb50a1064059df7c392b735e9d05' --qwen 'E:\NEVE-studio\01. Dự án và phần mềm\NeveMedia\Models\qwen3-4b-instruct-2507-ct2-int8\ab26c167dd687295980bbfc9f6b696f455b794c4' --out tests/glossary-benchmark.json
$exe = (Resolve-Path 'src/Desktop/bin/Debug/net10.0-windows10.0.19041.0/NeveMedia.Desktop.exe').Path
Start-Process -FilePath $exe -ArgumentList '--render-check' -WindowStyle Hidden -Wait -PassThru
```

## Cloud và giới hạn

Google NMT: văn bản HTML-encode; chỉ thuật ngữ khớp được thay bằng đích trong `span translate="no" class="notranslate"`.
Gemini: chỉ các cặp khớp câu hiện tại vào prompt; chuẩn hóa case đích đã có rồi kiểm đủ thuật ngữ. Không gửi cả glossary.
Thiếu key dùng fallback NLLB với glossary local như luồng cũ. Các translator dùng chung cho live final/capture; vi→en của capture
được nối về cùng translator có glossary, không sửa Services/Capture. NLLB/Qwen file và sau quay đi qua cùng worker.
Cloud chỉ được kiểm bằng fake HTTP/unit tests; **chưa gọi Google NMT/Gemini thật vì không có key**.
Chưa kiểm tay dialog file CSV, xác nhận xóa nhiều, quay/live âm thanh thật. Render có XAML/binding thật nhưng không thay nghiệm thu thiết bị.
Worker/runtime còn cảnh báo tokenizer regex của Qwen (có từ trước), không tự đổi tokenizer/ASR/model trong phạm vi này.

## Hieu dinh (Claude, 2026-12-03): chuan hoa chu hoa/thuong dau cau
- Ban dau tieu chi cham la dem CHUOI DICH CHINH XAC, phan biet hoa/thuong, nen chu hoa dau cau cua LLM (vd 'Mang no-ron ...' khi thuat ngu khai bao 'mang no-ron') bi tinh la MAT thuat ngu: Qwen 76%/72% phan lon la artifact cua cach cham, khong phai mat thuat ngu.
- Buoc 'chuan hoa chu hoa/thuong' cua ban truoc ep thuat ngu ve dung cach viet khai bao o MOI vi tri, ke ca dau cau -> cau dau tien bi viet thuong ('mang no-ron la ...'), lam xau phu de. Da sua: thuat ngu dich khai bao chu thuong nhung dung dau cau (dau van ban, sau dau cham/hoi/than/xuong dong, sau ngoac kep/gach dau dong) GIU chu hoa chu cai dau; o noi khac van ep dung cach viet khai bao.
- Tieu chi dem 'giu thuat ngu' (Python count_term, C# CloudGlossary.CountTerm/RequireTargets): chap nhan dung chuoi dich, hoac CHI o dau cau dang viet hoa chu cai dau; viet hoa o giua cau (vd 'Co Mang no ron') van la khong giu (kiem thu: test_glossary.py, CloudGlossaryCaseTests.cs).
- Do lai that (cung bo 20 cau/25 lan, cung runtime/model): NLLB en 25/25, zh 25/25; Qwen en 25/25 (11,91 s/20 cau), zh 25/25 (11,75 s/20 cau); 1 lan goi LLM/cau; placeholderArtifacts=0. Dau ra tho cua Qwen (truoc chuan hoa) cung dat 25/25 theo tieu chi nay.