using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AWCSMARK.Ccip;
using AWCSMARK.Core;
using AWCSMARK.Net;

namespace AWCSMARK.Ui;

/// <summary>
/// 参数输入对话框（对应 Python 版 ui/settings_dialog.py）：三个标签页
/// 「基本 / 功能 / 服务器」，确认时写回 <see cref="AppConfig"/> 并落盘。
///
/// 与 Python 版一致的行为：
/// <list type="bullet">
/// <item>非模态打开（主窗口用 Show() 而不是 ShowDialog()）；</item>
/// <item>确认前校验呼号；数值格式错误弹提示框并中止保存；</item>
/// <item>「显示队友」控制小队代码可用性，「使用默认服务器」控制地址/端口可用性；</item>
/// <item>服务器连通测试使用 <see cref="HttpTeamClient.CheckServerHealth"/>（3 秒超时）。</item>
/// </list>
/// 布局尺寸按逻辑像素书写，<see cref="Form.OnHandleCreated"/> 里按实际 DPI 换算
/// （WinForms 在句柄创建前拿不到准确 DPI）。
/// </summary>
public sealed class SettingsDialog : Form
{
    private readonly AppConfig _config;
    private readonly ToolTip _toolTip = new();

    // ---- 标签页 ----
    private ThemeTabBar _tabBar;
    private Panel _pageHost;
    private Panel[] _pages;

    // ---- 基本 ----
    private TextBox _callSignEdit;
    private TextBox _bullsEyeLong;
    private TextBox _bullsEyeLat;
    private ThemeButton _bullsEyePick;
    private ThemeButton _bullsEyeFill;
    private TargetPicker _bullsEyePicker;
    private readonly Func<AircraftState> _stateProvider;
    private ComboBox _unitCombo;
    private ComboBox _fontScaleCombo;
    private TextBox _remainTimeEdit;
    private TextBox _messageTtlEdit;

    // ---- 功能 ----
    private ThemeCheckBox _showEnemyCheck;
    private ThemeCheckBox _showFriendCheck;
    private ThemeCheckBox _jesterEnabledCheck;
    private TextBox _teamCodeEdit;
    private ComboBox _formatCombo;

    // ---- 服务器 ----
    private ThemeCheckBox _serverCheck;
    private TextBox _serverHostEdit;
    private TextBox _portEdit;
    private Label _logShow;

    // ---- 底部按钮 ----
    private ThemeButton _okButton;
    private ThemeButton _cancelButton;
    private Panel _buttonRow;

    private bool _built;

