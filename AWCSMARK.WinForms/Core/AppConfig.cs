using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AWCSMARK.Core;

/// <summary>应用配置（对应 Python 版 config.py）。JSON 文件与 Python 版共用，字段名保持一致。</summary>
public sealed class AppConfig
{
    private static readonly Lazy<AppConfig> Lazy = new(() => new AppConfig());
    public static AppConfig Instance => Lazy.Value;

    public CallSign CallSign { get; private set; } = new();
    public Bullseye Bullseye { get; private set; } = new();
    public int RemainingTime { get; set; } = 90;
    public string AwacsMetricUnit { get; set; } = "auto";   // auto / km / nm
    public string MessageFormat { get; set; } = "auto";     // auto/sps/awacs/awacs_en/bsc
    public int ServerMode { get; set; }                     // 旧字段，仅兼容
    public string TeamCode { get; set; } = "9214";
    public string ShowMetrics { get; set; } = "km";

    /// <summary>雷达字号缩放（设置里的「雷达字号」，默认 1.2 比原来大一点）。</summary>
    public double RadarFontScale { get; set; } = 1.2;

    // ---- CCIP 投弹页 ----
    public string CcipWeapon { get; set; } = "Mk-82";
    public double CcipFov { get; set; } = 60.0;
    /// <summary>CCRP 基准：nose = 机头，vel = 速度矢量。</summary>
    public string CcrpReference { get; set; } = "nose";

    // ---- 投弹页：模式 + 抛投输入（内部一律 SI）----
    /// <summary>"ccip" 或 "toss"。</summary>
    public string CcipMode { get; set; } = "ccip";
    public double TossTargetX { get; set; }
    public double TossTargetZ { get; set; }
    public double TossTargetAltM { get; set; }
    public double TossAngleDeg { get; set; } = 30.0;
    public bool TossPullUseCurrent { get; set; } = true;
    public double TossPullHeightM { get; set; } = 1500.0;
    public double TossOffsetM { get; set; }
    public double TossLeadSeconds { get; set; }
    /// <summary>"m" 或 "ft"。</summary>
    public string TossAltUnit { get; set; } = "m";
    public double WindSurfaceMps { get; set; }
    public double Wind500Mps { get; set; }
    public double Wind2000Mps { get; set; }
    public double Wind8000Mps { get; set; }
    public double WindFromDeg { get; set; }
    public double WindFrom500Deg { get; set; }
    public double WindFrom2000Deg { get; set; }
    public double WindFrom8000Deg { get; set; }
    public bool ShowEnemy { get; set; } = true;
    public bool ShowFriend { get; set; } = true;
    public int ShowFriendTime { get; set; } = 180;
    public bool IsDefaultServer { get; set; } = true;
    public string ServerIp { get; set; } = "127.0.0.1";
    public int ServerPort { get; set; } = 10386;
    public long ProgramId { get; set; } = Random.Shared.NextInt64(1_000_000_000L, 9_999_999_999L);

    // DCS 钩子消息源
    public int MessageTtl { get; set; } = 120;
    public string HookLogPath { get; set; } = "";
    public int HookHeartbeatTimeout { get; set; } = 15;

    // Jester 联动
    public bool JesterEnabled { get; set; } = true;
    public string JesterCmdPath { get; set; } = "";

