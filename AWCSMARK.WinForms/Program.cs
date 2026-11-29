using AWCSMARK.Core;
using AWCSMARK.Ui;

namespace AWCSMARK;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Log.Init();
        AppConfig config = AppConfig.Instance;
        config.LoadFromDisk();
        Log.Info("AWCSMARK 启动");
        Application.Run(new MainForm(config));
    }
}
