# Demo PBL4 trong 5 phút

1. **Phút 1.** Chạy WinForms ở cấu hình Release. Dùng URL demo 150 MB và đường dẫn mới, chọn 4 worker. Tạm dừng, chờ trạng thái Paused rồi tiếp tục. Giải thích rằng mỗi đoạn phải khớp SHA-256, metadata và phiên bản HTTP trước khi dùng lại. Chờ tải hoàn tất trước khi đo.
2. **Phút 2.** Mở Benchmark. Chọn Tất cả, 8 worker, 150MB, giới hạn 8 MB/s mỗi GET và 36 MB/s tổng, windows, ghi tối đa D bằng 8, số lần 1. Bấm Chạy thực nghiệm. A luôn dùng một GET. Giới thiệu B, C, D trong thời gian chờ.
3. **Phút 3.** Xuất CSV và HTML. Đọc tốc độ, CPU, số request đồng thời và số lệnh ghi. So sánh A với B/C/D để giải thích lợi ích khi nhà cung cấp giới hạn từng request. Chỉ một lần đo nên chưa kết luận B, C hay D tốt nhất.
4. **Phút 4.** Chọn Không giới hạn, Tất cả, 4 worker, số lần 5. Quan sát độ lệch chuẩn. Đối chiếu B với C để xem ảnh hưởng của lập lịch, C với D để xem ảnh hưởng của đường ghi. Mở biểu đồ HTML sau khi xuất.
5. **Phút 5.** Giải thích sự khác nhau giữa worker logic, thread hệ điều hành và số lệnh ghi trong ứng dụng. Mở `SafeFileWriter.cs` để minh họa khóa ngắn đăng ký vùng byte và `RandomAccess.WriteAsync`. Nêu giới hạn phép đo theo [báo cáo thực nghiệm](THUC_NGHIEM.md).

Nếu thời gian bảo vệ ngắn, dùng kết quả đã xuất và chỉ chạy lại một kịch bản. Không chạy hai benchmark cùng lúc.
