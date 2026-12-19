using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using pbl4.Networking;
using pbl4.OSIntegration;

namespace pbl4.Benchmark;

// Mỗi tiến trình con chỉ tải một lần. Các phương pháp dùng chung đường đọc HTTP,
// kích thước block và planner. Không tính SQLite, UI hay kiểm tra hash vào thời gian tải.
internal sealed class Transfer
{
    public const int Block = 256 * 1024;
    private int activeHttp, peakHttp, activeWrites, peakWrites;
    private readonly object counters = new();

    public async Task<Measurement> RunAsync(Uri url, string path, string method, int workers, int depth)
    {
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 8,
            UseProxy = false, AutomaticDecompression = System.Net.DecompressionMethods.None });
        using var probe = new HttpRangeClient(http);
        using var process = Process.GetCurrentProcess();
        using var stop = new CancellationTokenSource();
        long workingSum = 0, samples = 0;
        int threads = 0, poolThreads = 0;
        void Sample()
        {
            process.Refresh();
            workingSum += process.WorkingSet64;
            samples++;
            threads = Math.Max(threads, process.Threads.Count);
            poolThreads = Math.Max(poolThreads, ThreadPool.ThreadCount);
        }
        var sampler = new Thread(() =>
        {
            do Sample(); while (!stop.Token.WaitHandle.WaitOne(100));
        }) { IsBackground = true };
        var cpu = process.TotalProcessorTime;
        var elapsed = Stopwatch.StartNew();
        sampler.Start();
        var source = await probe.ProbeAsync(url);
        var size = source.ContentLength ?? throw new InvalidDataException("Thiếu Content-Length.");
        if (!source.SupportsRanges && method != "A")
            throw new InvalidDataException("Nguồn không hỗ trợ Range, chỉ chạy được A.");
        var queue = new ConcurrentQueue<PlannedSegment>(
            new SegmentPlanner().Plan(size, method == "A" ? 1 : 32));
        await using (var writer = method == "D" ? new SafeFileWriter(path, depth, createNew: true) : null)
        using (var sync = writer == null ? File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, FileOptions.RandomAccess) : null)
        {
            if (writer != null) await writer.InitializeAsync(size);
            else RandomAccess.SetLength(sync!, size);

            async Task Work()
            {
                byte[] buffer = ArrayPool<byte>.Shared.Rent(Block);
                try
                {
                    while (queue.TryDequeue(out var part))
                    {
                        var effective = method == "A" ? source with { SupportsRanges = false } : source;
                        using var request = new HttpRequestMessage(HttpMethod.Get, url);
                        request.Headers.UserAgent.ParseAdd("pbl4-download-accelerator/1.0");
                        HttpRangeClient.ConfigureDownload(request, part.Start, part.End, effective);
                        lock (counters) peakHttp = Math.Max(peakHttp, ++activeHttp);
                        try
                        {
                            using var response = http.Send(request, HttpCompletionOption.ResponseHeadersRead);
                            HttpRangeClient.ValidateResponse(response, part.Start, part.End, effective);
                            using var input = response.Content.ReadAsStream();
                            if (input.CanTimeout) input.ReadTimeout = 60000;
                            for (long offset = part.Start; offset <= part.End;)
                            {
                                int count = (int)Math.Min(Block, part.End - offset + 1);
                                input.ReadExactly(buffer, 0, count);
                                if (writer != null)
                                    await writer.WriteAsync(offset, buffer.AsMemory(0, count)).ConfigureAwait(false);
                                else
                                {
                                    lock (counters) peakWrites = Math.Max(peakWrites, ++activeWrites);
                                    try { RandomAccess.Write(sync!, buffer.AsSpan(0, count), offset); }
                                    finally { lock (counters) activeWrites--; }
                                }
                                offset += count;
                            }
                            if (input.ReadByte() != -1) throw new InvalidDataException("Dư byte HTTP.");
                        }
                        finally { lock (counters) activeHttp--; }
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }

            // B và C không đi vào nhánh await ghi file: vòng đọc/ghi nằm trên chính thread đã chọn.
            if (method == "A") await Work();
            else if (method == "B")
            {
                var errors = new ConcurrentQueue<Exception>();
                var group = Enumerable.Range(0, workers).Select(_ => new Thread(() =>
                {
                    try { Work().GetAwaiter().GetResult(); }
                    catch (Exception error) { errors.Enqueue(error); }
                })).ToArray();
                foreach (var thread in group) thread.Start();
                foreach (var thread in group) thread.Join();
                if (!errors.IsEmpty) throw new AggregateException(errors);
            }
            else
            {
                await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Task.Run(Work)));
            }
            // Cùng điểm kết thúc cho cả bốn chế độ, gồm chi phí đẩy dữ liệu xuống ổ.
            if (writer != null)
            {
                writer.FlushToDisk();
                peakWrites = writer.PeakWrites;
            }
            else RandomAccess.FlushToDisk(sync!);
        }
        elapsed.Stop();
        var usedCpu = (process.TotalProcessorTime - cpu).TotalSeconds;
        stop.Cancel();
        sampler.Join();
        Sample();
        double seconds = elapsed.Elapsed.TotalSeconds;
        long peak = process.PeakWorkingSet64;
        using var file = File.OpenRead(path);
        if (file.Length != size) throw new InvalidDataException("Sai kích thước tệp.");
        string hash = Convert.ToHexString(SHA256.HashData(file));
        return new(size, seconds, size / seconds / 1e6, 100 * usedCpu / seconds / Environment.ProcessorCount,
            workingSum / samples / 1048576d, peak / 1048576d, threads, poolThreads,
            peakHttp, peakWrites, hash, source.ETag, source.LastModified);
    }
}

internal record Measurement(long Bytes, double Seconds, double MBps, double CpuPct, double MeanMiB,
    double PeakMiB, int Threads, int PoolThreads, int Http, int Writes, string Hash, string? ETag,
    DateTimeOffset? Modified);
