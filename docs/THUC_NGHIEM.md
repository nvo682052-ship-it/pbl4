# Thực nghiệm HTTP phân đoạn trên Windows

Ngày đo 18/12/2026 theo giờ Việt Nam. Cột UTC trong CSV lấy giờ quốc tế. Máy Windows 10.0.22631, 12 CPU logic, .NET 8.0.30, Release. Tệp mẫu được tạo từ block 256 KiB với seed 2026. Tất cả 89 lượt dùng cho ba bảng dưới đây khớp SHA-256 chuẩn. Các lần thử với độ sâu ghi khác, kiểm tra UI và lượt bị lỗi mở tệp lúc phát triển không gộp vào ba bảng.

## Thiết kế đối chứng

| Phương pháp | Cách thực thi | HTTP | Ghi theo offset |
| --- | --- | --- | --- |
| A | Tuần tự, một worker | Một GET toàn tệp | RandomAccess.Write |
| B | Tạo N System.Threading.Thread và Join | Hàng đợi 32 Range | RandomAccess.Write |
| C | N tác vụ trên thread pool | Hàng đợi 32 Range | RandomAccess.Write |
| D | N tác vụ trên thread pool | Hàng đợi 32 Range | RandomAccess.WriteAsync trên handle bất đồng bộ |

Worker là số vòng xử lý đồng thời, mỗi vòng giữ tối đa một block đọc 256 KiB và đợi ghi xong trước khi tái sử dụng. Trong phép đo này D được phép tối đa 8 lệnh ghi, tương ứng tối đa một lệnh cho mỗi worker ở mức 8. UI tải thông thường dùng độ sâu ghi 4. SafeFileWriter khóa ngắn để đăng ký và gỡ vùng byte đang ghi, từ chối vùng chồng lấn. Không giữ khóa qua await. Thông số writes là đỉnh số lời gọi đã đăng ký mà chưa trả về, bao gồm cả thao tác hoàn thành ngay. Không suy ra độ sâu hàng đợi vật lý hoặc số IRP từ con số này.

Kestrel chạy trong tiến trình điều phối, mỗi lượt tải chạy trong một tiến trình client mới. Cả bốn dùng đọc HTTP/1.1 đồng bộ để thay đổi cơ chế ghi mà giữ đường đọc giống nhau. Client dùng chung bộ chia đoạn, kiểm tra header và SafeFileWriter của ứng dụng ở D. Benchmark loại chi phí SQLite, cập nhật UI, lưu tiến độ và retry. Vì vậy số đo mô tả đường truyền và ghi trong thử nghiệm, không dự báo chính xác thời gian bấm tải trên WinForms.

Biến DOTNET_ThreadPool_UseWindowsThreadPool=1 được đặt trước khi khởi động từng client. C và D lên lịch qua Task.Run. B dùng Thread riêng cho vòng tải, các tác vụ nội bộ của runtime vẫn có thể dùng pool. Có thể kiểm tra chéo với `-Pool managed`. Các bảng này giữ nguyên lựa chọn windows, không phân lập lợi ích riêng của native pool so với managed pool.

Đồng hồ Stopwatch bắt đầu trước probe và dừng sau FlushToDisk. Mỗi client có chi phí khởi tạo đường tải và JIT, không gồm khởi động tiến trình hay tính hash. Các vòng xoay thứ tự cấu hình. Tình trạng cache và nhiệt độ máy không kiểm soát hoàn toàn. Không chèn delay trong client. Hai giới hạn của Kestrel dùng chung cho mọi phương pháp trong nhóm giới hạn.

- MB/s = số byte / 1.000.000 / thời gian giây. Tính tốc độ cho từng lượt rồi lấy trung bình.
- Speedup = thời gian trung bình A / thời gian trung bình cấu hình. Giảm thời gian = 100 × (1 − thời gian cấu hình / thời gian A). CSV thô ghép A cùng vòng. Khi không có A, bỏ trống hai chỉ số.
- SD là độ lệch chuẩn mẫu với mẫu số n − 1. Một lượt không có SD. CPU = chênh lệch TotalProcessorTime chia cho thời gian thực và số CPU logic, nhân 100. CPU có thể làm tròn về 0 ở lượt ngắn.
- Working Set và số thread lấy mẫu khoảng 100 ms, gồm thread đo. PeakWorkingSet64 tính từ lúc tạo tiến trình tới trước hash. Đỉnh HTTP phía client bao gồm thời gian đợi nhận hoặc xử lý response. Cột server_peak đếm GET thực tế ở Kestrel.
- SHA-256 chuẩn được tính độc lập từ mẫu byte. Với URL ngoài, cần cung cấp hash tin cậy để xác minh nội dung gốc. Nếu thiếu, phép so khớp với lượt đầu chỉ kiểm tra tính nhất quán giữa các lượt.

## 1. Giới hạn 8 MB/s mỗi GET, 36 MB/s toàn máy chủ

