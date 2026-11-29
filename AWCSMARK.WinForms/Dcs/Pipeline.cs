using AWCSMARK.Core;

namespace AWCSMARK.Dcs;

/// <summary>
/// 把解析结果写入 message_dic / bullseye_dic —— OCR 与钩子两条路径共用
/// （对应 Python pipeline.py）。
///
/// 行为要点：
/// 1. 重复通报续命：同一目标再次被播报时刷新 timeStamp 并重算坐标；
/// 2. 单位随消息走：每条记录带 DataMetric（"nm"/"km"）；
/// 3. 来源随消息走：带 Source（"ocr"/"hook"）与 SourceMode。
/// </summary>
public static class Pipeline
{
    /// <summary>移除超过 maxAgeSeconds 秒的旧条目。</summary>
    public static void PurgeExpired(IDictionary<int, EnemyContact> dic, int maxAgeSeconds, long now)
    {
        if (dic == null) return;
        var expired = new List<int>();
        foreach (KeyValuePair<int, EnemyContact> kv in dic)
        {
            if (now - kv.Value.TimeStamp > maxAgeSeconds) expired.Add(kv.Key);
        }
        foreach (int key in expired) dic.Remove(key);
    }

    /// <summary>移除超过 maxAgeSeconds 秒的旧条目。</summary>
    public static void PurgeExpired(IDictionary<int, BullseyeContact> dic, int maxAgeSeconds, long now)
    {
        if (dic == null) return;
        var expired = new List<int>();
        foreach (KeyValuePair<int, BullseyeContact> kv in dic)
        {
            if (now - kv.Value.TimeStamp > maxAgeSeconds) expired.Add(kv.Key);
        }
        foreach (int key in expired) dic.Remove(key);
    }

    // =========================================================================
    // 通用工具
    // =========================================================================

    /// <summary>插入或刷新一条记录；刷新时更新时间戳并重算坐标。</summary>
    private static void Upsert(IDictionary<int, EnemyContact> dic, int key, long now,
        Action<EnemyContact> fill)
    {
        if (dic.TryGetValue(key, out EnemyContact entry))
        {
            // 等价于 Python 的 entry.update(payload)：只覆盖 payload 里出现的字段
            fill(entry);
            entry.Key = key;
            entry.TimeStamp = now;                       // ← 第二次播报重置衰减
            entry.Times = (entry.Times == 0 ? 1 : entry.Times) + 1;
            return;
        }

        entry = new EnemyContact();
        fill(entry);
        entry.Key = key;
        if (entry.Times == 0) entry.Times = 1;           // payload.setdefault("times", 1)
        entry.TimeStamp = now;
        dic[key] = entry;
    }

    /// <summary>插入或刷新一条记录；刷新时更新时间戳并重算坐标。</summary>
    private static void Upsert(IDictionary<int, BullseyeContact> dic, int key, long now,
        Action<BullseyeContact> fill)
    {
        if (dic.TryGetValue(key, out BullseyeContact entry))
        {
            fill(entry);
            entry.Key = key;
            entry.TimeStamp = now;
            entry.Times = (entry.Times == 0 ? 1 : entry.Times) + 1;
            return;
        }

        entry = new BullseyeContact();
        fill(entry);
        entry.Key = key;
        if (entry.Times == 0) entry.Times = 1;
        entry.TimeStamp = now;
        dic[key] = entry;
    }

    /// <summary>面板类的单位：文本里写明的优先，文本没有单位时才用配置兜底。</summary>
    private static string PanelUnit(IReadOnlyList<string> lines, string metricUnit)
    {
        string text = lines == null ? "" : string.Join("\n", lines).ToLowerInvariant();
        if (text.Contains("nm") || text.Contains("ft") || text.Contains("knts")) return "nm";
        if (text.Contains("km") || text.Contains(" km/h")) return "km";
        return metricUnit is "km" or "nm" ? metricUnit : "nm";
    }

