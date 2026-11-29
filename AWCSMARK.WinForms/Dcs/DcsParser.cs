using System.Globalization;
using System.Text.RegularExpressions;
using AWCSMARK.Core;

namespace AWCSMARK.Dcs;

/// <summary>传统预警机 BRA 通报的解析结果（字段与 Python dict 一一对应）。</summary>
public sealed class BraItem
{
    public int EnemyAltitude { get; set; }
    public int EnemyHeading { get; set; }
    public double X { get; set; }
    public double Z { get; set; }
    public int Condition { get; set; }
    public int Bearing { get; set; }
    public double Distance { get; set; }
}

/// <summary>牛眼通报的解析结果（字段与 Python dict 一一对应）。</summary>
public sealed class BullseyeItem
{
    public int BullsEnemyAltitude { get; set; }
    public double X { get; set; }
    public double Z { get; set; }
    public int EnemyHeading { get; set; } = -1;
    public int Condition { get; set; }
}

/// <summary>SPS 面板一行的解析结果；额外带单位供上层换算。</summary>
public sealed class SpsItem
{
    public string Callsign { get; set; } = "";
    public int Bearing { get; set; }
    public double Distance { get; set; }
    public double Height { get; set; }
    public double Speed { get; set; }        // 已换算成马赫
    public int Heading { get; set; }
    public string DistanceUnit { get; set; } = "nm";
    public string HeightUnit { get; set; } = "ft";
}

/// <summary>BSC 面板一行的解析结果（字段与 Python dict 一一对应）。</summary>
public sealed class BscItem
{
    public string Callsign { get; set; } = "";
    public int Bearing { get; set; }
    public double Distance { get; set; }
    public double Height { get; set; }
    public int Heading { get; set; }
    public int Condition { get; set; } = Constants.ConditionUnknown;
}

