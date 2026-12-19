using System.Security.Cryptography;
using System.Text.Json;
using pbl4.Networking;

namespace pbl4.Core;

// Chỉ dùng lại phần đã ghi khi cả DB, nguồn HTTP và SHA-256 trên đĩa cùng khớp.
internal sealed class ResumeProof(DownloadJob job, HttpRangeProbeResult source) : IDisposable
{
    private sealed record Entry(long Start, long Count, string Hash);
    private sealed record Manifest(Guid Id, string Url, string? Tag, DateTimeOffset? Modified, long Size, Entry[] Parts);
    private readonly IncrementalHash[] hashes = job.Segments.Select(_ => IncrementalHash.CreateHash(HashAlgorithmName.SHA256)).ToArray();
    private readonly long[] counts = new long[job.Segments.Count];
    private string PathName => job.PartPath + "." + job.Id.ToString("N") + ".json";

    public static void ValidatePlan(DownloadJob job, HttpRangeProbeResult probe)
    {
        long cursor = 0;
        for (int i = 0; i < job.Segments.Count; i++)
        {
            var part = job.Segments[i];
            if (part.Index != i || part.Start != cursor || part.End >= job.TotalBytes)
                throw new InvalidDataException("Sơ đồ segment bị hỏng, hãy tạo lượt tải mới.");
            cursor = part.End + 1;
        }
        if (cursor != job.TotalBytes || job.TotalBytes <= 0 || job.TotalBytes != probe.ContentLength ||
            job.RequestedConcurrency < 1 || (!probe.SupportsRanges && job.Segments.Count > 1))
            throw new InvalidDataException("Nguồn hoặc metadata đã thay đổi, hãy tạo lượt tải mới.");
    }

    public async Task RestoreAsync(FileStream file, CancellationToken token)
    {
        Manifest? saved = null;
        if (file.Length == job.TotalBytes && source.SupportsRanges &&
            (source.ETag?.StartsWith('"') == true || source.LastModified.HasValue) && File.Exists(PathName) &&
            new FileInfo(PathName).Length <= 1024 * 1024)
        {
            try
            {
                saved = JsonSerializer.Deserialize<Manifest>(await File.ReadAllTextAsync(PathName, token));
            }
            catch (JsonException) { } // Metadata bị hỏng: tải lại.
        }

        var valid = saved != null && saved.Id == job.Id && saved.Url == job.Url.AbsoluteUri &&
            saved.Size == job.TotalBytes && saved.Tag == source.ETag && saved.Modified == source.LastModified &&
            saved.Parts?.Length == hashes.Length;
        var buffer = new byte[128 * 1024];
        foreach (var part in job.Segments)
        {
            int i = part.Index;
            var entry = valid ? saved!.Parts![i] : null;
            if (entry != null && entry.Start == part.Start && entry.Count == part.DownloadedBytes &&
                entry.Count > 0 && entry.Count <= part.Length)
            {
                while (counts[i] < entry.Count)
                {
                    var length = (int)Math.Min(buffer.Length, entry.Count - counts[i]);
                    int n = await RandomAccess.ReadAsync(file.SafeFileHandle, buffer.AsMemory(0, length),
                        part.Start + counts[i], token);
                    if (n == 0) break;
                    Append(i, buffer.AsMemory(0, n));
                }
                if (counts[i] == entry.Count && Snapshot(i).Hash == entry.Hash)
                {
                    part.Restore(entry.Count);
                    continue;
                }
            }
            hashes[i].GetHashAndReset();
            counts[i] = 0;
            part.Restore(0);
        }
    }

    public void Append(int index, ReadOnlyMemory<byte> bytes)
    {
        lock (hashes[index])
        {
            hashes[index].AppendData(bytes.Span);
            counts[index] += bytes.Length;
        }
    }

    private Entry Snapshot(int i)
    {
        lock (hashes[i])
            return new(job.Segments[i].Start, counts[i], Convert.ToHexString(hashes[i].GetCurrentHash()));
    }

    public async Task SaveAsync()
    {
        var manifest = new Manifest(job.Id, job.Url.AbsoluteUri, source.ETag, source.LastModified,
            job.TotalBytes, Enumerable.Range(0, hashes.Length).Select(Snapshot).ToArray());
        var temp = PathName + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(manifest));
        File.Move(temp, PathName, true);
    }

    public void Complete()
    {
        // Tệp metadata còn sót lại không làm mất trạng thái hoàn tất của tệp đích.
        try { File.Delete(PathName); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        foreach (var hash in hashes) hash.Dispose();
    }
}
