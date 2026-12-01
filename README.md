# pbl4 - Windows HTTP Segmented Download Accelerator

De tai: **Nghien cuu co che Windows Thread Pool va Overlapped I/O trong viec toi uu hoa toc do va quan ly tai nguyen cho trinh tai xuong HTTP phan doan**.

Huong trien khai: **WinForms desktop app**, tai truc tiep tren may nguoi dung. Khong dung web public lam download server vi se ton bang thong, socket, CPU va disk I/O khi nhieu nguoi dung.

## Stack

- C# .NET 8
- WinForms desktop UI
- SQLite de luu metadata resume mac dinh
- SQL Server tuy chon neu muon demo DB rieng
- xUnit cho unit test va integration test

## Diem hoc thuat chinh

- HTTP/HTTPS segmented download bang `Range: bytes=start-end`.
- Windows Thread Pool qua `Task.Run` va async task scheduling.
- Gioi han song song bang `SemaphoreSlim`.
- Phan phoi work dong: worker hoan thanh chunk se lay chunk tiep theo tu hang doi, toi da bang so Threads da chon.
- Overlapped I/O qua `FileOptions.Asynchronous` va `RandomAccess.WriteAsync`.
- Pause/resume/cancel an toan bang `.part` file va SQLite metadata.
- Retry exponential backoff va token bucket bandwidth throttle.
- TCP RTT probe va UDP packet loss demo.
- Named Pipe IPC demo trong `OSIntegration`.

## Cau truc thu muc

