using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AWCSMARK.Ui;

/// <summary>
/// 深色主题：颜色常量 + 统一的按钮 / 复选框 / 下拉框 / 滑块 / 标签页样式工厂。
///
/// 视觉上等价于 Python 版 QSS：
/// <list type="bullet">
/// <item>窗口背景 #0a0a0a，工具栏 #141414，控件 #2a2a2a；</item>
/// <item>边框 #444，文字 #ccc，hover #3a3a3a，禁用文字 #666；</item>
/// <item>简要模式恢复按钮 / 杰哥面板各自有一套绿色调配色。</item>
/// </list>
/// GDI+ 没有圆角矩形与 QSS，所有圆角与配色都用 Paint 手绘，
/// 保证与 Qt 版的观感对齐（无法逐像素还原系统控件边框，见交付说明）。
/// </summary>
internal static class Theme
{
    // =========================================================================
    // 颜色（对应 Python 版 QSS 里的取值）
    // =========================================================================

    /// <summary>窗口背景 #0a0a0a。</summary>
    public static readonly Color WindowBackground = Color.FromArgb(0x0a, 0x0a, 0x0a);

    /// <summary>工具栏 / 状态栏背景 #141414。</summary>
    public static readonly Color ToolbarBackground = Color.FromArgb(0x14, 0x14, 0x14);

    /// <summary>控件背景 #2a2a2a。</summary>
    public static readonly Color ControlBackground = Color.FromArgb(0x2a, 0x2a, 0x2a);

    /// <summary>hover 背景 #3a3a3a。</summary>
    public static readonly Color ControlHover = Color.FromArgb(0x3a, 0x3a, 0x3a);

    /// <summary>按下/选中背景（比 hover 略深）。</summary>
    public static readonly Color ControlPressed = Color.FromArgb(0x32, 0x32, 0x32);

    /// <summary>控件边框 #444。</summary>
    public static readonly Color BorderColor = Color.FromArgb(0x44, 0x44, 0x44);

    /// <summary>文字 #ccc。</summary>
    public static readonly Color TextColor = Color.FromArgb(0xcc, 0xcc, 0xcc);

    /// <summary>次要/说明文字 #999。</summary>
    public static readonly Color CaptionColor = Color.FromArgb(0x99, 0x99, 0x99);

    /// <summary>禁用文字 #666。</summary>
    public static readonly Color DisabledText = Color.FromArgb(0x66, 0x66, 0x66);

    /// <summary>设置对话框背景 #1a1a1a。</summary>
    public static readonly Color DialogBackground = Color.FromArgb(0x1a, 0x1a, 0x1a);

    /// <summary>输入框背景 #252525。</summary>
    public static readonly Color InputBackground = Color.FromArgb(0x25, 0x25, 0x25);

    /// <summary>输入框文字 #ddd。</summary>
    public static readonly Color InputText = Color.FromArgb(0xdd, 0xdd, 0xdd);

    /// <summary>分组框边框 #333。</summary>
    public static readonly Color GroupBorder = Color.FromArgb(0x33, 0x33, 0x33);

    /// <summary>强调绿 #00cc77（选中的标签页 / 服务可用）。</summary>
    public static readonly Color AccentGreen = Color.FromArgb(0x00, 0xcc, 0x77);

    /// <summary>透明度滑块强调色 #5a8aba。</summary>
    public static readonly Color OpacityAccent = Color.FromArgb(0x5a, 0x8a, 0xba);

    /// <summary>比例尺滑块强调色 #c08030。</summary>
    public static readonly Color ScaleAccent = Color.FromArgb(0xc0, 0x80, 0x30);

    /// <summary>比例尺标签文字 #ffcc66。</summary>
    public static readonly Color ScaleLabelColor = Color.FromArgb(0xff, 0xcc, 0x66);

    // =========================================================================
    // 字体
    // =========================================================================

