using System.Text;

namespace AWCASMARK.Setup;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        InstallOptions options = new();
        bool silent = false;
        string probePath = null;
        string logPath = Path.Combine(Path.GetTempPath(), "awcsmark_setup_log.txt");

        foreach (string arg in args)
        {
            if (arg.Equals("--silent", StringComparison.OrdinalIgnoreCase)) silent = true;
            else if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                options.InstallDir = arg[6..].Trim('"');
            else if (arg.StartsWith("--saved-games=", StringComparison.OrdinalIgnoreCase))
                options.SavedGamesOverride = arg[14..].Trim('"');
            else if (arg.StartsWith("--dcs=", StringComparison.OrdinalIgnoreCase))
                options.DcsInstallOverride = arg[6..].Trim('"');
            else if (arg.StartsWith("--log=", StringComparison.OrdinalIgnoreCase))
                logPath = arg[6..].Trim('"');
            else if (arg.StartsWith("--probe=", StringComparison.OrdinalIgnoreCase))
                probePath = arg[8..].Trim('"');
            else if (arg.Equals("--no-shortcut", StringComparison.OrdinalIgnoreCase))
                options.CreateShortcut = false;
            else if (arg.Equals("--no-lua", StringComparison.OrdinalIgnoreCase))
                options.InstallHookScripts = false;
            else if (arg.Equals("--jester", StringComparison.OrdinalIgnoreCase))
                options.InstallJesterMod = true;
            else if (arg.Equals("--no-jester", StringComparison.OrdinalIgnoreCase))
                options.InstallJesterMod = false;
        }

        // 只探测环境（供打包脚本/排障使用），不弹窗
        if (probePath != null)
        {
            (bool ok, string version) = Installer.CheckDotNet9();
            string savedGames = Paths.DetectSavedGames() ?? "";
            string dcs = Paths.DetectDcsInstall() ?? "";
            var sb = new StringBuilder();
            sb.AppendLine("dotnet9=" + (ok ? "yes" : "no"));
            sb.AppendLine("dotnet_version=" + (version ?? ""));
            sb.AppendLine("saved_games=" + savedGames);
            sb.AppendLine("dcs_install=" + dcs);
            File.WriteAllText(probePath, sb.ToString(), new UTF8Encoding(true));
            return;
        }

        if (silent)
        {
            int exitCode = RunSilent(options, logPath);
            Environment.ExitCode = exitCode;
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new SetupForm(options));
    }

    private static int RunSilent(InstallOptions options, string logPath)
    {
        var log = new StringBuilder();
        void Report(int percent, string message)
        {
            log.AppendLine($"[{percent,3}%] {message}");
        }

        try
        {
            (bool ok, string version) = Installer.CheckDotNet9();
            Report(0, "dotnet9=" + (ok ? "yes " : "no ") + (version ?? ""));
            Installer.Install(options, Report);
            File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(true));
            return 0;
        }
        catch (Exception ex)
        {
            Report(0, "EXCEPTION: " + ex);
            try { File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(true)); }
            catch (Exception) { }
            return 1;
        }
    }
}
