using System.Globalization;
using System.Text;
using AWCSMARK.Ccip;
using AWCSMARK.Core;

namespace AWCSMARK.Ui;

/// <summary>
/// 「投弹」页：CCIP（俯冲准星）与抛投（上抛投弹）两种模式。
/// 输入区放进可滚动面板（滚轮上下滑），底部固定「开始」和实时读数。
/// </summary>
public sealed class CcipPage : Control
{
    private const int WmMouseWheel = 0x020A;

    private readonly AppConfig _config;
    private readonly CcipRuntime _runtime;

    // ---- 固定头部 ----
    private readonly Label _title;
    private readonly Label _subtitle;
    private readonly ComboBox _modeCombo;

    // ---- 滚动区 ----
    private readonly Panel _scroll;
    private readonly GroupBox _weaponGroup;
    private readonly ThemeComboBox _weaponCombo;
    private readonly Label _weaponStatus;
    private readonly ThemeButton _detectButton;
    private readonly GroupBox _cameraGroup;
    private readonly Label _fovLabel;
    private readonly TextBox _fovBox;
    private readonly Label _fovUnit;
    private readonly GroupBox _fuzeGroup;
    private readonly ComboBox _fuzeMode;
    private readonly TextBox _fuzeValue;
    private readonly Label _fuzeUnit;
    private readonly GroupBox _targetGroup;
    private readonly TextBox _targetX;
    private readonly TextBox _targetZ;
    private readonly TextBox _targetAlt;
    private readonly ComboBox _altUnit;
    private readonly TextBox _offsetBox;
    private readonly ThemeButton _useHereButton;
    private readonly GroupBox _tossGroup;
    private readonly TextBox _angleBox;
    private readonly TextBox _pullBox;
    private readonly TextBox _leadBox;
    private readonly Label _tossHint;
    // ---- CCRP 控件（抛投模式的引导）----
    private readonly ComboBox _refCombo;
    private readonly Button _pickButton;
    private readonly Label _pickLabel;
    private readonly Label _optimalLabel;
    private readonly Button _fillOptimalButton;
    private CcrpStatus _lastCcrp;
    private readonly TargetPicker _targetPicker;
    private readonly GroupBox _windGroup;
    private readonly TextBox _windDir0;
    private readonly TextBox _windDir500;
    private readonly TextBox _windDir2000;
    private readonly TextBox _windDir8000;
    private readonly TextBox _windSurface;
    private readonly TextBox _wind500;
    private readonly TextBox _wind2000;
    private readonly TextBox _wind8000;

    // ---- 固定底部 ----
    private readonly ThemeButton _startButton;
    private readonly Label _line1;
    private readonly Label _line2;
    private readonly Label _tossLine1;
    private readonly Label _tossLine2;
    private readonly Label _diagnostic;

    private IReadOnlyList<Weapon> _weapons = Array.Empty<Weapon>();
    private bool _running;
    private CcipMode _mode = CcipMode.Ccip;
    private bool _altUnitFeet;
    private bool _wheelFilterAdded;
    private bool _reordering;
    private string _orderSig = "";
    private readonly HashSet<string> _mountedKeys = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>钩子送来的游戏实时 FOV（度）；null = 没有。</summary>
    private double? _hookFov;

