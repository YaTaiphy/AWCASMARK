using AWCSMARK.Core;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace AWCSMARK.Dcs;

/// <summary>
/// 把 HookLogReader 挂到 WinForms 定时器上，供主线程直接使用
/// （对应 Python hook_source.py 的 HookSource）。
///
/// 读的是几 KB 的增量文件，单次 &lt; 0.1 ms，不需要独立线程。
/// </summary>
public sealed class HookSource : IDisposable
{
    private readonly string _path;
    private readonly int _ttl;
    private readonly int _heartbeatTimeout;
    private readonly WinFormsTimer _timer;

    private HookLogReader _reader;
    private bool _alive;
    private bool _everAlive;
    private bool _stalledNotified;
    private double _startedAt;
    private double? _fov;

    /// <summary>一条新的 DCS 消息（心跳/截断不会触发）。</summary>
    public event EventHandler<DcsMessage> MessageReceived;

    /// <summary>实时 FOV 变化（度）；null 表示超时失效，调用方应退回手填值。</summary>
    public event EventHandler<double?> FovChanged;

    /// <summary>存活状态变化。</summary>
    public event EventHandler<bool> AliveChanged;

    /// <summary>启动后一直没收到心跳（只发一次）。</summary>
    public event EventHandler Stalled;

    public HookSource(string path = null, int ttl = 120, int heartbeatTimeout = 15)
    {
        _path = string.IsNullOrEmpty(path) ? HookLogReader.DefaultLogPath() : path;
        _ttl = ttl;
        _heartbeatTimeout = heartbeatTimeout;
        _reader = new HookLogReader(_path, _ttl);

        _timer = new WinFormsTimer { Interval = Constants.HookPollMs };
        _timer.Tick += OnTimerTick;
    }

    public bool Alive => _alive;

    /// <summary>轮询是否在跑（投弹页切换时要靠它判断要不要重新拉起）。</summary>
    public bool Running => _timer.Enabled;

    public string Path => _path;

    /// <summary>当前使用的读取器（供测试/诊断查看 offset）。</summary>
    public HookLogReader Reader => _reader;

    // ---- 生命周期 --------------------------------------------------------

    /// <summary>
    /// 启动轮询。resume=true 时保留读取位置（停止→再开始，不重复回填旧消息）；
    /// resume=false 时新建 reader（应用首次启动 / 需要回填最近 120 s）。
    /// </summary>
    public void Start(bool resume = false)
    {
        if (!resume) _reader = new HookLogReader(_path, _ttl);
        _alive = false;
        _everAlive = false;
        _stalledNotified = false;
        _fov = null;
        _startedAt = NowSeconds();
        _timer.Start();
        Log.Info($"钩子消息源启动: {_path}");
    }

    public void Stop()
    {
        _timer.Stop();
        Log.Info("钩子消息源停止");
    }

    /// <summary>任务重启时清空 offset（日志可能已被钩子截断）。</summary>
    public void Restart()
    {
        _reader.Reset();
    }

    // ---- 轮询 ------------------------------------------------------------

    private void OnTimerTick(object sender, EventArgs e)
    {
        List<DcsMessage> messages;
        try
        {
            messages = _reader.Poll();
        }
        catch (Exception ex)                       // 读取错误不应影响主流程
        {
            Log.Warn($"钩子消息读取异常: {ex.Message}");
            return;
        }

        foreach (DcsMessage msg in messages)
        {
            MessageReceived?.Invoke(this, msg);
        }

        // 实时 FOV：钩子每 ~5 s 重发一次，15 s 内算新鲜。
        // 必须「每个 tick 都送一次」：CcipRuntime 收到才刷新自己的时间戳，
        // 只在值变化时送的话，FOV 长期不变时会被判过期、静默退回手填。
        double? fov = _reader.TryGetFov(15.0, out double liveFov) ? liveFov : (double?)null;
        if (fov.HasValue)
        {
            _fov = fov;
            FovChanged?.Invoke(this, fov);
        }
        else if (_fov.HasValue)
        {
            _fov = null;
            FovChanged?.Invoke(this, null);
        }

        bool alive = _reader.IsAlive(_heartbeatTimeout);
        if (alive) _everAlive = true;
        if (alive != _alive)
        {
            _alive = alive;
            AliveChanged?.Invoke(this, alive);
            Log.Info($"钩子心跳: {(alive ? "在线" : "失联")}");
        }

        // 启动后一直没收到心跳：提示一次（钩子没装 / DCS 没重启 / 路径不可写）
        if (!_everAlive && !_stalledNotified && NowSeconds() - _startedAt > _heartbeatTimeout)
        {
            _stalledNotified = true;
            Log.Warn($"超过 {_heartbeatTimeout} 秒未收到钩子心跳：{_path}");
            Stalled?.Invoke(this, EventArgs.Empty);
        }
    }

    private static double NowSeconds() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    public void Dispose()
    {
        _timer.Tick -= OnTimerTick;
        _timer.Dispose();
    }
}
