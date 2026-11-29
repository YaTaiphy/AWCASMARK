using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using AWCSMARK.Core;

namespace AWCSMARK.Radar;

/// <summary>
/// 雷达网格绘制（对应 radar/grid.py）——三种显示模式共享的同心圆、径向线、
/// 方位文字、中心点、本机航向箭头与高度标签。
///
/// 坐标约定与 Python 版完全一致：屏幕坐标 y 向下，方位角 → 数学角度用
/// <c>90 - 方位角</c>（cos 取负 x 方向），因此所有点都是
/// <c>cx - r*cos(a)</c> / <c>cy - r*sin(a)</c>。
/// </summary>
public static class Grid
{
    /// <summary>方向字母相对最大圆的径向偏移（像素）。</summary>
    private const float DirectionTextOffset = 15f;

    /// <summary>角度数字相对最大圆的径向偏移（像素）。</summary>
    private const float AngleTextOffset = 20f;

    /// <summary>方向字母的固定方位（N=0°, E=90°, S=180°, W=270°）。</summary>
    private static readonly (string Label, int Angle)[] Directions =
    {
        ("N", 0), ("S", 180), ("E", 90), ("W", 270),
    };

    /// <summary>
    /// 绘制雷达网格：同心圆 + 径向线 + 方向标识 + 角度刻度 + 中心点。
    /// </summary>
    /// <param name="g">目标 Graphics。</param>
    /// <param name="centerX">雷达中心 X（像素）。</param>
    /// <param name="centerY">雷达中心 Y（像素）。</param>
    /// <param name="numCircles">同心圆数量。</param>
    /// <param name="radiusInterval">同心圆间距（像素）。</param>
    /// <param name="maxRadius">最大圆半径（像素）。</param>
    /// <param name="headingOffset">航向偏移（度）。0 = 北向上，非 0 = 机头向上。</param>
    public static void DrawRadarGrid(Graphics g, float centerX, float centerY,
                                     int numCircles, float radiusInterval, float maxRadius,
                                     double headingOffset = 0.0)
    {
        if (g == null) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;

        // ---- 画笔设置：亮绿虚线 ----
        using var gridPen = new Pen(Constants.GridColor, Constants.GridLineWidth)
        {
            DashStyle = DashStyle.Custom,
        };
        gridPen.DashPattern = (float[])Constants.DashPattern.Clone();

        // Qt 侧圆心与半径都先截断成整数再绘制，这里保持一致。
        int cx = (int)centerX;
        int cy = (int)centerY;

        // ---- 1. 同心圆 ----
        for (int i = 1; i <= numCircles; i++)
        {
            int radius = (int)(i * radiusInterval);
            g.DrawEllipse(gridPen, cx - radius, cy - radius, radius * 2, radius * 2);
        }

        // ---- 2. 径向直线 ----
        for (int angleDeg = 0; angleDeg < 360; angleDeg += Constants.AngleStep)
        {
            double angleRad = angleDeg * Math.PI / 180.0;
            float endX = centerX + maxRadius * (float)Math.Cos(angleRad);
            float endY = centerY + maxRadius * (float)Math.Sin(angleRad);
            g.DrawLine(gridPen, centerX, centerY, endX, endY);
        }

        // ---- 3. 方向标识和角度文字 ----
        Font directionFont = FontCache.Get(FontCache.FromPoints(12f), FontStyle.Bold);

        foreach ((string label, int angleDeg) in Directions)
        {
            double mathAngleDeg = NormalizeDeg(90.0 + angleDeg - headingOffset);
            double angleRad = mathAngleDeg * Math.PI / 180.0;
            float tx = centerX - (maxRadius + DirectionTextOffset) * (float)Math.Cos(angleRad);
            float ty = centerY - (maxRadius + DirectionTextOffset) * (float)Math.Sin(angleRad);
            RadarText.DrawBaseline(g, label, directionFont, Constants.TextColor,
                                   (int)(tx - 10f), (int)(ty + 5f));
        }

        for (int angleDeg = 0; angleDeg < 360; angleDeg += Constants.AngleStep)
        {
            if (angleDeg == 0 || angleDeg == 90 || angleDeg == 180 || angleDeg == 270) continue;

            double mathAngleDeg = NormalizeDeg(90.0 + angleDeg - headingOffset);
            double angleRad = mathAngleDeg * Math.PI / 180.0;
            float tx = centerX - (maxRadius + AngleTextOffset) * (float)Math.Cos(angleRad);
            float ty = centerY - (maxRadius + AngleTextOffset) * (float)Math.Sin(angleRad);
            string text = angleDeg.ToString(CultureInfo.InvariantCulture) + "°";
            RadarText.DrawBaseline(g, text, directionFont, Constants.TextColor,
                                   (int)(tx - 15f), (int)(ty + 7f));
        }

        // ---- 4. 中心点（只描边，不填充：Qt 默认 NoBrush） ----
        using var centerPen = new Pen(Constants.CenterColor, Constants.GridLineWidth);
        g.DrawEllipse(centerPen, cx - 3, cy - 3, 6, 6);
    }

