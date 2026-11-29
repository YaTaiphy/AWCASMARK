using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AWCASMARK.Setup;

/// <summary>一次安装的可选项。</summary>
public sealed class InstallOptions
{
    public string InstallDir { get; set; } = Paths.DefaultInstallDir();
    public bool CreateShortcut { get; set; } = true;
    public bool InstallHookScripts { get; set; } = true;
    public bool InstallJesterMod { get; set; }
    public string SavedGamesOverride { get; set; }
    public string DcsInstallOverride { get; set; }
}

/// <summary>安装/卸载的实际动作。所有 UI 之外的逻辑都在这里，方便静默模式与测试。</summary>
public static class Installer
{
    public const string AppExeName = "AWCSMARK.exe";
    public const string DisplayName = "AWCSMARK";
    public const string DisplayVersion = "4.3.10";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AWCSMARK";
    public const string StartMenuFolder = "AWCSMARK";

    /// <summary>Export.lua 里挂载 AWCSMARK.lua 的那一行（与操作说明一致）。</summary>
    public const string ExportLine =
        "local selfAWCSMARKlfs=require('lfs');dofile(selfAWCSMARKlfs.writedir()..'Scripts/AWCSMARK.lua')";

    /// <summary>Export.lua 里挂载 CCIP 导出脚本的那一行（30 Hz、UDP 42700）。</summary>
    public const string MilSightExportLine =
        "local selfMILSIGHTlfs=require('lfs');pcall(function() dofile(selfMILSIGHTlfs.writedir()..'Scripts/MilSightExport.lua') end)";

    public const string DotNetDownloadUrl = "https://dotnet.microsoft.com/zh-cn/download/dotnet/9.0";

    // =========================================================================
    // .NET 运行环境检测
    // =========================================================================

    /// <summary>检测 .NET 9 桌面运行时（WindowsDesktop.App 9.x）。</summary>
    public static (bool Ok, string Version) CheckDotNet9()
    {
        // 1) 目录：<ProgramFiles>\dotnet\shared\Microsoft.WindowsDesktop.App\9.x.y
        string[] roots =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
            Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "",
            Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", "Microsoft", "dotnet"),
        };