    public CcipPage(AppConfig config)
    {
        _config = config ?? AppConfig.Instance;
        _runtime = new CcipRuntime(_config);
        _runtime.StatusChanged += (_, status) => ApplyStatus(status);

        // 地图取点：取样来自运行时的相机位置（F10 里是地图焦点）
        _targetPicker = new TargetPicker(() =>
        {
            if (_runtime.TryPickTarget(out double px, out double pz, out double palt, out string why))
                return (true, px, pz, palt, "");
            return (false, 0.0, 0.0, 0.0, string.IsNullOrEmpty(why) ? "没取到" : why);
        });
        _targetPicker.Picked += (px, pz, palt) => ApplyPickedTarget(px, pz, palt);
        _targetPicker.Failed += reason =>
        {
            if (_pickLabel != null) _pickLabel.Text = string.IsNullOrEmpty(reason) ? "取点失败" : reason;
            Log.Warn("地图取点失败：" + reason);
        };

        BackColor = Theme.WindowBackground;
        Dock = DockStyle.Fill;
        Visible = false;

        _title = Theme.MakeLabel("投弹", Theme.AccentGreen, 13f, FontStyle.Bold);
        _subtitle = Theme.MakeLabel(
            "CCIP：按 MilSight 弹道实时解算落点；抛投：上抛投弹的拉起/投放提示",
            Theme.CaptionColor, 8.25f);

        // 模式固定在标题行，不随内容滚动
        _modeCombo = Theme.MakeComboBox(150);
        _modeCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _modeCombo.Items.AddRange(new object[] { "CCIP（俯冲瞄准）", "抛投（上抛投弹）" });
        _modeCombo.SelectedIndex = 0;
        _modeCombo.SelectedIndexChanged += (_, _) => OnModeChanged();

        _scroll = new Panel
        {
            AutoScroll = true,
            BackColor = Theme.WindowBackground,
            TabStop = false,
        };

        // ---- 武器 ----
        _weaponGroup = Theme.MakeGroupBox("武器", 62);
        _weaponCombo = Theme.MakeComboBox(280);
        _weaponCombo.DropDownStyle = ComboBoxStyle.DropDown;
        // 搜索由我们自己接管：子串匹配（任意位置）+ 中文/型号/类别/机型
        _weaponCombo.AutoCompleteMode = AutoCompleteMode.None;
        _weaponCombo.AutoCompleteSource = AutoCompleteSource.None;
        _weaponCombo.MaxDropDownItems = 18;
        _weaponCombo.DropDownWidth = 520;
        _weaponCombo.IntegralHeight = false;
        _weaponCombo.SelectedIndexChanged += (_, _) => OnWeaponChanged();
        _weaponCombo.TextUpdate += (_, _) => RebuildWeaponFilter();
        // 点开下拉时不改写输入框内容（很多输入被“吃掉”就是这里造成的）
        _weaponCombo.DropDown += (_, _) =>
        {
            if (_weaponCombo.Text.Length > 0 && _weaponCombo.Items.Count == 0)
                RebuildWeaponFilter();
        };
        _weaponCombo.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                if (_weaponCombo.SelectedIndex < 0 && _weaponCombo.Items.Count > 0)
                    _weaponCombo.SelectedIndex = 0;
                e.Handled = true;
            }
        };
        _weaponStatus = Theme.MakeLabel("", Theme.CaptionColor, 8.25f);
        _detectButton = Theme.MakeButton("检测挂载", 90);
        _detectButton.Click += (_, _) => DetectPayload();
        _weaponGroup.Controls.Add(_weaponCombo);
        _weaponGroup.Controls.Add(_weaponStatus);
        _weaponGroup.Controls.Add(_detectButton);

        // ---- 相机（仅 CCIP）----
        _cameraGroup = Theme.MakeGroupBox("相机", 48);
        _fovLabel = Theme.MakeLabel("FOV", Theme.TextColor, 9f);
        _fovBox = MakeNumBox("60");
        _fovUnit = Theme.MakeLabel("度（水平；游戏值优先，手填兜底）", Theme.CaptionColor, 8.25f);
        _fovBox.PlaceholderText = "兜底 FOV";
        _cameraGroup.Controls.Add(_fovLabel);
        _cameraGroup.Controls.Add(_fovBox);
        _cameraGroup.Controls.Add(_fovUnit);

        // ---- 引信（集束弹可编辑时）----
        _fuzeGroup = Theme.MakeGroupBox("引信", 48);
        _fuzeMode = Theme.MakeComboBox(70);
        _fuzeMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _fuzeMode.Items.AddRange(new object[] { "时间", "高度" });
        _fuzeMode.SelectedIndex = 0;
        _fuzeValue = MakeNumBox("");
        _fuzeUnit = Theme.MakeLabel("", Theme.CaptionColor, 8.25f);
        _fuzeGroup.Controls.Add(_fuzeMode);
        _fuzeGroup.Controls.Add(_fuzeValue);
        _fuzeGroup.Controls.Add(_fuzeUnit);
        _fuzeGroup.Visible = false;

        // ---- 目标 ----
        _targetGroup = Theme.MakeGroupBox("目标（X/Z 世界坐标 · 海拔 MSL）", 78);
        Label targetXLabel = Theme.MakeLabel("X", Theme.CaptionColor, 8.5f);
        Label targetZLabel = Theme.MakeLabel("Z", Theme.CaptionColor, 8.5f);
        Label targetAltLabel = Theme.MakeLabel("海拔", Theme.CaptionColor, 8.5f);
        _targetX = MakeNumBox("");
        _targetZ = MakeNumBox("");
        _targetAlt = MakeNumBox("");
        _altUnit = Theme.MakeComboBox(52);
        _altUnit.DropDownStyle = ComboBoxStyle.DropDownList;
        _altUnit.Items.AddRange(new object[] { "米", "英尺" });
        _altUnit.SelectedIndex = 0;
        _altUnit.SelectedIndexChanged += (_, _) => OnAltUnitChanged();
        Label offsetLabel = Theme.MakeLabel("靠前", Theme.CaptionColor, 8.5f);
        _offsetBox = MakeNumBox("0");
        Label offsetUnit = Theme.MakeLabel("m", Theme.CaptionColor, 8.5f);
        _useHereButton = Theme.MakeButton("以当前位置为目标", 150);
        _useHereButton.Click += (_, _) => UseCurrentPositionAsTarget();

        _targetGroup.Controls.Add(targetXLabel);
        _targetGroup.Controls.Add(targetZLabel);
        _targetGroup.Controls.Add(targetAltLabel);
        _targetGroup.Controls.Add(_targetX);
        _targetGroup.Controls.Add(_targetZ);
        _targetGroup.Controls.Add(_targetAlt);
        _targetGroup.Controls.Add(_altUnit);
        _targetGroup.Controls.Add(offsetLabel);
        _targetGroup.Controls.Add(_offsetBox);
        _targetGroup.Controls.Add(offsetUnit);
        _targetGroup.Controls.Add(_useHereButton);

        // ---- CCRP（抛投）----
        _tossGroup = Theme.MakeGroupBox("CCRP（抛投）", 110);
        Label angleLabel = Theme.MakeLabel("参考上抛角", Theme.CaptionColor, 8.5f);
        _angleBox = MakeNumBox("30");
        Label angleUnit = Theme.MakeLabel("°", Theme.CaptionColor, 8.5f);
        Label refLabel = Theme.MakeLabel("基准", Theme.CaptionColor, 8.5f);

        _refCombo = Theme.MakeComboBox(96);
        _refCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _refCombo.Items.AddRange(new object[] { "机头", "速度矢量" });
        _refCombo.SelectedIndex = string.Equals(_config.CcrpReference, "vel", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _refCombo.SelectedIndexChanged += (_, _) =>
        {
            _config.CcrpReference = _refCombo.SelectedIndex == 1 ? "vel" : "nose";
            try { _config.SaveToDisk(); } catch (Exception) { }
        };

        _pickButton = Theme.MakeButton("地图取点", 110);
        _pickButton.Click += (_, _) => TogglePickTarget();
        _pickLabel = Theme.MakeLabel("F10 里把目标拖到屏幕中心，再点一次取样", Theme.CaptionColor, 8.25f);

        _optimalLabel = Theme.MakeLabel("最优角 — / 最大射程 —", Theme.CaptionColor, 8.5f);
        _fillOptimalButton = Theme.MakeButton("填入", 64);
        _fillOptimalButton.Click += (_, _) => FillOptimalAngle();

        // 退役的控件：保留字段（ReadToss 仍会读），但不挂到界面上
        _pullBox = MakeNumBox("");
        _leadBox = MakeNumBox("0.0");
        _tossHint = Theme.MakeLabel("", Theme.CaptionColor, 8.25f);

        _tossGroup.Controls.Add(angleLabel);
        _tossGroup.Controls.Add(_angleBox);
        _tossGroup.Controls.Add(angleUnit);
        _tossGroup.Controls.Add(refLabel);
        _tossGroup.Controls.Add(_refCombo);
        _tossGroup.Controls.Add(_pickButton);
        _tossGroup.Controls.Add(_pickLabel);
        _tossGroup.Controls.Add(_optimalLabel);
        _tossGroup.Controls.Add(_fillOptimalButton);

        // ---- 风（对应 DCS 天气面板 4 层，每层独立风向 + 风速）----
        _windGroup = Theme.MakeGroupBox("风（DCS 天气 4 层 · 每层风向/风速 · 层间矢量插值）", 96);
        _windDir0 = MakeNumBox("0");
        _windDir500 = MakeNumBox("0");
        _windDir2000 = MakeNumBox("0");
        _windDir8000 = MakeNumBox("0");
        _windSurface = MakeNumBox("0");
        _wind500 = MakeNumBox("0");
        _wind2000 = MakeNumBox("0");
        _wind8000 = MakeNumBox("0");
        _windGroup.Controls.Add(Theme.MakeLabel("地表", Theme.CaptionColor, 8.5f));   // 0
        _windGroup.Controls.Add(_windDir0);                                           // 1
        _windGroup.Controls.Add(Theme.MakeLabel("°", Theme.CaptionColor, 8.5f));      // 2
        _windGroup.Controls.Add(_windSurface);                                        // 3
        _windGroup.Controls.Add(Theme.MakeLabel("m/s", Theme.CaptionColor, 8.5f));    // 4
        _windGroup.Controls.Add(Theme.MakeLabel("500", Theme.CaptionColor, 8.5f));    // 5
        _windGroup.Controls.Add(_windDir500);                                         // 6
        _windGroup.Controls.Add(Theme.MakeLabel("°", Theme.CaptionColor, 8.5f));      // 7
        _windGroup.Controls.Add(_wind500);                                            // 8
        _windGroup.Controls.Add(Theme.MakeLabel("m/s", Theme.CaptionColor, 8.5f));    // 9
        _windGroup.Controls.Add(Theme.MakeLabel("2000", Theme.CaptionColor, 8.5f));   // 10
        _windGroup.Controls.Add(_windDir2000);                                        // 11
        _windGroup.Controls.Add(Theme.MakeLabel("°", Theme.CaptionColor, 8.5f));      // 12
        _windGroup.Controls.Add(_wind2000);                                           // 13
        _windGroup.Controls.Add(Theme.MakeLabel("m/s", Theme.CaptionColor, 8.5f));    // 14
        _windGroup.Controls.Add(Theme.MakeLabel("8000", Theme.CaptionColor, 8.5f));   // 15
        _windGroup.Controls.Add(_windDir8000);                                        // 16
        _windGroup.Controls.Add(Theme.MakeLabel("°", Theme.CaptionColor, 8.5f));      // 17
        _windGroup.Controls.Add(_wind8000);                                           // 18
        _windGroup.Controls.Add(Theme.MakeLabel("m/s", Theme.CaptionColor, 8.5f));    // 19        _windGroup.Visible = false;
        _targetGroup.Visible = false;
        _tossGroup.Visible = false;

        // ---- 底部 ----
        _startButton = Theme.MakeButton("开始", 150);
        _startButton.Click += (_, _) => ToggleRunning();

        _line1 = MakeFooterLabel("未开始", Theme.TextColor, 11f, FontStyle.Bold);
        _line2 = MakeFooterLabel("", Theme.CaptionColor, 8.5f, FontStyle.Regular);
        _tossLine1 = MakeFooterLabel("", Theme.TextColor, 9.5f, FontStyle.Bold);
        _tossLine2 = MakeFooterLabel("", Theme.TextColor, 9.5f, FontStyle.Bold);
        _diagnostic = MakeFooterLabel("", Theme.CaptionColor, 8.5f, FontStyle.Regular);
        _tossLine1.Visible = _tossLine2.Visible = _diagnostic.Visible = false;

        _scroll.Controls.Add(_weaponGroup);
        _scroll.Controls.Add(_cameraGroup);
        _scroll.Controls.Add(_fuzeGroup);
        _scroll.Controls.Add(_targetGroup);
        _scroll.Controls.Add(_tossGroup);
        _scroll.Controls.Add(_windGroup);

        Controls.Add(_scroll);
        Controls.Add(_title);
        Controls.Add(_subtitle);
        Controls.Add(_modeCombo);
        Controls.Add(_startButton);
        Controls.Add(_line1);
        Controls.Add(_line2);
        Controls.Add(_tossLine1);
        Controls.Add(_tossLine2);
        Controls.Add(_diagnostic);

        LoadWeapons();
        ApplyConfig();
        ApplyModeVisibility();

        // 常驻监听：开始之前就能拿到当前挂载，把挂载武器排到前面
        try { _runtime.StartPreview(); } catch (Exception ex) { Log.Warn("挂载预览启动失败: " + ex.Message); }
    }

    /// <summary>当前是否在跑（供主窗口判断，比如切简要模式前先停）。</summary>
    public bool Running => _running;

    // =========================================================================
    // 数据
    // =========================================================================

    /// <summary>把搜索辅助串挂到当前全部武器上（重建下拉时用）。</summary>
    private void RefreshWeaponItems()
    {
        _weaponCombo.BeginUpdate();
        try
        {
            _weaponCombo.Items.Clear();
            foreach (Weapon w in _weapons)
                _weaponCombo.Items.Add(new WeaponItem(w) { Availability = AvailabilityText(w) });
        }
        finally
        {
            _weaponCombo.EndUpdate();
        }
    }
    private void LoadWeapons()
    {
        try
        {
            _weapons = WeaponDb.Load();
        }
        catch (Exception ex)
        {
            Log.Error("CCIP 武器库载入失败", ex);
            _weapons = Array.Empty<Weapon>();
        }

        RefreshWeaponItems();
        if (_weaponCombo.Items.Count > 0) _weaponCombo.SelectedIndex = 0;
    }

    private void ApplyConfig()
    {
        string key = _config.CcipWeapon;
        if (!string.IsNullOrEmpty(key))
        {
            for (int i = 0; i < _weaponCombo.Items.Count; i++)
            {
                if (_weaponCombo.Items[i] is WeaponItem item &&
                    string.Equals(item.Weapon.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    _weaponCombo.SelectedIndex = i;
                    break;
                }
            }
        }

        double fov = _config.CcipFov;
        if (fov < 10.0 || fov > 170.0) fov = 60.0;
        _fovBox.Text = fov.ToString("F0", CultureInfo.InvariantCulture);

        _altUnitFeet = string.Equals(_config.TossAltUnit, "ft", StringComparison.OrdinalIgnoreCase);
        _altUnit.SelectedIndex = _altUnitFeet ? 1 : 0;
        UpdateUnitLabels();

        _targetX.Text = FormatCoord(_config.TossTargetX);
        _targetZ.Text = FormatCoord(_config.TossTargetZ);
        _targetAlt.Text = FormatCoord(AltToDisplay(_config.TossTargetAltM));
        _offsetBox.Text = _config.TossOffsetM.ToString("F0", CultureInfo.InvariantCulture);
        _angleBox.Text = Math.Clamp(_config.TossAngleDeg, 5.0, 60.0)
            .ToString("F0", CultureInfo.InvariantCulture);
        _pullBox.Text = _config.TossPullUseCurrent ? "" : FormatCoord(AltToDisplay(_config.TossPullHeightM));
        _leadBox.Text = Math.Clamp(_config.TossLeadSeconds, 0.0, 1.5)
            .ToString("F1", CultureInfo.InvariantCulture);

        _windDir0.Text = _config.WindFromDeg.ToString("F0", CultureInfo.InvariantCulture);
        _windDir500.Text = _config.WindFrom500Deg.ToString("F0", CultureInfo.InvariantCulture);
        _windDir2000.Text = _config.WindFrom2000Deg.ToString("F0", CultureInfo.InvariantCulture);
        _windDir8000.Text = _config.WindFrom8000Deg.ToString("F0", CultureInfo.InvariantCulture);
        _windSurface.Text = _config.WindSurfaceMps.ToString("F1", CultureInfo.InvariantCulture);
        _wind500.Text = _config.Wind500Mps.ToString("F1", CultureInfo.InvariantCulture);
        _wind2000.Text = _config.Wind2000Mps.ToString("F1", CultureInfo.InvariantCulture);
        _wind8000.Text = _config.Wind8000Mps.ToString("F1", CultureInfo.InvariantCulture);

        _mode = string.Equals(_config.CcipMode, "toss", StringComparison.OrdinalIgnoreCase)
            ? CcipMode.Toss
            : CcipMode.Ccip;
        _modeCombo.SelectedIndex = _mode == CcipMode.Toss ? 1 : 0;

        OnWeaponChanged();
    }

    private Weapon CurrentWeapon =>
        _weaponCombo.SelectedItem is WeaponItem item ? item.Weapon : null;

    private double CurrentFov
    {
        get
        {
            if (TryParseNumber(_fovBox.Text, out double value) && value >= 10.0 && value <= 170.0)
            {
                return value;
            }
            return 60.0;
        }
    }

    /// <summary>最近一帧飞机状态（给「靶眼取点」等其他页面用）。</summary>
    public AircraftState LastState => _runtime?.LastState;

    /// <summary>
    /// 由主窗口把钩子里的实时 FOV（<c>DCS.getCurrentFOV</c>）送进来；null = 失效，
    /// 之后投影退回导出值 / 手填值。手填框仍然有效，只是被游戏实时值覆盖。
    /// </summary>
    public void SetHookFov(double? fovDeg)
    {
        _hookFov = fovDeg;
        _runtime.SetHookFov(fovDeg);
    }

    /// <summary>
    /// 「检测挂载」：确保预览监听在跑，重新按机型/挂载排序，并把结果写进武器状态行。
    /// 解决「没点开始就不知道有没有收到挂载」「点了开始武器又不可选」的问题。
    /// </summary>
    private void DetectPayload()
    {
        try { _runtime.StartPreview(); }
        catch (Exception ex) { Log.Warn("检测挂载失败: " + ex.Message); }

        _orderSig = "";
        CcipProtocol.PayloadFrame payload = _runtime.LastPayload;
        AircraftState state = _runtime.LastState;
        string aircraft = payload?.Aircraft;
        if (string.IsNullOrEmpty(aircraft)) aircraft = state?.Aircraft ?? "";
        int count = payload?.Stations?.Length ?? 0;

        if (count > 0)
        {
            _weaponStatus.Text = string.Format(CultureInfo.InvariantCulture,
                "已检测：{0}，{1} 个挂载", aircraft, count);
            _weaponStatus.ForeColor = Theme.AccentGreen;
        }
        else if (!string.IsNullOrEmpty(aircraft))
        {
            _weaponStatus.Text = "已检测：" + aircraft + "（无挂载帧，按机型匹配机炮）";
            _weaponStatus.ForeColor = Theme.AccentGreen;
        }
        else
        {
            _weaponStatus.Text = "未收到数据：确认导出脚本已加载、已进入座舱";
            _weaponStatus.ForeColor = Color.FromArgb(0xff, 0x88, 0x66);
        }

        ReorderWeapons(aircraft, payload?.Stations?.Select(s => s.Clsid).ToArray() ?? Array.Empty<string>());
        OnWeaponChanged();
    }

    private void OnWeaponChanged()
    {
        if (_reordering || _suppressFilter) return;
        Weapon weapon = CurrentWeapon;
        if (weapon == null)
        {
            _weaponStatus.Text = "武器库为空";
            return;
        }

        string status = CcipRuntime.StatusText(weapon.Status);
        string displayName = string.IsNullOrWhiteSpace(weapon.Zh) ? (weapon.Display ?? weapon.Key) : weapon.Zh;
        _weaponStatus.Text = "状态：" + status + "   " + displayName;

        // 引信：只对炸弹有意义（集束弹 = 开舱；普通弹 = 空爆）。机炮/火箭没有可设定的引信，
        // 求解器也不会读它。DCS 里时序写死的（FuzeMode=fixed，如 BLG-66）只读。
        bool isCluster = weapon.Cluster != null;
        bool canEditFuze = !isCluster ? weapon.Kind == "bomb" && weapon.FuzeMode != "fixed"
                                      : weapon.FuzeMode != "fixed";
        _fuzeGroup.Visible = canEditFuze;
        _fuzeUnit.Text = isCluster ? "秒后布撒（高度模式=米开舱）" : "秒后起爆（高度模式=米空爆）";
        if (canEditFuze)
        {
            _fuzeMode.SelectedIndex = 0;
            _fuzeValue.Text = isCluster
                ? (weapon.Cluster.OpenDelay > 0.0 ? weapon.Cluster.OpenDelay : 1.0)
                    .ToString("F1", CultureInfo.InvariantCulture)
                : "";   // 普通弹默认无引信 = 触地起爆
        }
        _weaponStatus.ForeColor = weapon.Status is "validated" or "calibrated" or "ok"
            ? Theme.AccentGreen
            : Color.FromArgb(0xff, 0xcc, 0x66);

        LayoutControls();
    }

    private void OnModeChanged()
    {
        _mode = _modeCombo.SelectedIndex == 1 ? CcipMode.Toss : CcipMode.Ccip;
        ApplyModeVisibility();
    }

    private void ApplyModeVisibility()
    {
        if (_running) return;

        bool toss = _mode == CcipMode.Toss;
        _cameraGroup.Visible = !toss;
        _targetGroup.Visible = toss;
        _tossGroup.Visible = toss;
        _windGroup.Visible = toss;

        _line1.Visible = !toss;
        _line2.Visible = !toss;
        _tossLine1.Visible = toss;
        _tossLine2.Visible = toss;
        _diagnostic.Visible = toss;

        _title.Text = toss ? "投弹（抛投）" : "投弹（CCIP）";

        LayoutControls();
    }

    // =========================================================================
    // 开始 / 停止
    // =========================================================================

    private void ToggleRunning()
    {
        if (_running) StopRun();
        else StartRun();
    }

    public void StartRun()
    {
        if (_running) return;

        Weapon weapon = CurrentWeapon;
        if (weapon == null)
        {
            ShowProblem("没有可用武器（weapons.json 载入失败）");
            return;
        }

        double fov = CurrentFov;
        FuzeSettings fuze = ReadFuze();

        TossSettings toss = null;
        if (_mode == CcipMode.Toss)
        {
            toss = ReadTossSettings(out string problem);
            if (toss == null)
            {
                ShowProblem(problem);
                return;
            }
            toss.FreezeAim(_runtime.LastState);
            SaveTossConfig(toss);
        }
        else if (weapon.Kind != "bomb")
        {
            _line1.Text = "当前选择不是炸弹，结果仅供参考";
        }

        _config.CcipWeapon = weapon.Key;
        _config.CcipFov = fov;
        _config.CcipMode = _mode == CcipMode.Toss ? "toss" : "ccip";

        try
        {
            _runtime.Start(weapon, fov, fuze, _mode, toss);
        }
        catch (Exception ex)
        {
            Log.Error("CCIP 启动失败", ex);
            ShowProblem("启动失败：" + ex.Message);
            return;
        }

        _running = true;
        _startButton.Text = "停止";
        SetInputsEnabled(false);
        if (_mode == CcipMode.Toss)
        {
            _tossLine1.Text = "等待 DCS 数据…";
            _tossLine2.Text = "";
            _diagnostic.Text = "";
        }
        else
        {
            _line1.Text = "等待 DCS 数据（UDP 42700）…";
            _line2.Text = "";
        }
    }

    public void StopRun()
    {
        _runtime.Stop();
        _running = false;
        _startButton.Text = "开始";
        SetInputsEnabled(true);
        _fovUnit.Text = "度（水平；游戏值优先，手填兜底）";
        _fovUnit.ForeColor = Theme.CaptionColor;
        if (_mode == CcipMode.Toss)
        {
            _tossLine1.Text = "已停止";
            _tossLine2.Text = "";
            _diagnostic.Text = "";
        }
        else
        {
            _line1.Text = "已停止";
            _line1.ForeColor = Theme.TextColor;
            _line2.Text = "";
        }
    }

    private void SetInputsEnabled(bool enabled)
    {
        _weaponCombo.Enabled = enabled;
        _fovBox.Enabled = enabled;
        _modeCombo.Enabled = enabled;
        _fuzeMode.Enabled = enabled;
        _fuzeValue.Enabled = enabled;
        _targetX.Enabled = enabled;
        _targetZ.Enabled = enabled;
        _targetAlt.Enabled = enabled;
        _altUnit.Enabled = enabled;
        _offsetBox.Enabled = enabled;
        _useHereButton.Enabled = enabled;
        _angleBox.Enabled = enabled;
        _pullBox.Enabled = enabled;
        _leadBox.Enabled = enabled;
        _windDir0.Enabled = enabled;
        _windDir500.Enabled = enabled;
        _windDir2000.Enabled = enabled;
        _windDir8000.Enabled = enabled;
        _windSurface.Enabled = enabled;
        _wind500.Enabled = enabled;
        _wind2000.Enabled = enabled;
        _wind8000.Enabled = enabled;
    }

    private FuzeSettings ReadFuze()
    {
        if (!_fuzeGroup.Visible) return null;
        if (!TryParseNumber(_fuzeValue.Text, out double value) || value <= 0.0) return null;
        return new FuzeSettings
        {
            Mode = _fuzeMode.SelectedIndex == 1 ? "height" : "time",
            Value = value,
        };
    }

    private TossSettings ReadTossSettings(out string problem)
    {
        problem = "";

        if (!TryParseNumber(_targetX.Text, out double targetX) ||
            !TryParseNumber(_targetZ.Text, out double targetZ))
        {
            problem = "目标 X / Z 不是有效数字";
            return null;
        }
        if (!TryParseNumber(_targetAlt.Text, out double altDisplay))
        {
            problem = "目标海拔不是有效数字";
            return null;
        }

        double targetAlt = DisplayToAlt(altDisplay);
        if (targetAlt < -1000.0 || targetAlt > 9000.0)
        {
            problem = "目标海拔超出范围（-1000…9000 m）";
            return null;
        }

        if (!TryParseNumber(_angleBox.Text, out double angle) || angle < 5.0 || angle > 60.0)
        {
            problem = "上抛角应在 5°…60°";
            return null;
        }

        double pull = double.NaN;
        if (!string.IsNullOrWhiteSpace(_pullBox.Text))
        {
            if (!TryParseNumber(_pullBox.Text, out double pullDisplay))
            {
                problem = "拉起高度不是有效数字";
                return null;
            }
            pull = DisplayToAlt(pullDisplay);
            if (pull <= targetAlt + 100.0)
            {
                problem = "拉起高度必须比目标海拔高 100 m 以上";
                return null;
            }
        }

        if (!TryParseNumber(_offsetBox.Text, out double offset) || offset < 0.0 || offset > 2000.0)
        {
            problem = "靠前距离应在 0…2000 m";
            return null;
        }

        if (!TryParseNumber(_leadBox.Text, out double lead) || lead < 0.0 || lead > 1.5)
        {
            problem = "提前量应在 0…1.5 s";
            return null;
        }

        var wind = new WindProfile
        {
            SurfaceFromDeg = ReadWind(_windDir0, 0.0),
            At500FromDeg = ReadWind(_windDir500, _config.WindFrom500Deg),
            At2000FromDeg = ReadWind(_windDir2000, _config.WindFrom2000Deg),
            At8000FromDeg = ReadWind(_windDir8000, _config.WindFrom8000Deg),
        };
        if (TryParseNumber(_windSurface.Text, out double w0)) wind.SurfaceMps = ClampWind(w0);
        if (TryParseNumber(_wind500.Text, out double w500)) wind.At500Mps = ClampWind(w500);
        if (TryParseNumber(_wind2000.Text, out double w2000)) wind.At2000Mps = ClampWind(w2000);
        if (TryParseNumber(_wind8000.Text, out double w8000)) wind.At8000Mps = ClampWind(w8000);

        return new TossSettings
        {
            TargetX = targetX,
            TargetZ = targetZ,
            TargetAltitudeM = targetAlt,
            AngleDeg = angle,
            PullHeightM = pull,
            OffsetM = offset,
            LeadSeconds = lead,
            Wind = wind,
        };
    }

    private void SaveTossConfig(TossSettings toss)
    {
        _config.TossTargetX = toss.TargetX;
        _config.TossTargetZ = toss.TargetZ;
        _config.TossTargetAltM = toss.TargetAltitudeM;
        _config.TossAngleDeg = toss.AngleDeg;
        _config.TossPullUseCurrent = !double.IsFinite(toss.PullHeightM);
        _config.TossPullHeightM = double.IsFinite(toss.PullHeightM) ? toss.PullHeightM : _config.TossPullHeightM;
        _config.TossOffsetM = toss.OffsetM;
        _config.TossLeadSeconds = toss.LeadSeconds;
        _config.TossAltUnit = _altUnitFeet ? "ft" : "m";
        _config.WindSurfaceMps = toss.Wind.SurfaceMps;
        _config.Wind500Mps = toss.Wind.At500Mps;
        _config.Wind2000Mps = toss.Wind.At2000Mps;
        _config.Wind8000Mps = toss.Wind.At8000Mps;
        _config.WindFromDeg = toss.Wind.SurfaceFromDeg;
        _config.WindFrom500Deg = toss.Wind.At500FromDeg;
        _config.WindFrom2000Deg = toss.Wind.At2000FromDeg;
        _config.WindFrom8000Deg = toss.Wind.At8000FromDeg;

        try { _config.SaveToDisk(); }
        catch (Exception ex) { Log.Warn("保存抛投配置失败: " + ex.Message); }
    }

    private void UseCurrentPositionAsTarget()
    {
        AircraftState state = _runtime.LastState;
        if (state == null)
        {
            ShowProblem("还没有 DCS 数据，稍后再试");
            return;
        }

        _targetX.Text = FormatCoord(state.Pos.X);
        _targetZ.Text = FormatCoord(state.Pos.Z);

        double? ground = state.Ground;
        if (!ground.HasValue && state.Msl.HasValue && state.Agl.HasValue)
        {
            ground = state.Msl.Value - state.Agl.Value;
        }
        if (ground.HasValue) _targetAlt.Text = FormatCoord(AltToDisplay(ground.Value));

        if (string.IsNullOrWhiteSpace(_pullBox.Text) && state.Msl.HasValue)
        {
            _pullBox.Text = FormatCoord(AltToDisplay(state.Msl.Value));
        }
    }

    private void ShowProblem(string text)
    {
        if (_mode == CcipMode.Toss)
        {
            _diagnostic.Text = text ?? "";
            _diagnostic.ForeColor = Color.FromArgb(0xff, 0x88, 0x66);
        }
        else
        {
            _line1.Text = text ?? "";
        }
    }

    /// <summary>主窗口关闭时调用：先停运行（关叠加层/端口），再释放运行时。</summary>
    public void Shutdown()
    {
        try
        {
            if (_running) StopRun();
        }
        catch (Exception ex)
        {
            Log.Warn("关闭投弹页时停止 CCIP 失败: " + ex.Message);
        }
        _runtime.Dispose();
    }

    private void ApplyStatus(CcipStatus status)
    {
        if (IsDisposed) return;

        // 没点开始也要按机型/挂载排序（预览帧只带这两样）
        string aircraft = !string.IsNullOrEmpty(status.PayloadAircraft) ? status.PayloadAircraft : status.Aircraft;
        string[] clsids = status.PayloadClsids ?? Array.Empty<string>();
        ReorderWeapons(aircraft, clsids);

        if (!status.Running && !_running) return;

        // 「当前 FOV」在 CCIP / 抛投两种模式下都要刷新
        ApplyFovLabel(status);

        if (status.Mode == CcipMode.Toss)
        {
            ApplyCcrpStatus(status);
            return;
        }

        _line1.Text = status.Line1 ?? "";
        _line1.ForeColor = status.Warning
            ? Color.FromArgb(0xff, 0x88, 0x66)
            : Theme.AccentGreen;
        _line2.Text = status.Line2 ?? "";
        _line2.ForeColor = Theme.CaptionColor;
    }

    /// <summary>「当前 FOV」文本：游戏实时值绿色，手填兜底灰色。</summary>
    private void ApplyFovLabel(CcipStatus status)
    {
        if (!status.Running) return;

        if (!status.FovDeg.HasValue)
        {
            _fovUnit.Text = "当前 FOV —（等待数据）";
            _fovUnit.ForeColor = Theme.CaptionColor;
            return;
        }

        double live = status.FovDeg.Value;
        string source = status.FovSource == "hook" ? "游戏"
            : status.FovSource == "export" ? "导出"
            : "手填";
        bool authoritative = status.FovSource != "manual";
        _fovUnit.Text = authoritative && Math.Abs(CurrentFov - live) >= 0.5
            ? string.Format(CultureInfo.InvariantCulture,
                "当前 {0:F1}°（{1}，已覆盖手填 {2:F0}）", live, source, CurrentFov)
            : string.Format(CultureInfo.InvariantCulture, "当前 {0:F1}°（{1}）", live, source);
        _fovUnit.ForeColor = authoritative ? Theme.AccentGreen : Theme.CaptionColor;
    }

    /// <summary>CCRP 状态：所需俯仰 / 横向 / LOCK / 可释放 / 包线 / 最优角。</summary>
    private void ApplyCcrpStatus(CcipStatus status)
    {
        CcrpStatus c = status?.Ccrp;
        _lastCcrp = c;

        if (c == null)
        {
            _tossLine1.Text = "等待 CCRP 解算…";
            _tossLine2.Text = "";
            _diagnostic.Text = "";
            return;
        }

        if (c.Preview)
        {
            _tossLine1.Text = string.Format(CultureInfo.InvariantCulture,
                "偏航 {0:+0.0;-0.0;0.0}°   提前引导 {1:F1} s（尚不可释放）",
                c.HeadingErrorDeg, c.LeadS);
        }
        else if (!c.Valid)
        {
            string entry = double.IsFinite(c.EnvEntryS) && c.EnvEntryS > 0.0
                ? string.Format(CultureInfo.InvariantCulture, "   进入包线 {0:F1} s", c.EnvEntryS)
                : "";
            _tossLine1.Text = string.Format(CultureInfo.InvariantCulture,
                "偏航 {0:+0.0;-0.0;0.0}°{1}   {2}",
                c.HeadingErrorDeg, entry, string.IsNullOrEmpty(c.Reason) ? "求解中…" : c.Reason);
        }
        else
        {
            _tossLine1.Text = string.Format(CultureInfo.InvariantCulture,
                "所需俯仰 {0:+0.0;-0.0;0.0}°   偏航 {1:+0.0;-0.0;0.0}°   距离 {2:F0} m",
                c.PitchDeg, c.HeadingErrorDeg, c.RangeM);
        }

        if (c.Valid && !c.Preview)
        {
            string tag = c.CanRelease
                ? string.Format(CultureInfo.InvariantCulture, "投放！ 窗口≈{0:F1}s", c.WindowS)
                : (c.Aligned ? "LOCK" : "");
            string countdown = double.IsFinite(c.CountdownS)
                ? string.Format(CultureInfo.InvariantCulture, "投放倒数 {0:F1}s", c.CountdownS)
                : "投放倒数 —";
            _tossLine2.Text = string.Format(CultureInfo.InvariantCulture,
                "{0}   质量 {1:F0}%   包线 {2:F0}–{3:F0} m   {4}",
                countdown, c.QualityPct, c.EnvLoM, c.EnvHiM, tag);
            _tossLine2.ForeColor = c.CanRelease ? Theme.AccentGreen : Theme.TextColor;
        }
        else
        {
            _tossLine2.Text = string.Format(CultureInfo.InvariantCulture,
                "目标海拔 {0:F0} m   本机 {1:F0} m   {2}",
                c.TargetAltM, c.OwnAltM, c.Reason ?? "");
            _tossLine2.ForeColor = Theme.TextColor;
        }

        _diagnostic.Text = c.Preview ? c.Reason : (c.Valid ? "" : c.Reason);
        _diagnostic.ForeColor = c.Preview ? Color.FromArgb(0xff, 0xcc, 0x66) : Theme.CaptionColor;

        if (c.OptimalRangeM > 0.0)
        {
            _optimalLabel.Text = string.Format(CultureInfo.InvariantCulture,
                "最优 {0:F1}° / 最大射程 {1:F2} km", c.OptimalPitchDeg, c.OptimalRangeM / 1000.0);
            _optimalLabel.ForeColor = Theme.AccentGreen;
        }
    }

    /// <summary>「地图取点」：第一次点进入取点态（显示屏幕中心准心），第二次点取样。</summary>
    private void TogglePickTarget()
    {
        _targetPicker?.Toggle();
        bool active = _targetPicker != null && _targetPicker.Active;
        _pickButton.Text = active ? "取样" : "地图取点";
        if (active) _pickLabel.Text = "F10 里把目标拖到屏幕中心，再点「取样」";
    }

    /// <summary>取点成功：写入目标框 + 配置。</summary>
    private void ApplyPickedTarget(double x, double z, double alt)
    {
        _targetX.Text = x.ToString("F0", CultureInfo.InvariantCulture);
        _targetZ.Text = z.ToString("F0", CultureInfo.InvariantCulture);
        _targetAlt.Text = alt.ToString("F0", CultureInfo.InvariantCulture);
        _config.TossTargetX = x;
        _config.TossTargetZ = z;
        _config.TossTargetAltM = alt;
        try { _config.SaveToDisk(); } catch (Exception) { }
        _pickLabel.Text = string.Format(CultureInfo.InvariantCulture,
            "已取点 X {0:F0} Z {1:F0} 海拔 {2:F0} m", x, z, alt);
    }

    /// <summary>把解算出来的最优上抛角填进输入框（只作参考）。</summary>
    private void FillOptimalAngle()
    {
        if (_lastCcrp == null || !(_lastCcrp.OptimalRangeM > 0.0))
        {
            _pickLabel.Text = "还没有最优角：等 CCRP 解算出结果";
            return;
        }
        _angleBox.Text = _lastCcrp.OptimalPitchDeg.ToString("F1", CultureInfo.InvariantCulture);
    }

    private void ApplyTossStatus(TossStatus toss)
    {
        if (toss == null) return;

        if (!toss.HasState || !toss.Valid)
        {
            _tossLine1.Text = toss.HasState ? "解算中…" : "等待 DCS 数据…";
            _tossLine2.Text = "";
            _diagnostic.Text = toss.Diagnostic ?? "";
            _diagnostic.ForeColor = toss.DiagnosticWarn
                ? Color.FromArgb(0xff, 0x88, 0x66)
                : Theme.CaptionColor;
            return;
        }

        double oneDegM = toss.RangeM * Math.Sin(Math.PI / 180.0);
        string side = Math.Abs(toss.HeadingErrorDeg) < 0.05
            ? "对正"
            : (toss.HeadingErrorDeg > 0.0 ? "右" : "左");
        _tossLine1.Text = string.Format(CultureInfo.InvariantCulture,
            "距离 {0:F0} m   航向差 {1:+0.0;-0.0;0.0}°（{2}）   1° ≈ {3:F0} m",
            toss.RangeM, toss.HeadingErrorDeg, side, oneDegM);

        string pull;
        if (toss.Phase == "release")
        {
            pull = "投放";
        }
        else if (toss.Phase == "past")
        {
            pull = "已过";
        }
        else if (toss.Phase == "pull")
        {
            pull = "爬升中";
        }
        else if (toss.SecondsToPull.HasValue)
        {
            pull = toss.SecondsToPull.Value <= 0.05
                ? "可以拉"
                : string.Format(CultureInfo.InvariantCulture, "拉起 {0:F1} s", toss.SecondsToPull.Value);
        }
        else
        {
            pull = string.Format(CultureInfo.InvariantCulture, "窗口 {0:F0}–{1:F0} m",
                toss.WindowNearM, toss.WindowFarM);
        }

        string countdown = toss.Countdown.HasValue
            ? string.Format(CultureInfo.InvariantCulture, "{0:F1} s", toss.Countdown.Value)
            : (toss.AlongErrorM > 12.0 ? "已过" : "—");
        _tossLine2.Text = string.Format(CultureInfo.InvariantCulture,
            "{0}   沿向 {1:+0;-0;0} m   横向 {2:+0;-0;0} m   倒数 {3}",
            pull, toss.AlongErrorM, toss.CrossErrorM, countdown);
        _tossLine2.ForeColor = toss.Fire ? Theme.AccentGreen : Theme.TextColor;

        string note = toss.Diagnostic ?? "";
        if (!toss.Fire && toss.Phase == "ready" && toss.SecondsToPull.HasValue &&
            toss.SecondsToPull.Value <= 0.05)
        {
            note = "现在拉！";
        }
        _diagnostic.Text = note;
        _diagnostic.ForeColor = toss.Fire || note == "现在拉！"
            ? Theme.AccentGreen
            : (toss.DiagnosticWarn ? Color.FromArgb(0xff, 0x88, 0x66) : Theme.CaptionColor);
    }

    // =========================================================================
    // 当前挂载优先
    // =========================================================================

    /// <summary>
    /// 按「当前机型的机炮 → 当前挂载（CLSID 匹配）→ 其它」重排下拉框。
    /// 挂载没变就完全不重建；选中项按 Key 还原。
    /// </summary>
    private void ReorderWeapons(string aircraft, string[] clsids)
    {
        if (_reordering || _weapons.Count == 0) return;
        string signature = (aircraft ?? "") + "|" + string.Join(";", clsids ?? Array.Empty<string>());
        if (signature == _orderSig) return;
        _orderSig = signature;

        string keep = CurrentWeapon?.Key ?? "";
        _mountedKeys.Clear();
        var ranked = new List<(int Rank, WeaponItem Item)>();
        foreach (Weapon weapon in _weapons)
        {
            int rank = 2;
            if (rank > 0 && weapon.Aircraft.Length > 0 && !string.IsNullOrEmpty(aircraft) &&
                Norm(weapon.Aircraft) == Norm(aircraft))
            {
                rank = 0;
            }
            if (rank > 1 && MatchesClsid(weapon, clsids)) rank = 1;
            if (rank <= 1) _mountedKeys.Add(weapon.Key);
            ranked.Add((rank, new WeaponItem(weapon) { Priority = rank <= 1, Availability = AvailabilityText(weapon) }));
        }

        _reordering = true;
        try
        {
            _weaponCombo.BeginUpdate();
            _weaponCombo.Items.Clear();
            foreach ((int _, WeaponItem item) in ranked.OrderBy(r => r.Rank))
            {
                _weaponCombo.Items.Add(item);
            }
            _weaponCombo.EndUpdate();
            RestoreWeaponSelection(keep);
        }
        finally
        {
            _reordering = false;
        }
        OnWeaponChanged();
    }

    // =========================================================================
    // 武器下拉搜索：子串匹配（任意位置），支持拼音/中文/型号/类别
    // =========================================================================
    private readonly List<Weapon> _weaponFiltered = new();

    /// <summary>「✈Su-25 MiG-29 …」这样的可用机型串，写在下拉项括号里也用于搜索。</summary>
    private string AvailabilityText(Weapon w)
    {
        if (w == null) return "";
        if (!string.IsNullOrWhiteSpace(w.Aircraft)) return "✈" + w.Aircraft.Replace(",", " ");
        return "";
    }

    private bool WeaponMatches(Weapon w, string q)
    {
        if (string.IsNullOrWhiteSpace(q)) return true;
        string[] words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string hay = string.Join(" ",
            w.Key, w.Display, w.Short, w.Zh,
            CcipRuntime.StatusText(w.Status), w.Category, w.WarheadKind, AvailabilityText(w));
        foreach (string word in words)
        {
            if (hay.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0) return false;
        }
        return true;
    }

    private bool _suppressFilter;
    private string _lastQuery = "";

    /// <summary>过滤并按「挂载优先 → 类别 → 口径」排序。</summary>
    private List<Weapon> FilterWeapons(string query)
    {
        var list = new List<Weapon>();
        foreach (Weapon w in _weapons ?? Array.Empty<Weapon>())
        {
            if (WeaponMatches(w, query)) list.Add(w);
        }
        list.Sort((a, b) =>
        {
            int pa = IsMountedFor(a) ? 0 : 1, pb = IsMountedFor(b) ? 0 : 1;
            if (pa != pb) return pa - pb;
            int ca = CategoryRank(a), cb = CategoryRank(b);
            if (ca != cb) return ca - cb;
            int cmp = b.Caliber.CompareTo(a.Caliber);
            if (cmp != 0) return cmp;
            return string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    private bool IsMountedFor(Weapon w) => _mountedKeys.Contains(w.Key);

    private static int CategoryRank(Weapon w) => w.Category switch
    {
        "rocket" => 0,
        "bomb" => 1,
        "cluster" => 2,
        "gun" => 3,
        _ => 4,
    };

    /// <summary>
    /// 按当前输入重建下拉项（任意位置子串匹配）。
    /// 关键：保留输入文本与光标位置——清空 Items 会让 ComboBox 把 Text 置空，必须显式还原。
    /// </summary>
    private void RebuildWeaponFilter()
    {
        if (_suppressFilter || _reordering) return;

        string query = _weaponCombo.Text ?? "";
        if (query == _lastQuery) return;

        // 用户刚在列表里选中一项（文本 == 该项显示文本）时不要按它再过滤一遍
        if (_weaponCombo.SelectedItem is WeaponItem picked &&
            string.Equals(query, picked.ToString(), StringComparison.Ordinal))
        {
            _lastQuery = query;
            return;
        }

        _lastQuery = query;
        int caret = _weaponCombo.SelectionStart;

        _suppressFilter = true;
        _reordering = true;
        try
        {
            List<Weapon> hits = FilterWeapons(query);
            _weaponCombo.BeginUpdate();
            try
            {
                _weaponCombo.Items.Clear();
                _weaponFiltered.Clear();
                int added = 0;
                foreach (Weapon w in hits)
                {
                    _weaponCombo.Items.Add(new WeaponItem(w)
                    {
                        Priority = IsMountedFor(w),
                        Availability = AvailabilityText(w),
                    });
                    _weaponFiltered.Add(w);
                    if (++added >= 300) break;
                }
            }
            finally
            {
                _weaponCombo.EndUpdate();
            }

            // 还原输入与光标（Clear() 之后 Text 变成空串，这就是“输入被覆盖”的根源）
            _weaponCombo.Text = query;
            _weaponCombo.SelectionStart = Math.Min(caret, query.Length);
            _weaponCombo.SelectionLength = 0;

            if (_weaponCombo.Focused && !_weaponCombo.DroppedDown && _weaponCombo.Items.Count > 0)
            {
                _weaponCombo.DroppedDown = true;
            }
        }
        finally
        {
            _suppressFilter = false;
            _reordering = false;
        }
    }
    private void RestoreWeaponSelection(string key)
    {
        if (!string.IsNullOrEmpty(key))
        {
            for (int i = 0; i < _weaponCombo.Items.Count; i++)
            {
                if (_weaponCombo.Items[i] is WeaponItem item &&
                    string.Equals(item.Weapon.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    _weaponCombo.SelectedIndex = i;
                    return;
                }
            }
        }
        if (_weaponCombo.SelectedIndex < 0 && _weaponCombo.Items.Count > 0) _weaponCombo.SelectedIndex = 0;
    }

    /// <summary>CLSID 是否对应这把武器：映射表 → 炮架名 → 可读名字 → 火箭吊舱家族。</summary>
    private static bool MatchesClsid(Weapon weapon, string[] clsids)
    {
        if (clsids == null || clsids.Length == 0) return false;
        string key = Norm(weapon.Key);
        string shortName = Norm(weapon.Short);
        string launcherKey = Norm(weapon.LauncherKey);
        foreach (string clsid in clsids)
        {
            string mapped = PayloadMap.WeaponKeyFor(clsid);
            if (mapped != null && string.Equals(mapped, weapon.Key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            string token = Norm(clsid);
            if (token.Length < 4) continue;
            if (key.Length >= 3 && token.Contains(key)) return true;
            if (shortName.Length >= 4 && token.Contains(shortName)) return true;
            // 火箭吊舱的 CLSID 里是吊舱名（LAU-3 / MATRA F1 / B-8M1），按家族匹配，不要把所有火箭都顶上来
            if (launcherKey.Length >= 4 && token.Contains(launcherKey)) return true;
            if (MatchesRocketFamily(weapon, token)) return true;
        }
        return false;
    }

    /// <summary>吊舱 CLSID → 火箭家族（LAU-3 只匹配 FFAR 家族，MATRA 只匹配 SNEB…）。</summary>
    private static bool MatchesRocketFamily(Weapon weapon, string token)
    {
        if (!weapon.IsRocket) return false;
        string name = Norm(weapon.Key) + Norm(weapon.Short) + Norm(weapon.Display);
        if (token.Contains("matra") || token.Contains("sneb")) return name.Contains("sneb");
        if (token.Contains("lau") || token.Contains("ffar") || token.Contains("hydra") || token.Contains("m260") || token.Contains("m261"))
        {
            return name.Contains("m151") || name.Contains("m156") || name.Contains("m257") || name.Contains("m274")
                || name.Contains("mk1") || name.Contains("mk5") || name.Contains("mk61") || name.Contains("wtu")
                || name.Contains("ffar") || name.Contains("hydra") || name.Contains("zuni") || name.Contains("wp");
        }
        if (token.Contains("b8")) return name.Contains("s8");
        if (token.Contains("ub32") || token.Contains("ub16") || token.Contains("s5")) return name.Contains("s5");
        if (token.Contains("b13")) return name.Contains("s13");
        return false;
    }

    private static string Norm(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    // =========================================================================
    // 单位 / 解析
    // =========================================================================

    private void OnAltUnitChanged()
    {
        bool feet = _altUnit.SelectedIndex == 1;
        if (feet == _altUnitFeet) return;

        ConvertBoxUnit(_targetAlt, _altUnitFeet);
        ConvertBoxUnit(_pullBox, _altUnitFeet);
        _altUnitFeet = feet;
        UpdateUnitLabels();
    }

    private void ConvertBoxUnit(TextBox box, bool wasFeet)
    {
        if (box == null || string.IsNullOrWhiteSpace(box.Text)) return;
        if (!TryParseNumber(box.Text, out double value)) return;

        double meters = wasFeet ? value * 0.3048 : value;
        box.Text = FormatCoord(AltToDisplay(meters));
    }

    private void UpdateUnitLabels()
    {
        _targetAlt.PlaceholderText = _altUnitFeet ? "ft" : "m";
        _pullBox.PlaceholderText = _altUnitFeet ? "ft（空=当前）" : "m（空=当前）";
    }

    private double AltToDisplay(double meters) => _altUnitFeet ? meters / 0.3048 : meters;

    private double DisplayToAlt(double value) => _altUnitFeet ? value * 0.3048 : value;

    private static double ReadWind(TextBox box, double fallback) =>
        TryParseNumber(box?.Text, out double value) ? value : fallback;

    private static double ClampWind(double value)
    {
        if (!double.IsFinite(value)) return 0.0;
        return Math.Clamp(value, 0.0, 40.0);
    }

    private static string FormatCoord(double value) =>
        value.ToString("F0", CultureInfo.InvariantCulture);

    private static bool TryParseNumber(string text, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string cleaned = text.Trim();
        if (cleaned.IndexOf('.') < 0) cleaned = cleaned.Replace(',', '.');
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    // =========================================================================
    // 布局（按 DeviceDpi 手算，跟主窗口一致）
    // =========================================================================

    private float UiScale => DeviceDpi / 96f;
    private int S(int value) => (int)Math.Round(value * UiScale);

    private TextBox MakeNumBox(string text)
    {
        TextBox box = Theme.MakeTextBox();
        box.Text = text;
        box.TextAlign = HorizontalAlignment.Center;
        return box;
    }

    private static Label MakeFooterLabel(string text, Color color, float size, FontStyle style)
    {
        Label label = Theme.MakeLabel(text, color, size, style);
        label.AutoSize = false;
        label.AutoEllipsis = true;
        label.TextAlign = ContentAlignment.MiddleLeft;
        return label;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_wheelFilterAdded)
        {
            Application.AddMessageFilter(new WheelFilter(this));
            _wheelFilterAdded = true;
        }
        LayoutControls();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutControls();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _wheelFilterAdded)
        {
            // 消息过滤器随页面一起撤掉，避免闭包住已释放的控件
            WheelFilter.RemoveAll();
            _wheelFilterAdded = false;
        }
        if (disposing)
        {
            try { _targetPicker?.Dispose(); } catch (Exception) { }
            try { _runtime?.Dispose(); } catch (Exception) { }
        }
        base.Dispose(disposing);
    }

    private void LayoutControls()
    {
        if (_title == null || _scroll == null) return;

        int pad = S(24);
        int width = Math.Max(S(260), Width - pad * 2);
        bool toss = _mode == CcipMode.Toss;

        int y = S(92);
        _title.Location = new Point(pad, y);
        _modeCombo.SetBounds(pad + width - S(160), y + S(1), S(150), S(24));
        y += S(22);

        // 抛投模式把副标题省掉，给滚动区多留一行
        _subtitle.Visible = !toss;
        if (!toss)
        {
            _subtitle.Location = new Point(pad, y);
            y += S(18);
        }

        int rows = toss ? 3 : 2;
        int footerHeight = S(26) + S(6) + rows * S(19) + S(4);

        _scroll.SetBounds(pad, y, width, Math.Max(S(48), Height - y - footerHeight - S(6)));
        LayoutContent(width);
        LayoutFooter(pad, width, footerHeight);
    }

    /// <summary>滚动区内部：按可见分组依次往下排，内容高度写进 AutoScrollMinSize。</summary>
    private void LayoutContent(int width)
    {
        // AutoScroll 面板在已滚动状态下设置子控件坐标，会把滚动偏移算进 Location，
        // 结果就是内容整体被推下去、上面留一大片空白。排版前先回顶部。
        if (_scroll.IsHandleCreated &&
            (_scroll.AutoScrollPosition.X != 0 || _scroll.AutoScrollPosition.Y != 0))
        {
            _scroll.AutoScrollPosition = Point.Empty;
        }

        int innerWidth = Math.Max(S(280), _scroll.ClientSize.Width - S(20));
        int y = S(2);

        PlaceGroup(_weaponGroup, ref y, innerWidth, 62);
        _weaponCombo.SetBounds(S(10), S(16), Math.Max(S(140), innerWidth - S(120)), S(24));
        _detectButton.SetBounds(innerWidth - S(102), S(15), S(90), S(24));
        _weaponStatus.SetBounds(S(10), S(40), innerWidth - S(20), S(18));

        if (_mode == CcipMode.Ccip)
        {
            PlaceGroup(_cameraGroup, ref y, innerWidth, 48);
            _fovLabel.SetBounds(S(10), S(18), S(32), S(20));
            _fovBox.SetBounds(S(44), S(14), S(72), S(24));
            _fovUnit.SetBounds(S(122), S(18), Math.Max(S(80), innerWidth - S(136)), S(18));
        }

        if (_fuzeGroup.Visible)
        {
            PlaceGroup(_fuzeGroup, ref y, innerWidth, 48);
            _fuzeMode.SetBounds(S(10), S(14), S(64), S(24));
            _fuzeValue.SetBounds(S(78), S(14), S(56), S(24));
            _fuzeUnit.SetBounds(S(140), S(18), Math.Max(S(80), innerWidth - S(152)), S(18));
        }

        if (_mode == CcipMode.Toss)
        {
            PlaceGroup(_targetGroup, ref y, innerWidth, 78);
            Label xLabel = (Label)_targetGroup.Controls[0];
            Label zLabel = (Label)_targetGroup.Controls[1];
            Label altLabel = (Label)_targetGroup.Controls[2];
            Label offsetLabel = (Label)_targetGroup.Controls[7];
            Label offsetUnit = (Label)_targetGroup.Controls[9];
            xLabel.SetBounds(S(10), S(20), S(16), S(18));
            _targetX.SetBounds(S(26), S(16), S(80), S(24));
            zLabel.SetBounds(S(112), S(20), S(16), S(18));
            _targetZ.SetBounds(S(128), S(16), S(80), S(24));
            altLabel.SetBounds(S(214), S(20), S(32), S(18));
            _targetAlt.SetBounds(S(246), S(16), S(64), S(24));
            _altUnit.SetBounds(S(314), S(16), S(52), S(24));
            offsetLabel.SetBounds(S(10), S(48), S(32), S(18));
            _offsetBox.SetBounds(S(44), S(44), S(64), S(24));
            offsetUnit.SetBounds(S(112), S(48), S(14), S(18));
            _useHereButton.SetBounds(S(140), S(44), S(150), S(24));

            PlaceGroup(_tossGroup, ref y, innerWidth, 110);
            Label angleLabel = (Label)_tossGroup.Controls[0];
            Label angleUnit = (Label)_tossGroup.Controls[2];
            Label refLabel = (Label)_tossGroup.Controls[3];
            angleLabel.SetBounds(S(10), S(20), S(64), S(18));
            _angleBox.SetBounds(S(76), S(16), S(50), S(24));
            angleUnit.SetBounds(S(128), S(20), S(14), S(18));
            refLabel.SetBounds(S(150), S(20), S(34), S(18));
            _refCombo.SetBounds(S(186), S(16), S(96), S(24));

            _pickButton.SetBounds(S(10), S(48), S(110), S(24));
            _pickLabel.SetBounds(S(126), S(51), Math.Max(S(120), innerWidth - S(136)), S(18));

            _optimalLabel.SetBounds(S(10), S(82), Math.Max(S(160), innerWidth - S(90)), S(18));
            _fillOptimalButton.SetBounds(S(10) + Math.Max(S(160), innerWidth - S(90)) + S(6), S(76), S(64), S(24));

            PlaceGroup(_windGroup, ref y, innerWidth, 96);
            // 0地表 1方向 2° 3风速 4m/s | 5:500 6方向 7° 8风速 9m/s
            // 10:2000 11方向 12° 13风速 14m/s | 15:8000 16方向 17° 18风速 19m/s
            _windGroup.Controls[0].SetBounds(S(10), S(18), S(34), S(18));
            _windDir0.SetBounds(S(46), S(14), S(44), S(24));
            _windGroup.Controls[2].SetBounds(S(92), S(18), S(12), S(18));
            _windSurface.SetBounds(S(106), S(14), S(44), S(24));
            _windGroup.Controls[4].SetBounds(S(152), S(18), S(30), S(18));

            _windGroup.Controls[5].SetBounds(S(196), S(18), S(30), S(18));
            _windDir500.SetBounds(S(228), S(14), S(44), S(24));
            _windGroup.Controls[7].SetBounds(S(274), S(18), S(12), S(18));
            _wind500.SetBounds(S(288), S(14), S(44), S(24));
            _windGroup.Controls[9].SetBounds(S(334), S(18), S(30), S(18));

            _windGroup.Controls[10].SetBounds(S(10), S(58), S(34), S(18));
            _windDir2000.SetBounds(S(46), S(54), S(44), S(24));
            _windGroup.Controls[12].SetBounds(S(92), S(58), S(12), S(18));
            _wind2000.SetBounds(S(106), S(54), S(44), S(24));
            _windGroup.Controls[14].SetBounds(S(152), S(58), S(30), S(18));

            _windGroup.Controls[15].SetBounds(S(196), S(58), S(34), S(18));
            _windDir8000.SetBounds(S(232), S(54), S(44), S(24));
            _windGroup.Controls[17].SetBounds(S(278), S(58), S(12), S(18));
            _wind8000.SetBounds(S(292), S(54), S(44), S(24));
            _windGroup.Controls[19].SetBounds(S(338), S(58), S(30), S(18));
        }

        _scroll.AutoScrollMinSize = new Size(0, y + S(6));
    }

    private void PlaceGroup(Control group, ref int y, int width, int heightLogical)
    {
        int height = S(heightLogical);
        group.SetBounds(S(2), y, width, height);
        y += height + S(6);
    }

    private void LayoutFooter(int pad, int width, int footerHeight)
    {
        bool toss = _mode == CcipMode.Toss;
        int y = Height - footerHeight;

        _startButton.SetBounds(pad, y, S(132), S(26));
        y += S(34);

        if (toss)
        {
            _tossLine1.SetBounds(pad, y, width, S(19)); y += S(19);
            _tossLine2.SetBounds(pad, y, width, S(19)); y += S(19);
            _diagnostic.SetBounds(pad, y, width, S(19));
        }
        else
        {
            _line1.SetBounds(pad, y, width, S(20)); y += S(20);
            _line2.SetBounds(pad, y, width, S(22));
        }
    }

    // =========================================================================
    // 滚轮：无论焦点在哪个控件上，都把滚轮变成滚动区的上下滚动
    // =========================================================================

    private sealed class WheelFilter : IMessageFilter
    {
        private static readonly List<WheelFilter> Active = new();
        private readonly CcipPage _page;

        public WheelFilter(CcipPage page)
        {
            _page = page;
            Active.Add(this);
        }

        public static void RemoveAll()
        {
            foreach (WheelFilter filter in Active.ToArray())
            {
                Application.RemoveMessageFilter(filter);
            }
            Active.Clear();
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WmMouseWheel) return false;
            return _page.TryScrollFromWheel(ref m);
        }
    }

    /// <summary>鼠标在滚动区上时吃掉滚轮消息，自己滚。</summary>
    private bool TryScrollFromWheel(ref Message m)
    {
        if (!Visible || !_scroll.IsHandleCreated || _scroll.IsDisposed) return false;

        Point screen = Cursor.Position;
        Rectangle bounds = _scroll.RectangleToScreen(_scroll.ClientRectangle);
        if (!bounds.Contains(screen)) return false;

        int delta = (short)((long)m.WParam >> 16);
        if (delta == 0) return true;

        int lines = SystemInformation.MouseWheelScrollLines;
        if (lines <= 0) lines = 3;
        int step = (int)Math.Round(S(18) * lines * (delta / 120.0));
        ScrollBy(-step);
        return true;
    }

    private void ScrollBy(int dy)
    {
        int current = -_scroll.AutoScrollPosition.Y;
        int max = Math.Max(0, _scroll.VerticalScroll.Maximum - _scroll.VerticalScroll.LargeChange + 1);
        int target = Math.Clamp(current + dy, 0, max);
        if (target == current) return;
        _scroll.AutoScrollPosition = new Point(0, target);
    }

    /// <summary>下拉项：显示「短名 + 类别 + 状态」，保存用 Key。</summary>
    private sealed class WeaponItem
    {
        public WeaponItem(Weapon weapon) => Weapon = weapon;
        public Weapon Weapon { get; }
        /// <summary>当前挂载/当前机型机炮：显示 ★ 并排在最前。</summary>
        public bool Priority { get; init; }
        /// <summary>当前挂载雷达（空格分开），供搜索使用。</summary>
        public string Availability { get; init; } = "";

        public override string ToString()
        {
            string status = CcipRuntime.StatusText(Weapon.Status);
            string category = Weapon.Category switch
            {
                "cluster" => "集束",
                "rocket" => "火箭",
                "gun" => "机炮",
                _ => "炸弹",
            };
            string name = string.IsNullOrWhiteSpace(Weapon.Zh)
                ? (string.IsNullOrWhiteSpace(Weapon.Short) ? Weapon.Key : Weapon.Short)
                : Weapon.Zh;
            string avail = string.IsNullOrEmpty(Availability) ? "" : " " + Availability;
            return (Priority ? "★ " : "") + $"{name}（{category}·{status}）{avail}";
        }
    }
}
