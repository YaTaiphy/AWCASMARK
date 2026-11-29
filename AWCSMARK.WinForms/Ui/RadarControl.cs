using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using AWCSMARK.Core;
using AWCSMARK.Radar;

namespace AWCSMARK.Ui;

/// <summary>
/// 雷达绘制控件（对应 Python 版 ui/radar_widget.py）。
///
/// 职责：
/// <list type="bullet">
/// <item>在自己的区域内调用 <see cref="RadarRenderer"/> 绘制雷达图 / 飞行数据面板；</item>
/// <item>普通模式：点击选中最近的敌机标记（阈值 14px，走 <see cref="RadarRenderer.HitTest"/>）；</item>
/// <item>简要模式：拖动背景 = 拖动窗口；贴边 8px = 拖动窗口边缘缩放。</item>
/// </list>
/// </summary>
public sealed class RadarControl : Control
{
    /// <summary>点击命中半径（像素），对应 radar_widget.HIT_RADIUS_PX。</summary>
    public const int HitRadiusPx = 14;

    /// <summary>拖动判定阈值（逻辑像素，Qt manhattanLength &gt; 4）。</summary>
    private const int DragThresholdLogical = 4;

    private readonly AppConfig _config;
    private readonly RadarRenderer _renderer;

    // ---- 鼠标状态（简要模式拖动 / 边缘缩放） ----
    private Point? _pressGlobal;      // 按下时的全局（屏幕）坐标
    private Point _dragOrigin;        // 按下时的窗口位置
    private bool _dragging;           // 是否已越过拖动阈值
    private string _resizeEdge;       // 'n','s','e','w','ne','nw','se','sw'
    private Rectangle _resizeGeom;    // 开始缩放时的窗口矩形
    private Point _resizeStart;       // 开始缩放时的全局坐标

    public RadarControl(AppConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _renderer = new RadarRenderer(_config);

        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        // Python 版把 palette Window 设成纯黑，避免透明背景导致看不见
        BackColor = Color.Black;
        ForeColor = Color.White;
        TabStop = false;
        Cursor = Cursors.Cross;
    }

    // =========================================================================
    // 数据属性（由 MainForm 在刷新时写入，对应 RadarWidget.update_data）
    // =========================================================================

    /// <summary>本机状态。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public OwnShipData Plane { get; set; } = new() { Heading = 270, Y = 2000 };

    /// <summary>BRA 敌情（message_dic）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public Dictionary<int, EnemyContact> Messages { get; set; } = new();

    /// <summary>牛眼敌情（bullseye_dic）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public Dictionary<int, BullseyeContact> Bullseyes { get; set; } = new();

    /// <summary>队友列表。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public IList<TeamMember> Team { get; set; } = new List<TeamMember>();

    /// <summary>显示模式：0 = 中心绝对（北向上），1 = 底部中心，2 = 中心机头向上。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int DisplayMode { get; set; }

    /// <summary>比例尺索引 0..3。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int ScaleIndex { get; set; }

    /// <summary>是否显示飞行数据面板（对应 show_data_panel）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public bool ShowDataPanel { get; set; }

    /// <summary>当前选中的敌机 key（message_dic 的 key）。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public int? SelectedKey { get; set; }

    /// <summary>简要模式：拖动背景 = 拖动窗口，贴边 = 缩放窗口。</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    [Browsable(false)]
    public bool CompactMode { get; set; }

    /// <summary>点击选中（未命中时为 null）。对应 contact_selected。</summary>
    public event EventHandler<int?> ContactSelected;

    /// <summary>共用的渲染器（主窗口用它算杰哥浮层位置）。</summary>
    public RadarRenderer Renderer => _renderer;

    /// <summary>贴边判定阈值（设备像素，8 逻辑像素 × DPI）。</summary>
    private int ResizeMarginPx => Theme.Scale(this, CompactGeometry.ResizeMargin);

    // =========================================================================
    // 点击命中
    // =========================================================================

    /// <summary>
    /// 返回点击位置最近的敌机 key（阈值内），否则 null。对应 radar_widget.select_at。
    /// </summary>
    public int? SelectAt(float x, float y)
    {
        return _renderer.HitTest(x, y, DisplayMode, Plane, Messages, Bullseyes, Team,
                                 Width, Height, ScaleIndex, _config.ShowMetrics);
    }

    // =========================================================================
    // 绘制
    // =========================================================================

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;

        // 纯黑底（对应 Qt palette Window = #000）
        using (var background = new SolidBrush(BackColor))
            g.FillRectangle(background, ClientRectangle);

        if (ShowDataPanel)
        {
            _renderer.RenderDataPanel(g, Plane, Width, Height, _config.ShowMetrics);
            return;
        }

