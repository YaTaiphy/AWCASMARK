using System.Globalization;
using System.Text.RegularExpressions;

namespace AWCSMARK.Core;

/// <summary>纯数学工具（对应 Python 版 utils.py）。不依赖任何 UI。</summary>
public static class Geo
{
    /// <summary>在 DCS 平面坐标系中按距离/方位角偏移坐标。0°=北，90°=东。</summary>
    public static (double X, double Z) OffsetCoordinate(double x, double z, double distanceM, double bearingDeg)
    {
        double rad = bearingDeg * Math.PI / 180.0;
        return (x + distanceM * Math.Cos(rad), z + distanceM * Math.Sin(rad));
    }

    /// <summary>计算 B 点相对 A 点的距离（米）与方位角（度）。</summary>
    public static (double DistanceM, double BearingDeg) CalculateBearingAndDistance(
        double x1, double z1, double x2, double z2)
    {
        double dx = x2 - x1;
        double dz = z2 - z1;
        double distance = Math.Sqrt(dx * dx + dz * dz);
        double bearing = Math.Atan2(dz, dx) * 180.0 / Math.PI;
        if (bearing < 0) bearing += 360.0;
        return (distance, bearing % 360.0);
    }

    /// <summary>牛眼坐标 → 敌机相对本机的距离（km/nm）与方位角。</summary>
    public static (double Distance, double Bearing) BullseyeCalculation(
        double bullseyeX, double bullseyeZ, double enemyBearing, double enemyDistance,
        double planeX, double planeZ, string metricUnit)
    {
        bool nm = metricUnit == "nm";
        double enemyDistanceM = enemyDistance * (nm ? Core.Constants.NmToM : Core.Constants.KmToM);
        var (enemyX, enemyZ) = OffsetCoordinate(bullseyeX, bullseyeZ, enemyDistanceM, enemyBearing);
        var (distanceM, bearing) = CalculateBearingAndDistance(planeX, planeZ, enemyX, enemyZ);
        return (distanceM / (nm ? Core.Constants.NmToM : Core.Constants.KmToM), bearing);
    }

    // ---- 坐标格式转换（度分 → 十进制度），设置对话框里用到 ----

    public static double DmToDd(double degrees, double minutes) => degrees + minutes / 60.0;

    private static readonly Regex DmRegex = new(@"(\d+)°(\d+\.\d+)'", RegexOptions.Compiled);

    public static (char Direction, double Degrees, double Minutes) ParseDmCoordinate(string coordStr)
    {
        string text = (coordStr ?? "").Trim();
        var match = DmRegex.Match(text);
        if (match.Success)
        {
            return (text.Length > 0 ? text[0] : 'N',
                    double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                    double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        throw new FormatException($"无法解析坐标格式: {coordStr}");
    }

    public static double ConvertToDecimal(string coordStr)
    {
        var (dir, deg, min) = ParseDmCoordinate(coordStr);
        double value = DmToDd(deg, min);
        return dir is 'S' or 'W' ? -value : value;
    }

    public static string FormatAsNumeric(double value, int decimals = 4) =>
        value.ToString("F" + decimals, CultureInfo.InvariantCulture);
}
