using System.Globalization;
using AWCSMARK.Ccip;
using AWCSMARK.Core;

namespace AWCSMARK.Ui;

/// <summary>
/// 「投弹」页（CCIP）：像「数据」页一样整块替换雷达区，雷达仍在后台收报文。
/// 用户选手册炸弹、填 FOV、点开始；运行时叠加层在 DCS 画面上画落点准星。
/// </summary>
public sealed class CcipPage : Control
{
    private readonly AppConfig _config;
    private readonly CcipRuntime _runtime;

    private readonly Label _title;
    private readonly Label _subtitle;
    private readonly GroupBox _weaponGroup;
    private readonly ThemeComboBox _weaponCombo;
    private readonly Label _weaponStatus;
    private readonly GroupBox _cameraGroup;
    private readonly Label _fovLabel;
    private readonly TextBox _fovBox;
    private readonly Label _fovUnit;
    private readonly ComboBox _fuzeMode;
    private readonly TextBox _fuzeValue;
    private readonly Label _fuzeUnit;
    private readonly ThemeButton _startButton;
    private readonly Label _line1;
    private readonly Label _line2;

    private IReadOnlyList<Weapon> _weapons = Array.Empty<Weapon>();
    private bool _running;

    public CcipPage(AppConfig config)
    {
        _config = config ?? AppConfig.Instance;
        _runtime = new CcipRuntime(_config);
        _runtime.StatusChanged += (_, status) => ApplyStatus(status);

        BackColor = Theme.WindowBackground;
        Dock = DockStyle.Fill;
        Visible = false;

        _title = Theme.MakeLabel("投弹（CCIP）", Theme.AccentGreen, 13f, FontStyle.Bold);

        _subtitle = Theme.MakeLabel(
            "按 MilSight 弹道模型实时解算落点；叠加层盖在 DCS 画面上",
            Theme.CaptionColor, 8.25f);

        _weaponGroup = Theme.MakeGroupBox("武器", 96);
        _weaponCombo = Theme.MakeComboBox(280);
        // 可输入 + 自动补全 = 搜索
        _weaponCombo.DropDownStyle = ComboBoxStyle.DropDown;
        _weaponCombo.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        _weaponCombo.AutoCompleteSource = AutoCompleteSource.ListItems;
        _weaponCombo.SelectedIndexChanged += (_, _) => OnWeaponChanged();
        _weaponStatus = Theme.MakeLabel("", Theme.CaptionColor, 8.25f);
        _weaponGroup.Controls.Add(_weaponCombo);
        _weaponGroup.Controls.Add(_weaponStatus);

        _cameraGroup = Theme.MakeGroupBox("相机", 88);
        _fovLabel = Theme.MakeLabel("FOV", Theme.TextColor, 9f);
        _fovBox = Theme.MakeTextBox();
        _fovBox.Text = "60";
        _fovBox.TextAlign = HorizontalAlignment.Center;
        _fovUnit = Theme.MakeLabel("度（水平视角，手填兜底）", Theme.CaptionColor, 8.25f);
        _fovBox.PlaceholderText = "兜底 FOV";
        _cameraGroup.Controls.Add(_fovLabel);
        _cameraGroup.Controls.Add(_fovBox);
        _cameraGroup.Controls.Add(_fovUnit);

        _fuzeMode = Theme.MakeComboBox(70);
        _fuzeMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _fuzeMode.Items.AddRange(new object[] { "时间", "高度" });
        _fuzeMode.SelectedIndex = 0;
        _fuzeValue = Theme.MakeTextBox();
        _fuzeValue.TextAlign = HorizontalAlignment.Center;
        _fuzeUnit = Theme.MakeLabel("秒后布撒", Theme.CaptionColor, 8.25f);
        _cameraGroup.Controls.Add(_fuzeMode);
        _cameraGroup.Controls.Add(_fuzeValue);
        _cameraGroup.Controls.Add(_fuzeUnit);
        _fuzeMode.Visible = _fuzeValue.Visible = _fuzeUnit.Visible = false;

        _startButton = Theme.MakeButton("开始", 150);
        _startButton.Click += (_, _) => ToggleRunning();

        _line1 = Theme.MakeLabel("未开始", Theme.TextColor, 11f, FontStyle.Bold);
        _line2 = Theme.MakeLabel("", Theme.CaptionColor, 8.5f);

        Controls.Add(_title);
        Controls.Add(_subtitle);
        Controls.Add(_weaponGroup);
        Controls.Add(_cameraGroup);
        Controls.Add(_startButton);
        Controls.Add(_line1);
        Controls.Add(_line2);

        LoadWeapons();
        ApplyConfig();
    }

