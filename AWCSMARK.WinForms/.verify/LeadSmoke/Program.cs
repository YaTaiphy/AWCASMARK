using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using AWCSMARK.Core;
using AWCSMARK.Ui;

namespace LeadSmoke;

/// <summary>
/// 端到端冒烟：真实 MainForm + 真实钩子日志 + 真实 UDP，然后截图。
/// 用法: LeadSmoke.exe [normal|jester|compact|data]
/// 只用于验证，不属于产品代码。
/// </summary>
internal static class Program
{
    private static readonly StringBuilder Diag = new();

    [STAThread]
    private static void Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "normal";
        string outDir = AppContext.BaseDirectory;
        string diagPath = Path.Combine(outDir, $"diag_{mode}.txt");

        try
        {
            ApplicationConfiguration.Initialize();
            Log.Init();
            AppConfig config = AppConfig.Instance;
            config.LoadFromDisk();
            config.MessageFormat = "sps";
            config.ShowEnemy = true;
            config.ShowFriend = false;
            config.JesterEnabled = false;

            if (mode == "settings")
            {
                using var dlg = new SettingsDialog(config);
                dlg.Show();
                Pump(10);
                SavePrintWindow(dlg, Path.Combine(outDir, "settings_pw.png"));
                Diag.AppendLine($"settings size={dlg.Width}x{dlg.Height} dpi={dlg.DeviceDpi}");
                dlg.Close();
                File.WriteAllText(diagPath, Diag.ToString(), Encoding.UTF8);
                return;
            }
            if (mode == "config")
            {
                Diag.AppendLine($"configPath={AppConfig.ConfigPath()}");
                Diag.AppendLine($"loaded={config.LoadFromDisk()}");
                Diag.AppendLine($"callSign={config.CallSign.Text}/{config.CallSign.Num}");
                Diag.AppendLine($"bullseye={config.Bullseye.X},{config.Bullseye.Z}");
                Diag.AppendLine($"format={config.MessageFormat} unit={config.AwacsMetricUnit} showMetrics={config.ShowMetrics}");
                Diag.AppendLine($"teamCode={config.TeamCode} programId={config.ProgramId} ttl={config.MessageTtl}");
                config.SaveToDisk();
                var again = AppConfig.Instance;
                again.LoadFromDisk();
                Diag.AppendLine($"reloaded callSign={again.CallSign.Text}/{again.CallSign.Num} format={again.MessageFormat} programId={again.ProgramId}");
                File.WriteAllText(diagPath, Diag.ToString(), Encoding.UTF8);
                return;
            }

            PrepareHookMessages();

            var form = new MainForm(config);
            form.Show();

            SetPrivate(form, "_argsReady", true);
            InvokePrivate(form, "StartMission");
            FeedOwnShip();
            Pump(10);

            if (mode == "jester")
            {
                object dic = GetPrivate(form, "_messageDic");
                int? key = null;
                if (dic is System.Collections.IDictionary d)
                {
                    foreach (object k in d.Keys) { key = (int)k; break; }
                }
                SetPrivate(form, "_selectedContactKey", key);
                config.JesterEnabled = true;
                SetCheck(GetPrivate(form, "_jesterCheck"), true);
                Pump(3);
                InvokePrivate(form, "RefreshRadar");
                InvokePrivate(form, "PositionJesterPanel", true);
                Pump(5);
            }
            else if (mode == "compact")
            {
                InvokePrivate(form, "ToggleCompactMode");
                Pump(5);
            }
            else if (mode == "data")
            {
                SetCheck(GetPrivate(form, "_flightDataCheck"), true);
                Pump(3);
                InvokePrivate(form, "RefreshRadar");
                Pump(5);
            }

            object messages = GetPrivate(form, "_messageDic");
            int count = messages is System.Collections.ICollection c ? c.Count : -1;
            object radar = GetPrivate(form, "_radar");
            object jesterPanel = GetPrivate(form, "_jesterPanel");
            object jesterCheck = GetPrivate(form, "_jesterCheck");

            Diag.AppendLine($"mode={mode}");
            Diag.AppendLine($"messages={count}");
            Diag.AppendLine($"size={form.Width}x{form.Height} dpi={form.DeviceDpi}");
            Diag.AppendLine($"border={form.FormBorderStyle} topmost={form.TopMost}");
            Diag.AppendLine($"radar.ShowDataPanel={GetProp(radar, "ShowDataPanel")}");
            Diag.AppendLine($"radar.SelectedKey={GetProp(radar, "SelectedKey")}");
            Diag.AppendLine($"jesterChecked={GetProp(jesterCheck, "Checked")}");
            Diag.AppendLine($"jesterVisible={GetProp(jesterPanel, "Visible")}");
            Diag.AppendLine($"jesterBounds={GetProp(jesterPanel, "Bounds")}");
            Diag.AppendLine($"jesterParent={(jesterPanel as Control)?.Parent?.ClientSize}");
            Diag.AppendLine($"jesterZ={(jesterPanel as Control)?.Parent?.Controls.GetChildIndex((Control)jesterPanel)}");

            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
            string outPath = Path.Combine(outDir, $"lead_smoke_{mode}.png");
            bmp.Save(outPath, ImageFormat.Png);
            SavePrintWindow(form, Path.Combine(outDir, $"lead_smoke_{mode}_pw.png"));
            Diag.AppendLine("screenshot=" + outPath);

            form.Close();
            Application.DoEvents();
            Diag.AppendLine("closed ok");
        }
        catch (Exception ex)
        {
            Diag.AppendLine("EXCEPTION: " + ex);
        }