/// <summary>通报文本解析（对应 Python parser.py）。</summary>
public static class DcsParser
{
    // ---- 正则 ----
    private static readonly Regex CallSignStrip = new(@"[^0-9a-z]", RegexOptions.Compiled);
    private static readonly Regex BrgFor = new(@"(\d{1,3})\s*for\s*(\d{1,3}(?:\.\d+)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AltitudeRe = new(@"altitude\s+([\d,]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DigitsRe = new(@"\d+", RegexOptions.Compiled);
    private static readonly Regex DigitDotRe = new(@"[\d.]+", RegexOptions.Compiled);

    // 对应 Python _RE_SPS_ROW（命名组一一对应）
    private static readonly Regex SpsRow = new(
        @"^(?<type>.+?)\s+" +
        @"(?<bearing>\d{1,3})\s+" +
        @"(?<distance>\d[\d.,]*)\s*(?<dist_unit>nm|km)\s+" +
        @"(?<height>[\d.,]+)\s*(?<height_unit>feet|ft|m)\s+" +
        @"(?<speed>[\d.,]+)\s*(?<speed_unit>knts|kts|kt|km/?h)\s+" +
        @"(?<heading>\d{1,3})\s+" +
        @"(?<condition>hot|cold|flank|beam)(?:\s+\w+)*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HotWord = new(@"\bhot\b", RegexOptions.Compiled);
    private static readonly Regex ColdWord = new(@"\bcold\b", RegexOptions.Compiled);
    private static readonly Regex FlankWord = new(@"\b(flanking|flank|beam)\b", RegexOptions.Compiled);

    private static readonly string[] NeedWords = { "方", "位置", "距", "离", "高", "度" };

    // =========================================================================
    // 数值提取
    // =========================================================================

    /// <summary>提取字符串中第一段连续数字（没有则返回空串）。</summary>
    private static string FirstNumber(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        Match match = DigitsRe.Match(text);
        return match.Success ? match.Value : "";
    }

    /// <summary>提取第一个整数；取不到时返回 default。</summary>
    private static int FirstInt(string text, int @default = 0)
    {
        string value = FirstNumber(text);
        if (value.Length == 0) return @default;
        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
            return @default;
        return (int)Math.Clamp(parsed, int.MinValue, int.MaxValue);
    }

    // =========================================================================
    // 单位转换
    // =========================================================================

    /// <summary>将 OCR 读出的距离转换为米。</summary>
    public static double ConvertDistance(double value, string metricUnit)
    {
        return metricUnit == "nm" ? value * Constants.NmToM : value * Constants.KmToM;
    }

    /// <summary>
    /// 将高度值转换为显示用的千单位 (千英尺或千米)。
    /// dataMetric: 原始数据单位 ("nm" = 英尺, "km" = 米)；
    /// displayMetric: 显示单位 ("nm" = 千英尺, "km" = 千米)。
    /// </summary>
    public static double ConvertAltitude(double value, string dataMetric, string displayMetric)
    {
        double valueKm = value / 1000.0;   // 原始值 → 千米
        if (displayMetric == "nm")
        {
            // 要求显示为千英尺
            if (dataMetric == "nm") return valueKm;              // 已是千英尺（原始值英尺/1000）
            return valueKm * Constants.MToFt;                    // 米 → 千英尺
        }

        // 要求显示为千米
        if (dataMetric == "nm") return valueKm / Constants.MToFt; // 千英尺 → 千米
        return valueKm;                                          // 米 → 千米
    }

    // =========================================================================
    // 对接状态判定
    // =========================================================================

    /// <summary>从文本片段解析对接状态: 迎头→1, 追击→-1, 侧对→0, 未知→-2。</summary>
    private static int ParseCondition(string text)
    {
        if (text == null) return Constants.ConditionUnknown;
        if (text.Contains('头') || text.Contains('迎')) return Constants.ConditionHot;
        if (text.Contains('追') || text.Contains('尾')) return Constants.ConditionCold;
        if (text.Contains('侧') || text.Contains('对')) return Constants.ConditionFlank;
        return Constants.ConditionUnknown;
    }

    /// <summary>解析英文接敌状态: hot→1, flanking/flank→0, cold→-1, 未知→-2。</summary>
    private static int ParseConditionEn(string text)
    {
        string lower = (text ?? "").ToLowerInvariant();
        if (HotWord.IsMatch(lower)) return Constants.ConditionHot;
        if (ColdWord.IsMatch(lower)) return Constants.ConditionCold;
        if (FlankWord.IsMatch(lower)) return Constants.ConditionFlank;
        return Constants.ConditionUnknown;
    }

    /// <summary>根据方位角和对接状态推算敌机航向。</summary>
    private static int HeadingFromCondition(int bearing, int condition)
    {
        if (condition == Constants.ConditionHot) return (bearing + 180) % 360;
        if (condition == Constants.ConditionCold) return bearing;
        if (condition == Constants.ConditionFlank) return (bearing + 90) % 360;
        return -1;
    }

    // =========================================================================
    // 呼号匹配
    // =========================================================================

    /// <summary>归一化呼号：小写并去掉空格、连字符等分隔符。</summary>
    private static string NormCallsign(string text)
    {
        return CallSignStrip.Replace((text ?? "").ToLowerInvariant(), "");
    }

    /// <summary>判断通报的接收方是不是自己。</summary>
    private static bool MatchCallsign(string receiverField, CallSign callSign)
    {
        string field = receiverField ?? "";
        int colon = field.LastIndexOf(':');
        string receiver = colon >= 0 ? field.Substring(colon + 1) : field;

        string got = NormCallsign(receiver);
        if (got.Length == 0) return false;

        string text = callSign?.Text ?? "";
        string num = callSign?.Num ?? "";
        string want = NormCallsign(text + num);
        if (want.Length == 0) return false;

        if (got == want) return true;

        // 英文呼号前面可能还带着别的词（如 "108th Uzi 1-1"），允许后缀匹配；
        // 纯数字呼号则必须完全相等，避免 "128" 命中 "5128"。
        return text.Length > 0 && got.EndsWith(want, StringComparison.Ordinal);
    }

    /// <summary>英文通报的接收方在第 0 段（第一个逗号之前）。</summary>
    private static bool MatchCallsignEn(string line, CallSign callSign)
    {
        string receiver = line ?? "";
        int comma = receiver.IndexOf(',');
        if (comma >= 0) receiver = receiver.Substring(0, comma);
        return MatchCallsign(receiver, callSign);
    }

    // =========================================================================
    // 通用拆分
    // =========================================================================

    /// <summary>中文标点标准化后按逗号拆分，去掉空段。</summary>
    private static List<string> SplitNormalized(string line)
    {
        string normalized = line
            .Replace("，", ",").Replace("：", ":")
            .Replace(".", ",").Replace("。", ",")
            .Replace("、", ",").Replace(";", ",");

        var parts = new List<string>();
        foreach (string raw in normalized.Split(','))
        {
            string part = raw.Trim();
            if (part.Length > 0) parts.Add(part);
        }
        return parts;
    }

    // =========================================================================
    // 主解析函数
    // =========================================================================

    /// <summary>
    /// 解析传统预警机 BRA 通报 (7 段格式)。
    /// 格式: "预警机(Callsign): 呼号, 接收方, 敌情(BRA), 方位, 距离, 高度, 接敌状态"
    /// </summary>
    public static List<BraItem> ParseAwacsBra(IReadOnlyList<string> lines, CallSign callSign,
        string metricUnit, double planeX, double planeZ)
    {
        var results = new List<BraItem>();
        if (lines == null) return results;

        foreach (string line in lines)
        {
            if (line == null) continue;

            // 标准化标点
            List<string> parts = SplitNormalized(line);

            if (parts.Count != 7 || !(line.Contains('方') || line.Contains('位'))) continue;

            // 呼号匹配
            if (!MatchCallsign(parts[0], callSign)) continue;

            // 接敌状态
            int condition = ParseCondition(parts[parts.Count - 1]);

            // 提取数值 (bearing, distance, altitude)
            int enemyAltitude = FirstInt(parts[parts.Count - 2]);
            int enemyDistanceRaw = FirstInt(parts[parts.Count - 3]);
            int enemyBearing = FirstInt(parts[parts.Count - 4]);

            if (enemyBearing < 0 || enemyBearing >= 360) continue;

            double enemyDistance = ConvertDistance(enemyDistanceRaw, metricUnit);
            int enemyHeading = HeadingFromCondition(enemyBearing, condition);

            var (newX, newZ) = Geo.OffsetCoordinate(planeX, planeZ, enemyDistance, enemyBearing);

            results.Add(new BraItem
            {
                EnemyAltitude = enemyAltitude,
                EnemyHeading = enemyHeading,
                X = newX,
                Z = newZ,
                Condition = condition,
                Bearing = enemyBearing,
                Distance = enemyDistance,
            });
        }
        return results;
    }

    /// <summary>
    /// 解析牛眼通报 (3 段格式)。
    /// 格式: "机型, 方位距离, 高度"
    /// </summary>
    public static List<BullseyeItem> ParseBullseye(IReadOnlyList<string> lines, string metricUnit,
        double bullseyeX, double bullseyeZ)
    {
        var results = new List<BullseyeItem>();
        if (lines == null) return results;

        foreach (string line in lines)
        {
            if (line == null) continue;

            List<string> parts = SplitNormalized(line);

            // 牛眼: 3 段，第一段含 "机" 或 "队"，且有方位/距离/高度关键词
            if (parts.Count != 3) continue;
            if (!(parts[0].Contains('机') || parts[0].Contains('队'))) continue;
            if (!NeedWords.Any(word => line.Contains(word))) continue;

            int altitude = FirstInt(parts[parts.Count - 1]);
            int distanceRaw = FirstInt(parts[parts.Count - 2]);
            int bearing = FirstInt(parts[parts.Count - 3]);

            if (bearing < 0 || bearing >= 360) continue;

            double distance = ConvertDistance(distanceRaw, metricUnit);
            var (newX, newZ) = Geo.OffsetCoordinate(bullseyeX, bullseyeZ, distance, bearing);

            results.Add(new BullseyeItem
            {
                BullsEnemyAltitude = altitude,
                X = newX,
                Z = newZ,
                EnemyHeading = -1,
                Condition = 0,
            });
        }
        return results;
    }

    /// <summary>
    /// 解析 SPS 服务器面板格式。
    /// 格式: "机型 方位 距离NM 高度ft 速度Knts 航向 Hot/Cold/Flank [Right/Left]"
    /// metricUnit: "auto" 每行自带单位；"nm"/"km" 只接受该单位的行。
    /// </summary>
    public static List<SpsItem> ParseSpsPanel(IReadOnlyList<string> lines, string metricUnit = "auto")
    {
        var results = new List<SpsItem>();
        if (lines == null) return results;

        foreach (string rawLine in lines)
        {
            string line = (rawLine ?? "").Trim();
            if (line.Length == 0) continue;

            // 快筛：没有接敌状态的行（表头等）直接跳过
            string lower = line.ToLowerInvariant();
            if (!(lower.Contains("hot") || lower.Contains("cold")
                  || lower.Contains("flank") || lower.Contains("beam"))) continue;

            Match match = SpsRow.Match(line);
            if (!match.Success) continue;

            string distUnit = match.Groups["dist_unit"].Value.ToLowerInvariant();
            string heightUnitRaw = match.Groups["height_unit"].Value.ToLowerInvariant();
            string heightUnit = heightUnitRaw is "ft" or "feet" ? "ft" : "m";

            if (metricUnit == "nm" && distUnit != "nm") continue;
            if (metricUnit == "km" && distUnit != "km") continue;

            try
            {
                int bearing = int.Parse(match.Groups["bearing"].Value, CultureInfo.InvariantCulture);
                double distance = double.Parse(match.Groups["distance"].Value.Replace(",", "."),
                    CultureInfo.InvariantCulture);
                double height = double.Parse(match.Groups["height"].Value.Replace(",", ""),
                    CultureInfo.InvariantCulture);
                int heading = int.Parse(match.Groups["heading"].Value, CultureInfo.InvariantCulture);

                double speed = double.Parse(match.Groups["speed"].Value.Replace(",", ""),
                    CultureInfo.InvariantCulture);
                string speedUnit = match.Groups["speed_unit"].Value.ToLowerInvariant();
                speed *= speedUnit is "knts" or "kts" or "kt"
                    ? Constants.KtsToMach
                    : Constants.KmhToMach;

                string callsign = string.Join(" ", match.Groups["type"].Value
                    .Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
                if (callsign.Length == 0) continue;

                results.Add(new SpsItem
                {
                    Callsign = callsign,
                    Bearing = bearing,
                    Distance = distance,
                    Height = height,
                    Speed = speed,
                    Heading = heading,
                    // 每行自带单位：上层据此换算，不再依赖全局配置
                    DistanceUnit = distUnit,
                    HeightUnit = heightUnit,
                });
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                Log.Warn($"解析 SPS 消息时发生错误: {ex.Message}");
                continue;
            }
        }

        return results;
    }

    /// <summary>
    /// 解析 BSC 服务器面板格式。
    /// 格式: "机型 方位° 距离NM 高度ft 航向 Hot/Cold/Flank"
    /// </summary>
    public static List<BscItem> ParseBscPanel(IReadOnlyList<string> lines, string metricUnit)
    {
        var results = new List<BscItem>();
        if (lines == null) return results;

        string[] conditionFeature = { "hot", "cold", "flank", "beam" };
        bool useKm = metricUnit == "km";
        string distUnitWord = useKm ? "km" : "nm";
        string heightUnitWord = useKm ? "m" : "ft";

        foreach (string rawLine in lines)
        {
            if (string.IsNullOrWhiteSpace(rawLine)) continue;

            string lower = rawLine.ToLowerInvariant();

            // 找接敌状态关键词
            string mark = "";
            foreach (string cond in conditionFeature)
            {
                if (lower.Contains(cond)) { mark = cond; break; }
            }
            if (mark.Length == 0) continue;

            if (!lower.Contains(distUnitWord) && !lower.Contains(heightUnitWord)) continue;

            string[] parts = lower.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            // 查找方位角 (含 ° 或 * 的部分)
            string bearingPart = null;
            foreach (string part in parts)
            {
                if (part.Contains('°') || part.Contains('*')) { bearingPart = part; break; }
            }
            if (bearingPart == null) continue;
            Match bearingMatch = DigitsRe.Match(bearingPart);
            // Python 版此处未取到数字会抛 AttributeError；这里直接跳过该行。
            if (!bearingMatch.Success) continue;
            int bearing = int.Parse(bearingMatch.Value, CultureInfo.InvariantCulture);

            string callsign = parts[0].Length > 0 ? parts[0][0].ToString() : "";

            // 查找条件关键词位置
            int conditionIndex = -1;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Contains(mark)) { conditionIndex = i; break; }
            }
            if (conditionIndex == -1) continue;

            try
            {
                int heading;
                int condition;
                if (parts[conditionIndex].Contains("hot"))
                {
                    heading = (bearing + 180) % 360;
                    condition = Constants.ConditionHot;
                }
                else if (parts[conditionIndex].Contains("cold"))
                {
                    heading = bearing;
                    condition = Constants.ConditionCold;
                }
                else if (parts[conditionIndex].Contains("flank"))
                {
                    heading = (bearing + 90) % 360;
                    condition = Constants.ConditionFlank;
                }
                else
                {
                    // beam（mark 保证四个关键词必居其一）
                    heading = (bearing + 270) % 360;
                    condition = Constants.ConditionFlank;
                }

                string distPart = null;
                string heightPart = null;
                if (useKm)
                {
                    distPart = FindFirst(parts, "km");
                    heightPart = FindFirst(parts, "m");
                    if (distPart == null || heightPart == null) continue;
                }
                else
                {
                    distPart = FindFirst(parts, "nm");
                    heightPart = FindFirst(parts, "ft");
                    if (distPart == null || heightPart == null) continue;
                }

                Match distanceMatch = DigitDotRe.Match(distPart);
                Match heightMatch = DigitDotRe.Match(heightPart);
                // Python 版此处未取到数字会抛 AttributeError（被 except 吞掉）；这里等价的跳过。
                if (!distanceMatch.Success || !heightMatch.Success) continue;

                double distance = double.Parse(distanceMatch.Value, CultureInfo.InvariantCulture);
                double height = double.Parse(heightMatch.Value, CultureInfo.InvariantCulture);

                results.Add(new BscItem
                {
                    Callsign = callsign,
                    Bearing = bearing,
                    Distance = distance,
                    Height = height,
                    Heading = heading,
                    Condition = condition,
                });
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                Log.Warn($"解析 BSC 消息时发生错误: {ex.Message}");
                continue;
            }
        }

        return results;
    }

    private static string FindFirst(IReadOnlyList<string> parts, string needle)
    {
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Contains(needle)) return parts[i];
        }
        return null;
    }

