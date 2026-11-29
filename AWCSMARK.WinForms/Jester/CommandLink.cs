using System.Security;
using System.Text;
using AWCSMARK.Core;
using IOPath = System.IO.Path;

namespace AWCSMARK.Jester;

/// <summary>
/// 命令文件写端（单实例，对应 Python 版 jester/link.py 的 CommandLink）。
/// 写入用“临时文件 + 原子替换”，避免 Jester mod 读到半行。
/// </summary>
public sealed class CommandLink
{
    /// <summary>UTF-8 无 BOM，与 Python 的 Path.write_text(encoding="utf-8") 一致。</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _sync = new();
    private int _seq;

    /// <param name="path">命令文件路径；为空时用 <see cref="JesterPaths.DefaultCmdPath"/>。</param>
    public CommandLink(string path = null)
    {
        Path = string.IsNullOrEmpty(path) ? JesterPaths.DefaultCmdPath() : path;
    }

    /// <summary>命令文件完整路径（cmd.txt）。</summary>
    public string Path { get; }

    /// <summary>已发送的指令序号（单调递增）。</summary>
    public int Seq
    {
        get { lock (_sync) return _seq; }
    }

    /// <summary>目录存在（mod 已安装）才认为通道可用。对应 available。</summary>
    public bool Available()
    {
        try
        {
            return Directory.Exists(DirectoryOf(Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// 写一条指令；返回 (是否成功, 原始行)。对应 send。
    /// 原子性：先写 <c>cmd.txt.tmp</c>，再 <c>File.Move(tmp, path, overwrite: true)</c>
    /// （Windows 上走 MoveFileEx 的替换语义，mod 只会看到旧的完整文件或新的完整文件）。
    /// </summary>
    public (bool Ok, string Line) Send(string cmd, IDictionary<string, string> p = null)
    {
        lock (_sync)
        {
            _seq += 1;
            int seq = _seq;
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();   // int(time.time() * 1000)
            string line = JesterCommand.Format(seq, nowMs, cmd, p);

            try
            {
                Directory.CreateDirectory(DirectoryOf(Path));

                // 临时文件与目标同目录，保证 os.replace / MoveFileEx 是同一卷上的原子改名。
                string tmp = Path + ".tmp";
                File.WriteAllText(tmp, line + "\n", Utf8NoBom);
                File.Move(tmp, Path, overwrite: true);

                Log.Info($"Jester 指令 #{seq}: {line}");
                return (true, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or NotSupportedException or ArgumentException or SecurityException)
            {
                Log.Warn($"写入 Jester 指令失败（{Path}）: {ex.Message}");
                return (false, line);
            }
        }
    }

    /// <summary>命令文件所在目录；路径没有目录部分时按 Python 的 Path(".") 处理。</summary>
    private static string DirectoryOf(string path)
    {
        string dir = IOPath.GetDirectoryName(path);
        return string.IsNullOrEmpty(dir) ? "." : dir;
    }
}
