using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AWCSMARK.Core;
using AWCSMARK.Dcs;
using AWCSMARK.Jester;
using AWCSMARK.Net;
using AWCSMARK.Radar;

namespace AWCSMARK.Ui;

/// <summary>
/// 主窗口（对应 Python 版 ui/main_window.py + ui/radar_widget.py 的宿主部分）。
///
/// 结构：
/// <list type="bullet">
/// <item>顶部 32px 工具栏：简要 / 开始·停止（单按钮）/ 信息查看 | 模式 / 单位；</item>
/// <item>中央雷达控件铺满，左透明度滑块、右比例尺滑块 + 比例标签、左上三个复选框；</item>
/// <item>底部状态栏文字提示（对应 _set_hint）；</item>
/// <item>定时器：33ms 合并刷新、4s 队伍同步、1000ms 过期清理；</item>
/// <item>简要模式：无边框 + 置顶 + 拖动/贴边缩放 + 底部横向比例尺 + 尺寸手柄；</item>
/// <item>杰哥浮层：跟随机尾方向定位（0.55 × 最大半径，8px 边距）。</item>
/// </list>
/// </summary>
public sealed class MainForm : Form
{
    /// <summary>线程关闭等待上限（毫秒）。对应 _shutdown_thread 的 timeout_ms。</summary>
    private const int ShutdownTimeoutMs = 3000;

    private readonly AppConfig _config;
    private readonly RadarRenderer _renderer;
    private readonly CommandLink _jesterLink;

    // ---- 中央区域 + 雷达 ----
    private readonly Panel _central;
    private readonly RadarControl _radar;

    // ---- 工具栏 ----
    private readonly Panel _toolbar;
    private readonly ThemeButton _compactButton;
    private readonly ThemeButton _missionButton;
    private readonly ThemeButton _settingsButton;
    private readonly Panel _toolbarSeparator;
    private readonly Label _modeLabel;
    private readonly Label _metricLabel;
    private readonly ThemeComboBox _modeCombo;
    private readonly ThemeComboBox _metricCombo;

    // ---- 浮动控件 ----
    private readonly ThemeSlider _opacitySlider;
    private readonly ThemeSlider _scaleSlider;
    private readonly ThemeSlider _compactScaleSlider;
    private readonly Label _scaleLabel;
    private readonly Label _compactScaleLabel;
    private readonly ThemeCheckBox _topmostCheck;
    private readonly ThemeCheckBox _flightDataCheck;
    private readonly ThemeCheckBox _jesterCheck;
    private readonly ThemeCheckBox _ccipCheck;
    private readonly CcipPage _ccipPage;
    private readonly ThemeButton _compactRestoreButton;
    private readonly ThemeSizeGrip _compactSizeGrip;
    private readonly JesterPanel _jesterPanel;
    private readonly ToolTip _jesterToolTip = new();

    // ---- 状态栏 ----
    private readonly Panel _statusBar;
    private readonly Label _statusLabel;

    // ---- 定时器 ----
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly System.Windows.Forms.Timer _teamTimer;
    private readonly System.Windows.Forms.Timer _houseTimer;
    private readonly System.Windows.Forms.Timer _memTimer;

    // ---- 数据状态（对应 plane_data / message_dic / bullseye_dic / team_members） ----
    private readonly Dictionary<int, EnemyContact> _messageDic = new();
    private readonly Dictionary<int, BullseyeContact> _bullseyeDic = new();
    private List<TeamMember> _teamMembers = new();
    private OwnShipData _planeData;
    private int? _selectedContactKey;
    private int _scaleIndex;

    // ---- 界面状态 ----
    private bool _compactMode;
    private bool _refreshPending;
    private bool _missionRunning;
    private bool _teamBusy;
    private bool _argsReady;
    private bool _udpListening;
    private bool _endingMission;
    private bool _unitWarned;
    private bool _bullseyeWarned;
    private (int Mode, string Metric, int Scale, int HeadingBucket, int Width, int Height)? _panelPosKey;

    // ---- 工作对象 ----
    private UdpListener _udpListener;
    private TeamWorker _teamWorker;
    private HookSource _hookSource;
    private SettingsDialog _settingsDialog;

    /// <summary>钩子当前是否在线（对应 _hook_alive）。</summary>
    private bool HookAlive { get; set; }

    public MainForm(AppConfig config)
    {
        _config = config ?? AppConfig.Instance;
        _renderer = new RadarRenderer(_config);
        _jesterLink = new CommandLink(string.IsNullOrEmpty(_config.JesterCmdPath) ? null : _config.JesterCmdPath);

        // ---- 基本设置（对应 window.py 的 MA.resize(450, 400) + 深色主题） ----
        Text = "AWACSMARK";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
        AutoScaleMode = AutoScaleMode.None;   // 布局自行按 DPI 换算，避免二次缩放
        ClientSize = new Size(450, 400);      // 逻辑尺寸；OnHandleCreated 再按 DPI 换算
        MinimumSize = new Size(CompactGeometry.MinWidth, CompactGeometry.MinHeight);
        BackColor = Theme.WindowBackground;
        ForeColor = Theme.TextColor;
        Font = Theme.UiFont;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        // 初始数据：航向 270、高度 y=2000（与 Python 的 plane_data 默认值一致）
        _planeData = new OwnShipData { Heading = 270, Y = 2000 };

        // =====================================================================
        // 中央区域：雷达铺满 + 浮动控件
        // =====================================================================
        _central = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.WindowBackground,
        };

        _radar = new RadarControl(_config)
        {
            Dock = DockStyle.Fill,
        };
        _radar.ContactSelected += (_, key) => OnContactSelected(key);
        _central.Controls.Add(_radar);

        // ---- 左侧透明度滑块（范围 20~100，默认 100） ----
        _opacitySlider = Theme.MakeVerticalSlider(Constants.OpacityMin, Constants.OpacityMax, 100,
                                                  Theme.OpacityAccent);
        _opacitySlider.Width = 24;
        _opacitySlider.ValueChanged += (_, _) => ChangeOpacity(_opacitySlider.Value);

        // ---- 右侧比例尺滑块（0..3）+ 比例标签 ----
        _scaleSlider = Theme.MakeVerticalSlider(0, 3, 0, Theme.ScaleAccent, showTicks: true);
        _scaleSlider.Width = 30;
        _scaleSlider.ValueChanged += (_, _) => OnScaleSliderChanged(_scaleSlider.Value);

