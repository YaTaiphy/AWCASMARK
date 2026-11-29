using System.Drawing;
using System.Drawing.Text;

namespace AWCSMARK.Radar;

/// <summary>
/// 字体缓存（对应 radar/fontcache.py）。
///
/// 渲染每帧都会给每个标记设置字体，按 (字族, 字号, 字形) 缓存，避免高频分配。
/// 字号单位统一为“像素”：Qt 的 <c>QFont.setPointSize(n)</c> 在 96 DPI 下
/// 等于 <c>n * 96 / 72</c> 像素，移植时用 <see cref="FromPoints"/> 换算。
///
/// 注意：GDI+ 的 <see cref="Font"/> 只能指定一个字族。ASCII（呼号/方位/数字）
/// 用 Consolas；含中日韩字符的文本用 <see cref="GetFor"/> 自动回退到
/// “Microsoft YaHei”，对应 Python 版依赖 Qt 字体回退的行为。
/// 缓存中的 Font 与进程同生命周期，不逐个释放（与 Python 版一致）。
/// </summary>
public static class FontCache
{
    /// <summary>默认等宽字族（ASCII 文本）。</summary>
    public const string DefaultFamily = "Consolas";

    /// <summary>中文回退字族。</summary>
    public const string CjkFamily = "Microsoft YaHei";

    /// <summary>Qt 的逻辑 DPI（字号点 → 像素换算）。</summary>
    public const float Dpi = 96f;

    private static float _scale = 1f;

    /// <summary>
    /// 全局字号缩放（设置里的「雷达字号」）。改值会清空字体缓存，
    /// 避免旧字号一直留在缓存里。
    /// </summary>
    public static float Scale
    {
        get => _scale;
        set
        {
            float clamped = Math.Clamp(value, 0.7f, 2.0f);
            if (Math.Abs(clamped - _scale) < 0.001f) return;
            _scale = clamped;
            Clear();
        }
    }

    private static readonly Dictionary<(string Family, int SizeKey, int Style), Font> Cache = new();
    private static readonly object Gate = new();

    /// <summary>点字号 → 像素字号（96 DPI，含全局缩放）。</summary>
    public static float FromPoints(float pointSize) => pointSize * Scale * Dpi / 72f;

    /// <summary>
    /// 取一个 Consolas 字体。<paramref name="pixelSize"/> 为像素字号（em 高度）。
    /// 内部按 0.1 像素量化后缓存，与 fontcache.py 的 (point_size, bold) 键等价。
    /// </summary>
    public static Font Get(float pixelSize, FontStyle style = FontStyle.Regular)
        => GetCore(DefaultFamily, pixelSize, style);

    /// <summary>取一个中文回退字体（Microsoft YaHei），参数含义同 <see cref="Get"/>。</summary>
    public static Font GetCjk(float pixelSize, FontStyle style = FontStyle.Regular)
        => GetCore(CjkFamily, pixelSize, style);

    /// <summary>按文本内容自动选择字族：含 CJK 字符用 YaHei，否则用 Consolas。</summary>
    public static Font GetFor(string text, float pixelSize, FontStyle style = FontStyle.Regular)
        => ContainsCjk(text) ? GetCjk(pixelSize, style) : Get(pixelSize, style);

    /// <summary>文本是否含中日韩字符（含全角标点）。</summary>
    public static bool ContainsCjk(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
        {
            if (c >= '\u2E80' && c <= '\u9FFF') return true;   // CJK 部首 / 汉字 / 假名
            if (c >= '\uF900' && c <= '\uFAFF') return true;   // CJK 兼容汉字
            if (c >= '\u3000' && c <= '\u303F') return true;   // CJK 标点
            if (c >= '\uFF00' && c <= '\uFFEF') return true;   // 全角 / 半角形式
        }
        return false;
    }

    /// <summary>清空并释放缓存（仅测试用；正常渲染不需要调用）。</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            foreach (Font font in Cache.Values) font.Dispose();
            Cache.Clear();
        }
    }

    private static Font GetCore(string family, float pixelSize, FontStyle style)
    {
        if (pixelSize < 1f) pixelSize = 1f;

        int sizeKey = (int)MathF.Round(pixelSize * 10f);
        var key = (family, sizeKey, (int)style);

        lock (Gate)
        {
            if (Cache.TryGetValue(key, out Font cached)) return cached;

            Font font;
            try
            {
                font = new Font(family, pixelSize, style, GraphicsUnit.Pixel);
            }
            catch (ArgumentException)
            {
                // 系统缺字体时退到通用等宽/无衬线字族，绝不抛给渲染循环。
                FontFamily fallback = family == CjkFamily
                    ? FontFamily.GenericSansSerif
                    : FontFamily.GenericMonospace;
                font = new Font(fallback, pixelSize, style, GraphicsUnit.Pixel);
            }

            Cache[key] = font;
            return font;
        }
    }
}

/// <summary>
/// 文本绘制辅助：把 Qt 的 <c>QPainter.drawText()</c> 语义映射到 GDI+。
///
/// 关键差异：<c>QPainter.drawText(x, y, text)</c> 的 y 是 <b>基线</b>，
/// 而 <c>Graphics.DrawString(x, y)</c> 的 y 是行框顶部。这里用字体的
/// cell-ascent 反推基线（<c>baseline - ascent</c>），并使用
/// <see cref="StringFormat.GenericTypographic"/> 去掉 GDI+ 的默认内边距。
/// 受 ClearType 网格拟合影响，极少数情况下与原版差 1 像素。
/// </summary>
internal static class RadarText
{
    /// <summary>
    /// 缓存一个 GenericTypographic 的 StringFormat。
    /// 注意：<c>StringFormat.GenericTypographic</c> 每次访问都会 new 一个 GDI+ 原生对象，
    /// 写成 <c>new StringFormat(StringFormat.GenericTypographic)</c> 会把它悄悄漏掉
    /// （雷达每帧画几十条文字，久跑就是持续的原生内存增长）。
    /// </summary>
    private static readonly StringFormat Typographic = CreateTypographic();

    private static StringFormat CreateTypographic()
    {
        // 这个实例与进程同生命周期，不 Dispose；后续需要改对齐时从它复制
        return StringFormat.GenericTypographic;
    }

    /// <summary>像素字号字体中，行框顶部到基线的距离。</summary>
    internal static float Ascent(Font font)
    {
        FontFamily family = font.FontFamily;
        int em = family.GetEmHeight(font.Style);
        if (em <= 0) return font.Size;
        return font.Size * family.GetCellAscent(font.Style) / em;
    }

    /// <summary>以基线坐标绘制单行文本（等价 QPainter.drawText(x, y, text)）。</summary>
    internal static void DrawBaseline(Graphics g, string text, Font font, Color color,
                                      float x, float baselineY)
    {
        if (string.IsNullOrEmpty(text)) return;
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, baselineY - Ascent(font), Typographic);
    }

    /// <summary>在矩形内对齐绘制文本（等价 QPainter.drawText(rect, flags, text)）。</summary>
    internal static void DrawInRect(Graphics g, string text, Font font, Color color,
                                    RectangleF rect, StringAlignment horizontal,
                                    StringAlignment vertical)
    {
        if (string.IsNullOrEmpty(text)) return;
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(Typographic)
        {
            Alignment = horizontal,
            LineAlignment = vertical,
            Trimming = StringTrimming.None,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        };
        g.DrawString(text, font, brush, rect, format);
    }
}
