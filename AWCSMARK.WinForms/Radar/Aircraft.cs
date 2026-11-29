using System.Drawing;
using System.Globalization;
using AWCSMARK.Core;

namespace AWCSMARK.Radar;

/// <summary>
/// 飞机标记绘制（对应 radar/aircraft.py）——参数化统一绘制敌机/友机 × 绝对/相对方位。
///
/// 敌机标记包含：随时间衰减的圆点、高度文字、SPS/BSC 附加信息（马赫/呼号）、
/// 航向箭头、选中高亮环；友机标记包含：圆点、高度 + 呼号、航向箭头。
/// 与 Python 版一致，航向箭头直接用 <c>enemy_heading</c>（接敌状态到航向的换算
/// 已在数据层完成），本文件不再按 condition 二次推导。
/// </summary>
public static class Aircraft
{
    /// <summary>SERVER_MODE_SPS：SPS 服务器（右侧面板，英文）。</summary>
    private const int ServerModeSps = 2;

    /// <summary>SERVER_MODE_BSC：BSC 服务器。</summary>
    private const int ServerModeBsc = 3;

    /// <summary>
    /// 绘制一个敌机（BRA）标记。
    /// </summary>
    /// <param name="centerX">雷达中心 X。</param>
    /// <param name="centerY">雷达中心 Y。</param>
    /// <param name="bearingDeg">相对本机的方位角（度）。</param>
    /// <param name="distance">距离（显示单位：km 或 nm）。</param>
    /// <param name="message">敌情记录（提供航向、来源模式、呼号、马赫）。</param>
    /// <param name="heightDisplay">显示用高度（千英尺或千米）。</param>
    /// <param name="scale">当前量程（同 distance 单位）。</param>
    /// <param name="radiusInterval">同心圆间距（像素）。</param>
    /// <param name="maxRadius">最大圆半径（像素）。</param>
    /// <param name="timeElapse">时间衰减等级（0 最新 … 6 最旧）。</param>
    /// <param name="headingOffset">航向偏移（度）。0 = 绝对方位（NGAS），非 0 = 相对方位（SA）。</param>
    /// <param name="selected">是否绘制绿色选中高亮环。</param>
    public static void DrawEnemyPlane(Graphics g, float centerX, float centerY,
                                      double bearingDeg, double distance, EnemyContact message,
                                      double heightDisplay, double scale,
                                      float radiusInterval, float maxRadius,
                                      int timeElapse, double headingOffset = 0.0,
                                      bool selected = false)
    {
        if (message == null) return;

        DrawEnemyMark(g, centerX, centerY, bearingDeg, distance, heightDisplay, scale,
                      radiusInterval, maxRadius, timeElapse, headingOffset, selected,
                      message.EnemyHeading, message.SourceMode,
                      message.Speed ?? 0.0, message.Callsign);
    }

    /// <summary>
    /// 绘制一个牛眼（bullseye）敌机标记。牛眼记录没有马赫/呼号字段，
    /// 对应 Python 版用同一个 <c>draw_enemy_plane</c> 画 dict 时取缺省值的行为。
    /// </summary>
    public static void DrawBullseyePlane(Graphics g, float centerX, float centerY,
                                         double bearingDeg, double distance,
                                         BullseyeContact message, double heightDisplay,
                                         double scale, float radiusInterval, float maxRadius,
                                         int timeElapse, double headingOffset = 0.0)
    {
        if (message == null) return;

        DrawEnemyMark(g, centerX, centerY, bearingDeg, distance, heightDisplay, scale,
                      radiusInterval, maxRadius, timeElapse, headingOffset, false,
                      message.EnemyHeading, message.SourceMode, 0.0, "");
    }

