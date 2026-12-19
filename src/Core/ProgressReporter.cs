using System.Collections.Concurrent;
using System.Threading.Channels;

namespace pbl4.Core;

public sealed class ProgressReporter
{
    private readonly ConcurrentDictionary<Guid, List<Channel<DownloadProgressSnapshot>>> _subscribers = new();

    public void Publish(DownloadProgressSnapshot snapshot)
    {
        if (!_subscribers.TryGetValue(snapshot.JobId, out var channels))
        {
            return;
        }

        lock (channels)
        {
            foreach (var channel in channels.ToArray())
            {
                if (!channel.Writer.TryWrite(snapshot))
                {
                    channels.Remove(channel);
                }
            }
        }
    }

    public void Unsubscribe(Guid jobId, ChannelReader<DownloadProgressSnapshot> reader)
    {
        if (!_subscribers.TryGetValue(jobId, out var channels)) return;
        lock (channels)
            channels.RemoveAll(channel => channel.Reader == reader);
    }

    public ChannelReader<DownloadProgressSnapshot> Subscribe(Guid jobId)
    {
        var channel = Channel.CreateBounded<DownloadProgressSnapshot>(new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        var channels = _subscribers.GetOrAdd(jobId, _ => new List<Channel<DownloadProgressSnapshot>>());
        lock (channels)
        {
            channels.Add(channel);
        }

        return channel.Reader;
    }
}
