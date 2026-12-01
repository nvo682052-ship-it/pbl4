namespace pbl4.Core;

public sealed class DownloadEngineOptions
{
    // Decimal bytes per second; the job budget is shared by all its requests.
    public const long PerRequestBytesPerSecond = 8_000_000;
    public const long PerJobBytesPerSecond = 36_000_000;

    public int DefaultConcurrency { get; init; } = 4;

    public int MaxConcurrency { get; init; } = 8;

    // Tao nhieu work item hon worker de worker ranh co the nhan viec tiep theo.
    public int WorkItemsPerWorker { get; init; } = 4;

    public int BufferSize { get; init; } = 1024 * 1024;

    public int MaxRetryAttempts { get; init; } = 8;

    public TimeSpan InitialRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan SegmentIdleTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan SegmentLowSpeedWindow { get; init; } = TimeSpan.FromSeconds(30);

    public long MinimumSegmentBytesPerSecond { get; init; } = 8 * 1024;
}
