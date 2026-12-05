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
    /// <summary>当前实际用于投影的 FOV（Hook 实时值优先，其次导出值，缺失时是手填值）。</summary>
    public double? FovDeg;
    /// <summary>hook = Hook 实时值；export = 游戏导出值；manual = 手填兜底。</summary>
    public string FovSource = "";
    /// <summary>当前模式；抛投模式下 <see cref="Toss"/> 非空。</summary>
    public CcipMode Mode = CcipMode.Ccip;
    /// <summary>抛投状态（仅抛投模式）。</summary>
    public TossStatus Toss;
    /// <summary>当前挂载的机型（MSP 帧）。</summary>
    public string PayloadAircraft = "";
    /// <summary>当前机型（MSA/状态帧；没有挂载帧时也能按机型匹配机炮）。</summary>
    public string Aircraft = "";
    /// <summary>当前挂载的 CLSID 列表（MSP 帧；空 = 服务器没导出）。</summary>
    public string[] PayloadClsids = Array.Empty<string>();
    /// <summary>CCRP 状态（抛投模式）。</summary>
    public CcrpStatus Ccrp;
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

    /// <summary>倒数的求解区间上限 s（沿当前航迹最多往后看这么久）。</summary>
    private const double CountdownMaxSeconds = 12.0;

    /// <summary>只在离投放点这么近时才算倒数（省 CPU，也避免远处给出无意义的数字）。</summary>
    private const double CountdownGateM = 3000.0;

    /// <summary>倒数短暂失效时沿用旧值的时长 s（数据抖动/机动时不闪成「—」，对齐 BabyFoxSight 的 1 s 保持）。</summary>
    private const double CountdownHoldSeconds = 1.0;

    /// <summary>抛投状态每几个 16 ms tick 发布一次（≈20 Hz，足够 10 Hz 的界面）。</summary>
    private const int TossPublishEvery = 3;

    /// <summary>拉起窗口缓存有效期 s。</summary>
    private const double TossWindowCacheSeconds = 2.0;

    private readonly AppConfig _config;
    private readonly object _sync = new();

    private UdpListener _listener;
    private System.Windows.Forms.Timer _timer;
    private System.Windows.Forms.Timer _previewTimer;
    private CcipOverlay _overlay;

    private AircraftState _state;
    private CcipProtocol.PayloadFrame _payload;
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

    /// <summary>Hook 送来的实时 FOV（度）；null = 没有可用值。</summary>
    private double? _hookFov;
    private DateTime _hookFovAt = DateTime.MinValue;

    public CcipStatus StatusSnapshot()
    {
        return PublishSnapshot();
    }

    public CcipStatus PublishSnapshot()
    {
        return new CcipStatus
        {
            Running = _running,
            HasState = _state != null,
            Mode = _mode,
            Line1 = _reason,
            Line2 = _overlayNote,
            Warning = _warning,
            FovDeg = _running && _liveFovKnown ? _liveFov : null,
            FovSource = _running ? _liveFovSource : "",
            Aircraft = _aircraft,
            Ccrp = _ccrpStatus,
        };
    }

    /// <summary>
    /// 取最新一帧相机位置作为目标（F10 里相机就是地图焦点）。
    /// 数据超过 1 s 或没有地形高时返回 false。
    /// </summary>
    public bool TryPickTarget(out double x, out double z, out double alt)
    {
        return TryPickTarget(out x, out z, out alt, out _);
    }

    /// <summary>同上，附带失败原因（给取点按钮显示）。</summary>
    public bool TryPickTarget(out double x, out double z, out double alt, out string reason)
    {
        x = z = alt = 0.0;
        reason = "";
        AircraftState state;
        lock (_sync) { state = _state; }
        if (state == null) { reason = "没有帧数据：DCS 未在推流（开了任务吗？）"; return false; }
        if (state.AgeSeconds > 1.0)
        {
            reason = string.Format(CultureInfo.InvariantCulture, "数据过期 {0:F1} s（暂停/未进任务？）", state.AgeSeconds);
            return false;
        }
        if (!state.CamPos.HasValue) { reason = "这一帧没有相机位置（F10 地图？）"; return false; }
        x = state.CamPos.Value.X;
        z = state.CamPos.Value.Z;
        alt = state.CamTerrain ?? state.Ground ?? 0.0;
        return true;
    }

    // ---- CCRP（抛投新模式）----
    private CcipMode _mode = CcipMode.Ccip;
    private TossSettings _toss;
    private TossStatus _tossStatus;
    private CcrpWorker _ccrpWorker;
    private CcrpOverlay _ccrpOverlay;
    private CcrpStatus _ccrpStatus;
    private double _ccrpSeed = double.NaN;
    private string _optimalKey = "";
    private string _seedKey = "";
    private bool _wantOptimal;
    private long _ccrpLogAt;
    private bool _releaseLatch;
    /// <summary>上一份有效解（短暂无解时保持显示，避免菱形跳到视线角）。</summary>
    private CcrpSolution _lastValidSolution;
    private long _lastValidAt;
    private double? _lastSolPitch;
    private double _countdownSmooth = double.NaN;
    private TossWindow _tossWindow;
    private string _tossWindowKey = "";
    private DateTime _tossWindowAt = DateTime.MinValue;
    private AircraftState _prevState;
    private Vec3 _accel;
    private int _publishSkip;
    private double _countdownHold;
    private DateTime _countdownHoldAt = DateTime.MinValue;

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

    /// <summary>
    /// 预览模式：只开 42700 监听（不解算、不开叠加层），用来在「开始」之前拿到当前挂载，
    /// 让页面把挂载武器排到前面。与 Start 共用同一个监听。
    /// </summary>
    public void StartPreview()
    {
        if (_disposed) return;
        if (_listener == null)
        {
            _listener = new UdpListener(Port);
            _listener.MessageReceived += OnMessage;
            try
            {
                _listener.Start();
            }
            catch (Exception ex)
            {
                Log.Warn("CCIP 预览监听启动失败（端口被占用？）: " + ex.Message);
                _listener.MessageReceived -= OnMessage;
                _listener = null;
                return;
            }
            Log.Info("预览监听已启动（取点/挂载预览靠它收帧）");        }
        if (_previewTimer == null)
        {
            _previewTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _previewTimer.Tick += (_, _) => PublishPreview();
            _previewTimer.Start();
        }
    }

    private void PublishPreview()
    {
        if (_running || _disposed) return;
        CcipProtocol.PayloadFrame payload;
        lock (_sync) payload = _payload;
        if (payload == null) return;
        var status = new CcipStatus
        {
            Running = false,
            Mode = _mode,
            PayloadAircraft = payload.Aircraft ?? "",
            Aircraft = payload.Aircraft ?? _aircraft ?? "",
            PayloadClsids = payload.Stations?.Select(s => s.Clsid).ToArray() ?? Array.Empty<string>(),
        };
        try { StatusChanged?.Invoke(this, status); }
        catch (Exception) { }
    }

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
        _publishSkip = 0;
        _countdownHold = 0.0;
        _countdownHoldAt = DateTime.MinValue;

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
            // 抛投改成 CCRP：菱形 + 方位线 + FPV/机头符号，多小窗叠加层。
            _overlay = null;
            try
            {
                _ccrpOverlay = new CcrpOverlay();
                _ccrpWorker = new CcrpWorker();
                _ccrpOverlay.FollowDcs(force: true);
                CcipOverlay.FocusDcsWindow();
                Log.Info("CCRP 叠加层已就绪");
            }
            catch (Exception ex) { Log.Warn("CCRP 叠加层启动失败: " + ex.Message); }
            _ccrpStatus = new CcrpStatus { Active = true, Reference = _config.CcrpReference };
        }

        if (_listener == null)
        {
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
        if (!_running && _listener == null && _overlay == null && _ccrpWorker == null && _ccrpOverlay == null) return;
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

        if (_ccrpOverlay != null)
        {
            try { _ccrpOverlay.HideAll(); } catch (Exception) { }
            try { _ccrpOverlay.Dispose(); } catch (Exception) { }
            _ccrpOverlay = null;
        }

        if (_ccrpWorker != null)
        {
            try { _ccrpWorker.Dispose(); } catch (Exception) { }
            _ccrpWorker = null;
        }
        _ccrpStatus = null;
        _ccrpSeed = double.NaN;

        lock (_sync)
        {
            _state = null;
            _payload = null;
        }
        Log.Info("CCIP 停止");
        Publish();

        // 停止后恢复「预览监听」：地图取点、挂载预览、实时 FOV 都靠它继续收帧。
        // 不恢复的话 _state 会被清空并保持为 null，取点永远报“没取到：DCS 数据过期”。
        try { StartPreview(); }
        catch (Exception ex) { Log.Warn("停止后恢复预览监听失败: " + ex.Message); }
    }

    public void SetWeapon(Weapon weapon)
    {
        _weapon = weapon;
    }

    public void SetFov(double fovDeg)
    {
        _fovDeg = ClampFov(fovDeg);
    }

    /// <summary>
    /// Hook 送来的实时 FOV（<c>DCS.getCurrentFOV</c>，水平、度）。传 null 表示失效，
    /// 之后投影退回导出值/手填值。只在有新鲜值时才覆盖，避免旧值卡住。
    /// </summary>
    public void SetHookFov(double? fovDeg)
    {
        double? previous;
        lock (_sync)
        {
            previous = _hookFov;
            if (fovDeg.HasValue && fovDeg.Value >= 10.0 && fovDeg.Value <= 170.0)
            {
                _hookFov = fovDeg.Value;
                _hookFovAt = DateTime.UtcNow;
            }
            else
            {
                _hookFov = null;
                _hookFovAt = DateTime.MinValue;
            }
        }

        // 只在数值真的变了时记一条，方便现场确认「游戏 FOV 已接管」
        if (fovDeg.HasValue &&
            (!previous.HasValue || Math.Abs(previous.Value - fovDeg.Value) >= 0.05))
        {
            Log.Info(string.Format(CultureInfo.InvariantCulture, "Hook FOV: {0:F1}°", fovDeg.Value));
        }
    }

    /// <summary>新鲜（≤15 s）的 Hook FOV；过期返回 null。</summary>
    private double? FreshHookFov()
    {
        lock (_sync)
        {
            if (!_hookFov.HasValue) return null;
            if ((DateTime.UtcNow - _hookFovAt).TotalSeconds > 15.0) return null;
            return _hookFov;
        }
    }

    /// <summary>
    /// 建当前相机，并同步页面显示的「当前 FOV」。
    /// CCIP 和抛投两个模式都要走这里，否则抛投模式下 FOV 显示会停在手填值。
    /// </summary>
    private CcipCamera LiveCamera(AircraftState state)
    {
        CcipCamera camera = state != null
            ? CcipCamera.FromState(state, _fovDeg, FreshHookFov())
            : null;

        if (camera != null && camera.Source != "none")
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
        return camera;
    }

    /// <summary>
    /// 抛投仪表的锚点：把速度矢量（HUD 的 FPV）用相机投影成客户区像素。
    /// 速度太小、没有相机位姿、或 FPV 已经转出视野时返回 null——
    /// 此时叠加层退回屏幕中心，宁可位置保守也不把仪表甩到屏幕外。
    /// </summary>
    private (double X, double Y)? TossAnchor(AircraftState state, CcipCamera camera)
    {
        if (state == null || camera == null || !camera.Usable) return null;
        if (_overlay == null || _overlay.ViewWidth <= 0 || _overlay.ViewHeight <= 0) return null;

        Vec3 velocity = state.Vel;
        double speed = velocity.Length;
        if (!(speed > 30.0)) return null;      // 悬停/极低速没有有意义的 FPV

        // 只取方向：把点放在相机前方 1000 m 处
        Vec3 point = camera.Pos + velocity * (1000.0 / speed);
        var projected = camera.Project(point, _overlay.ViewWidth, _overlay.ViewHeight);
        if (projected == null) return null;
        if (!camera.InView(projected.Value.X, projected.Value.Y, _overlay.ViewWidth, _overlay.ViewHeight))
            return null;
        return projected;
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
        // 预览模式（未开始）也要收：至少要把 MSP 挂载解析出来
        if (!_running && _previewTimer == null) return;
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
                    case CcipProtocol.PayloadFrame payload:
                        _payload = payload;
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
            TickTossCcrp(state);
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
        CcipCamera camera = LiveCamera(solveState);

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
            "{0:F0} mil  {1:F0} m  {2:F1}s{3}", solution.Mil, solution.GroundRange, solution.Tof,
            solution.Airburst ? "  空爆" : "");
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

    /// <summary>最近一帧挂载（页面用来把当前挂载排到前面）。</summary>
    public CcipProtocol.PayloadFrame LastPayload
    {
        get { lock (_sync) return _payload; }
    }

    private void TickToss(AircraftState state)
    {
        _overlay?.FollowDcs();

        if (state == null)
        {
            _tossStatus = new TossStatus { Phase = "idle", Diagnostic = "等待 DCS 数据（UDP 42700）…" };
            _warning = true;
            _overlay?.UpdateToss(_tossStatus);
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
            _overlay?.UpdateToss(_tossStatus);
            return;
        }

        // 帧龄外推（与 CCIP 一致，只推位置，不改姿态/速度）
        AircraftState solveState = state;
        double age = Math.Min(state.AgeSeconds, MaxExtrapolationSeconds);
        if (age > 0.001) solveState = state.Extrapolate(age);

        UpdateKinematics(solveState);

        // 仪表锚点 = 速度矢量（FPV）投影；拿不到就交给叠加层用屏幕中心兜底
        CcipCamera camera = LiveCamera(solveState);
        var anchor = TossAnchor(solveState, camera);

        TossWindow window = WindowFor(solveState);
        TossSolution solution = TossSolver.Solve(solveState, _weapon, _toss, _atmosphere, _fuze);

        // 倒数：解「沿当前航迹再飞多久投放会命中」，而不是拿两次预测做差分。
        // 差分会把预测噪声放大，表现出来就是数字闪一下就没了。
        // （BabyFoxSight 的 CCRP 也是解一个几何量再滤波/保持，不是差分。）
        double? countdown = null;
        if (solution.Valid && solution.AlongErrorM < 0.0 &&
            solution.AlongErrorM > -CountdownGateM)
        {
            countdown = SolveReleaseSeconds(solveState, solution.AlongErrorM);
        }

        if (countdown.HasValue)
        {
            _countdownHold = countdown.Value;
            _countdownHoldAt = DateTime.UtcNow;
        }
        else if (solution.Valid && solution.Fire)
        {
            countdown = 0.0;
            _countdownHold = 0.0;
            _countdownHoldAt = DateTime.UtcNow;
        }
        else if (solution.Valid && solution.AlongErrorM < 0.0 &&
                 Math.Abs(solution.AlongErrorM) < 400.0 &&
                 (DateTime.UtcNow - _countdownHoldAt).TotalSeconds < CountdownHoldSeconds)
        {
            // 单帧算不出来（数据抖动 / 机动）时沿用上一次的值，别闪成「—」
            double holdAge = (DateTime.UtcNow - _countdownHoldAt).TotalSeconds;
            countdown = Math.Max(0.0, _countdownHold - holdAge);
        }

        _tossStatus = BuildTossStatus(solveState, solution, window, countdown);
        _warning = _tossStatus.DiagnosticWarn;
        _overlay?.UpdateToss(_tossStatus, anchor?.X, anchor?.Y);
    }

    // =========================================================================
    // CCRP（抛投）：逆解在后台线程，这里只做快照、斜率修正、投影与符号
    // =========================================================================

    private const double CcrpDegToRad = Math.PI / 180.0;

    private void TickTossCcrp(AircraftState state)
    {
        _ccrpOverlay?.FollowDcs();

        if (state == null)
        {
            _ccrpStatus = new CcrpStatus { Active = true, Reason = "等待 DCS 数据（UDP 42700）…", Reference = _config.CcrpReference };
            _ccrpOverlay?.HideAll();
            return;
        }
        if (state.AgeSeconds > 1.0)
        {
            _ccrpStatus = new CcrpStatus
            {
                Active = true,
                Reason = string.Format(CultureInfo.InvariantCulture, "DCS 数据中断（{0:F1} s）", state.AgeSeconds),
                Reference = _config.CcrpReference,
            };
            _ccrpOverlay?.HideAll();
            return;
        }

        AircraftState solveState = state;
        double age = Math.Min(state.AgeSeconds, MaxExtrapolationSeconds);
        if (age > 0.001) solveState = state.Extrapolate(age);

        CcipCamera camera = LiveCamera(solveState);

        double targetX = _toss?.TargetX ?? 0.0;
        double targetZ = _toss?.TargetZ ?? 0.0;
        double targetAlt = _toss?.TargetAltitudeM ?? 0.0;
        bool hasTarget = _toss != null && _toss.HasTarget;
        double currentRange = double.NaN;
        if (hasTarget)
        {
            double ddx = targetX - solveState.Pos.X;
            double ddz = targetZ - solveState.Pos.Z;
            currentRange = Math.Sqrt(ddx * ddx + ddz * ddz);
        }

        // 目标/武器/高度变了 → 重算一次「最优上抛角」。
        // 注意：**只有目标或武器变化才清种子**；高度变化每次爬升都会触发，
        // 清种子会让逆解改用表种子，可能跳到另一支解上（菱形瞬移）。
        string targetKey = (_weapon?.Key ?? "") + "|" + Math.Round(targetX / 10.0) + "|" + Math.Round(targetZ / 10.0);
        string optimalKey = targetKey + "|" + Math.Round((solveState.Msl ?? solveState.Pos.Y) / 100.0);
        if (targetKey != _seedKey)
        {
            _seedKey = targetKey;
            _ccrpSeed = double.NaN;
        }
        if (optimalKey != _optimalKey)
        {
            _optimalKey = optimalKey;
            _wantOptimal = true;
        }

        if (_ccrpWorker != null && hasTarget)
        {
            _ccrpWorker.Request(new CcrpInput
            {
                State = solveState,
                Weapon = _weapon,
                TargetX = targetX,
                TargetZ = targetZ,
                TargetAlt = targetAlt,
                Reference = _config.CcrpReference,
                Wind = _toss.Wind,
                Atmosphere = _atmosphere,
                SeedPitchDeg = _ccrpSeed,
                WantOptimal = _wantOptimal,
            });
        }

        CcrpSolution sol = _ccrpWorker?.Latest;
        if (sol == null)
        {
            _ccrpStatus = new CcrpStatus { Active = true, Reason = "等待求解", Reference = _config.CcrpReference };
            _ccrpOverlay?.HideAll();
            return;
        }

        // 两次精确解之间：用 dR/dθ 做 ≤±2.5° 的局部修正
        double desiredPitch = sol.PitchDeg;
        bool stale = false;
        if (sol.Valid && Math.Abs(sol.SlopeMPerDeg) > 0.001 && double.IsFinite(currentRange))
        {
            double correction = (currentRange - sol.RangeM) / sol.SlopeMPerDeg;
            if (Math.Abs(correction) > 2.5) stale = true;
            desiredPitch = Math.Clamp(sol.PitchDeg + Math.Clamp(correction, -2.5, 2.5), -60.0, 60.0);
        }
        if (sol.Valid) _ccrpSeed = sol.PitchDeg;
        if (sol.OptimalRangeM > 0.0) _wantOptimal = false;

        // 俯仰跳变诊断：>10° 视为可疑（分支切换/种子失效），记一条方便排查
        if (sol.Valid && _lastSolPitch.HasValue && Math.Abs(sol.PitchDeg - _lastSolPitch.Value) > 10.0 &&
            Environment.TickCount64 - _ccrpLogAt > 1000)
        {
            _ccrpLogAt = Environment.TickCount64;
            Log.Info(string.Format(CultureInfo.InvariantCulture,
                "CCRP 俯仰跳变 {0:F1}° → {1:F1}°（距离 {2:F0} m，包线 {3:F0}-{4:F0} m）",
                _lastSolPitch.Value, sol.PitchDeg, currentRange, sol.EnvLoM, sol.EnvHiM));
        }
        if (sol.Valid) _lastSolPitch = sol.PitchDeg;

        // 短暂无解（爬升/机动导致某次解算没收敛）沿用上一份有效解，
        // 避免菱形在“有效解 ↔ 视线角”之间来回瞬移；超时则隐藏菱形。
        if (sol.Valid)
        {
            _lastValidSolution = sol;
            _lastValidAt = Environment.TickCount64;
        }
        else if (!sol.Preview && _lastValidSolution != null &&
                 Environment.TickCount64 - _lastValidAt <= 2000)
        {
            sol = _lastValidSolution;
        }

        double curPitch = CurrentReferencePitch(solveState);
        bool aligned = sol.Valid && !stale && Math.Abs(curPitch - desiredPitch) < 0.1 && Math.Abs(sol.HeadingErrorDeg) < 0.1;

        // 投放射击窗加迟滞：进窗就锁住，质量掉到 40% 以下才松手，
        // 避免 25 Hz 更新下“闪一下又灭”。
        if (sol.Valid && !stale && sol.CanRelease) _releaseLatch = true;
        else if (!sol.Valid || stale || sol.QualityPct < 40.0) _releaseLatch = false;

        // 长时间无解时把关键数字写进日志（2 s 一条），方便现场定位
        if (!sol.Valid && !sol.Preview && Environment.TickCount64 - _ccrpLogAt > 2000)
        {
            _ccrpLogAt = Environment.TickCount64;
            Log.Warn(string.Format(CultureInfo.InvariantCulture,
                "CCRP 无解：本机 {0:F0} m / {1:F0} m/s，目标 ({2:F0},{3:F0}) 海拔 {4:F0} m，距离 {5:F0} m，包线 {6:F0}-{7:F0} m —— {8}",
                solveState.Msl ?? solveState.Pos.Y, solveState.Speed,
                targetX, targetZ, targetAlt, currentRange,
                sol.EnvLoM, sol.EnvHiM, sol.Reason));
        }

        _ccrpStatus = new CcrpStatus
        {
            Active = true,
            Valid = sol.Valid && !stale,
            Preview = sol.Preview,
            Aligned = aligned,
            CanRelease = _releaseLatch,
            Reason = stale ? "超出局部修正范围，等待精确解" : (sol.Valid ? "" : sol.Reason),
            Reference = _config.CcrpReference,
            PitchDeg = desiredPitch,
            CurrentPitchDeg = curPitch,
            HeadingErrorDeg = sol.HeadingErrorDeg,
            QualityPct = sol.QualityPct,
            WindowS = sol.WindowS,
            CountdownS = double.IsFinite(sol.CountdownS) ? SmoothCountdown(sol.CountdownS) : double.NaN,
            EnvEntryS = sol.EnvEntryS,
            CrossTrackM = sol.CrossTrackM,
            RangeM = double.IsFinite(currentRange) ? currentRange : sol.RangeM,
            EnvLoM = sol.EnvLoM,
            EnvHiM = sol.EnvHiM,
            LeadS = sol.LeadS,
            Tof = sol.Tof,
            TargetAltM = targetAlt,
            OwnAltM = solveState.Msl ?? solveState.Pos.Y,
            OptimalPitchDeg = sol.OptimalPitchDeg,
            OptimalRangeM = sol.OptimalRangeM,
        };

        UpdateCcrpHud(solveState, camera, sol, desiredPitch);
    }

    private void UpdateCcrpHud(AircraftState state, CcipCamera camera, CcrpSolution sol, double desiredPitch)
    {
        if (_ccrpOverlay == null || _toss == null) return;
        if (!_ccrpOverlay.FollowDcs()) { _ccrpOverlay.HideAll(); return; }

        Rectangle client = _ccrpOverlay.Client;
        int w = client.Width, h = client.Height;
        if (w <= 0 || h <= 0) { _ccrpOverlay.HideAll(); return; }

        double fov = camera != null && camera.Usable ? camera.FovDeg : _liveFov;
        if (!(fov > 1.0 && fov < 179.0)) fov = 60.0;
        double degPerPx = Math.Max(0.001, fov / w);

        var hud = new CcrpHud();
        double boxCx = w / 2.0;
        double boxCy = h / 2.0 + 5.0 / degPerPx;
        double boxHalf = 10.0 / degPerPx;
        hud.BoxLeft = boxCx - boxHalf;
        hud.BoxRight = boxCx + boxHalf;
        hud.BoxTop = boxCy - boxHalf;
        hud.BoxBottom = boxCy + boxHalf;

        if (camera != null && camera.Usable)
        {
            // 无解时不给引导角（避免菱形跳到视线角），但 FPV/机头符号照常显示
            if (double.IsFinite(desiredPitch))
            {
                // 引导角可能因侧风修正而偏离真实目标方位，用解算给出的航向
                double aimHdg = sol.Valid && double.IsFinite(sol.AimHeadingDeg)
                    ? sol.AimHeadingDeg * CcrpDegToRad
                    : Math.Atan2(_toss.TargetZ - state.Pos.Z, _toss.TargetX - state.Pos.X);
            double p = desiredPitch * CcrpDegToRad;
            Vec3 cueDir = new Vec3(Math.Cos(p) * Math.Cos(aimHdg), Math.Sin(p), Math.Cos(p) * Math.Sin(aimHdg));
            var cue = camera.Project(camera.Pos + cueDir * 10000.0, w, h);
            if (cue == null && !sol.Valid)
            {
                cue = camera.Project(new Vec3(_toss.TargetX, _toss.TargetAltitudeM, _toss.TargetZ), w, h);
            }
            if (cue != null)
            {
                double cx = Math.Clamp(cue.Value.X, hud.BoxLeft + 8.0, hud.BoxRight - 8.0);
                double cy = Math.Clamp(cue.Value.Y, hud.BoxTop + 8.0, hud.BoxBottom - 8.0);
                hud.ShowDiamond = true;
                hud.DiamondX = cx;
                hud.DiamondY = cy;
                hud.DiamondSolid = sol.Valid;
                hud.ShowAzimuth = true;
                hud.AzimuthX = cx;
                hud.AzimuthGapY = cy;
                hud.AzimuthTop = hud.BoxTop;
                hud.AzimuthBottom = hud.BoxBottom;
            }
            }

            Vec3 velDir = state.Vel.Length > 1.0 ? state.Vel.Normalized() : (state.Fwd ?? Vec3.UpAxis);
            var fpv = camera.Project(camera.Pos + velDir * 10000.0, w, h);
            if (fpv != null && InClient(fpv.Value, w, h))
            {
                hud.ShowFpv = true;
                hud.FpvX = fpv.Value.X;
                hud.FpvY = fpv.Value.Y;

                // FPV 旁边挂投放倒计时（有解且算得出时才显示）
                double cd = _ccrpStatus?.CountdownS ?? double.NaN;
                if (sol.Valid && double.IsFinite(cd))
                    hud.FpvText = cd.ToString("0.0", CultureInfo.InvariantCulture) + "s";
            }

            if (string.Equals(_config.CcrpReference, "nose", StringComparison.OrdinalIgnoreCase))
            {
                Vec3 fwd = (state.Fwd ?? Vec3.UpAxis).Normalized();
                var nose = camera.Project(camera.Pos + fwd * 10000.0, w, h);
                if (nose != null && InClient(nose.Value, w, h))
                {
                    hud.ShowNose = true;
                    hud.NoseX = nose.Value.X;
                    hud.NoseY = nose.Value.Y;
                }
            }
        }

        _ccrpOverlay.Update(hud);
    }

    /// <summary>投放倒数做一点平滑（τ≈0.2 s），避免改姿态时数字乱跳；末端仍跟得上。</summary>
    private double SmoothCountdown(double raw)
    {
        if (!double.IsFinite(_countdownSmooth)) _countdownSmooth = raw;
        else _countdownSmooth += (raw - _countdownSmooth) * 0.25;
        return Math.Max(0.0, _countdownSmooth);
    }

    private double CurrentReferencePitch(AircraftState state)
    {
        if (string.Equals(_config.CcrpReference, "vel", StringComparison.OrdinalIgnoreCase))
        {
            double horiz = Math.Sqrt(state.Vel.X * state.Vel.X + state.Vel.Z * state.Vel.Z);
            return Math.Atan2(state.Vel.Y, horiz) / CcrpDegToRad;
        }
        Vec3 fwd = state.Fwd ?? Vec3.UpAxis;
        return Math.Asin(Math.Clamp(fwd.Y, -1.0, 1.0)) / CcrpDegToRad;
    }

    private static bool InClient((double X, double Y) p, int w, int h) =>
        p.X >= 0.0 && p.Y >= 0.0 && p.X <= w && p.Y <= h;

    /// <summary>从相邻两帧估加速度（给短时外推用，不做长期积分）。</summary>
    private void UpdateKinematics(AircraftState state)
    {
        AircraftState previous = _prevState;
        _prevState = state;
        if (previous == null) return;

        double dt = state.T - previous.T;
        if (!(dt > 1e-3) || dt > 0.5) return;

        Vec3 accel = (state.Vel - previous.Vel) * (1.0 / dt);
        if (accel.Length < 200.0)
        {
            _accel = _accel * 0.25 + accel * 0.75;
        }
    }

    /// <summary>
    /// 解「沿当前航迹再飞多少秒投放」：把飞机按当前速度/加速度外推到 t 时刻，
    /// 在那个位置再投一次弹，找沿向误差过零的 t。1 维割线法，最多 4 次仿真。
    /// 直接求解比「两次预测做差分」稳得多：差分会把预测噪声放大成闪烁。
    /// </summary>
    private double? SolveReleaseSeconds(AircraftState state, double alongNow)
    {
        double far = AlongAfter(state, CountdownMaxSeconds);
        if (!double.IsFinite(far) || far <= 0.0) return null;

        double lo = 0.0;
        double hi = CountdownMaxSeconds;
        double flo = alongNow;
        double fhi = far;

        for (int i = 0; i < 4; i++)
        {
            double span = hi - lo;
            if (!(span > 0.01)) return lo;

            double t = lo + span * (flo / (flo - fhi));
            if (!double.IsFinite(t) || t < lo || t > hi) t = lo + span * 0.5;

            double f = AlongAfter(state, t);
            if (!double.IsFinite(f)) return null;
            if (Math.Abs(f) < 5.0) return t;
            if (f < 0.0) { lo = t; flo = f; }
            else { hi = t; fhi = f; }
        }

        return hi;
    }

    /// <summary>把飞机沿当前航迹外推 <paramref name="seconds"/> 秒后投放的沿向误差。</summary>
    private double AlongAfter(AircraftState state, double seconds)
    {
        // 加速度只在短时外推里可信；超过 2 s 就逐步退化成匀速，避免把机动外推飞
        double weight = seconds <= 2.0 ? 1.0 : 2.0 / seconds;
        Vec3 accel = _accel * weight;

        var moved = new AircraftState
        {
            Seq = state.Seq,
            T = state.T + seconds,
            Pos = state.Pos + state.Vel * seconds + accel * (0.5 * seconds * seconds),
            Vel = state.Vel + accel * seconds,
            Pitch = state.Pitch,
            Bank = state.Bank,
            Heading = state.Heading,
            Msl = state.Msl,
            Agl = state.Agl,
            Ground = state.Ground,
            Aircraft = state.Aircraft,
            ReceivedAt = state.ReceivedAt,
        };

        TossSolution movedSolution = TossSolver.Solve(moved, _weapon, _toss, _atmosphere, _fuze);
        return movedSolution.Valid ? movedSolution.AlongErrorM : double.NaN;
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

        if (solution.Fire)
        {
            status.Phase = "release";
            status.Diagnostic = "投放！";
        }
        else if (solution.AlongErrorM > 50.0)
        {
            // 已经越过投放点：再投只会更远，倒数也就没有了
            status.PastLatest = true;
            status.Phase = "past";
            status.Diagnostic = string.Format(CultureInfo.InvariantCulture,
                "已过投放点 {0:F0} m（远弹），本轮放弃", solution.AlongErrorM);
            status.DiagnosticWarn = true;
        }
        else if (climbing)
        {
            status.Phase = "pull";
        }
        else if (window.Valid && solution.RangeM > window.FarM)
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
        else if (window.Valid && solution.RangeM < window.NearM)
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
            status.Phase = "ready";
        }

        if (status.Phase != "past" && status.Phase != "release" && window.Valid && closure > 1.0)
        {
            double seconds = (solution.RangeM - window.SuggestM) / closure;
            status.SecondsToPull = seconds > 0.0 ? seconds : 0.0;
        }

        if (countdown.HasValue)
        {
            double shown = countdown.Value - Math.Max(0.0, _toss?.LeadSeconds ?? 0.0);
            status.Countdown = shown > 0.0 ? shown : 0.0;
        }

        if (!solution.Fire && status.Phase == "ready" &&
            Math.Abs(solution.HeadingErrorDeg) > 3.0 && !status.PastLatest)
        {
            status.Phase = "align";
            status.Diagnostic = string.Format(CultureInfo.InvariantCulture,
                "航向差 {0:F1}°（{1}）", Math.Abs(solution.HeadingErrorDeg),
                solution.HeadingErrorDeg > 0.0 ? "右" : "左");
            status.DiagnosticWarn = true;
        }

        // 「现在拉！」：窗口内、到了建议拉起点；叠加层的竖线按 300 ms 亮/暗闪
        status.PullCue = status.Phase == "ready" &&
                         status.SecondsToPull.HasValue && status.SecondsToPull.Value <= 0.05;
        status.BlinkOn = status.PullCue &&
                         (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond / 300) % 2 == 0;

        return status;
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
            PayloadAircraft = _payload?.Aircraft ?? "",
            PayloadClsids = _payload?.Stations?.Select(s => s.Clsid).ToArray() ?? Array.Empty<string>(),
            Aircraft = _aircraft ?? "",
            Ccrp = _mode == CcipMode.Toss ? _ccrpStatus : null,
        };
        try { StatusChanged?.Invoke(this, status); }
        catch (Exception ex) { Log.Error("CCIP 状态回调异常", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_previewTimer != null)
        {
            _previewTimer.Stop();
            _previewTimer.Dispose();
            _previewTimer = null;
        }
        Stop();
    }
}