    /// <summary>
    /// 绘制一个友机标记。
    /// </summary>
    /// <param name="planeData">本机数据（坐标）。</param>
    /// <param name="member">友机数据（坐标/高度/航向/呼号）。</param>
    /// <param name="headingOffset">0 = 绝对方位，非 0 = 相对方位。</param>
    /// <param name="displayMetric">界面显示单位（与敌机共用同一套换算）。</param>
    public static void DrawFriendPlane(Graphics g, float centerX, float centerY,
                                       OwnShipData planeData, TeamMember member,
                                       double scale, float radiusInterval, float maxRadius,
                                       double headingOffset = 0.0, string displayMetric = "km")
    {
        if (g == null || planeData == null || member == null) return;

        bool nm = displayMetric == "nm";
        using var brush = new SolidBrush(Constants.FriendsColor);

        var (distanceM, bearing) = Geo.CalculateBearingAndDistance(
            planeData.X, planeData.Z, member.X, member.Z);

        double distance = nm ? distanceM / Constants.NmToM : distanceM / Constants.KmToM;
        double heightDisplay = nm
            ? member.Y / 1000.0 * Constants.MToFt
            : member.Y / 1000.0;

        if (distance > scale) return;

        double directionAngle = bearing + 90.0 - headingOffset;
        double angleRad = directionAngle * Math.PI / 180.0;
        double distancePixels = distance / scale * maxRadius;

        float ex = (float)(centerX - distancePixels * Math.Cos(angleRad));
        float ey = (float)(centerY - distancePixels * Math.Sin(angleRad));

        int exi = (int)ex;
        int eyi = (int)ey;

        // ---- 标记点（Qt 的 drawEllipse 同时填充与描边） ----
        using var pen = new Pen(Constants.FriendsColor, 1f);
        g.FillEllipse(brush, exi - 3, eyi - 3, 6, 6);
        g.DrawEllipse(pen, exi - 3, eyi - 3, 6, 6);

        // ---- 高度 + 呼号（浅色文字，始终可读） ----
        float pointSize = 8f;
        string heightText = heightDisplay.ToString("F0", CultureInfo.InvariantCulture);
        Font heightFont = FontCache.GetFor(heightText, FontCache.FromPoints(pointSize));
        RadarText.DrawBaseline(g, heightText, heightFont, Constants.AircraftLabelColor,
                               exi + 6, eyi - 3);

        string callSign = member.CallSign ?? "";
        Font callSignFont = FontCache.GetFor(callSign, FontCache.FromPoints(pointSize));
        RadarText.DrawBaseline(g, callSign, callSignFont, Constants.AircraftLabelColor,
                               exi + 6, eyi + 6);

        // ---- 航向箭头 ----
        double arrowAngleRad = NormalizeDeg(member.Heading + 90.0 - headingOffset)
                               * Math.PI / 180.0;
        float arrowLength = maxRadius / 20f;

        float tipX = ex - arrowLength * (float)Math.Cos(arrowAngleRad);
        float tipY = ey - arrowLength * (float)Math.Sin(arrowAngleRad);

        using var arrowPen = new Pen(Constants.FriendsColor, 2f);
        g.DrawLine(arrowPen, ex, ey, tipX, tipY);

        // 箭头头部：填充色沿用当前画刷（友机蓝），描边用箭头画笔。
        float headSize = radiusInterval / 20f;
        Grid.DrawArrowHead(g, arrowPen, brush, tipX, tipY, arrowAngleRad, headSize);
    }

    // =========================================================================
    // 内部：敌机（含牛眼）共用的绘制核心
    // =========================================================================

    /// <summary>
    /// 本机航向箭头（别名）：Python 版该函数位于 grid.py，这里保留同名入口方便调用。
    /// </summary>
    public static void DrawAircraftArrow(Graphics g, float centerX, float centerY,
                                         double headingDeg, float radiusInterval)
        => Grid.DrawAircraftArrow(g, centerX, centerY, headingDeg, radiusInterval);

