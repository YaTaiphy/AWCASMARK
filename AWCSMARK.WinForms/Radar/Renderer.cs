using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using AWCSMARK.Core;

namespace AWCSMARK.Radar;

/// <summary>
/// 一次绘制的几何参数（对应 renderer.py 的 RadarLayout）。
/// 绘制与点击命中共用同一份布局，保证“看到 = 点到”。
/// </summary>
public sealed class RadarLayout
{
    /// <summary>雷达中心 X（像素）。</summary>
    public float CenterX;

    /// <summary>雷达中心 Y（像素）。</summary>
    public float CenterY;

    /// <summary>同心圆间距（像素）。</summary>
    public float RadiusInterval;

    /// <summary>最大圆半径（像素）。</summary>
    public float MaxRadius;

    /// <summary>当前量程（km 或 nm），距离超过它不绘制。</summary>
    public float Scale;

    /// <summary>航向偏移（度）。0 = 北向上，非 0 = 机头向上。</summary>
    public double HeadingOffset;

    /// <summary>是否机头向上（SA / CENTER_SA）。</summary>
    public bool HeadingUp;

    /// <summary>比例尺下拉索引（0..3）。</summary>
    public int ScaleIndex;
}

/// <summary>
/// 雷达渲染器（对应 radar/renderer.py）——无状态纯绘制逻辑：网格、本机标记、
/// 友机、敌机（BRA + 牛眼）以及飞行数据面板。
///
/// GDI+ 绘制约定：
/// <list type="bullet">
/// <item>每帧开始 Save / 结束 Restore，避免污染调用方 Graphics 状态；</item>
/// <item>SmoothingMode = AntiAlias、TextRenderingHint = ClearTypeGridFit（与要求一致）；</item>
/// <item>Qt 的 drawText(x, y, ...) 以基线定位，统一走 <see cref="RadarText"/> 换算。</item>
/// </list>
/// </summary>
public sealed class RadarRenderer
{
    /// <summary>点击命中半径（像素），对应 radar_widget.HIT_RADIUS_PX。</summary>
    public const int HitRadiusPx = 14;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly AppConfig _config;

