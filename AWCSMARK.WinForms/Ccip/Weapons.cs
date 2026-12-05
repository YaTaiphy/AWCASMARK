using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AWCSMARK.Ccip;

/// <summary>
/// 一种武器（炸弹 / 机炮 / 火箭）。字段与 <c>F:\milsight\milsight\ballistics.py</c> 的
/// <c>Weapon</c> dataclass 一一对应；默认值也照抄 Python（便于直接 new 出来做单测）。
/// </summary>
public sealed class Weapon
{
    /// <summary>键名，例如 "Mk-82"。</summary>
    public string Key = "";
    /// <summary>bomb | gun | rocket。</summary>
    public string Kind = "bomb";
    public string Display = "";
    /// <summary>下拉框用的短名（和游戏界面一致）。</summary>
    public string Short = "";
    /// <summary>中文名（可选，显示在武器状态行）。</summary>
    public string Zh = "";
    /// <summary>bomb / cluster / rocket / gun。</summary>
    public string Category = "";
    /// <summary>布撒引信：fixed（DCS 写死）/ time / height / 空（非集束）。</summary>
    public string FuzeMode = "";
    /// <summary>ok | validated | calibrated | estimated | uncalibrated。</summary>
    public string Status = "ok";
    public string Notes = "";
    /// <summary>质量 kg（不含发动机燃料）。</summary>
    public double Mass = 250.0;
    /// <summary>口径 m。</summary>
    public double Caliber = 0.3;
    /// <summary>对实弹落点拟合出的阻力修正倍数。</summary>
    public double DragScale = 1.0;
    /// <summary>战斗部类别：heat / he / frag / smoke / illum / practice / inert（用于中文说明与搜索）。</summary>
    public string WarheadKind = "";
    /// <summary>中文名称与说明（下拉框显示与搜索都用）。</summary>
    public string ChineseName = "";
    /// <summary>DCS cx_coeff 五参数（k0 基准、k1 跨音速峰值、k2 上升指数、k3 超音速基准、k4 下降指数）。</summary>
    public double[] Cx = { 1.0, 0.29, 0.71, 0.14, 1.28 };
    /// <summary>DCS 16 点 cx0 表（火箭优先用它）。</summary>
    public double[] Cx0;
    /// <summary>火箭姿态/管长参数（wfmnurs）。</summary>
    public double Ma;
    public double Mw;
    public double CharLen;
    public double Inertia;
    public double TubeS;
    public bool RailOpen = true;
    /// <summary>开伞延迟 s；null = 无伞。</summary>
    public double? ChuteOpenDelay;
    public double ChuteCxFactor = 1.0;
    /// <summary>伞/高阻尾翼的有效 CdA（m^2），优先于 <see cref="ChuteCxFactor"/>。</summary>
    public double ChuteDragArea;
    /// <summary>火箭燃烧时间 s。</summary>
    public double BurnTime;
    /// <summary>燃烧时间内累计的速度增量 m/s。</summary>
    public double BurnDv;
    /// <summary>机炮炮口初速 m/s。</summary>
    public double MuzzleVelocity;
    /// <summary>炮口相对机参考点的前向偏移 m。</summary>
    public double BoreOffsetM;

    /// <summary>DCS 基础阻力系数 cd（与 area 一起：CdA = cd·area·cx(M)）。</summary>
    public double Cd;
    /// <summary>DCS 的参考面积 m²（0 = 用 π/4·caliber²）。</summary>
    public double AreaOverride;
    /// <summary>减速伞/增阻解除时间 s；&lt;0 = 不解除。</summary>
    public double ChuteCutTime = -1.0;
    /// <summary>火箭燃料质量 kg / 总冲 / 燃烧时间 s。</summary>
    public double RocketFuelMass;
    public double RocketImpulse;
    public double RocketWorkTime;
    /// <summary>发射架键（对应 launcher_profiles.json 的 launcher_key / 挂载 CLSID 片段）。</summary>
    public string LauncherKey = "";
    /// <summary>减速伞直径 m / 伞的 Cx（CdA = Cx·π/4·diam²）。</summary>
    public double ChuteDiam;
    public double ChuteCx;
    /// <summary>助推启动相对投放的延时 s（BAP-100 这类切伞后点火）。</summary>
    public double BoosterDelay;
    /// <summary>集束弹子弹药（按质心近似，无散布）。</summary>
    public ClusterSpec Cluster;