Tệp 150.000.000 byte. Năm lần cho mỗi cấu hình. [CSV thô](measurements-20261218/limited-150MB/benchmark.csv) · [Tổng hợp](measurements-20261218/limited-150MB/summary.csv) · [Biểu đồ](measurements-20261218/limited-150MB/benchmark-chart.html)

| Phương pháp | Giây TB ± SD | MB/s TB ± SD | CPU TB | Peak WS TB (MiB) | Speedup | Giảm thời gian |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| A × 1 | 18,814 ± 0,013 | 7,97 ± 0,005 | 0,064% | 32,93 | 1,00× | 0% |
| B × 8 | 4,299 ± 0,016 | 34,89 ± 0,127 | 0,260% | 38,04 | 4,38× | 77,15% |
| C × 8 | 4,318 ± 0,021 | 34,74 ± 0,165 | 0,199% | 37,90 | 4,36× | 77,05% |
| D × 8 | 4,324 ± 0,025 | 34,69 ± 0,198 | 0,265% | 38,93 | 4,35× | 77,02% |

Trần lý thuyết bằng min(8N, 36) MB/s. Cả B, C, D đều đạt gần trần và server quan sát được 8 GET đồng thời. D có đỉnh 3–5 lời gọi ghi đang thực hiện tùy lượt. Chênh lệch thời gian trung bình C và D khoảng 6 ms, nhỏ hơn SD của từng nhóm. Dữ liệu ủng hộ việc tải nhiều Range khi giới hạn từng request. Chưa đủ bằng chứng để quy mức tăng 4,35 lần cho cơ chế ghi bất đồng bộ.

## 2. Bỏ cả hai giới hạn trên localhost

Tệp 150.000.000 byte. Mỗi ô là MB/s trung bình ± SD của 5 lượt. [CSV thô](measurements-20261218/unlimited-150MB/benchmark.csv) · [Tổng hợp](measurements-20261218/unlimited-150MB/summary.csv) · [Biểu đồ](measurements-20261218/unlimited-150MB/benchmark-chart.html)

| Phương pháp | 1 worker | 2 worker | 4 worker | 8 worker |
| --- | ---: | ---: | ---: | ---: |
| A | 875,35 ± 82,51 | — | — | — |
| B | 778,27 ± 77,91 | 738,25 ± 41,18 | 617,82 ± 44,22 | 613,51 ± 31,01 |
| C | 828,52 ± 60,83 | 749,90 ± 76,10 | 659,85 ± 24,01 | 574,73 ± 37,08 |
| D | 699,20 ± 22,84 | 671,37 ± 76,55 | 726,24 ± 26,95 | 655,49 ± 76,84 |

A có tốc độ trung bình cao nhất. Ở 4 worker, D mất 0,2068 giây so với 0,2276 giây của C, giảm khoảng 9,1% thời gian. Ở 1 và 2 worker, D chậm hơn C. Mỗi lượt chỉ kéo dài vài phần mười giây, số mẫu tài nguyên ít. Khởi tạo, chia 32 yêu cầu, cache, ổ đĩa và lập lịch đều có thể ảnh hưởng. Kết quả không cho thấy tốc độ tăng đều theo số worker.

## 3. Kiểm tra tệp 2.000.000.000 byte

Một lượt mỗi phương pháp, không giới hạn băng thông. [CSV thô](measurements-20261218/unlimited-2GB/benchmark.csv) · [Tổng hợp](measurements-20261218/unlimited-2GB/summary.csv) · [Biểu đồ](measurements-20261218/unlimited-2GB/benchmark-chart.html)

| Phương pháp | Giây | MB/s |
| --- | ---: | ---: |
| A × 1 | 1,850 | 1081,24 |
| B × 4 | 2,707 | 738,91 |
| C × 4 | 2,746 | 728,23 |
| D × 4 | 1,813 | 1103,25 |

Đây là kiểm tra khả năng xử lý tệp lớn. Cần nhiều lượt hơn để đánh giá độ ổn định. Chưa đo Internet, thiết bị lưu trữ khác hoặc trace ETW.

## Tái lập

Chạy từ thư mục pbl4. Mỗi lệnh tự tạo thư mục kết quả có dấu thời gian.

```powershell
.\scripts\benchmark.ps1 -DemoSize 150MB -Workers "8" -Depth 8 -Runs 5
.\scripts\benchmark.ps1 -DemoSize 150MB -Unlimited -Depth 8 -Runs 5
.\scripts\benchmark.ps1 -DemoSize 2GB -Unlimited -Workers "4" -Depth 8 -Runs 1
```

Để đo ảnh hưởng của số lệnh ghi, giữ D và 8 worker rồi lặp với `-Depth 1`, `-Depth 4`, `-Depth 8`. Để kiểm tra tác động của lựa chọn thread pool, giữ cùng phương pháp và đổi riêng `-Pool`. Tránh chạy đồng thời nhiều benchmark.
