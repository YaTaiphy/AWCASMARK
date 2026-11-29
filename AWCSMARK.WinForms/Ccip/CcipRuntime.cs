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

    public void Start(Weapon weapon, double fovDeg, FuzeSettings fuze = null)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(CcipRuntime));
        if (_running) return;

        _weapon = weapon;
        _fovDeg = ClampFov(fovDeg);
        _fuze = fuze ?? new FuzeSettings();
        _state = null;
        _terrain = new TerrainField();
        _aircraft = "";
        _reason = "等待 DCS 数据（UDP 42700）…";
        _warning = false;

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
        Log.Info($"CCIP 开始：武器 {weapon?.Key}，FOV {_fovDeg:F0}°");
        Publish();
    }

    /// <summary>停止：关定时器、监听、叠加层。</summary>
    public void Stop()
    {
        if (!_running && _listener == null && _overlay == null) return;
        _running = false;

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
        var status = new CcipStatus
        {
            Running = _running,
            HasState = _state != null,
            OverlayAttached = _overlay != null && _overlay.Attached,
            Line1 = _running ? _reason : "未开始",
            Line2 = _running ? _overlayNote : "",
            Warning = _running && _warning,
            FovDeg = _running && _liveFovKnown ? _liveFov : null,
            FovSource = _running ? _liveFovSource : "",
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