    /// <summary>界面主字体（Qt 默认 9pt ≈ 12px）。</summary>
    public static readonly Font UiFont = CreateFont(9f, FontStyle.Regular);

    /// <summary>说明文字字体（QSS font-size: 11px）。</summary>
    public static readonly Font CaptionFont = CreateFont(8.25f, FontStyle.Regular);

    private static Font CreateFont(float points, FontStyle style)
    {
        // 中文界面：优先雅黑，缺失时回退到系统默认字体（不抛异常）。
        try
        {
            return new Font("Microsoft YaHei UI", points, style);
        }
        catch (ArgumentException)
        {
            return new Font(FontFamily.GenericSansSerif, points, style);
        }
    }

    // =========================================================================
    // 控件工厂
    // =========================================================================

    /// <summary>普通按钮：背景 #2a2a2a、文字 #ccc、边框 #444、hover #3a3a3a。</summary>
    public static ThemeButton MakeButton(string text, int width = 0)
    {
        var button = new ThemeButton(text, ControlBackground, TextColor, BorderColor, ControlHover,
                                     DisabledText, GroupBorder, ControlPressed)
        {
            Font = UiFont,
            AutoSize = false,
            Height = 24,
        };
        if (width > 0) button.Width = width;
        else button.Width = MeasureButtonWidth(text);
        return button;
    }

    /// <summary>按钮宽度：文字宽 + 24px 内边距（QSS padding: 4px 12px），最小 48。</summary>
    public static int MeasureButtonWidth(string text, float fontSize = 9f)
    {
        int textWidth = TextRenderer.MeasureText(text, CreateFont(fontSize, FontStyle.Regular)).Width;
        return Math.Max(48, textWidth + 24);
    }

    /// <summary>工具栏按钮（与普通按钮同款，高度固定 24）。</summary>
    public static ThemeButton MakeToolbarButton(string text) => MakeButton(text);

    /// <summary>简要模式右上角「恢复」按钮：背景 rgba(40,40,40)、文字 #aaa、边框 #555。</summary>
    public static ThemeButton MakeCompactRestoreButton()
    {
        return new ThemeButton("恢复", Color.FromArgb(0x28, 0x28, 0x28),
                               Color.FromArgb(0xaa, 0xaa, 0xaa),
                               Color.FromArgb(0x55, 0x55, 0x55),
                               Color.FromArgb(0x3c, 0x3c, 0x3c),
                               DisabledText, GroupBorder, Color.FromArgb(0x34, 0x34, 0x34))
        {
            Font = CreateFont(8.25f, FontStyle.Regular),
            AutoSize = false,
            Size = new Size(50, 24),
        };
    }

