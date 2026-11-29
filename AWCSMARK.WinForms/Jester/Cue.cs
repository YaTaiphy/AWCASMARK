using System.Globalization;
using System.Numerics;
using System.Text;
using AWCSMARK.Core;

namespace AWCSMARK.Jester;

/// <summary>
/// 一条可以发给 Jester 的指向指令（对应 Python 版 jester/cue.py 的 Cue）。
/// 坐标约定：x 北、z 东、高度米；az 相对机头，右为正。
/// </summary>
public sealed class Cue
{
    /// <summary>雷达游标方位极限（度）。对应 MAX_AZ_DEG。</summary>
    public const double MaxAzDeg = 60.0;

    /// <summary>天线俯仰极限（度）。对应 MAX_EL_DEG。</summary>
    public const double MaxElDeg = 60.0;

    /// <summary>高度未知时的默认值（米）。对应 DEFAULT_ALT_M。</summary>
    public const double DefaultAltM = 0.0;

    public double AzDeg;        // 相对机头方位（度），右为正
    public double RangeNm;      // 距离（海里）
    public double DaltFt;       // 相对本机的高度差（英尺）
    public int? TargetKey;      // 敌情记录的键（对应 message_dic 的 _key）
    public string Label = "";

    /// <summary>方位在 ±60° 内且距离有效才算可指向。对应 reachable。</summary>
    public bool Reachable => Math.Abs(AzDeg) <= MaxAzDeg && RangeNm > 0.1;

    /// <summary>不可指向的原因；可指向时返回空串。对应 unreachable_reason。</summary>
    public string UnreachableReason()
    {
        if (RangeNm <= 0.1)
            return "目标距离无效";
        if (Math.Abs(AzDeg) > MaxAzDeg)
            return $"方位 {PyNum.Signed(AzDeg, 0)}° 超出雷达 ±60°";
        return "";
    }

    /// <summary>界面/日志用的可读描述，如 “F-14 · 45°右 · 5.3NM · +17719ft”。对应 describe。</summary>
    public string Describe()
    {
        string side = AzDeg >= 0 ? "右" : "左";
        string label = string.IsNullOrEmpty(Label) ? "目标" : Label;
        return $"{label} · {PyNum.Fixed(Math.Abs(AzDeg), 0)}°{side} · " +
               $"{PyNum.Fixed(RangeNm, 1)}NM · {PyNum.Signed(DaltFt, 0)}ft";
    }
}

/// <summary>由本机状态 + 一条敌情记录构造 Cue（对应 cue.py 的 build_cue 等函数）。</summary>
public static class CueBuilder
{
    /// <summary>把角度折到 (-180, 180]。对应 wrap180。</summary>
    public static double Wrap180(double degrees)
    {
        // Python 的 % 对负数返回非负余数，C# 的 % 会保留符号，所以先补正再折。
        double value = (degrees + 180.0) % 360.0;
        if (value < 0) value += 360.0;
        value -= 180.0;
        return value == -180.0 ? 180.0 : value;
    }

    /// <summary>把敌情高度换算成米：data_metric=nm 时原始值是英尺。对应 contact_alt_m。</summary>
    public static double ContactAltM(EnemyContact c)
    {
        if (c == null) throw new ArgumentNullException(nameof(c));

        string metric = string.IsNullOrEmpty(c.DataMetric) ? "km" : c.DataMetric;
        double alt = c.EnemyAltitude;
        if (string.Equals(metric, "nm", StringComparison.Ordinal))
            return alt * 0.3048;    // 英尺 → 米
        return alt;                 // 米
    }

    /// <summary>本机高度：优先用 UDP 的 Height（LatLongAlt.Alt），其次 Y。对应 own_alt_m。</summary>
    public static double OwnAltM(OwnShipData p)
    {
        if (p == null) throw new ArgumentNullException(nameof(p));

        if (p.Height != 0) return p.Height;
        if (p.Y != 0) return p.Y;
        return Cue.DefaultAltM;
    }

    /// <summary>由本机状态与一条敌情记录算出指向参数。对应 build_cue。</summary>
    public static Cue BuildCue(OwnShipData plane, EnemyContact contact, string label = "")
    {
        if (plane == null) throw new ArgumentNullException(nameof(plane));
        if (contact == null) throw new ArgumentNullException(nameof(contact));

        double dx = contact.X - plane.X;
        double dz = contact.Z - plane.Z;
        double rangeM = double.Hypot(dx, dz);                               // math.hypot
        double bearing = (Math.Atan2(dz, dx) * (180.0 / Math.PI) + 360.0) % 360.0;
        double az = Wrap180(bearing - plane.Heading);
        double daltFt = (ContactAltM(contact) - OwnAltM(plane)) * Constants.MToFt;

        return new Cue
        {
            AzDeg = az,
            RangeNm = rangeM / Constants.NmToM,
            DaltFt = daltFt,
            TargetKey = contact.Key,
            Label = label ?? "",
        };
    }

