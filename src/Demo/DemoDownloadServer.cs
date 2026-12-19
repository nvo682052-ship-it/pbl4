using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;

namespace pbl4.Demo;

public sealed class DemoDownloadServer : IDisposable
{
    public const int UiPort = 48741;
    public const int PerRequestBytesPerSecond = 8_000_000;
    public const int TotalBytesPerSecond = 36_000_000;
    public const string SmallFile = "150MB.bin";
    public const string LargeFile = "2GB.bin";

    private readonly IWebHost _host;
    private readonly long _requestLimit;
    private readonly long _totalLimit;
    private readonly byte[] _pattern = new byte[256 * 1024];
    private readonly object _scheduleLock = new();
    private long _nextServerSend;
    private int _activeRequests;
    private int _peakRequests;

    public DemoDownloadServer(int port = 0, long requestLimit = PerRequestBytesPerSecond, long totalLimit = TotalBytesPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(requestLimit);
        ArgumentOutOfRangeException.ThrowIfNegative(totalLimit);
        _requestLimit = requestLimit;
        _totalLimit = totalLimit;
        new Random(2026).NextBytes(_pattern);
        _host = new WebHostBuilder()
            .UseKestrel(options => options.Listen(IPAddress.Loopback, port))
            .UseShutdownTimeout(TimeSpan.FromSeconds(1))
            .Configure(app => app.Run(SendFileAsync))
            .Build();
        try
        {
            _host.Start();
            BaseUrl = _host.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.Single();
        }
        catch
        {
            _host.Dispose();
            throw;
        }
    }

    public string BaseUrl { get; }
    public static string UiUrl(string file) => $"http://127.0.0.1:{UiPort}/demo/{file}";
    public int PeakRequests { get { lock (_scheduleLock) return _peakRequests; } }
    public void ResetPeakRequests() { lock (_scheduleLock) _peakRequests = _activeRequests; }
    public void Dispose() => _host.Dispose();

    private async Task SendFileAsync(HttpContext context)
    {
        var response = context.Response;
        var size = context.Request.Path.Value switch
        {
            "/demo/" + SmallFile => 150_000_000L,
            "/demo/" + LargeFile => 2_000_000_000L,
            _ => 0L
        };
        if (size == 0)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var isHead = HttpMethods.IsHead(context.Request.Method);
        if (!isHead && !HttpMethods.IsGet(context.Request.Method))
        {
            response.Headers.Allow = "GET, HEAD";
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        response.ContentType = "application/octet-stream";
        response.Headers.ETag = $"\"pbl4-2026-v1-{size}\"";
        response.Headers.AcceptRanges = "bytes";
        if (context.Request.Headers.TryGetValue("If-Match", out var tag) &&
            tag != "*" && tag != response.Headers.ETag)
        {
            response.StatusCode = StatusCodes.Status412PreconditionFailed;
            return;
        }
        long start = 0, end = size - 1;
        if (!isHead && context.Request.Headers.TryGetValue("Range", out var header))
        {
            if (!RangeHeaderValue.TryParse(header.ToString(), out var range) ||
                !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) || range.Ranges.Count != 1)
            {
                response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var part = range.Ranges.Single();
            start = part.From ?? Math.Max(0, size - part.To!.Value);
            end = part.From.HasValue ? Math.Min(part.To ?? end, end) : end;
            if (start > end)
            {
                response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                response.Headers.ContentRange = $"bytes */{size}";
                return;
            }
            response.StatusCode = StatusCodes.Status206PartialContent;
            response.Headers.ContentRange = $"bytes {start}-{end}/{size}";
        }

        response.ContentLength = end - start + 1;
        if (isHead) return;

        lock (_scheduleLock)
        {
            _activeRequests++;
            _peakRequests = Math.Max(_peakRequests, _activeRequests);
        }
        try
        {
            await WriteRangeAsync(context, start, end);
        }
        finally
        {
            lock (_scheduleLock) _activeRequests--;
        }
    }

    private async Task WriteRangeAsync(HttpContext context, long start, long end)
    {
        var requestDue = Stopwatch.GetTimestamp();
        for (long offset = start; offset <= end;)
        {
            var index = (int)(offset % _pattern.Length);
            var count = (int)Math.Min(end - offset + 1, _pattern.Length - index);
            // Giá trị 0 bỏ qua hoàn toàn bộ điều tiết tương ứng.
            if (_requestLimit > 0)
            {
                var ticks = count * Stopwatch.Frequency / _requestLimit;
                requestDue = Math.Max(requestDue + ticks, Stopwatch.GetTimestamp());
                await WaitUntilAsync(requestDue, context.RequestAborted);
            }
            if (_totalLimit > 0)
            {
                long sendAt;
                lock (_scheduleLock)
                {
                    var ticks = count * Stopwatch.Frequency / _totalLimit;
                    sendAt = Math.Max(Stopwatch.GetTimestamp(), _nextServerSend + ticks);
                    _nextServerSend = sendAt;
                }
                await WaitUntilAsync(sendAt, context.RequestAborted);
            }
            await context.Response.Body.WriteAsync(_pattern.AsMemory(index, count), context.RequestAborted);
            offset += count;
        }
    }

    private static Task WaitUntilAsync(long timestamp, CancellationToken cancellationToken)
    {
        var delay = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), timestamp);
        return delay > TimeSpan.Zero ? Task.Delay(delay, cancellationToken) : Task.CompletedTask;
    }
}