        _scaleLabel = new Label
        {
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Microsoft YaHei UI", 7.5f, FontStyle.Bold),
            ForeColor = Theme.ScaleLabelColor,
            BackColor = Color.Black,   // 与雷达底色一致（子控件无法真透明）
            Text = "25km",
        };

        // ---- 雷达区左上角三个复选框（间隔 24px） ----
        _topmostCheck = Theme.MakeCheckBox("置顶");
        _topmostCheck.CheckedChanged += (_, _) => ToggleTopmost();

        _flightDataCheck = Theme.MakeCheckBox("数据");
        _flightDataCheck.CheckedChanged += (_, _) => ToggleFlightData();

        _jesterCheck = Theme.MakeCheckBox("杰哥");
        _jesterCheck.CheckedChanged += (_, _) => ToggleJesterPanel();
        _jesterToolTip.SetToolTip(_jesterCheck, "选中雷达上的目标后，让 Jester 把雷达指过去");

        // ---- CCIP「投弹」页（整块替换雷达区，雷达后台继续收报文） ----
        _ccipCheck = Theme.MakeCheckBox("投弹");
        _ccipCheck.CheckedChanged += (_, _) => ToggleCcipPage();
        _ccipPage = new CcipPage(_config) { Visible = false, Dock = DockStyle.Fill };

        // ---- 简要模式控件 ----
        _compactRestoreButton = Theme.MakeCompactRestoreButton();
        _compactRestoreButton.Click += (_, _) => ToggleCompactMode();

        _compactScaleSlider = Theme.MakeHorizontalSlider(0, 3, 0, Theme.ScaleAccent);
        _compactScaleSlider.Height = 20;
        _compactScaleSlider.ValueChanged += (_, _) => OnCompactScaleChanged(_compactScaleSlider.Value);

        _compactScaleLabel = new Label
        {
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
            ForeColor = Theme.ScaleLabelColor,
            BackColor = Color.Black,
            Text = "25km",
        };

        _compactSizeGrip = new ThemeSizeGrip();

        // 简要模式专属控件初始隐藏（对应 Python 的 hide()）
        _compactRestoreButton.Visible = false;
        _compactScaleSlider.Visible = false;
        _compactScaleLabel.Visible = false;
        _compactSizeGrip.Visible = false;

        // ---- 杰哥浮层 ----
        _jesterPanel = new JesterPanel { Visible = false };
        _jesterPanel.CueRequested += (_, _) => OnJesterCue();
        _jesterPanel.LockRequested += (_, _) => OnJesterLock();
        _jesterPanel.ClearRequested += (_, _) => OnJesterClear();

        _central.Controls.Add(_opacitySlider);
        _central.Controls.Add(_scaleSlider);
        _central.Controls.Add(_scaleLabel);
        _central.Controls.Add(_topmostCheck);
        _central.Controls.Add(_flightDataCheck);
        _central.Controls.Add(_jesterCheck);
        _central.Controls.Add(_ccipCheck);
        _central.Controls.Add(_ccipPage);
        _central.Controls.Add(_compactRestoreButton);
        _central.Controls.Add(_compactScaleSlider);
        _central.Controls.Add(_compactScaleLabel);
        _central.Controls.Add(_compactSizeGrip);
        _central.Controls.Add(_jesterPanel);

