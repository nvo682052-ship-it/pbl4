using System.Net;
using System.Net.Http.Headers;
using pbl4.Demo;
using pbl4.Networking;
using Xunit;

namespace pbl4.Integration.Tests;

public sealed class DemoTests
{
    [Theory]
    [InlineData("150MB.bin", 150000000)]
    [InlineData("2GB.bin", 2000000000)]
    public async Task RangeAcrossPatternBoundaryAndVersionCheck(string name, int size)
    {
        using var server = new DemoDownloadServer(requestLimit: 0, totalLimit: 0);
        var url = new Uri($"{server.BaseUrl}/demo/{name}");
        using var client = new HttpRangeClient();
        var source = await client.ProbeAsync(url);
        Assert.True(source.SupportsRanges);
        Assert.Equal(size, source.ContentLength);
        byte[] block = new byte[262144];
        new Random(2026).NextBytes(block);
        using var output = new MemoryStream();
        await client.DownloadRangeAsync(url, block.Length - 2, block.Length + 1, output, source: source);
        Assert.Equal(new byte[] { block[^2], block[^1], block[0], block[1] }, output.ToArray());
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(size, size + 1);
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
        var error = await Assert.ThrowsAsync<HttpRangeRequestException>(() =>
            client.DownloadRangeAsync(url, 0, 1, output, source: source with { ETag = "\"old\"" }));
        Assert.Equal(HttpStatusCode.PreconditionFailed, error.StatusCode);
    }
}
