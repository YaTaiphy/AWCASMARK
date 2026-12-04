using System.Globalization;
using System.Text;

namespace AWCSMARK.Dcs;

/// <summary>钩子日志的一条记录（对应 Python protocol.py 的三个 dataclass 基类）。</summary>
public abstract class HookRecord
{
    /// <summary>epoch 秒（写入端时间）。</summary>
    public long Ts { get; set; }
}

/// <summary>一条来自游戏内文字回调的消息。</summary>
public sealed class DcsMessage : HookRecord
{
    /// <summary>trigger / radio / command / chat。</summary>
    public string Kind { get; set; } = Protocol.KindTrigger;

    /// <summary>原始文本（已反转义，保留换行）。</summary>
    public string Text { get; set; } = "";
}

/// <summary>钩子存活信号。</summary>
public sealed class Heartbeat : HookRecord
{
}

/// <summary>日志被写入端主动截断。</summary>
public sealed class Rotation : HookRecord
{
}

/// <summary>实时 FOV 采样（Hook 侧 DCS.getCurrentFOV，单位度、水平视场）。</summary>
public sealed class FovSample : HookRecord
{
    /// <summary>水平视场（度）。</summary>
    public double Fov { get; set; }
}

/// <summary>钩子日志的行协议（对应 Python protocol.py）。</summary>
public static class Protocol
{
    public const string KindTrigger = "trigger";
    public const string KindRadio = "radio";
    public const string KindCommand = "command";
    public const string KindChat = "chat";

    /// <summary>与 Lua 写入端保持一致的转义（供测试与工具使用）。</summary>
    public static string Escape(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text
            .Replace("\\", "\\\\")
            .Replace("\n", "\\n")
            .Replace("\t", "\\t");
    }

    /// <summary>反转义；遇到未知转义保持原样，不丢字符。</summary>
    public static string Unescape(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('\\')) return text ?? "";

        var outBuilder = new StringBuilder(text.Length);
        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            char ch = text[i];
            if (ch == '\\' && i + 1 < n)
            {
                char next = text[i + 1];
                outBuilder.Append(next switch
                {
                    'n' => '\n',
                    't' => '\t',
                    '\\' => '\\',
                    _ => next,
                });
                i += 2;
            }
            else
            {
                outBuilder.Append(ch);
                i += 1;
            }
        }
        return outBuilder.ToString();
    }

    /// <summary>
    /// 解析一行；无法识别的行返回 null（忽略，不影响其它消息）。
    /// </summary>
    public static HookRecord ParseLine(string line)
    {
        if (line == null) return null;

        // Python: line.rstrip("\r\n")
        line = line.TrimEnd('\r', '\n');
        if (line.Length == 0) return null;

        string[] parts = line.Split('\t');
        string tag = parts[0];

        if (tag == "M" && parts.Length >= 4)
        {
            long? ts = ToInt(parts[1]);
            if (ts == null) return null;

            string kind = parts[2].Trim();
            if (kind.Length == 0) kind = KindTrigger;

            // 文本里若有未转义的制表符，后面几段会被拆开，这里拼回去
            string rawText = string.Join("\t", parts, 3, parts.Length - 3);
            return new DcsMessage { Ts = ts.Value, Kind = kind, Text = Unescape(rawText) };
        }

        if (tag == "H" && parts.Length >= 2)
        {
            long? ts = ToInt(parts[1]);
            if (ts == null) return null;
            return new Heartbeat { Ts = ts.Value };
        }

        if (tag == "R") return new Rotation();

        // F <epoch> <fov>
        if (tag == "F" && parts.Length >= 3)
        {
            long? ts = ToInt(parts[1]);
            if (ts == null) return null;
            if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double fov))
                return null;
            if (double.IsNaN(fov) || double.IsInfinity(fov)) return null;
            return new FovSample { Ts = ts.Value, Fov = fov };
        }

        return null;
    }

    /// <summary>对应 Python 的 int(float(value))；失败返回 null。</summary>
    private static long? ToInt(string value)
    {
        if (value == null) return null;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            return null;
        if (double.IsNaN(parsed) || double.IsInfinity(parsed)) return null;

        double truncated = Math.Truncate(parsed);
        if (truncated > long.MaxValue || truncated < long.MinValue) return null;
        return (long)truncated;
    }
}
