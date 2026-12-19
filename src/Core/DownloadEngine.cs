using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using pbl4.Networking;
using pbl4.OSIntegration;

namespace pbl4.Core;

public sealed class DownloadEngine
{
    private readonly IHttpRangeClient _httpClient;
    private readonly SegmentPlanner _segmentPlanner;
    private readonly IDownloadRepository _repository;
    private readonly ProgressReporter _progressReporter;
    private readonly DownloadEngineOptions _options;
    private sealed class Session(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool CancelRequested;
    }

    private readonly ConcurrentDictionary<Guid, Session> _runningJobs = new();

    public DownloadEngine(
        IHttpRangeClient httpClient,
        SegmentPlanner segmentPlanner,
        IDownloadRepository repository,
        ProgressReporter progressReporter,
        DownloadEngineOptions? options = null)
    {
        _httpClient = httpClient;
        _segmentPlanner = segmentPlanner;
        _repository = repository;
        _progressReporter = progressReporter;
        _options = options ?? new DownloadEngineOptions();
    }

    public async Task<DownloadJob> CreateAsync(CreateDownloadRequest request, CancellationToken cancellationToken = default)
    {
        var probe = await _httpClient.ProbeAsync(request.Url, cancellationToken);
        var totalBytes = probe.ContentLength ?? throw new InvalidOperationException("Server khong cung cap Content-Length.");
        var workerCount = probe.SupportsRanges
            ? Math.Clamp(request.SegmentCount, 1, _options.MaxConcurrency)
            : 1;
        var workItemCount = workerCount == 1
            ? 1
            : (int)Math.Min(totalBytes, (long)workerCount * Math.Max(1, _options.WorkItemsPerWorker));

        var plannedSegments = _segmentPlanner.Plan(totalBytes, workItemCount);
        var segments = plannedSegments
            .Select(segment => new DownloadSegment(segment.Index, segment.Start, segment.End))
            .ToList();

        var job = new DownloadJob(
            Guid.NewGuid(),
            request.Url,
            request.OutputPath,
            totalBytes,
            segments,
            DownloadState.Pending,
            workerCount);

        await _repository.SaveAsync(job, cancellationToken);
        Publish(job, 0, "Da tao download job.");
        return job;
    }
    public async Task StartAsync(Guid jobId, long? bandwidthLimitBytesPerSecond = null, CancellationToken cancellationToken = default)
    {
        var session = new Session(CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
        if (!_runningJobs.TryAdd(jobId, session))
        {
            session.Cancellation.Dispose();
            return;
        }

        try
        {
            var job = await LoadJobOrThrowAsync(jobId, cancellationToken);
            if (job.State is DownloadState.Completed or DownloadState.Canceled) return;
            await ExecuteAsync(job, session, bandwidthLimitBytesPerSecond);
        }
        finally
        {
            _runningJobs.TryRemove(jobId, out _);
            session.Stopped.TrySetResult();
            session.Cancellation.Dispose();
        }
    }

    private async Task ExecuteAsync(DownloadJob job, Session session, long? bandwidthLimitBytesPerSecond)
    {
        var cancellationToken = session.Cancellation.Token;
        try
        {
            if (job.State != DownloadState.Running)
            {
                job.TransitionTo(DownloadState.Running);
                await _repository.UpdateJobStateAsync(job.Id, job.State, cancellationToken);
            }

            await RunJobAsync(job, bandwidthLimitBytesPerSecond, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (session.CancelRequested)
            {
                if (!job.IsTerminal)
                {
                    job.TransitionTo(DownloadState.Canceled);
                    await _repository.UpdateJobStateAsync(job.Id, job.State, CancellationToken.None);
                }

                Publish(job, 0, "Job da bi huy.");
            }
            else
            {
                if (job.State == DownloadState.Running)
                {
                    job.TransitionTo(DownloadState.Paused);
                    await _repository.UpdateJobStateAsync(job.Id, job.State, CancellationToken.None);
                }

                Publish(job, 0, "Job da tam dung an toan.");
            }
        }
        catch (Exception ex)
        {
            if (!job.IsTerminal)
            {
                job.TransitionTo(DownloadState.Failed);
                await _repository.UpdateJobStateAsync(job.Id, job.State, CancellationToken.None);
                Publish(job, 0, $"Job failed: {ex.Message}");
            }
        }
    }

    // Chờ worker, checkpoint và handle cũ kết thúc trước khi cho tải tiếp.
    private async Task StopAsync(Guid id, bool cancel)
    {
        if (!_runningJobs.TryGetValue(id, out var session)) return;
        if (cancel) session.CancelRequested = true;
        try { await session.Cancellation.CancelAsync(); }
        catch (ObjectDisposedException) { } // Phiên vừa kết thúc.
        await session.Stopped.Task;
    }

    public async Task PauseAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await StopAsync(jobId, false);
    }

    public async Task ResumeAsync(Guid jobId, long? bandwidthLimitBytesPerSecond = null, CancellationToken cancellationToken = default)
    {
        if (_runningJobs.TryGetValue(jobId, out var previous) && previous.Cancellation.IsCancellationRequested)
            await previous.Stopped.Task.WaitAsync(cancellationToken);
        await StartAsync(jobId, bandwidthLimitBytesPerSecond, cancellationToken);
    }

    public async Task CancelAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        await StopAsync(jobId, true);
        var job = await LoadJobOrThrowAsync(jobId, cancellationToken);
        if (job.State is DownloadState.Completed or DownloadState.Canceled)
        {
            return;
        }

        job.TransitionTo(DownloadState.Canceled);
        await _repository.UpdateJobStateAsync(job.Id, DownloadState.Canceled, cancellationToken);

        Publish(job, 0, "Job da bi huy.");
    }

