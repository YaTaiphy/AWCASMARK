using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using AWCSMARK.Ccip;
using AWCSMARK.Core;
using AWCSMARK.Ui;

namespace CcipSmoke;

/// <summary>
/// CCIP 冒烟：造一个标题为 "Digital Combat Simulator" 的假窗口 + 往 42700 发 MS 帧，
/// 检查运行时状态、叠加层贴靠与准星像素，最后把叠加层和主界面截图存下来。
/// 只用于验证，不属于产品代码。
/// </summary>
internal static class Program
{
    private static readonly StringBuilder Diag = new();
    private static FakeDcsForm _fake;
    private static CcipRuntime _runtime;
    private static CcipStatus _lastStatus;
    private static int _frames;
    private static double? _sendFov = 75;
    private static CcipStatus _fovExportStatus;
    private static CcipStatus _fovFallbackStatus;

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Log.Init();

        string mode = args.Length > 0 ? args[0] : "runtime";
        int seconds = args.Length > 1 && int.TryParse(args[1], out int parsed) ? parsed : 10;

        try
        {
            if (mode == "page")
            {
                RunPageCheck();
            }
            else if (mode == "pagestart")
            {
                RunPageStartCheck();
            }
            else if (mode == "tosspage")
            {
                RunTossPageCheck();
            }
            else if (mode == "tossstart")
            {
                RunTossStartCheck();
            }
            else if (mode == "tossload")
            {
                RunTossLoadCheck(seconds);
            }
            else if (mode == "tossprofile")
            {
                RunTossProfileCheck();
            }
            else if (mode == "tossrender")
            {
                RunTossRenderCheck();
            }
            else if (mode == "tossanchor")
            {
                RunTossAnchorCheck();
            }
            else if (mode == "payload")
            {
                RunPayloadCheck();
            }
            else if (mode == "wind")
            {
                RunWindProfileCheck();
            }
            else if (mode == "weaponsearch")
            {
                RunWeaponSearchCheck();
            }
            else if (mode == "fov")
            {
                RunFovCheck();
            }
            else if (mode == "pickstop")
            {
                RunPickAfterStopCheck();
            }
            else
            {
                RunRuntimeCheck();
            }
        }
        catch (Exception ex)
        {
            Diag.AppendLine("EXCEPTION: " + ex);
        }
        finally
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ccip_diag.txt"),
                Diag.ToString(), Encoding.UTF8);
        }
    }

    // =========================================================================
    // 1b) 停止之后仍要能「地图取点」（回归：Stop 曾经不停预览监听，_state 冻结）
    // =========================================================================
    private static void RunPickAfterStopCheck()
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(80, 80, 1280, 720);

        var weapons = WeaponDb.Load();
        Weapon w = weapons.First(x => x.Key == "MK-82");

        _runtime = new CcipRuntime(AppConfig.Instance);
        _runtime.Start(w, 60.0);

        var sender = new System.Windows.Forms.Timer { Interval = 33 };
        sender.Tick += (_, _) => SendFrame(BuildFrame());
        sender.Start();

        var stopAt = new System.Windows.Forms.Timer { Interval = 500 };
        stopAt.Tick += (_, _) =>
        {
            stopAt.Stop();
            _runtime.Stop();     // ⇒ 必须自动恢复预览监听
            Diag.AppendLine("running_after_stop=" + _runtime.Running);
        };
        stopAt.Start();

        var check = new System.Windows.Forms.Timer { Interval = 1200 };
        check.Tick += (_, _) =>
        {
            check.Stop();
            sender.Stop();
            Diag.AppendLine("state_after_stop=" + (_runtime.LastState == null ? "null" : "ok"));
            bool picked = _runtime.TryPickTarget(out double px, out double pz, out double palt, out string why);
            Diag.AppendLine("pick_after_stop=" + (picked
                ? FormattableString.Invariant($"{px:F0},{pz:F0},{palt:F0}")
                : "fail:" + why));
            Check("停止后仍能地图取点", picked);
            _runtime.Stop();
            _fake.Close();
        };
        check.Start();

        Application.Run(_fake);
    }

    // =========================================================================
    // 1) 运行时 + 叠加层
    // =========================================================================
    private static void RunRuntimeCheck()
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(80, 80, 1280, 720);

        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();

        var weapons = WeaponDb.Load();
        Weapon mk82 = weapons.First(w => w.Key == "MK-82");

        _fake.Activate();
        Application.DoEvents();
        Diag.AppendLine("fg_before_overlay=" + (GetForegroundWindow() == _fake.Handle));
        _runtime = new CcipRuntime(config);
        _runtime.StatusChanged += (_, status) => _lastStatus = status;
        _runtime.Start(mk82, 60.0);
        Application.DoEvents();
        Diag.AppendLine("fg_after_start=" + (GetForegroundWindow() == _fake.Handle));

        var sender = new System.Windows.Forms.Timer { Interval = 33 };
        sender.Tick += (_, _) => SendFrame(BuildFrame());
        sender.Start();

        // 前 1.8 秒发带 FOV 的帧，之后发不带 FOV 的帧，验证「导出优先、手填兜底」
        var phase = new System.Windows.Forms.Timer { Interval = 1800 };
        phase.Tick += (_, _) =>
        {
            _fovExportStatus = _lastStatus;
            _sendFov = null;
            phase.Stop();
        };
        phase.Start();

        var shot = new System.Windows.Forms.Timer { Interval = 100 };
        int ticks = 0;
        shot.Tick += (_, _) =>
        {
            if (++ticks < 25) return;
            shot.Stop();
            sender.Stop();
            _fovFallbackStatus = _lastStatus;
            MeasureOverlay();
            Capture();
            _runtime.Stop();
            _fake.Close();
        };
        shot.Start();

        Application.Run(_fake);
    }


    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static void MeasureOverlay()
    {
        var overlay = _runtime?.Overlay;
        if (overlay == null)
        {
            Diag.AppendLine("overlay_update_ms=null");
            return;
        }
        Diag.AppendLine("foreground_is_fake=" + (GetForegroundWindow() == _fake.Handle));
        Diag.AppendLine("overlay_window=" + overlay.Width + "x" + overlay.Height);
        Diag.AppendLine("screen_view=" + overlay.ViewWidth + "x" + overlay.ViewHeight);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 100; i++)
        {
            overlay.UpdatePipper(400 + (i % 60), 300 + (i % 40), "10 mil  3000 m  2.0s");
        }
        sw.Stop();
        var st = new AircraftState { Pos = new Vec3(0.0, 0.0, 0.0), Vel = new Vec3(100.0, 0.0, 0.0),
            ReceivedAt = DateTime.UtcNow.AddSeconds(-0.05) };
        var ex = st.Extrapolate(0.05);
        Diag.AppendLine("extrapolate_dx=" + (ex.Pos.X - st.Pos.X).ToString("F2", CultureInfo.InvariantCulture));
        Diag.AppendLine("overlay_update_avg_ms=" +
            (sw.Elapsed.TotalMilliseconds / 100.0).ToString("F2", CultureInfo.InvariantCulture));
    }

    private static string BuildFrame()
    {
        // 本机：1500 m 高度、200 m/s 平飞（朝北）；相机在机上、朝落点方向俯视 26.6°、FOV 60
        // 落点约 (3000, 0, 0)（Mk-82 参考值），相机正好对准它 → 准星落在画面中心。
        return BuildFrameAt(0, 1500, 0, 200, 0, 0, 0, 0, 0);
    }

    private static string BuildFrameAt(double x, double y, double z,
        double vx, double vy, double vz, double pitch, double bank, double heading)
    {
        const double deg = Math.PI / 180.0;
        double fx = Math.Cos(26.565 * deg), fy = -Math.Sin(26.565 * deg), fz = 0.0;
        double ux = Math.Sin(26.565 * deg), uy = Math.Cos(26.565 * deg), uz = 0.0;
        double rx = 0.0, ry = 0.0, rz = 1.0;

        string[] parts =
        {
            "MS", "1", "10.0",
            F(x), F(y), F(z),          // pos
            F(vx), F(vy), F(vz),       // vel
            F(pitch), F(bank), F(heading),   // pitch/bank/heading
            F(y), F(y), "0",           // msl/agl/ground
            "1", "0", "0",
            "0", "1", "0",
            "0", "0", "1",             // 机体基
            F(x), F(y), F(z),          // cam pos
            F(fx), F(fy), F(fz),
            F(ux), F(uy), F(uz),
            F(rx), F(ry), F(rz),
            _sendFov.HasValue ? _sendFov.Value.ToString("F0", CultureInfo.InvariantCulture) : "",
        };
        return string.Join(",", parts);
    }

    private static string F(double v) => v.ToString("F4", CultureInfo.InvariantCulture);

    private static void SendFrame(string line)
    {
        try
        {
            using var udp = new UdpClient();
            byte[] bytes = Encoding.UTF8.GetBytes(line);
            udp.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Loopback, CcipRuntime.Port));
            _frames++;
        }
        catch (Exception ex)
        {
            Diag.AppendLine("send failed: " + ex.Message);
        }
    }

    private static void Capture()
    {
        CcipOverlay overlay = _runtime.Overlay;
        Diag.AppendLine("frames_sent=" + _frames);
        Diag.AppendLine("overlay_attached=" + (overlay?.Attached ?? false));
        Diag.AppendLine("overlay_bounds=" + (overlay == null ? "null" : overlay.Bounds.ToString()));
        Diag.AppendLine("overlay_view=" + (overlay == null ? "null" : overlay.ViewWidth + "x" + overlay.ViewHeight));
        Diag.AppendLine("fake_client=" + _fake.ClientSize);
        Diag.AppendLine("status.running=" + (_lastStatus?.Running));
        Diag.AppendLine("status.line1=" + (_lastStatus?.Line1));
        Diag.AppendLine("status.line2=" + (_lastStatus?.Line2));
        Diag.AppendLine("status.warning=" + (_lastStatus?.Warning));
        Diag.AppendLine("fov_export=" + DescribeFov(_fovExportStatus));
        Diag.AppendLine("fov_fallback=" + DescribeFov(_fovFallbackStatus));

        SaveWindow(_fake.Handle, "fake_dcs.png");
        if (overlay != null && overlay.Handle != IntPtr.Zero) SaveWindow(overlay.Handle, "overlay.png");
    }

    // =========================================================================
    // 2) 主界面「投弹」页
    // =========================================================================
    private static void RunPageCheck()
    {
        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();

        var form = new MainForm(config);
        form.Show();

        // 勾上「投弹」，切到 CCIP 页
        object check = GetField(form, "_ccipCheck");
        check.GetType().GetProperty("Checked")?.SetValue(check, true);
        Pump(10);

        object page = GetField(form, "_ccipPage");
        Diag.AppendLine("page_visible=" + GetProp(page, "Visible"));
        Diag.AppendLine("page_running=" + GetProp(page, "Running"));
        Diag.AppendLine("radar_visible=" + GetProp(GetField(form, "_radar"), "Visible"));
        Diag.AppendLine("page_size=" + GetProp(page, "Size") + " dpi=" + GetProp(page, "DeviceDpi"));
        Diag.AppendLine("start_bounds=" + GetProp(GetField(page, "_startButton"), "Bounds"));
        Diag.AppendLine("line1_bounds=" + GetProp(GetField(page, "_line1"), "Bounds"));
        Diag.AppendLine("title_bounds=" + GetProp(GetField(page, "_title"), "Bounds"));

        SaveWindow(form.Handle, "page.png");
        form.Close();
        Application.DoEvents();
    }

    /// <summary>页面接线检查：假 DCS + 主界面勾「投弹」+ StartRun，验证运行/停止/关窗清理。</summary>
    private static void RunPageStartCheck()
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(140, 140, 1000, 620);

        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();
        // 固定 Mk-82 + CCIP，避免结果随用户上次选的弹种漂移
        config.CcipWeapon = "MK-82";
        config.CcipMode = "ccip";

        var form = new MainForm(config);
        form.Show();

        object check = GetField(form, "_ccipCheck");
        check.GetType().GetProperty("Checked")?.SetValue(check, true);
        Pump(6);

        object page = GetField(form, "_ccipPage");
        // 配置里可能残留 toss 模式，这里强制回 CCIP 再测老路径
        object mode = GetField(page, "_modeCombo");
        mode.GetType().GetProperty("SelectedIndex")?.SetValue(mode, 0);
        Pump(4);
        page.GetType().GetMethod("StartRun")?.Invoke(page, null);
        Pump(4);

        string frame = BuildFrame();
        var sender = new System.Windows.Forms.Timer { Interval = 33 };
        sender.Tick += (_, _) => SendFrame(frame);
        sender.Start();
        Pump(30);
        sender.Stop();

        object runtime = GetField(page, "_runtime");
        object overlay = GetProp(runtime, "Overlay");
        bool attached = overlay != null && overlay.GetType().GetProperty("Attached")?.GetValue(overlay) is bool flag && flag;
        Diag.AppendLine("page_running=" + GetProp(page, "Running"));
        Diag.AppendLine("overlay_attached=" + attached);
        Diag.AppendLine("status1=" + GetProp(GetField(page, "_line1"), "Text"));
        Diag.AppendLine("status2=" + GetProp(GetField(page, "_line2"), "Text"));
        Diag.AppendLine("fov_label=" + GetProp(GetField(page, "_fovUnit"), "Text"));
        Diag.AppendLine("button=" + GetProp(GetField(page, "_startButton"), "Text"));
        Diag.AppendLine("line2_bounds=" + GetProp(GetField(page, "_line2"), "Bounds"));
        Diag.AppendLine("button_bounds=" + GetProp(GetField(page, "_startButton"), "Bounds"));
        Diag.AppendLine("page_size=" + GetProp(page, "Size"));
        SaveWindow(form.Handle, "page_running.png");
        if (overlay is Form overlayForm && overlayForm.Handle != IntPtr.Zero) SaveWindow(overlayForm.Handle, "overlay_running.png");

        form.Close();
        Application.DoEvents();
        Diag.AppendLine("after_close_running=" + GetProp(page, "Running"));
        _fake.Close();
    }

    /// <summary>抛投页：切模式、看控件可见性与滚动区，截图。</summary>
    private static void RunTossPageCheck()
    {
        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();

        var form = new MainForm(config);
        form.Show();

        object check = GetField(form, "_ccipCheck");
        check.GetType().GetProperty("Checked")?.SetValue(check, true);
        Pump(8);

        object page = GetField(form, "_ccipPage");
        object mode = GetField(page, "_modeCombo");
        mode.GetType().GetProperty("SelectedIndex")?.SetValue(mode, 1);
        Pump(8);

        Diag.AppendLine("page_visible=" + GetProp(page, "Visible"));
        Diag.AppendLine("page_size=" + GetProp(page, "Size") + " dpi=" + GetProp(page, "DeviceDpi"));
        Diag.AppendLine("mode_text=" + GetProp(mode, "Text"));
        Diag.AppendLine("scroll_bounds=" + GetProp(GetField(page, "_scroll"), "Bounds"));
        Diag.AppendLine("scroll_min=" + GetProp(GetField(page, "_scroll"), "AutoScrollMinSize"));
        Diag.AppendLine("scroll_visible=" + GetProp(GetField(page, "_scroll"), "Visible"));
        Diag.AppendLine("target_visible=" + GetProp(GetField(page, "_targetGroup"), "Visible"));
        Diag.AppendLine("toss_visible=" + GetProp(GetField(page, "_tossGroup"), "Visible"));
        Diag.AppendLine("wind_visible=" + GetProp(GetField(page, "_windGroup"), "Visible"));
        Diag.AppendLine("camera_visible=" + GetProp(GetField(page, "_cameraGroup"), "Visible"));
        Diag.AppendLine("target_bounds=" + GetProp(GetField(page, "_targetGroup"), "Bounds"));
        int targetTopAtScrollZero = ((Rectangle)GetProp(GetField(page, "_targetGroup"), "Bounds")).Y;
        Diag.AppendLine("angle_bounds=" + GetProp(GetField(page, "_angleBox"), "Bounds"));
        Diag.AppendLine("wind_bounds=" + GetProp(GetField(page, "_windGroup"), "Bounds"));
        Diag.AppendLine("start_bounds=" + GetProp(GetField(page, "_startButton"), "Bounds"));
        Diag.AppendLine("line1_bounds=" + GetProp(GetField(page, "_tossLine1"), "Bounds"));
        Diag.AppendLine("diag_bounds=" + GetProp(GetField(page, "_diagnostic"), "Bounds"));

        SaveWindow(form.Handle, "page_toss.png");

        // 滚轮：直接调私有方法滚一格，确认内容高度确实在动
        object scroll = GetField(page, "_scroll");
        object target = GetField(page, "_targetGroup");
        MethodInfo scrollBy = page.GetType().GetMethod("ScrollBy", BindingFlags.NonPublic | BindingFlags.Instance);
        scrollBy?.Invoke(page, new object[] { 120 });
        Application.DoEvents();
        Diag.AppendLine("scroll_after_wheel=" + GetProp(scroll, "AutoScrollPosition"));
        SaveWindow(form.Handle, "page_toss_scrolled.png");

        // 滚动状态下再触发一次排版（切模式回来 = 改武器/改窗口同样会触发），
        // 内容必须回到顶部而不是整体下移。
        mode.GetType().GetProperty("SelectedIndex")?.SetValue(mode, 0);
        Pump(2);
        mode.GetType().GetProperty("SelectedIndex")?.SetValue(mode, 1);
        Pump(2);
        Diag.AppendLine("scroll_after_relayout=" + GetProp(scroll, "AutoScrollPosition"));
        Diag.AppendLine("target_y_after_relayout=" + GetProp(target, "Bounds"));
        Check("滚动后重排内容回到顶部", ((Rectangle)GetProp(target, "Bounds")).Y == targetTopAtScrollZero);

        scrollBy?.Invoke(page, new object[] { 120 });
        Application.DoEvents();
        Diag.AppendLine("scroll_after_wheel2=" + GetProp(scroll, "AutoScrollPosition"));
        SaveWindow(form.Handle, "page_toss_relayout.png");

        form.Close();
        Application.DoEvents();
    }

    /// <summary>抛投开跑：填目标 + 造 30° 上抛帧，验证状态行与诊断。</summary>
    private static void RunTossStartCheck()
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(140, 140, 1000, 620);

        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();

        var form = new MainForm(config);
        form.Show();

        object check = GetField(form, "_ccipCheck");
        check.GetType().GetProperty("Checked")?.SetValue(check, true);
        Pump(8);

        object page = GetField(form, "_ccipPage");
        object mode = GetField(page, "_modeCombo");
        mode.GetType().GetProperty("SelectedIndex")?.SetValue(mode, 1);
        Pump(4);

        SetText(page, "_targetX", "7800");
        SetText(page, "_targetZ", "0");
        SetText(page, "_targetAlt", "0");
        SetText(page, "_angleBox", "30");
        SetText(page, "_pullBox", "");
        SetText(page, "_offsetBox", "0");
        SetText(page, "_leadBox", "0");
        SetText(page, "_windFrom", "0");
        SetText(page, "_windSurface", "0");
        SetText(page, "_wind500", "0");
        SetText(page, "_wind2000", "0");
        SetText(page, "_wind8000", "0");

        page.GetType().GetMethod("StartRun")?.Invoke(page, null);
        Pump(4);

        // 30° 上抛：速度沿航迹、机头抬起
        double speed = 250.0, theta = 30.0 * Math.PI / 180.0;
        string frame = BuildFrameAt(0, 1500, 0,
            speed * Math.Cos(theta), speed * Math.Sin(theta), 0,
            30, 0, 0);
        var sender = new System.Windows.Forms.Timer { Interval = 33 };
        sender.Tick += (_, _) => SendFrame(frame);
        sender.Start();
        Pump(40);
        sender.Stop();

        object runtime = GetField(page, "_runtime");
        object overlay = GetProp(runtime, "Overlay");
        Diag.AppendLine("page_running=" + GetProp(page, "Running"));
        Diag.AppendLine("overlay=" + (overlay == null ? "null" : "not-null"));
        Diag.AppendLine("toss1=" + GetProp(GetField(page, "_tossLine1"), "Text"));
        Diag.AppendLine("toss2=" + GetProp(GetField(page, "_tossLine2"), "Text"));
        Diag.AppendLine("diag=" + GetProp(GetField(page, "_diagnostic"), "Text"));
        Diag.AppendLine("line1_visible=" + GetProp(GetField(page, "_line1"), "Visible"));
        if (overlay is Form overlayForm)
        {
            Diag.AppendLine("overlay_bounds=" + overlayForm.Bounds);
            if (overlayForm.Handle != IntPtr.Zero) SaveWindow(overlayForm.Handle, "toss_overlay.png");
        }

        SaveWindow(form.Handle, "page_toss_running.png");

        page.GetType().GetMethod("StopRun")?.Invoke(page, null);
        Pump(2);
        Diag.AppendLine("after_stop_running=" + GetProp(page, "Running"));
        Diag.AppendLine("after_stop_toss1=" + GetProp(GetField(page, "_tossLine1"), "Text"));
        form.Close();
        Application.DoEvents();
        _fake.Close();
    }

    /// <summary>抛投负载：60 Hz 帧 + N 秒运行，每 10 秒采一次 CPU / 内存 / 句柄。</summary>
    private static void RunTossLoadCheck(int seconds = 10)
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(140, 140, 1000, 620);

        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();

        var form = new MainForm(config);
        form.Show();

        object check = GetField(form, "_ccipCheck");
        check.GetType().GetProperty("Checked")?.SetValue(check, true);
        Pump(8);

        object page = GetField(form, "_ccipPage");
        object mode = GetField(page, "_modeCombo");
        mode.GetType().GetProperty("SelectedIndex")?.SetValue(mode, 1);
        Pump(4);

        SetText(page, "_targetX", "7800");
        SetText(page, "_targetZ", "0");
        SetText(page, "_targetAlt", "0");
        SetText(page, "_angleBox", "30");
        SetText(page, "_pullBox", "");
        SetText(page, "_offsetBox", "0");
        SetText(page, "_leadBox", "0");

        page.GetType().GetMethod("StartRun")?.Invoke(page, null);
        Pump(2);

        double speed = 250.0, theta = 30.0 * Math.PI / 180.0;
        string frame = BuildFrameAt(0, 1500, 0,
            speed * Math.Cos(theta), speed * Math.Sin(theta), 0, 30, 0, 0);

        var sender = new System.Windows.Forms.Timer { Interval = 15 };
        sender.Tick += (_, _) => SendFrame(frame);
        sender.Start();

        var proc = Process.GetCurrentProcess();
        proc.Refresh();
        TimeSpan cpu0 = proc.TotalProcessorTime;
        long mem0 = GC.GetTotalMemory(true);
        long private0 = proc.PrivateMemorySize64;
        int handles0 = proc.HandleCount;
        var wall = System.Diagnostics.Stopwatch.StartNew();

        int chunks = Math.Max(1, seconds / 10);
        for (int i = 0; i < chunks; i++)
        {
            Pump(200);   // 200 × 50 ms ≈ 10 s
            proc.Refresh();
            Diag.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "t={0:F0}s cpu={1:F0}ms heap={2:F0}KB private={3:F1}MB handles={4}",
                wall.Elapsed.TotalSeconds,
                (proc.TotalProcessorTime - cpu0).TotalMilliseconds,
                (GC.GetTotalMemory(false) - mem0) / 1024.0,
                (proc.PrivateMemorySize64 - private0) / 1048576.0,
                proc.HandleCount - handles0));
        }

        wall.Stop();
        proc.Refresh();
        TimeSpan cpu1 = proc.TotalProcessorTime;
        long mem1 = GC.GetTotalMemory(true);
        long private1 = proc.PrivateMemorySize64;
        int handles1 = proc.HandleCount;
        sender.Stop();

        double cpuMs = (cpu1 - cpu0).TotalMilliseconds;
        Diag.AppendLine("wall_ms=" + wall.Elapsed.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture));
        Diag.AppendLine("cpu_ms=" + cpuMs.ToString("F0", CultureInfo.InvariantCulture) +
                        " cpu_pct_one_core=" + (cpuMs / wall.Elapsed.TotalMilliseconds * 100.0)
                            .ToString("F1", CultureInfo.InvariantCulture));
        Diag.AppendLine("gc_heap_delta_kb=" + ((mem1 - mem0) / 1024.0).ToString("F0", CultureInfo.InvariantCulture));
        Diag.AppendLine("private_delta_mb=" + ((private1 - private0) / 1048576.0).ToString("F1", CultureInfo.InvariantCulture));
        Diag.AppendLine("handles_delta=" + (handles1 - handles0));
        Diag.AppendLine("toss1=" + GetProp(GetField(page, "_tossLine1"), "Text"));
        Diag.AppendLine("toss2=" + GetProp(GetField(page, "_tossLine2"), "Text"));

        page.GetType().GetMethod("StopRun")?.Invoke(page, null);
        Pump(4);
        proc.Refresh();
        Diag.AppendLine("after_stop_handles=" + (proc.HandleCount - handles0));
        Diag.AppendLine("after_stop_running=" + GetProp(page, "Running"));

        form.Close();
        Application.DoEvents();
        _fake.Close();
    }

    /// <summary>
    /// 完整抛投剖面：低空平飞 → 拉起 30° → 保持，每 0.5 s 记录倒数与阶段，
    /// 用来回答「倒数为什么不显示」以及验证状态机。
    /// </summary>
    private static void RunTossProfileCheck()
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(140, 140, 1000, 620);

        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();

        var form = new MainForm(config);
        form.Show();

        object check = GetField(form, "_ccipCheck");
        check.GetType().GetProperty("Checked")?.SetValue(check, true);
        Pump(8);

        object page = GetField(form, "_ccipPage");
        object mode = GetField(page, "_modeCombo");
        mode.GetType().GetProperty("SelectedIndex")?.SetValue(mode, 1);
        Pump(4);

        SetText(page, "_targetX", "9000");
        SetText(page, "_targetZ", "0");
        SetText(page, "_targetAlt", "0");
        SetText(page, "_angleBox", "30");
        SetText(page, "_pullBox", "500");
        SetText(page, "_offsetBox", "0");
        SetText(page, "_leadBox", "0");

        page.GetType().GetMethod("StartRun")?.Invoke(page, null);
        Pump(2);

        object runtime = GetField(page, "_runtime");
        FieldInfo statusField = runtime.GetType().GetField("_tossStatus", BindingFlags.NonPublic | BindingFlags.Instance);

        const double speed = 250.0;
        double x = 0.0;
        double altitude = 500.0;
        double pitch = 0.0;
        double t = 0.0;

        Diag.AppendLine("t     x      alt  pitch  phase      range    along    countdown");
        for (int step = 0; step <= 120; step++)
        {
            // 0–6 s 平飞；6–8 s 拉到 30°；之后保持
            if (t >= 6.0 && t < 8.0) pitch = Math.Min(30.0, pitch + 15.0 * 0.5);
            double theta = pitch * Math.PI / 180.0;
            double vx = speed * Math.Cos(theta), vy = speed * Math.Sin(theta);

            SendFrame(BuildFrameAt(x, altitude, 0, vx, vy, 0, pitch, 0, 0));
            Pump(10);   // 10 × 50 ms = 0.5 s
            t += 0.5;
            x += vx * 0.5;
            altitude += vy * 0.5;

            var status = (TossStatus)statusField?.GetValue(runtime);
            if (status == null) continue;
            Diag.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0,4:F1} {1,6:F0} {2,5:F0} {3,5:F1}  {4,-9} {5,7:F0} {6,7:F0}   {7}",
                t, x, altitude, pitch, status.Phase, status.RangeM, status.AlongErrorM,
                status.Countdown.HasValue ? status.Countdown.Value.ToString("F1", CultureInfo.InvariantCulture) + "s" : "—"));
        }

        page.GetType().GetMethod("StopRun")?.Invoke(page, null);
        Pump(2);
        Diag.AppendLine("after_stop_running=" + GetProp(page, "Running"));
        form.Close();
        Application.DoEvents();
        _fake.Close();
    }

    /// <summary>直接给叠加层喂三种状态，截图检查仪表（正常/投放/已过）。</summary>
    private static void RunTossRenderCheck()
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(140, 140, 1000, 620);
        Pump(2);

        using var overlay = new CcipOverlay { CenterOnDcs = true };
        overlay.FollowDcs(force: true);
        Pump(2);

        Diag.AppendLine("overlay_bounds=" + overlay.Bounds);

        overlay.UpdateToss(new TossStatus
        {
            HasState = true, Valid = true, RangeM = 6987, HeadingErrorDeg = -2.4,
            AlongErrorM = -735, CrossErrorM = 6, Countdown = 3.2, Phase = "pull",
            WindowNearM = 7000, WindowFarM = 7900, WindowSuggestM = 7500,
        });
        Pump(2);
        SaveWindow(overlay.Handle, "toss_overlay.png");

        overlay.UpdateToss(new TossStatus
        {
            HasState = true, Valid = true, RangeM = 6600, HeadingErrorDeg = 0.2,
            AlongErrorM = 4, CrossErrorM = 3, Countdown = 0.0, Fire = true, Phase = "release",
        });
        Pump(2);
        SaveWindow(overlay.Handle, "toss_overlay_fire.png");

        overlay.UpdateToss(new TossStatus
        {
            HasState = true, Valid = true, RangeM = 6500, HeadingErrorDeg = 0.3,
            AlongErrorM = 210, CrossErrorM = 12, Phase = "past",
        });
        Pump(2);
        SaveWindow(overlay.Handle, "toss_overlay_past.png");

        // 「现在拉！」：竖线闪绿（这一帧取亮相位）
        overlay.UpdateToss(new TossStatus
        {
            HasState = true, Valid = true, RangeM = 7520, HeadingErrorDeg = 0.4,
            AlongErrorM = -690, CrossErrorM = 4, Countdown = 5.0, Phase = "ready",
            SecondsToPull = 0.0, PullCue = true, BlinkOn = true,
            WindowNearM = 7047, WindowFarM = 7939, WindowSuggestM = 7588,
        });
        Pump(2);
        SaveWindow(overlay.Handle, "toss_overlay_pull.png");

        overlay.Close();
        _fake.Close();
        Application.DoEvents();
    }

    /// <summary>挂载帧 → 下拉框把当前机型的机炮排到第一。</summary>
    // =====================================================================
    // 抛投仪表锚点：有 FPV 时小窗跟着锚点走；没有锚点时回屏幕中心；贴边不越界
    // =====================================================================
    private static void RunTossAnchorCheck()
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(100, 80, 1200, 800);
        Pump(3);

        var overlay = new CcipOverlay();
        overlay.FollowDcs(force: true);
        Pump(2);

        Rectangle client = _fake.RectangleToScreen(_fake.ClientRectangle);
        int clientW = overlay.ViewWidth;
        int clientH = overlay.ViewHeight;
        Diag.AppendLine("client=" + clientW + "x" + clientH + " at " + client);

        var toss = new TossStatus
        {
            HasState = true, Valid = true, RangeM = 7000, HeadingErrorDeg = 0.0,
            AlongErrorM = -700, CrossErrorM = 3, Countdown = 3.0, Phase = "pull",
        };

        // 无锚点 → 屏幕中心（TossCenterX/Y = 170/55）
        overlay.UpdateToss(toss);
        Pump(2);
        double cx = overlay.Left - client.Left + 170.0;
        double cy = overlay.Top - client.Top + 55.0;
        Diag.AppendLine("center=" + cx.ToString("F1") + "," + cy.ToString("F1"));
        Check("无锚点时居中", Math.Abs(cx - clientW / 2.0) <= 1.0 && Math.Abs(cy - clientH / 2.0) <= 1.0);
        Check("TossAnchored=false", !overlay.TossAnchored);

        // 有锚点（中心右 200、上 120）→ 仪表跟过去
        double ax = clientW * 0.5 + 200.0;
        double ay = clientH * 0.5 - 120.0;
        overlay.UpdateToss(toss, ax, ay);
        Pump(2);
        double gx = overlay.Left - client.Left + 170.0;
        double gy = overlay.Top - client.Top + 55.0;
        Diag.AppendLine("fpv=" + gx.ToString("F1") + "," + gy.ToString("F1")
            + " expect=" + ax.ToString("F1") + "," + ay.ToString("F1"));
        Check("锚点跟随 FPV", Math.Abs(gx - ax) <= 1.0 && Math.Abs(gy - ay) <= 1.0);
        Check("TossAnchored=true", overlay.TossAnchored);

        // 锚点贴左上角 → 小窗被夹在客户区内，不越界
        overlay.UpdateToss(toss, 5.0, 5.0);
        Pump(2);
        Diag.AppendLine("edge=" + overlay.Left + "," + overlay.Top + " size=" + overlay.Width + "x" + overlay.Height);
        Check("贴边不越出客户区",
            overlay.Left >= client.Left && overlay.Top >= client.Top &&
            overlay.Left + overlay.Width <= client.Right &&
            overlay.Top + overlay.Height <= client.Bottom);

        overlay.Close();
        _fake.Close();
        Application.DoEvents();
        Console.WriteLine(Diag.ToString());
        Console.WriteLine(Diag.ToString().Contains("FAIL") ? "TOSS ANCHOR FAILED" : "TOSS ANCHOR OK");
    }

    private static void RunPayloadCheck()
    {
        _fake = new FakeDcsForm { Text = "Digital Combat Simulator" };
        _fake.Show();
        _fake.Bounds = new Rectangle(140, 140, 1000, 620);

        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();
        config.CcipWeapon = "MK-82";
        config.CcipMode = "ccip";

        var form = new MainForm(config);
        form.Show();

        object check = GetField(form, "_ccipCheck");
        check.GetType().GetProperty("Checked")?.SetValue(check, true);
        Pump(6);

        object page = GetField(form, "_ccipPage");
        object mode = GetField(page, "_modeCombo");
        mode.GetType().GetProperty("SelectedIndex")?.SetValue(mode, 0);
        Pump(2);
        // 不点开始：只靠常驻监听（预览）拿挂载
        SendFrame("MSA,F-16C_50");
        // 真实 F-16 的 Mk-82 CLSID 是 GUID，只能靠 DCS 挖出来的映射表认出来
        SendFrame("MSP,1,F-16C_50,{BCE4E030-38E9-423E-98ED-24BE3DA87C32}|6,{LAU_131x3_HYDRA_70_M151}|3");
        Pump(30);

        object combo = GetField(page, "_weaponCombo");
        var items = (System.Collections.IList)combo.GetType().GetProperty("Items")?.GetValue(combo);
        Diag.AppendLine("combo_count=" + (items?.Count ?? -1));
        if (items != null)
        {
            for (int i = 0; i < Math.Min(4, items.Count); i++)
            {
                Diag.AppendLine("item" + i + "=" + items[i]);
            }
        }
        var selected = combo.GetType().GetProperty("SelectedItem")?.GetValue(combo);
        Diag.AppendLine("selected_item=" + selected);
        SaveWindow(form.Handle, "page_payload.png");

        form.Close();
        Application.DoEvents();
        _fake.Close();
    }

    // =====================================================================
    // 武器下拉搜索：输入不能被 Clear() 覆盖，且按子串命中
    // =====================================================================
    private static void RunWeaponSearchCheck()
    {
        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();
        config.CcipWeapon = "MK-82";
        config.CcipMode = "ccip";

        var form = new MainForm(config);
        form.Show();
        Pump(4);

        object check = GetField(form, "_ccipCheck");
        check.GetType().GetProperty("Checked")?.SetValue(check, true);
        Pump(4);

        object page = GetField(form, "_ccipPage");
        object combo = GetField(page, "_weaponCombo");
        var textProp = combo.GetType().GetProperty("Text");
        var itemsProp = combo.GetType().GetProperty("Items");
        var method = page.GetType().GetMethod("RebuildWeaponFilter",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        Diag.AppendLine("--- weapon search ---");

        // 逐字输入，每一步都调用 TextUpdate 的处理逻辑（模拟真实打字）
        string typed = "";
        foreach (char ch in "ofp2")
        {
            typed += ch;
            textProp?.SetValue(combo, typed);
            method?.Invoke(page, null);
            Pump(1);
            string now = (string?)textProp?.GetValue(combo) ?? "";
            Check($"输入后文本保留（{typed}）", now == typed);
        }

        var items = (System.Collections.IList?)itemsProp?.GetValue(combo);
        int count = items?.Count ?? -1;
        Diag.AppendLine("filtered_count=" + count);
        bool found = false;
        if (items != null)
        {
            foreach (object? it in items)
            {
                string s2 = it?.ToString() ?? "";
                if (s2.IndexOf("S-8OFP2", StringComparison.OrdinalIgnoreCase) >= 0) found = true;
            }
        }
        Check("子串 ofp2 命中 S-8OFP2", found);
        Check("过滤结果数量合理（<=20）", count > 0 && count <= 20);

        // 中文关键词
        textProp?.SetValue(combo, "发烟");
        method?.Invoke(page, null);
        Pump(1);
        items = (System.Collections.IList?)itemsProp?.GetValue(combo);
        int smokeCount = items?.Count ?? -1;
        Diag.AppendLine("smoke_count=" + smokeCount);
        Check("中文“发烟”能搜到", smokeCount > 0);
        Check("中文搜索后文本保留", ((string?)textProp?.GetValue(combo) ?? "") == "发烟");

        // 清空 -> 恢复全部
        textProp?.SetValue(combo, "");
        method?.Invoke(page, null);
        Pump(1);
        items = (System.Collections.IList?)itemsProp?.GetValue(combo);
        int all = items?.Count ?? -1;
        Diag.AppendLine("all_count=" + all);
        Check("清空后恢复全量", all > 100);

        SaveWindow(form.Handle, "page_weaponsearch.png");
        form.Close();
        Application.DoEvents();
        Console.WriteLine(Diag.ToString());
        Console.WriteLine(Diag.ToString().Contains("FAIL") ? "WEAPON SEARCH FAILED" : "WEAPON SEARCH OK");
    }
    // =====================================================================
    // 风剖面：每层独立风向 + 层间矢量插值（不能按角度插值）
    // =====================================================================
    private static void RunWindProfileCheck()
    {
        Diag.AppendLine("--- wind profile ---");
        var w = new WindProfile
        {
            SurfaceMps = 10, SurfaceFromDeg = 0,     // 来向 0°  → 去向 180°（向南）
            At500Mps = 10, At500FromDeg = 90,        // 去向 270°（向西）
            At2000Mps = 10, At2000FromDeg = 180,     // 去向 0°  （向北）
            At8000Mps = 10, At8000FromDeg = 270,     // 去向 90° （向东）
        };

        Vec3 v0 = w.At(0), v500 = w.At(500), v2000 = w.At(2000), v8000 = w.At(8000);
        Diag.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "v0=({0:F2},{1:F2}) v500=({2:F2},{3:F2}) v2000=({4:F2},{5:F2}) v8000=({6:F2},{7:F2})",
            v0.X, v0.Z, v500.X, v500.Z, v2000.X, v2000.Z, v8000.X, v8000.Z));

        // 各层风向正确（来向）
        Check("地表风向 0°", Math.Abs(w.DirectionAt(0) - 0) < 0.6);
        Check("500m 风向 90°", Math.Abs(w.DirectionAt(500) - 90) < 0.6);
        Check("2000m 风向 180°", Math.Abs(w.DirectionAt(2000) - 180) < 0.6);
        Check("8000m 风向 270°", Math.Abs(w.DirectionAt(8000) - 270) < 0.6);

        // 层间是矢量插值：250 m 应是 0m 与 500m 的中点
        Vec3 mid = w.At(250);
        Check("250m = 两层矢量中点", Math.Abs(mid.X - (v0.X + v500.X) / 2) < 0.05 &&
                                      Math.Abs(mid.Z - (v0.Z + v500.Z) / 2) < 0.05);

        // 0/360 绕圈：来向 350° 与 10° 的中点应是 0°（而不是 180°）
        var wrap = new WindProfile { SurfaceMps = 10, SurfaceFromDeg = 350, At500Mps = 10, At500FromDeg = 10 };
        double dirMid = wrap.DirectionAt(250);
        Diag.AppendLine(string.Format(CultureInfo.InvariantCulture, "wrap dir@250 = {0:F1}", dirMid));
        Check("风向跨 0° 不绕圈", dirMid < 1.0 || dirMid > 359.0);

        // 静风
        var zero = new WindProfile();
        Check("无风时矢量为零", zero.At(1000).Length < 1e-9);

        // 每层风向参与签名（改一处要重算）
        var a = new WindProfile { SurfaceFromDeg = 10, At500FromDeg = 20 };
        var b = new WindProfile { SurfaceFromDeg = 10, At500FromDeg = 30 };
        Check("签名包含分层风向", a.Signature() != b.Signature());

        Console.WriteLine(Diag.ToString());
        Console.WriteLine(Diag.ToString().Contains("FAIL") ? "WIND FAILED" : "WIND OK");
    }
    private static void SetText(object page, string field, string text)
    {
        object box = GetField(page, field);
        box?.GetType().GetProperty("Text")?.SetValue(box, text);
    }

    private static void Check(string name, bool ok)
    {
        Diag.AppendLine((ok ? "PASS  " : "FAIL  ") + name);
    }

    // =====================================================================
    // FOV：Hook 的 F 行 → HookLogReader → CcipCamera 优先级
    // =====================================================================
    private static void RunFovCheck()
    {
        long now = (long)(DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
        string path = Path.Combine(Path.GetTempPath(), "awcs_fov_" + Guid.NewGuid().ToString("N") + ".log");
        File.WriteAllText(path,
            "H\t" + now + "\t12.5\n" +
            "F\t" + now + "\t98.00\n" +
            "F\t" + now + "\t300.00\n" +          // 越界值必须被丢弃
            "M\t" + now + "\ttrigger\thello\n", new UTF8Encoding(false));

        var reader = new AWCSMARK.Dcs.HookLogReader(path, 120);
        var messages = reader.Poll();

        Check("F 行不进消息队列（只剩 1 条 M）", messages.Count == 1);
        Check("FOV 取到 98", reader.TryGetFov(15.0, out double fov) && Math.Abs(fov - 98.0) < 0.01);
        Check("越界 FOV 被忽略", reader.LastFov.HasValue && Math.Abs(reader.LastFov.Value - 98.0) < 0.01);
        Check("过期判定", !reader.TryGetFov(-1.0, out _));
        Check("心跳仍然有效 lastBeat=" + reader.LastHeartbeat.ToString("F0", CultureInfo.InvariantCulture)
            + " now=" + now + " msgs=" + messages.Count, reader.IsAlive(120));

        // 相机优先级：hook > export > manual；越界 hook 被忽略
        var state = new AircraftState
        {
            CamPos = new Vec3(0, 0, 0),
            CamFwd = new Vec3(1, 0, 0),
            CamUp = new Vec3(0, 1, 0),
            CamRight = new Vec3(0, 0, 1),
            CamFov = 95.0,
        };
        CcipCamera hookCam = CcipCamera.FromState(state, 60.0, 98.0);
        Check("hook 优先于 export", hookCam.Source == "hook" && Math.Abs(hookCam.FovDeg - 98.0) < 1e-9);
        CcipCamera exportCam = CcipCamera.FromState(state, 60.0, null);
        Check("没有 hook 时用 export", exportCam.Source == "export" && Math.Abs(exportCam.FovDeg - 95.0) < 1e-9);
        var noFov = new AircraftState
        {
            CamPos = new Vec3(0, 0, 0),
            CamFwd = new Vec3(1, 0, 0),
            CamUp = new Vec3(0, 1, 0),
            CamRight = new Vec3(0, 0, 1),
        };
        CcipCamera manualCam = CcipCamera.FromState(noFov, 60.0, null);
        Check("都没有时用手填", manualCam.Source == "manual" && Math.Abs(manualCam.FovDeg - 60.0) < 1e-9);
        CcipCamera badHook = CcipCamera.FromState(state, 60.0, 5.0);
        Check("越界 hook 退回 export", badHook.Source == "export");

        File.Delete(path);
        Console.WriteLine(Diag.ToString());
        Console.WriteLine(Diag.ToString().Contains("FAIL") ? "FOV CHECK FAILED" : "FOV CHECK OK");
    }

    private static string DescribeFov(CcipStatus status) =>
        status == null ? "null" : string.Format(CultureInfo.InvariantCulture,
            "{0} / {1}", status.FovDeg?.ToString("F1", CultureInfo.InvariantCulture) ?? "-", status.FovSource);

    // =========================================================================
    // 工具
    // =========================================================================
    private static void Pump(int ticks)
    {
        for (int i = 0; i < ticks; i++) { Application.DoEvents(); Thread.Sleep(50); }
    }

    private static object GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);

    private static object GetProp(object target, string name) =>
        target?.GetType().GetProperty(name)?.GetValue(target);

    private static void SaveWindow(IntPtr hwnd, string fileName)
    {
        try
        {
            GetClientRect(hwnd, out Rect rect);
            int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
            if (w <= 0 || h <= 0) return;

            using var bmp = new Bitmap(w, h);
            using Graphics g = Graphics.FromImage(bmp);
            IntPtr hdc = g.GetHdc();
            PrintWindow(hwnd, hdc, 2);
            g.ReleaseHdc(hdc);
            bmp.Save(Path.Combine(AppContext.BaseDirectory, fileName), ImageFormat.Png);
            Diag.AppendLine($"saved {fileName} {w}x{h}");
        }
        catch (Exception ex)
        {
            Diag.AppendLine($"save {fileName} failed: {ex.Message}");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
}

/// <summary>假 DCS 窗口：只需要一个标题和客户区。</summary>
internal sealed class FakeDcsForm : Form
{
    public FakeDcsForm()
    {
        BackColor = Color.FromArgb(40, 60, 80);
        StartPosition = FormStartPosition.Manual;
    }
}





