using AWCSMARK.Core;

namespace AWCSMARK.Net;

/// <summary>
/// 队友同步工作器（对应 Python 版 worker/team_worker.py）。
/// 每轮在后台线程执行：上报本机位置 → 取回队友列表 → 通过事件回 UI 线程。
/// 连续失败后退避：连续失败 3 次后跳过 <c>5 * (fail - 2)</c> 个周期，最多 15 个。
/// </summary>
public sealed class TeamWorker
{
    /// <summary>连续失败后跳过的周期数（约 20s @ 4s 间隔）。对应 _BACKOFF_CYCLES。</summary>
    private const int BackoffCycles = 5;

    /// <summary>最大跳过周期数。对应 _MAX_SKIP。</summary>
    private const int MaxSkip = 15;

    private readonly AppConfig _config;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>构造时（UI 线程）捕获的同步上下文；为空时在 Run() 里补捕。</summary>
    private SynchronizationContext _sync;

    private OwnShipData _plane;
    private string _serverIp;
    private int _serverPort;
    private int _failCount;
    private int _skipRemaining;
    private volatile bool _stopFlag;
    private volatile bool _running;

    public TeamWorker(AppConfig config)
    {
        _config = config ?? AppConfig.Instance;
        _sync = SynchronizationContext.Current;
        _plane = new OwnShipData();
        _serverIp = _config.ServerIp;
        _serverPort = _config.ServerPort;
    }

    /// <summary>队友列表；失败时传 null（对应 data_received）。在 UI 线程触发。</summary>
    public event EventHandler<List<TeamMember>> DataReceived;

    /// <summary>本轮结束（含退避/提前返回），供主线程清“忙”标志。在 UI 线程触发。</summary>
    public event EventHandler Finished;

    /// <summary>是否正在执行一轮同步（对应 _running）。</summary>
    public bool Running => _running;

    /// <summary>设置本轮参数（由主线程在定时器回调中调用）。对应 configure。</summary>
    public void Configure(OwnShipData plane)
    {
        lock (_stateLock)
        {
            _plane = plane?.Clone() ?? new OwnShipData();
            _serverIp = _config.ServerIp;
            _serverPort = _config.ServerPort;
        }
    }

    /// <summary>
    /// 执行一轮同步。非阻塞：内部 Task.Run，结果通过 <see cref="_sync"/> 回到 UI 线程。
    /// 对应 QThread 里排队调用的 run()（多轮之间串行，不并发）。
    /// </summary>
    public void Run()
    {
        if (_sync == null)
        {
            // MainForm 构造早期 Current 可能还是 null；在定时器回调（UI 线程）里补捕。
            SynchronizationContext current = SynchronizationContext.Current;
            if (current != null) _sync = current;
        }

        _ = Task.Run(RunOnceAsync);
    }

    private async Task RunOnceAsync()
    {
        // 与 Python 的 QThread 事件队列一致：同一时刻只跑一轮，后来的排队等前一轮结束。
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 停止后队列里残留的调用直接丢弃
            if (_stopFlag)
                return;

            // 退避期间直接跳过
            int skip;
            lock (_stateLock) skip = _skipRemaining;
            if (skip > 0)
            {
                lock (_stateLock) _skipRemaining = skip - 1;
                Log.Debug($"Team 同步退避中… 剩余跳过 {skip - 1} 次");
                return;
            }

            // 本地拷贝，避免与主线程 Configure() 竞争
            OwnShipData plane;
            string serverIp;
            int serverPort;
            lock (_stateLock)
            {
                plane = _plane?.Clone() ?? new OwnShipData();
                serverIp = _serverIp;
                serverPort = _serverPort;
            }

            _running = true;
            try
            {
                (int status, List<TeamMember> team) =
                    HttpTeamClient.SyncTeamData(plane, serverIp, serverPort, _config);

                if (status == 200)
                {
                    lock (_stateLock)
                    {
                        _failCount = 0;
                        _skipRemaining = 0;
                    }

                    RaiseData(team);
                }
                else
                {
                    int fail;
                    int backoff = 0;
                    lock (_stateLock)
                    {
                        _failCount += 1;
                        fail = _failCount;
                        if (fail >= 3)
                        {
                            _skipRemaining = Math.Min(BackoffCycles * (fail - 2), MaxSkip);
                            backoff = _skipRemaining;
                        }
                    }

                    if (fail >= 3)
                        Log.Debug($"Team 同步连续失败 {fail} 次，退避 {backoff} 个周期");

                    RaiseData(null);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Team Worker 执行错误", ex);
                lock (_stateLock) _failCount += 1;
                RaiseData(null);
            }
            finally
            {
                _running = false;
            }
        }
        finally
        {
            _gate.Release();
            RaiseFinished();
        }
    }

    /// <summary>请求停止：置停止旗，后续排队调用会快速返回。对应 stop。</summary>
    public void Stop()
    {
        _running = false;
        _stopFlag = true;
        lock (_stateLock)
        {
            _failCount = 0;
            _skipRemaining = 0;
        }
    }

    /// <summary>重新开始任务前调用，清掉上一次的停止旗。对应 reset。</summary>
    public void Reset() => _stopFlag = false;

    private void RaiseData(List<TeamMember> team) => Post(() => DataReceived?.Invoke(this, team));

    private void RaiseFinished() => Post(() => Finished?.Invoke(this, EventArgs.Empty));

    /// <summary>通过捕获的 SynchronizationContext 把事件送回 UI 线程。</summary>
    private void Post(Action action)
    {
        SynchronizationContext ctx = _sync;
        if (ctx == null)
        {
            // 没有 UI 上下文（例如控制台 / 单元测试）时退化为当前线程直接触发。
            Invoke(action);
            return;
        }

        try
        {
            ctx.Post(_ => Invoke(action), null);
        }
        catch (Exception ex)
        {
            Log.Error("TeamWorker 回到 UI 线程失败", ex);
        }
    }

    private static void Invoke(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Error("TeamWorker 事件处理异常", ex);
        }
    }
}
