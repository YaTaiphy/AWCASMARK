using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using AWCSMARK.Core;
using AWCSMARK.Ui;

namespace UiSmoke;

/// <summary>
/// 无交互的 UI 冒烟测试：不打开面向用户的窗口（主窗体放在屏幕外），
/// 只验证布局、绘制、简要模式、杰哥定位、设置对话框能否正常构造与工作。
/// </summary>
internal static class Program
{
    private static int _failures;
    private static readonly string OutDir = Path.Combine(AppContext.BaseDirectory, "out");

    [STAThread]
    private static int Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Directory.CreateDirectory(OutDir);

        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();
        Log.Init();

        // 设置对话框确认会写 %LOCALAPPDATA%\AWACASConfig.json —— 先备份，跑完还原
        string configPath = AppConfig.ConfigPath();
        string configBackup = File.Exists(configPath) ? File.ReadAllText(configPath) : null;

        MainForm form = null;
        try
        {
            CheckCompactGeometry();

            form = new MainForm(config);
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-6000, -6000);   // 屏幕外，不干扰用户
            form.ShowInTaskbar = false;
            form.Show();
            Application.DoEvents();

            Check("窗口尺寸 450x400", form.ClientSize.Width >= 450 && form.ClientSize.Height >= 400,
                  form.ClientSize.ToString());
            Check("标题为 AWACSMARK", form.Text.StartsWith("AWACSMARK", StringComparison.Ordinal), form.Text);

            // 逻辑像素 → 设备像素（本机 144 DPI 时 = 1.5）
            int S(int logical) => (int)Math.Round(logical * form.DeviceDpi / 96.0);
            Console.WriteLine($"DIAG dpi={form.DeviceDpi} scale={form.DeviceDpi / 96.0:F2} client={form.ClientSize}");

            Panel central = (Panel)Field(form, "_central");
            Panel toolbar = (Panel)Field(form, "_toolbar");
            Panel statusBar = (Panel)Field(form, "_statusBar");
            RadarControl radar = (RadarControl)Field(form, "_radar");

            Check("工具栏高 32 逻辑像素", toolbar.Height == S(32), $"{toolbar.Height} vs {S(32)}");
            Check("状态栏可见", statusBar.Visible, statusBar.Visible.ToString());
            Check("雷达铺满中央区域",
                  radar.Width == central.ClientSize.Width && radar.Height == central.ClientSize.Height,
                  $"{radar.Width}x{radar.Height} vs {central.ClientSize.Width}x{central.ClientSize.Height}");

            // ---- 工具栏文字不被裁剪 ----
            foreach (string name in new[]
                     {
                         "_compactButton", "_missionButton", "_settingsButton",
                         "_modeLabel", "_metricLabel",
                     })
            {
                Control control = (Control)Field(form, name);
                int measured = TextRenderer.MeasureText(control.Text, control.Font).Width;
                Check($"工具栏文字完整（{control.Text}）", measured <= control.Width,
                      $"measured={measured} width={control.Width}");
            }
            Check("工具栏不超出窗口宽度",
                  ((Control)Field(form, "_metricCombo")).Right <= form.ClientSize.Width,
                  ((Control)Field(form, "_metricCombo")).Right + " / " + form.ClientSize.Width);

            // ---- 浮动控件位置 ----
            Control opacity = (Control)Field(form, "_opacitySlider");
            Control scale = (Control)Field(form, "_scaleSlider");
            Check("透明度滑块贴左边缘", opacity.Left == S(4) && opacity.Width == S(24),
                  $"{opacity.Left},{opacity.Width}");
            Check("比例尺滑块贴右边缘", scale.Right >= central.ClientSize.Width - S(4),
                  $"right={scale.Right} w={central.ClientSize.Width}");