        foreach (string root in roots)
        {
            if (string.IsNullOrEmpty(root)) continue;
            string shared = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(shared)) continue;
            string best = Directory.GetDirectories(shared)
                .Select(Path.GetFileName)
                .Where(name => name != null && name.StartsWith("9.", StringComparison.Ordinal))
                .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (best != null) return (true, best);
        }

        // 2) 注册表（dotnet 安装器会写这里）
        foreach (bool machine in new[] { true, false })
        {
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using RegistryKey baseKey = RegistryKey.OpenBaseKey(
                        machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view);
                    using RegistryKey key = baseKey.OpenSubKey(
                        @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App");
                    if (key == null) continue;
                    string best = key.GetValueNames()
                        .Where(name => name.StartsWith("9.", StringComparison.Ordinal))
                        .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                    if (best != null) return (true, best);
                }
                catch (Exception)
                {
                    // 继续找
                }
            }
        }

        return (false, null);
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // 打不开浏览器时交给调用方提示
        }
    }

    // =========================================================================
    // 安装
    // =========================================================================

    public static void Install(InstallOptions options, Action<int, string> report)
    {
        report(0, "开始安装 AWCSMARK " + DisplayVersion);

        string tempRoot = Path.Combine(Path.GetTempPath(),
                                       "awcsmark_setup_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            report(2, "解压安装包…");
            Directory.CreateDirectory(tempRoot);
            ExtractPayload(tempRoot);

            report(10, "安装程序本体到 " + options.InstallDir);
            CopyDirectory(Path.Combine(tempRoot, "app"), options.InstallDir);
            string appExe = Path.Combine(options.InstallDir, AppExeName);
            if (!File.Exists(appExe))
                throw new FileNotFoundException("安装包缺少 " + AppExeName);

            report(55, "复制使用说明…");
            string docsSrc = Path.Combine(tempRoot, "docs");
            if (Directory.Exists(docsSrc))
                CopyDirectory(docsSrc, Path.Combine(options.InstallDir, "说明"));

            bool hookDone = false;
            bool jesterDone = false;
            string savedGames = null;

            if (options.InstallHookScripts || options.InstallJesterMod)
            {
                savedGames = options.SavedGamesOverride ?? Paths.DetectSavedGames();
                if (string.IsNullOrEmpty(savedGames))
                {
                    report(60, "⚠ 没找到“保存的游戏”目录，跳过 Lua 写入（可稍后手动安装）");
                }
                else
                {
                    report(60, "保存的游戏目录：" + savedGames);
                }
            }

            if (options.InstallHookScripts && !string.IsNullOrEmpty(savedGames))
            {
                report(65, "写入 DCS 钩子脚本…");
                hookDone = InstallHookScripts(savedGames, tempRoot, report);
            }

            if (options.InstallJesterMod && !string.IsNullOrEmpty(savedGames))
            {
                report(80, "安装 F-4E 杰哥 mod…");
                jesterDone = InstallJesterMod(savedGames, tempRoot,
                                              options.DcsInstallOverride ?? Paths.DetectDcsInstall(),
                                              report);
            }

            report(88, "创建快捷方式与卸载入口…");
            CreateShortcuts(options.InstallDir, options.CreateShortcut, report);
            WriteInstallManifest(options, savedGames, hookDone, jesterDone);

            report(96, "完成");
            report(100, "AWCSMARK " + DisplayVersion + " 已安装到 " + options.InstallDir);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
            catch (Exception) { }
        }
    }

    private static bool InstallHookScripts(string savedGames, string tempRoot, Action<int, string> report)
    {
        try
        {
            string scripts = Path.Combine(savedGames, "DCS", "Scripts");
            string hooks = Path.Combine(scripts, "Hooks");
            Directory.CreateDirectory(hooks);

            CopyWithBackup(Path.Combine(tempRoot, "lua", "awacs_hook.lua"),
                           Path.Combine(hooks, "awacs_hook.lua"), report);
            CopyWithBackup(Path.Combine(tempRoot, "lua", "AWCSMARK.lua"),
                           Path.Combine(scripts, "AWCSMARK.lua"), report);
            // CCIP 用的导出脚本（30 Hz、相机位姿 + FOV + 地面高度），与预警脚本并存
            CopyWithBackup(Path.Combine(tempRoot, "lua", "MilSightExport.lua"),
                           Path.Combine(scripts, "MilSightExport.lua"), report);

            string exportPath = Path.Combine(scripts, "Export.lua");
            EnsureExportLine(exportPath, "AWCSMARK.lua", ExportLine, report);
            EnsureExportLine(exportPath, "MilSightExport.lua", MilSightExportLine, report);
            return true;
        }
        catch (Exception ex)
        {
            report(70, "✗ 钩子脚本写入失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>复制文件；目标已存在时先备份成 .bak 再覆盖（满足“之前写过就覆盖”）。</summary>
    private static void CopyWithBackup(string source, string target, Action<int, string> report)
    {
        if (!File.Exists(source)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        if (File.Exists(target))
        {
            string backup = target + ".bak";
            try
            {
                File.Copy(target, backup, overwrite: true);
                report(66, "已备份旧文件：" + Path.GetFileName(target) + ".bak");
            }
            catch (Exception)
            {
                // 备份失败也继续覆盖
            }
        }

        File.Copy(source, target, overwrite: true);
        StripUtf8Bom(target);
        report(67, "已写入：" + target);
    }

    /// <summary>
    /// DCS 的 Lua 加载器不认 UTF-8 BOM，带 BOM 的脚本会整份不执行。
    /// 拷进来的 .lua 统一去掉 BOM，避免“源文件被记事本保存成带 BOM”这种共性问题。
    /// </summary>
    private static void StripUtf8Bom(string path)
    {
        if (!path.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            byte[] data = File.ReadAllBytes(path);
            if (data.Length < 3 || data[0] != 0xEF || data[1] != 0xBB || data[2] != 0xBF) return;
            byte[] stripped = new byte[data.Length - 3];
            Array.Copy(data, 3, stripped, 0, stripped.Length);
            File.WriteAllBytes(path, stripped);
        }
        catch (Exception)
        {
            // 去 BOM 失败不阻塞安装
        }
    }

    private static void EnsureExportLine(string exportPath, string marker, string line,
                                         Action<int, string> report)
    {
        string content = File.Exists(exportPath)
            ? File.ReadAllText(exportPath, Encoding.UTF8)
            : "";

        // DCS 的 Lua 加载器不认 UTF-8 BOM：文件以 BOM 开头会直接
        // "unexpected symbol near '�'"，整份 Export.lua 都不执行（Tacview/预警/投弹全断）。
        bool hasBom = false;
        if (File.Exists(exportPath))
        {
            try
            {
                using var probe = new FileStream(exportPath, FileMode.Open, FileAccess.Read,
                                                 FileShare.ReadWrite);
                var head = new byte[3];
                int read = probe.Read(head, 0, 3);
                hasBom = read == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
            }
            catch (Exception)
            {
                // 读不到就按无 BOM 处理
            }
        }

        string[] lines = content.Replace("\r\n", "\n").Split('\n');
        int count = 0;
        foreach (string existing in lines)
            if (existing.Contains(marker)) count++;

        if (count == 1 && !hasBom)
        {
            report(68, "Export.lua 已挂载 " + marker + "，跳过");
            return;
        }

        if (File.Exists(exportPath))
        {
            try { File.Copy(exportPath, exportPath + ".bak", overwrite: true); }
            catch (Exception) { }
        }

        if (count == 1)
        {
            // 只去掉 BOM，内容不动
            File.WriteAllText(exportPath, content, new UTF8Encoding(false));
            report(68, "Export.lua 去掉 UTF-8 BOM（DCS 不认 BOM，会导致整份脚本不执行）");
            return;
        }

        if (count > 1)
        {
            // 重复挂载会把脚本装多次：只留一条，其它行原样保留
            var kept = new System.Collections.Generic.List<string>();
            bool wrote = false;
            foreach (string existing in lines)
            {
                if (!existing.Contains(marker)) kept.Add(existing);
                else if (!wrote) { kept.Add(existing); wrote = true; }
            }
            string rebuilt = string.Join("\n", kept).TrimEnd('\n');
            // 去重会留下空的 pcall(function() end)：顺手清掉，避免 Export.lua 越来越乱
            rebuilt = Regex.Replace(rebuilt, @"(?m)^[ \t]*pcall\(function\(\)[ \t]*\r?\n[ \t]*end\)[ \t]*\r?\n?", "");
            if (!rebuilt.EndsWith("\n")) rebuilt += "\n";
            File.WriteAllText(exportPath, rebuilt, new UTF8Encoding(false));
            report(68, $"Export.lua 里 {marker} 有 {count} 条挂载行，已去重（备份 .bak）");
            return;
        }

        string addition = (content.Length == 0 || content.EndsWith("\n") ? "" : "\n") + line + "\n";
        File.WriteAllText(exportPath, content + addition, new UTF8Encoding(false));
        report(68, "已在 Export.lua 末尾追加 " + marker + " 挂载行");
    }

    private static bool InstallJesterMod(string savedGames, string tempRoot, string dcsInstall,
                                         Action<int, string> report)
    {
        try
        {
            string mods = Path.Combine(savedGames, "DCS_F4E", "jester", "mods");
            string destMod = Path.Combine(mods, "awacsmart");
            string destInit = Path.Combine(mods, "init", "awacsmart");
            Directory.CreateDirectory(destMod);
            Directory.CreateDirectory(destInit);

            string srcMod = Path.Combine(tempRoot, "lua", "jester", "awacsmart");
            string srcInit = Path.Combine(tempRoot, "lua", "jester", "init", "awacsmart");

            foreach (string file in Directory.GetFiles(srcMod, "*.*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(srcMod, file);
                CopyWithBackup(file, Path.Combine(destMod, relative), report);
            }
            foreach (string file in Directory.GetFiles(srcInit, "*.*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(srcInit, file);
                CopyWithBackup(file, Path.Combine(destInit, relative), report);
            }

            // Config.lua 的 SAVED_GAMES 改成本机实际路径
            string configPath = Path.Combine(destMod, "Config.lua");
            if (File.Exists(configPath))
            {
                string text = File.ReadAllText(configPath, Encoding.UTF8);
                text = Regex.Replace(text,
                    @"Config\.SAVED_GAMES\s*=\s*\[\[[^\]]*\]\]",
                    "Config.SAVED_GAMES = [[" + savedGames + "]]");
                File.WriteAllText(configPath, text, new UTF8Encoding(false));
                report(84, "已写入 Config.SAVED_GAMES = [[" + savedGames + "]]");
            }

            // MissionScripting.lua：注释掉 sanitizeModule('io')，杰哥 mod 才能读文件
            if (!string.IsNullOrEmpty(dcsInstall))
            {
                string mission = Path.Combine(dcsInstall, "Scripts", "MissionScripting.lua");
                if (File.Exists(mission))
                {
                    string text = File.ReadAllText(mission, Encoding.UTF8);
                    Match match = Regex.Match(text,
                        @"^[ \t]*sanitizeModule\s*\(\s*['""]io['""]\s*\)",
                        RegexOptions.Multiline);
                    if (match.Success)
                    {
                        try { File.Copy(mission, mission + ".awcsmk.bak", overwrite: true); }
                        catch (Exception) { }
                        text = text.Remove(match.Index, match.Length)
                                   .Insert(match.Index, "--" + match.Value);
                        File.WriteAllText(mission, text, new UTF8Encoding(false));
                        report(86, "已注释 MissionScripting.lua 的 sanitizeModule('io')（备份 .awcsmk.bak）");
                    }
                    else
                    {
                        report(86, "MissionScripting.lua 的 io 已放开，无需修改");
                    }
                }
            }
            else
            {
                report(86, "⚠ 没找到 DCS 安装目录：杰哥 mod 需要手动注释 MissionScripting.lua 的 sanitizeModule('io')");
            }

            report(87, "杰哥 mod 已安装到 " + destMod);
            return true;
        }
        catch (Exception ex)
        {
            report(87, "✗ 杰哥 mod 安装失败：" + ex.Message);
            return false;
        }
    }

    // =========================================================================
    // 快捷方式 / 卸载入口 / 安装记录
    // =========================================================================

    private static void CreateShortcuts(string installDir, bool desktop, Action<int, string> report)
    {
        string exe = Path.Combine(installDir, AppExeName);

        if (desktop)
        {
            CreateShortcut(Path.Combine(Paths.DesktopDirectory(), "AWCSMARK.lnk"),
                           exe, installDir, "AWCSMARK 预警机标记");
        }

        string startMenu = Path.Combine(Paths.StartMenuPrograms(), StartMenuFolder);
        Directory.CreateDirectory(startMenu);
        CreateShortcut(Path.Combine(startMenu, "AWCSMARK.lnk"), exe, installDir, "AWCSMARK 预警机标记");

        string uninstaller = Path.Combine(installDir, "卸载.ps1");
        WriteUninstallScript(uninstaller);
        CreateShortcut(Path.Combine(startMenu, "卸载 AWCSMARK.lnk"),
                       @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
                       installDir, "卸载 AWCSMARK",
                       arguments: "-NoProfile -ExecutionPolicy Bypass -File \"" + uninstaller + "\"");

        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey);
            key.SetValue("DisplayName", DisplayName);
            key.SetValue("DisplayVersion", DisplayVersion);
            key.SetValue("Publisher", "AWCSMARK");
            key.SetValue("InstallLocation", installDir);
            key.SetValue("DisplayIcon", exe);
            key.SetValue("UninstallString",
                "powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"" + uninstaller + "\"");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            report(89, "⚠ 写卸载注册表失败：" + ex.Message);
        }
    }

    private static void CreateShortcut(string lnkPath, string target, string workDir, string description,
                                       string arguments = "")
    {
        try
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic lnk = shell.CreateShortcut(lnkPath);
            lnk.TargetPath = target;
            lnk.WorkingDirectory = workDir;
            lnk.Description = description;
            lnk.IconLocation = target + ",0";
            if (!string.IsNullOrEmpty(arguments)) lnk.Arguments = arguments;
            lnk.Save();
        }
        catch (Exception)
        {
            // 快捷方式失败不影响安装
        }
    }

    private static void WriteUninstallScript(string path)
    {
        const string script = """
$ErrorActionPreference = 'SilentlyContinue'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$answer = Read-Host "确定卸载 AWCSMARK 吗？(y/N)"
if ($answer -ne 'y' -and $answer -ne 'Y') { Write-Host '已取消'; exit }

Get-Process -Name 'AWCSMARK' | Stop-Process -Force
Remove-Item -LiteralPath (Join-Path $dir 'AWCSMARK.exe') -Force
Remove-Item -LiteralPath (Join-Path $dir '说明') -Recurse -Force
Remove-Item -LiteralPath (Join-Path $dir '安装信息.txt') -Force
Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Desktop')) 'AWCSMARK.lnk') -Force
Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Programs')) 'AWCSMARK') -Recurse -Force
Remove-Item -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AWCSMARK' -Recurse -Force
Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force
Write-Host 'AWCSMARK 已卸载（DCS 里的 lua 脚本没有删除，需要的话手动清理）'
Start-Sleep -Seconds 2
""";
        File.WriteAllText(path, script, new UTF8Encoding(true));
    }

    private static void WriteInstallManifest(InstallOptions options, string savedGames,
                                             bool hookDone, bool jesterDone)
    {
        var sb = new StringBuilder();
        sb.AppendLine("AWCSMARK " + DisplayVersion + " 安装记录");
        sb.AppendLine("安装时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("安装目录：" + options.InstallDir);
        sb.AppendLine("保存的游戏：" + (savedGames ?? "(未找到)"));
        sb.AppendLine("DCS 钩子脚本：" + (options.InstallHookScripts ? (hookDone ? "已写入" : "失败") : "未选择"));
        sb.AppendLine("杰哥 mod：" + (options.InstallJesterMod ? (jesterDone ? "已安装" : "失败") : "未选择"));
        sb.AppendLine();
        sb.AppendLine("启动：" + Path.Combine(options.InstallDir, AppExeName));
        sb.AppendLine("卸载：运行安装目录下的 卸载.ps1，或开始菜单里的“卸载 AWCSMARK”");
        try
        {
            File.WriteAllText(Path.Combine(options.InstallDir, "安装信息.txt"), sb.ToString(),
                              new UTF8Encoding(true));
        }
        catch (Exception)
        {
            // 忽略
        }
    }

    // =========================================================================
    // payload 解包 / 目录复制
    // =========================================================================

    private static void ExtractPayload(string destination)
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        string resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
        if (resource == null)
            throw new InvalidOperationException("安装包损坏：缺少 payload.zip");

        using Stream stream = assembly.GetManifestResourceStream(resource);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            // 目录项（名字为空）跳过：Compress-Archive 会用反斜杠结尾，不能只判断 '/'
            if (string.IsNullOrEmpty(entry.Name)) continue;

            string relative = entry.FullName.Replace('\\', '/');
            string target = Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)), overwrite: true);
    }
}