```text
pbl4/
|-- src/
|   |-- Core/             Download engine, job state, progress, throttle
|   |-- Networking/       HTTP Range, TCP probe, UDP probe
|   |-- OSIntegration/    ThreadPool, Overlapped I/O writer, named pipe
|   |-- Persistence/      SQLite repository va resume metadata
|   |-- UI/               WinForms desktop app
|   `-- Benchmark/        Benchmark local 1/4/8 worker
|-- tests/
|   |-- Core.Tests/
|   |-- Networking.Tests/
|   |-- OSIntegration.Tests/
|   |-- Persistence.Tests/
|   `-- Integration.Tests/
|-- docs/
|   |-- ARCHITECTURE.md
|   |-- BAOCAO.md
|   `-- DEMO_5_PHUT.md
|-- scripts/
|   |-- build.ps1
|   |-- run-ui.ps1
|   `-- benchmark.ps1
|-- pbl4.sln
|-- README.md
`-- LICENSE
```

## Chay trong Visual Studio

1. Mo `pbl4.sln`.
2. Chuot phai `pbl4.UI`.
3. Chon **Set as Startup Project**.
4. Bam **Start**.

### Tải theo hàng đợi và hẹn giờ

1. Bấm **Tải theo hàng đợi** cạnh **Tải xuống**. Dán các URL HTTP/HTTPS theo thứ tự muốn tải, mỗi dòng một link.
2. Chọn thư mục lưu, số worker cho **mỗi tệp** và **Bắt đầu sau (phút)**. Nhập `0` để bắt đầu ngay khi đến lượt. Hàng đợi dùng mức **Limit KiB/s** đang chọn ở cửa sổ chính.
3. Bấm **Thêm vào hàng đợi**. Các tệp xuất hiện trong bảng chính. Đến giờ, ứng dụng tải lần lượt theo thứ tự đã nhập. Với ba link A, B, C, ứng dụng tải xong A rồi bắt đầu B, sau đó đến C. Thời gian hẹn chỉ áp dụng một lần cho cả nhóm.
4. **Tạm dừng** tệp đang chạy sẽ giữ lượt của tệp đó. **Tiếp tục** để tải phần còn lại hoặc **Hủy** để chuyển sang tệp kế tiếp. Có thể hủy riêng một tệp đang đợi. Nếu một link lỗi, lý do xuất hiện trong bảng và nhật ký, rồi hàng đợi tiếp tục.

Hãy giữ ứng dụng mở trong lúc chờ lịch. Danh sách chờ và lịch chạy chỉ tồn tại trong phiên hiện tại. Các nhóm thêm sau nối vào cuối hàng đợi. Nếu trùng tên trong thư mục lưu, ứng dụng thêm hậu tố như ` (2)` trước phần mở rộng.

## Chay bang PowerShell

```powershell
cd C:\Users\ADMIN\Documents\Codex\2026-09-14\role-b-n-l-m-t\pbl4
.\scripts\build.ps1
.\scripts\run-ui.ps1
```

## Luu metadata

Mac dinh UI dung SQLite tai thu muc output cua app nen co the chay ngay, khong can tao database truoc. Neu muon doi file SQLite:

```powershell
$env:PBL4_SQLITE_PATH="C:\data\pbl4-downloads.db"
.\scripts\run-ui.ps1
```

## SQL Server tuy chon

Project van ho tro SQL Server qua package `Microsoft.Data.SqlClient` trong `src/Persistence/pbl4.Persistence.csproj`. Tao database `pbl4_downloads` trong SSMS truoc, app se tu tao/kiem tra cac bang `downloads` va `segments` khi chay.

Connection string mac dinh:

```text
Server=.;Database=pbl4_downloads;Trusted_Connection=True;Encrypt=False;TrustServerCertificate=True;
```

Neu may dung ten server khac, set bien moi truong `PBL4_SQLSERVER_CONNECTION_STRING` truoc khi chay app:

```powershell
$env:PBL4_REPOSITORY="sqlserver"
$env:PBL4_SQLSERVER_CONNECTION_STRING="Server=DESKTOP-K647TQ4;Database=pbl4_downloads;Trusted_Connection=True;Encrypt=False;TrustServerCertificate=True;"
.\scripts\run-ui.ps1
```

## Benchmark

### Mô phỏng tải 150 MB và 2 GB trên cùng máy

Trong WinForms, hai URL đầu tiên (đường dẫn `/demo/150MB.bin` và `/demo/2GB.bin`) dùng máy chủ HTTP thử nghiệm ngay trên máy. Chọn một URL, đặt `Limit KiB/s = 0`, lần lượt chọn `Threads = 1, 4, 8` và bấm **Tải xuống**. Chờ lượt trước hoàn thành rồi mới bắt đầu lượt sau. Dùng tên file đầu ra khác nhau nếu muốn giữ từng bản. Máy chủ tự khởi động khi dùng URL mô phỏng và dùng cổng loopback 48741 để có thể tiếp tục tải sau khi mở lại ứng dụng.

Nguồn này gửi dữ liệu thật qua HTTP Range. Mỗi yêu cầu được cấp tối đa **8 MB/s**, mọi yêu cầu chia sẻ **36 MB/s** trên cùng máy chủ (1 MB = 1.000.000 byte). Các mức trần lý thuyết với 1, 4, 8 worker lần lượt là 8, 32 và 36 MB/s. Thời gian hoàn thành được đo trên máy chạy. URL Internet sử dụng tốc độ thực của nguồn tải.

Chạy benchmark từ thư mục dự án để đo tự động cả ba cấu hình. Cần .NET 8 và ASP.NET Core Runtime 8 (đi kèm .NET 8 SDK).

```powershell
.\scripts\benchmark.ps1 -DemoSize 150MB
.\scripts\benchmark.ps1 -DemoSize 2GB
```

Mỗi lệnh chạy một lượt cho từng cấu hình và ghi CSV, biểu đồ vào `benchmark-results/demo-150MB` hoặc `benchmark-results/demo-2GB`. Đồng hồ bắt đầu ngay trước khi engine kiểm tra URL và dừng sau khi tải và ghi tệp hoàn tất. CSV lưu thời gian, tốc độ trung bình, hai giới hạn và số yêu cầu HTTP đồng thời cao nhất mà máy chủ quan sát được (`peak_http_requests`).

Khi viết báo cáo, dùng các dòng `Completed` và ghi rõ **mô phỏng trên localhost**. Một lượt benchmark 2 GB lưu ba tệp đầu ra, tổng khoảng 6 GB. Dùng `-OutputDir` riêng cho từng lần đo nếu muốn giữ toàn bộ kết quả.

### Benchmark với URL tự chọn

Benchmark so sanh 1, 4 va 8 worker. Khi co nhieu hon 1 worker, engine chia file thanh toi da 4 chunk cho moi worker; moi worker lay chunk tiep theo tu hang doi khi ranh.

```powershell
.\scripts\benchmark.ps1 -Url "http://speedtest.tele2.net/100MB.zip"
```

Ket qua xuat ra:

```text
benchmark-results/benchmark.csv
benchmark-results/benchmark-chart.html
```

## Test

```powershell
dotnet test .\pbl4.sln --no-build --no-restore
```

Project khong dung aria2 hay download manager co san. Engine tu cai dat probe Range, chia segment, ghi offset, resume, retry, throttle va progress reporting.

## Link demo tai nhieu luong

Nen dung cac URL co `Content-Length` va `Accept-Ranges: bytes`:

```text
http://speedtest.tele2.net/100MB.zip
http://speedtest.tele2.net/1GB.zip
https://speedtest.singapore.linode.com/100MB-singapore.bin
https://speedtest.dallas.linode.com/100MB-dallas.bin
https://speedtest.newark.linode.com/100MB-newark.bin
```

Neu server tra `429 Too Many Requests`, giam Threads xuong 2-3 hoac doi server khac trong danh sach.
