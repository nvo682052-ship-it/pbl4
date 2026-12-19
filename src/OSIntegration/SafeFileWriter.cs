using Microsoft.Win32.SafeHandles;

namespace pbl4.OSIntegration;

public sealed class SafeFileWriter : ISafeFileWriter
{
    private readonly string _path;
    private readonly bool _createNew;
    private readonly SemaphoreSlim _fileWriteGate;
    private readonly Dictionary<long, long> _pending = new();
    public int PeakWrites { get; private set; }
    private FileStream? _stream;
    private SafeFileHandle? _handle;
    private long _length;
    private bool _initialized;

    public SafeFileWriter(string path, int maxWrites = 4, bool createNew = false)
    {
        _path = path;
        _createNew = createNew;
        ArgumentOutOfRangeException.ThrowIfLessThan(maxWrites, 1);
        _fileWriteGate = new(maxWrites, maxWrites);
    }

    public Task InitializeAsync(long length, CancellationToken cancellationToken = default)
        => InitializeAsync(length, null, cancellationToken);

    public async Task InitializeAsync(long length, Func<FileStream, CancellationToken, Task>? verify, CancellationToken cancellationToken)
    {
        if (length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "Kich thuoc file phai lon hon 0.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
        _length = length;
        _stream = new FileStream(
            _path,
            _createNew ? FileMode.CreateNew : FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.Read,
            bufferSize: 1024 * 1024,
            FileOptions.Asynchronous | FileOptions.RandomAccess);

        if (verify != null) await verify(_stream, cancellationToken);
        _stream.SetLength(length);
        await _stream.FlushAsync(cancellationToken);
        _handle = _stream.SafeFileHandle;
        _initialized = true;
    }

    public async Task WriteAsync(long offset, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureInitialized();

        if (offset < 0 || offset > _length - buffer.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "Vung ghi nam ngoai kich thuoc file.");
        }

        if (buffer.IsEmpty) return;
        await _fileWriteGate.WaitAsync(cancellationToken);
        bool registered = false;
        try
        {
            // Chỉ giữ khóa khi đăng ký vùng [start, end), không giữ trong lúc chờ I/O.
            lock (_pending)
            {
                foreach (var (start, end) in _pending)
                    if (offset < end && start < offset + buffer.Length)
                        throw new InvalidOperationException("Có lệnh ghi chồng lấn đang chạy.");
                _pending.Add(offset, offset + buffer.Length);
                registered = true;
                PeakWrites = Math.Max(PeakWrites, _pending.Count);
            }
            await RandomAccess.WriteAsync(_handle!, buffer, offset, cancellationToken);
        }
        finally
        {
            if (registered)
                lock (_pending) _pending.Remove(offset);
            _fileWriteGate.Release();
        }
    }

    public void FlushToDisk()
    {
        EnsureInitialized();
        RandomAccess.FlushToDisk(_handle!);
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        EnsureInitialized();
        await _stream!.FlushAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await Task.CompletedTask;
        if (_stream is not null)
        {
            await _stream.DisposeAsync();
        }

        _fileWriteGate.Dispose();
    }

    private void EnsureInitialized()
    {
        if (!_initialized || _stream is null || _handle is null)
        {
            throw new InvalidOperationException("SafeFileWriter chua duoc InitializeAsync.");
        }
    }
}
