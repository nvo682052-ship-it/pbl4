using System.Diagnostics;
using System.Globalization;
using pbl4.Core;
using pbl4.Demo;
using pbl4.Networking;
using pbl4.OSIntegration;
using pbl4.Persistence;

var demoMode = args.FirstOrDefault() == "--demo";
if (args.Length == 0 || (demoMode && (args.Length < 2 || args[1] is not ("150MB" or "2GB"))))
{
    Console.Error.WriteLine("Usage: benchmark <url> [outputDir] | benchmark --demo <150MB|2GB> [outputDir]");
    return 1;
}

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
using var server = demoMode ? new DemoDownloadServer() : null;
var url = demoMode ? new Uri($"{server!.BaseUrl}/demo/{args[1]}.bin") : new Uri(args[0]);
var outputDir = args.ElementAtOrDefault(demoMode ? 2 : 1)
    ?? Path.Combine("benchmark-results", "turn-2", demoMode ? "demo-" + args[1] : "url");
var limits = $"App limit: {DownloadEngineOptions.PerRequestBytesPerSecond / 1_000_000} MB/s per request, {DownloadEngineOptions.PerJobBytesPerSecond / 1_000_000} MB/s per download.";
Console.WriteLine(limits);
Directory.CreateDirectory(outputDir);
Directory.CreateDirectory(Path.Combine(outputDir, "downloads"));

var csvPath = Path.Combine(outputDir, "benchmark.csv");
var chartPath = Path.Combine(outputDir, "benchmark-chart.html");
var dbPath = Path.Combine(outputDir, "benchmark.db");
var workerCounts = new[] { 1, 4, 8 };
var rows = new List<BenchmarkRow>();

foreach (var workerCount in workerCounts)
{
    var repository = new SqliteDownloadRepository(dbPath);
    await repository.InitializeAsync();
    var progressReporter = new ProgressReporter();
    using var client = new HttpRangeClient(new HttpRangeClientOptions { BufferSize = 1024 * 1024 });
    var engine = new DownloadEngine(
        client,
        new SegmentPlanner(),
        repository,
        progressReporter,
        new DownloadEngineOptions { MaxConcurrency = 8, BufferSize = 1024 * 1024 });

    var outputPath = Path.GetFullPath(Path.Combine(outputDir, "downloads", $"benchmark-{workerCount}.bin"));
    DeleteIfExists(outputPath);
    DeleteIfExists(outputPath + ".part");

    Console.WriteLine($"Benchmark {workerCount} worker(s): {url}");
    server?.ResetPeakRequests();
    var stopwatch = Stopwatch.StartNew();
    var job = await engine.CreateAsync(new CreateDownloadRequest(url, outputPath, workerCount));
    await engine.StartAsync(job.Id);
    stopwatch.Stop();

    var loaded = await engine.FindAsync(job.Id);
    var totalBytes = loaded?.TotalBytes ?? 0;
    double? avgSpeed = loaded?.State == DownloadState.Completed ? totalBytes / stopwatch.Elapsed.TotalSeconds : null;
    rows.Add(new BenchmarkRow(DateTimeOffset.UtcNow, url.ToString(), workerCount, loaded?.State.ToString() ?? "Unknown", totalBytes, stopwatch.Elapsed.TotalSeconds, avgSpeed, outputPath, server?.PeakRequests));
    Console.WriteLine($"{loaded?.State} in {stopwatch.Elapsed.TotalSeconds:F2} s" +
        (demoMode ? $", peak simultaneous HTTP requests: {server!.PeakRequests}" : ""));
}

await File.WriteAllLinesAsync(csvPath, BuildCsv(rows));
await File.WriteAllTextAsync(chartPath, BuildChartHtml(url.ToString(), rows, limits));

Console.WriteLine($"CSV: {Path.GetFullPath(csvPath)}");
Console.WriteLine($"Chart: {Path.GetFullPath(chartPath)}");
return rows.All(row => row.State == nameof(DownloadState.Completed)) ? 0 : 1;

static void DeleteIfExists(string path)
{
    if (File.Exists(path))
    {
        File.Delete(path);
    }
}

static IEnumerable<string> BuildCsv(IEnumerable<BenchmarkRow> rows)
{
    yield return "timestamp,url,worker_count,state,total_bytes,elapsed_seconds,avg_speed_bytes_per_second,output_path,source,per_request_bytes_per_second,total_limit_bytes_per_second,peak_http_requests,limit_applied_by";
    foreach (var row in rows)
    {
        yield return string.Join(",", [
            row.Timestamp.ToString("O"),
            Escape(row.Url),
            row.WorkerCount.ToString(),
            row.State,
            row.TotalBytes.ToString(),
            Math.Round(row.ElapsedSeconds, 3).ToString(),
            row.AvgSpeedBytesPerSecond?.ToString("F2") ?? "",
            Escape(row.OutputPath),
            row.PeakRequests.HasValue ? "controlled_local" : "url",
            DownloadEngineOptions.PerRequestBytesPerSecond.ToString(),
            DownloadEngineOptions.PerJobBytesPerSecond.ToString(),
            row.PeakRequests?.ToString() ?? "",
            "client"
        ]);
    }
}

static string Escape(string value)
    => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

static string BuildChartHtml(string url, IReadOnlyList<BenchmarkRow> rows, string limits)
{
    var completed = rows.Where(row => row.AvgSpeedBytesPerSecond.HasValue).ToArray();
    var maxTime = completed.Select(row => row.ElapsedSeconds).DefaultIfEmpty(1).Max();
    var maxSpeed = completed.Select(row => row.AvgSpeedBytesPerSecond!.Value / 1_000_000).DefaultIfEmpty(1).Max();
    static string Bar(double value, double max) =>
        $"<meter min='0' max='{max}' value='{value}'></meter> {value:F2}";
    var table = string.Join("\n", rows.Select(row =>
        $"<tr><td>{row.WorkerCount}</td><td>{row.State}</td>" +
        (row.AvgSpeedBytesPerSecond is double speed
            ? $"<td>{Bar(row.ElapsedSeconds, maxTime)}</td><td>{Bar(speed / 1_000_000, maxSpeed)}</td>"
            : "<td>—</td><td>—</td>") +
        $"<td>{row.PeakRequests?.ToString() ?? "—"}</td></tr>"));

    return $$"""
    <!doctype html>
    <html lang="vi">
    <head>
      <meta charset="utf-8" />
      <title>pbl4 Local Benchmark</title>
      <style>th,td { padding: .5em 1em; text-align: left } meter { width: 8em }</style>
    </head>
    <body style="font-family: Segoe UI, Arial, sans-serif; margin: 32px">
      <h1>pbl4 Local Benchmark</h1>
      <p>URL: {{System.Net.WebUtility.HtmlEncode(url)}}</p>
      <p>{{limits}}</p>
      <table>
        <thead><tr><th>Worker</th><th>Trạng thái</th><th>Thời gian (s)</th><th>Tốc độ TB (MB/s)</th><th>Yêu cầu đồng thời cao nhất</th></tr></thead>
        <tbody>{{table}}</tbody>
      </table>
    </body>
    </html>
    """;
}

internal sealed record BenchmarkRow(
    DateTimeOffset Timestamp,
    string Url,
    int WorkerCount,
    string State,
    long TotalBytes,
    double ElapsedSeconds,
    double? AvgSpeedBytesPerSecond,
    string OutputPath,
    int? PeakRequests);