        File.WriteAllText(diagPath, Diag.ToString(), Encoding.UTF8);
    }


    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    private static void SavePrintWindow(Form form, string path)
    {
        try
        {
            using var bmp = new Bitmap(form.Width, form.Height);
            using var g = Graphics.FromImage(bmp);
            IntPtr hdc = g.GetHdc();
            PrintWindow(form.Handle, hdc, 2);
            g.ReleaseHdc(hdc);
            bmp.Save(path, ImageFormat.Png);
            Diag.AppendLine("printwindow=" + path);
        }
        catch (Exception ex) { Diag.AppendLine("printwindow failed: " + ex.Message); }
    }
    private static void Pump(int ticks)
    {
        for (int i = 0; i < ticks; i++) { Application.DoEvents(); Thread.Sleep(50); }
    }

    private static void SetCheck(object checkBox, bool value)
    {
        checkBox.GetType().GetProperty("Checked")?.SetValue(checkBox, value);
    }

    private static object GetProp(object target, string name) =>
        target?.GetType().GetProperty(name)?.GetValue(target);

    private static void PrepareHookMessages()
    {
        string hookLog = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AWACSMARK", "messages.log");
        Directory.CreateDirectory(Path.GetDirectoryName(hookLog)!);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var rows = new[]
        {
            "F-14A 350 9.0nm 25000ft 480knts 260 hot",
            "Mirage F1 120 12.5nm 8000ft 300km/h 90 cold",
            "Su-27 030 7.0nm 18000ft 600knts 210 flank right",
        };
        string escaped = string.Join("\\n", rows);
        File.AppendAllText(hookLog, $"M\t{now}\ttrigger\t{escaped}\n", Encoding.UTF8);
        File.AppendAllText(hookLog, $"H\t{now}\t0.0\n", Encoding.UTF8);
    }

    private static void FeedOwnShip()
    {
        using var udp = new UdpClient();
        var target = new IPEndPoint(IPAddress.Loopback, 12345);
        for (int i = 0; i < 30; i++)
        {
            byte[] bytes = Encoding.UTF8.GetBytes("0,1000,2000,500,270,0,0,0,0,2000,2000,2000,240,240,0,0,0");
            try { udp.Send(bytes, bytes.Length, target); } catch (Exception) { }
            Application.DoEvents();
            Thread.Sleep(30);
        }
    }

    private static void SetPrivate(object target, string field, object value)
    {
        FieldInfo f = target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) throw new InvalidOperationException("field not found: " + field);
        f.SetValue(target, value);
    }

    private static object GetPrivate(object target, string field)
    {
        FieldInfo f = target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance);
        return f?.GetValue(target);
    }

    private static void InvokePrivate(object target, string method, params object[] args)
    {
        MethodInfo m = target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance);
        if (m == null) throw new InvalidOperationException("method not found: " + method);
        m.Invoke(target, args);
    }
}





