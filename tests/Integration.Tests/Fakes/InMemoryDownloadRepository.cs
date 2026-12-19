using System.Collections.Concurrent;
using pbl4.Core;

namespace pbl4.Integration.Tests.Fakes;

internal sealed class InMemoryDownloadRepository : IDownloadRepository
{
    private readonly ConcurrentDictionary<Guid, DownloadJob> _jobs = new();

    public Task InitializeAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task SaveAsync(DownloadJob job, CancellationToken cancellationToken = default)
    {
        _jobs[job.Id] = Clone(job);
        return Task.CompletedTask;
    }

    public Task<DownloadJob?> FindAsync(Guid jobId, CancellationToken cancellationToken = default)
        => Task.FromResult(_jobs.TryGetValue(jobId, out var job) ? Clone(job) : null);

    public Task<IReadOnlyList<DownloadJob>> ListAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<DownloadJob>>(_jobs.Values.Select(Clone).ToList());

    public Task UpdateJobStateAsync(Guid jobId, DownloadState state, CancellationToken cancellationToken = default)
    {
        if (_jobs.TryGetValue(jobId, out var job) && job.State != state)
        {
            job.TransitionTo(state);
        }

        return Task.CompletedTask;
    }

    public Task UpdateSegmentAsync(Guid jobId, DownloadSegment segment, CancellationToken cancellationToken = default)
    {
        if (!_jobs.TryGetValue(jobId, out var job))
        {
            return Task.CompletedTask;
        }

        _jobs.AddOrUpdate(jobId, job, (_, current) => new DownloadJob(current.Id, current.Url, current.OutputPath,
            current.TotalBytes, current.Segments.Select(s => s.Index == segment.Index ?
                new DownloadSegment(s.Index, s.Start, s.End, segment.DownloadedBytes, segment.State) : s).ToList(),
            current.State, current.RequestedConcurrency));
        return Task.CompletedTask;
    }

    private static DownloadJob Clone(DownloadJob job)
        => new(
            job.Id,
            job.Url,
            job.OutputPath,
            job.TotalBytes,
            job.Segments.Select(segment => new DownloadSegment(
                segment.Index,
                segment.Start,
                segment.End,
                segment.DownloadedBytes,
                segment.State)).ToList(),
            job.State,
            job.RequestedConcurrency,
            job.CreatedAt,
            job.UpdatedAt);
}