        // =====================================================================
        // 工具栏（32px）
        // =====================================================================
        _toolbar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 32,
            BackColor = Theme.ToolbarBackground,
        };
        _toolbar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.GroupBorder);
            e.Graphics.DrawLine(pen, 0, _toolbar.Height - 1, _toolbar.Width, _toolbar.Height - 1);
        };

        _compactButton = Theme.MakeButton("简要", 48);
        new ToolTip().SetToolTip(_compactButton, "切换简要显示模式（仅雷达图 + 比例尺）");
        _compactButton.Click += (_, _) => ToggleCompactMode();

        _missionButton = Theme.MakeButton("开始", 52);
        _missionButton.Click += (_, _) => ToggleMission();

        _settingsButton = Theme.MakeButton("信息查看", 76);
        _settingsButton.Click += (_, _) => ShowSettings();

        _toolbarSeparator = new Panel
        {
            BackColor = Theme.BorderColor,
            Size = new Size(1, 18),
        };

        _modeLabel = Theme.MakeCaption("模式:");
        _modeLabel.AutoSize = false;
        _modeLabel.TextAlign = ContentAlignment.MiddleLeft;

        _modeCombo = Theme.MakeComboBox(84);
        _modeCombo.Items.AddRange(new object[] { "中心", "直对", "中心直对" });
        _modeCombo.SelectedIndex = 0;
        _modeCombo.SelectedIndexChanged += (_, _) => RefreshRadar();

        _metricLabel = Theme.MakeCaption("单位:");
        _metricLabel.AutoSize = false;
        _metricLabel.TextAlign = ContentAlignment.MiddleLeft;

        _metricCombo = Theme.MakeComboBox(52);
        _metricCombo.Items.AddRange(new object[] { "km", "nm" });
        _metricCombo.SelectedIndex = 0;
        _metricCombo.SelectedIndexChanged += (_, _) => MetricsChanged();

        _toolbar.Controls.Add(_compactButton);
        _toolbar.Controls.Add(_missionButton);
        _toolbar.Controls.Add(_settingsButton);
        _toolbar.Controls.Add(_toolbarSeparator);
        _toolbar.Controls.Add(_modeLabel);
        _toolbar.Controls.Add(_modeCombo);
        _toolbar.Controls.Add(_metricLabel);
        _toolbar.Controls.Add(_metricCombo);

        // =====================================================================
        // 状态栏（22px，对应 _set_hint 的文字提示）
        // =====================================================================
        _statusBar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 22,
            BackColor = Theme.ToolbarBackground,
        };
        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 0, 0),
            ForeColor = Theme.CaptionColor,
            BackColor = Color.Transparent,
            Font = Theme.CaptionFont,
            Text = "",
        };
        _statusBar.Controls.Add(_statusLabel);

        // 注意：WinForms 的 Dock 按 z 序反向处理，Fill 必须最先添加。
        Controls.Add(_central);
        Controls.Add(_toolbar);
        Controls.Add(_statusBar);

        // =====================================================================
        // 定时器（33ms 合并刷新 / 4s 队伍同步 / 1s 过期清理）
        // =====================================================================
        _refreshTimer = new System.Windows.Forms.Timer { Interval = Constants.RefreshIntervalMs };
        _refreshTimer.Tick += (_, _) => DoPendingRefresh();

        _teamTimer = new System.Windows.Forms.Timer { Interval = Constants.TimerTeamMs };
        _teamTimer.Tick += (_, _) => TickTeam();

        _houseTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _houseTimer.Tick += (_, _) => TickHouse();

        // 内存体检：每 5 分钟往日志写一行（任务运行时），便于长时间挂机后判断到底涨在哪
        _memTimer = new System.Windows.Forms.Timer { Interval = 300000 };
        _memTimer.Tick += (_, _) => TickMemory();

        // =====================================================================
        // 配置 / 布局
        // =====================================================================
        MigrateConfig();
        SyncMetricControls();

        LayoutToolbar();
        LayoutSideControls();
        RaiseFloatingControls();
    }

    // =========================================================================
    // DPI 缩放
    // =========================================================================

    /// <summary>DPI 缩放系数（96 DPI = 1.0，逻辑像素 → 设备像素）。</summary>
    private float UiScale => DeviceDpi / 96f;

    /// <summary>逻辑像素 → 设备像素。</summary>
    private int S(int logical) => (int)Math.Round(logical * UiScale);

    private bool _dpiApplied;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpiSizes();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyDpiSizes();
    }

    /// <summary>
    /// 句柄创建 / 换屏后按实际 DPI 设置窗口与固定尺寸控件的设备像素尺寸，
    /// 然后重新排一次版（Qt 版的 450×400 / 32px 工具栏都是逻辑像素）。
    /// </summary>
    private void ApplyDpiSizes()
    {
        _toolbar.Height = S(32);
        _statusBar.Height = S(22);
        _jesterPanel.ApplyScale(UiScale);

        if (!_dpiApplied)
        {
            _dpiApplied = true;
            ClientSize = new Size(S(450), S(400));
        }

        MinimumSize = new Size(S(CompactGeometry.MinWidth), S(CompactGeometry.MinHeight));

        if (_compactMode) LayoutCompactControls();
        else
        {
            LayoutToolbar();
            LayoutSideControls();
        }

        PositionJesterPanel(force: true);
        ScheduleRefresh();
    }

    // =========================================================================
    // 配置
    // =========================================================================

    /// <summary>
    /// 配置加载（对应 _migrate_config）。C# 版只认与 Python 共用的 JSON 配置；
    /// 旧版 .txt（Python 字面量字典）不做解析迁移，仅提示。
    /// </summary>
    private void MigrateConfig()
    {
        string path = AppConfig.ConfigPath();
        if (File.Exists(path))
        {
            if (_config.LoadFromDisk()) Log.Info("配置已加载: " + path);
        }
        else
        {
            Log.Info("未找到配置文件，使用默认配置: " + path);
        }

        string legacy = Path.ChangeExtension(path, ".txt");
        if (!File.Exists(path) && File.Exists(legacy))
            Log.Warn("发现旧版 Python 文本配置，C# 版不自动迁移（请用设置窗口确认一次即可生成 JSON）");
    }

    // =========================================================================
    // 工具栏布局
    // =========================================================================

    private void LayoutToolbar()
    {
        int gap = S(4);
        int y = S(4);
        int height = S(24);
        int x = S(6);

        _compactButton.SetBounds(x, y, ButtonWidth(_compactButton), height);
        x += _compactButton.Width + gap;
        _missionButton.SetBounds(x, y, ButtonWidth(_missionButton), height);
        x += _missionButton.Width + gap;
        _settingsButton.SetBounds(x, y, ButtonWidth(_settingsButton), height);
        x += _settingsButton.Width + gap;

        _toolbarSeparator.SetBounds(x, S(7), Math.Max(1, S(1)), S(18));
        x += _toolbarSeparator.Width + gap + S(2);

        _modeLabel.SetBounds(x, y + S(4), LabelWidth(_modeLabel), S(16));
        x += _modeLabel.Width;
        _modeCombo.SetBounds(x, y, ComboWidth(_modeCombo), height);
        x += _modeCombo.Width + gap;

        _metricLabel.SetBounds(x, y + S(4), LabelWidth(_metricLabel), S(16));
        x += _metricLabel.Width;
        _metricCombo.SetBounds(x, y, ComboWidth(_metricCombo), height);
    }

    /// <summary>按钮宽度：文字宽 + 左右内边距（QSS padding 4px 12px），最小 48 逻辑像素。</summary>
    private int ButtonWidth(Button button)
    {
        int text = TextRenderer.MeasureText(button.Text, button.Font).Width;
        return Math.Max(S(48), text + S(24));
    }

    /// <summary>标签宽度：按实际字体测量（不同 DPI / 字体回落都能撑开）。</summary>
    private int LabelWidth(Label label)
    {
        return TextRenderer.MeasureText(label.Text, label.Font).Width + S(4);
    }

    /// <summary>下拉框宽度：最长条目 + 箭头按钮 + 内边距。</summary>
    private int ComboWidth(ComboBox combo)
    {
        int widest = 0;
        foreach (object item in combo.Items)
        {
            int width = TextRenderer.MeasureText(combo.GetItemText(item), combo.Font).Width;
            if (width > widest) widest = width;
        }

        return Math.Max(S(44), widest + S(30));
    }

    // =========================================================================
    // 浮动控件布局（对应 _layout_side_controls / _layout_compact_controls）
    // =========================================================================

    private void LayoutSideControls()
    {
        int w = _central.ClientSize.Width;
        int h = _central.ClientSize.Height;

        // 透明度滑块 — 最左侧，紧贴左边缘
        int sliderHeight = Math.Max(S(80), h - S(20));
        _opacitySlider.SetBounds(S(4), (h - sliderHeight) / 2, S(24), sliderHeight);

        // 比例尺滑块 — 最右侧
        int scaleHeight = Math.Max(S(80), h - S(40));
        int scaleTop = (h - scaleHeight) / 2;
        _scaleSlider.SetBounds(w - S(34), scaleTop, S(30), scaleHeight);

        // 比例尺标签 — 滑块下方
        _scaleLabel.SetBounds(w - S(36), scaleTop + scaleHeight + S(2), S(36), S(16));

        // 置顶 / 数据 / 杰哥 / 投弹 复选框 — 雷达区左上角内侧（x=32 避开透明度滑块）
        _topmostCheck.Location = new Point(S(32), S(4));
        _flightDataCheck.Location = new Point(S(32), S(28));
        _jesterCheck.Location = new Point(S(32), S(52));
        _ccipCheck.Location = new Point(S(32), S(76));

        RaiseFloatingControls();
    }

    private void LayoutCompactControls()
    {
        int w = ClientSize.Width;
        int h = ClientSize.Height;

        // 置顶 / 杰哥 复选框 — 左上角
        _topmostCheck.Location = new Point(S(8), S(6));
        _jesterCheck.Location = new Point(S(8), S(32));

        // 恢复按钮 — 右上角
        _compactRestoreButton.SetBounds(w - S(60), S(6), S(50), S(24));

        // 比例尺滑块 — 底部居中
        int sliderWidth = Math.Min(S(200), w - S(40));
        _compactScaleSlider.SetBounds((w - sliderWidth) / 2, h - S(44), sliderWidth, S(20));
        _compactScaleLabel.SetBounds((w - sliderWidth) / 2, h - S(24), sliderWidth, S(18));

        // 尺寸调节手柄 — 右下角
        _compactSizeGrip.SetBounds(w - S(18), h - S(18), S(16), S(16));

        RaiseFloatingControls();
    }

    /// <summary>把浮动控件与杰哥浮层提到最上层（对应 Python 里成排的 raise_()）。</summary>
    private void RaiseFloatingControls()
    {
        _radar.SendToBack();

        if (!_compactMode)
        {
            _opacitySlider.BringToFront();
            _scaleSlider.BringToFront();
            _scaleLabel.BringToFront();
            _flightDataCheck.BringToFront();
        }

        _topmostCheck.BringToFront();
        _jesterCheck.BringToFront();
        _ccipCheck.BringToFront();

        if (_compactMode)
        {
            _compactRestoreButton.BringToFront();
            _compactScaleSlider.BringToFront();
            _compactScaleLabel.BringToFront();
            _compactSizeGrip.BringToFront();
        }

        if (_jesterPanel.Visible) _jesterPanel.BringToFront();
    }

    // =========================================================================
    // 窗口尺寸变化（对应 resizeEvent）
    // =========================================================================

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_radar == null) return;   // 构造期间 ClientSize 赋值会先触发一次

        if (_compactMode) LayoutCompactControls();
        else
        {
            LayoutToolbar();
            LayoutSideControls();
        }

        PositionJesterPanel(force: true);
        ScheduleRefresh();
    }

    // =========================================================================
    // 窗口控制（置顶 / 飞行数据 / 杰哥面板）
    // =========================================================================

    private void ToggleTopmost()
    {
        TopMost = _topmostCheck.Checked;
        if (_compactMode)
        {
            // 简要模式必须保持无边框，否则会跳出标题栏 / 菜单栏
            FormBorderStyle = FormBorderStyle.None;
        }
    }

    private void ToggleFlightData()
    {
        _radar.ShowDataPanel = _flightDataCheck.Checked;
        RefreshRadar();
    }

    /// <summary>「投弹」页与雷达页互斥：整块替换雷达区，雷达控件隐藏但仍在后台收报文。</summary>
    private void ToggleCcipPage()
    {
        bool show = _ccipCheck.Checked;

        if (show && _flightDataCheck.Checked) _flightDataCheck.Checked = false;

        _ccipPage.Visible = show;
        _radar.Visible = !show;

        if (show)
        {
            _ccipPage.BringToFront();
            _jesterPanel.Visible = false;

            // 投弹页要用钩子里的实时 FOV（DCS.getCurrentFOV）。
            // 钩子消息源原本只在主「开始」时启动，只开投弹页的路径拿不到 FOV，
            // 状态行就会一直显示手填值 —— 所以这里确保它也跑起来。
            if (_hookSource == null || !_hookSource.Running) StartHookSource();
        }
        else
        {
            if (_ccipPage.Running) _ccipPage.StopRun();
            _radar.Visible = true;
            _radar.ShowDataPanel = _flightDataCheck.Checked;
            RefreshRadar();
        }

        RaiseFloatingControls();
    }

    private void ToggleJesterPanel()
    {
        bool show = _jesterCheck.Checked && _config.JesterEnabled;
        _jesterPanel.Visible = show;
        if (!show) return;

        PositionJesterPanel(force: true);
        _jesterPanel.BringToFront();
        UpdateJesterStatus();
    }

    // =========================================================================
    // 杰哥（Jester）联动
    // =========================================================================

    private EnemyContact SelectedMessage()
    {
        if (!_selectedContactKey.HasValue) return null;
        return _messageDic.TryGetValue(_selectedContactKey.Value, out EnemyContact msg) ? msg : null;
    }

    private void OnContactSelected(int? key)
    {
        _selectedContactKey = key;
        _radar.SelectedKey = key;

        EnemyContact msg = key.HasValue && _messageDic.TryGetValue(key.Value, out EnemyContact found)
            ? found
            : null;

        if (msg == null)
        {
            _jesterPanel.SetTarget("选中：—");
            _jesterPanel.SetHasTarget(false);
            return;
        }

        string label = string.IsNullOrEmpty(msg.Callsign) ? "敌机" : msg.Callsign;
        Cue cue = CueBuilder.BuildCue(_planeData, msg, label);
        _jesterPanel.SetTarget("选中：" + cue.Describe());
        // 即使超出 ±60° 也保持按钮可用，点「指向」时再提示原因
        _jesterPanel.SetHasTarget(true);

        if (!cue.Reachable) _jesterPanel.SetStatus(cue.UnreachableReason());
    }

    private void UpdateJesterStatus()
    {
        if (!_config.JesterEnabled)
        {
            _jesterPanel.SetStatus("已在配置中关闭");
            return;
        }

        if (!_jesterLink.Available())
        {
            _jesterPanel.SetStatus("未找到 mod 目录");
            _jesterToolTip.SetToolTip(_jesterPanel, Path.GetDirectoryName(_jesterLink.Path) ?? _jesterLink.Path);
            return;
        }

        _jesterPanel.SetStatus("就绪");
    }

    private bool SendJester(string cmd, IDictionary<string, string> parameters = null)
    {
        if (!_config.JesterEnabled)
        {
            _jesterPanel.SetStatus("杰哥未启用");
            return false;
        }

        (bool ok, string _) = _jesterLink.Send(cmd, parameters);
        string prefix = ok ? "已发送 " : "发送失败 ";
        _jesterPanel.SetStatus($"{prefix}{cmd} #{_jesterLink.Seq}");
        return ok;
    }

    private void OnJesterCue()
    {
        EnemyContact msg = SelectedMessage();
        if (msg == null)
        {
            _jesterPanel.SetStatus("先点一个雷达标记");
            return;
        }

        string label = string.IsNullOrEmpty(msg.Callsign) ? "敌机" : msg.Callsign;
        Cue cue = CueBuilder.BuildCue(_planeData, msg, label);
        if (!cue.Reachable)
        {
            _jesterPanel.SetStatus(cue.UnreachableReason());
            return;
        }

        SendJester("CUE", CueBuilder.CommandParams(cue));
    }

    private void OnJesterLock()
    {
        if (SelectedMessage() == null)
        {
            _jesterPanel.SetStatus("先点一个雷达标记");
            return;
        }

        SendJester("LOCK");
    }

    private void OnJesterClear()
    {
        SendJester("CLEAR");
        _selectedContactKey = null;
        _radar.SelectedKey = null;
        _jesterPanel.SetTarget("选中：—");
        _jesterPanel.SetHasTarget(false);
        RefreshRadar();
    }

    /// <summary>
    /// 把杰哥浮层放到屏幕上的机尾方向并限制在窗口内（对应 _position_jester_panel）。
    /// 北朝上：机头屏幕方向 (sin h, -cos h)，机尾取反；
    /// 机头向上：机尾恒朝屏幕下方 (0, 1)。
    /// 每 5° / 窗口或模式变化才重算，避免 30fps 抖动。
    /// </summary>
    private void PositionJesterPanel(bool force = false)
    {
        if (_jesterPanel == null || !_jesterPanel.Visible) return;

        int w = _central.ClientSize.Width;
        int h = _central.ClientSize.Height;
        double heading = _planeData.Heading;
        int mode = _modeCombo.SelectedIndex < 0 ? 0 : _modeCombo.SelectedIndex;

        var key = (mode, _config.ShowMetrics, _scaleIndex, (int)(heading / 5.0), w, h);
        if (!force && _panelPosKey.HasValue && _panelPosKey.Value == key) return;
        _panelPosKey = key;

        RadarLayout layout = _renderer.MakeLayout(w, h, mode, _config.ShowMetrics, _scaleIndex, heading);

        double tx, ty;
        if (layout.HeadingUp)
        {
            tx = 0.0;
            ty = 1.0;
        }
        else
        {
            double rad = heading * Math.PI / 180.0;
            tx = -Math.Sin(rad);
            ty = Math.Cos(rad);
        }

        double distance = 0.55 * layout.MaxRadius;
        double px = layout.CenterX + tx * distance - _jesterPanel.Width / 2.0;
        double py = layout.CenterY + ty * distance - _jesterPanel.Height / 2.0;
        px = Math.Max(8, Math.Min(px, w - _jesterPanel.Width - 8));
        py = Math.Max(8, Math.Min(py, h - _jesterPanel.Height - 8));

        _jesterPanel.Location = new Point((int)px, (int)py);
        _jesterPanel.BringToFront();
    }

    // =========================================================================
    // 刷新（对应 _refresh_radar / _schedule_refresh / _do_pending_refresh）
    // =========================================================================

    private void RefreshRadar()
    {
        _radar.Plane = _planeData;
        _radar.Messages = _messageDic;
        _radar.Bullseyes = _bullseyeDic;
        _radar.Team = _teamMembers;
        _radar.DisplayMode = _modeCombo.SelectedIndex < 0 ? 0 : _modeCombo.SelectedIndex;
        _radar.ScaleIndex = _scaleIndex;
        _radar.ShowDataPanel = _flightDataCheck.Checked;
        _radar.SelectedKey = _selectedContactKey;
        _radar.Invalidate();

        PositionJesterPanel();
    }

    /// <summary>合并 33ms 内的多次刷新请求（resize / UDP 高频更新）。</summary>
    private void ScheduleRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void DoPendingRefresh()
    {
        _refreshTimer.Stop();
        _refreshPending = false;
        RefreshRadar();
    }

    // =========================================================================
    // 单位 / 比例尺
    // =========================================================================

    private void OnScaleSliderChanged(int value)
    {
        _scaleIndex = Math.Clamp(value, 0, 3);
        UpdateScaleLabel();
        RefreshRadar();
    }

    private void UpdateScaleLabel()
    {
        string[] metricLabels = { "25km", "50km", "100km", "200km" };
        string[] imperialLabels = { "12.5nm", "25nm", "50nm", "100nm" };
        string[] labels = _config.ShowMetrics == "nm" ? imperialLabels : metricLabels;
        _scaleLabel.Text = labels[Math.Clamp(_scaleIndex, 0, labels.Length - 1)];
    }

    private void OnCompactScaleChanged(int value)
    {
        _scaleIndex = Math.Clamp(value, 0, 3);
        // 同步回普通模式滑块（其 ValueChanged 会再刷新一次，与 Python 一致）
        if (_scaleSlider.Value != _scaleIndex) _scaleSlider.Value = _scaleIndex;
        UpdateCompactScaleLabel();
        RefreshRadar();
    }

    private void UpdateCompactScaleLabel()
    {
        string[] metricLabels = { "25km", "50km", "100km", "200km" };
        string[] imperialLabels = { "12.5nm", "25nm", "50nm", "100nm" };
        string[] labels = _config.ShowMetrics == "nm" ? imperialLabels : metricLabels;
        _compactScaleLabel.Text = labels[Math.Clamp(_scaleIndex, 0, labels.Length - 1)];
    }

    private void MetricsChanged()
    {
        _config.ShowMetrics = _metricCombo.SelectedIndex == 1 ? "nm" : "km";
        UpdateScaleLabel();
        UpdateCompactScaleLabel();
        RefreshRadar();
    }

    /// <summary>按已加载的配置同步单位下拉与两个比例标签（启动时用）。</summary>
    private void SyncMetricControls()
    {
        int index = _config.ShowMetrics == "nm" ? 1 : 0;
        if (_metricCombo.SelectedIndex != index) _metricCombo.SelectedIndex = index;
        else MetricsChanged();

        UpdateScaleLabel();
        UpdateCompactScaleLabel();
    }

    private void ChangeOpacity(int value)
    {
        Opacity = Math.Clamp(value, 1, 100) / 100.0;
    }

    // =========================================================================
    // 简要显示模式（对应 _enter_compact_mode / _exit_compact_mode）
    // =========================================================================

    private void ToggleCompactMode()
    {
        if (_compactMode) ExitCompactMode();
        else EnterCompactMode();
    }

    private void EnterCompactMode()
    {
        _compactMode = true;

        // 隐藏标准界面
        _toolbar.Visible = false;
        _statusBar.Visible = false;
        _opacitySlider.Visible = false;
        _scaleSlider.Visible = false;
        _scaleLabel.Visible = false;
        _flightDataCheck.Visible = false;
        _ccipCheck.Visible = false;
        if (_ccipCheck.Checked) _ccipCheck.Checked = false;   // 简要模式里不跑投弹
        // 置顶 / 杰哥 复选框在简要模式下保留
        _topmostCheck.Visible = true;
        _jesterCheck.Visible = true;
        if (!_jesterCheck.Checked) _jesterPanel.Visible = false;

        // 无边框 + 保留置顶
        FormBorderStyle = FormBorderStyle.None;
        TopMost = _topmostCheck.Checked;
        _radar.CompactMode = true;

        // 显示简要模式专属控件
        _compactRestoreButton.Visible = true;
        _compactScaleSlider.Visible = true;
        _compactScaleLabel.Visible = true;
        _compactSizeGrip.Visible = true;

        // 同步滑块值
        _compactScaleSlider.Value = _scaleIndex;
        UpdateCompactScaleLabel();

        LayoutCompactControls();
        _compactButton.Text = "恢复";

        if (_jesterCheck.Checked)
        {
            _jesterPanel.Visible = true;
            PositionJesterPanel(force: true);
            _jesterPanel.BringToFront();
        }
    }

    private void ExitCompactMode()
    {
        _compactMode = false;

        // 恢复窗口样式
        FormBorderStyle = FormBorderStyle.Sizable;
        TopMost = _topmostCheck.Checked;
        _radar.CompactMode = false;

        // 显示标准界面
        _toolbar.Visible = true;
        _statusBar.Visible = true;
        _opacitySlider.Visible = true;
        _scaleSlider.Visible = true;
        _scaleLabel.Visible = true;
        _topmostCheck.Visible = true;
        _flightDataCheck.Visible = true;
        _ccipCheck.Visible = true;
        _jesterCheck.Visible = true;

        // 隐藏简要模式专属控件
        _compactRestoreButton.Visible = false;
        _compactScaleSlider.Visible = false;
        _compactScaleLabel.Visible = false;
        _compactSizeGrip.Visible = false;

        // 恢复布局
        LayoutToolbar();
        LayoutSideControls();
        PositionJesterPanel(force: true);
        _compactButton.Text = "简要";
    }

    // =========================================================================
    // 设置对话框（对应 _show_settings，非模态）
    // =========================================================================

    private void ShowSettings()
    {
        if (_settingsDialog != null && !_settingsDialog.IsDisposed)
        {
            if (_settingsDialog.Visible)
            {
                Log.Info("MainForm: 设置对话框已打开，激活现有窗口");
                _settingsDialog.Activate();
                return;
            }
        }

        _settingsDialog = new SettingsDialog(_config, () => _ccipPage?.LastState) { Owner = this };
        _settingsDialog.FormClosed += (_, _) =>
        {
            bool accepted = _settingsDialog != null && _settingsDialog.DialogResult == DialogResult.OK;
            if (accepted)
            {
                _argsReady = true;
                Log.Info("MainForm: 设置已确认, args_ready=True");
            }
            else
            {
                Log.Info("MainForm: 设置已取消");
            }

            _settingsDialog = null;
        };
        _settingsDialog.Show();
    }

    // =========================================================================
    // 任务生命周期（开始 / 停止单按钮切换）
    // =========================================================================

    private void ToggleMission()
    {
        if (_missionRunning) EndMission();
        else StartMission();
    }

    private void StartMission()
    {
        RefreshRadar();

        if (!_argsReady)
        {
            MessageBox.Show(this, "请确保所有参数已准备好后再开始任务。", "参数未准备好",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 先置位：钩子/线程一旦启动，早到的消息也不会被当成“停止后残留”丢弃
        _missionRunning = true;

        // ---- UDP 监听 ----
        if (!_udpListening)
        {
            _udpListener = new UdpListener();
            _udpListener.MessageReceived += OnUdpMessage;
            try
            {
                _udpListener.Start();
                _udpListening = true;
            }
            catch (Exception ex)
            {
                Log.Error("UDP 监听启动失败", ex);
            }
        }

        // ---- DCS 钩子消息源 ----
        StartHookSource();

        // ---- 队友同步 ----
        if (_teamWorker == null)
        {
            _teamWorker = new TeamWorker(_config);
            _teamWorker.DataReceived += OnTeamResult;
            _teamWorker.Finished += OnTeamFinished;
        }

        _teamBusy = false;
        _teamWorker.Reset();

        // ---- 定时器 ----
        if (_config.ShowFriend) _teamTimer.Start();
        _houseTimer.Start();
        _memTimer.Start();

        // ---- 服务器地址 ----
        if (_config.IsDefaultServer)
        {
            _config.ServerIp = Constants.DefaultServerHost;
            _config.ServerPort = Constants.DefaultServerPort;
        }

        // 按钮状态：开始 → 停止
        _missionButton.Text = "停止";
        _settingsButton.Enabled = false;
    }

    private void EndMission()
    {
        if (_endingMission) return;
        _endingMission = true;
        try
        {
            // 先置位：此后到达的结果一律丢弃
            _missionRunning = false;
            _teamBusy = false;

            // 停止定时器
            _teamTimer.Stop();
            _houseTimer.Stop();
            _memTimer.Stop();

            // 停止钩子消息源（只是停一个 WinForms 定时器，不阻塞）
            if (_hookSource != null) _hookSource.Stop();
            HookAlive = false;

            // 停止 UDP 监听（UdpListener 内部 Join(1000ms) 后放弃，不无限阻塞）
            ShutdownUdp();

            // 停止队友同步
            if (_teamWorker != null) ShutdownTeamWorker(ShutdownTimeoutMs);

            // 清掉选中状态
            _selectedContactKey = null;
            _radar.SelectedKey = null;

            // 按钮状态：停止 → 开始
            _missionButton.Text = "开始";
            _settingsButton.Enabled = true;

            // 停止后主动做一次完整回收：把运行期间雷达/消息留下的短命对象与已提交堆一次清掉，
            // 避免“停止后内存还挂在高位”。只在停止时做，不影响飞行时的流畅度。
            try
            {
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            catch (Exception)
            {
                // 回收失败不影响停止流程
            }
        }
        finally
        {
            _endingMission = false;
        }
    }

    /// <summary>
    /// 停止 UDP 监听：先 Stop 关闭 socket 中断阻塞的 Receive，再 Dispose
    /// （内部 Join(1000ms)）。对应 _shutdown_thread 的“限时等待、绝不无限阻塞”。
    /// </summary>
    private void ShutdownUdp()
    {
        if (_udpListener == null)
        {
            _udpListening = false;
            return;
        }

        try
        {
            _udpListener.MessageReceived -= OnUdpMessage;
            _udpListener.Stop();
            _udpListener.Dispose();
            Log.Info("UDP 线程已退出");
        }
        catch (Exception ex)
        {
            Log.Warn("UDP 监听停止异常: " + ex.Message);
        }
        finally
        {
            _udpListener = null;
            _udpListening = false;
        }
    }

    /// <summary>
    /// 停止队友同步：置停止旗后限时等待当前轮结束（对应 _shutdown_thread）。
    /// 超时不阻塞界面，保留引用下次停止再试。
    /// </summary>
    private bool ShutdownTeamWorker(int timeoutMs)
    {
        try
        {
            _teamWorker.Stop();
        }
        catch (Exception ex)
        {
            Log.Warn("Team Worker.Stop() 异常: " + ex.Message);
        }

        var watch = Stopwatch.StartNew();
        while (_teamWorker.Running && watch.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(20);

        if (_teamWorker.Running)
        {
            Log.Warn($"Team 线程 {timeoutMs} ms 内未退出，保留引用（不再阻塞界面）");
            return false;
        }

        Log.Info("Team 线程已退出");
        _teamWorker = null;
        return true;
    }

    // =========================================================================
    // 定时器回调（对应 _tick_team / _tick_house）
    // =========================================================================

    /// <summary>
    /// 内存体检（每 5 分钟写一行到 logs\app.log）：
    /// 长时间挂机后如果内存还在涨，看这几项就能判断是托管堆、消息字典、GDI 还是句柄。
    /// </summary>
    private void TickMemory()
    {
        if (!_missionRunning) return;
        try
        {
            Process p = Process.GetCurrentProcess();
            p.Refresh();
            Log.Info(string.Format(CultureInfo.InvariantCulture,
                "[mem] priv={0:F1}MB ws={1:F1}MB heap={2:F1}MB dict={3}/{4} gdi={5} hnd={6} thr={7}",
                p.PrivateMemorySize64 / 1048576.0,
                p.WorkingSet64 / 1048576.0,
                GC.GetTotalMemory(false) / 1048576.0,
                _messageDic.Count, _bullseyeDic.Count,
                GetGuiResources(p.Handle, 0),
                p.HandleCount,
                p.Threads.Count));
        }
        catch (Exception ex)
        {
            Log.Debug("内存体检失败: " + ex.Message);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr hProcess, int uiFlags);

    private void TickTeam()
    {
        if (!_udpListening) return;
        if (_teamWorker == null) return;

        if (_teamBusy)
        {
            Log.Debug("_tick_team: 上一轮同步尚未完成，跳过本轮");
            return;
        }

        _teamWorker.Configure(_planeData);
        _teamBusy = true;
        try
        {
            _teamWorker.Run();
        }
        catch (Exception ex)
        {
            _teamBusy = false;
            Log.Warn("_tick_team: 投递同步任务失败: " + ex.Message);
        }
    }

    private void TickHouse()
    {
        if (!_missionRunning) return;

        int before = _messageDic.Count + _bullseyeDic.Count;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Pipeline.PurgeExpired(_messageDic, _config.RemainingTime, now);
        Pipeline.PurgeExpired(_bullseyeDic, _config.RemainingTime, now);

        // 选中的目标已过期 → 清掉选择，避免“指向”一个不存在的目标
        if (_selectedContactKey.HasValue && !_messageDic.ContainsKey(_selectedContactKey.Value))
            OnContactSelected(null);

        int after = _messageDic.Count + _bullseyeDic.Count;
        if (after != before)
        {
            Log.Debug($"清理过期标记: {before} → {after}");
            ScheduleRefresh();
        }
    }

    // =========================================================================
    // UDP 数据（对应 _on_udp_data；事件在后台线程触发，先切回 UI 线程）
    // =========================================================================

    private void OnUdpMessage(object sender, string message)
    {
        if (IsDisposed || Disposing) return;

        try
        {
            if (InvokeRequired) BeginInvoke(new Action<string>(OnUdpData), message);
            else OnUdpData(message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // 窗口正在关闭，丢弃这一帧
        }
    }

    private void OnUdpData(string message)
    {
        try
        {
            string[] parts = message.Split(',');
            if (parts.Length < 10) return;

            var data = new OwnShipData
            {
                Heading = ParseDouble(parts[4]),
                X = ParseDouble(parts[1]),
                Y = ParseDouble(parts[2]),
                Z = ParseDouble(parts[3]),
                Height = ParseDouble(parts[9]),
            };

            // 新格式（14+ 字段）：pitch(5), altBar(10), altRad(11), TAS(12), IAS(13)
            if (parts.Length >= 14)
            {
                data.Pitch = ParseDouble(parts[5]);
                data.AltBar = ParseDouble(parts[10]);
                data.AltRad = ParseDouble(parts[11]);
                data.TrueAirSpeed = ParseDouble(parts[12]);
                data.IndicatedAirSpeed = ParseDouble(parts[13]);
            }

            _planeData = data;
            ScheduleRefresh();
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or IndexOutOfRangeException)
        {
            Log.Warn("UDP 数据解析错误: " + ex.Message);
        }
    }

    private static double ParseDouble(string text) =>
        double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    // =========================================================================
    // 队友同步结果（对应 _on_team_result / _on_team_finished）
    // =========================================================================

    private void OnTeamResult(object sender, List<TeamMember> team)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnTeamResult(sender, team)));
            return;
        }

        if (!_missionRunning) return;
        if (team != null) _teamMembers = team;
        RefreshRadar();
    }

    private void OnTeamFinished(object sender, EventArgs e)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action<object, EventArgs>(OnTeamFinished), sender, e);
            return;
        }

        _teamBusy = false;
    }

    // =========================================================================
    // DCS 钩子消息源（对应 _start_hook_source / _on_dcs_message）
    // =========================================================================

    private void StartHookSource()
    {
        bool firstStart = _hookSource == null;

        if (firstStart)
        {
            _hookSource = new HookSource(
                string.IsNullOrEmpty(_config.HookLogPath) ? null : _config.HookLogPath,
                _config.MessageTtl,
                _config.HookHeartbeatTimeout);
            _hookSource.MessageReceived += OnDcsMessage;
            _hookSource.AliveChanged += OnHookAliveChanged;
            _hookSource.Stalled += OnHookStalled;
            _hookSource.FovChanged += OnHookFovChanged;
        }

        HookAlive = false;
        // 首次启动回填最近 120 s；停止后再开始保留读取位置，避免重复回填
        _hookSource.Start(resume: !firstStart);
    }

    private void OnHookAliveChanged(object sender, bool alive)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action<object, bool>(OnHookAliveChanged), sender, alive);
            return;
        }

        HookAlive = alive;
        if (alive)
        {
            Log.Info($"DCS 钩子已连接（{_hookSource.Path}）");
            SetHint("");
        }
        else
        {
            Log.Warn("DCS 钩子失联：检查 Scripts\\Hooks\\awacs_hook.lua 是否已安装、DCS 是否重启过");
            SetHint("（DCS 钩子失联）");
        }
    }

    /// <summary>钩子实时 FOV（度）变化：转给投弹页，null = 失效退回手填。</summary>
    private void OnHookFovChanged(object sender, double? fov)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action<object, double?>(OnHookFovChanged), sender, fov);
            return;
        }

        _ccipPage?.SetHookFov(fov);
    }

    private void OnHookStalled(object sender, EventArgs e)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action<object, EventArgs>(OnHookStalled), sender, e);
            return;
        }

        // 启动后一直没收到心跳
        SetHint("（未检测到 DCS 钩子）");
    }

    /// <summary>
    /// 提示钩子状态（对应 _set_hint）。Python 版只改窗口标题；这里同时写到
    /// 底部状态栏，便于在简要模式下也能看到（标题栏在简要模式被隐藏）。
    /// </summary>
    private void SetHint(string text)
    {
        _statusLabel.Text = text ?? "";
        Text = "AWACSMARK" + (text ?? "");
    }

    private void OnDcsMessage(object sender, DcsMessage msg)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action<object, DcsMessage>(OnDcsMessage), sender, msg);
            return;
        }

        if (!_missionRunning) return;
        if (msg == null) return;

        var context = new RouteContext
        {
            CallSign = _config.CallSign,
            MetricUnit = _config.AwacsMetricUnit,
            PlaneX = _planeData.X,
            PlaneZ = _planeData.Z,
            BullseyeX = _config.Bullseye.X,
            BullseyeZ = _config.Bullseye.Z,
            MessageDic = _messageDic,
            BullseyeDic = _bullseyeDic,
            Source = "hook",
            Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Format = _config.MessageFormat,
        };

        string mode;
        try
        {
            mode = Router.Route(msg, context);
        }
        catch (Exception ex)
        {
            // 单条消息解析失败不能影响后续
            Log.Error("DCS 消息解析异常: " + ex.Message);
            return;
        }

        if (mode == Router.ModeIgnored)
        {
            string preview = (msg.Text ?? "").Length > 60 ? msg.Text.Substring(0, 60) : (msg.Text ?? "");
            Log.Debug($"钩子[{msg.Kind}] 未识别，忽略: {preview}");
            return;
        }

        bool awacsMode = mode == Router.ModeAwacs || mode == Router.ModeAwacsEn;

        // 传统预警机通报没有单位，auto 时只能回退 km —— 提示一次
        if (awacsMode && _config.AwacsMetricUnit is not ("km" or "nm") && !_unitWarned)
        {
            _unitWarned = true;
            Log.Warn("传统预警机单位未定：已按 " + (mode == Router.ModeAwacs ? "km" : "nm") +
                     " 处理，请在设置中选择 KM 或 NM");
        }

        // 收到牛眼通报但靶眼没配置 → 所有点会堆在原点，提示一次
        if (awacsMode && _bullseyeDic.Count > 0 && !_bullseyeWarned
            && _config.Bullseye.X == 0 && _config.Bullseye.Z == 0)
        {
            _bullseyeWarned = true;
            Log.Warn("收到牛眼通报，但靶眼坐标未配置（0,0），标记位置会全部错误");
        }

        Log.Info($"钩子[{msg.Kind}] → {mode}（敌机 {_messageDic.Count} 条 / 牛眼 {_bullseyeDic.Count} 条）");
        RefreshRadar();
    }

    // =========================================================================
    // 退出
    // =========================================================================

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 关窗口前先停掉线程 / 定时器，否则后台线程还在跑
        if (_missionRunning)
        {
            try
            {
                EndMission();
            }
            catch (Exception ex)
            {
                Log.Warn("退出时停止任务失败: " + ex.Message);
            }
        }
        else if (_hookSource != null)
        {
            _hookSource.Stop();
        }

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshTimer.Stop();
        _teamTimer.Stop();
        _houseTimer.Stop();
        _memTimer.Stop();
        _refreshTimer.Dispose();
        _teamTimer.Dispose();
        _houseTimer.Dispose();
        _memTimer.Dispose();

        try { _ccipPage?.Shutdown(); } catch (Exception ex) { Log.Warn("关闭投弹页失败: " + ex.Message); }

        if (_hookSource != null)
        {
            _hookSource.Stop();
            _hookSource.Dispose();
            _hookSource = null;
        }

        if (_udpListener != null)
        {
            _udpListener.MessageReceived -= OnUdpMessage;
            _udpListener.Dispose();
            _udpListener = null;
            _udpListening = false;
        }

        base.OnFormClosed(e);
    }
}


