using System.Text;

namespace AWCASMARK.Setup;

/// <summary>安装界面：环境检测 + 安装位置 + 可选项 + 进度日志。</summary>
public sealed class SetupForm : Form
{
    private static readonly Color Background = Color.FromArgb(20, 20, 20);
    private static readonly Color PanelColor = Color.FromArgb(28, 28, 28);
    private static readonly Color TextColor = Color.FromArgb(220, 220, 220);
    private static readonly Color DimText = Color.FromArgb(150, 150, 150);
    private static readonly Color Accent = Color.FromArgb(0, 200, 120);

    private readonly InstallOptions _options;
    private readonly TextBox _dirBox = new();
    private readonly CheckBox _desktopCheck = new();
    private readonly CheckBox _hookCheck = new();
    private readonly CheckBox _jesterCheck = new();
    private readonly Label _runtimeLabel = new();
    private readonly Button _downloadButton = new();
    private readonly Button _recheckButton = new();
    private readonly ProgressBar _progress = new();
    private readonly TextBox _log = new();
    private readonly Button _installButton = new();
    private readonly Button _exitButton = new();
    private bool _runtimeOk;
    private bool _dpiApplied;
    private const int BaseWidth = 700;
    private const int BaseHeight = 620;
    private bool _installed;

    public SetupForm(InstallOptions options)
    {
        _options = options ?? new InstallOptions();
        BuildUi();
        CheckRuntime();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_dpiApplied) return;
        _dpiApplied = true;

        float scale = DeviceDpi / 96f;
        if (scale <= 1.01f) return;

