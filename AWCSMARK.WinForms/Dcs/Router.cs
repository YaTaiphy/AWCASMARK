using System.Text;
using AWCSMARK.Core;

namespace AWCSMARK.Dcs;

/// <summary>路由/写入所需的本机与配置信息（每次消息到达时由主窗口填充）。</summary>
public sealed class RouteContext
{
    public CallSign CallSign { get; set; }

    /// <summary>"auto" / "km" / "nm"。</summary>
    public string MetricUnit { get; set; } = "auto";

    public double PlaneX { get; set; }
    public double PlaneZ { get; set; }
    public double BullseyeX { get; set; }
    public double BullseyeZ { get; set; }

    public IDictionary<int, EnemyContact> MessageDic { get; set; } = new Dictionary<int, EnemyContact>();
    public IDictionary<int, BullseyeContact> BullseyeDic { get; set; } = new Dictionary<int, BullseyeContact>();

    /// <summary>"hook" / "ocr"。</summary>
    public string Source { get; set; } = "hook";

    public long Now { get; set; }

    /// <summary>auto / sps / awacs / awacs_en / bsc。</summary>
    public string Format { get; set; } = Constants.FormatAuto;
}

/// <summary>按文本特征分流（不依赖 server_mode 配置），对应 Python router.py。</summary>
public static class Router
{
    // 玩家自己发出的请求（"玩家: Overlord1-1, 128, 请求战场信息"），不能当敌情
    private static readonly string[] PlayerPrefixes = { "玩家", "player" };

    // 路由结果，便于日志与测试（与消息格式取值一致）
    public const string ModeSps = Constants.FormatSps;
    public const string ModeAwacs = Constants.FormatAwacs;
    public const string ModeAwacsEn = Constants.FormatAwacsEn;
    public const string ModeBsc = Constants.FormatBsc;
    public const string ModeIgnored = "ignored";

    /// <summary>把一条消息写进 ctx 的字典，返回使用的模式名。</summary>
    public static string Route(DcsMessage msg, RouteContext ctx)
    {
        if (msg == null || ctx == null) return ModeIgnored;

        if (IsPlayerEcho(msg.Text)) return ModeIgnored;

        List<string> lines = SplitLines(msg.Text);
        if (lines.Count == 0) return ModeIgnored;

        long now = ctx.Now != 0 ? ctx.Now : DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // 用户显式指定格式时优先，不再自动判断
        string fmt = string.IsNullOrEmpty(ctx.Format) ? Constants.FormatAuto : ctx.Format.ToLowerInvariant();
        if (fmt != Constants.FormatAuto) return RouteForced(ctx, lines, now, fmt);

        // 面板类：只可能出现在触发器文字里
        if (msg.Kind == Protocol.KindTrigger && LooksLikeSpsPanel(lines))
        {
            int count = Pipeline.ApplySps(lines, ctx.MetricUnit, ctx.PlaneX, ctx.PlaneZ,
                ctx.MessageDic, ctx.Source, now);
            return count > 0 ? ModeSps : ModeIgnored;
        }

        // BRA / 牛眼：正常走无线电；部分服务器用 outText 播报，所以触发器也认
        if (LooksLikeAwacs(lines))
        {
            bool english = lines.Any(line => line.ToLowerInvariant().Contains(" for "));
            if (english)
            {
                int count = Pipeline.ApplyAwacsEn(lines, ctx.CallSign, ctx.MetricUnit,
                    ctx.PlaneX, ctx.PlaneZ, ctx.BullseyeX, ctx.BullseyeZ,
                    ctx.MessageDic, ctx.BullseyeDic, ctx.Source, now);
                return count > 0 ? ModeAwacsEn : ModeIgnored;
            }

            int countZh = Pipeline.ApplyAwacs(lines, ctx.CallSign, ctx.MetricUnit,
                ctx.PlaneX, ctx.PlaneZ, ctx.BullseyeX, ctx.BullseyeZ,
                ctx.MessageDic, ctx.BullseyeDic, ctx.Source, now);
            return countZh > 0 ? ModeAwacs : ModeIgnored;
        }

        // 其余（公告、ATC、无线电菜单、聊天）一律忽略
        return ModeIgnored;
    }

