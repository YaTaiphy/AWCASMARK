using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AWCSMARK.Ccip;

/// <summary>发射架/吊舱几何（来自 nurs_profiles 的 LauncherProfile）。</summary>
public sealed class LauncherProfile
{
    public string Key = "";
    /// <summary>俯仰角（度，相对机体轴，正=抬头）。</summary>
    public double PitchDeg;
    /// <summary>管口相对机体的位置（前/上/右，米）。</summary>
    public double OriginX;
    public double OriginY;
    public double OriginZ;
    /// <summary>出管/轨时间 s（用于把投放点沿速度方向前移）。</summary>
    public double ReleaseS;
}

/// <summary>
/// 发射架几何库：读嵌入资源 <c>launcher_profiles.json</c>（由 BabyFoxSight 的
/// nurs_profiles 导出的完整表：airframe×launcher → 俯仰/管口/出管时间）。
/// </summary>
public static class LauncherDb
{
    private const string ResourceSuffix = "launcher_profiles.json";
    private static Dictionary<string, LauncherProfile> _airframe;
    private static Dictionary<string, LauncherProfile> _named;

    public static LauncherProfile Select(string aircraft, string launcherKey)
    {
        if (string.IsNullOrWhiteSpace(launcherKey)) return null;
        EnsureLoaded();

        string ac = Compact(aircraft);
        string key = launcherKey.Trim();

        if (ac.Length > 0)
        {
            if (_airframe.TryGetValue(ac + "|" + key, out LauncherProfile exact)) return exact;
            foreach (KeyValuePair<string, LauncherProfile> pair in _airframe)
            {
                int bar = pair.Key.IndexOf('|');
                if (bar <= 0) continue;
                string acPart = pair.Key.Substring(0, bar);
                string keyPart = pair.Key.Substring(bar + 1);
                if (!acPart.Equals(ac, StringComparison.OrdinalIgnoreCase)) continue;
                if (keyPart.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    key.IndexOf(keyPart, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return pair.Value;
                }
            }
        }

        if (_named.TryGetValue(key, out LauncherProfile named)) return named;
        return null;
    }

    private static string Compact(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new System.Text.StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
        }
        return sb.ToString();
    }

    private static void EnsureLoaded()
    {
        if (_airframe != null) return;
        _airframe = new Dictionary<string, LauncherProfile>(StringComparer.OrdinalIgnoreCase);
        _named = new Dictionary<string, LauncherProfile>(StringComparer.OrdinalIgnoreCase);

        string resource = null;
        foreach (string name in typeof(LauncherDb).Assembly.GetManifestResourceNames())
        {
            if (name.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase))
            {
                resource = name;
                break;
            }
        }
        if (resource == null) return;

        using Stream stream = typeof(LauncherDb).Assembly.GetManifestResourceStream(resource);
        if (stream == null) return;
        using var reader = new StreamReader(stream);
        using JsonDocument doc = JsonDocument.Parse(reader.ReadToEnd());

        JsonElement named = default;
        if (!doc.RootElement.TryGetProperty("named", out named) &&
            !doc.RootElement.TryGetProperty("profiles", out named))
        {
            named = default;
        }
        if (named.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty entry in named.EnumerateObject())
            {
                _named[entry.Name] = Read(entry.Value, entry.Name);
            }
        }
        if (doc.RootElement.TryGetProperty("airframe", out JsonElement airframe))
        {
            foreach (JsonProperty entry in airframe.EnumerateObject())
            {
                int bar = entry.Name.IndexOf('|');
                if (bar <= 0) continue;
                string ac = Compact(entry.Name.Substring(0, bar));
                string key = entry.Name.Substring(bar + 1);
                LauncherProfile profile = Read(entry.Value, key);
                profile.Key = key;
                _airframe[ac + "|" + key] = profile;
            }
        }
    }

    private static LauncherProfile Read(JsonElement item, string fallbackKey)
    {
        var profile = new LauncherProfile
        {
            Key = fallbackKey,
            PitchDeg = Num(item, "tube_pitch_deg", 0.0),
            ReleaseS = Num(item, "tube_release_s", 0.0),
        };
        if (item.TryGetProperty("tube_origin_body", out JsonElement origin) &&
            origin.ValueKind == JsonValueKind.Array && origin.GetArrayLength() >= 3)
        {
            profile.OriginX = origin[0].GetDouble();
            profile.OriginY = origin[1].GetDouble();
            profile.OriginZ = origin[2].GetDouble();
        }
        return profile;
    }

    private static double Num(JsonElement item, string name, double fallback)
    {
        if (!item.TryGetProperty(name, out JsonElement value)) return fallback;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)
            ? number
            : fallback;
    }
}
