using System.Security;
using AWCSMARK.Core;
using Microsoft.Win32;

namespace AWCSMARK.Jester;

/// <summary>
/// 路径探测：找到 DCS 的“保存的游戏”，再定位 Jester 的 mod 目录（对应 Python 版 jester/paths.py）。
/// “保存的游戏”可能被 Windows 重定向（例如搬到别的盘），所以优先读注册表里的已知文件夹，
/// 而不是直接拼 %USERPROFILE%。
/// </summary>
public static class JesterPaths
{
    /// <summary>Windows 已知文件夹 “Saved Games” 的 GUID。</summary>
    private const string SavedGamesGuid = "{4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4}";

    private const string UserShellFoldersKey =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    /// <summary>F-4E 版 DCS 使用的保存目录名。</summary>
    private const string DcsFolderName = "DCS_F4E";

    /// <summary>返回“保存的游戏”目录（注册表优先，失败回退到 %USERPROFILE%\Saved Games）。</summary>
    public static string SavedGamesRoot()
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.OpenSubKey(UserShellFoldersKey);
            if (key != null)
            {
                // 注册表里通常是 REG_EXPAND_SZ（含 %USERPROFILE% 之类的变量）：
                // 这里读原始串再自己展开，与 Python 的 os.path.expandvars 行为一致。
                object raw = key.GetValue(SavedGamesGuid, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw is string value && !string.IsNullOrEmpty(value))
                {
                    string expanded = Environment.ExpandEnvironmentVariables(value);
                    if (!string.IsNullOrEmpty(expanded))
                        return expanded;
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException
                                       or IOException or PlatformNotSupportedException)
        {
            Log.Warn($"读取注册表 Saved Games 路径失败，改用 %USERPROFILE%: {ex.Message}");
        }

        string profile = Environment.GetEnvironmentVariable("USERPROFILE");
        if (string.IsNullOrEmpty(profile))
            profile = "~";
        return Path.Combine(profile, "Saved Games");
    }

    /// <summary>DCS 的“保存的游戏”子目录（F-4E 版为 DCS_F4E）。</summary>
    public static string SavedGamesDcs() => Path.Combine(SavedGamesRoot(), DcsFolderName);

    /// <summary>默认命令文件路径：&lt;Saved Games&gt;\DCS_F4E\jester\mods\awacsmart\cmd.txt。对应 default_cmd_path。</summary>
    public static string DefaultCmdPath() =>
        Path.Combine(SavedGamesDcs(), "jester", "mods", "awacsmart", "cmd.txt");
}