    public Task<IReadOnlyList<DownloadJob>> ListAsync(CancellationToken cancellationToken = default)
        => _repository.ListAsync(cancellationToken);

    public Task<DownloadJob?> FindAsync(Guid jobId, CancellationToken cancellationToken = default)
        => _repository.FindAsync(jobId, cancellationToken);

    public ChannelReader<DownloadProgressSnapshot> Subscribe(Guid jobId)
        => _progressReporter.Subscribe(jobId);

    public void Unsubscribe(Guid jobId, ChannelReader<DownloadProgressSnapshot> reader)
        => _progressReporter.Unsubscribe(jobId, reader);

    private async Task RunJobAsync(DownloadJob job, long? bandwidthLimitBytesPerSecond, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(job.OutputPath)) ?? ".");
        var source = await _httpClient.ProbeAsync(job.Url, cancellationToken);
        ResumeProof.ValidatePlan(job, source);
        using var proof = new ResumeProof(job, source);
        var speedMeter = new SpeedMeter();
        var isCompleted = false;

        await using (var writer = new SafeFileWriter(job.PartPath, _options.MaxConcurrentWrites))
        {
            await writer.InitializeAsync(job.TotalBytes, proof.RestoreAsync, cancellationToken);
            await _repository.SaveAsync(job, cancellationToken);

            await using var threadPool = new ThreadPoolManager(Math.Min(job.RequestedConcurrency, _options.MaxConcurrency));
            var limiter = bandwidthLimitBytesPerSecond is > 0
                ? new TokenBucketRateLimiter(bandwidthLimitBytesPerSecond.Value)
                : null;

            var pendingSegments = new ConcurrentQueue<DownloadSegment>(job.Segments
                .Where(segment => segment.State != SegmentState.Completed && segment.RemainingBytes > 0));
            var activeSegments = 0;
            var workerCount = Math.Min(job.RequestedConcurrency, _options.MaxConcurrency);

            // Task luu tien do dinh ky: chi 1 task ghi DB, tranh nhieu luong cung ghi SQLite.
            using var saverCts = new CancellationTokenSource();
            var saverTask = SaveProgressPeriodicallyAsync(job, proof, saverCts.Token);

            var workers = Enumerable.Range(0, workerCount)
                .Select(_ => threadPool.RunAsync(async token =>
                {
                    while (pendingSegments.TryDequeue(out var segment))
                    {
                        Interlocked.Increment(ref activeSegments);
                        try
                        {
                            await DownloadSegmentWithRetryAsync(job, segment, writer, source, proof, limiter, speedMeter, () => activeSegments, token);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref activeSegments);
                        }
                    }
                }, cancellationToken))
                .ToArray();

            try
            {
                await Task.WhenAll(workers);
                await writer.FlushAsync(cancellationToken);
                isCompleted = job.Segments.All(segment => segment.State == SegmentState.Completed);
            }
            finally
            {
                // Dung task luu dinh ky, roi luu lan cuoi de pause/cancel/loi khong mat byte nao.
                await saverCts.CancelAsync();
                await saverTask;
                await SaveUnfinishedSegmentsAsync(job);
                await proof.SaveAsync();
            }
        }

        if (isCompleted)
        {
            // Windows khong cho rename/delete file khi handle van mo.
            // Vi vay SafeFileWriter phai dispose xong moi move .part thanh file dich.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(job.PartPath, job.OutputPath, overwrite: true);
            await _repository.UpdateJobStateAsync(job.Id, DownloadState.Completed, CancellationToken.None);
            job.TransitionTo(DownloadState.Completed);
            Publish(job, speedMeter.BytesPerSecond, "Download hoan tat.");
            proof.Complete();
        }
    }
    private async Task SaveProgressPeriodicallyAsync(DownloadJob job, ResumeProof proof, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await SaveUnfinishedSegmentsAsync(job);
                await proof.SaveAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Binh thuong: RunJobAsync dung task nay khi job ket thuc.
        }
    }

    private async Task SaveUnfinishedSegmentsAsync(DownloadJob job)
    {
        foreach (var segment in job.Segments)
        {
            if (segment.State == SegmentState.Completed || segment.DownloadedBytes == 0)
            {
                continue;
            }

            try
            {
                await _repository.UpdateSegmentAsync(job.Id, segment, CancellationToken.None);
            }
            catch (Exception)
            {
                // Luu tien do la best-effort: loi ghi DB khong duoc lam hong ca job dang tai.
            }
        }
    }

    private async Task DownloadSegmentWithRetryAsync(
        DownloadJob job,
        DownloadSegment segment,
        ISafeFileWriter writer,
        HttpRangeProbeResult source,
        ResumeProof proof,
        TokenBucketRateLimiter? limiter,
        SpeedMeter speedMeter,
        Func<int> activeSegmentCount,
        CancellationToken cancellationToken)
    {
        var attempt = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                segment.MarkRunning();
                await DownloadSegmentOnceAsync(job, segment, writer, source, proof, limiter, speedMeter, activeSegmentCount, cancellationToken);
                await _repository.UpdateSegmentAsync(job.Id, segment, cancellationToken);
                return;
            }
            catch (Exception ex) when (segment.RemainingBytes > 0 && ex is not OperationCanceledException and not InvalidDataException
                and not HttpRangeRequestException { StatusCode: HttpStatusCode.PreconditionFailed } &&
                source.SupportsRanges && attempt < _options.MaxRetryAttempts)
            {
                attempt++;
                var delay = GetRetryDelay(ex, attempt);
                Publish(job, speedMeter.BytesPerSecond, $"Segment #{segment.Index + 1} loi, retry lan {attempt} sau {delay.TotalSeconds:0}s: {ex.Message}");
                await Task.Delay(delay, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await _repository.UpdateSegmentAsync(job.Id, segment, CancellationToken.None);
                throw;
            }
            catch
            {
                if (segment.RemainingBytes == 0) segment.Restore(0);
                segment.MarkFailed();
                await _repository.UpdateSegmentAsync(job.Id, segment, CancellationToken.None);
                throw;
            }
        }
    }

    private async Task DownloadSegmentOnceAsync(
        DownloadJob job,
        DownloadSegment segment,
        ISafeFileWriter writer,
        HttpRangeProbeResult source,
        ResumeProof proof,
        TokenBucketRateLimiter? limiter,
        SpeedMeter speedMeter,
        Func<int> activeSegmentCount,
        CancellationToken cancellationToken)
    {
        var start = segment.NextOffset;
        if (start > segment.End)
        {
            segment.MarkCompleted();
            return;
        }

        var lastProgressPublish = DateTimeOffset.MinValue;
        var progressLock = new object();
        var lastBytesAt = DateTimeOffset.UtcNow;
        var lowSpeedWindowStartedAt = lastBytesAt;
        var lowSpeedWindowBytes = 0L;
        using var segmentCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watchdogTask = WatchSegmentProgressAsync(
            job,
            segment,
            limiter,
            speedMeter,
            activeSegmentCount,
            segmentCts,
            () =>
            {
                lock (progressLock)
                {
                    return new SegmentTransferMetrics(lastBytesAt, lowSpeedWindowStartedAt, lowSpeedWindowBytes);
                }
            });

        await using var writeStream = new SegmentFileWriteStream(
            writer,
            start,
            segment.End,
            limiter,
            block =>
            {
                proof.Append(segment.Index, block);
                int bytesWritten = block.Length;
                segment.AddProgress(bytesWritten);
                speedMeter.Add(bytesWritten);
                var now = DateTimeOffset.UtcNow;
                lock (progressLock)
                {
                    lastBytesAt = now;
                    lowSpeedWindowBytes += bytesWritten;
                }

                if (now - lastProgressPublish >= TimeSpan.FromMilliseconds(250))
                {
                    lastProgressPublish = now;
                    Publish(job, speedMeter.BytesPerSecond, $"Dang tai segment #{segment.Index + 1}.", activeSegmentCount());
                }
            },
            segmentCts.Token);

        try
        {
            await _httpClient.DownloadRangeAsync(job.Url, start, segment.End, writeStream, segmentCts.Token, source);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && segmentCts.IsCancellationRequested)
        {
            throw new TimeoutException($"Segment #{segment.Index + 1} bi dung hoac qua cham, thu ket noi lai.");
        }
        finally
        {
            await segmentCts.CancelAsync();
            try
            {
                await watchdogTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (segment.RemainingBytes != 0)
            throw new EndOfStreamException("Segment thiếu dữ liệu.");
        segment.MarkCompleted();
        Publish(job, speedMeter.BytesPerSecond, $"Segment #{segment.Index + 1} hoan tat.", activeSegmentCount());
    }

    private async Task WatchSegmentProgressAsync(
        DownloadJob job,
        DownloadSegment segment,
        TokenBucketRateLimiter? limiter,
        SpeedMeter speedMeter,
        Func<int> activeSegmentCount,
        CancellationTokenSource segmentCts,
        Func<SegmentTransferMetrics> readMetrics)
    {
        while (!segmentCts.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), segmentCts.Token);

            var now = DateTimeOffset.UtcNow;
            var metrics = readMetrics();
            // Khi throttle rất thấp, một block có thể mất hơn một chu kỳ watchdog.
            if (limiter != null) continue;
            if (now - metrics.LastBytesAt >= _options.SegmentIdleTimeout)
            {
                Publish(job, speedMeter.BytesPerSecond, $"Segment #{segment.Index + 1} khong nhan du lieu, retry.", activeSegmentCount());
                await segmentCts.CancelAsync();
                return;
            }

            if (_options.MinimumSegmentBytesPerSecond <= 0)
            {
                continue;
            }

            var window = now - metrics.LowSpeedWindowStartedAt;
            if (window < _options.SegmentLowSpeedWindow)
            {
                continue;
            }

            var bytesPerSecond = metrics.LowSpeedWindowBytes / Math.Max(1, window.TotalSeconds);
            if (bytesPerSecond < _options.MinimumSegmentBytesPerSecond)
            {
                Publish(job, speedMeter.BytesPerSecond, $"Segment #{segment.Index + 1} qua cham ({FormatBytesPerSecond(bytesPerSecond)}), retry.", activeSegmentCount());
                await segmentCts.CancelAsync();
                return;
            }
        }
    }

    private async Task<DownloadJob> LoadJobOrThrowAsync(Guid jobId, CancellationToken cancellationToken)
        => await _repository.FindAsync(jobId, cancellationToken)
           ?? throw new KeyNotFoundException($"Khong tim thay download job {jobId}.");

    private void Publish(DownloadJob job, double speedBytesPerSecond, string message, int activeSegments = 0)
    {
        _progressReporter.Publish(new DownloadProgressSnapshot(
            job.Id,
            job.State,
            job.DownloadedBytes,
            job.TotalBytes,
            job.ProgressPercent,
            speedBytesPerSecond,
            activeSegments,
            job.Segments
                .Select(segment => new SegmentProgressSnapshot(
                    segment.Index,
                    segment.DownloadedBytes,
                    segment.Length,
                    segment.Length <= 0 ? 0 : segment.DownloadedBytes * 100.0 / segment.Length,
                    segment.State))
                .ToArray(),
            message,
            DateTimeOffset.UtcNow));
    }

    private static string FormatBytesPerSecond(double bytesPerSecond)
        => bytesPerSecond >= 1024 * 1024
            ? $"{bytesPerSecond / 1024 / 1024:0.##} MB/s"
            : $"{bytesPerSecond / 1024:0.##} KB/s";

    private TimeSpan GetRetryDelay(Exception exception, int attempt)
    {
        if (exception is HttpRangeRequestException { StatusCode: HttpStatusCode.TooManyRequests } rangeException)
        {
            return rangeException.RetryAfter ?? TimeSpan.FromSeconds(Math.Min(60, 10 * attempt));
        }

        return TimeSpan.FromMilliseconds(_options.InitialRetryDelay.TotalMilliseconds * Math.Pow(2, attempt - 1));
    }

    private readonly record struct SegmentTransferMetrics(
        DateTimeOffset LastBytesAt,
        DateTimeOffset LowSpeedWindowStartedAt,
        long LowSpeedWindowBytes);

    private sealed class SpeedMeter
    {
        private readonly object _lock = new();
        private readonly Queue<(DateTimeOffset Timestamp, long Bytes)> _samples = new();
        private long _bytesInWindow;
        private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;

        public double BytesPerSecond
        {
            get
            {
                lock (_lock)
                {
                    Trim();
                    return _bytesInWindow / Math.Clamp((DateTimeOffset.UtcNow - _started).TotalSeconds, 0.1, 5);
                }
            }
        }

        public void Add(long bytes)
        {
            lock (_lock)
            {
                Trim();
                _samples.Enqueue((DateTimeOffset.UtcNow, bytes));
                _bytesInWindow += bytes;
            }
        }

        private void Trim()
        {
            var cutoff = DateTimeOffset.UtcNow.AddSeconds(-5);
            while (_samples.TryPeek(out var sample) && sample.Timestamp < cutoff)
            {
                _samples.Dequeue();
                _bytesInWindow -= sample.Bytes;
            }
        }
    }
}