    /// <summary>用户显式指定了格式：只走对应解析器，不做特征判断。</summary>
    private static string RouteForced(RouteContext ctx, IReadOnlyList<string> lines, long now, string fmt)
    {
        if (fmt == Constants.FormatSps)
        {
            int count = Pipeline.ApplySps(lines, ctx.MetricUnit, ctx.PlaneX, ctx.PlaneZ,
                ctx.MessageDic, ctx.Source, now);
            return count > 0 ? ModeSps : ModeIgnored;
        }

        if (fmt == Constants.FormatBsc)
        {
            int count = Pipeline.ApplyBsc(lines, ctx.MetricUnit, ctx.PlaneX, ctx.PlaneZ,
                ctx.MessageDic, ctx.Source, now);
            return count > 0 ? ModeBsc : ModeIgnored;
        }

        if (fmt == Constants.FormatAwacsEn)
        {
            int count = Pipeline.ApplyAwacsEn(lines, ctx.CallSign, ctx.MetricUnit,
                ctx.PlaneX, ctx.PlaneZ, ctx.BullseyeX, ctx.BullseyeZ,
                ctx.MessageDic, ctx.BullseyeDic, ctx.Source, now);
            return count > 0 ? ModeAwacsEn : ModeIgnored;
        }

        if (fmt == Constants.FormatAwacs)
        {
            int count = Pipeline.ApplyAwacs(lines, ctx.CallSign, ctx.MetricUnit,
                ctx.PlaneX, ctx.PlaneZ, ctx.BullseyeX, ctx.BullseyeZ,
                ctx.MessageDic, ctx.BullseyeDic, ctx.Source, now);
            return count > 0 ? ModeAwacs : ModeIgnored;
        }

        return ModeIgnored;
    }

    /// <summary>对应 Python 的 `[line.strip() for line in text.splitlines() if line.strip()]`。</summary>
    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;

        var current = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                FlushLine(current, lines);
            }
            else if (ch == '\n' || ch == '\v' || ch == '\f' || ch == '\u0085'
                     || ch == '\u001c' || ch == '\u001d' || ch == '\u001e'
                     || ch == '\u2028' || ch == '\u2029')
            {
                FlushLine(current, lines);
            }
            else
            {
                current.Append(ch);
            }
        }
        FlushLine(current, lines);
        return lines;
    }

    private static void FlushLine(StringBuilder current, List<string> lines)
    {
        string line = current.ToString().Trim();
        if (line.Length > 0) lines.Add(line);
        current.Clear();
    }

    private static bool IsPlayerEcho(string text)
    {
        string stripped = (text ?? "").TrimStart().ToLowerInvariant();
        foreach (string prefix in PlayerPrefixes)
        {
            if (stripped.StartsWith(prefix, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static bool LooksLikeSpsPanel(IReadOnlyList<string> lines)
    {
        string head = string.Join("\n", lines.Take(4)).ToUpperInvariant();
        if (head.Contains("TYPE") && head.Contains("BRG")) return true;

        // 没有表头时的兜底：多行带 NM/ft 距离高度 + 接敌状态词
        var hits = new List<string>();
        foreach (string line in lines)
        {
            string lower = line.ToLowerInvariant();
            if ((lower.Contains("nm") || lower.Contains("km"))
                && (lower.Contains("ft") || lower.Contains("m ")))
            {
                hits.Add(line);
            }
        }
        if (hits.Count < 2) return false;

        return lines.Any(line =>
        {
            string lower = line.ToLowerInvariant();
            return lower.Contains("hot") || lower.Contains("cold") || lower.Contains("flank");
        });
    }

    private static bool LooksLikeAwacs(IReadOnlyList<string> lines)
    {
        if (lines.Any(line => line.Contains("方位") && line.Contains("距离"))) return true;

        string lower = string.Join("\n", lines).ToLowerInvariant();
        return lower.Contains(" for ") && lower.Contains("altitude");
    }
}