    /// <summary>当前是否在跑（供主窗口判断，比如切简要模式前先停）。</summary>
    public bool Running => _running;

    // =========================================================================
    // 数据
    // =========================================================================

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

        _weaponCombo.Items.Clear();
        foreach (Weapon weapon in _weapons)
        {
            _weaponCombo.Items.Add(new WeaponItem(weapon));
        }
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

        OnWeaponChanged();
    }

    private Weapon CurrentWeapon =>
        _weaponCombo.SelectedItem is WeaponItem item ? item.Weapon : null;

    private double CurrentFov
    {
        get
        {
            // 手填值只是兜底：开始后优先用游戏导出的 FOV（页面会显示「当前 xx°（导出）」）
        if (double.TryParse(_fovBox.Text.Trim(), NumberStyles.Float,
                                CultureInfo.InvariantCulture, out double value) &&
                value >= 10.0 && value <= 170.0)
            {
                return value;
            }
            return 60.0;
        }
    }

    private void OnWeaponChanged()
    {
        Weapon weapon = CurrentWeapon;
        if (weapon == null)
        {
            _weaponStatus.Text = "武器库为空";
            return;
        }

        string status = CcipRuntime.StatusText(weapon.Status);
        _weaponStatus.Text = "状态：" + status + "   " + (weapon.Display ?? weapon.Key);

        // 集束弹：BLG-66 这类 DCS 写死时序的只读；其它可填时间/高度
        bool canEditFuze = weapon.Cluster != null && weapon.FuzeMode != "fixed";
        _fuzeMode.Visible = _fuzeValue.Visible = _fuzeUnit.Visible = canEditFuze;
        if (canEditFuze)
        {
            _fuzeMode.SelectedIndex = 0;
            _fuzeValue.Text = (weapon.Cluster.OpenDelay > 0.0 ? weapon.Cluster.OpenDelay : 1.0)
                .ToString("F1", CultureInfo.InvariantCulture);
        }
        _weaponStatus.ForeColor = weapon.Status is "validated" or "calibrated" or "ok"
            ? Theme.AccentGreen
            : Color.FromArgb(0xff, 0xcc, 0x66);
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
            _line1.Text = "没有可用武器（weapons.json 载入失败）";
            return;
        }
        if (weapon.Kind != "bomb") _line1.Text = "当前选择不是炸弹，结果仅供参考";

        double fov = CurrentFov;
        _config.CcipWeapon = weapon.Key;
        _config.CcipFov = fov;

        FuzeSettings fuze = null;
        if (_fuzeMode.Visible &&
            double.TryParse(_fuzeValue.Text.Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out double fuzeValue) &&
            fuzeValue > 0.0)
        {
            fuze = new FuzeSettings
            {
                Mode = _fuzeMode.SelectedIndex == 1 ? "height" : "time",
                Value = fuzeValue,
            };
        }

        try
        {
            _runtime.Start(weapon, fov, fuze);
        }
        catch (Exception ex)
        {
            Log.Error("CCIP 启动失败", ex);
            _line1.Text = "启动失败：" + ex.Message;
            return;
        }

        _running = true;
        _startButton.Text = "停止";
        _fovBox.Enabled = false;
        _weaponCombo.Enabled = false;
        _line1.Text = "等待 DCS 数据（UDP 42700）…";
        _line2.Text = "";
    }

    public void StopRun()
    {
        _runtime.Stop();
        _running = false;
        _startButton.Text = "开始";
        _fovBox.Enabled = true;
        _weaponCombo.Enabled = true;
        _fovUnit.Text = "度（水平视角，手填兜底）";
        _fovUnit.ForeColor = Theme.CaptionColor;
        _line1.Text = "已停止";
        _line1.ForeColor = Theme.TextColor;
        _line2.Text = "";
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

        if (!status.Running && !_running) return;

        _line1.Text = status.Line1 ?? "";
        _line1.ForeColor = status.Warning
            ? Color.FromArgb(0xff, 0x88, 0x66)
            : Theme.AccentGreen;
        _line2.Text = status.Line2 ?? "";
        _line2.ForeColor = Theme.CaptionColor;

        // 相机分组里的「当前 FOV」实时刷新：导出值绿色，手填兜底灰色
        if (status.Running)
        {
            if (status.FovDeg.HasValue)
            {
                bool exported = status.FovSource == "export";
                _fovUnit.Text = string.Format(CultureInfo.InvariantCulture,
                    "当前 {0:F1}°（{1}）", status.FovDeg.Value, exported ? "导出" : "手填");
                _fovUnit.ForeColor = exported ? Theme.AccentGreen : Theme.CaptionColor;
            }
            else
            {
                _fovUnit.Text = "当前 FOV —（等待数据）";
                _fovUnit.ForeColor = Theme.CaptionColor;
            }
        }
    }

    // =========================================================================
    // 布局（按 DeviceDpi 手算，跟主窗口一致）
    // =========================================================================

    private float UiScale => DeviceDpi / 96f;
    private int S(int value) => (int)Math.Round(value * UiScale);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LayoutControls();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutControls();
    }

    private void LayoutControls()
    {
        if (_title == null) return;

        int pad = S(24);
        int width = Math.Max(S(280), Width - pad * 2);

        // 顶部 ~92 逻辑像素留给主窗口的浮动复选框（置顶/数据/杰哥/投弹）；
        // 按窗口最小高度 519 设备像素（346 逻辑）排，保证「开始」和状态行都看得见。
        int y = S(92);

        _title.Location = new Point(pad, y);
        _title.AutoSize = true;
        y += S(20);
        _subtitle.Location = new Point(pad, y);
        _subtitle.AutoSize = true;
        y += S(18);

        _weaponGroup.SetBounds(pad, y, width, S(68));
        _weaponCombo.SetBounds(S(12), S(18), Math.Min(S(280), width - S(24)), S(24));
        _weaponStatus.SetBounds(S(12), S(44), width - S(24), S(20));
        y += S(72);

        _cameraGroup.SetBounds(pad, y, width, S(54));
        _fovLabel.SetBounds(S(12), S(20), S(32), S(20));
        _fovBox.SetBounds(S(46), S(16), S(72), S(24));
        _fovUnit.SetBounds(S(126), S(20), S(170), S(20));
        _fuzeMode.SetBounds(S(300), S(16), S(64), S(24));
        _fuzeValue.SetBounds(S(368), S(16), S(56), S(24));
        _fuzeUnit.SetBounds(S(428), S(20), S(170), S(20));
        y += S(58);

        _startButton.SetBounds(pad, y, S(132), S(26));
        y += S(24);

        _line1.SetBounds(pad, y, width, S(20));
        y += S(20);
        _line2.SetBounds(pad, y, width, S(24));
    }

    /// <summary>下拉项：显示「键名 + 中文状态」，保存用 Key。</summary>
    private sealed class WeaponItem
    {
        public WeaponItem(Weapon weapon) => Weapon = weapon;
        public Weapon Weapon { get; }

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
            string name = string.IsNullOrWhiteSpace(Weapon.Short) ? Weapon.Key : Weapon.Short;
            return $"{name}（{category}·{status}）";
        }
    }
}