    // =========================================================================
    // 传统预警机 (英文) 解析 — BRA + 牛眼
    // =========================================================================

    /// <summary>
    /// 解析英文 AWACS BRA 通报。
    /// 格式: "Callsign, AWACS, threat_type, 方位 for 距离, at altitude 高度, aspect"
    /// </summary>
    public static List<BraItem> ParseAwacsBraEn(IReadOnlyList<string> lines, CallSign callSign,
        string metricUnit, double planeX, double planeZ)
    {
        var results = new List<BraItem>();
        if (lines == null) return results;

        foreach (string rawLine in lines)
        {
            if (string.IsNullOrWhiteSpace(rawLine)) continue;

            string lower = rawLine.ToLowerInvariant().Trim();
            if (!lower.Contains(" for ") || !lower.Contains("altitude")) continue;

            Match bd = BrgFor.Match(lower);
            Match alt = AltitudeRe.Match(lower);
            if (!bd.Success || !alt.Success) continue;

            int enemyBearing = int.Parse(bd.Groups[1].Value, CultureInfo.InvariantCulture);
            double enemyDistanceRaw = double.Parse(bd.Groups[2].Value, CultureInfo.InvariantCulture);
            if (enemyBearing < 0 || enemyBearing >= 360) continue;

            int enemyAltitude = FirstInt(alt.Groups[1].Value);

            if (!MatchCallsignEn(rawLine, callSign)) continue;

            int condition = ParseConditionEn(lower);
            double enemyDistance = ConvertDistance(enemyDistanceRaw, metricUnit);
            int enemyHeading = HeadingFromCondition(enemyBearing, condition);

            var (newX, newZ) = Geo.OffsetCoordinate(planeX, planeZ, enemyDistance, enemyBearing);

            results.Add(new BraItem
            {
                EnemyAltitude = enemyAltitude,
                EnemyHeading = enemyHeading,
                X = newX,
                Z = newZ,
                Condition = condition,
                Bearing = enemyBearing,
                Distance = enemyDistance,
            });
        }

        return results;
    }

