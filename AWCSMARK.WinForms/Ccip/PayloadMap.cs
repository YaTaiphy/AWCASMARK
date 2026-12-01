using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using AWCSMARK.Core;

namespace AWCSMARK.Ccip;

/// <summary>
/// CLSID → weapons.json 的 key。数据由 tools/build_payload_map.py 从 DCS 安装目录挖出来，
/// 嵌在程序里；用于把「当前挂载」排到武器下拉框最前面。
/// </summary>
public static class PayloadMap
{
    private const string ResourceSuffix = "payload_map.json";
    private static Dictionary<string, string> _map;

    /// <summary>CLSID（大小写不敏感）对应的武器 key；没有映射返回 null。</summary>
    public static string WeaponKeyFor(string clsid)
    {
        if (string.IsNullOrWhiteSpace(clsid)) return null;
        EnsureLoaded();
        return _map.TryGetValue(Normalize(clsid), out string key) ? key : null;
    }

    private static string Normalize(string clsid) => clsid.Trim().ToUpperInvariant();

    private static void EnsureLoaded()
    {
        if (_map != null) return;
        _map = new Dictionary<string, string>(StringComparer.Ordinal);

        string resource = null;
        foreach (string name in typeof(PayloadMap).Assembly.GetManifestResourceNames())
        {
            if (name.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase))
            {
                resource = name;
                break;
            }
        }
        if (resource == null) return;

        try
        {
            using Stream stream = typeof(PayloadMap).Assembly.GetManifestResourceStream(resource);
            if (stream == null) return;
            using JsonDocument doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("clsidToWeapon", out JsonElement table)) return;
            foreach (JsonProperty entry in table.EnumerateObject())
            {
                string key = entry.Value.GetString();
                if (!string.IsNullOrEmpty(key))
                {
                    _map[Normalize(entry.Name)] = key;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("挂载映射表载入失败: " + ex.Message);
        }
    }
}