    public SettingsDialog(AppConfig config, Func<AircraftState> stateProvider = null)
    {
        _config = config ?? AppConfig.Instance;
        _stateProvider = stateProvider;

        Text = "信息输入";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.None;   // 自行按 DPI 换算
        BackColor = Theme.DialogBackground;
        ForeColor = Theme.TextColor;
        Font = Theme.UiFont;
        KeyPreview = true;

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
        };
    }

    /// <summary>逻辑像素 → 设备像素。</summary>
    private int S(int logical) => Theme.Scale(this, logical);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_built) return;
        _built = true;

        ClientSize = new Size(S(500), S(420));
        MinimumSize = new Size(S(460), S(380));

        BuildUi();
        PopulateFromConfig();
        LayoutButtons();
    }

    // =========================================================================
    // 界面搭建
    // =========================================================================

    private void BuildUi()
    {
        // ---- 底部按钮行 ----
        _buttonRow = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = S(40),
            BackColor = Theme.DialogBackground,
        };
        _okButton = Theme.MakeButton("确认", S(80));
        _cancelButton = Theme.MakeButton("取消", S(80));
        _okButton.Click += (_, _) => OnAccept();
        _cancelButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };
        _buttonRow.Controls.Add(_okButton);
        _buttonRow.Controls.Add(_cancelButton);
        _buttonRow.Resize += (_, _) => LayoutButtons();

        // ---- 标签栏 ----
        _tabBar = new ThemeTabBar { Dock = DockStyle.Top, Height = S(30) };
        _tabBar.AddTab("基本");
        _tabBar.AddTab("功能");
        _tabBar.AddTab("服务器");
        _tabBar.SelectedIndexChanged += (_, _) => ShowPage(_tabBar.SelectedIndex);

        // ---- 页面容器 ----
        _pageHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.DialogBackground,
        };
        _pageHost.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.GroupBorder);
            e.Graphics.DrawRectangle(pen, 0, 0, _pageHost.Width - 1, _pageHost.Height - 1);
        };

        _pages = new[] { BuildBasicPage(), BuildFeaturesPage(), BuildServerPage() };
        foreach (Panel page in _pages) _pageHost.Controls.Add(page);
        ShowPage(0);

        // 注意：WinForms 的 Dock 按 z 序反向处理，Fill 必须最先添加。
        Controls.Add(_pageHost);
        Controls.Add(_tabBar);
        Controls.Add(_buttonRow);
    }

    private void LayoutButtons()
    {
        if (_buttonRow == null || _okButton == null) return;

        int width = S(80);
        int gap = S(8);
        int y = S(8);
        int height = S(26);

        _cancelButton.SetBounds(_buttonRow.ClientSize.Width - gap - width, y, width, height);
        _okButton.SetBounds(_buttonRow.ClientSize.Width - gap - width - gap - width, y, width, height);
    }

    private void ShowPage(int index)
    {
        if (_pages == null) return;
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visible = i == index;
        if (_tabBar.SelectedIndex != index) _tabBar.SelectedIndex = index;
    }

    /// <summary>
    /// 单列页面：行高固定（逻辑像素），最后一行为自适应填充；控件按 Fill 撑满所在行。
    /// 行高里已经包含行间距（控件底部 Margin），避免 AutoSize 与 GroupBox 首选尺寸打架。
    /// </summary>
    private TableLayoutPanel NewPage(params int[] rowHeights)
    {
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.DialogBackground,
            ColumnCount = 1,
            RowCount = rowHeights.Length + 1,
            Padding = new Padding(S(12)),
            AutoScroll = true,
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        foreach (int height in rowHeights)
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        return page;
    }

    private void AddRow(TableLayoutPanel page, Control control, int row, bool stretch = true)
    {
        control.Dock = stretch ? DockStyle.Fill : DockStyle.Left;
        control.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        control.Margin = new Padding(0, 0, 0, S(8));
        page.Controls.Add(control, 0, row);
    }

    /// <summary>只有标题 + 一个输入控件的分组。</summary>
    private GroupBox MakeFieldGroup(string title, Control field, int height, bool fill = false)
    {
        GroupBox group = Theme.MakeGroupBox(title, height);
        if (fill) group.Dock = DockStyle.Fill;
        group.Controls.Add(field);

        void Layout()
        {
            int y = fill ? S(30) : S(26);
            field.SetBounds(S(10), y, Math.Max(S(40), group.ClientSize.Width - S(20)), S(24));
        }

        group.Resize += (_, _) => Layout();
        Layout();
        return group;
    }

    /// <summary>标题 + 若干「说明 : 输入控件」行的分组。</summary>
    private GroupBox MakeFormGroup(string title, int height,
                                   params (string LabelText, Control Field)[] rows)
    {
        GroupBox group = Theme.MakeGroupBox(title, height);
        var labels = new Label[rows.Length];

        for (int i = 0; i < rows.Length; i++)
        {
            labels[i] = Theme.MakeLabel(rows[i].LabelText, Color.FromArgb(0xbb, 0xbb, 0xbb));
            group.Controls.Add(labels[i]);
            group.Controls.Add(rows[i].Field);
        }

        void Layout()
        {
            for (int i = 0; i < rows.Length; i++)
            {
                int y = S(26) + i * S(30);
                labels[i].SetBounds(S(12), y + S(4), S(108), S(20));
                rows[i].Field.SetBounds(S(122), y, Math.Max(S(40), group.ClientSize.Width - S(134)), S(24));
            }
        }

        group.Resize += (_, _) => Layout();
        Layout();
        return group;
    }

    // =========================================================================
    // 基本标签页：代号、靶眼坐标、单位、残留时间、消息保留窗口
    // =========================================================================

    /// <summary>懒创建靶眼取点器（取点/填入共用）。</summary>
    private TargetPicker EnsureBullseyePicker()
    {
        if (_bullsEyePicker != null) return _bullsEyePicker;
        if (_stateProvider == null) return null;

        _bullsEyePicker = new TargetPicker(() =>
        {
            AircraftState s = _stateProvider();
            if (s == null) return (false, 0.0, 0.0, 0.0, "没有飞机状态：先打开「投弹」页");
            if (s.AgeSeconds > 1.0) return (false, 0.0, 0.0, 0.0, "DCS 数据过期（暂停时请先恢复）");
            if (!s.CamPos.HasValue) return (false, 0.0, 0.0, 0.0, "没有相机位置");
            double alt = s.CamTerrain ?? s.Ground ?? 0.0;
            return (true, s.CamPos.Value.X, s.CamPos.Value.Z, alt, "");
        });
        _bullsEyePicker.Picked += (x, z, alt) =>
        {
            _bullsEyeLong.Text = FormatNumber(x);
            _bullsEyeLat.Text = FormatNumber(z);
            _bullsEyePick.Text = "地图取点";
            _bullsEyeFill.Text = "已填入";
        };
        _bullsEyePicker.Failed += reason =>
        {
            _bullsEyePick.Text = "地图取点";
            _bullsEyeFill.Text = string.IsNullOrEmpty(reason) ? "取点失败" : reason;
        };
        return _bullsEyePicker;
    }

    /// <summary>「地图取点」：进/出取点态（DCS 窗口中心显示准心）。</summary>
    private void ToggleBullseyePick()
    {
        TargetPicker picker = EnsureBullseyePicker();
        if (picker == null)
        {
            _bullsEyeFill.Text = "无数据源";
            return;
        }

        picker.Toggle();
        _bullsEyePick.Text = picker.Active ? "取消取点" : "地图取点";
    }

    /// <summary>「填入」：直接把当前相机位置写进 X / Z。</summary>
    private void FillBullseyeFromCamera()
    {
        TargetPicker picker = EnsureBullseyePicker();
        if (picker == null)
        {
            _bullsEyeFill.Text = "无数据源";
            return;
        }
        picker.SampleNow();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _bullsEyePicker?.Dispose(); } catch (Exception) { }
            _bullsEyePicker = null;
        }
        base.Dispose(disposing);
    }

    private Panel BuildBasicPage()
    {
        TableLayoutPanel page = NewPage(S(66), S(126), S(86));

        _callSignEdit = Theme.MakeTextBox();
        _callSignEdit.PlaceholderText = "例如: Springfield1";
        _toolTip.SetToolTip(_callSignEdit, "预警机叫你的呼号，含字母和数字");
        AddRow(page, MakeFieldGroup("呼号 (Callsign)", _callSignEdit, S(58)), 0);

        _bullsEyeLong = Theme.MakeTextBox();
        _bullsEyeLong.PlaceholderText = "X / 经度";
        _bullsEyeLat = Theme.MakeTextBox();
        _bullsEyeLat.PlaceholderText = "Z / 纬度";

        // 第三行：两个按钮 —— 「地图取点」进/出取点态，「填入」立即取样最近一帧相机位置
        var pickRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.DialogBackground,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        _bullsEyePick = Theme.MakeButton("地图取点", S(110));
        _bullsEyePick.Margin = new Padding(0, 0, S(8), 0);
        _bullsEyePick.Click += (_, _) => ToggleBullseyePick();
        _toolTip.SetToolTip(_bullsEyePick,
            "进入取点态：DCS 窗口中心出现准心；\n在 F10 里把靶眼拖到准心下，再点「填入」。");
        _bullsEyeFill = Theme.MakeButton("填入", S(80));
        _bullsEyeFill.Click += (_, _) => FillBullseyeFromCamera();
        _toolTip.SetToolTip(_bullsEyeFill, "把当前相机位置（F10 地图焦点）填进 X / Z");
        pickRow.Controls.Add(_bullsEyePick);
        pickRow.Controls.Add(_bullsEyeFill);

        AddRow(page, MakeFormGroup("靶眼坐标 (Bullseye)", S(118),
                                   ("X (经度):", _bullsEyeLong),
                                   ("Z (纬度):", _bullsEyeLat),
                                   ("", pickRow)), 1);

        // 四个小分组并排：单位 / 敌机残留时间 / 消息保留窗口 / 雷达字号
        var row = new TableLayoutPanel
        {
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Theme.DialogBackground,
            Margin = new Padding(0, 0, 0, S(8)),
            Dock = DockStyle.Fill,
        };
        for (int i = 0; i < 4; i++)
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _unitCombo = Theme.MakeComboBox(S(80));
        _unitCombo.Items.AddRange(new object[] { "auto", "KM", "NM" });
        _unitCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _toolTip.SetToolTip(_unitCombo,
            "auto：SPS/BSC 面板自动识别（推荐）；\n传统预警机通报没有单位，请直接选 KM 或 NM");
        GroupBox unitGroup = MakeFieldGroup("预警机通报单位", _unitCombo, S(78), fill: true);
        unitGroup.Margin = new Padding(0, 0, S(6), 0);

        _remainTimeEdit = Theme.MakeTextBox();
        _remainTimeEdit.PlaceholderText = "90";
        _toolTip.SetToolTip(_remainTimeEdit, "敌机信息在屏幕上消失的时间（秒）");
        GroupBox remainGroup = MakeFieldGroup("敌机残留时间 (秒)", _remainTimeEdit, S(78), fill: true);
        remainGroup.Margin = new Padding(0, 0, S(6), 0);

        _messageTtlEdit = Theme.MakeTextBox();
        _messageTtlEdit.PlaceholderText = "120";
        _toolTip.SetToolTip(_messageTtlEdit,
            "只读取最近 N 秒的预警机通报（钩子日志窗口），建议不小于残留时间");
        GroupBox ttlGroup = MakeFieldGroup("消息保留窗口 (秒)", _messageTtlEdit, S(78), fill: true);
        ttlGroup.Margin = new Padding(0, 0, S(6), 0);

        _fontScaleCombo = Theme.MakeComboBox(S(80));
        _fontScaleCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        for (int i = 0; i < FontScaleValues.Length; i++)
            _fontScaleCombo.Items.Add(FontScaleLabels[i]);
        _toolTip.SetToolTip(_fontScaleCombo,
            "雷达上的字号（高度数字、机型、方位角）\n" +
            "调大后数字更清楚，标注重叠时可用「小」");
        GroupBox fontGroup = MakeFieldGroup("雷达字号", _fontScaleCombo, S(78), fill: true);
        fontGroup.Margin = new Padding(0);

        row.Controls.Add(unitGroup, 0, 0);
        row.Controls.Add(remainGroup, 1, 0);
        row.Controls.Add(ttlGroup, 2, 0);
        row.Controls.Add(fontGroup, 3, 0);

        page.Controls.Add(row, 0, 2);
        return page;
    }

    // =========================================================================
    // 功能标签页：显示选项、小队代码、消息格式、Jester 联动
    // =========================================================================

    private Panel BuildFeaturesPage()
    {
        TableLayoutPanel page = NewPage(S(84), S(66), S(66), S(68));

        GroupBox switches = Theme.MakeGroupBox("显示选项", S(76));
        switches.Dock = DockStyle.Fill;
        _showEnemyCheck = Theme.MakeCheckBox("显示敌机", Theme.DialogBackground);
        _showFriendCheck = Theme.MakeCheckBox("显示队友（需小队代码匹配）", Theme.DialogBackground);
        _showFriendCheck.CheckedChanged += (_, _) => OnShowFriendChanged();
        switches.Controls.Add(_showEnemyCheck);
        switches.Controls.Add(_showFriendCheck);
        switches.Resize += (_, _) =>
        {
            _showEnemyCheck.Location = new Point(S(14), S(24));
            _showFriendCheck.Location = new Point(S(14), S(46));
        };
        AddRow(page, switches, 0);

        _teamCodeEdit = Theme.MakeTextBox();
        _teamCodeEdit.PlaceholderText = "例如: 9214";
        _toolTip.SetToolTip(_teamCodeEdit, "和其他人代码一样，会显示对应小队");
        AddRow(page, MakeFormGroup("小队识别", S(58), ("小队代码:", _teamCodeEdit)), 1);

        _formatCombo = Theme.MakeComboBox(S(220));
        _formatCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach ((string value, string label) in Constants.FormatChoices)
            _formatCombo.Items.Add(new FormatChoice(value, label));
        _toolTip.SetToolTip(_formatCombo,
            "auto：按文本特征自动识别（推荐）\n" +
            "SPS/BSC 只是通报的排版格式，与服务器无关；\n" +
            "遇到认不出的格式时可在这里强制指定");
        AddRow(page, MakeFormGroup("消息格式", S(58), ("格式:", _formatCombo)), 2);

        GroupBox jesterGroup = Theme.MakeGroupBox("Jester 联动（F-4E）", S(60));
        jesterGroup.Dock = DockStyle.Fill;
        _jesterEnabledCheck = Theme.MakeCheckBox(
            "启用「杰哥」面板（点击雷达标记 → 让 Jester 把雷达指过去）", Theme.DialogBackground);
        _toolTip.SetToolTip(_jesterEnabledCheck,
            "需要先在保存的游戏里安装 awacsmart mod，并允许 Jester 读取文件");
        jesterGroup.Controls.Add(_jesterEnabledCheck);
        jesterGroup.Resize += (_, _) => _jesterEnabledCheck.Location = new Point(S(14), S(25));
        AddRow(page, jesterGroup, 3);

        return page;
    }

    // =========================================================================
    // 服务器标签页：默认服务器开关、地址 / 端口、连通测试
    // =========================================================================

    private Panel BuildServerPage()
    {
        TableLayoutPanel page = NewPage(S(32), S(168));

        _serverCheck = Theme.MakeCheckBox("使用默认服务器", Theme.DialogBackground);
        _serverCheck.CheckedChanged += (_, _) => OnServerCheckChanged();
        _serverCheck.Margin = new Padding(S(2), 0, 0, S(10));
        page.Controls.Add(_serverCheck, 0, 0);

        var group = Theme.MakeGroupBox("服务器连接", S(160));
        group.Dock = DockStyle.Fill;
        group.Margin = new Padding(0, 0, 0, S(8));

        _serverHostEdit = Theme.MakeTextBox();
        _serverHostEdit.PlaceholderText = Constants.DefaultServerHost;
        _portEdit = Theme.MakeTextBox();
        _portEdit.PlaceholderText = Constants.DefaultServerPort.ToString(CultureInfo.InvariantCulture);

        var hostLabel = Theme.MakeLabel("地址:", Color.FromArgb(0xbb, 0xbb, 0xbb));
        var portLabel = Theme.MakeLabel("端口:", Color.FromArgb(0xbb, 0xbb, 0xbb));

        var testButton = Theme.MakeButton("服务器连通测试", S(140));
        testButton.Click += (_, _) => TestConnection();

        _logShow = new Label
        {
            AutoSize = false,
            Font = Theme.UiFont,
            ForeColor = Color.FromArgb(0x88, 0x88, 0x88),
            BackColor = Color.Transparent,
            Text = "",
        };

        group.Controls.Add(hostLabel);
        group.Controls.Add(_serverHostEdit);
        group.Controls.Add(portLabel);
        group.Controls.Add(_portEdit);
        group.Controls.Add(testButton);
        group.Controls.Add(_logShow);

        void Layout()
        {
            int width = Math.Max(S(40), group.ClientSize.Width - S(134));
            hostLabel.SetBounds(S(12), S(30), S(108), S(20));
            _serverHostEdit.SetBounds(S(122), S(26), width, S(24));
            portLabel.SetBounds(S(12), S(60), S(108), S(20));
            _portEdit.SetBounds(S(122), S(56), width, S(24));
            testButton.SetBounds(S(12), S(94), S(140), S(26));
            _logShow.SetBounds(S(12), S(126), Math.Max(S(40), group.ClientSize.Width - S(24)), S(22));
        }

        group.Resize += (_, _) => Layout();
        Layout();

        page.Controls.Add(group, 0, 1);
        return page;
    }

    // =========================================================================
    // 从配置填充（对应 _populate_from_config）
    // =========================================================================

    private void PopulateFromConfig()
    {
        // 基本 — 呼号
        _callSignEdit.Text = (_config.CallSign.Text ?? "") + (_config.CallSign.Num ?? "");

        // 基本 — 靶眼
        _bullsEyeLong.Text = FormatNumber(_config.Bullseye.X);
        _bullsEyeLat.Text = FormatNumber(_config.Bullseye.Z);

        // 基本 — 单位 & 时间
        string unit = (_config.AwacsMetricUnit ?? "auto").ToLowerInvariant();
        _unitCombo.SelectedIndex = unit switch { "km" => 1, "nm" => 2, _ => 0 };
        _remainTimeEdit.Text = _config.RemainingTime.ToString(CultureInfo.InvariantCulture);
        _messageTtlEdit.Text = _config.MessageTtl.ToString(CultureInfo.InvariantCulture);

        // 基本 — 雷达字号：选最接近当前配置的一档
        int fontIndex = 0;
        double bestDelta = double.MaxValue;
        for (int i = 0; i < FontScaleValues.Length; i++)
        {
            double delta = Math.Abs(FontScaleValues[i] - _config.RadarFontScale);
            if (delta < bestDelta) { bestDelta = delta; fontIndex = i; }
        }
        _fontScaleCombo.SelectedIndex = fontIndex;

        // 功能
        _showEnemyCheck.Checked = _config.ShowEnemy;
        _showFriendCheck.Checked = _config.ShowFriend;
        _jesterEnabledCheck.Checked = _config.JesterEnabled;
        _teamCodeEdit.Text = _config.TeamCode ?? "";

        int formatIndex = 0;
        for (int i = 0; i < _formatCombo.Items.Count; i++)
        {
            if (_formatCombo.Items[i] is FormatChoice choice &&
                string.Equals(choice.Value, _config.MessageFormat, StringComparison.OrdinalIgnoreCase))
            {
                formatIndex = i;
                break;
            }
        }
        _formatCombo.SelectedIndex = formatIndex;

        // 服务器
        _serverCheck.Checked = _config.IsDefaultServer;
        _serverHostEdit.Text = _config.ServerIp ?? "";
        _portEdit.Text = _config.ServerPort.ToString(CultureInfo.InvariantCulture);

        OnShowFriendChanged();
        OnServerCheckChanged();
    }

    /// <summary>数字文本：整数不带小数点，其余用不变文化（避免中文区域把 0.5 写成 0,5）。</summary>
    private static string FormatNumber(double value)
    {
        if (Math.Abs(value) < 1e15 && Math.Abs(value - Math.Round(value)) < 1e-9)
            return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    // =========================================================================
    // 复选框联动（对应 _on_show_friend_changed / _on_server_check_changed）
    // =========================================================================

    private void OnShowFriendChanged()
    {
        bool enabled = _showFriendCheck.Checked;
        _teamCodeEdit.Enabled = enabled;
        _teamCodeEdit.BackColor = enabled ? Theme.InputBackground : Theme.WindowBackground;
        _teamCodeEdit.ForeColor = enabled ? Theme.InputText : Theme.DisabledText;
    }

    private void OnServerCheckChanged()
    {
        bool useDefault = _serverCheck.Checked;
        foreach (TextBox box in new[] { _serverHostEdit, _portEdit })
        {
            box.Enabled = !useDefault;
            box.BackColor = useDefault ? Theme.WindowBackground : Theme.InputBackground;
            box.ForeColor = useDefault ? Theme.DisabledText : Theme.InputText;
        }
    }

    // =========================================================================
    // 连接测试（对应 _test_connection）
    // =========================================================================

    private void TestConnection()
    {
        _logShow.Text = "正在测试连接...";
        _logShow.ForeColor = Color.FromArgb(0xff, 0xcc, 0x00);

        string host;
        int port;
        if (_serverCheck.Checked)
        {
            host = Constants.DefaultServerHost;
            port = Constants.DefaultServerPort;
        }
        else
        {
            host = _serverHostEdit.Text.Trim();
            if (!int.TryParse(_portEdit.Text.Trim(), NumberStyles.Integer,
                              CultureInfo.InvariantCulture, out port))
            {
                _logShow.Text = "⚠ 端口号格式错误！";
                _logShow.ForeColor = Color.FromArgb(0xff, 0x44, 0x44);
                return;
            }
        }

        // 与 Python 版一致：同步阻塞最多 3 秒（期间界面不刷新）
        bool reachable = HttpTeamClient.CheckServerHealth(host, port);
        _logShow.Text = reachable ? "✓ 连接测试成功！" : "✗ 连接测试失败";
        _logShow.ForeColor = reachable
            ? Color.FromArgb(0x00, 0xcc, 0x77)
            : Color.FromArgb(0xff, 0x44, 0x44);
    }

    // =========================================================================
    // 确认保存（对应 _on_accept）
    // =========================================================================

    private void OnAccept()
    {
        string callSignText = _callSignEdit.Text.Trim();
        if (callSignText.Length == 0 || callSignText == "abc9527")
        {
            MessageBox.Show(this, "请至少输入代号 (Callsign)。", "输入错误",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            // 呼号：字母段 + 数字段
            _config.CallSign.Text = new string(callSignText.Where(char.IsLetter).ToArray());
            _config.CallSign.Num = new string(callSignText.Where(char.IsDigit).ToArray());

            // 靶眼坐标
            _config.Bullseye.Z = ParseDouble(_bullsEyeLat.Text.Trim(), 0.0);
            _config.Bullseye.X = ParseDouble(_bullsEyeLong.Text.Trim(), 0.0);

            // 单位
            _config.AwacsMetricUnit = _unitCombo.SelectedIndex switch
            {
                1 => "km",
                2 => "nm",
                _ => "auto",
            };
            _config.RemainingTime = ParseInt(_remainTimeEdit.Text.Trim(), 90);
            _config.MessageTtl = Math.Max(10, ParseInt(_messageTtlEdit.Text.Trim(), 120));

            // 雷达字号：取所选档位（未知档位回退 1.2）
            int fontIndex = _fontScaleCombo.SelectedIndex;
            _config.RadarFontScale = fontIndex >= 0 && fontIndex < FontScaleValues.Length
                ? FontScaleValues[fontIndex]
                : 1.2;

            // 小队
            _config.TeamCode = _teamCodeEdit.Text.Trim();

            // 消息格式（SPS/BSC 只是文本格式，不是服务器类型）
            _config.MessageFormat = _formatCombo.SelectedItem is FormatChoice format
                ? format.Value
                : Constants.FormatAuto;

            // 服务器
            _config.ServerIp = _serverHostEdit.Text.Trim();
            _config.ServerPort = ParseInt(_portEdit.Text.Trim(), Constants.DefaultServerPort);
        }
        catch (FormatException ex)
        {
            MessageBox.Show(this, "数值格式错误: " + ex.Message, "输入错误",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // 功能开关
        _config.ShowEnemy = _showEnemyCheck.Checked;
        _config.ShowFriend = _showFriendCheck.Checked;
        _config.JesterEnabled = _jesterEnabledCheck.Checked;
        _config.IsDefaultServer = _serverCheck.Checked;

        // 持久化
        _config.SaveToDisk();

        DialogResult = DialogResult.OK;
        Close();
    }

    /// <summary>对应 Python 的 <c>float(text or "0")</c>（空串按 0 处理）。</summary>
    private static double ParseDouble(string text, double fallback)
    {
        if (string.IsNullOrEmpty(text)) return fallback;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            return value;
        throw new FormatException($"无法解析为数字: {text}");
    }

    /// <summary>对应 Python 的 <c>int(text or default)</c>（空串用默认值）。</summary>
    private static int ParseInt(string text, int fallback)
    {
        if (string.IsNullOrEmpty(text)) return fallback;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            return value;
        throw new FormatException($"无法解析为整数: {text}");
    }

    // =========================================================================
    // 雷达字号档位
    // =========================================================================

    /// <summary>可选字号倍率（与下拉项一一对应）。</summary>
    private static readonly double[] FontScaleValues = { 0.9, 1.0, 1.2, 1.4 };

    /// <summary>字号下拉的显示文本。</summary>
    private static readonly string[] FontScaleLabels = { "小 0.9x", "标准 1.0x", "大 1.2x", "特大 1.4x" };

    /// <summary>消息格式下拉项：显示中文标签、保存协议值。</summary>
    private sealed class FormatChoice
    {
        public FormatChoice(string value, string label)
        {
            Value = value;
            Label = label;
        }

        public string Value { get; }

        public string Label { get; }

        public override string ToString() => Label;
    }
}
