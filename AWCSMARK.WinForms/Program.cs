using System.Threading;
using System.Windows.Forms;
using AWCSMARK.Core;
using AWCSMARK.Ui;

namespace AWCSMARK;

internal static class Program
{
    /// <summary>
    /// 单实例名：UDP 42700 只能被一个进程绑定，第二个实例起来只会一直显示
    /// "等待 DCS 数据"，所以直接拦住，并把已有窗口拉到前台。
    /// </summary>
    private const string SingleInstanceName = @"Local\AWCSMARK.WinForms.SingleInstance";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceName, out bool isFirst);
        if (!isFirst)
        {
            // 已有实例在跑：提示后退出，不要抢 42700
            MessageBox.Show(
                "AWCSMARK 已经在运行。\n\n" +
                "同一个程序只能有一个实例（UDP 42700 端口只能绑定一次），" +
                "请切换到已经打开的窗口。",
                "AWCSMARK", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Log.Init();
        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();
        Log.Info("AWCSMARK 启动");
        Application.Run(new MainForm(config));

        GC.KeepAlive(mutex);
    }
}
