using System.Text;
using Microsoft.Win32;

namespace AWCASMARK.Setup;

/// <summary>安装器用到的路径探测：保存的游戏、DCS 安装目录、桌面/开始菜单。</summary>
public static class Paths
{
    private const string SavedGamesGuid = "{4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4}";

    /// <summary>默认安装位置：%LOCALAPPDATA%\Programs\AWCSMARK（装到用户目录，不需要管理员）。</summary>
    public static string DefaultInstallDir()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "Programs", "AWCSMARK");
    }

    /// <summary>“保存的游戏”目录：先查注册表，再退回 %USERPROFILE%\Saved Games。找不到返回 null。</summary>
    public static string DetectSavedGames()
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            string raw = key?.GetValue(SavedGamesGuid, null,
                                       RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (!string.IsNullOrEmpty(raw))
            {
                string expanded = Environment.ExpandEnvironmentVariables(raw);
                if (Directory.Exists(expanded)) return expanded;
            }
        }
        catch (Exception)
        {
            // 注册表读不到就退回默认值
        }

        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games");
        return Directory.Exists(fallback) ? fallback : null;
    }

    /// <summary>DCS 安装目录（用来改 MissionScripting.lua）；找不到返回 null。</summary>
    public static string DetectDcsInstall()
    {
        string[] candidates =
        {
            @"SOFTWARE\WOW6432Node\Eagle Dynamics\DCS World",
            @"SOFTWARE\Eagle Dynamics\DCS World",
            @"SOFTWARE\WOW6432Node\Eagle Dynamics\DCS World OpenBeta",
            @"SOFTWARE\Eagle Dynamics\DCS World OpenBeta",
        };

        foreach (string sub in candidates)
        {
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using RegistryKey key = baseKey.OpenSubKey(sub);
                    string path = key?.GetValue("Path") as string ?? key?.GetValue("InstallPath") as string;
                    if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) return path;
                }
                catch (Exception)
                {
                    // 下一个候选
                }
            }
        }
        return null;
    }

    public static string DesktopDirectory()
    {
        string path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrEmpty(path)) return path;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop");
    }

    public static string StartMenuPrograms()
    {
        string path = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (!string.IsNullOrEmpty(path)) return path;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            @"Microsoft\Windows\Start Menu\Programs");
    }

    /// <summary>安装记录（用于卸载脚本和排查）。</summary>
    public static string ReadTextOrEmpty(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : ""; }
        catch (Exception) { return ""; }
    }
}
