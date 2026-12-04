using System.Text;
using AWCSMARK.Core;

namespace AWCSMARK.Dcs;

/// <summary>
/// 钩子日志的增量读取（对应 Python hook_source.py 的 HookLogReader，纯逻辑、不依赖 UI）。
///
/// 设计要点：
///   * 只读新增字节：内部维护 _offset，永不复读整文件；
///   * 截断安全：文件变短（新任务/超限重写）时自动从头再来；
///   * 半行安全：只处理以换行结尾的完整行，残余留在缓冲区；
///   * 时间窗：启动时最多回填 256 KB，运行中丢弃过期消息；
///   * 去重：同一 kind+text 在 2 s 内只交付一次。
/// </summary>
public sealed class HookLogReader
{
    public const int MaxChunk = 64 * 1024;
    public const int BackfillBytes = 256 * 1024;
    public const double DedupeWindow = 2.0;

    private readonly string _path;
    private readonly int _ttl;
    private readonly int _backfillBytes;
    private readonly Func<double> _clock;

    private readonly List<byte> _buffer = new();
    private readonly Dictionary<(string Kind, string Text), double> _seen = new();

    private long _offset;
    private bool _primed;
    private double _lastBeat;
    private double? _lastFov;
    private double _lastFovAt;
    private byte[] _head = Array.Empty<byte>();

    public HookLogReader(string path, int ttl = 120, int backfillBytes = BackfillBytes,
        Func<double> clock = null)
    {
        _path = path ?? DefaultLogPath();
        _ttl = ttl;
        _backfillBytes = backfillBytes;
        _clock = clock ?? NowSeconds;
    }

    public string Path => _path;
    public int Ttl => _ttl;

    /// <summary>最近一次心跳的 epoch 秒（没有心跳时为 0）。</summary>
    public double LastHeartbeat => _lastBeat;

    /// <summary>最近一次收到的实时 FOV（度）；没有时为 null。</summary>
    public double? LastFov => _lastFov;

    /// <summary>取最近 maxAgeSeconds 秒内的实时 FOV；没收到或已过期返回 false。</summary>
    public bool TryGetFov(double maxAgeSeconds, out double fov)
    {
        fov = _lastFov ?? 0.0;
        if (!_lastFov.HasValue) return false;
        return _clock() - _lastFovAt <= maxAgeSeconds;
    }

    /// <summary>当前读取位置（字节）。</summary>
    public long Offset => _offset;