        ClientSize = new Size((int)(BaseWidth * scale), (int)(BaseHeight * scale));
        ScaleChildrenBounds(Controls, scale);
    }

    private static void ScaleChildrenBounds(Control.ControlCollection controls, float scale)
    {
        foreach (Control control in controls)
        {
            control.Bounds = new Rectangle(
                (int)Math.Round(control.Left * scale),
                (int)Math.Round(control.Top * scale),
                (int)Math.Round(control.Width * scale),
                (int)Math.Round(control.Height * scale));
            if (control.HasChildren) ScaleChildrenBounds(control.Controls, scale);
        }
    }

    private void BuildUi()
    {
        Text = "AWCSMARK 安装程序";
        ClientSize = new Size(700, 620);
        AutoScaleMode = AutoScaleMode.None;   // 布局按 DeviceDpi 手动换算
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = Background;
        ForeColor = TextColor;
        Font = new Font("Microsoft YaHei UI", 9f);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

        // ---- 标题 ----
        var iconBox = new PictureBox
        {
            Bounds = new Rectangle(16, 14, 48, 48),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent,
        };
        try { iconBox.Image = Icon?.ToBitmap(); } catch (Exception) { }

        var title = new Label
        {
            Text = "AWCSMARK 安装程序",
            Bounds = new Rectangle(76, 16, 400, 28),
            Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold),
            ForeColor = TextColor,
            BackColor = Color.Transparent,
        };
        var subtitle = new Label
        {
            Text = "版本 " + Installer.DisplayVersion + "  ·  DCS 预警机标记辅助工具（.NET WinForms 版）",
            Bounds = new Rectangle(78, 46, 560, 20),
            ForeColor = DimText,
            BackColor = Color.Transparent,
        };

        // ---- 运行环境 ----
        GroupBox runtimeGroup = MakeGroup("运行环境", new Rectangle(16, 82, 668, 86));
        _runtimeLabel.Bounds = new Rectangle(14, 24, 630, 22);
        _runtimeLabel.BackColor = Color.Transparent;
        runtimeGroup.Controls.Add(_runtimeLabel);

        _downloadButton.Text = "下载 .NET 9 桌面运行时";
        _downloadButton.Bounds = new Rectangle(14, 50, 190, 26);
        StyleButton(_downloadButton, Color.FromArgb(40, 70, 60));
        _downloadButton.Click += (_, _) => Installer.OpenUrl(Installer.DotNetDownloadUrl);
        runtimeGroup.Controls.Add(_downloadButton);

        _recheckButton.Text = "重新检测";
        _recheckButton.Bounds = new Rectangle(212, 50, 100, 26);
        StyleButton(_recheckButton, Color.FromArgb(45, 45, 45));
        _recheckButton.Click += (_, _) => CheckRuntime();
        runtimeGroup.Controls.Add(_recheckButton);

        // ---- 安装位置 ----
        GroupBox dirGroup = MakeGroup("安装位置", new Rectangle(16, 176, 668, 76));
        _dirBox.Bounds = new Rectangle(14, 30, 520, 26);
        _dirBox.BackColor = Color.FromArgb(40, 40, 40);
        _dirBox.ForeColor = TextColor;
        _dirBox.BorderStyle = BorderStyle.FixedSingle;
        _dirBox.Text = _options.InstallDir;
        dirGroup.Controls.Add(_dirBox);

        var browse = new Button { Text = "浏览…", Bounds = new Rectangle(544, 30, 108, 26) };
        StyleButton(browse, Color.FromArgb(45, 45, 45));
        browse.Click += (_, _) => BrowseInstallDir();
        dirGroup.Controls.Add(browse);

        // ---- 可选项 ----
        GroupBox optionGroup = MakeGroup("安装选项", new Rectangle(16, 260, 668, 148));
        _hookCheck.Text = "写入 DCS 钩子脚本（awacs_hook.lua、AWCSMARK.lua、Export.lua 挂载行）";
        _hookCheck.Bounds = new Rectangle(14, 22, 630, 22);
        _hookCheck.Checked = _options.InstallHookScripts;
        StyleCheck(_hookCheck);

        var hookHint = new Label
        {
            Text = "已存在会备份为 .bak 再覆盖；改完需要完全重启 DCS 才生效",
            Bounds = new Rectangle(34, 44, 620, 18),
            ForeColor = DimText,
            BackColor = Color.Transparent,
        };

        _jesterCheck.Text = "安装 F-4E 杰哥 mod（awacsmart，点击雷达标记让 Jester 指过去）";
        _jesterCheck.Bounds = new Rectangle(14, 66, 630, 22);
        _jesterCheck.Checked = _options.InstallJesterMod;
        StyleCheck(_jesterCheck);

        var jesterHint = new Label
        {
            Text = "会注释 MissionScripting.lua 的 sanitizeModule('io')（备份 .awcsmk.bak）；联机请留意服务器规则",
            Bounds = new Rectangle(34, 88, 620, 18),
            ForeColor = DimText,
            BackColor = Color.Transparent,
        };

        _desktopCheck.Text = "创建桌面快捷方式";
        _desktopCheck.Bounds = new Rectangle(14, 112, 300, 22);
        _desktopCheck.Checked = _options.CreateShortcut;
        StyleCheck(_desktopCheck);

        optionGroup.Controls.Add(_hookCheck);
        optionGroup.Controls.Add(hookHint);
        optionGroup.Controls.Add(_jesterCheck);
        optionGroup.Controls.Add(jesterHint);
        optionGroup.Controls.Add(_desktopCheck);

        // ---- 日志 ----
        _log.Bounds = new Rectangle(16, 420, 668, 122);
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Vertical;
        _log.BackColor = Color.FromArgb(14, 14, 14);
        _log.ForeColor = Color.FromArgb(190, 220, 200);
        _log.BorderStyle = BorderStyle.FixedSingle;
        _log.Font = new Font("Consolas", 9f);

        _progress.Bounds = new Rectangle(16, 556, 520, 18);
        _progress.Minimum = 0;
        _progress.Maximum = 100;
        _progress.Style = ProgressBarStyle.Continuous;

        _installButton.Text = "安装";
        _installButton.Bounds = new Rectangle(552, 548, 132, 30);
        StyleButton(_installButton, Color.FromArgb(0, 110, 70));
        _installButton.Click += (_, _) => OnInstallClick();

        _exitButton.Text = "退出";
        _exitButton.Bounds = new Rectangle(552, 582, 132, 26);
        StyleButton(_exitButton, Color.FromArgb(45, 45, 45));
        _exitButton.Click += (_, _) => Close();

        Controls.AddRange(new Control[]
        {
            iconBox, title, subtitle, runtimeGroup, dirGroup, optionGroup,
            _log, _progress, _installButton, _exitButton,
        });
    }

    private static GroupBox MakeGroup(string text, Rectangle bounds)
    {
        return new GroupBox
        {
            Text = "  " + text,
            Bounds = bounds,
            ForeColor = Color.FromArgb(180, 180, 180),
            BackColor = PanelColor,
            Font = new Font("Microsoft YaHei UI", 9f),
        };
    }

    private static void StyleButton(Button button, Color back)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 70);
        button.BackColor = back;
        button.ForeColor = TextColor;
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
    }

    private static void StyleCheck(CheckBox check)
    {
        check.BackColor = Color.Transparent;
        check.ForeColor = TextColor;
        check.FlatStyle = FlatStyle.Standard;
    }

    // =========================================================================
    // 环境检测
    // =========================================================================

    private void CheckRuntime()
    {
        (bool ok, string version) = Installer.CheckDotNet9();
        _runtimeOk = ok;
        if (ok)
        {
            _runtimeLabel.Text = "✓ 已检测到 .NET 9 桌面运行时（Microsoft.WindowsDesktop.App " + version + "）";
            _runtimeLabel.ForeColor = Accent;
            _downloadButton.Visible = false;
        }
        else
        {
            _runtimeLabel.Text = "✗ 未检测到 .NET 9 桌面运行时，程序无法启动，请先安装";
            _runtimeLabel.ForeColor = Color.FromArgb(255, 90, 90);
            _downloadButton.Visible = true;
        }
        _installButton.Enabled = true;
    }

    private void BrowseInstallDir()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择 AWCSMARK 安装目录",
            SelectedPath = _dirBox.Text,
            ShowNewFolderButton = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _dirBox.Text = dialog.SelectedPath;
    }

    // =========================================================================
    // 安装
    // =========================================================================

    private void OnInstallClick()
    {
        if (_installed)
        {
            Close();
            return;
        }

        if (!_runtimeOk)
        {
            DialogResult result = MessageBox.Show(this,
                "没有检测到 .NET 9 桌面运行时，安装后程序无法启动。\n\n" +
                "要现在打开下载页面吗？装好后回到这里点“重新检测”。",
                "缺少 .NET 运行环境", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (result == DialogResult.Yes) Installer.OpenUrl(Installer.DotNetDownloadUrl);
            return;
        }

        string dir = _dirBox.Text.Trim();
        if (string.IsNullOrEmpty(dir))
        {
            MessageBox.Show(this, "请先选择安装目录。", "提示",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _options.InstallDir = dir;
        _options.CreateShortcut = _desktopCheck.Checked;
        _options.InstallHookScripts = _hookCheck.Checked;
        _options.InstallJesterMod = _jesterCheck.Checked;

        SetBusy(true);
        AppendLog("安装到：" + dir);

        try
        {
            Installer.Install(_options, Report);
        }
        catch (Exception ex)
        {
            Report(0, "✗ 安装失败：" + ex.Message);
            MessageBox.Show(this, "安装失败：\n" + ex.Message, "安装失败",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetBusy(false);
            return;
        }

        _installed = true;
        _installButton.Text = "完成";
        _installButton.Enabled = true;
        _exitButton.Text = "关闭";
        _jesterCheck.Enabled = false;
        _hookCheck.Enabled = false;
        _desktopCheck.Enabled = false;
        _dirBox.Enabled = false;

        DialogResult launch = MessageBox.Show(this,
            "安装完成。要现在启动 AWCSMARK 吗？", "安装完成",
            MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (launch == DialogResult.Yes)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Path.Combine(dir, Installer.AppExeName)) { UseShellExecute = true });
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "启动失败：" + ex.Message);
            }
        }
    }

    private void SetBusy(bool busy)
    {
        _installButton.Enabled = !busy;
        _exitButton.Enabled = !busy;
        _dirBox.Enabled = !busy;
        _hookCheck.Enabled = !busy;
        _jesterCheck.Enabled = !busy;
        _desktopCheck.Enabled = !busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
    }

    private void Report(int percent, string message)
    {
        if (percent > _progress.Value) _progress.Value = Math.Min(100, percent);
        AppendLog(message);
        Application.DoEvents();
    }

    private void AppendLog(string message)
    {
        _log.AppendText($"{DateTime.Now:HH:mm:ss}  {message}{Environment.NewLine}");
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }
}



