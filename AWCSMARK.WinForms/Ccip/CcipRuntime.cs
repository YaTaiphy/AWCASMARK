using System.Globalization;
using AWCSMARK.Core;
using AWCSMARK.Net;

namespace AWCSMARK.Ccip;

/// <summary>CCIP 运行状态（给页面显示）。</summary>
public sealed class CcipStatus
{
    public bool Running;
    public bool HasState;
    public bool OverlayAttached;
    public string Line1 = "";
    public string Line2 = "";
    public bool Warning;
    /// <summary>当前实际用于投影的 FOV（导出值优先，缺失时是手填值）。</summary>
    public double? FovDeg;
    /// <summary>export = 游戏导出值；manual = 手填兜底。</summary>
    public string FovSource = "";
    /// <summary>当前模式；抛投模式下 <see cref="Toss"/> 非空。</summary>
    public CcipMode Mode = CcipMode.Ccip;
    /// <summary>抛投状态（仅抛投模式）。</summary>
    public TossStatus Toss;
}

/// <summary>
/// CCIP 运行时：42700 收帧 → 解算 → 投影 → 叠加层。
/// 只在「投弹」页点「开始」后运行，对应 Python 的 milsight app.py（去掉 vJoy/密位输出）。
/// </summary>
public sealed class CcipRuntime : IDisposable
{
    /// <summary>MilSightExport.lua 的固定端口。</summary>
    public const int Port = 42700;

    /// <summary>帧龄外推上限：超过这个值只按这个值推，避免旧帧被推飞。</summary>
    private const double MaxExtrapolationSeconds = 0.25;

    /// <summary>抛投倒计时的前瞻步长（两次仿真求过零点）。</summary>
    private const double CountdownHorizonSeconds = 0.4;

    /// <summary>抛投状态每几个 16 ms tick 发布一次（≈20 Hz，足够 10 Hz 的界面）。</summary>
    private const int TossPublishEvery = 3;

    /// <summary>拉起窗口缓存有效期 s。</summary>
    private const double TossWindowCacheSeconds = 2.0;

    private readonly AppConfig _config;
    private readonly object _sync = new();

    private UdpListener _listener;
    private System.Windows.Forms.Timer _timer;
    private CcipOverlay _overlay;

    private AircraftState _state;
    private Atmosphere _atmosphere = Atmosphere.Standard;
    private TerrainField _terrain = new();
    private string _aircraft = "";
    private Weapon _weapon;
    private double _fovDeg = 60.0;

    private bool _running;
    private bool _disposed;
    private string _reason = "等待 DCS 数据（UDP 42700）…";
    private string _overlayNote = "";
    private bool _warning;
    private double _liveFov;
    private string _liveFovSource = "manual";
    private bool _liveFovKnown;

    private CcipMode _mode = CcipMode.Ccip;
    private TossSettings _toss;
    private TossStatus _tossStatus;
    private TossWindow _tossWindow;
    private string _tossWindowKey = "";
    private DateTime _tossWindowAt = DateTime.MinValue;
    private AircraftState _prevState;
    private Vec3 _accel;
    private double _pitchRate;
    private int _publishSkip;

    public CcipRuntime(AppConfig config)
    {
        _config = config ?? AppConfig.Instance;
    }

    /// <summary>每次解算后触发（在 UI 线程）。</summary>
    public event EventHandler<CcipStatus> StatusChanged;

    public bool Running => _running;

    /// <summary>叠加层（测试/诊断用；正常由 Start/Stop 管理）。</summary>
    public CcipOverlay Overlay => _overlay;

    /// <summary>开始：开 42700 监听、建叠加层、起 60 Hz 定时器。</summary>
    private FuzeSettings _fuze = new FuzeSettings();