            Control topmost = (Control)Field(form, "_topmostCheck");
            Control dataCheck = (Control)Field(form, "_flightDataCheck");
            Control jesterCheck = (Control)Field(form, "_jesterCheck");
            Check("三个复选框间隔 24px",
                  topmost.Left == S(32) && dataCheck.Top - topmost.Top == S(24) &&
                  jesterCheck.Top - dataCheck.Top == S(24),
                  $"{topmost.Left}; {topmost.Top}/{dataCheck.Top}/{jesterCheck.Top}");
            Check("复选框默认未勾选",
                  !((CheckBox)topmost).Checked && !((CheckBox)dataCheck).Checked && !((CheckBox)jesterCheck).Checked,
                  "");
            Check("简要模式控件初始隐藏",
                  !((Control)Field(form, "_compactRestoreButton")).Visible &&
                  !((Control)Field(form, "_compactScaleSlider")).Visible &&
                  !((Control)Field(form, "_compactScaleLabel")).Visible &&
                  !((Control)Field(form, "_compactSizeGrip")).Visible,
                  "");

            // ---- 绘制（直接调 OnPaint，避免 WM_PRINT 差异） ----
            var messages = (Dictionary<int, EnemyContact>)Field(form, "_messageDic");
            var bullseyes = (Dictionary<int, BullseyeContact>)Field(form, "_bullseyeDic");
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            messages[1] = new EnemyContact
            {
                Key = 1, X = 0, Z = 5000, EnemyAltitude = 8000, EnemyHeading = 90,
                DataMetric = "km", Source = "hook", TimeStamp = now, Times = 2, Callsign = "F-14",
            };
            bullseyes[2] = new BullseyeContact
            {
                Key = 2, X = 0, Z = 3000, BullsEnemyAltitude = 6000,
                DataMetric = "km", Source = "hook", TimeStamp = now, Times = 2,
            };
            Invoke(form, "RefreshRadar");

            PaintControl(radar, Path.Combine(OutDir, "main_mode0.png"));
            Snapshot(form, Path.Combine(OutDir, "form_normal.png"));
            TryCapture(form, Path.Combine(OutDir, "screen_normal.png"));

            // 三种模式 + 数据面板各画一遍
            ComboBox modeCombo = (ComboBox)Field(form, "_modeCombo");
            for (int mode = 0; mode < 3; mode++)
            {
                modeCombo.SelectedIndex = mode;
                Application.DoEvents();
                PaintControl(radar, Path.Combine(OutDir, $"main_mode{mode}.png"));
            }
            modeCombo.SelectedIndex = 0;

            CheckBox dataBox = (CheckBox)dataCheck;
            dataBox.Checked = true;
            Application.DoEvents();
            PaintControl(radar, Path.Combine(OutDir, "data_panel.png"));
            dataBox.Checked = false;
            Application.DoEvents();

            // ---- 点击命中（敌机在正东 5km） ----
            float maxRadius = Math.Min(radar.Width, radar.Height) / 11f * 5f;
            float cx = radar.Width / 2f;
            float cy = radar.Height / 2f;
            float hitX = cx + 5f / 25f * maxRadius;
            int? hit = radar.SelectAt(hitX, cy);
            Check("点击命中敌机", hit == 1, $"hit={hit?.ToString() ?? "null"} at ({hitX:F1},{cy:F1})");
            Check("空白处不命中", radar.SelectAt(4, 4) == null, "");

            // ---- 选中联动杰哥面板 ----
            MainFormInvoke(form, "OnContactSelected", (int?)1);
            JesterPanel panel = (JesterPanel)Field(form, "_jesterPanel");
            Check("杰哥目标行包含方位/距离",
                  panel.TargetText.StartsWith("选中：", StringComparison.Ordinal) &&
                  panel.TargetText.Contains("NM", StringComparison.Ordinal),
                  panel.TargetText);
            Check("有目标时按钮可用", panel.HasTarget, "");

            // ---- 杰哥定位：航向 270（北朝上）→ 机尾在屏幕右侧 ----
            // 用户配置里 jester_enabled 可能是 false（面板不显示），测试里先打开
            config.JesterEnabled = true;
            ((CheckBox)jesterCheck).Checked = true;
            Application.DoEvents();
            Check("杰哥面板可见", panel.Visible, "");
            float dist = 0.55f * maxRadius;
            float expectedX = cx + dist - panel.Width / 2f;
            float expectedY = cy - panel.Height / 2f;
            Check("杰哥面板位于机尾方向（右侧）",
                  Math.Abs(panel.Left - expectedX) <= 2 && Math.Abs(panel.Top - expectedY) <= 2,
                  $"panel=({panel.Left},{panel.Top}) expected=({expectedX:F0},{expectedY:F0})");
            Check("杰哥面板尺寸 200x128", panel.Width == S(200) && panel.Height == S(128),
                  $"{panel.Width}x{panel.Height}");
            TryCapture(form, Path.Combine(OutDir, "screen_jester.png"));

