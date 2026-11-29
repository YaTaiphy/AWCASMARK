using System.Text;

namespace AWCSMARK.Core;

/// <summary>极简日志（对应 Python 版 log.py）：控制台 + logs/app.log，单文件 1MB，保留 3 个备份。</summary>
public static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private const int BackupCount = 3;

    private static readonly object Sync = new();
    private static string _logFile;
    private static bool _initialized;

    public static string LogDirectory { get; private set; }

    public static void Init(string baseDirectory = null)
    {
        baseDirectory ??= AppContext.BaseDirectory;
        LogDirectory = Path.Combine(baseDirectory, "logs");
        _logFile = Path.Combine(LogDirectory, "app.log");
        try
        {
            Directory.CreateDirectory(LogDirectory);
        }
        catch (Exception)
        {
            // 目录不可写时只输出到 Debug，不影响主流程
            LogDirectory = null;
            _logFile = null;
        }
        _initialized = true;
    }

    public static void Debug(string message) => Write("DEBUG", message);
    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    public static void Error(string message, Exception ex) =>
        Write("ERROR", $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        if (!_initialized) Init();

        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level,-7}] {message}";
        lock (Sync)
        {
            System.Diagnostics.Debug.WriteLine(line);
            if (_logFile == null) return;
            try
            {
                var info = new FileInfo(_logFile);
                if (info.Exists && info.Length > MaxBytes) Rotate();
                File.AppendAllText(_logFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception)
            {
                // 写日志失败不影响业务
            }
        }
    }

    private static void Rotate()
    {
        try
        {
            for (int i = BackupCount - 1; i >= 1; i--)
            {
                string from = _logFile + "." + i;
                string to = _logFile + "." + (i + 1);
                if (File.Exists(from)) File.Move(from, to, overwrite: true);
            }
            File.Move(_logFile, _logFile + ".1", overwrite: true);
        }
        catch (Exception)
        {
            // 忽略轮转失败
        }
    }
}
