using System.Net;
using System.Text;

namespace pbl4.Benchmark;

internal static class Report
{
    private static readonly (string Name, Func<Measurement, double> Read)[] Metrics =
    [
        ("seconds", m => m.Seconds), ("MBps", m => m.MBps), ("cpu_pct", m => m.CpuPct),
        ("working_MiB", m => m.MeanMiB), ("peak_MiB", m => m.PeakMiB),
        ("threads", m => m.Threads), ("pool_threads", m => m.PoolThreads),
        ("http", m => m.Http), ("writes", m => m.Writes)
    ];

    private static string Quote(string? value) => "\"" + value?.Replace("\"", "\"\"") + "\"";
    private static string Ratio(double? baseline, double seconds) =>
        baseline.HasValue ? $"{baseline / seconds:F5},{100 * (1 - seconds / baseline):F4}" : ",";

    public static void Save(string folder, Uri url, Settings settings, List<Trial> rows, string expected)
    {
        var valid = rows.Where(r => r.Verified).ToArray();
        double? baseline = valid.Where(r => r.Method == "A").Average(r => (double?)r.Value.Seconds);
        string source = !settings.Demo ? "internet" :
            settings.PerRequest == 0 && settings.Total == 0 ? "unlimited" : "limited";
        string reference = settings.Demo ? "demo_seed" : settings.Hash == null ? "first_download" : "provided";
        string urlText = new UriBuilder(url) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.AbsoluteUri;
        var csv = new StringBuilder("utc,run,method,workers,bytes,seconds,MBps,cpu_pct,working_MiB,peak_MiB,threads,pool_threads,http,writes,server_peak,speedup,reduction_pct,sha256,valid,reference,expected,url,source,per_request_Bps,total_Bps,pool,depth,chunks,block_bytes,etag,last_modified,processors,runtime,os\n");
        foreach (var row in rows)
        {
            var m = row.Value;
            double? paired = valid.SingleOrDefault(x => x.Method == "A" && x.Run == row.Run)?.Value.Seconds;
            csv.AppendLine($"{row.Time:O},{row.Run},{row.Method},{row.Workers},{m.Bytes}," +
                string.Join(",", Metrics.Select(p => p.Read(m).ToString("G12"))) +
                $",{row.ServerPeak},{Ratio(row.Verified ? paired : null, m.Seconds)},{m.Hash},{row.Verified},{reference},{expected}," +
                $"{Quote(urlText)},{source},{settings.PerRequest},{settings.Total},{settings.Pool}," +
                $"{(row.Method == "D" ? settings.Depth : row.Workers)},{(row.Method == "A" ? 1 : Math.Min(32, m.Bytes))}," +
                $"{Transfer.Block},{Quote(m.ETag)},{m.Modified:O},{Environment.ProcessorCount},{Environment.Version},{Quote(Environment.OSVersion.ToString())}");
        }
        File.WriteAllText(Path.Combine(folder, "benchmark.csv"), csv.ToString());

        var summary = new StringBuilder("method,workers,n," +
            string.Join(",", Metrics.Select(p => p.Name + "_avg," + p.Name + "_sd")) + ",speedup,reduction_pct\n");
        var html = new StringBuilder($$"""
            <!doctype html><html lang="vi"><meta charset="utf-8"><title>PBL4 • HTTP Range</title>
            <style>body{ font:15px Segoe UI;margin:4%;color:#173451 }table{border-collapse:collapse;width:100%}
            th,td{padding:9px;text-align:right;border-bottom:1px solid #ccd}th{background:#e3f2f4}
            meter{width:115px;margin-right:8px}p{max-width:1050px;line-height:1.6}</style>
            <h1>Thực nghiệm tải HTTP • {{source}}</h1>
            <p>{{WebUtility.HtmlEncode(urlText)}} · {{rows[0].Value.Bytes:N0}} byte · {{settings.Pool}} pool ·
            {{settings.PerRequest}} B/s mỗi yêu cầu · {{settings.Total}} B/s tổng (0 = không áp giới hạn).
            Block {{Transfer.Block}} byte, D tối đa {{settings.Depth}} lệnh ghi. Đã đo {{rows.Count}} lượt, {{rows.Count-valid.Length}} sai hash.</p>
            <p>Đã chọn {{string.Join(", ", settings.Methods)}} · {{settings.Runs}} vòng · {{string.Join(", ", settings.Workers)}} worker.
            {{WebUtility.HtmlEncode(Environment.OSVersion.ToString())}} · .NET {{Environment.Version}}.</p>
            <p>A tuần tự · B thread thủ công · C thread pool, ghi đồng bộ · D thread pool, ghi bất đồng bộ.
            B/C/D dùng 32 đoạn cho tệp lớn. Tất cả đọc HTTP đồng bộ. Tính từ probe đến flush xuống đĩa, loại thời gian SHA-256.
            Mỗi client một tiến trình, lấy mẫu mỗi 100 ms. CPU chuẩn hóa theo {{Environment.ProcessorCount}} CPU logic.
            Peak WS tính từ lúc khởi động client. HTTP và ghi là số thao tác cực đại trong ứng dụng, không phải độ sâu hàng đợi của ổ đĩa.</p>
            <p>Trung bình ± độ lệch chuẩn mẫu (— khi n=1). Tăng tốc = thời gian trung bình A / thời gian trung bình từng nhóm.
            Chỉ tính lượt khớp SHA-256. Nguồn hash: {{reference}}.<br><code>{{expected}}</code></p>
            <table><tr><th>PP</th><th>Worker</th><th>n</th><th>Giây</th><th>MB/s</th><th>CPU %</th><th>WS MiB</th><th>Đỉnh MiB</th>
            <th>Thread</th><th>Pool</th><th>HTTP</th><th>Ghi</th><th>Tăng tốc</th><th>Giảm thời gian</th></tr>
            """);
        foreach (var group in valid.GroupBy(r => (r.Method, r.Workers)).OrderBy(g => g.Key.Method).ThenBy(g => g.Key.Workers))
        {
            var key = group.Key;
            summary.Append($"{key.Method},{key.Workers},{group.Count()}");
            html.Append($"<tr><td>{key.Method}</td><td>{key.Workers}</td><td>{group.Count()}</td>");
            foreach (var metric in Metrics)
            {
                var values = group.Select(x => metric.Read(x.Value)).ToArray();
                double mean = values.Average();
                double? sd = values.Length < 2 ? null :
                    Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1));
                summary.Append($",{mean:G12},{sd:G12}");
                html.Append("<td>");
                if (metric.Name is "seconds" or "MBps")
                    html.Append($"<meter max='{valid.Max(x => metric.Read(x.Value))}' value='{mean}'></meter>");
                html.Append($"{mean:F2} ± {sd?.ToString("F2") ?? "—"}</td>");
            }
            double seconds = group.Average(x => x.Value.Seconds);
            summary.AppendLine("," + Ratio(baseline, seconds));
            html.Append(baseline.HasValue ?
                $"<td>{baseline/seconds:F2}×</td><td>{100*(1-seconds/baseline):F2}%</td></tr>" :
                "<td>—</td><td>—</td></tr>");
        }
        File.WriteAllText(Path.Combine(folder, "summary.csv"), summary.ToString());
        File.WriteAllText(Path.Combine(folder, "benchmark-chart.html"), html.Append("</table></html>").ToString());
    }
}