            // ---- 点击穿透（WM_NCHITTEST：按钮 HTCLIENT，空白 HTTRANSPARENT）----
            Check("杰哥按钮区域正常响应",
                  HitTest(panel, panel.PointToScreen(new Point(S(37), S(58)))) == 1,
                  HitTest(panel, panel.PointToScreen(new Point(S(37), S(58)))).ToString());
            Check("杰哥空白区域点击穿透",
                  HitTest(panel, panel.PointToScreen(new Point(S(150), S(115)))) == -1,
                  HitTest(panel, panel.PointToScreen(new Point(S(150), S(115)))).ToString());

            // 机头向上（中心直对）→ 机尾朝屏幕下方
            modeCombo.SelectedIndex = 2;
            ((OwnShipData)Field(form, "_planeData")).Heading = 45;
            MainFormInvoke(form, "PositionJesterPanel", true);
            Application.DoEvents();
            Check("机头向上时杰哥面板在下方", panel.Top > cy - panel.Height / 2f,
                  $"top={panel.Top} cy={cy}");
            modeCombo.SelectedIndex = 0;
            ((OwnShipData)Field(form, "_planeData")).Heading = 270;
            MainFormInvoke(form, "PositionJesterPanel", true);

            // ---- 简要模式 ----
            MainFormInvoke(form, "ToggleCompactMode");
            Application.DoEvents();
            Check("简要模式无边框", form.FormBorderStyle == FormBorderStyle.None,
                  form.FormBorderStyle.ToString());
            Check("简要模式隐藏工具栏", !toolbar.Visible, "");
            Check("简要模式隐藏状态栏", !statusBar.Visible, "");
            Check("简要模式隐藏透明度滑块", !opacity.Visible, "");
            Check("简要模式隐藏数据复选框", !dataCheck.Visible, "");
            Check("简要模式保留置顶/杰哥复选框", topmost.Visible && jesterCheck.Visible, "");
            Check("简要模式雷达开启拖动", radar.CompactMode, "");

            // 简要模式下勾选置顶：仍然无边框
            ((CheckBox)topmost).Checked = true;
            Application.DoEvents();
            Check("简要模式置顶生效且保持无边框",
                  form.TopMost && form.FormBorderStyle == FormBorderStyle.None,
                  $"topmost={form.TopMost} style={form.FormBorderStyle}");
            ((CheckBox)topmost).Checked = false;
            Application.DoEvents();

            Control restore = (Control)Field(form, "_compactRestoreButton");
            Control compactScale = (Control)Field(form, "_compactScaleSlider");
            Control compactLabel = (Control)Field(form, "_compactScaleLabel");
            Control grip = (Control)Field(form, "_compactSizeGrip");
            Check("恢复按钮在右上角", restore.Visible && restore.Left == form.ClientSize.Width - S(60) &&
                  restore.Top == S(6), restore.Bounds.ToString());
            Check("底部横向比例尺可见", compactScale.Visible && compactLabel.Visible,
                  compactScale.Bounds.ToString());
            Check("尺寸手柄在右下角", grip.Visible && grip.Left == form.ClientSize.Width - S(18) &&
                  grip.Top == form.ClientSize.Height - S(18), grip.Bounds.ToString());
            Check("简要模式比例尺居中", Math.Abs(compactScale.Left -
                  (form.ClientSize.Width - compactScale.Width) / 2) <= 1, compactScale.Bounds.ToString());

