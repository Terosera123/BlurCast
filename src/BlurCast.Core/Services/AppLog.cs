using System.Text;
using BlurCast.Core.Models;

namespace BlurCast.Core.Services;

public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Message)
{
    public string Format() => $"{Timestamp:HH:mm:ss.fff} [{Level.ToString().ToUpperInvariant()}] {Message}";
}

/// <summary>
/// Local-only diagnostic log. No screen data is ever written; only lifecycle and error metadata.
/// </summary>
public static class AppLog
{
    private static readonly object Sync = new();
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlurCast", "logs");
    private static StreamWriter? _writer;
    private static string? _currentFile;
    private static bool _initialized;

    public static event Action<LogEntry>? EntryAdded;

    public static string DirectoryPath => LogDirectory;

    public static void Initialize()
    {
        lock (Sync)
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                System.IO.Directory.CreateDirectory(LogDirectory);
                var file = Path.Combine(LogDirectory, $"blurcast-{DateTime.Now:yyyyMMdd}.log");
                _currentFile = file;
                RotateIfNeeded(file);
                _writer = new StreamWriter(new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
                {
                    AutoFlush = true
                };
                Write(LogLevel.Info, "BlurCast log started.");
            }
            catch
            {
                // Logging must never take the application down.
                _writer = null;
            }
        }
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message);
    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Warn(string message) => Write(LogLevel.Warn, message);

    public static void Error(string message, Exception? exception = null)
    {
        var text = exception is null ? message : $"{message} :: {exception.GetType().Name}: {exception.Message}";
        Write(LogLevel.Error, text);
        if (exception is not null)
        {
            try { Write(LogLevel.Debug, exception.ToString()); } catch { /* ignore */ }
        }
    }

    public static IReadOnlyList<LogEntry> ReadRecent(int maxLines = 200)
    {
        try
        {
            var file = _currentFile;
            if (file is null || !File.Exists(file)) return Array.Empty<LogEntry>();
            var lines = File.ReadAllLines(file);
            return lines.TakeLast(Math.Clamp(maxLines, 1, 2000))
                .Select(line => new LogEntry(DateTimeOffset.Now, LogLevel.Debug, line))
                .ToArray();
        }
        catch
        {
            return Array.Empty<LogEntry>();
        }
    }

    private static void Write(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, level, message);
        lock (Sync)
        {
            try { _writer?.WriteLine(entry.Format()); } catch { /* ignore */ }
        }
        try { EntryAdded?.Invoke(entry); } catch { /* observer errors must not break logging */ }
    }

    private static void RotateIfNeeded(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length < 2 * 1024 * 1024) return;
            var old = file + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(file, old);
        }
        catch
        {
            // not fatal
        }
    }
}
