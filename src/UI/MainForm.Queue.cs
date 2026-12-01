using pbl4.Core;

namespace pbl4.UI;

public sealed partial class MainForm
{
    private const string WaitingState = "Chờ lượt";
    private readonly List<QueuedFile> _fileQueue = [];
    private readonly Dictionary<Guid, QueuedFile> _failedQueueFiles = [];
    private readonly HashSet<string> _startingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer _queueTimer = new() { Interval = 250 };
    private CancellationTokenSource? _queueRun;
    private bool _closing;

    private sealed class QueuedFile(DownloadItemViewModel item, int workers, DateTimeOffset startAt)
    {
        public DownloadItemViewModel Item { get; set; } = item;
        public int Workers { get; } = workers;
        public DateTimeOffset StartAt { get; } = startAt;
        public bool Created { get; set; }
        public bool PauseRequested { get; set; }
        public bool CancelRequested { get; set; }
    }

    private void ShowQueueDialog()
    {
        var folder = Path.GetDirectoryName(_outputTextBox.Text.Trim());
        using var dialog = new QueueDownloadDialog(string.IsNullOrWhiteSpace(folder) ? "downloads" : folder, (int)_segmentsInput.Value);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        AddQueuedFiles(dialog.Urls, dialog.OutputFolder, dialog.WorkerCount, dialog.Delay);
    }

    private void AddQueuedFiles(IReadOnlyList<Uri> urls, string folder, int workers, TimeSpan delay)
    {
        var startAt = DateTimeOffset.Now + delay;
        // Reserve both the final name and the .part name for each item in the batch.
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Reserve(string path)
        {
            reserved.Add(path);
            reserved.Add(path + ".part");
        }
        foreach (var item in _downloads.Where(item => item.State is not ("Completed" or "Canceled" or "Lỗi tạo tải"))) Reserve(item.OutputPath);
        foreach (var path in _startingPaths) Reserve(path);
        var firstIndex = _downloads.Count;
        foreach (var url in urls)
        {
            var path = ChooseQueuePath(folder, url, reserved);
            Reserve(path);
            var item = new DownloadItemViewModel
            {
                Id = Guid.NewGuid(), Url = url.AbsoluteUri, OutputPath = path,
                State = delay > TimeSpan.Zero ? "Hẹn giờ" : WaitingState,
                Message = delay > TimeSpan.Zero ? FormatCountdown(delay) : "Đang chờ đến lượt."
            };
            _fileQueue.Add(new QueuedFile(item, workers, startAt));
            AddDownloadItem(item, insertAtTop: false);
        }
        _bindingSource.Position = firstIndex;
        AddLog($"Đã xếp {urls.Count} link vào hàng đợi. Bắt đầu từ {startAt:HH:mm:ss}, {workers} worker/tệp.");
        _queueTimer.Start();
        UpdateCommandButtons();
    }