    /// <summary>对应 Python 的 `int(now if now is not None else time.time())`。</summary>
    private static long NowOrCurrent(long now)
    {
        return now != 0 ? now : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    // =========================================================================
    // 传统预警机（中文 BRA + 牛眼）
    // =========================================================================

    public static int ApplyAwacs(IReadOnlyList<string> lines, CallSign callSign, string metricUnit,
        double planeX, double planeZ, double bullseyeX, double bullseyeZ,
        IDictionary<int, EnemyContact> messageDic, IDictionary<int, BullseyeContact> bullseyeDic,
        string source, long now)
    {
        long stamp = NowOrCurrent(now);
        string unit = metricUnit is "km" or "nm" ? metricUnit : "km";   // 传统通报无单位

        List<BraItem> parsed = DcsParser.ParseAwacsBra(lines, callSign, unit, planeX, planeZ);
        foreach (BraItem item in parsed)
        {
            int key = (int)(item.EnemyAltitude + item.Distance + item.Bearing
                            + item.EnemyHeading + item.Condition);
            Upsert(messageDic, key, stamp, entry =>
            {
                entry.EnemyAltitude = item.EnemyAltitude;
                entry.EnemyHeading = item.EnemyHeading;
                entry.X = item.X;
                entry.Z = item.Z;
                entry.Condition = item.Condition;
                entry.DataMetric = unit;
                entry.Source = source;
                entry.SourceMode = 0;
            });
        }

        List<BullseyeItem> bullseyeParsed = DcsParser.ParseBullseye(lines, unit, bullseyeX, bullseyeZ);
        foreach (BullseyeItem item in bullseyeParsed)
        {
            int key = (int)(item.BullsEnemyAltitude + item.X + item.Z);
            Upsert(bullseyeDic, key, stamp, entry =>
            {
                entry.BullsEnemyAltitude = item.BullsEnemyAltitude;
                entry.X = item.X;
                entry.Z = item.Z;
                entry.EnemyHeading = -1;
                entry.Condition = 0;
                entry.DataMetric = unit;
                entry.Source = source;
                entry.SourceMode = 0;
            });
        }

        return parsed.Count + bullseyeParsed.Count;
    }

    public static int ApplyAwacsEn(IReadOnlyList<string> lines, CallSign callSign, string metricUnit,
        double planeX, double planeZ, double bullseyeX, double bullseyeZ,
        IDictionary<int, EnemyContact> messageDic, IDictionary<int, BullseyeContact> bullseyeDic,
        string source, long now)
    {
        long stamp = NowOrCurrent(now);
        string unit = metricUnit is "km" or "nm" ? metricUnit : "nm";

        List<BraItem> parsed = DcsParser.ParseAwacsBraEn(lines, callSign, unit, planeX, planeZ);
        foreach (BraItem item in parsed)
        {
            int key = (int)(item.EnemyAltitude + item.Distance + item.Bearing
                            + item.EnemyHeading + item.Condition);
            Upsert(messageDic, key, stamp, entry =>
            {
                entry.EnemyAltitude = item.EnemyAltitude;
                entry.EnemyHeading = item.EnemyHeading;
                entry.X = item.X;
                entry.Z = item.Z;
                entry.Condition = item.Condition;
                entry.DataMetric = unit;
                entry.Source = source;
                entry.SourceMode = 1;
            });
        }

        List<BullseyeItem> bullseyeParsed = DcsParser.ParseBullseyeEn(lines, unit, bullseyeX, bullseyeZ);
        foreach (BullseyeItem item in bullseyeParsed)
        {
            int key = (int)(item.BullsEnemyAltitude + item.X + item.Z);
            Upsert(bullseyeDic, key, stamp, entry =>
            {
                entry.BullsEnemyAltitude = item.BullsEnemyAltitude;
                entry.X = item.X;
                entry.Z = item.Z;
                entry.EnemyHeading = -1;
                entry.Condition = 0;
                entry.DataMetric = unit;
                entry.Source = source;
                entry.SourceMode = 1;
            });
        }

        return parsed.Count + bullseyeParsed.Count;
    }

    // =========================================================================
    // SPS / BSC 面板
    // =========================================================================

    /// <summary>SPS 面板：距离/高度单位从每行读取，配置只作强制覆盖。</summary>
    public static int ApplySps(IReadOnlyList<string> lines, string metricUnit,
        double planeX, double planeZ, IDictionary<int, EnemyContact> messageDic,
        string source, long now)
    {
        long stamp = NowOrCurrent(now);
        List<SpsItem> parsed = DcsParser.ParseSpsPanel(lines, metricUnit);

        foreach (SpsItem item in parsed)
        {
            // 面板每行都自带单位，且是权威来源：即使配置里选了 km/nm 也不该覆盖它，
            // 否则老配置（曾用于传统预警机）会把 53.6 NM 当成 53.6 km。
            string distUnit = string.IsNullOrEmpty(item.DistanceUnit) ? "nm" : item.DistanceUnit;
            string dataMetric = item.HeightUnit == "ft" ? "nm" : "km";

            double distM = DcsParser.ConvertDistance(item.Distance, distUnit);
            int key = (int)(item.Bearing + distM + item.Height + item.Speed + item.Heading);
            var (newX, newZ) = Geo.OffsetCoordinate(planeX, planeZ, distM, item.Bearing);

            Upsert(messageDic, key, stamp, entry =>
            {
                entry.EnemyAltitude = item.Height;
                entry.EnemyHeading = item.Heading;
                entry.X = newX;
                entry.Z = newZ;
                entry.Condition = Constants.ConditionUnknown;
                entry.Speed = item.Speed;
                entry.Callsign = item.Callsign;
                entry.DataMetric = dataMetric;
                entry.Source = source;
                entry.SourceMode = 2;
            });
        }

        return parsed.Count;
    }

    public static int ApplyBsc(IReadOnlyList<string> lines, string metricUnit,
        double planeX, double planeZ, IDictionary<int, EnemyContact> messageDic,
        string source, long now)
    {
        long stamp = NowOrCurrent(now);
        string unit = PanelUnit(lines, metricUnit);
        List<BscItem> parsed = DcsParser.ParseBscPanel(lines, unit);

        foreach (BscItem item in parsed)
        {
            double distM = DcsParser.ConvertDistance(item.Distance, unit);
            int key = (int)(item.Bearing + distM + item.Height + item.Heading + item.Condition);
            var (newX, newZ) = Geo.OffsetCoordinate(planeX, planeZ, distM, item.Bearing);

            Upsert(messageDic, key, stamp, entry =>
            {
                entry.Callsign = item.Callsign;
                entry.EnemyAltitude = item.Height;
                entry.EnemyHeading = item.Heading;
                entry.X = newX;
                entry.Z = newZ;
                entry.Condition = item.Condition;
                entry.DataMetric = unit;
                entry.Source = source;
                entry.SourceMode = 3;
            });
        }

        return parsed.Count;
    }
}
