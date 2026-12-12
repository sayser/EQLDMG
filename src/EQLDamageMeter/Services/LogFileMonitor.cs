using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EQLDamageMeter.Services;

// The replay ends (exclusively) at ResumePosition. A bounded incomplete line at
// capture is owned by the monitor, but is marked context-only for its consumers.
public sealed record LogMonitorStart(long ResumePosition, bool StartsWithPartialLine = false,
    bool DiscardInitialPartialLine = false);

public sealed class LogFileMonitor : IAsyncDisposable
{
    private const int MaxLogLineBytes = 64 * 1024;
    private static readonly UTF8Encoding LogEncoding = new(false, false);
    private readonly string _path;
    private readonly Func<string, bool, CancellationToken, Task> _onLine;
    private readonly Func<bool, Task>? _onHealthChanged;
    private readonly LogMonitorStart _start;
    private bool? _lastReportedHealth;
    private CancellationTokenSource? _cancellation;
    private Task? _monitorTask;

    public LogFileMonitor(string path, LogMonitorStart start, Func<string, bool, CancellationToken, Task> onLine,
        Func<bool, Task>? onHealthChanged = null)
    {
        _path = path;
        _start = start;
        _onLine = onLine;
        _onHealthChanged = onHealthChanged;
    }

    public static async Task<LogMonitorStart> CaptureLiveStartAsync(string path,
        CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.RandomAccess);
        return await CaptureLiveStartAsync(stream, cancellationToken);
    }

    private static async Task<LogMonitorStart> CaptureLiveStartAsync(FileStream stream, CancellationToken cancellationToken)
    {
        var endPosition = stream.Length;
        if (endPosition == 0) return new LogMonitorStart(0);

        stream.Position = endPosition - 1;
        var finalByte = new byte[1];
        await stream.ReadExactlyAsync(finalByte, cancellationToken);
        if (finalByte[0] == (byte)'\n') return new LogMonitorStart(endPosition);

        var buffer = new byte[4 * 1024];
        var earliest = Math.Max(0, endPosition - MaxLogLineBytes - 1);
        var cursor = endPosition;
        while (cursor > earliest)
        {
            var start = Math.Max(earliest, cursor - buffer.Length);
            var length = (int)(cursor - start);
            stream.Position = start;
            await stream.ReadExactlyAsync(buffer.AsMemory(0, length), cancellationToken);
            var newline = buffer.AsSpan(0, length).LastIndexOf((byte)'\n');
            if (newline >= 0) return new LogMonitorStart(start + newline + 1, StartsWithPartialLine: true);
            cursor = start;
        }
        return endPosition <= MaxLogLineBytes
            ? new LogMonitorStart(0, StartsWithPartialLine: true)
            : new LogMonitorStart(endPosition, DiscardInitialPartialLine: true);
    }

    public void Start()
    {
        if (_monitorTask is not null) return;
        _cancellation = new CancellationTokenSource();
        _monitorTask = MonitorAsync(_cancellation.Token);
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        var position = _start.ResumePosition;
        var pending = new List<byte>(512);
        var buffer = new byte[32 * 1024];
        var discardOversizedLine = false;
        var discardInitialPartialLine = _start.DiscardInitialPartialLine;
        var startsWithPartialLine = _start.StartsWithPartialLine;
        FileStream? stream = null;
        FileIdentity? previousIdentity = null;
        var nextIdentityCheckUtc = DateTime.UtcNow;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (stream is null)
                    {
                        stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete, buffer.Length,
                            FileOptions.Asynchronous | FileOptions.SequentialScan);
                        var identity = ReadIdentity(stream.SafeFileHandle);
                        if (previousIdentity is { } previous && identity != previous)
                        {
                            var start = await CaptureLiveStartAsync(stream, cancellationToken);
                            position = start.ResumePosition;
                            discardInitialPartialLine = start.DiscardInitialPartialLine;
                            startsWithPartialLine = start.StartsWithPartialLine;
                            pending.Clear();
                            discardOversizedLine = false;
                        }
                        previousIdentity = identity;
                    }

                    // Delete+recreate at the same path leaves the old handle open on Windows.
                    // Detect a new file identity while idle and reopen from the live end.
                    if (DateTime.UtcNow >= nextIdentityCheckUtc)
                    {
                        nextIdentityCheckUtc = DateTime.UtcNow.AddSeconds(2);
                        using var current = File.OpenHandle(_path, FileMode.Open, FileAccess.Read,
                            FileShare.ReadWrite | FileShare.Delete);
                        if (ReadIdentity(current) != previousIdentity)
                        {
                            stream = await DisposeStreamAsync(stream);
                            await ReportHealthAsync(false);
                            continue;
                        }
                    }

                    if (stream.Length < position)
                    {
                        position = 0;
                        pending.Clear();
                        discardOversizedLine = false;
                        discardInitialPartialLine = false;
                        startsWithPartialLine = false;
                    }

                    if (stream.Position != position)
                        stream.Position = position;

                    var foundData = false;
                    while (true)
                    {
                        var count = await stream.ReadAsync(buffer, cancellationToken);
                        if (count == 0) break;
                        foundData = true;
                        position += count;
                        for (var index = 0; index < count; index++)
                        {
                            var value = buffer[index];
                            if (value == (byte)'\n')
                            {
                                if (discardInitialPartialLine)
                                {
                                    pending.Clear();
                                    discardInitialPartialLine = false;
                                    startsWithPartialLine = false;
                                    continue;
                                }
                                if (pending.Count > 0 && pending[^1] == (byte)'\r') pending.RemoveAt(pending.Count - 1);
                                if (!discardOversizedLine && pending.Count > 0)
                                {
                                    var line = LogEncoding.GetString(CollectionsMarshal.AsSpan(pending)).TrimStart('\uFEFF');
                                    await _onLine(line, startsWithPartialLine, cancellationToken);
                                }
                                pending.Clear();
                                discardOversizedLine = false;
                                startsWithPartialLine = false;
                            }
                            else if (!discardInitialPartialLine && !discardOversizedLine)
                            {
                                pending.Add(value);
                                if (pending.Count > MaxLogLineBytes)
                                {
                                    pending.Clear();
                                    discardOversizedLine = true;
                                }
                            }
                        }
                    }

                    await ReportHealthAsync(true);
                    await Task.Delay(foundData ? 40 : 150, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (FileNotFoundException)
                {
                    stream = await DisposeStreamAsync(stream);
                    await ReportHealthAsync(false);
                    await Task.Delay(500, cancellationToken);
                }
                catch (IOException)
                {
                    stream = await DisposeStreamAsync(stream);
                    await ReportHealthAsync(false);
                    await Task.Delay(250, cancellationToken);
                }
                catch (UnauthorizedAccessException)
                {
                    stream = await DisposeStreamAsync(stream);
                    await ReportHealthAsync(false);
                    await Task.Delay(500, cancellationToken);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    stream = await DisposeStreamAsync(stream);
                    await ReportHealthAsync(false);
                    await Task.Delay(500, cancellationToken);
                }
            }
        }
        finally
        {
            stream = await DisposeStreamAsync(stream);
        }
    }

    private static async ValueTask<FileStream?> DisposeStreamAsync(FileStream? stream)
    {
        if (stream is null) return null;
        await stream.DisposeAsync();
        return null;
    }

    // A replacement may inherit the creation timestamp of the old log.
    private readonly record struct FileIdentity(uint Volume, uint IndexHigh, uint IndexLow, DateTime FallbackCreatedAt);

    private static FileIdentity ReadIdentity(SafeFileHandle handle) =>
        OperatingSystem.IsWindows() && GetFileInformationByHandle(handle, out var info) &&
        (info.FileIndexHigh != 0 || info.FileIndexLow != 0)
            ? new FileIdentity(info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow, default)
            : new FileIdentity(0, 0, 0, File.GetCreationTimeUtc(handle));

    [StructLayout(LayoutKind.Sequential)]
    private struct FileHandleInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileHandleInfo info);

    private async Task ReportHealthAsync(bool isHealthy)
    {
        if (_lastReportedHealth == isHealthy) return;
        _lastReportedHealth = isHealthy;
        if (_onHealthChanged is not null) await _onHealthChanged(isHealthy);
    }

    public async ValueTask DisposeAsync()
    {
        if (_cancellation is null) return;
        await _cancellation.CancelAsync();
        if (_monitorTask is not null)
        {
            try { await _monitorTask; }
            catch (OperationCanceledException) { }
        }
        _cancellation.Dispose();
        _cancellation = null;
        _monitorTask = null;
    }
}