    public RadarRenderer(AppConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    // =========================================================================
    // 布局
    // =========================================================================

    /// <summary>
    /// 计算一次绘制的几何参数（对应 renderer.make_layout）。
    /// 比例尺 = (2 ^ scaleIndex) * base，base 为 25 km / 12.5 nm。
    /// </summary>
    public RadarLayout MakeLayout(int width, int height, int mode, string displayMetric,
                                  int scaleIndex, double heading)
    {
        (bool headingUp, float centerYFactor) = ModeConfig(mode);

        // Python: base = 25 if display_metric == "km" else 12.5
        float baseDistance = displayMetric == "km" ? 25f : 12.5f;
        float scale = (float)Math.Pow(2.0, scaleIndex) * baseDistance;

        float centerX = width / 2f;
        float centerY = height / 2f * centerYFactor;

        // Python 用整数 // 取整（半径间隔必须落在整像素上），这里保持整数除法。
        int divisor = 2 * Constants.NumCircles + 1;
        float radiusInterval = mode == Constants.DisplayModeNgas
            ? Math.Min(width, height) / divisor
            : width / divisor;

        float maxRadius = Constants.NumCircles * radiusInterval;
        double headingOffset = headingUp ? heading : 0.0;

        return new RadarLayout
        {
            CenterX = centerX,
            CenterY = centerY,
            RadiusInterval = radiusInterval,
            MaxRadius = maxRadius,
            Scale = scale,
            HeadingOffset = headingOffset,
            HeadingUp = headingUp,
            ScaleIndex = scaleIndex,
        };
    }

    // =========================================================================
    // 主绘制入口
    // =========================================================================

    /// <summary>
    /// 统一的绘制入口（对应 renderer.render）：网格 → 本机 → 友机 → 敌机 → 牛眼。
    /// </summary>
    public void Render(Graphics g, int mode, OwnShipData plane,
                       IDictionary<int, EnemyContact> messages,
                       IDictionary<int, BullseyeContact> bullseyes,
                       IList<TeamMember> team, int width, int height,
                       int scaleIndex, string displayMetric, int? selectedKey)
    {
        if (g == null) throw new ArgumentNullException(nameof(g));
        if (plane == null) throw new ArgumentNullException(nameof(plane));
        if (string.IsNullOrEmpty(displayMetric)) displayMetric = "km";

        // 设置里的「雷达字号」：每次绘制前同步一次，改设置后下一帧立即生效
        FontCache.Scale = (float)_config.RadarFontScale;

        RadarLayout layout = MakeLayout(width, height, mode, displayMetric,
                                        scaleIndex, plane.Heading);

        GraphicsState state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // ---- 1. 网格 ----
            Grid.DrawRadarGrid(g, layout.CenterX, layout.CenterY, Constants.NumCircles,
                               layout.RadiusInterval, layout.MaxRadius, layout.HeadingOffset);

            // ---- 2. 本机标记 ----
            // 高度标签：CENTER_SA 用 8 点，其余 5 点（与 Python 版一致）
            float labelPointSize = mode == Constants.DisplayModeCenterSa ? 8f : 5f;
            DrawHeightLabel(g, layout.CenterX, layout.CenterY, plane.Y,
                            displayMetric, labelPointSize, mode);

            // 航向箭头：heading-up 模式下箭头固定朝上
            if (layout.HeadingUp)
                Grid.DrawAircraftArrow(g, layout.CenterX, layout.CenterY, 0.0,
                                       layout.RadiusInterval);
            else
                Grid.DrawAircraftArrow(g, layout.CenterX, layout.CenterY, plane.Heading,
                                       layout.RadiusInterval);

            // ---- 3. 友机 ----
            if (_config.ShowFriend)
                DrawFriends(g, layout, plane, team, displayMetric);

            // ---- 4. 敌机（BRA + 牛眼） ----
            if (_config.ShowEnemy)
            {
                DrawEnemies(g, layout, plane, messages, displayMetric, selectedKey);
                DrawBullseyes(g, layout, plane, bullseyes, displayMetric);
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    // =========================================================================
    // 飞行数据面板
    // =========================================================================

    /// <summary>
    /// 绘制飞行数据面板（对应 renderer.render_data_panel），显示本机关键飞行参数。
    /// </summary>
    /// <param name="displayMetric">"km" = 公制 / "nm" = 英制。</param>
    public void RenderDataPanel(Graphics g, OwnShipData plane, int width, int height,
                                string displayMetric)
    {
        if (g == null) throw new ArgumentNullException(nameof(g));
        if (plane == null) throw new ArgumentNullException(nameof(plane));

        FontCache.Scale = (float)_config.RadarFontScale;

        GraphicsState state = g.Save();
        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Python: is_metric = (display_metric == "km")
            bool isMetric = displayMetric == "km";

            // ---- 单位转换 ----
            double altBar = isMetric ? plane.AltBar : plane.AltBar * Constants.MToFt;
            double altRad = isMetric ? plane.AltRad : plane.AltRad * Constants.MToFt;
            double tas = isMetric
                ? plane.TrueAirSpeed * Constants.MpsToKmh
                : plane.TrueAirSpeed * Constants.MpsToKts;
            double ias = isMetric
                ? plane.IndicatedAirSpeed * Constants.MpsToKmh
                : plane.IndicatedAirSpeed * Constants.MpsToKts;
            string altUnit = isMetric ? "m" : "ft";
            string spdUnit = isMetric ? "km/h" : "kts";

            double pitch = plane.Pitch;   // 度，公/英制相同

            // ---- 标签与值 ----
            (string Label, string Value)[] rows =
            {
                ("海拔高度", altBar.ToString("F0", Inv) + " " + altUnit),
                ("雷达高度", altRad.ToString("F0", Inv) + " " + altUnit),
                ("俯仰", pitch.ToString("F1", Inv) + "°"),
                ("真空速", tas.ToString("F0", Inv) + " " + spdUnit),
                ("指示空速", ias.ToString("F0", Inv) + " " + spdUnit),
            };

            // ---- 面板尺寸与位置（居中） ----
            int panelW = Math.Min(300, width - 40);
            int rowH = 32;
            int titleH = 36;
            int paddingV = 16;
            int panelH = titleH + rows.Length * rowH + paddingV * 2;
            int panelX = (width - panelW) / 2;
            int panelY = (height - panelH) / 2;

            // ---- 面板背景 ----
            var panelRect = new RectangleF(panelX, panelY, panelW, panelH);
            using (var panelPath = RoundedRect(panelRect, 8f))
            using (var panelBrush = new SolidBrush(Color.FromArgb(210, 8, 16, 8)))
            using (var panelPen = new Pen(Color.FromArgb(180, 60, 140, 60)))
            {
                g.FillPath(panelBrush, panelPath);
                g.DrawPath(panelPen, panelPath);
            }

            // ---- 标题 ----
            Font titleFont = FontCache.GetFor("飞行数据", FontCache.FromPoints(13f), FontStyle.Bold);
            RadarText.DrawInRect(g, "飞行数据", titleFont, Color.FromArgb(180, 255, 180),
                                 new RectangleF(panelX, panelY + 8, panelW, titleH),
                                 StringAlignment.Center, StringAlignment.Center);

            // ---- 分隔线 ----
            int lineY = panelY + titleH + 4;
            using (var linePen = new Pen(Color.FromArgb(120, 60, 140, 60)))
            {
                g.DrawLine(linePen, panelX + 20, lineY, panelX + panelW - 20, lineY);
            }

            // ---- 数据行 ----
            Font labelFont = FontCache.GetFor("海拔高度", FontCache.FromPoints(10f));
            Font valueFont = FontCache.GetFor("0", FontCache.FromPoints(11f), FontStyle.Bold);

            for (int i = 0; i < rows.Length; i++)
            {
                float ry = panelY + titleH + paddingV + i * rowH;

                // 标签（左侧，浅灰绿）
                RadarText.DrawInRect(g, rows[i].Label, labelFont,
                                     Color.FromArgb(140, 200, 140),
                                     new RectangleF(panelX + 24, ry,
                                                    (int)(panelW * 0.42f), rowH),
                                     StringAlignment.Near, StringAlignment.Center);

                // 值（右侧，亮白绿）
                RadarText.DrawInRect(g, rows[i].Value, valueFont,
                                     Color.FromArgb(220, 255, 220),
                                     new RectangleF((int)(panelX + panelW * 0.44f), ry,
                                                    (int)(panelW * 0.52f - 24), rowH),
                                     StringAlignment.Far, StringAlignment.Center);
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    // =========================================================================
    // 点击命中
    // =========================================================================

    /// <summary>
    /// 点击命中测试（复刻 radar_widget.select_at）：返回点击位置最近的敌机
    /// <see cref="EnemyContact.Key"/>，阈值（14 px）内没有则返回 null。
    ///
    /// 注意：这里与 <c>select_at</c> 一样只遍历 BRA 敌情，不做 times/source 降噪过滤，
    /// 也不用牛眼数据——所有已显示（或已淡出但仍在字典里）的标记都可被点中。
    /// </summary>
    public int? HitTest(float x, float y, int mode, OwnShipData plane,
                        IDictionary<int, EnemyContact> messages,
                        IDictionary<int, BullseyeContact> bullseyes,
                        IList<TeamMember> team, int width, int height,
                        int scaleIndex, string displayMetric)
    {
        if (messages == null) return null;
        if (string.IsNullOrEmpty(displayMetric)) displayMetric = "km";

        RadarLayout layout = MakeLayout(width, height, mode, displayMetric,
                                        scaleIndex, plane?.Heading ?? 0.0);

        int? bestKey = null;
        double bestDist = HitRadiusPx;   // 阈值本身不含在内（与 Python 的 < 一致）

        foreach (KeyValuePair<int, EnemyContact> pair in messages)
        {
            if (!TryProject(pair.Value, plane, layout, displayMetric, out float px, out float py))
                continue;

            double dx = px - x;
            double dy = py - y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < bestDist)
            {
                bestKey = pair.Key;
                bestDist = dist;
            }
        }

        return bestKey;
    }

    /// <summary>
    /// 把一条敌情投影成屏幕坐标；超出量程返回 false（对应 renderer.project）。
    /// 与 <see cref="Aircraft.DrawEnemyPlane"/> 使用同一套公式。
    /// </summary>
    private static bool TryProject(EnemyContact msg, OwnShipData plane, RadarLayout layout,
                                   string displayMetric, out float screenX, out float screenY)
    {
        screenX = 0f;
        screenY = 0f;
        if (msg == null) return false;

        double planeX = plane?.X ?? 0.0;
        double planeZ = plane?.Z ?? 0.0;

        double dx = msg.X - planeX;
        double dz = msg.Z - planeZ;
        double distanceM = Math.Sqrt(dx * dx + dz * dz);
        double bearing = NormalizeDeg(Math.Atan2(dz, dx) * 180.0 / Math.PI);

        double distance = displayMetric == "nm"
            ? distanceM / Constants.NmToM
            : distanceM / Constants.KmToM;
        if (distance > layout.Scale) return false;

        double angle = (bearing + 90.0 - layout.HeadingOffset) * Math.PI / 180.0;
        double radius = distance / layout.Scale * layout.MaxRadius;

        screenX = (float)(layout.CenterX - radius * Math.Cos(angle));
        screenY = (float)(layout.CenterY - radius * Math.Sin(angle));
        return true;
    }

    // =========================================================================
    // 内部辅助
    // =========================================================================

    /// <summary>模式配置（对应 renderer._MODE_CONFIG 的 heading_up / center_y_factor）。</summary>
    private static (bool HeadingUp, float CenterYFactor) ModeConfig(int mode) => mode switch
    {
        Constants.DisplayModeSa => (true, 10f / 6f),
        Constants.DisplayModeCenterSa => (true, 1f),
        _ => (false, 1f),   // NGAS 及未知模式
    };

    /// <summary>本机高度标签：CENTER_SA 在左下，其余在右上；高度显示为千单位。</summary>
    private static void DrawHeightLabel(Graphics g, float cx, float cy, double altitudeM,
                                        string metric, float fontPointSize, int mode)
    {
        double h = metric == "nm"
            ? altitudeM / 1000.0 * Constants.MToFt
            : altitudeM / 1000.0;
        string text = h.ToString("F0", Inv);

        Font font = FontCache.GetFor(text, FontCache.FromPoints(fontPointSize), FontStyle.Bold);

        float x, y;
        if (mode == Constants.DisplayModeCenterSa)
        {
            x = (int)(cx - 8f);
            y = (int)(cy + 10f);
        }
        else
        {
            x = (int)(cx + 10f);
            y = (int)(cy - 10f);
        }

        RadarText.DrawBaseline(g, text, font, Constants.AltitudeLabelColor, x, y);
    }

    /// <summary>友机：按 show_friend_time 过滤过期目标后逐个绘制。</summary>
    private void DrawFriends(Graphics g, RadarLayout layout, OwnShipData plane,
                             IList<TeamMember> team, string displayMetric)
    {
        if (team == null || team.Count == 0) return;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (TeamMember member in team)
        {
            if (member == null) continue;
            if (now - member.Timestamp > _config.ShowFriendTime) continue;

            Aircraft.DrawFriendPlane(g, layout.CenterX, layout.CenterY, plane, member,
                                     layout.Scale, layout.RadiusInterval, layout.MaxRadius,
                                     layout.HeadingOffset, displayMetric);
        }
    }

    /// <summary>敌机（BRA）：OCR 路径保留 times &gt; 1 降噪，钩子文本可信，第一条就画。</summary>
    private void DrawEnemies(Graphics g, RadarLayout layout, OwnShipData plane,
                             IDictionary<int, EnemyContact> messages, string displayMetric,
                             int? selectedKey)
    {
        if (messages == null) return;

        foreach (KeyValuePair<int, EnemyContact> pair in messages)
        {
            EnemyContact msg = pair.Value;
            if (msg == null) continue;

            if (!string.Equals(msg.Source, "hook", StringComparison.Ordinal) && msg.Times <= 1)
                continue;

            var (distanceM, bearing) = Geo.CalculateBearingAndDistance(
                plane.X, plane.Z, msg.X, msg.Z);

            double distance = displayMetric == "nm"
                ? distanceM / Constants.NmToM
                : distanceM / Constants.KmToM;

            double altDisplay = ConvertAltitude(msg.EnemyAltitude,
                                                ResolveDataMetric(msg.DataMetric),
                                                displayMetric);

            int elapsed = ElapsedLevel(msg.TimeStamp);
            bool selected = selectedKey.HasValue && pair.Key == selectedKey.Value;

            Aircraft.DrawEnemyPlane(g, layout.CenterX, layout.CenterY, bearing, distance,
                                    msg, altDisplay, layout.Scale, layout.RadiusInterval,
                                    layout.MaxRadius, elapsed, layout.HeadingOffset, selected);
        }
    }

    /// <summary>牛眼敌机：times &lt; 1 的丢弃，其余与 BRA 同样的投影与标记。</summary>
    private void DrawBullseyes(Graphics g, RadarLayout layout, OwnShipData plane,
                               IDictionary<int, BullseyeContact> bullseyes, string displayMetric)
    {
        if (bullseyes == null) return;

        foreach (KeyValuePair<int, BullseyeContact> pair in bullseyes)
        {
            BullseyeContact msg = pair.Value;
            if (msg == null) continue;
            if (msg.Times < 1) continue;

            var (distanceM, bearing) = Geo.CalculateBearingAndDistance(
                plane.X, plane.Z, msg.X, msg.Z);

            double distance = displayMetric == "nm"
                ? distanceM / Constants.NmToM
                : distanceM / Constants.KmToM;

            double altDisplay = ConvertAltitude(msg.BullsEnemyAltitude,
                                                ResolveDataMetric(msg.DataMetric),
                                                displayMetric);

            int elapsed = ElapsedLevel(msg.TimeStamp);

            Aircraft.DrawBullseyePlane(g, layout.CenterX, layout.CenterY, bearing, distance,
                                       msg, altDisplay, layout.Scale, layout.RadiusInterval,
                                       layout.MaxRadius, elapsed, layout.HeadingOffset);
        }
    }

    /// <summary>
    /// 每条消息自己的原始单位；缺省回退全局配置（老数据兼容）。
    /// 对应 renderer._data_metric：非 km/nm 一律按 km。
    /// </summary>
    private string ResolveDataMetric(string contactMetric)
    {
        // Python: metric = msg.get("data_metric") or config.awacs_metric_unit
        string metric = string.IsNullOrEmpty(contactMetric)
            ? _config.AwacsMetricUnit
            : contactMetric;

        return metric == "km" || metric == "nm" ? metric : "km";
    }

    /// <summary>
    /// 高度值 → 显示用的千单位（千英尺或千米），对应 dcs.parser.convert_altitude。
    /// </summary>
    private static double ConvertAltitude(double value, string dataMetric, string displayMetric)
    {
        double valueKm = value / 1000.0;   // 原始值 → 千米

        if (displayMetric == "nm")
            return dataMetric == "nm" ? valueKm : valueKm * Constants.MToFt;

        return dataMetric == "nm" ? valueKm / Constants.MToFt : valueKm;
    }

    /// <summary>
    /// 时间衰减等级：<c>(now - timeStamp) // 10</c>，上限 6（对应 TIME_ELAPSE_MAX_LEVEL）。
    /// 用向下取整（而非 C# 的向零取整）保持与 Python <c>//</c> 一致。
    /// </summary>
    private static int ElapsedLevel(long timeStamp)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long delta = now - timeStamp;
        long level = delta >= 0
            ? delta / Constants.TimeElapseDivisor
            : -((-delta + Constants.TimeElapseDivisor - 1) / Constants.TimeElapseDivisor);

        if (level > Constants.TimeElapseMaxLevel) level = Constants.TimeElapseMaxLevel;
        return (int)level;
    }

    /// <summary>圆角矩形路径：GDI+ 没有 drawRoundedRect，用四段 90° 圆弧拼。</summary>
    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2f;

        path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();

        return path;
    }

    /// <summary>角度归一化到 [0, 360)。</summary>
    private static double NormalizeDeg(double degrees)
    {
        degrees %= 360.0;
        return degrees < 0.0 ? degrees + 360.0 : degrees;
    }
}