    private static void DrawEnemyMark(Graphics g, float centerX, float centerY,
                                      double bearingDeg, double distance, double heightDisplay,
                                      double scale, float radiusInterval, float maxRadius,
                                      int timeElapse, double headingOffset, bool selected,
                                      int enemyHeading, int sourceMode,
                                      double mach, string callSign)
    {
        if (g == null) return;
        if (distance > scale) return;

        Color color = timeElapse >= 0 && timeElapse < Constants.TimeColorMap.Length
            ? Constants.TimeColorMap[timeElapse]
            : Constants.TimeColorMap[^1];

        using var brush = new SolidBrush(color);

        // 方位角 → 数学角度 → 屏幕坐标
        double directionAngle = bearingDeg + 90.0 - headingOffset;
        double angleRad = directionAngle * Math.PI / 180.0;
        double distancePixels = distance / scale * maxRadius;

        float ex = (float)(centerX - distancePixels * Math.Cos(angleRad));
        float ey = (float)(centerY - distancePixels * Math.Sin(angleRad));

        int exi = (int)ex;
        int eyi = (int)ey;

        // ---- 标记点 ----
        using var pen = new Pen(color, 1f);
        g.FillEllipse(brush, exi - 3, eyi - 3, 6, 6);
        g.DrawEllipse(pen, exi - 3, eyi - 3, 6, 6);

        // ---- 选中高亮（供点击选中 / 杰哥指向使用） ----
        if (selected)
        {
            using var ringPen = new Pen(Color.FromArgb(0, 255, 160), 2f);
            g.DrawEllipse(ringPen, exi - 9, eyi - 9, 18, 18);
        }

        // ---- 文字标签（跟随标记点颜色随时间淡出） ----
        float pointSize = headingOffset == 0.0 ? 8f : 6f;

        string heightText = heightDisplay.ToString("F0", CultureInfo.InvariantCulture);
        Font textFont = FontCache.GetFor(heightText, FontCache.FromPoints(pointSize));
        RadarText.DrawBaseline(g, heightText, textFont, color, exi + 6, eyi - 3);

        // ---- SPS/BSC 模式附加信息 ----
        // 来源模式跟着消息走：同一局可能混入不同服务器的通报
        if (sourceMode == ServerModeSps)
        {
            string machText = "M" + mach.ToString("F2", CultureInfo.InvariantCulture);
            RadarText.DrawBaseline(g, machText, textFont, color, exi + 6, eyi + 6);

            string csSps = callSign ?? "";
            RadarText.DrawBaseline(g, csSps,
                                   FontCache.GetFor(csSps, FontCache.FromPoints(pointSize)),
                                   color, exi + 6, eyi - 12);
        }
        else if (sourceMode == ServerModeBsc)
        {
            string csBsc = callSign ?? "";
            RadarText.DrawBaseline(g, csBsc,
                                   FontCache.GetFor(csBsc, FontCache.FromPoints(pointSize)),
                                   color, exi + 6, eyi - 12);
        }

        // ---- 航向箭头 ----
        if (enemyHeading < 0) return;

        double arrowAngleRad = NormalizeDeg(enemyHeading + 90.0 - headingOffset)
                               * Math.PI / 180.0;
        float arrowLength = maxRadius / 20f;

        float tipX = ex - arrowLength * (float)Math.Cos(arrowAngleRad);
        float tipY = ey - arrowLength * (float)Math.Sin(arrowAngleRad);

        using var arrowPen = new Pen(color, 2f);
        g.DrawLine(arrowPen, ex, ey, tipX, tipY);

        // 箭头头部：填充色沿用当前画刷（敌机时间色），描边用箭头画笔。
        float headSize = radiusInterval / 20f;
        Grid.DrawArrowHead(g, arrowPen, brush, tipX, tipY, arrowAngleRad, headSize);
    }

    /// <summary>角度归一化到 [0, 360)。</summary>
    private static double NormalizeDeg(double degrees)
    {
        degrees %= 360.0;
        return degrees < 0.0 ? degrees + 360.0 : degrees;
    }
}

