using System.Text;

namespace OpenHC.Desktop;

/// <summary>文件日志 + 界面日志。协议线程会调用，内部加锁。</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static string? _file;

    public static string? FilePath => _file;

    public static void Init()
    {
        lock (Gate)
        {
            if (_writer != null) return;
            try
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                _file = Path.Combine(AppPaths.LogDir, $"openhc-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                _writer = new StreamWriter(
                    new FileStream(_file, FileMode.Append, FileAccess.Write, FileShare.Read),
                    new UTF8Encoding(false))
                {
                    AutoFlush = true,
                };
            }
            catch
            {
                _writer = null;
            }
        }
    }

    public static void Info(string message) => Write("I", message);

    public static void Warn(string message) => Write("W", message);

    public static void Error(string message) => Write("E", message);

    public static void Error(string message, Exception e) => Write("E", $"{message}: {e.GetType().Name}: {e.Message}");

    private static void Write(string level, string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {level} {message}";
        lock (Gate)
        {
            try
            {
                _writer?.WriteLine(line);
            }
            catch
            {
            }
        }
        LogLine?.Invoke(line);
    }

    /// <summary>界面订阅；在调用线程上触发。</summary>
    public static event Action<string>? LogLine;
}