    /// <summary>
    /// 解析英文牛眼通报。
    /// 格式: "... bullseye 方位 for 距离, at altitude 高度"
    /// 注：Python 版 (parser.py:539) 引用了未定义变量 corrected，这里不移植该 bug，
    /// 高度直接取本行 _RE_ALTITUDE 的匹配结果，取不到则为 0。
    /// </summary>
    public static List<BullseyeItem> ParseBullseyeEn(IReadOnlyList<string> lines, string metricUnit,
        double bullseyeX, double bullseyeZ)
    {
        var results = new List<BullseyeItem>();
        if (lines == null) return results;

        foreach (string rawLine in lines)
        {
            if (string.IsNullOrWhiteSpace(rawLine)) continue;

            string lower = rawLine.ToLowerInvariant().Trim();
            if (!lower.Contains("bull")) continue;

            Match bd = BrgFor.Match(lower);
            if (!bd.Success) continue;

            int bearing = int.Parse(bd.Groups[1].Value, CultureInfo.InvariantCulture);
            double distanceRaw = double.Parse(bd.Groups[2].Value, CultureInfo.InvariantCulture);
            if (bearing < 0 || bearing >= 360) continue;

            // ---- 提取高度 (可能没有) ----
            Match alt = AltitudeRe.Match(lower);
            int altitude = alt.Success ? FirstInt(alt.Groups[1].Value) : 0;

            double distance = ConvertDistance(distanceRaw, metricUnit);
            var (newX, newZ) = Geo.OffsetCoordinate(bullseyeX, bullseyeZ, distance, bearing);

            results.Add(new BullseyeItem
            {
                BullsEnemyAltitude = altitude,
                X = newX,
                Z = newZ,
                EnemyHeading = -1,
                Condition = 0,
            });
        }

        return results;
    }
}
