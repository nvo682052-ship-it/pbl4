using System.Net;
using System.Net.Http.Headers;
using pbl4.Networking;
using Xunit;

namespace pbl4.Networking.Tests;

public sealed class HttpRangeClientTests
{
    [Theory]
    [InlineData("bytes 1-2/4")]
    [InlineData("bytes 0-1/8")]
    [InlineData(null)]
    public void WrongRangeIsRejected(string? header)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            { Content = new ByteArrayContent([1,2]) };
        if (header != null) response.Content.Headers.ContentRange = ContentRangeHeaderValue.Parse(header);
        var probe = new HttpRangeProbeResult(new Uri("https://example.test"), true, 4, null, null, null, null);
        Assert.Throws<InvalidDataException>(() => HttpRangeClient.ValidateResponse(response, 0, 1, probe));
    }

    [Fact]
    public void FullDownloadUsesGetWithoutRange()
    {
        var probe = new HttpRangeProbeResult(new Uri("https://example.test"), false, 2, null, null, null, null);
        using var request = new HttpRequestMessage(HttpMethod.Get, probe.Url);
        HttpRangeClient.ConfigureDownload(request, 0, 1, probe);
        Assert.Null(request.Headers.Range);
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1,2]) };
        Assert.Null(HttpRangeClient.ValidateResponse(response, 0, 1, probe));
    }

    [Fact]
    public async Task DownloadRangeAsync_SendsApplicationUserAgent()
    {
        var handler = new RecordingHandler();
        using var httpClient = new HttpClient(handler);
        using var rangeClient = new HttpRangeClient(httpClient);

        await rangeClient.DownloadRangeAsync(
            new Uri("https://example.test/file.bin"),
            0,
            1,
            new MemoryStream());

        Assert.Equal("pbl4-download-accelerator/1.0", handler.UserAgent?.ToString());
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public ProductInfoHeaderValue? UserAgent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            UserAgent = request.Headers.UserAgent.FirstOrDefault();
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent([1, 2])
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 1, 2);
            return Task.FromResult(response);
        }
    }
}
