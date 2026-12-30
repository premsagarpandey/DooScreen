using System.Collections.Concurrent;

namespace DooScreen.Core.Services;

public enum LogLevel { Debug, Info, Warning, Error }

public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Category, string Message)
{
    public string Formatted => $"{Timestamp:HH:mm:ss.fff} [{Level,-7}] [{Category}] {Message}";
}

/// <summary>
/// Strictly offline local logger (in-memory ring buffer + optional rotating local log file).
/// Never logs frame pixels, screenshots, keystrokes, or unmasked USB serials.
/// </summary>
public sealed class OfflineLogger : IDisposable
{
    private readonly ConcurrentQueue<LogEntry> _recent = new();
    private readonly object _fileLock = new();
    private readonly string _logFilePath;
    private readonly int _maxMemoryEntries;
    private const long MaxLogFileBytes = 2 * 1024 * 1024;
    private bool _disposed;

    public event Action<LogEntry>? EntryWritten;

    public string LogDirectory { get; }

    public OfflineLogger(string? logDirectory = null, int maxMemoryEntries = 300)
    {
        _maxMemoryEntries = maxMemoryEntries;
        LogDirectory = logDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DooScreen", "logs");
        Directory.CreateDirectory(LogDirectory);
        _logFilePath = Path.Combine(LogDirectory, "dooscreen-host.log");
    }

    public IReadOnlyList<LogEntry> GetRecentEntries() => _recent.ToArray();

    public void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
    public void Info(string category, string message) => Write(LogLevel.Info, category, message);
    public void Warning(string category, string message) => Write(LogLevel.Warning, category, message);
    public void Error(string category, string message, Exception? ex = null) =>
        Write(LogLevel.Error, category, ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private void Write(LogLevel level, string category, string message)
    {
        if (_disposed) return;

        var entry = new LogEntry(DateTimeOffset.Now, level, category, message);
        _recent.Enqueue(entry);
        while (_recent.Count > _maxMemoryEntries && _recent.TryDequeue(out _)) { }

        try
        {
            lock (_fileLock)
            {
                if (File.Exists(_logFilePath) && new FileInfo(_logFilePath).Length > MaxLogFileBytes)
                {
                    var backup = _logFilePath + ".old";
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(_logFilePath, backup);
                }
                File.AppendAllText(_logFilePath, entry.Formatted + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never crash the host pipeline.
        }

        EntryWritten?.Invoke(entry);
    }

    public void Dispose() => _disposed = true;
}
