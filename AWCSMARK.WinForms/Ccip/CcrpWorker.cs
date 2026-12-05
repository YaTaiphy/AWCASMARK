using System;
using System.Threading;

namespace AWCSMARK.Ccip;

/// <summary>
/// CCRP 求解线程：UI 线程只投递「最新请求」，线程算完发布不可变快照。
/// 请求堆积时旧请求被直接丢弃（最新胜出），不做队列。
/// Dispose 会显式停止并 Join，句柄随线程一起释放。
/// </summary>
public sealed class CcrpWorker : IDisposable
{
    private readonly object _sync = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;

    private CcrpInput _pending;
    private CcrpSolution _latest = new CcrpSolution { Reason = "等待目标" };
    private CcrpTable _table;
    private volatile bool _stopping;
    private bool _disposed;

    public CcrpWorker()
    {
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "AWCSMARK-CCRP",
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
    }

    public CcrpSolution Latest => Volatile.Read(ref _latest);

    public bool IsRunning => _thread.IsAlive;

    /// <summary>投递一次求解请求（覆盖未处理的旧请求）。</summary>
    public void Request(CcrpInput input)
    {
        if (_disposed || _stopping || input == null) return;
        lock (_sync) { _pending = input; }
        try { _signal.Set(); } catch (ObjectDisposedException) { }
    }

    private void Loop()
    {
        while (!_stopping)
        {
            try { _signal.WaitOne(200); }
            catch (ObjectDisposedException) { break; }
            if (_stopping) break;

            CcrpInput input;
            lock (_sync) { input = _pending; _pending = null; }
            if (input == null) continue;

            CcrpSolution solution;
            try
            {
                double height = input.State.Msl ?? input.State.Pos.Y;
                double speed = input.State.Speed;
                double heading = Math.Atan2(input.TargetZ - input.State.Pos.Z,
                                            input.TargetX - input.State.Pos.X);
                if (_table == null || !_table.IsValid ||
                    Math.Abs(_table.KeyHeightM - height) > 3.0 ||
                    Math.Abs(_table.KeySpeedMps - speed) > 2.0 ||
                    Math.Abs(WrapRad(_table.KeyHeadingRad - heading)) > 1.0 * Math.PI / 180.0)
                {
                    _table = CcrpSolver.BuildTable(input, heading);
                }
                input.Table = _table;
                solution = CcrpSolver.Solve(input);
            }
            catch (Exception ex)
            {
                solution = new CcrpSolution { Reason = "求解异常: " + ex.Message, StampMs = Environment.TickCount64 };
            }

            Volatile.Write(ref _latest, solution);

            // 限速 ≈25 Hz，避免占满一个核
            try { Thread.Sleep(40); } catch (ThreadInterruptedException) { break; }
        }
    }

    private static double WrapRad(double v)
    {
        while (v > Math.PI) v -= 2.0 * Math.PI;
        while (v < -Math.PI) v += 2.0 * Math.PI;
        return v;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;
        try { _signal.Set(); } catch (ObjectDisposedException) { }
        try
        {
            if (_thread.IsAlive) _thread.Join(1500);
        }
        catch (Exception)
        {
            // Join 失败也不能让退出流程挂死
        }
        _signal.Dispose();
    }
}

/// <summary>给页面显示的 CCRP 状态（值拷贝，跨线程安全）。</summary>
public sealed class CcrpStatus
{
    public bool Active;
    public bool Valid;
    public bool Preview;
    public bool Aligned;
    public bool CanRelease;
    public string Reason = "";
    public string Reference = "nose";

    public double PitchDeg;
    public double CurrentPitchDeg;
    public double CrossTrackM;
    public double RangeM;
    public double EnvLoM;
    public double EnvHiM;
    public double LeadS;
    public double Tof;

    /// <summary>朝向与目标方位的偏差（度）。</summary>
    public double HeadingErrorDeg;
    /// <summary>投放质量 0~100。</summary>
    public double QualityPct;
    /// <summary>还能保持可释放的大致秒数。</summary>
    public double WindowS;
    /// <summary>保持当前姿态/速度的投放倒数（秒，0=现在，NaN=未知）。</summary>
    public double CountdownS = double.NaN;
    /// <summary>还有多少秒进入包线（已在包线内 = 0）。</summary>
    public double EnvEntryS = double.NaN;

    /// <summary>目标海拔 / 本机海拔（诊断用：目标在头顶上方时会一直无解）。</summary>
    public double TargetAltM;
    public double OwnAltM;

    public double OptimalPitchDeg = double.NaN;
    public double OptimalRangeM = double.NaN;
}
