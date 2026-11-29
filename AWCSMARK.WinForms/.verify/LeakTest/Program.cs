using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using AWCSMARK.Core;
using AWCSMARK.Ui;

namespace LeakTest;

/// <summary>
/// 内存增长测量：真实 MainForm + 独立钩子日志 + UDP。
/// 用法: LeakTest.exe [both|norender|nomsg|idle] [分钟数] [消息间隔ms]
/// 运行阶段每 20 秒采样一次；到点后调用 EndMission（= 点「停止」），再采 4 次，观察停止后是否回落。
/// </summary>
internal static class Program
{
    private static readonly StringBuilder Diag = new();
    private static MainForm _form;
    private static string _hookLog;
    private static System.Windows.Forms.Timer _feed;
    private static System.Windows.Forms.Timer _udp;
    private static System.Windows.Forms.Timer _sample;
    private static int _messages;
    private static int _feedErrors;
    private static int _samples;
    private static int _afterSamples;
    private static int _maxSamples;
    private static int _phase = 1;          // 1=运行中 2=已停止
    private static string _mode;

    [STAThread]
    private static void Main(string[] args)
    {
        _mode = args.Length > 0 ? args[0] : "both";
        int minutes = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 4;
        int interval = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 500;
        _maxSamples = Math.Max(2, minutes * 3);

        ApplicationConfiguration.Initialize();
        Log.Init();

        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();
        config.MessageFormat = "sps";
        config.ShowEnemy = true;
        config.ShowFriend = false;
        config.JesterEnabled = false;

        // 独立日志：避免和正在运行的 DCS 钩子抢同一个文件
        _hookLog = Path.Combine(Path.GetTempPath(), "awc_leak_messages.log");
        if (File.Exists(_hookLog)) File.Delete(_hookLog);
        config.HookLogPath = _hookLog;

        _form = new MainForm(config);
        _form.Show();

        SetField(_form, "_argsReady", true);
        Invoke(_form, "StartMission");

        if (_mode == "norender")
        {
            object check = GetField(_form, "_ccipCheck");
            check.GetType().GetProperty("Checked")?.SetValue(check, true);
        }

        _feed = new System.Windows.Forms.Timer { Interval = Math.Max(20, interval) };
        _feed.Tick += (_, _) => FeedMessage();
        if (_mode is "both" or "norender") _feed.Start();

        _udp = new System.Windows.Forms.Timer { Interval = 100 };
        _udp.Tick += (_, _) => FeedUdp();
        if (_mode is "both" or "norender" or "nomsg") _udp.Start();

        _sample = new System.Windows.Forms.Timer { Interval = 20000 };
        _sample.Tick += (_, _) => Sample();
        _sample.Start();

        Diag.AppendLine($"mode={_mode} minutes={minutes} interval={interval}ms");
        Sample();

        Application.Run(_form);
    }

    private static void FeedMessage()
    {
        try
        {
            double altitude = 8000 + (_messages % 40) * 500;
            string row = string.Format(CultureInfo.InvariantCulture,
                "F-14A {0} {1:F1}nm {2}ft 480knts 260 hot",
                10 + _messages % 340, 5.0 + (_messages % 20), altitude);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            byte[] bytes = Encoding.UTF8.GetBytes($"M\t{now}\ttrigger\t{row}\n");
            using var stream = new FileStream(_hookLog, FileMode.Append, FileAccess.Write,
                                              FileShare.ReadWrite);
            stream.Write(bytes, 0, bytes.Length);
            _messages++;
        }
        catch (Exception ex)
        {
            _feedErrors++;
            if (_feedErrors <= 3) Diag.AppendLine("feed error: " + ex.Message);
        }
    }

    private static void FeedUdp()
    {
        try
        {
            using var udp = new UdpClient();
            byte[] bytes = Encoding.UTF8.GetBytes("0,1000,2000,500,270,0,0,0,0,2000,2000,2000,240,240,0,0,0");
            udp.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Loopback, 12345));
        }
        catch (Exception)
        {
            // 端口被别的实例占用时忽略
        }
    }

    private static void Sample()
    {
        _samples++;
        if (_phase == 2) _afterSamples++;

        // 强制一次完整 GC：live heap 稳定 = 没有托管泄漏；GC 后 private 仍涨 = 原生泄漏
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

        Process p = Process.GetCurrentProcess();
        p.Refresh();

        int dictCount = 0;
        object dic = GetField(_form, "_messageDic");
        if (dic is System.Collections.ICollection c) dictCount = c.Count;

        GCMemoryInfo gcInfo = GC.GetGCMemoryInfo();
        double t = _phase == 1 ? _samples * 20.0 : _maxSamples * 20.0 + _afterSamples * 10.0;

        Diag.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "{0} t={1,5:F0}s feed={2,5} err={3,2} dict={4,4} priv={5,7:F1} ws={6,7:F1} " +
            "live={7,6:F1} commit={8,6:F1} gdi={9,3} user={10,3} hnd={11,3} thr={12,2} gc2={13,3}",
            _phase == 1 ? "RUN " : "STOP",
            t, _messages, _feedErrors, dictCount,
            p.PrivateMemorySize64 / 1048576.0,
            p.WorkingSet64 / 1048576.0,
            GC.GetTotalMemory(true) / 1048576.0,
            gcInfo.TotalCommittedBytes / 1048576.0,
            GetGuiResources(p.Handle, 0),
            GetGuiResources(p.Handle, 1),
            p.HandleCount,
            p.Threads.Count,
            GC.CollectionCount(2)));

        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "leak_" + _mode + ".txt"),
            Diag.ToString(), Encoding.UTF8);

        if (_phase == 1 && _samples >= _maxSamples)
        {
            _phase = 2;
            _feed?.Stop();
            _udp?.Stop();
            Diag.AppendLine("-- EndMission（等价点「停止」）--");
            try { Invoke(_form, "EndMission"); }
            catch (Exception ex) { Diag.AppendLine("EndMission failed: " + ex.Message); }
            _sample.Interval = 10000;
            return;
        }

        if (_phase == 2 && _afterSamples >= 4)
        {
            _sample.Stop();
            _form.Close();
            Application.Exit();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr hProcess, int uiFlags);

    private static void SetField(object target, string name, object value) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(target, value);

    private static object GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);

    private static void Invoke(object target, string method) =>
        target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(target, null);
}