    /// <summary>命令参数（az/range/dalt），格式化与 Python 一致。对应 cue_command_params。</summary>
    public static Dictionary<string, string> CommandParams(Cue cue)
    {
        if (cue == null) throw new ArgumentNullException(nameof(cue));

        // 插入顺序即协议顺序：az;range;dalt（Dictionary 在无删除时按插入顺序枚举）。
        return new Dictionary<string, string>
        {
            ["az"] = PyNum.Fixed(cue.AzDeg, 1),
            ["range"] = PyNum.Fixed(cue.RangeNm, 1),
            ["dalt"] = PyNum.Fixed(cue.DaltFt, 0),
        };
    }
}

/// <summary>
/// 命令文本协议：<c>&lt;seq&gt;|&lt;epoch_ms&gt;|&lt;CMD&gt;[|k=v;k=v]</c>。
/// 对应 cue.py 的 format_command / parse_command。
/// </summary>
public static class JesterCommand
{
    /// <summary>拼一行命令。params 为空时不追加第 4 段。</summary>
    public static string Format(int seq, long nowMs, string cmd, IDictionary<string, string> p = null)
    {
        var sb = new StringBuilder();
        sb.Append(seq.ToString(CultureInfo.InvariantCulture))
          .Append('|')
          .Append(nowMs.ToString(CultureInfo.InvariantCulture))
          .Append('|')
          .Append(cmd ?? "");

        if (p != null && p.Count > 0)
        {
            sb.Append('|');
            bool first = true;
            foreach (KeyValuePair<string, string> kv in p)
            {
                if (!first) sb.Append(';');
                sb.Append(kv.Key).Append('=').Append(kv.Value);
                first = false;
            }
        }

        return sb.ToString();
    }

    /// <summary>解析一行；返回 (seq, epoch_ms, cmd, params) 或 null。对应 parse_command。</summary>
    public static (int Seq, long NowMs, string Cmd, Dictionary<string, string> Params)? Parse(string line)
    {
        string text = (line ?? "").Trim();
        if (text.Length == 0 || text[0] == '#')
            return null;

        string[] parts = text.Split('|');
        if (parts.Length < 3)
            return null;

        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seq))
            return null;
        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long nowMs))
            return null;

        string cmd = parts[2].Trim().ToUpperInvariant();

        var parameters = new Dictionary<string, string>();
        if (parts.Length >= 4)
        {
            foreach (string item in parts[3].Split(';'))
            {
                int eq = item.IndexOf('=');
                if (eq < 0) continue;
                string key = item.Substring(0, eq).Trim();
                string value = item.Substring(eq + 1).Trim();
                parameters[key] = value;
            }
        }

        return (seq, nowMs, cmd, parameters);
    }
}

/// <summary>
/// Python format() 风格的定点数字格式化（round-half-even，按二进制真值正确舍入）。
/// 用于命令里的 az/range/dalt，保证与 Python 的 f"{x:.1f}" / f"{x:+.0f}" 逐字一致。
/// </summary>
internal static class PyNum
{
    /// <summary>等价于 Python 的 f"{value:.{decimals}f}"。</summary>
    public static string Fixed(double value, int decimals)
    {
        if (double.IsNaN(value)) return "nan";
        if (double.IsPositiveInfinity(value)) return "inf";
        if (double.IsNegativeInfinity(value)) return "-inf";
        if (decimals < 0) decimals = 0;

        bool negative = BitConverter.DoubleToInt64Bits(value) < 0;   // 保留 -0.0 的符号
        double abs = Math.Abs(value);

        // 精确分解 |value| = mantissa * 2^exp2（mantissa、exp2 都是整数）
        long bits = BitConverter.DoubleToInt64Bits(abs);
        int rawExp = (int)((bits >> 52) & 0x7FF);
        long rawMant = bits & 0xFFFFFFFFFFFFFL;
        BigInteger mantissa;
        int exp2;
        if (rawExp == 0)
        {
            mantissa = rawMant;                 // 次正规数
            exp2 = -1074;
        }
        else
        {
            mantissa = rawMant | (1L << 52);    // 补上隐含位
            exp2 = rawExp - 1075;
        }

        // n = round_half_even(|value| * 10^decimals)，全程整数运算，无二次舍入误差
        BigInteger numerator = mantissa * BigInteger.Pow(10, decimals);
        BigInteger denominator = BigInteger.One;
        if (exp2 >= 0) numerator <<= exp2;
        else denominator <<= -exp2;

        BigInteger n;
        if (denominator.IsOne)
        {
            n = numerator;
        }
        else
        {
            n = BigInteger.DivRem(numerator, denominator, out BigInteger rem);
            int cmp = (rem << 1).CompareTo(denominator);        // 余数 vs 半个单位
            if (cmp > 0 || (cmp == 0 && !n.IsEven))
                n += 1;                                          // 逢半取偶
        }

        string digits = n.ToString(CultureInfo.InvariantCulture).PadLeft(decimals + 1, '0');
        string integerPart = digits.Substring(0, digits.Length - decimals);
        string fractionPart = decimals > 0 ? "." + digits.Substring(digits.Length - decimals) : "";

        return (negative ? "-" : "") + integerPart + fractionPart;
    }

    /// <summary>等价于 Python 的 f"{value:+.{decimals}f}"（正数带 +，零也是 +0）。</summary>
    public static string Signed(double value, int decimals)
    {
        string text = Fixed(value, decimals);
        return text.StartsWith("-", StringComparison.Ordinal) ? text : "+" + text;
    }
}