    /// <summary>杰哥面板按钮：深绿底 + 浅绿字（对应 jester_panel 的 QSS）。</summary>
    public static ThemeButton MakeJesterButton(string text)
    {
        return new ThemeButton(text, Color.FromArgb(35, 60, 45),
                               Color.FromArgb(0xd8, 0xf0, 0xe0),
                               Color.FromArgb(0x3f, 0x7a, 0x55),
                               Color.FromArgb(55, 95, 70),
                               Color.FromArgb(0x5c, 0x6e, 0x63),
                               Color.FromArgb(0x33, 0x44, 0x3a),
                               Color.FromArgb(25, 45, 34))
        {
            Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular, GraphicsUnit.Pixel),
            AutoSize = false,
            Height = 20,
        };
    }

    /// <summary>复选框（自绘：方块 + 勾，颜色对应 QSS 的 #ccc 文字）。</summary>
    public static ThemeCheckBox MakeCheckBox(string text, Color? background = null)
    {
        return new ThemeCheckBox(text)
        {
            Font = UiFont,
            BackColor = background ?? Color.FromArgb(0x12, 0x12, 0x12),
        };
    }

    /// <summary>下拉框（自绘选项：深色背景 + 浅色文字）。</summary>
    public static ThemeComboBox MakeComboBox(int width)
    {
        return new ThemeComboBox
        {
            Font = UiFont,
            Width = width,
            Height = 22,
        };
    }

    /// <summary>输入框（深色背景 + 浅色文字；WinForms 无法自绘边框，用 FixedSingle）。</summary>
    public static TextBox MakeTextBox()
    {
        return new TextBox
        {
            Font = UiFont,
            BackColor = InputBackground,
            ForeColor = InputText,
            BorderStyle = BorderStyle.FixedSingle,
            Height = 24,
        };
    }

    /// <summary>普通文字标签。</summary>
    public static Label MakeLabel(string text, Color color, float fontSize = 9f, FontStyle style = FontStyle.Regular)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            Font = CreateFont(fontSize, style),
            ForeColor = color,
            BackColor = Color.Transparent,
            UseCompatibleTextRendering = false,
        };
    }

    /// <summary>说明文字标签（#999，11px）。</summary>
    public static Label MakeCaption(string text) => MakeLabel(text, CaptionColor, 8.25f);

    /// <summary>分组框（#333 边框、#aaa 标题）。</summary>
    public static GroupBox MakeGroupBox(string title, int height)
    {
        return new GroupBox
        {
            Text = title,
            Font = UiFont,
            ForeColor = Color.FromArgb(0xaa, 0xaa, 0xaa),
            BackColor = DialogBackground,
            Height = height,
            Padding = new Padding(8, 4, 8, 8),
            TabStop = false,
        };
    }

    /// <summary>竖直滑块（透明度 / 比例尺）。</summary>
    public static ThemeSlider MakeVerticalSlider(int minimum, int maximum, int value, Color accent,
                                                bool showTicks = false)
    {
        return new ThemeSlider
        {
            Orientation = Orientation.Vertical,
            Minimum = minimum,
            Maximum = maximum,
            Value = value,
            AccentColor = accent,
            ShowTicks = showTicks,
        };
    }

    /// <summary>水平滑块（简要模式底部比例尺）。</summary>
    public static ThemeSlider MakeHorizontalSlider(int minimum, int maximum, int value, Color accent)
    {
        return new ThemeSlider
        {
            Orientation = Orientation.Horizontal,
            Minimum = minimum,
            Maximum = maximum,
            Value = value,
            AccentColor = accent,
        };
    }

    // =========================================================================
    // 绘制辅助
    // =========================================================================

    /// <summary>圆角矩形路径（GDI+ 没有现成 API）。</summary>
    public static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));

        if (d <= 0f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    /// <summary>填充圆角矩形。</summary>
    public static void FillRounded(Graphics g, RectangleF rect, float radius, Color color)
    {
        using GraphicsPath path = RoundedRect(rect, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    /// <summary>描边圆角矩形。</summary>
    public static void DrawRounded(Graphics g, RectangleF rect, float radius, Color color, float width = 1f)
    {
        using GraphicsPath path = RoundedRect(rect, radius);
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    /// <summary>按 alpha 把颜色合成到目标背景上（用于近似 Qt 的半透明 QSS 颜色）。</summary>
    public static Color Blend(Color color, double alpha, Color background)
    {
        double a = Math.Clamp(alpha, 0.0, 1.0);
        return Color.FromArgb(
            (int)Math.Round(color.R * a + background.R * (1 - a)),
            (int)Math.Round(color.G * a + background.G * (1 - a)),
            (int)Math.Round(color.B * a + background.B * (1 - a)));
    }

    // =========================================================================
    // DPI 缩放
    // =========================================================================

    /// <summary>
    /// 当前控件的 DPI 缩放系数（96 DPI = 1.0）。
    /// 布局尺寸按“逻辑像素”书写，运行时换算成设备像素，保证 125% / 150% 缩放下
    /// 与 Qt 版的 device-independent px 表现一致。
    /// </summary>
    public static float ScaleFactor(Control control) => (control?.DeviceDpi ?? 96) / 96f;

    /// <summary>逻辑像素 → 设备像素。</summary>
    public static int Scale(Control control, int logical)
    {
        return (int)Math.Round(logical * ScaleFactor(control));
    }
}

/// <summary>
/// 扁平按钮：QSS 里 QPushButton 的等价实现（背景 / hover / 按下 / 禁用四态）。
/// WinForms 的 FlatStyle.Flat 在部分版本上 hover 不稳定，这里显式处理鼠标状态。
/// </summary>
internal sealed class ThemeButton : Button
{
    private readonly Color _normal;
    private readonly Color _hover;
    private readonly Color _pressed;
    private readonly Color _fore;
    private readonly Color _border;
    private readonly Color _disabledFore;
    private readonly Color _disabledBorder;

    public ThemeButton(string text, Color normal, Color fore, Color border, Color hover,
                       Color disabledFore, Color disabledBorder, Color pressed)
    {
        Text = text;
        _normal = normal;
        _hover = hover;
        _pressed = pressed;
        _fore = fore;
        _border = border;
        _disabledFore = disabledFore;
        _disabledBorder = disabledBorder;

        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 1;
        FlatAppearance.BorderColor = border;
        FlatAppearance.MouseOverBackColor = hover;
        FlatAppearance.MouseDownBackColor = pressed;
        BackColor = normal;
        ForeColor = fore;
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (Enabled) BackColor = _hover;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        BackColor = Enabled ? _normal : BackColor;
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        base.OnMouseDown(mevent);
        if (mevent.Button == MouseButtons.Left && Enabled) BackColor = _pressed;
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        base.OnMouseUp(mevent);
        if (!Enabled) return;
        BackColor = ClientRectangle.Contains(mevent.Location) ? _hover : _normal;
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        BackColor = _normal;
        ForeColor = Enabled ? _fore : _disabledFore;
        FlatAppearance.BorderColor = Enabled ? _border : _disabledBorder;
    }
}

/// <summary>
/// 自绘复选框：14px 方块 + 勾，文字 #ccc。
/// Qt 的 QCheckBox 在深色主题下也用同一套视觉语言，这里手绘以保证配色一致。
/// </summary>
internal sealed class ThemeCheckBox : CheckBox
{
    /// <summary>方块边长（逻辑像素，QSS 的 checkbox indicator 13px）。</summary>
    private const int BoxSizeLogical = 13;

    private bool _hover;

    /// <summary>方块边长（设备像素）。</summary>
    private int BoxSize => Theme.Scale(this, BoxSizeLogical);

    public ThemeCheckBox(string text)
    {
        Text = text;
        AutoSize = true;
        ForeColor = Theme.TextColor;
        BackColor = Color.FromArgb(0x12, 0x12, 0x12);
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int box = BoxSize;
        int textWidth = TextRenderer.MeasureText(Text ?? "", Font).Width;
        int height = Math.Max(Theme.Scale(this, 18), Font.Height + Theme.Scale(this, 4));
        return new Size(box + Theme.Scale(this, 5) + textWidth + Theme.Scale(this, 8), height);
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        base.OnCheckedChanged(e);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hover = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        Graphics g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        // ---- 背景：对应 QSS background: rgba(20,20,20,160); border-radius: 2px ----
        using (var background = new SolidBrush(BackColor))
            g.FillRectangle(background, ClientRectangle);

        int boxSize = BoxSize;
        int boxX = Theme.Scale(this, 1);
        int boxY = (Height - boxSize) / 2;
        int gap = Theme.Scale(this, 5);

        Color boxFill = _hover ? Theme.ControlHover : Theme.ControlBackground;
        Color border = Theme.BorderColor;
        using (var fill = new SolidBrush(Enabled ? boxFill : Theme.WindowBackground))
        using (var pen = new Pen(Enabled ? border : Theme.GroupBorder))
        {
            g.FillRectangle(fill, boxX, boxY, boxSize, boxSize);
            g.DrawRectangle(pen, boxX, boxY, boxSize, boxSize);
        }

        if (Checked)
        {
            // 勾：两点折线（比画 "✓" 字体更可控）
            Color tickColor = Enabled ? Color.FromArgb(0xe6, 0xe6, 0xe6) : Theme.DisabledText;
            float unit = boxSize / 13f;
            using var tickPen = new Pen(tickColor, Math.Max(1.5f, 2f * unit))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            g.DrawLines(tickPen, new[]
            {
                new PointF(boxX + 3f * unit, boxY + 6.5f * unit),
                new PointF(boxX + 5.5f * unit, boxY + 9.5f * unit),
                new PointF(boxX + 10.5f * unit, boxY + 3.5f * unit),
            });
        }

        Rectangle textRect = new(boxX + boxSize + gap, 0,
                                 Math.Max(0, Width - (boxX + boxSize + gap)), Height);
        TextRenderer.DrawText(g, Text ?? "", Font, textRect,
                              Enabled ? ForeColor : Theme.DisabledText,
                              TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                              TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>
/// 自绘下拉框：深色弹层 + 浅色文字（对应 QSS QComboBox）。
/// 系统箭头按钮无法完全重绘，保留 FlatStyle.Flat 的深色箭头区域。
/// </summary>
internal sealed class ThemeComboBox : ComboBox
{
    private const int WmPaint = 0x000F;

    public ThemeComboBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.ControlBackground;
        ForeColor = Theme.TextColor;
        IntegralHeight = false;
        ItemHeight = Font.Height + 4;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);

        // 系统箭头按钮永远是浅色的，这里在系统绘制之后再盖一层深色箭头（对应 QSS 的深色下拉框）
        if (m.Msg == WmPaint) PaintArrow();
    }

    private void PaintArrow()
    {
        if (!IsHandleCreated || Width <= 0 || Height <= 0) return;

        int arrowWidth = Math.Min(Width / 2, Theme.Scale(this, 18));
        var arrowRect = new Rectangle(Width - arrowWidth, 1, arrowWidth - 2, Math.Max(1, Height - 3));

        using Graphics g = CreateGraphics();
        using (var background = new SolidBrush(Theme.ControlBackground))
            g.FillRectangle(background, arrowRect);

        using (var border = new Pen(Theme.BorderColor))
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

        float centerX = arrowRect.X + arrowRect.Width / 2f;
        float centerY = arrowRect.Y + arrowRect.Height / 2f;
        float halfWidth = Theme.Scale(this, 4);
        float halfHeight = Theme.Scale(this, 2);
        using var arrowBrush = new SolidBrush(Theme.TextColor);
        g.FillPolygon(arrowBrush, new[]
        {
            new PointF(centerX - halfWidth, centerY - halfHeight),
            new PointF(centerX + halfWidth, centerY - halfHeight),
            new PointF(centerX, centerY + halfHeight),
        });
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0)
        {
            e.DrawBackground();
            return;
        }

        bool selected = (e.State & DrawItemState.Selected) != 0;
        Color background = selected ? Theme.AccentGreen : Theme.InputBackground;
        Color foreground = selected ? Color.White : Theme.InputText;

        using (var brush = new SolidBrush(background))
            e.Graphics.FillRectangle(brush, e.Bounds);

        string text = GetItemText(Items[e.Index]);
        var textRect = new Rectangle(e.Bounds.X + 4, e.Bounds.Y,
                                     Math.Max(0, e.Bounds.Width - 6), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, text, Font, textRect, foreground,
                              TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                              TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>
/// 自绘滑块（QSS 里的 QSlider）：4px 圆角槽 + 14px 手柄 + 半透明已选段。
/// 竖直方向值向上增大（与 Qt 默认一致），水平方向向右增大。
/// </summary>
internal sealed class ThemeSlider : Control
{
    private int _minimum;
    private int _maximum = 100;
    private int _value;
    private bool _dragging;

    /// <summary>槽的宽度（竖直）/高度（水平），对应 QSS width: 4px（逻辑像素）。</summary>
    private const int GrooveThicknessLogical = 4;

    /// <summary>手柄长度，对应 QSS height: 14px（逻辑像素）。</summary>
    private const int HandleLengthLogical = 14;

    private int GrooveThickness => Theme.Scale(this, GrooveThicknessLogical);

    private int HandleLength => Theme.Scale(this, HandleLengthLogical);

    public ThemeSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        // 控件叠在雷达上：子控件无法真正透明，用与雷达底色相同的纯黑，视觉上等同透明
        BackColor = Color.Black;
        ForeColor = Theme.ScaleAccent;
        TabStop = true;
    }

    public event EventHandler ValueChanged;

    /// <summary>槽颜色（QSS rgba(50,50,50,160) → 合成到黑底后约 #202020）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public Color GrooveColor { get; set; } = Color.FromArgb(0x32, 0x32, 0x32);

    /// <summary>手柄与已选段颜色。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public Color AccentColor { get; set; } = Theme.ScaleAccent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public Orientation Orientation { get; set; } = Orientation.Vertical;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public bool ShowTicks { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int Minimum
    {
        get => _minimum;
        set
        {
            _minimum = value;
            if (_maximum < _minimum) _maximum = _minimum;
            Value = _value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int Maximum
    {
        get => _maximum;
        set
        {
            _maximum = Math.Max(value, _minimum);
            Value = _value;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, _minimum, _maximum);
            if (clamped == _value) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // 背景（子控件无法真透明，用雷达底色铺满，避免残影）
        using (var background = new SolidBrush(BackColor))
            g.FillRectangle(background, ClientRectangle);

        if (Orientation == Orientation.Vertical) PaintVertical(g);
        else PaintHorizontal(g);
    }

    private void PaintVertical(Graphics g)
    {
        float centerX = Width / 2f;
        float top = HandleLength / 2f;
        float bottom = Height - HandleLength / 2f;
        if (bottom <= top) return;

        // 槽
        var groove = new RectangleF(centerX - GrooveThickness / 2f, top, GrooveThickness, bottom - top);
        Theme.FillRounded(g, groove, GrooveThickness / 2f, GrooveColor);

        // 手柄位置：值向上增大
        float fraction = Fraction();
        float handleCenter = bottom - fraction * (bottom - top);

        // 已选段（从手柄到最小值一端，对应 QSS sub-page）
        if (handleCenter < bottom - 1f)
        {
            var sub = new RectangleF(centerX - GrooveThickness / 2f, handleCenter,
                                     GrooveThickness, bottom - handleCenter);
            Theme.FillRounded(g, sub, GrooveThickness / 2f,
                              Color.FromArgb(100, AccentColor));
        }

        // 刻度（比例尺滑块用）
        if (ShowTicks && _maximum > _minimum)
        {
            int steps = _maximum - _minimum;
            float tickStart = centerX + Theme.Scale(this, 4);
            float tickEnd = centerX + Theme.Scale(this, 7);
            using var tickPen = new Pen(Color.FromArgb(0x66, 0x66, 0x66));
            for (int i = 0; i <= steps; i++)
            {
                float y = bottom - (float)i / steps * (bottom - top);
                g.DrawLine(tickPen, tickStart, y, tickEnd, y);
            }
        }

        // 手柄（QSS: 14px 高、圆角 3px、宽出槽 4px）
        float radius = Theme.Scale(this, 3);
        float handleWidth = Math.Min(Width - 2f, Theme.Scale(this, 12));
        var handle = new RectangleF(centerX - handleWidth / 2f, handleCenter - HandleLength / 2f,
                                    handleWidth, HandleLength);
        Theme.FillRounded(g, handle, radius, AccentColor);

        if (Focused)
        {
            Theme.DrawRounded(g, handle, radius, Color.FromArgb(0xcc, 0xcc, 0xcc));
        }
    }

    private void PaintHorizontal(Graphics g)
    {
        float centerY = Height / 2f;
        float left = HandleLength / 2f;
        float right = Width - HandleLength / 2f;
        if (right <= left) return;

        var groove = new RectangleF(left, centerY - GrooveThickness / 2f, right - left, GrooveThickness);
        Theme.FillRounded(g, groove, GrooveThickness / 2f, GrooveColor);

        float fraction = Fraction();
        float handleCenter = left + fraction * (right - left);

        if (handleCenter > left + 1f)
        {
            var sub = new RectangleF(left, centerY - GrooveThickness / 2f,
                                     handleCenter - left, GrooveThickness);
            Theme.FillRounded(g, sub, GrooveThickness / 2f, Color.FromArgb(120, AccentColor));
        }

        float radius = Theme.Scale(this, 3);
        var handle = new RectangleF(handleCenter - HandleLength / 2f, centerY - HandleLength / 2f,
                                    HandleLength, HandleLength);
        Theme.FillRounded(g, handle, radius, AccentColor);

        if (Focused)
        {
            Theme.DrawRounded(g, handle, radius, Color.FromArgb(0xcc, 0xcc, 0xcc));
        }
    }

    private float Fraction()
    {
        if (_maximum <= _minimum) return 0f;
        return (float)(_value - _minimum) / (_maximum - _minimum);
    }

    // ---- 鼠标 / 键盘 ------------------------------------------------------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        Focus();
        _dragging = true;
        Capture = true;
        SetValueFromPoint(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) SetValueFromPoint(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        _dragging = false;
        Capture = false;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Value += e.Delta > 0 ? 1 : -1;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Up:
            case Keys.Right:
                Value += 1;
                e.Handled = true;
                break;
            case Keys.Down:
            case Keys.Left:
                Value -= 1;
                e.Handled = true;
                break;
            case Keys.Home:
                Value = _minimum;
                e.Handled = true;
                break;
            case Keys.End:
                Value = _maximum;
                e.Handled = true;
                break;
        }
    }

    private void SetValueFromPoint(Point point)
    {
        float fraction;
        if (Orientation == Orientation.Vertical)
        {
            float top = HandleLength / 2f;
            float bottom = Height - HandleLength / 2f;
            if (bottom <= top) return;
            fraction = (bottom - point.Y) / (bottom - top);
        }
        else
        {
            float left = HandleLength / 2f;
            float right = Width - HandleLength / 2f;
            if (right <= left) return;
            fraction = (point.X - left) / (right - left);
        }

        fraction = Math.Clamp(fraction, 0f, 1f);
        Value = _minimum + (int)Math.Round(fraction * (_maximum - _minimum));
    }
}

/// <summary>
/// 简要模式右下角尺寸手柄（对应 QSizeGrip）：拖动改变窗口大小（右下角）。
/// </summary>
internal sealed class ThemeSizeGrip : Control
{
    private bool _dragging;
    private Point _startCursor;
    private Size _startSize;

    public ThemeSizeGrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(Theme.Scale(this, 16), Theme.Scale(this, 16));
        Cursor = Cursors.SizeNWSE;
        BackColor = Color.FromArgb(0x3c, 0x3c, 0x3c);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        using var pen = new Pen(Color.FromArgb(0x88, 0x88, 0x88));
        // 三道斜线（Qt 尺寸手柄的观感）
        float step = Theme.Scale(this, 4);
        float edge = Theme.Scale(this, 2);
        for (int i = 1; i <= 3; i++)
        {
            g.DrawLine(pen, Width - step * i, Height - edge, Width - edge, Height - step * i);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _startCursor = Cursor.Position;
        Form form = FindForm();
        if (form != null) _startSize = form.Size;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;

        Form form = FindForm();
        if (form == null) return;

        Point now = Cursor.Position;
        int width = Math.Max(200, _startSize.Width + (now.X - _startCursor.X));
        int height = Math.Max(150, _startSize.Height + (now.Y - _startCursor.Y));
        form.Size = new Size(width, height);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        _dragging = false;
        Capture = false;
    }
}

/// <summary>
/// 深色标签栏（设置对话框的「基本 / 功能 / 服务器」三个标签页）。
/// WinForms 的 TabControl 无法把标签条完全深色化，这里自绘一条标签栏，
/// 交互（点击切换、选中绿线）与 Qt 版 QTabBar 一致。
/// </summary>
internal sealed class ThemeTabBar : Control
{
    private readonly List<string> _titles = new();
    private int _selectedIndex;
    private int _hoverIndex = -1;

    /// <summary>每个标签的水平内边距（QSS padding: 6px 14px，逻辑像素）。</summary>
    private const int TabPaddingLogical = 14;

    /// <summary>标签高度（QSS 6px 上下内边距 + 文字，逻辑像素）。</summary>
    private const int TabHeightLogical = 30;

    private int TabPadding => Theme.Scale(this, TabPaddingLogical);

    private int TabHeight => Theme.Scale(this, TabHeightLogical);

    public ThemeTabBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.DialogBackground;
        Font = Theme.UiFont;
        Height = TabHeight;
    }

    public event EventHandler SelectedIndexChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int clamped = _titles.Count == 0 ? -1 : Math.Clamp(value, 0, _titles.Count - 1);
            if (clamped == _selectedIndex) return;
            _selectedIndex = clamped;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void AddTab(string title)
    {
        _titles.Add(title ?? "");
        if (_selectedIndex < 0) _selectedIndex = 0;
        Invalidate();
    }

    /// <summary>第 i 个标签的矩形（供绘制与命中）。</summary>
    public Rectangle GetTabRect(int index)
    {
        int x = 0;
        for (int i = 0; i < _titles.Count; i++)
        {
            int width = TextRenderer.MeasureText(_titles[i], Font).Width + TabPadding * 2;
            if (i == index) return new Rectangle(x, 0, width, Math.Min(TabHeight, Height));
            x += width + 1;   // QSS margin-right: 1px
        }
        return Rectangle.Empty;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        using (var background = new SolidBrush(BackColor))
            g.FillRectangle(background, ClientRectangle);

        for (int i = 0; i < _titles.Count; i++)
        {
            Rectangle rect = GetTabRect(i);
            bool selected = i == _selectedIndex;
            bool hover = i == _hoverIndex && !selected;

            Color background = selected ? Theme.ControlBackground
                              : hover ? Color.FromArgb(0x28, 0x28, 0x28)
                                      : Color.FromArgb(0x22, 0x22, 0x22);
            using (var brush = new SolidBrush(background))
                g.FillRectangle(brush, rect);

            using (var border = new Pen(Theme.GroupBorder))
                g.DrawRectangle(border, rect.X, rect.Y, rect.Width - 1, rect.Height - 1);

            if (selected)
            {
                using var underline = new Pen(Theme.AccentGreen, 2f);
                g.DrawLine(underline, rect.Left, rect.Bottom - 2, rect.Right - 1, rect.Bottom - 2);
            }

            Color textColor = selected ? Theme.AccentGreen
                                     : hover ? Theme.TextColor
                                             : Theme.CaptionColor;
            TextRenderer.DrawText(g, _titles[i], Font, rect, textColor,
                                  TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                                  TextFormatFlags.NoPrefix);
        }

        // 标签条下方的细分隔线
        using (var line = new Pen(Theme.GroupBorder))
            g.DrawLine(line, 0, Height - 1, Width, Height - 1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = HitTest(e.Location);
        if (index == _hoverIndex) return;
        _hoverIndex = index;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex < 0) return;
        _hoverIndex = -1;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        int index = HitTest(e.Location);
        if (index >= 0) SelectedIndex = index;
    }

    private int HitTest(Point point)
    {
        for (int i = 0; i < _titles.Count; i++)
        {
            if (GetTabRect(i).Contains(point)) return i;
        }
        return -1;
    }
}
