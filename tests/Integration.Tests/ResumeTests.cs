using System.Net;
using System.Security.Cryptography;
using pbl4.Core;
using pbl4.Networking;
using pbl4.OSIntegration;
using pbl4.Persistence;
using Xunit;

namespace pbl4.Integration.Tests;

public sealed class ResumeTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("truncated")]
    [InlineData("corrupt")]
    [InlineData("metadata")]
    [InlineData("etag")]
    [InlineData("date")]
    [InlineData("missing")]
    [InlineData("no-validator")]
    [InlineData("weak")]
    public async Task RestartChecksSourceAndLocalBytes(string scenario)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repository = new SqliteDownloadRepository(path + ".db");
        await repository.InitializeAsync();
        var client = new InterruptedSource();
        if (scenario is "weak" or "no-validator")
        {
            client.Tag = scenario == "weak" ? "W/\"v1\"" : null;
            client.Date = null;
        }
        DownloadEngine Create() => new(client, new SegmentPlanner(), repository, new ProgressReporter());
        var engine = Create();
        var job = await engine.CreateAsync(new(new Uri("https://example.test/file"), path, 1));
        await engine.StartAsync(job.Id);
        Assert.Equal(DownloadState.Paused, (await engine.FindAsync(job.Id))!.State);
        switch (scenario)
        {
            case "truncated": await File.WriteAllBytesAsync(job.PartPath, [1]); break;
            case "corrupt": await File.WriteAllBytesAsync(job.PartPath, new byte[8]); break;
            case "metadata": await File.WriteAllTextAsync(job.PartPath + "." + job.Id.ToString("N") + ".json", "{"); break;
            case "missing": File.Delete(job.PartPath); break;
            case "etag": client.Tag = "\"v2\""; client.Data[0] = 42; break;
            case "date": client.Date = client.Date!.Value.AddHours(1); client.Data[0] = 43; break;
        }
        await Create().ResumeAsync(job.Id);
        Assert.Equal(scenario == "valid" ? 4 : 0, client.LastStart);
        Assert.Equal(SHA256.HashData(client.Data), SHA256.HashData(await File.ReadAllBytesAsync(path)));
        File.Delete(path);
        File.Delete(path + ".db");
    }

    private sealed class InterruptedSource : IHttpRangeClient
    {
        public byte[] Data = [1,2,3,4,5,6,7,8];
        public string? Tag = "\"v1\"";
        public DateTimeOffset? Date = DateTimeOffset.UnixEpoch;
        public long LastStart = -1;

        public Task<HttpRangeProbeResult> ProbeAsync(Uri url, CancellationToken cancellationToken = default)
            => Task.FromResult(new HttpRangeProbeResult(url, true, 8, Tag, Date, null, null));

        public async Task<HttpRangeResponse> DownloadRangeAsync(Uri url, long start, long end, Stream destination,
            CancellationToken cancellationToken = default, HttpRangeProbeResult? source = null)
        {
            bool first = LastStart == -1;
            LastStart = start;
            await destination.WriteAsync(Data.AsMemory((int)start, first ? 4 : 8 - (int)start), cancellationToken);
            if (first) throw new OperationCanceledException();
            return new(HttpStatusCode.PartialContent, start, end, start, end, 8, 8 - start, true);
        }
    }
}