    /// <summary>配置文件路径：%LOCALAPPDATA%\AWACASConfig.json（与 Python 版同一份）。</summary>
    public static string ConfigPath()
    {
        string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(local))
            local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                 "AppData", "Local");
        return Path.Combine(local, "AWACASConfig.json");
    }

    /// <summary>从磁盘加载；失败时保持默认值。返回是否成功加载。</summary>
    public bool LoadFromDisk()
    {
        string path = ConfigPath();
        if (!File.Exists(path)) return false;

        try
        {
            string text = File.ReadAllText(path);
            var node = JsonNode.Parse(text) as JsonObject;
            if (node == null) return false;
            ApplyJson(node);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or FormatException)
        {
            Log.Warn($"读取配置文件失败，使用默认配置。{ex.Message}");
            return false;
        }
    }

    /// <summary>保存配置到磁盘（字段与 Python 版一致）。</summary>
    public void SaveToDisk()
    {
        var node = new JsonObject
        {
            ["call_sign"] = new JsonObject { ["text"] = CallSign.Text, ["num"] = CallSign.Num },
            ["bullseye"] = new JsonObject { ["x"] = Bullseye.X, ["z"] = Bullseye.Z },
            ["remaining_time"] = RemainingTime,
            ["awacs_metric_unit"] = AwacsMetricUnit,
            ["message_format"] = MessageFormat,
            ["team_code"] = TeamCode,
            ["show_metrics"] = ShowMetrics,
            ["radar_font_scale"] = Math.Round(RadarFontScale, 2),
            ["ccip_weapon"] = CcipWeapon,
            ["ccip_fov"] = Math.Round(CcipFov, 1),
            ["ccrp_reference"] = CcrpReference,
            ["ccip_mode"] = CcipMode,
            ["toss_target_x"] = Math.Round(TossTargetX, 1),
            ["toss_target_z"] = Math.Round(TossTargetZ, 1),
            ["toss_target_alt_m"] = Math.Round(TossTargetAltM, 1),
            ["toss_angle_deg"] = Math.Round(TossAngleDeg, 1),
            ["toss_pull_use_current"] = TossPullUseCurrent,
            ["toss_pull_height_m"] = Math.Round(TossPullHeightM, 1),
            ["toss_offset_m"] = Math.Round(TossOffsetM, 1),
            ["toss_lead_s"] = Math.Round(TossLeadSeconds, 2),
            ["toss_alt_unit"] = TossAltUnit,
            ["wind_surface"] = Math.Round(WindSurfaceMps, 1),
            ["wind_500"] = Math.Round(Wind500Mps, 1),
            ["wind_2000"] = Math.Round(Wind2000Mps, 1),
            ["wind_8000"] = Math.Round(Wind8000Mps, 1),
            ["wind_from"] = Math.Round(WindFromDeg, 0),
            ["wind_from_500"] = Math.Round(WindFrom500Deg, 0),
            ["wind_from_2000"] = Math.Round(WindFrom2000Deg, 0),
            ["wind_from_8000"] = Math.Round(WindFrom8000Deg, 0),
            ["show_enemy"] = ShowEnemy,
            ["show_friend"] = ShowFriend,
            ["show_friend_time"] = ShowFriendTime,
            ["is_default_server"] = IsDefaultServer,
            ["server_ip"] = ServerIp,
            ["server_port"] = ServerPort,
            ["program_id"] = ProgramId,
            ["message_ttl"] = MessageTtl,
            ["hook_log_path"] = HookLogPath,
            ["hook_heartbeat_timeout"] = HookHeartbeatTimeout,
            ["jester_enabled"] = JesterEnabled,
            ["jester_cmd_path"] = JesterCmdPath,
        };

        try
        {
            string path = ConfigPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = node.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            File.WriteAllText(path, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"保存配置文件失败: {ex.Message}");
        }
    }

    private void ApplyJson(JsonObject node)
    {
        // call_sign 必须是对象且带 text/num，否则保持默认
        if (node["call_sign"] is JsonObject cs)
        {
            CallSign.Text = cs["text"]?.ToString() ?? CallSign.Text;
            CallSign.Num = cs["num"]?.ToString() ?? CallSign.Num;
        }

        if (node["bullseye"] is JsonObject be)
        {
            Bullseye.X = ToDouble(be["x"], Bullseye.X);
            Bullseye.Z = ToDouble(be["z"], Bullseye.Z);
        }

        RemainingTime = ToInt(node["remaining_time"], RemainingTime);
        AwacsMetricUnit = ToString(node["awacs_metric_unit"], AwacsMetricUnit);
        TeamCode = ToString(node["team_code"], TeamCode);
        ShowMetrics = ToString(node["show_metrics"], ShowMetrics);
        RadarFontScale = ToDouble(node["radar_font_scale"], RadarFontScale);
        CcipWeapon = ToString(node["ccip_weapon"], CcipWeapon);
        CcipFov = ToDouble(node["ccip_fov"], CcipFov);
        var ccrpRef = node["ccrp_reference"];
        if (ccrpRef != null)
        {
            string text = ccrpRef.ToString();
            if (text == "vel" || text == "nose") CcrpReference = text;
        }
        CcipMode = ToString(node["ccip_mode"], CcipMode);
        TossTargetX = ToDouble(node["toss_target_x"], TossTargetX);
        TossTargetZ = ToDouble(node["toss_target_z"], TossTargetZ);
        TossTargetAltM = ToDouble(node["toss_target_alt_m"], TossTargetAltM);
        TossAngleDeg = ToDouble(node["toss_angle_deg"], TossAngleDeg);
        TossPullUseCurrent = ToBool(node["toss_pull_use_current"], TossPullUseCurrent);
        TossPullHeightM = ToDouble(node["toss_pull_height_m"], TossPullHeightM);
        TossOffsetM = ToDouble(node["toss_offset_m"], TossOffsetM);
        TossLeadSeconds = ToDouble(node["toss_lead_s"], TossLeadSeconds);
        TossAltUnit = ToString(node["toss_alt_unit"], TossAltUnit);
        WindSurfaceMps = ToDouble(node["wind_surface"], WindSurfaceMps);
        Wind500Mps = ToDouble(node["wind_500"], Wind500Mps);
        Wind2000Mps = ToDouble(node["wind_2000"], Wind2000Mps);
        Wind8000Mps = ToDouble(node["wind_8000"], Wind8000Mps);
        WindFromDeg = ToDouble(node["wind_from"], WindFromDeg);
        WindFrom500Deg = ToDouble(node["wind_from_500"], WindFromDeg);
        WindFrom2000Deg = ToDouble(node["wind_from_2000"], WindFromDeg);
        WindFrom8000Deg = ToDouble(node["wind_from_8000"], WindFromDeg);
        ShowEnemy = ToBool(node["show_enemy"], ShowEnemy);
        ShowFriend = ToBool(node["show_friend"], ShowFriend);
        ShowFriendTime = ToInt(node["show_friend_time"], ShowFriendTime);
        IsDefaultServer = ToBool(node["is_default_server"], IsDefaultServer);
        ServerIp = ToString(node["server_ip"], ServerIp);
        ServerPort = ToInt(node["server_port"], ServerPort);
        ProgramId = ToLong(node["program_id"], ProgramId);
        MessageTtl = ToInt(node["message_ttl"], MessageTtl);
        HookLogPath = ToString(node["hook_log_path"], HookLogPath);
        HookHeartbeatTimeout = ToInt(node["hook_heartbeat_timeout"], HookHeartbeatTimeout);
        JesterEnabled = ToBool(node["jester_enabled"], JesterEnabled);
        JesterCmdPath = ToString(node["jester_cmd_path"], JesterCmdPath);

        bool hasFormat = node.TryGetPropertyValue("message_format", out var fmtNode);
        MessageFormat = ToString(fmtNode, MessageFormat);

        // 老配置只有 server_mode（0=传统,1=英文,2=SPS,3=BSC）→ 迁移成 message_format
        if (!hasFormat && node.TryGetPropertyValue("server_mode", out var modeNode))
        {
            ServerMode = ToInt(modeNode, 0);
            MessageFormat = ServerMode switch
            {
                0 => Constants.FormatAwacs,
                1 => Constants.FormatAwacsEn,
                2 => Constants.FormatSps,
                3 => Constants.FormatBsc,
                _ => Constants.FormatAuto,
            };
        }
    }

    private static int ToInt(JsonNode node, int fallback)
    {
        if (node == null) return fallback;
        try { return (int)Math.Round(node.GetValue<double>()); }
        catch (Exception) { return int.TryParse(node.ToString(), out int v) ? v : fallback; }
    }

    private static long ToLong(JsonNode node, long fallback)
    {
        if (node == null) return fallback;
        try { return (long)Math.Round(node.GetValue<double>()); }
        catch (Exception) { return long.TryParse(node.ToString(), out long v) ? v : fallback; }
    }

    private static double ToDouble(JsonNode node, double fallback)
    {
        if (node == null) return fallback;
        try { return node.GetValue<double>(); }
        catch (Exception)
        {
            return double.TryParse(node.ToString(), out double v) ? v : fallback;
        }
    }

    private static string ToString(JsonNode node, string fallback)
    {
        if (node == null) return fallback;
        string s = node.ToString();
        return string.IsNullOrEmpty(s) ? fallback : s;
    }

    private static bool ToBool(JsonNode node, bool fallback)
    {
        if (node == null) return fallback;
        try { return node.GetValue<bool>(); }
        catch (Exception) { return bool.TryParse(node.ToString(), out bool v) ? v : fallback; }
    }
}