    private static string FormatCountdown(TimeSpan remaining)
    {
        var time = TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds));
        return $"Còn {(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
    }

    private static bool PathsOverlap(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(first, second + ".part", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(first + ".part", second, StringComparison.OrdinalIgnoreCase);

    private static string ChooseQueuePath(string folder, Uri url, HashSet<string> reserved)
    {
        var name = Uri.UnescapeDataString(url.Segments.LastOrDefault() ?? "");
        var invalid = Path.GetInvalidFileNameChars();
        name = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd(' ', '.');
        if (url.AbsolutePath.EndsWith('/') || name.Length == 0 || name.Length > 200) name = "download.bin";
        if (name.Split('.')[0].TrimEnd().ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^(COM|LPT)[0-9¹²³](\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            name = "_" + name;

        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var number = 1; ; number++)
        {
            var path = Path.Combine(folder, number == 1 ? name : $"{stem} ({number}){extension}");
            if (!reserved.Contains(path) && !reserved.Contains(path + ".part") &&
                !Path.Exists(path) && !Path.Exists(path + ".part")) return path;
        }
    }

    private async Task RunNextQueuedFileAsync()
    {
        if (_closing) return;
        if (_fileQueue.Count == 0)
        {
            _queueTimer.Stop();
            return;
        }
        var now = DateTimeOffset.Now;
        foreach (var waiting in _fileQueue)
        {
            if (waiting.Item.State != "Hẹn giờ") continue;
            if (waiting.StartAt > now)
            {
                waiting.Item.Message = FormatCountdown(waiting.StartAt - now);
            }
            else
            {
                waiting.Item.State = WaitingState;
                waiting.Item.Message = "Đang chờ đến lượt.";
            }
        }
        var entry = _fileQueue[0];
        if (_queueRun is not null || entry.StartAt > now || entry.PauseRequested || entry.CancelRequested) return;

        using var run = new CancellationTokenSource();
        _queueRun = run;
        try
        {
            if (!entry.Created)
            {
                var placeholder = entry.Item;
                placeholder.State = "Kiểm tra link";
                if (Path.Exists(placeholder.OutputPath) || Path.Exists(placeholder.OutputPath + ".part"))
                    throw new IOException("Tên tệp đã được sử dụng trong lúc chờ tải.");
                PrepareDemoServer(placeholder.Url);
                var request = new CreateDownloadRequest(new Uri(placeholder.Url), placeholder.OutputPath, entry.Workers);
                var job = await _engine.CreateAsync(request, run.Token);
                if (_closing) return;
                LogDownloadLimit(job);
                var row = ToViewModel(job);
                _downloadById.Remove(placeholder.Id);
                _downloadById.Add(row.Id, row);
                entry.Item = row;
                entry.Created = true;
                _downloads[_downloads.IndexOf(placeholder)] = row;
            }
            var item = entry.Item;
            if (!entry.CancelRequested)
            {
                item.StartedAt ??= DateTimeOffset.UtcNow;
                item.State = "Running";
                SubscribeToEvents(item.Id);
                UpdateCommandButtons();
                AddLog($"Đến lượt tải {Path.GetFileName(item.OutputPath)}.");
                await Task.Run(() => _engine.StartAsync(item.Id, run.Token, overwrite: false));
            }
            if (_closing) return;
            var saved = await _engine.FindAsync(item.Id) ?? throw new IOException("Không tìm thấy tác vụ tải.");
            if (entry.CancelRequested && !saved.IsTerminal)
            {
                await _engine.CancelAsync(item.Id);
                MarkQueueItemCanceled(item);
            }
            else
            {
                item.State = saved.State.ToString();
                if (saved.State == DownloadState.Paused)
                {
                    entry.PauseRequested = true;
                    item.Message = "Hàng đợi đang dừng. Chọn Tiếp tục hoặc Hủy để chạy tiếp.";
                }
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            if (!_closing && entry.CancelRequested)
            {
                if (entry.Created) await _engine.CancelAsync(entry.Item.Id);
                MarkQueueItemCanceled(entry.Item);
            }
            else if (!_closing && entry.PauseRequested)
            {
                entry.Item.State = "Paused";
            }
        }
        catch (Exception ex)
        {
            if (_closing) return;
            entry.Item.State = entry.Created ? "Failed" : "Lỗi tạo tải";
            entry.Item.Message = BuildStartErrorMessage(ex);
            entry.Item.FinishedAt = DateTimeOffset.UtcNow;
            AddLog($"{Path.GetFileName(entry.Item.OutputPath)} — {entry.Item.Message}");
        }
        finally
        {
            _queueRun = null;
            if (entry.Created && entry.Item.State == "Failed") _failedQueueFiles[entry.Item.Id] = entry;
            if (entry.Item.State != "Paused") _fileQueue.Remove(entry);
            if (!_closing) UpdateCommandButtons();
        }
    }

    private static void MarkQueueItemCanceled(DownloadItemViewModel item)
    {
        item.State = "Canceled";
        item.Message = "Đã hủy tải.";
        item.FinishedAt = DateTimeOffset.UtcNow;
    }
}