    /// <summary>
    /// 绘制本机位置的航向箭头（金色，箭头长度 = 同心圆间距 / 4）。
    /// </summary>
    /// <param name="headingDeg">飞机航向（0=北, 90=东, 180=南, 270=西）。</param>
    public static void DrawAircraftArrow(Graphics g, float centerX, float centerY,
                                         double headingDeg, float radiusInterval)
    {
        if (g == null) return;

        using var pen = new Pen(Constants.ArrowColor, 2f);
        float arrowLength = radiusInterval / 4f;

        // 航向 → 数学角度（0=右, 90=上）
        double mathAngle = (headingDeg + 90.0) * Math.PI / 180.0;

        float endX = centerX - arrowLength * (float)Math.Cos(mathAngle);
        float endY = centerY - arrowLength * (float)Math.Sin(mathAngle);

        g.DrawLine(pen, centerX, centerY, endX, endY);

        // 箭头头部三角形
        using var fill = new SolidBrush(Constants.ArrowHeadFill);
        DrawArrowHead(g, pen, fill, endX, endY, mathAngle, radiusInterval / 20f);
    }

    /// <summary>
    /// 在指定位置绘制箭头头部三角形（金色填充 + 当前金色描边）。
    /// </summary>
    /// <param name="tipX">箭头尖端 X。</param>
    /// <param name="tipY">箭头尖端 Y。</param>
    /// <param name="angleRad">箭头方向（数学角度，弧度）。</param>
    /// <param name="headSize">箭头头部大小（像素）。</param>
    public static void DrawArrowHead(Graphics g, float tipX, float tipY,
                                     double angleRad, float headSize)
    {
        if (g == null) return;
        using var pen = new Pen(Constants.ArrowColor, 2f);
        using var fill = new SolidBrush(Constants.ArrowHeadFill);
        DrawArrowHead(g, pen, fill, tipX, tipY, angleRad, headSize);
    }

    /// <summary>
    /// 箭头头部核心绘制：用调用方的画笔/画刷，便于敌机/友机复用各自的颜色。
    /// Qt 的 <c>drawPolygon</c> 同时填充与描边，这里对应 FillPolygon + DrawPolygon。
    /// </summary>
    internal static void DrawArrowHead(Graphics g, Pen pen, Brush fill,
                                       float tipX, float tipY, double angleRad, float headSize)
    {
        const double spread = 30.0 * Math.PI / 180.0;
        double a1 = angleRad + spread;
        double a2 = angleRad - spread;

        var points = new[]
        {
            new PointF(tipX, tipY),
            new PointF(tipX + headSize * (float)Math.Cos(a1),
                       tipY - headSize * (float)Math.Sin(a1)),
            new PointF(tipX + headSize * (float)Math.Cos(a2),
                       tipY - headSize * (float)Math.Sin(a2)),
        };

        if (fill != null) g.FillPolygon(fill, points);
        if (pen != null) g.DrawPolygon(pen, points);
    }

    /// <summary>
    /// 在中心点附近绘制本机高度标签（暖金色，字号 6 点）。
    /// 对应 grid.py 的 draw_altitude_label（renderer 另有按模式变化的版本）。
    /// </summary>
    /// <param name="altitudeM">高度（米）。</param>
    /// <param name="displayMetric">显示单位 "km" / "nm"。</param>
    public static void DrawAltitudeLabel(Graphics g, float centerX, float centerY,
                                         double altitudeM, string displayMetric)
    {
        if (g == null) return;

        bool nm = displayMetric == "nm";
        double h = nm ? altitudeM / 1000.0 * Constants.MToFt : altitudeM / 1000.0;
        string text = h.ToString("F1", CultureInfo.InvariantCulture);

        Font font = FontCache.GetFor(text, FontCache.FromPoints(6f), FontStyle.Bold);
        RadarText.DrawBaseline(g, text, font, Constants.AltitudeLabelColor,
                               (int)(centerX + 10f), (int)(centerY - 10f));
    }

    /// <summary>角度归一化到 [0, 360)。</summary>
    private static double NormalizeDeg(double degrees)
    {
        degrees %= 360.0;
        return degrees < 0.0 ? degrees + 360.0 : degrees;
    }
}
