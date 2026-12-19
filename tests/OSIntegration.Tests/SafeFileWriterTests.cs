using pbl4.OSIntegration;
using Xunit;

namespace pbl4.OSIntegration.Tests;

public sealed class SafeFileWriterTests
{
    [Fact]
    public async Task ConcurrentOffsetsRespectLimitAndHash()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.part");
        var data = new byte[32 * 65536];
        new Random(123).NextBytes(data);
        await using (var writer = new SafeFileWriter(path, 3))
        {
            await writer.InitializeAsync(data.Length);
            await Task.WhenAll(Enumerable.Range(0, 32).Reverse().Select(i =>
                writer.WriteAsync(i * 65536, data.AsMemory(i * 65536, 65536))));
            Assert.InRange(writer.PeakWrites, 1, 3);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => writer.WriteAsync(long.MaxValue, data));
        }
        var downloaded = await File.ReadAllBytesAsync(path);
        File.Delete(path);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(data),
            System.Security.Cryptography.SHA256.HashData(downloaded));
    }

    [Fact]
    public async Task WriteAsync_WithDifferentOffsets_WritesExpectedBytes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pbl4-writer-{Guid.NewGuid():N}.part");

        await using (var writer = new SafeFileWriter(path))
        {
            await writer.InitializeAsync(6);
            await writer.WriteAsync(3, new byte[] { 4, 5, 6 });
            await writer.WriteAsync(0, new byte[] { 1, 2, 3 });
            await writer.FlushAsync();
        }

        var bytes = await File.ReadAllBytesAsync(path);
        File.Delete(path);

        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, bytes);
    }
}
