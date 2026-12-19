using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;

namespace pbl4.Networking;

public sealed class HttpRangeClient : IHttpRangeClient, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly HttpRangeClientOptions _options;
    private readonly bool _ownsClient;

    public HttpRangeClient(HttpRangeClientOptions? options = null)
    {
        _options = options ?? new HttpRangeClientOptions();

        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            Proxy = _options.Proxy,
            UseProxy = _options.Proxy is not null,
            MaxConnectionsPerServer = _options.MaxConnectionsPerServer,
            SslOptions =
            {
                // Minh hoa HTTPS/TLS: chi cho phep TLS 1.2/1.3, tranh cac protocol cu.
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = _options.Timeout
        };
        _ownsClient = true;
    }

    public HttpRangeClient(HttpClient httpClient, HttpRangeClientOptions? options = null)
    {
        _httpClient = httpClient;
        _options = options ?? new HttpRangeClientOptions();
        _ownsClient = false;
    }

    public async Task<HttpRangeProbeResult> ProbeAsync(Uri url, CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Head, url);

        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            return await ProbeWithSingleByteRangeAsync(url, response, cancellationToken);
        response.EnsureSuccessStatusCode();

        var supportsRanges = HasAcceptRangesBytes(response);
        var contentLength = response.Content.Headers.ContentLength;

        if (supportsRanges && contentLength is > 0)
        {
            return ToProbeResult(url, supportsRanges, contentLength, response);
        }

        return await ProbeWithSingleByteRangeAsync(url, response, cancellationToken);
    }

    private async Task<HttpRangeProbeResult> ProbeWithSingleByteRangeAsync(
        Uri url,
        HttpResponseMessage headResponse,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(0, 0);

        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        response.EnsureSuccessStatusCode();

        var contentLength = response.Content.Headers.ContentLength;
        var supportsRanges = false;

        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            supportsRanges = true;
            var range = response.Content.Headers.ContentRange;
            if (range?.Unit != "bytes" || range.From != 0 || range.To != 0 || range.Length is not > 0)
                throw new InvalidDataException("Content-Range probe không hợp lệ.");
            contentLength = range.Length;
        }

        return new HttpRangeProbeResult(
            url,
            supportsRanges,
            contentLength ?? headResponse.Content.Headers.ContentLength,
            response.Headers.ETag?.ToString() ?? headResponse.Headers.ETag?.ToString(),
            response.Content.Headers.LastModified ?? headResponse.Content.Headers.LastModified,
            response.Content.Headers.ContentType?.MediaType ?? headResponse.Content.Headers.ContentType?.MediaType,
            response.Version);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, Uri url)
    {
        var request = new HttpRequestMessage(method, url)
        {
            Version = _options.HttpVersion,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        request.Headers.UserAgent.ParseAdd("pbl4-download-accelerator/1.0");
        return request;
    }

    private static bool HasAcceptRangesBytes(HttpResponseMessage response)
        => response.Headers.AcceptRanges.Any(
            value => value.Equals("bytes", StringComparison.OrdinalIgnoreCase));

    private static HttpRangeProbeResult ToProbeResult(Uri url, bool supportsRanges, long? contentLength, HttpResponseMessage response)
        => new(
            url,
            supportsRanges,
            contentLength,
            response.Headers.ETag?.ToString(),
            response.Content.Headers.LastModified,
            response.Content.Headers.ContentType?.MediaType,
            response.Version);

    public async Task<HttpRangeResponse> DownloadRangeAsync(
        Uri url,
        long start,
        long end,
        Stream destination,
        CancellationToken cancellationToken = default,
        HttpRangeProbeResult? source = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        if (end < start)
        {
            throw new ArgumentOutOfRangeException(nameof(end), "end phai >= start.");
        }

        using var request = CreateRequest(HttpMethod.Get, url);

        // Day la minh hoa HTTP Range Request o tang ung dung:
        // client yeu cau server chi tra ve byte tu start den end.
        ConfigureDownload(request, start, end, source);
        using var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var parsedRange = ValidateResponse(response, start, end, source);
        await using var networkStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var rented = System.Buffers.MemoryPool<byte>.Shared.Rent(_options.BufferSize);
        var buffer = rented.Memory[.._options.BufferSize];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        long bytesReadTotal = 0;

        while (true)
        {
            // Chỉ tính thời gian chờ mạng, không tính thời gian chờ token giới hạn băng thông.
            timeout.CancelAfter(_options.Timeout);
            int read;
            try { read = await networkStream.ReadAsync(buffer, timeout.Token); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                throw new TimeoutException("Quá thời gian chờ dữ liệu HTTP.");
            }
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            if (read == 0)
            {
                break;
            }

            if (read > end - start + 1 - bytesReadTotal)
                throw new InvalidDataException("Dữ liệu vượt phạm vi segment.");
            await destination.WriteAsync(buffer[..read], cancellationToken);
            bytesReadTotal += read;
        }

        if (bytesReadTotal != end - start + 1)
            throw new EndOfStreamException("Thiếu dữ liệu segment.");
        return new HttpRangeResponse(
            response.StatusCode,
            start,
            end,
            parsedRange?.Start,
            parsedRange?.End,
            parsedRange?.TotalLength,
            bytesReadTotal,
            IsPartialContent: parsedRange is not null);
    }

    public static void ConfigureDownload(HttpRequestMessage request, long start, long end, HttpRangeProbeResult? source)
    {
        if (source?.SupportsRanges != false)
            request.Headers.Range = new RangeHeaderValue(start, end);
        else if (start != 0 || end != source.ContentLength - 1)
            throw new InvalidDataException("Nguồn không hỗ trợ tải tiếp.");

        // Ràng buộc mọi request với cùng phiên bản tài nguyên.
        if (source?.ETag is string tag && EntityTagHeaderValue.TryParse(tag, out var etag) && !etag.IsWeak)
            request.Headers.IfMatch.Add(etag);
        else if (source?.LastModified is { } modified)
            request.Headers.IfUnmodifiedSince = modified;
    }

    public static ParsedContentRange? ValidateResponse(HttpResponseMessage response, long start, long end,
        HttpRangeProbeResult? source)
    {
        bool partial = source?.SupportsRanges != false;
        if (response.StatusCode != (partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK))
            throw new HttpRangeRequestException(response.StatusCode, start, end, response.Headers.RetryAfter?.Delta);
        var headers = response.Content.Headers;
        if ((headers.ContentLength is long size && size != end - start + 1) ||
            (source?.ETag is string tag && response.Headers.ETag is { } actual && actual.ToString() != tag) ||
            (source?.LastModified is { } date && headers.LastModified is { } observed && date != observed))
            throw new InvalidDataException("Kích thước hoặc phiên bản nguồn đã thay đổi.");
        if (!partial) return null;
        if (!HttpRangeParser.TryParseContentRange(headers.ContentRange?.ToString(), out var range) ||
            range.Start != start || range.End != end ||
            (source?.ContentLength is long total && range.TotalLength != total))
            throw new InvalidDataException("Content-Range không khớp yêu cầu.");
        return range;
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }
}
