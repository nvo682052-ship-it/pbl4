using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using pbl4.Benchmark;
using pbl4.Demo;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
try
{
    if (args.FirstOrDefault() == "--client")
    {
        var result = await new Transfer().RunAsync(new Uri(args[1]), args[2], args[3],
            int.Parse(args[4]), int.Parse(args[5]));
        Console.WriteLine(JsonSerializer.Serialize(result));
        return 0;
    }

    var options = Settings.Parse(args);
    var folder = Path.GetFullPath(options.Output);
    Directory.CreateDirectory(folder);
    // Mỗi lượt có tên riêng, không xóa tệp tồn tại từ lần chạy trước.
    string runId = Guid.NewGuid().ToString("N");
    if (new[] { "benchmark.csv", "summary.csv", "benchmark-chart.html" }.Any(f => File.Exists(Path.Combine(folder, f))))
        throw new IOException("Thư mục đã chứa kết quả. Hãy chọn thư mục mới.");
    using var server = options.Demo ? new DemoDownloadServer(0, options.PerRequest, options.Total) : null;
    var url = server == null ? new Uri(options.Source) : new Uri($"{server.BaseUrl}/demo/{options.Source}.bin");
    string? expected = options.Demo ? ReferenceHash(options.Source == "150MB" ? 150_000_000 : 2_000_000_000) : options.Hash;
    var rows = new List<Trial>();
    var cases = (from method in options.Methods
                 from workers in method == "A" ? new[] { 1 } : options.Workers
                 select (method, workers)).ToArray();
    Console.WriteLine($"Output: {folder}");
    for (int repeat = 1; repeat <= options.Runs; repeat++)
    {
        // Xoay thứ tự để giảm ảnh hưởng của cache và nhiệt độ máy qua các lần lặp.
        for (int k = 0; k < cases.Length; k++)
        {
            var (method, workers) = cases[(k + repeat - 1) % cases.Length];
            string path = Path.Combine(folder, $"{runId}-{repeat}-{method}-{workers}.bin");
            var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, UseShellExecute = false,
                CreateNoWindow = true };
            foreach (var arg in new[] { Assembly.GetExecutingAssembly().Location, "--client", url.AbsoluteUri,
                path, method, workers.ToString(), options.Depth.ToString() })
                info.ArgumentList.Add(arg);
            info.Environment["DOTNET_ThreadPool_UseWindowsThreadPool"] = options.Pool == "windows" ? "1" : "0";
            Console.WriteLine($"Run {repeat}/{options.Runs} {method} x{workers}");
            server?.ResetPeakRequests();
            var started = DateTimeOffset.UtcNow;
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromHours(2));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { child.Kill(true); throw new TimeoutException("Quá 2 giờ/lượt."); }
            if (child.ExitCode != 0) throw new IOException($"Client {method} x{workers} thất bại.");
            var measurement = JsonSerializer.Deserialize<Measurement>(await output)!;
            expected ??= measurement.Hash;
            bool verified = expected.Equals(measurement.Hash, StringComparison.OrdinalIgnoreCase);
            rows.Add(new Trial(started, repeat, method, workers, measurement, server?.PeakRequests, verified));
            Report.Save(folder, url, options, rows, expected);
            Console.WriteLine($"RESULT {method} {workers} {measurement.Seconds:F3}s {measurement.MBps:F2} MB/s SHA256={measurement.Hash}");
            if (!verified) throw new InvalidDataException($"Sai SHA-256. Giữ tệp để kiểm tra: {path}");
            if (!options.Keep) File.Delete(path);
        }
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static string ReferenceHash(int size)
{
    // Tính độc lập với các byte mà client nhận qua HTTP.
    var pattern = new byte[256 * 1024];
    new Random(2026).NextBytes(pattern);
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    for (int offset = 0; offset < size; offset += pattern.Length)
        hash.AppendData(pattern, 0, Math.Min(pattern.Length, size - offset));
    return Convert.ToHexString(hash.GetHashAndReset());
}

internal record Trial(DateTimeOffset Time, int Run, string Method, int Workers, Measurement Value,
    int? ServerPeak, bool Verified);

internal record Settings(bool Demo, string Source, string Output, string[] Methods, int[] Workers, int Runs,
    long PerRequest, long Total, int Depth, string Pool, string? Hash, bool Keep)
{
    public static Settings Parse(string[] args)
    {
        var queue = new Queue<string>(args);
        bool demo = queue.TryPeek(out var first) && first == "--demo";
        if (demo) queue.Dequeue();
        if (!queue.TryDequeue(out var source) || (demo ? source is not ("150MB" or "2GB") :
            !Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")))
            throw new ArgumentException("benchmark (--demo 150MB|2GB | URL) [outputDir] [--methods A,B,C,D] [--workers 1,2,4,8] [--runs 5]");
        var output = queue.TryPeek(out var dir) && !dir.StartsWith("--") ? queue.Dequeue() :
            Path.Combine("benchmark-results", $"{(demo ? source : "url")}-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
        string methods = "A,B,C,D", workers = "1,2,4,8", pool = OperatingSystem.IsWindows() ? "windows" : "managed";
        string? hash = null;
        int runs = 5, depth = 8;
        long per = DemoDownloadServer.PerRequestBytesPerSecond, total = DemoDownloadServer.TotalBytesPerSecond;
        bool keep = false;
        while (queue.TryDequeue(out var option))
        {
            switch (option)
            {
                case "--runs": runs = int.Parse(queue.Dequeue()); break;
                case "--methods": methods = queue.Dequeue().ToUpperInvariant(); break;
                case "--workers": workers = queue.Dequeue(); break;
                case "--per-request": per = long.Parse(queue.Dequeue()); break;
                case "--total": total = long.Parse(queue.Dequeue()); break;
                case "--unlimited": per = total = 0; break;
                case "--depth": depth = int.Parse(queue.Dequeue()); break;
                case "--pool": pool = queue.Dequeue(); break;
                case "--sha256": hash = queue.Dequeue(); break;
                case "--keep": keep = true; break;
                default: throw new ArgumentException("Tùy chọn không hợp lệ: " + option);
            }
        }
        var modes = methods.Split(',').Distinct().ToArray();
        var counts = workers.Split(',').Select(int.Parse).Distinct().ToArray();
        if (modes.Any(x => x is not ("A" or "B" or "C" or "D")) ||
            counts.Any(x => x is not (1 or 2 or 4 or 8)) || runs is < 1 or > 100 ||
            depth is < 1 or > 8 || per < 0 || total < 0 || pool is not ("windows" or "managed") ||
            (pool == "windows" && !OperatingSystem.IsWindows()) ||
            (hash != null && (demo || hash.Length != 64 || !hash.All(Uri.IsHexDigit))))
            throw new ArgumentException("Cấu hình benchmark không hợp lệ.");
        return new(demo, source, output, modes, counts, runs, demo ? per : 0, demo ? total : 0, depth, pool, hash, keep);
    }
}