    /// <summary>机炮炮口相对机体参考点的偏移 m（前/上/右），来自 DCS 炮位安装表。</summary>
    public double BoreOffsetX;
    public double BoreOffsetY;
    public double BoreOffsetZ;
    /// <summary>炮口方向（机体系 前/上/右），空 = 沿机头。</summary>
    public double[] BoreDir;
    /// <summary>固定布撒器（投放瞬间有弹射速度）。</summary>
    public bool FixedDispenser;
    /// <summary>布撒弹射速度（机体系 前/上/右，m/s）。</summary>
    public double[] DispenserEject;
    /// <summary>该武器所属机型（机炮用；空 = 通用）。</summary>
    public string Aircraft = "";

    /// <summary>弹体横截面积：优先 DCS 的 area，否则 π/4·caliber²。</summary>
    public double Area => AreaOverride > 0.0 ? AreaOverride : Math.PI / 4.0 * Caliber * Caliber;

    public bool IsRocket => Kind == "rocket";

    public bool IsBomb => Kind == "bomb";

    public override string ToString() => Key;
}

/// <summary>集束弹子弹药参数（DCS ballistics_db 的 bomblet_* 字段）。</summary>
public sealed class ClusterSpec
{
    public int Count;
    public int FirstCount;
    public int Batches;
    public double Interval;
    public double OpenDelay;
    public double Mass;
    public double Caliber;
    public double[] Cx = { 1.0, 0.29, 0.71, 0.14, 1.28 };
    public double ChuteOpenDelay;
    public double ChuteCutTime = -1.0;
    public double ChuteDiam;
    public double ChuteCx;
    /// <summary>抛撒冲量随机量（σ），用于评估云团半径；当前只存不用。</summary>
    public double ImpulseSigma;
    public double MomentSigma;
    /// <summary>径向抛撒方向数 / 径向偏移 / 初始冲量标量（staged 布撒用）。</summary>
    public int RelDirNum;
    public double RadialOffset;
    public double InitImpScalar;
    /// <summary>源库带 cluster_stages（目前只有 BLG-66 AC/EG），开舱后分批抛撒。</summary>
    public bool Staged;
}

/// <summary>
/// 武器库。优先读嵌入资源 <c>AWCSMARK.Ccip.weapons.json</c>（实际按
/// “以 weapons.json 结尾” 匹配，见 <see cref="Load"/>）；<c>overridePath</c> 存在时优先读文件。
/// 解析规则对齐 <c>F:\milsight\milsight\weapons.py</c>。
/// </summary>
public static class WeaponDb
{
    private const string ResourceSuffix = "weapons.json";

    private static List<Weapon> _weapons = new List<Weapon>();
    private static Dictionary<string, Weapon> _map = new Dictionary<string, Weapon>(StringComparer.Ordinal);
    private static bool _loaded;

    /// <summary>最近一次载入失败的原因（成功时为 null）。</summary>
    public static string LastError { get; private set; }

    /// <summary>最近一次成功载入的来源（嵌入资源名或文件路径）。</summary>
    public static string Source { get; private set; }

    /// <summary>
    /// 从嵌入资源载入；<paramref name="overridePath"/> 非空且文件存在时优先。
    /// 返回的列表保持 JSON 中的顺序。
    /// </summary>
    public static IReadOnlyList<Weapon> Load(string overridePath = null)
    {
        string json;
        string origin;

        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            json = File.ReadAllText(overridePath, Encoding.UTF8);
            origin = overridePath;
        }
        else
        {
            string resource = FindResourceName();
            if (resource == null)
            {
                throw new InvalidOperationException(
                    "嵌入资源 weapons.json 未找到：程序集里没有以 \"" + ResourceSuffix + "\" 结尾的资源。" +
                    " 现有资源：" + string.Join(", ", typeof(WeaponDb).Assembly.GetManifestResourceNames()));
            }

            using Stream stream = typeof(WeaponDb).Assembly.GetManifestResourceStream(resource);
            if (stream == null)
            {
                throw new InvalidOperationException("嵌入资源 " + resource + " 无法打开");
            }
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            json = reader.ReadToEnd();
            origin = resource;
        }

        var list = new List<Weapon>();
        var map = new Dictionary<string, Weapon>(StringComparer.Ordinal);

