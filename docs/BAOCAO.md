# BAO CAO DO AN PBL4

Ten de tai: **Nghien cuu co che Windows Thread Pool va Overlapped I/O trong viec toi uu hoa toc do va quan ly tai nguyen cho trinh tai xuong HTTP phan doan**.

Project: `pbl4`

Stack: **C# .NET 8 + WinForms + SQLite**

## Chuong 1. Tong quan Windows Thread Pool va Overlapped I/O

Windows Thread Pool giup ung dung thuc thi nhieu tac vu ngan hoac I/O-bound ma khong can tao thread thu cong. Trong project, cac worker duoc dieu phoi bang `Task.Run`, su dung scheduler cua .NET ThreadPool. `SemaphoreSlim` gioi han so worker chay dong thoi theo gia tri nguoi dung chon.

De can bang tai, engine chia file thanh toi da bon chunk cho moi worker (khi co tu hai worker). Cac chunk duoc dua vao `ConcurrentQueue`; moi worker lay chunk tiep theo sau khi hoan thanh chunk hien tai. Vi vay worker nhanh hon co the xu ly them chunk dang cho, thay vi ket thuc som trong khi worker khac van con nhieu phan viec. Cac request Range van ghi vao offset rieng nen co the ghi song song an toan.

Overlapped I/O la co che I/O bat dong bo cua Windows. File duoc mo voi `FileOptions.Asynchronous | FileOptions.RandomAccess`, sau do ghi bang `RandomAccess.WriteAsync` theo offset. Cach nay giup thread giao viec I/O cho kernel thay vi block UI thread khi ghi file lon.

## Chuong 2. HTTP phan doan va kien truc mang

HTTP Range Request cho phep client tai mot khoang byte cua file:

```http
Range: bytes=0-1048575
```

Neu server ho tro, response la `206 Partial Content` kem `Content-Range`. Engine kiem tra `Accept-Ranges: bytes` va `Content-Length`; neu khong ho tro Range thi fallback ve 1 segment de tranh ghi sai file.

Project cung co `TcpProbeClient` de do RTT va `UdpProbeClient` de minh hoa packet loss. Download chinh dung HTTP/HTTPS tren TCP vi can truyen tin cay va dung thu tu.

## Chuong 3. Thiet ke he thong

```mermaid
flowchart TB
    UI["WinForms UI"] --> Core["DownloadEngine"]
    Core --> Net["Networking"]
    Core --> OS["OSIntegration"]
    Core --> DB["SQLite"]
    Net --> Server["HTTP/HTTPS Server"]
    OS --> File[".part / final file"]
    Core --> UI
    Bench["Benchmark + Kestrel"] --> Client["Tiến trình tải riêng"]
    Client --> Net
    Client --> OS
```

Ung dung la desktop local app. Khong can web public, khong can server trung gian. File duoc tai truc tiep tu HTTP server ve may nguoi dung.

## Chuong 4. Cai dat va benchmark

| Module | File chinh | Vai tro |
| --- | --- | --- |
| UI | `src/UI/MainForm.cs` | WinForms dashboard |
| Core | `src/Core/DownloadEngine.cs` | Dieu phoi download |
| Networking | `src/Networking/HttpRangeClient.cs` | HTTP Range |
| OSIntegration | `src/OSIntegration/SafeFileWriter.cs` | Overlapped I/O writer |
| Persistence | `src/Persistence/SqliteDownloadRepository.cs` | Resume metadata |
| Benchmark | `src/Benchmark/Program.cs` | So sánh A/B/C/D với 1/2/4/8 worker |

Xem [bảng thực nghiệm, điều kiện đo và cách tái lập](THUC_NGHIEM.md) và [kịch bản demo](DEMO_5_PHUT.md).

## Chương 5. Kết luận và hướng phát triển

Thí nghiệm tách ba câu hỏi. So sánh A với các cấu hình nhiều worker để đánh giá lợi ích của HTTP Range khi có giới hạn từng kết nối. So sánh B với C để khảo sát lập lịch. So sánh C với D để khảo sát đường ghi theo offset. Các lượt đo CPU và bộ nhớ thuộc tiến trình tải, tách khỏi Kestrel. UI dùng ThreadPool mặc định của .NET. Benchmark chọn Windows Thread Pool bằng biến môi trường trước khi khởi động từng client.

Khi tiếp tục tải, engine chỉ tái sử dụng các đoạn khớp nguồn, phạm vi và SHA-256. Benchmark tính SHA-256 toàn tệp sau thời điểm kết thúc đo. Cần thêm thực nghiệm trên nhiều ổ đĩa, liên kết Internet thực và trace hệ điều hành trước khi khái quát kết quả.