        try
        {
            _renderer.Render(g, DisplayMode, Plane, Messages, Bullseyes, Team,
                             Width, Height, ScaleIndex, _config.ShowMetrics, SelectedKey);
        }
        catch (Exception ex)
        {
            // 单帧绘制失败不能拖垮整个界面（对应 Python 里 QPainter 异常的兜底）
            Log.Error("雷达绘制异常", ex);
        }
    }

    // =========================================================================
    // 鼠标：点击选中 / 简要模式拖动与边缘缩放（对应 radar_widget 的三个事件）
    // =========================================================================

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        Form window = FindForm();

        if (CompactMode && window != null)
        {
            // 靠近窗口边缘 → 缩放，优先于拖动 / 点击
            string edge = CompactGeometry.DetectResizeEdge(WindowPoint(window, e.Location),
                                                           window.ClientSize, ResizeMarginPx);
            if (edge != null)
            {
                _resizeEdge = edge;
                _resizeGeom = window.Bounds;
                _resizeStart = Cursor.Position;
                _pressGlobal = null;
                _dragging = false;
                Capture = true;
                return;
            }
        }

        _pressGlobal = Cursor.Position;
        _dragOrigin = window?.Location ?? Point.Empty;
        _dragging = false;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        Form window = FindForm();

        // ---- 正在缩放 ----
        if (_resizeEdge != null && e.Button == MouseButtons.Left)
        {
            if (window == null) return;
            Point delta = new(Cursor.Position.X - _resizeStart.X,
                              Cursor.Position.Y - _resizeStart.Y);
            window.Bounds = CompactGeometry.ResizeGeometry(_resizeEdge, delta, _resizeGeom,
                                                          Theme.Scale(this, CompactGeometry.MinWidth),
                                                          Theme.Scale(this, CompactGeometry.MinHeight));
            return;
        }

        // ---- 未按键：边缘显示缩放光标，普通模式用默认光标 ----
        if (e.Button != MouseButtons.Left)
        {
            if (CompactMode && window != null)
            {
                string edge = CompactGeometry.DetectResizeEdge(WindowPoint(window, e.Location),
                                                              window.ClientSize, ResizeMarginPx);
                Cursor = CompactGeometry.ResizeCursor(edge);
            }
            else
            {
                Cursor = Cursors.Cross;
            }
            return;
        }

        // ---- 拖动窗口 ----
        if (_pressGlobal.HasValue)
        {
            Point delta = new(Cursor.Position.X - _pressGlobal.Value.X,
                              Cursor.Position.Y - _pressGlobal.Value.Y);
            if (!_dragging && Math.Abs(delta.X) + Math.Abs(delta.Y) > Theme.Scale(this, DragThresholdLogical))
                _dragging = true;

            if (_dragging && CompactMode && window != null)
                window.Location = new Point(_dragOrigin.X + delta.X, _dragOrigin.Y + delta.Y);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        Capture = false;

        // ---- 结束缩放 ----
        if (_resizeEdge != null)
        {
            _resizeEdge = null;
            _resizeGeom = Rectangle.Empty;
            _resizeStart = Point.Empty;
            return;
        }

        if (!_pressGlobal.HasValue) return;

        // ---- 点击（没有拖动）→ 选中敌机 ----
        if (!_dragging && !ShowDataPanel)
        {
            int? key = SelectAt(e.X, e.Y);
            SelectedKey = key;
            Invalidate();
            ContactSelected?.Invoke(this, key);
        }

        _pressGlobal = null;
        _dragging = false;
    }

    /// <summary>控件坐标 → 窗口客户区坐标（简要模式下两者通常相同，仍按窗口换算）。</summary>
    private Point WindowPoint(Form window, Point clientPoint)
    {
        return window.PointToClient(PointToScreen(clientPoint));
    }
}

/// <summary>
/// 简要模式的窗口几何计算（对应 MainWindow._detect_resize_edge /
/// _resize_cursor / _resize_geometry）。雷达控件与主窗口共用同一套判定。
/// </summary>
public static class CompactGeometry
{
    /// <summary>贴边判定阈值（像素）。对应 MainWindow._RESIZE_MARGIN。</summary>
    public const int ResizeMargin = 8;

    /// <summary>最小窗口宽度（对应 _resize_geometry 的 200）。</summary>
    public const int MinWidth = 200;

    /// <summary>最小窗口高度（对应 _resize_geometry 的 150）。</summary>
    public const int MinHeight = 150;

    /// <summary>返回命中的边沿（'n','s','e','w','ne','nw','se','sw'），未命中返回 null。</summary>
    public static string DetectResizeEdge(Point pos, Size size, int margin = ResizeMargin)
    {
        int x = pos.X, y = pos.Y, w = size.Width, h = size.Height;

        bool north = y <= margin;
        bool south = y >= h - margin;
        bool east = x >= w - margin;
        bool west = x <= margin;

        if (north && east) return "ne";
        if (north && west) return "nw";
        if (south && east) return "se";
        if (south && west) return "sw";
        if (north) return "n";
        if (south) return "s";
        if (east) return "e";
        if (west) return "w";
        return null;
    }

    /// <summary>边沿 → 光标形状（对应 _resize_cursor）。</summary>
    public static Cursor ResizeCursor(string edge) => edge switch
    {
        "n" or "s" => Cursors.SizeNS,
        "e" or "w" => Cursors.SizeWE,
        "ne" or "sw" => Cursors.SizeNESW,
        "nw" or "se" => Cursors.SizeNWSE,
        _ => Cursors.Default,
    };

    /// <summary>
    /// 按拖动的边沿与位移算出新的窗口矩形（含最小尺寸限制）。对应 _resize_geometry。
    /// 最小尺寸参数按设备像素传入（默认 96 DPI 下的 200×150）。
    /// </summary>
    public static Rectangle ResizeGeometry(string edge, Point delta, Rectangle geometry,
                                           int minWidth = MinWidth, int minHeight = MinHeight)
    {
        int left = geometry.Left;
        int top = geometry.Top;
        int right = geometry.Right;
        int bottom = geometry.Bottom;

        if (edge.Contains('n')) top += delta.Y;
        if (edge.Contains('s')) bottom += delta.Y;
        if (edge.Contains('w')) left += delta.X;
        if (edge.Contains('e')) right += delta.X;

        if (right - left < minWidth)
        {
            if (edge.Contains('w')) left = right - minWidth;
            else right = left + minWidth;
        }

        if (bottom - top < minHeight)
        {
            if (edge.Contains('n')) top = bottom - minHeight;
            else bottom = top + minHeight;
        }

        return Rectangle.FromLTRB(left, top, right, bottom);
    }
}