        using (JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        }))
        {
            JsonElement root = document.RootElement;
            JsonElement table = root;

            // Python: table = raw.get("weapons", raw)
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("weapons", out JsonElement weapons) &&
                weapons.ValueKind == JsonValueKind.Object)
            {
                table = weapons;
            }

            if (table.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("weapons.json 顶层不是对象");
            }

            foreach (JsonProperty entry in table.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;   // 坏条目跳过
                Weapon weapon = ParseWeapon(entry.Name, entry.Value);
                if (weapon == null) continue;
                list.Add(weapon);
                map[entry.Name] = weapon;
            }
        }

        _weapons = list;
        _map = map;
        _loaded = true;
        Source = origin;
        LastError = null;
        return _weapons;
    }

    /// <summary>按 key 查找；大小写 / 连字符 / 下划线不敏感（Python <c>resolve</c> 的三段规则）。</summary>
    public static Weapon Find(string key)
    {
        if (key == null) return null;
        EnsureLoaded();

        if (_map.TryGetValue(key, out Weapon exact)) return exact;

        string norm = Normalize(key);
        foreach (Weapon weapon in _weapons)
        {
            if (Normalize(weapon.Key) == norm) return weapon;
        }
        foreach (Weapon weapon in _weapons)
        {
            if (weapon.Key.ToLowerInvariant().Replace("-", " ").Contains(norm, StringComparison.Ordinal))
                return weapon;
        }
        return null;
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        try
        {
            Load(null);
        }
        catch (Exception ex)
        {
            _loaded = true;
            _weapons = new List<Weapon>();
            _map = new Dictionary<string, Weapon>(StringComparer.Ordinal);
            LastError = ex.Message;
        }
    }

    private static string Normalize(string text) =>
        text.Replace("-", " ").Replace("_", " ").Trim().ToLowerInvariant();

    private static string FindResourceName()
    {
        foreach (string name in typeof(WeaponDb).Assembly.GetManifestResourceNames())
        {
            if (name.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase)) return name;
        }
        return null;
    }

    private static Weapon ParseWeapon(string key, JsonElement item)
    {
        var weapon = new Weapon
        {
            Key = key,
            Kind = GetString(item, "kind", "bomb"),
            Mass = GetDouble(item, "mass", 250.0),
            Caliber = GetDouble(item, "caliber", 0.3),
            DragScale = GetDouble(item, "drag_scale", 1.0),
            Display = GetString(item, "display", key),
            Short = GetString(item, "short", ""),
            Zh = GetString(item, "zh", ""),
            Category = GetString(item, "category", ""),
            FuzeMode = GetString(item, "fuze_mode", ""),
            Status = GetString(item, "status", "ok"),
            ChuteOpenDelay = GetDoubleOrNull(item, "chute_open_delay"),
            ChuteCxFactor = GetDouble(item, "chute_cx_factor", 1.0),
            ChuteDragArea = GetDouble(item, "chute_drag_area", 0.0),
            ChuteCutTime = GetDouble(item, "chute_cut_time", -1.0),
            ChuteDiam = GetDouble(item, "chute_diam", 0.0),
            ChuteCx = GetDouble(item, "chute_cx", 0.0),
            BoosterDelay = GetDouble(item, "booster_delay", 0.0),
            LauncherKey = GetString(item, "launcher_key", ""),
            Cd = GetDouble(item, "cd", 0.0),
            AreaOverride = GetDouble(item, "area", 0.0),
            RocketFuelMass = GetDouble(item, "rocket_fuel_mass", 0.0),
            RocketImpulse = GetDouble(item, "rocket_impulse", 0.0),
            RocketWorkTime = GetDouble(item, "rocket_work_time", 0.0),
            BurnTime = GetDouble(item, "burn_time", 0.0),
            BurnDv = GetDouble(item, "burn_dv", 0.0),
            MuzzleVelocity = GetDouble(item, "muzzle_velocity", 0.0),
            BoreOffsetM = GetDouble(item, "bore_offset_m", 0.0),
            BoreOffsetX = GetDouble(item, "bore_offset_x", 0.0),
            BoreOffsetY = GetDouble(item, "bore_offset_y", 0.0),
            BoreOffsetZ = GetDouble(item, "bore_offset_z", 0.0),
            BoreDir = GetNumbers(item, "bore_direction_body"),
            FixedDispenser = GetBool(item, "fixed_dispenser", false),
            DispenserEject = GetNumbers(item, "dispenser_eject_velocity"),
            Aircraft = GetString(item, "aircraft", ""),
            Cx0 = GetNumbers(item, "cx0"),
            Ma = GetDouble(item, "ma", 0.0),
            Mw = GetDouble(item, "mw", 0.0),
            CharLen = GetDouble(item, "char_len", 0.0),
            WarheadKind = GetString(item, "warhead_kind", ""),
            ChineseName = GetString(item, "zh", ""),
            Inertia = GetDouble(item, "inertia", 0.0),
            TubeS = GetDouble(item, "tube_s", 0.0),
            RailOpen = GetBool(item, "rail_open", true),
            Notes = GetString(item, "notes", ""),
        };

        weapon.Cx = ReadCx(item, weapon.Cx);

        if (TryGet(item, "cluster", out JsonElement cluster) &&
            cluster.ValueKind == JsonValueKind.Object)
        {
            weapon.Cluster = new ClusterSpec
            {
                Count = (int)GetDouble(cluster, "count", 0.0),
                FirstCount = (int)GetDouble(cluster, "first_count", 0.0),
                Batches = (int)GetDouble(cluster, "batches", 0.0),
                Interval = GetDouble(cluster, "interval", 0.0),
                OpenDelay = GetDouble(cluster, "open_delay", 0.0),
                Mass = GetDouble(cluster, "mass", 0.0),
                Caliber = GetDouble(cluster, "caliber", 0.0),
                Cx = ReadCx(cluster, weapon.Cx),
                ChuteOpenDelay = GetDouble(cluster, "chute_open_delay", 0.0),
                ChuteCutTime = GetDouble(cluster, "chute_cut_time", -1.0),
                ChuteDiam = GetDouble(cluster, "chute_diam", 0.0),
                ChuteCx = GetDouble(cluster, "chute_cx", 0.0),
                ImpulseSigma = GetDouble(cluster, "impulse_sigma", 0.0),
                MomentSigma = GetDouble(cluster, "moment_sigma", 0.0),
                RelDirNum = (int)GetDouble(cluster, "rel_dir_num", 0.0),
                RadialOffset = GetDouble(cluster, "radial_offset", 0.0),
                InitImpScalar = GetDouble(cluster, "init_imp_scalar", 0.0),
                Staged = TryGet(cluster, "stages", out _),
            };
        }

        return weapon;
    }

    /// <summary>解析 5 系数阻力数组；接受 "cx" 与旧名 "cx_coeff"。</summary>
    private static double[] ReadCx(JsonElement item, double[] fallback)
    {
        double[] curve = { fallback[0], fallback[1], fallback[2], fallback[3], fallback[4] };
        if (!TryGet(item, "cx", out JsonElement cx) &&
            !TryGet(item, "cx_coeff", out cx))
        {
            return curve;
        }
        if (cx.ValueKind != JsonValueKind.Array) return curve;
        int index = 0;
        foreach (JsonElement value in cx.EnumerateArray())
        {
            if (index >= 5) break;
            curve[index] = ToDouble(value, curve[index]);
            index++;
        }
        return curve;
    }

    private static bool TryGet(JsonElement item, string name, out JsonElement value)
    {
        value = default;
        return item.ValueKind == JsonValueKind.Object &&
               item.TryGetProperty(name, out value) &&
               value.ValueKind != JsonValueKind.Null &&
               value.ValueKind != JsonValueKind.Undefined;
    }

    private static double GetDouble(JsonElement item, string name, double fallback)
    {
        if (!TryGet(item, name, out JsonElement value)) return fallback;
        return ToDouble(value, fallback);
    }

    private static double? GetDoubleOrNull(JsonElement item, string name)
    {
        if (!TryGet(item, name, out JsonElement value)) return null;
        if (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())) return null;
        return ToDouble(value, 0.0);
    }

    private static string GetString(JsonElement item, string name, string fallback)
    {
        if (!TryGet(item, name, out JsonElement value)) return fallback;
        if (value.ValueKind == JsonValueKind.String) return value.GetString();
        return value.ToString();
    }

    private static bool GetBool(JsonElement item, string name, bool fallback)
    {
        if (!TryGet(item, name, out JsonElement value)) return fallback;
        if (value.ValueKind == JsonValueKind.True) return true;
        if (value.ValueKind == JsonValueKind.False) return false;
        return bool.TryParse(value.ToString(), out bool parsed) ? parsed : fallback;
    }

    private static double[] GetNumbers(JsonElement item, string name)
    {
        if (!TryGet(item, name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var list = new List<double>(value.GetArrayLength());
        foreach (JsonElement element in value.EnumerateArray())
        {
            list.Add(ToDouble(element, 0.0));
        }
        return list.ToArray();
    }

    private static double ToDouble(JsonElement value, double fallback)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                return value.TryGetDouble(out double number) ? number : fallback;
            case JsonValueKind.String:
                return double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture,
                                       out double parsed)
                    ? parsed
                    : fallback;
            default:
                return fallback;
        }
    }
}