    public void Start(Weapon weapon, double fovDeg, FuzeSettings fuze = null,
                      CcipMode mode = CcipMode.Ccip, TossSettings toss = null)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(CcipRuntime));
        if (_running) return;

        _weapon = weapon;
        _fovDeg = ClampFov(fovDeg);
        _fuze = fuze ?? new FuzeSettings();
        _mode = mode;
        _toss = toss?.Clone();
        _state = null;
        _terrain = new TerrainField();
        _aircraft = "";
        _reason = "等待 DCS 数据（UDP 42700）…";
        _warning = false;
        _tossStatus = null;
        _tossWindow = null;
        _tossWindowKey = "";
        _tossWindowAt = DateTime.MinValue;
        _prevState = null;
        _accel = Vec3.Zero;
        _pitchRate = 0.0;
        _publishSkip = 0;

        if (_mode == CcipMode.Ccip)
        {
            _overlay = new CcipOverlay();
            try
            {
                _overlay.FollowDcs(force: true);
                // 点「开始」会让焦点落回本程序；DCS 在后台会把帧率压到 30 fps，
                // 所以这里立刻把前台还给游戏，并记一条诊断。
                _overlay.FocusDcs();
                Log.Info("CCIP 叠加层已就绪：前台是 DCS = " + _overlay.IsForegroundDcs);
            }
            catch (Exception ex) { Log.Warn("CCIP 叠加层跟随失败: " + ex.Message); }
        }
        else
        {
            // 抛投不需要叠加层（目标在几公里外，准星没有意义），但仍把前台还给 DCS。
            try { CcipOverlay.FocusDcsWindow(); } catch (Exception) { }
        }

        _listener = new UdpListener(Port);
        _listener.MessageReceived += OnMessage;
        try
        {
            _listener.Start();
        }
        catch (Exception ex)
        {
            Log.Error("CCIP UDP 监听启动失败", ex);
            _reason = "UDP 42700 启动失败：" + ex.Message;
            _warning = true;
        }

        _timer = new System.Windows.Forms.Timer { Interval = 16 };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        _running = true;
        Log.Info(_mode == CcipMode.Toss
            ? string.Format(CultureInfo.InvariantCulture,
                "抛投开始：武器 {0}，θ {1:F0}°，目标 ({2:F0}, {3:F0}) @ {4:F0} m",
                weapon?.Key, _toss?.AngleDeg ?? 0.0, _toss?.TargetX ?? 0.0, _toss?.TargetZ ?? 0.0,
                _toss?.TargetAltitudeM ?? 0.0)
            : string.Format(CultureInfo.InvariantCulture, "CCIP 开始：武器 {0}，FOV {1:F0}°", weapon?.Key, _fovDeg));
        Publish();
    }

    /// <summary>停止：关定时器、监听、叠加层。</summary>
    public void Stop()
    {
        if (!_running && _listener == null && _overlay == null) return;
        _running = false;
        _tossStatus = null;
        _tossWindow = null;
        _tossWindowKey = "";
        _prevState = null;

        if (_timer != null)
        {
            _timer.Stop();
            _timer.Dispose();
            _timer = null;
        }

        if (_listener != null)
        {
            _listener.MessageReceived -= OnMessage;
            try { _listener.Dispose(); } catch (Exception) { }
            _listener = null;
        }

        if (_overlay != null)
        {
            try { _overlay.Close(); } catch (Exception) { }
            try { _overlay.Dispose(); } catch (Exception) { }
            _overlay = null;
        }

        lock (_sync) _state = null;
        Log.Info("CCIP 停止");
        Publish();
    }

    public void SetWeapon(Weapon weapon)
    {
        _weapon = weapon;
    }

    public void SetFov(double fovDeg)
    {
        _fovDeg = ClampFov(fovDeg);
    }

    private static double ClampFov(double fovDeg)
    {
        if (double.IsNaN(fovDeg) || fovDeg < 10.0) return 60.0;
        if (fovDeg > 170.0) return 170.0;
        return fovDeg;
    }

    // =========================================================================
    // 收帧（UDP 后台线程）
    // =========================================================================

    private void OnMessage(object sender, string line)
    {
        if (!_running) return;
        try
        {
            object parsed = CcipProtocol.ParseLine(line, _aircraft);
            if (parsed == null) return;

            lock (_sync)
            {
                switch (parsed)
                {
                    case CcipProtocol.StateFrame frame when frame.State != null:
                        _state = frame.State;
                        _aircraft = frame.State.Aircraft ?? _aircraft;
                        // 本机脚下地面高度作为「平地」兜底（对应 app.py:155-160）
                        if (frame.State.Ground.HasValue) _terrain.UpdateFlat(frame.State.Ground);
                        break;
                    case TerrainStrip strip:
                        _terrain.UpdateStrip(strip.Samples, strip.Seq);
                        break;
                    case CcipProtocol.AtmosphereFrame air:
                        _atmosphere = air.Build();
                        break;
                    case CcipProtocol.AircraftChange change:
                        _aircraft = change.Name;
                        break;
                    case CcipProtocol.Hello hello:
                        Log.Info($"CCIP 导出脚本 {hello.ScriptVersion} / DCS {hello.DcsVersion} / {hello.Flags}");
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("CCIP 帧解析失败: " + ex.Message);
        }
    }

    // =========================================================================
    // 解算 + 绘制（UI 线程）
    // =========================================================================

    private void Tick()
    {
        if (!_running) return;

        try
        {
            TickCore();
        }
        catch (Exception ex)
        {
            Log.Error("CCIP 解算异常", ex);
            _reason = "解算异常：" + ex.Message;
        }

        Publish();
    }

    private void TickCore()
    {
        AircraftState state;
        TerrainField terrain;
        lock (_sync)
        {
            state = _state;
            terrain = _terrain;
        }

        if (_mode == CcipMode.Toss)
        {
            TickToss(state);
            return;
        }

        bool attached = _overlay != null && _overlay.FollowDcs();

        // 帧龄外推：导出 + 定时器合起来有 10~30 ms 延迟，用速度把位置和机载相机往前推。
        // 只推位置，不改姿态/速度；超过 250 ms 的旧帧只按 250 ms 推，避免过度外推。
        AircraftState solveState = state;
        if (state != null)
        {
            double age = Math.Min(state.AgeSeconds, MaxExtrapolationSeconds);
            if (age > 0.001) solveState = state.Extrapolate(age);
        }

        // 相机 + 当前 FOV：用外推后的状态，页面上的「当前 FOV」实时跟着视角变
        CcipCamera camera = solveState != null ? CcipCamera.FromState(solveState, _fovDeg) : null;
        if (camera != null && (camera.Source == "export" || camera.Source == "manual"))
        {
            _liveFov = camera.FovDeg;
            _liveFovSource = camera.Source;
            _liveFovKnown = true;
        }
        else
        {
            _liveFov = _fovDeg;
            _liveFovSource = "manual";
            _liveFovKnown = false;
        }

        if (state == null)
        {
            _reason = "等待 DCS 数据（UDP 42700）…";
            _overlayNote = attached ? "叠加层已贴住 DCS" : "未找到 DCS 窗口";
            _overlay?.UpdatePipper(null, null, "");
            return;
        }

        if (state.AgeSeconds > 1.0)
        {
            _reason = $"DCS 数据中断（{state.AgeSeconds:F1} s 未更新）";
            _overlayNote = "叠加层待命";
            _overlay?.UpdatePipper(null, null, "");
            return;
        }

        CcipSolution solution = CcipSolver.Solve(solveState, _weapon, terrain, atmosphere: _atmosphere, fuze: _fuze);
        _warning = solution != null && !solution.Valid;

        if (solution == null || !solution.Valid)
        {
            _reason = "无解：" + (solution?.Reason ?? "未知原因");
            _overlayNote = attached ? "叠加层待命" : "未找到 DCS 窗口";
            _overlay?.UpdatePipper(null, null, "");
            return;
        }

        _reason = string.Format(CultureInfo.InvariantCulture,
            "mil {0:F1} | 斜距 {1:F0} m | 飞行 {2:F1} s",
            solution.Mil, solution.SlantRange, solution.Tof);

        var warns = new List<string>();
        if (_weapon != null && _weapon.Status != "ok" && _weapon.Status != "validated" &&
            _weapon.Status != "calibrated")
        {
            warns.Add("武器数据" + StatusText(_weapon.Status));
        }
        _warning = warns.Count > 0;

        // line2：地形 + 武器状态（求解器内部的 flat/strip 告警不再单独刷屏）
        _overlayNote = TerrainText(terrain);
        if (warns.Count > 0) _overlayNote += " · " + string.Join("；", warns);

        if (camera == null || !camera.Usable || _overlay == null)
        {
            _overlayNote = "无相机位姿，无法投影到屏幕（页面仍显示 mil）";
            _overlay?.UpdatePipper(null, null, "");
            return;
        }
        if (_overlay.ViewWidth <= 0 || _overlay.ViewHeight <= 0)
        {
            _overlayNote = "叠加层未就绪";
            _overlay.UpdatePipper(null, null, "");
            return;
        }

        var point = camera.Project(solution.Impact.Pos, _overlay.ViewWidth, _overlay.ViewHeight);
        if (point == null)
        {
            _overlayNote = "落点在视线后方";
            _overlay.UpdatePipper(null, null, "");
            return;
        }

        if (!camera.InView(point.Value.X, point.Value.Y, _overlay.ViewWidth, _overlay.ViewHeight))
        {
            _overlayNote = "落点在视野外";
            _overlay.UpdatePipper(null, null, "");
            return;
        }

        string label = string.Format(CultureInfo.InvariantCulture,
            "{0:F0} mil  {1:F0} m  {2:F1}s", solution.Mil, solution.GroundRange, solution.Tof);
        _overlay.UpdatePipper(point.Value.X, point.Value.Y, label);
    }

    // =========================================================================
    // 抛投（Toss）：每 tick 一次前向解 + 必要时一次前瞻解
    // =========================================================================

    /// <summary>最近一帧飞机状态（页面「以当前位置为目标」用）。</summary>
    public AircraftState LastState
    {
        get { lock (_sync) return _state; }
    }

    private void TickToss(AircraftState state)
    {
        if (state == null)
        {
            _tossStatus = new TossStatus { Phase = "idle", Diagnostic = "等待 DCS 数据（UDP 42700）…" };
            _warning = true;
            return;
        }

        if (state.AgeSeconds > 1.0)
        {
            _tossStatus = new TossStatus
            {
                Phase = "idle",
                Diagnostic = string.Format(CultureInfo.InvariantCulture,
                    "DCS 数据中断（{0:F1} s 未更新）", state.AgeSeconds),
            };
            _warning = true;
            return;
        }

        // 帧龄外推（与 CCIP 一致，只推位置，不改姿态/速度）
        AircraftState solveState = state;
        double age = Math.Min(state.AgeSeconds, MaxExtrapolationSeconds);
        if (age > 0.001) solveState = state.Extrapolate(age);

        UpdateKinematics(solveState);

        TossWindow window = WindowFor(solveState);
        TossSolution solution = TossSolver.Solve(solveState, _weapon, _toss, _atmosphere, _fuze);

        // 倒数：只在离投放点很近时多跑一次前瞻仿真（省 CPU，也让倒数有意义）
        double? countdown = null;
        if (solution.Valid && Math.Abs(solution.AlongErrorM) < 1500.0)
        {
            AircraftState look = Lookahead(solveState, CountdownHorizonSeconds);
            TossSolution next = TossSolver.Solve(look, _weapon, _toss, _atmosphere, _fuze);
            if (next.Valid)
            {
                countdown = EstimateCountdown(solution.AlongErrorM, next.AlongErrorM,
                                              CountdownHorizonSeconds);
            }
        }

        _tossStatus = BuildTossStatus(solveState, solution, window, countdown);
        _warning = _tossStatus.DiagnosticWarn;
    }

    /// <summary>从相邻两帧估加速度与俯仰角速度（给前瞻用，不做长期积分）。</summary>
    private void UpdateKinematics(AircraftState state)
    {
        AircraftState previous = _prevState;
        _prevState = state;
        if (previous == null) return;

        double dt = state.T - previous.T;
        if (!(dt > 1e-3) || dt > 0.5) return;

        double rate = (state.Pitch - previous.Pitch) / dt;
        if (Math.Abs(rate) < 120.0)
        {
            _pitchRate = _pitchRate * 0.6 + rate * 0.4;
        }

        Vec3 accel = (state.Vel - previous.Vel) * (1.0 / dt);
        if (accel.Length < 200.0)
        {
            _accel = _accel * 0.6 + accel * 0.4;
        }
    }

    /// <summary>
    /// 前瞻状态：位置/速度按实测加速度外推，俯仰按实测角速度外推。
    /// 清掉姿态矩阵，强制走欧拉角，保证 <c>Release</c> 用的是外推后的机头方向。
    /// </summary>
    private AircraftState Lookahead(AircraftState state, double seconds)
    {
        return new AircraftState
        {
            Seq = state.Seq,
            T = state.T + seconds,
            Pos = state.Pos + state.Vel * seconds + _accel * (0.5 * seconds * seconds),
            Vel = state.Vel + _accel * seconds,
            Pitch = state.Pitch + _pitchRate * seconds,
            Bank = state.Bank,
            Heading = state.Heading,
            Msl = state.Msl,
            Agl = state.Agl,
            Ground = state.Ground,
            Aircraft = state.Aircraft,
            ReceivedAt = state.ReceivedAt,
        };
    }

    private TossWindow WindowFor(AircraftState state)
    {
        string key = BuildWindowKey(state);
        if (_tossWindow != null && key == _tossWindowKey &&
            (DateTime.UtcNow - _tossWindowAt).TotalSeconds < TossWindowCacheSeconds)
        {
            return _tossWindow;
        }

        _tossWindow = TossSolver.Window(state, _weapon, _toss, _atmosphere);
        _tossWindowKey = key;
        _tossWindowAt = DateTime.UtcNow;
        return _tossWindow;
    }

    private string BuildWindowKey(AircraftState state)
    {
        double speed = state?.Vel.Length ?? 0.0;
        double height = state == null ? 0.0 : (state.Msl ?? state.Pos.Y);
        return string.Format(CultureInfo.InvariantCulture,
            "{0}|{1:F1}|{2:F0}|{3:F0}|{4:F0}|{5:F1}|{6:F0}|{7:F1}|{8}|{9:F0}|{10:F0}|{11:F2}",
            _weapon?.Key ?? "",
            _toss?.AngleDeg ?? 0.0,
            height,
            Math.Round(speed / 5.0) * 5.0,
            _toss?.TargetAltitudeM ?? 0.0,
            _toss?.OffsetM ?? 0.0,
            _toss?.PullHeightM ?? double.NaN,
            _toss?.ExtraPullSeconds ?? 0.0,
            _toss?.Wind?.Signature() ?? "",
            _atmosphere?.SeaLevelPressurePa ?? 0.0,
            _atmosphere?.SeaLevelTemperatureK ?? 0.0,
            _fuze?.Value ?? 0.0);
    }

    private TossStatus BuildTossStatus(AircraftState state, TossSolution solution, TossWindow window,
                                       double? countdown)
    {
        var status = new TossStatus
        {
            HasState = true,
            WindowNearM = window?.NearM ?? 0.0,
            WindowFarM = window?.FarM ?? 0.0,
            WindowSuggestM = window?.SuggestM ?? 0.0,
        };

        if (!solution.Valid)
        {
            status.Phase = "invalid";
            status.Diagnostic = "无解：" + ReasonText(solution.Reason);
            status.DiagnosticWarn = true;
            return status;
        }

        status.Valid = true;
        status.RangeM = solution.RangeM;
        status.BearingDeg = solution.BearingDeg;
        status.HeadingErrorDeg = solution.HeadingErrorDeg;
        status.AlongErrorM = solution.AlongErrorM;
        status.CrossErrorM = solution.CrossErrorM;
        status.InWindow = window.Valid && window.Contains(solution.RangeM);
        status.Fire = solution.Fire;

        bool climbing = state.Pitch > (_toss?.AngleDeg ?? 30.0) - 10.0;
        double closure = solution.ClosureMps;

        if (window.Valid && solution.RangeM > window.FarM)
        {
            status.TooFar = true;
            status.Phase = "wait";
            double seconds = closure > 1.0 ? (solution.RangeM - window.FarM) / closure : double.NaN;
            status.Diagnostic = string.Format(CultureInfo.InvariantCulture,
                "太远：距离 {0:F0} m > 最大 {1:F0} m{2}",
                solution.RangeM, window.FarM,
                double.IsFinite(seconds) ? string.Format(CultureInfo.InvariantCulture, "，约 {0:F0} s 后进入", seconds) : "");
            status.DiagnosticWarn = true;
        }
        else if (window.Valid && solution.RangeM < window.NearM && !climbing)
        {
            status.PastLatest = true;
            status.Phase = "past";
            status.Diagnostic = string.Format(CultureInfo.InvariantCulture,
                "过近：已越过最晚拉起点 {0:F0} m，本轮放弃", window.NearM - solution.RangeM);
            status.DiagnosticWarn = true;
        }
        else if (!window.Valid)
        {
            status.Phase = "wait";
            status.Diagnostic = "拉起窗口不可用（速度或高度不足）";
            status.DiagnosticWarn = true;
        }
        else
        {
            status.Phase = climbing ? "pull" : (solution.RangeM <= window.FarM ? "ready" : "wait");
        }

        if (status.Phase != "past" && window.Valid && closure > 1.0)
        {
            double seconds = (solution.RangeM - window.SuggestM) / closure;
            status.SecondsToPull = seconds > 0.0 ? seconds : 0.0;
        }

        if (countdown.HasValue)
        {
            double shown = countdown.Value - Math.Max(0.0, _toss?.LeadSeconds ?? 0.0);
            status.Countdown = shown > 0.0 ? shown : 0.0;
        }

        if (solution.Fire)
        {
            status.Phase = "release";
            status.Diagnostic = "投放！";
            status.DiagnosticWarn = false;
        }
        else if (Math.Abs(solution.HeadingErrorDeg) > 3.0 && !climbing && !status.PastLatest)
        {
            status.Phase = "align";
            status.Diagnostic = string.Format(CultureInfo.InvariantCulture,
                "航向差 {0:F1}°（{1}）", Math.Abs(solution.HeadingErrorDeg),
                solution.HeadingErrorDeg > 0.0 ? "右" : "左");
            status.DiagnosticWarn = true;
        }

        return status;
    }

    /// <summary>两次仿真的沿向误差过零点 → 剩余秒数；不收敛返回 null。</summary>
    private static double? EstimateCountdown(double alongNow, double alongNext, double horizonSeconds)
    {
        // 同号且绝对值在变大 = 正背离目标，没有过零点
        if (alongNow * alongNext > 0.0 && Math.Abs(alongNext) >= Math.Abs(alongNow)) return null;

        double denom = alongNow - alongNext;
        if (Math.Abs(denom) < 1e-3) return null;

        double seconds = horizonSeconds * alongNow / denom;
        if (!double.IsFinite(seconds) || seconds < 0.0 || seconds > 20.0) return null;
        return seconds;
    }

    private static string ReasonText(string reason) => reason switch
    {
        "no state" => "没有飞机状态",
        "no weapon" => "未选择武器",
        "no target" => "未填目标",
        "target too close" => "目标太近",
        "no impact within window" => "弹道没有落地（高度或速度异常）",
        _ => reason ?? "未知原因",
    };

    private static string TerrainText(TerrainField terrain)
    {
        if (terrain == null) return "";
        return terrain.Mode switch
        {
            "strip" => "地形：条带",
            "flat" => terrain.FlatHeight.HasValue
                ? string.Format(CultureInfo.InvariantCulture, "地形：平地（{0:F0} m）", terrain.FlatHeight.Value)
                : "地形：平地",
            _ => "地形：未知",
        };
    }

    internal static string StatusText(string status) => status switch
    {
        "validated" => "已验证",
        "calibrated" => "已标定",
        "estimated" => "估算",
        "uncalibrated" => "未标定",
        _ => status ?? "",
    };

    private void Publish()
    {
        // 抛投状态的界面刷新降到 ≈20 Hz：少建对象、少刷控件，界面数字也不会跳。
        if (_running && _mode == CcipMode.Toss)
        {
            _publishSkip++;
            if (_publishSkip % TossPublishEvery != 0) return;
        }

        var status = new CcipStatus
        {
            Running = _running,
            HasState = _state != null,
            OverlayAttached = _overlay != null && _overlay.Attached,
            Line1 = _running ? (_mode == CcipMode.Toss ? (_tossStatus?.Diagnostic ?? "") : _reason) : "未开始",
            Line2 = _running ? _overlayNote : "",
            Warning = _running && _warning,
            FovDeg = _running && _liveFovKnown ? _liveFov : null,
            FovSource = _running ? _liveFovSource : "",
            Mode = _mode,
            Toss = _mode == CcipMode.Toss ? _tossStatus : null,
        };
        try { StatusChanged?.Invoke(this, status); }
        catch (Exception ex) { Log.Error("CCIP 状态回调异常", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