    /// <summary>%LOCALAPPDATA%\AWACSMARK\messages.log（与 Saved Games 位置无关）。</summary>
    public static string DefaultLogPath()
    {
        string baseDir = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(baseDir))
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return System.IO.Path.Combine(baseDir, "AWACSMARK", "messages.log");
    }

    private static double NowSeconds() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    // ---- 生命周期 --------------------------------------------------------

    /// <summary>重新开始（新任务 / 重新开始任务）。</summary>
    public void Reset()
    {
        _offset = 0;
        _buffer.Clear();
        _primed = false;
        _head = Array.Empty<byte>();
        _lastBeat = 0.0;
        _lastFov = null;
        _lastFovAt = 0.0;
        _seen.Clear();
    }

    /// <summary>首次读取前的定位：回填最近 backfillBytes 字节，并记住文件头。</summary>
    public void Prime()
    {
        long size;
        try
        {
            size = new FileInfo(_path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            size = 0;
        }

        _offset = _backfillBytes != 0 ? Math.Max(0, size - _backfillBytes) : size;
        _primed = true;
        _head = ReadHead();
    }

    /// <summary>文件前 64 字节，用来识别"被重写"（换图时钩子会截断重写）。</summary>
    private byte[] ReadHead()
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[64];
            int read = stream.Read(head, 0, head.Length);
            if (read == head.Length) return head;
            if (read <= 0) return Array.Empty<byte>();
            var truncated = new byte[read];
            Array.Copy(head, truncated, read);
            return truncated;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<byte>();
        }
    }

    // ---- 读取 ------------------------------------------------------------

    /// <summary>读取并返回本次新增的完整消息（不含心跳/截断记录）。</summary>
    public List<DcsMessage> Poll()
    {
        var messages = new List<DcsMessage>();

        long size;
        try
        {
            size = new FileInfo(_path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return messages;
        }

        if (!_primed) Prime();

        byte[] chunk;
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            byte[] head = new byte[64];
            int headLength = stream.Read(head, 0, head.Length);
            if (headLength != head.Length)
            {
                var truncated = new byte[headLength < 0 ? 0 : headLength];
                if (truncated.Length > 0) Array.Copy(head, truncated, truncated.Length);
                head = truncated;
            }

            // 文件头变了 = 被截断重写过（比"文件变小"更可靠：
            // 新任务在 200 ms 内可能就长回旧 offset 之上）
            bool headChanged = _head.Length > 0
                && (head.Length < _head.Length
                    || !head.AsSpan(0, _head.Length).SequenceEqual(_head));
            if (headChanged)
            {
                Log.Info($"钩子日志被重写，从头读取: {_path}");
                _offset = 0;
                _buffer.Clear();
                _seen.Clear();
            }
            _head = head;

            if (size < _offset)          // 兜底：变小但没变头
            {
                Log.Info($"钩子日志被截断，从头读取: {_path}");
                _offset = 0;
                _buffer.Clear();
                _seen.Clear();
            }

            if (size == _offset) return messages;

            stream.Seek(_offset, SeekOrigin.Begin);
            int toRead = (int)Math.Min(size - _offset, MaxChunk);
            chunk = new byte[toRead];
            int total = 0;
            while (total < toRead)
            {
                int read = stream.Read(chunk, total, toRead - total);
                if (read <= 0) break;
                total += read;
            }
            if (total != toRead)
            {
                var truncated = new byte[total];
                Array.Copy(chunk, truncated, total);
                chunk = truncated;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"读取钩子日志失败: {ex.Message}");
            return messages;
        }

        _offset += chunk.Length;
        _buffer.AddRange(chunk);

        while (true)
        {
            int newline = _buffer.IndexOf((byte)'\n');
            if (newline < 0) break;

            byte[] lineBytes = _buffer.GetRange(0, newline).ToArray();
            _buffer.RemoveRange(0, newline + 1);
            // Python 用 errors="replace" 解码，.NET 的 UTF8 解码默认也是替换语义
            Consume(Encoding.UTF8.GetString(lineBytes), messages);
        }

        return messages;
    }

    private void Consume(string line, List<DcsMessage> output)
    {
        // 防御：写入端若带 BOM（某些编辑器/脚本），首行会变成 "\uFEFFH" 而丢掉心跳
        if (line.Length > 0 && line[0] == '\uFEFF') line = line.Substring(1);

        HookRecord record = Protocol.ParseLine(line);
        if (record == null) return;

        double now = _clock();

        if (record is FovSample fov)
        {
            // 只认 10°~170°（与 Lua 侧一致）；时间用读端时钟，避免两侧时钟漂移
            if (fov.Fov >= 10.0 && fov.Fov <= 170.0)
            {
                _lastFov = fov.Fov;
                _lastFovAt = now;
            }
            return;
        }

        if (record is Heartbeat heartbeat)
        {
            _lastBeat = Math.Max(_lastBeat, (double)heartbeat.Ts);
            return;
        }

        if (record is Rotation)
        {
            _seen.Clear();
            return;
        }

        if (record is not DcsMessage message) return;

        // 时间窗：只保留最近 ttl 秒
        if (record.Ts != 0 && now - record.Ts > _ttl) return;

        // 去重：同一文本 2 s 内只交付一次（防 onShowMessage/onTriggerMessage 双触发）
        var key = (message.Kind, message.Text);
        if (_seen.TryGetValue(key, out double last) && now - last < DedupeWindow) return;
        _seen[key] = now;

        // 清理过期的去重记录，避免字典无限增长
        if (_seen.Count > 200)
        {
            double cutoff = now - DedupeWindow * 5;
            var stale = new List<(string Kind, string Text)>();
            foreach (KeyValuePair<(string Kind, string Text), double> kv in _seen)
            {
                if (kv.Value < cutoff) stale.Add(kv.Key);
            }
            foreach (var staleKey in stale) _seen.Remove(staleKey);
        }

        output.Add(message);
    }

    // ---- 存活判定 --------------------------------------------------------

    public bool IsAlive(int timeout = 15)
    {
        if (_lastBeat == 0.0) return false;
        return _clock() - _lastBeat <= Math.Max(1, timeout);
    }
}