            // ---- 简要模式：拖动雷达背景移动窗口 / 贴右下角缩放（模拟鼠标） ----
            Point originalCursor = Cursor.Position;
            form.Location = new Point(120, 120);
            Application.DoEvents();
            Point dragStart = form.Location;
            Point press = new(S(300), S(300));
            Cursor.Position = radar.PointToScreen(press);
            CallMouse(radar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, press.X, press.Y, 0));
            Cursor.Position = new Point(Cursor.Position.X + 60, Cursor.Position.Y + 40);
            CallMouse(radar, "OnMouseMove",
                      new MouseEventArgs(MouseButtons.Left, 0, press.X + 60, press.Y + 40, 0));
            CallMouse(radar, "OnMouseUp",
                      new MouseEventArgs(MouseButtons.Left, 1, press.X + 60, press.Y + 40, 0));
            Check("简要模式拖动雷达背景移动窗口",
                  form.Location == new Point(dragStart.X + 60, dragStart.Y + 40),
                  $"from {dragStart} to {form.Location}");

            int widthBefore = form.Width;
            int heightBefore = form.Height;
            Point corner = new(form.ClientSize.Width - S(2), form.ClientSize.Height - S(2));
            Cursor.Position = form.PointToScreen(corner);
            CallMouse(radar, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, corner.X, corner.Y, 0));
            Cursor.Position = new Point(Cursor.Position.X + S(60), Cursor.Position.Y + S(40));
            CallMouse(radar, "OnMouseMove",
                      new MouseEventArgs(MouseButtons.Left, 0, corner.X + S(60), corner.Y + S(40), 0));
            CallMouse(radar, "OnMouseUp",
                      new MouseEventArgs(MouseButtons.Left, 1, corner.X + S(60), corner.Y + S(40), 0));
            Check("简要模式贴右下角缩放",
                  form.Width == widthBefore + S(60) && form.Height == heightBefore + S(40),
                  $"{widthBefore}x{heightBefore} → {form.Width}x{form.Height}");
            Cursor.Position = originalCursor;
            Application.DoEvents();
            PaintControl(radar, Path.Combine(OutDir, "compact_mode.png"));
            Snapshot(form, Path.Combine(OutDir, "form_compact.png"));
            TryCapture(form, Path.Combine(OutDir, "screen_compact.png"));

            MainFormInvoke(form, "ToggleCompactMode");
            Application.DoEvents();
            Check("恢复后有边框", form.FormBorderStyle == FormBorderStyle.Sizable,
                  form.FormBorderStyle.ToString());
            Check("恢复后工具栏可见", toolbar.Visible && statusBar.Visible && opacity.Visible, "");
            Check("恢复后雷达关闭拖动", !radar.CompactMode, "");

            // ---- 透明度滑块（对应 _change_opacity） ----
            Control opacitySlider = (Control)Field(form, "_opacitySlider");
            SetSliderValue(opacitySlider, 50);
            Application.DoEvents();
            Check("透明度 50%", Math.Abs(form.Opacity - 0.5) < 0.01, form.Opacity.ToString("F2"));
            SetSliderValue(opacitySlider, 100);
            Application.DoEvents();
            Check("透明度 100%", Math.Abs(form.Opacity - 1.0) < 0.01, form.Opacity.ToString("F2"));

            // ---- 比例尺 / 单位联动 ----
            ComboBox metricCombo = (ComboBox)Field(form, "_metricCombo");
            Control scaleLabel = (Control)Field(form, "_scaleLabel");
            var scaleSlider = (Control)Field(form, "_scaleSlider");
            SetSliderValue(scaleSlider, 3);
            Application.DoEvents();
            Check("比例标签 200km", scaleLabel.Text == "200km", scaleLabel.Text);
            metricCombo.SelectedIndex = 1;   // nm
            Application.DoEvents();
            Check("单位切 nm 后标签 100nm", scaleLabel.Text == "100nm", scaleLabel.Text);
            Check("单位写入配置", config.ShowMetrics == "nm", config.ShowMetrics);
            metricCombo.SelectedIndex = 0;
            Application.DoEvents();
            Check("单位切回 km", config.ShowMetrics == "km" && scaleLabel.Text == "200km",
                  config.ShowMetrics + "/" + scaleLabel.Text);

            // ---- 状态栏提示（对应 _set_hint） ----
            MainFormInvoke(form, "SetHint", "（未检测到 DCS 钩子）");
            Label statusLabel = (Label)Field(form, "_statusLabel");
            Check("状态栏显示钩子提示", statusLabel.Text == "（未检测到 DCS 钩子）", statusLabel.Text);
            Check("标题跟随提示", form.Text == "AWACSMARK（未检测到 DCS 钩子）", form.Text);
            MainFormInvoke(form, "SetHint", "");

            // ---- 杰哥指令（关闭时不发送；避免真的写用户游戏目录里的 cmd.txt） ----
            config.JesterEnabled = false;
            Check("关闭杰哥后不发送指令", (bool)MainFormInvoke(form, "SendJester", "LOCK", null) == false, "");
            Check("状态提示杰哥未启用", panel.StatusText == "杰哥未启用", panel.StatusText);
            config.JesterEnabled = true;
            panel.SetStatus("就绪");

            // ---- 设置对话框（主窗口「信息查看」的非模态路径） ----
            MainFormInvoke(form, "ShowSettings");
            Application.DoEvents();
            object dialogObject = Field(form, "_settingsDialog");
            Check("信息查看打开设置对话框",
                  dialogObject is Form settingsForm && settingsForm.Visible && settingsForm.Text == "信息输入",
                  dialogObject == null ? "null" : ((Form)dialogObject).Text);

            MainFormInvoke(form, "ShowSettings");   // 重复点击不应再开一个
            Check("重复点击信息查看只保留一个对话框",
                  ReferenceEquals(Field(form, "_settingsDialog"), dialogObject), "");

            if (dialogObject is Form settings)
            {
                Call(settings, "OnAccept");         // 呼号已是 colt3，直接确认
                Application.DoEvents();
            }
            Check("设置确认后 args_ready=True", (bool)Field(form, "_argsReady"), "");
            Check("设置关闭后引用清空", Field(form, "_settingsDialog") == null, "");

            // ---- 设置对话框（直接构造，检查三个标签页与字段回填） ----
            using (var dialog = new SettingsDialog(config))
            {
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = new Point(-6000, -6000);
                dialog.Show();
                Application.DoEvents();

                Check("设置窗口标题", dialog.Text == "信息输入", dialog.Text);
                Snapshot(dialog, Path.Combine(OutDir, "settings_basic.png"));
                SetSelectedTab(dialog, 1);
                Application.DoEvents();
                Snapshot(dialog, Path.Combine(OutDir, "settings_features.png"));
                SetSelectedTab(dialog, 2);
                Application.DoEvents();
                Snapshot(dialog, Path.Combine(OutDir, "settings_server.png"));
                SetSelectedTab(dialog, 0);
                Application.DoEvents();
                Check("三个标签页", CountPages(dialog) == 3, CountPages(dialog).ToString());
                Check("呼号预填", Texts(dialog).Contains(config.CallSign.Text + config.CallSign.Num),
                      string.Join("|", Texts(dialog).Take(6)));

                // 确认（默认配置下呼号是 abc9527 会被拦；先填一个新呼号再确认）
                var callSign = (TextBox)FindField(dialog, "_callSignEdit");
                callSign.Text = "Springfield11";
                var remaining = (TextBox)FindField(dialog, "_remainTimeEdit");
                remaining.Text = "77";
                var ttl = (TextBox)FindField(dialog, "_messageTtlEdit");
                ttl.Text = "300";
                var host = (TextBox)FindField(dialog, "_serverHostEdit");
                host.Text = "10.1.2.3";
                var port = (TextBox)FindField(dialog, "_portEdit");
                port.Text = "9999";

                Call(dialog, "OnAccept");

                Check("设置确认后写回配置",
                      config.CallSign.Text == "Springfield" && config.CallSign.Num == "11" &&
                      config.RemainingTime == 77 && config.MessageTtl == 300 &&
                      config.ServerIp == "10.1.2.3" && config.ServerPort == 9999,
                      $"{config.CallSign.Text}/{config.CallSign.Num} {config.RemainingTime} {config.MessageTtl} {config.ServerIp}:{config.ServerPort}");
                Check("设置确认后对话框关闭", dialog.DialogResult == DialogResult.OK, dialog.DialogResult.ToString());
            }

            // ---- 退出（停线程 / 停定时器） ----
            // UDP 解析（17 字段格式）
            MainFormInvoke(form, "OnUdpData", "1,100,2000,300,270,5,0,0,0,1500,1000,1100,300,280");
            var planeData = (OwnShipData)Field(form, "_planeData");
            Check("UDP 解析写回本机数据",
                  planeData.Heading == 270 && planeData.X == 100 && planeData.Y == 2000 &&
                  planeData.Z == 300 && planeData.Height == 1500 && planeData.AltBar == 1000 &&
                  planeData.AltRad == 1100 && planeData.TrueAirSpeed == 300 &&
                  planeData.IndicatedAirSpeed == 280,
                  $"h={planeData.Heading} x={planeData.X} y={planeData.Y} z={planeData.Z} alt={planeData.Height}");

            // ---- 过期清理（含选中失效）----
            SetField(form, "_missionRunning", true);
            MainFormInvoke(form, "OnContactSelected", (int?)1);
            var expired = (EnemyContact)messages[1];
            expired.TimeStamp = now - 600;            // 远超 remaining_time
            MainFormInvoke(form, "TickHouse");
            Check("过期敌机被清理", !messages.ContainsKey(1), messages.Count.ToString());
            Check("选中目标过期后清空选择",
                  (int?)Field(form, "_selectedContactKey") == null && !panel.HasTarget,
                  panel.TargetText);

            // ---- 开始 / 停止任务（不接真实数据源，只验证生命周期）----
            Console.WriteLine($"DIAG args_ready={Field(form, "_argsReady")} mission={Field(form, "_missionRunning")}");
            SetField(form, "_missionRunning", false);
            if (!(bool)Field(form, "_argsReady"))
            {
                Check("开始任务前置条件 args_ready", false, "未由设置确认置位，跳过生命周期测试");
            }
            else
            {
                MainFormInvoke(form, "StartMission");
                Application.DoEvents();
                Check("开始任务后处于运行状态", (bool)Field(form, "_missionRunning"), "");
                Check("开始后按钮变「停止」", ((Button)Field(form, "_missionButton")).Text == "停止",
                      ((Button)Field(form, "_missionButton")).Text);
                Check("开始后信息查看禁用", !((Button)Field(form, "_settingsButton")).Enabled, "");
                Check("UDP 监听器已创建", Field(form, "_udpListener") != null,
                      (bool)Field(form, "_udpListening") ? "listening" : "bind failed");
                Check("钩子源已创建", Field(form, "_hookSource") != null, "");
                Check("队伍工作器已创建", Field(form, "_teamWorker") != null, "");

                MainFormInvoke(form, "EndMission");
                Application.DoEvents();
                Check("停止后任务结束", !(bool)Field(form, "_missionRunning"), "");
                Check("停止后按钮变「开始」", ((Button)Field(form, "_missionButton")).Text == "开始",
                      ((Button)Field(form, "_missionButton")).Text);
                Check("停止后信息查看恢复", ((Button)Field(form, "_settingsButton")).Enabled, "");
                Check("停止后 UDP 释放", Field(form, "_udpListener") == null, "");
                Check("停止后队伍工作器释放", Field(form, "_teamWorker") == null, "");
            }

            // 关闭时停止任务
            SetField(form, "_missionRunning", true);
            form.Close();
            Application.DoEvents();
            Check("关闭后任务停止", !(bool)Field(form, "_missionRunning"), "");
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("EXCEPTION: " + ex);
        }
        finally
        {
            form?.Dispose();
            try
            {
                if (configBackup != null) File.WriteAllText(configPath, configBackup);
                else if (File.Exists(configPath)) File.Delete(configPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine("还原配置失败: " + ex.Message);
            }
        }

        Console.WriteLine(_failures == 0 ? "ALL PASSED" : $"{_failures} FAILURE(S)");
        return _failures == 0 ? 0 : 1;
    }

    // =========================================================================
    // 辅助
    // =========================================================================

    private static void CheckCompactGeometry()
    {
        Point middle = new(300, 200);
        Check("边沿检测：中间无命中", CompactGeometry.DetectResizeEdge(middle, new Size(600, 400)) == null, "");
        Check("边沿检测：左上", CompactGeometry.DetectResizeEdge(new Point(3, 3), new Size(600, 400)) == "nw", "");
        Check("边沿检测：右", CompactGeometry.DetectResizeEdge(new Point(598, 200), new Size(600, 400)) == "e", "");
        Rectangle resized = CompactGeometry.ResizeGeometry("se", new Point(50, 40), new Rectangle(0, 0, 400, 300));
        Check("右下拖动放大", resized.Width == 450 && resized.Height == 340, resized.ToString());
        Rectangle clamped = CompactGeometry.ResizeGeometry("se", new Point(-500, -500), new Rectangle(100, 100, 400, 300));
        Check("最小尺寸 200x150", clamped.Width == 200 && clamped.Height == 150, clamped.ToString());
    }

    private static void Check(string name, bool ok, string detail)
    {
        if (!ok) _failures++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}" + (string.IsNullOrEmpty(detail) ? "" : $"  [{detail}]"));
    }

    private static object Field(object target, string name)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                          ?? throw new InvalidOperationException("missing field " + name);
        return field.GetValue(target);
    }

    private static void SetField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                          ?? throw new InvalidOperationException("missing field " + name);
        field.SetValue(target, value);
    }

    private static object Invoke(object target, string name, params object[] args)
    {
        MethodInfo method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                            ?? throw new InvalidOperationException("missing method " + name);
        return method.Invoke(target, args);
    }

    private static object MainFormInvoke(MainForm form, string name, params object[] args) =>
        Invoke(form, name, args);

    private static object MainFormInvoke(MainForm form, string name) => Invoke(form, name, Array.Empty<object>());

    private static object FindField(object target, string name) => Field(target, name);

    private static void Call(object target, string name) => Invoke(target, name);

    private static void SetSliderValue(Control slider, int value)
    {
        slider.GetType().GetProperty("Value").SetValue(slider, value);
    }

    private static void CallMouse(Control control, string methodName, MouseEventArgs e)
    {
        MethodInfo method = typeof(Control).GetMethod(methodName,
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("missing method " + methodName);
        method.Invoke(control, new object[] { e });
    }

    /// <summary>向控件发 WM_NCHITTEST，返回命中码（1=HTCLIENT，-1=HTTRANSPARENT）。</summary>
    private static int HitTest(Control control, Point screenPoint)
    {
        int lParam = ((screenPoint.Y & 0xFFFF) << 16) | (screenPoint.X & 0xFFFF);
        IntPtr result = SendMessage(control.Handle, 0x0084, IntPtr.Zero, new IntPtr(lParam));
        return result.ToInt32();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private static void PaintControl(Control control, string path)
    {
        using var bitmap = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height));
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            using var args = new PaintEventArgs(graphics, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            MethodInfo onPaint = typeof(Control).GetMethod("OnPaint",
                BindingFlags.Instance | BindingFlags.NonPublic);
            onPaint.Invoke(control, new object[] { args });
        }
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void Snapshot(Control control, string path)
    {
        using var bitmap = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height));
        control.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>把窗口临时移到屏幕可见处做一次真实截屏（验证 z 序与控件外观），随后移回屏幕外。</summary>
    private static void TryCapture(Form form, string path)
    {
        try
        {
            Point original = form.Location;
            form.TopMost = true;
            form.Location = new Point(80, 80);
            form.Activate();
            Application.DoEvents();
            Thread.Sleep(350);
            Application.DoEvents();

            using var bitmap = new Bitmap(form.Width, form.Height);
            using (Graphics graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(form.Left, form.Top, 0, 0, form.Size);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);

            form.TopMost = false;
            form.Location = original;
            Application.DoEvents();
            Thread.Sleep(120);
        }
        catch (Exception ex)
        {
            Console.WriteLine("截屏失败（忽略）: " + ex.Message);
        }
    }

    private static void SetSelectedTab(Form dialog, int index)
    {
        object tabBar = Field(dialog, "_tabBar");
        tabBar.GetType().GetProperty("SelectedIndex").SetValue(tabBar, index);
    }

    private static int CountPages(Form dialog)
    {
        object host = Field(dialog, "_pageHost");
        return ((Control)host).Controls.Count;
    }

    private static IEnumerable<string> Texts(Form dialog)
    {
        var list = new List<string>();
        Collect(dialog, list);
        return list;
    }

    private static void Collect(Control parent, List<string> texts)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is TextBox box) texts.Add(box.Text);
            if (child is Label label) texts.Add(label.Text);
            Collect(child, texts);
        }
    }
}
