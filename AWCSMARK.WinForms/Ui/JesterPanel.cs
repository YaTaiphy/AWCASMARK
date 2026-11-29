using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AWCSMARK.Ui;

/// <summary>
/// 「杰哥」浮层（对应 Python 版 ui/jester_panel.py）。
///
/// 200×128 小卡片：标题「杰哥」、目标行、三个按钮（指向 / 锁定 / 归中）、状态行。
/// 空白区域的点击要「穿透」到下面的雷达控件（这样才能点中雷达标记），
/// 按钮区域正常响应。
///
/// <para>
/// 实现方式：<c>WM_NCHITTEST</c> 返回 <c>HTTRANSPARENT</c>。命中测试先按
/// 按钮矩形判断，落在按钮上返回 <c>HTCLIENT</c>（正常响应），其余区域返回
/// <c>HTTRANSPARENT</c>，Windows 会把鼠标消息继续投给同线程的下层窗口
/// （即雷达控件），于是雷达自己完成「点选敌机」。按钮是独立子窗口，
/// 本来就先于本面板参与命中测试，所以按钮始终可点。
/// </para>
/// <para>没有用 <c>WS_EX_TRANSPARENT</c>：它是「整窗不参与命中测试」，
/// 无法在同一窗口内区分按钮与空白区域，需要额外手动转发，反而更容易出错。</para>
/// </summary>
public sealed class JesterPanel : Control
{
    /// <summary>卡片宽度（对应 JesterPanel.WIDTH）。</summary>
    public const int PanelWidth = 200;

    /// <summary>卡片高度（对应 JesterPanel.HEIGHT）。</summary>
    public const int PanelHeight = 128;

    private const int WmNcHitTest = 0x0084;
    private const int HtClient = 1;
    private const int HtTransparent = -1;

    private static readonly Color CardBackground = Theme.Blend(Color.FromArgb(12, 18, 12), 210.0 / 255.0, Color.Black);
    private static readonly Color CardBorder = Color.FromArgb(0x2f, 0x6b, 0x45);
    private static readonly Color TitleColor = Color.FromArgb(0x7e, 0xf0, 0xb0);
    private static readonly Color TargetColor = Color.FromArgb(0xe6, 0xf5, 0xea);
    private static readonly Color StatusColor = Color.FromArgb(0x9f, 0xb8, 0xa8);

    private readonly ThemeButton _cueButton;
    private readonly ThemeButton _lockButton;
    private readonly ThemeButton _clearButton;
    private readonly ToolTip _toolTip = new();

    private Font _titleFont =
        new("Microsoft YaHei UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
    private Font _smallFont =
        new("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Pixel);
    private float _scale = 1f;

    private string _targetText = "选中：—";
    private string _statusText = "未连接";
    private bool _hasTarget;

    /// <summary>「指向」被点击（对应 cue_requested）。</summary>
    public event EventHandler CueRequested;

    /// <summary>「锁定」被点击（对应 lock_requested）。</summary>
    public event EventHandler LockRequested;

    /// <summary>「归中」被点击（对应 clear_requested）。</summary>
    public event EventHandler ClearRequested;

    public JesterPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Color.Black;
        Size = new Size(PanelWidth, PanelHeight);
        TabStop = false;

        _cueButton = MakeButton("指向", "让 Jester 把雷达指向选中的目标");
        _lockButton = MakeButton("锁定", "锁定当前指向的目标");
        _clearButton = MakeButton("归中", "游标/天线归中，取消跟踪");

        _cueButton.Click += (_, _) => CueRequested?.Invoke(this, EventArgs.Empty);
        _lockButton.Click += (_, _) => LockRequested?.Invoke(this, EventArgs.Empty);
        _clearButton.Click += (_, _) => ClearRequested?.Invoke(this, EventArgs.Empty);

        Controls.Add(_cueButton);
        Controls.Add(_lockButton);
        Controls.Add(_clearButton);

        SetHasTarget(false);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyScale(Theme.ScaleFactor(this));
    }

    /// <summary>
    /// 按 DPI 缩放面板尺寸、按钮位置与字号（200×128 与 11/9px 都是 Qt 的逻辑像素）。
    /// 主窗口在拿到准确 DPI 后会再调一次。
    /// </summary>
    public void ApplyScale(float scale)
    {
        _scale = Math.Clamp(scale, 0.75f, 4f);
        int S(int logical) => (int)Math.Round(logical * _scale);

        Font titleFont = new("Microsoft YaHei UI", 11f * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
        Font smallFont = new("Microsoft YaHei UI", 9f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _titleFont?.Dispose();
        _smallFont?.Dispose();
        _titleFont = titleFont;
        _smallFont = smallFont;

        MinimumSize = new Size(S(PanelWidth), S(PanelHeight));
        MaximumSize = new Size(S(PanelWidth), S(PanelHeight));
        Size = new Size(S(PanelWidth), S(PanelHeight));

        _cueButton.SetBounds(S(8), S(48), S(58), S(20));
        _lockButton.SetBounds(S(70), S(48), S(58), S(20));
        _clearButton.SetBounds(S(132), S(48), S(58), S(20));

        Invalidate();
    }

    private ThemeButton MakeButton(string text, string tooltip)
    {
        ThemeButton button = Theme.MakeJesterButton(text);
        _toolTip.SetToolTip(button, tooltip);
        return button;
    }

    // =========================================================================
    // 外部接口（对应 set_target / set_status / set_has_target）
    // =========================================================================

    public void SetTarget(string text)
    {
        _targetText = text ?? "";
        Invalidate();
    }

    public void SetStatus(string text)
    {
        _statusText = text ?? "";
        Invalidate();
    }

    /// <summary>是否有选中的目标（没有时「指向」「锁定」置灰）。</summary>
    public void SetHasTarget(bool hasTarget)
    {
        _hasTarget = hasTarget;
        _cueButton.Enabled = hasTarget;
        _lockButton.Enabled = hasTarget;
    }

    public string TargetText => _targetText;

    public string StatusText => _statusText;

    public bool HasTarget => _hasTarget;

    // =========================================================================
    // 点击穿透
    // =========================================================================

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest)
        {
            long packed = m.LParam.ToInt64();
            int screenX = unchecked((short)(packed & 0xFFFF));
            int screenY = unchecked((short)((packed >> 16) & 0xFFFF));
            Point client = PointToClient(new Point(screenX, screenY));

            // 按钮区域正常响应，其余区域交给下层窗口（雷达控件）
            m.Result = HitButtons(client) ? new IntPtr(HtClient) : new IntPtr(HtTransparent);
            return;
        }

        base.WndProc(ref m);
    }

    private bool HitButtons(Point client)
    {
        return _cueButton.Bounds.Contains(client)
            || _lockButton.Bounds.Contains(client)
            || _clearButton.Bounds.Contains(client);
    }

    // =========================================================================
    // 绘制
    // =========================================================================

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        int S(int logical) => (int)Math.Round(logical * _scale);

        // 卡片外的区域与雷达底色一致（纯黑），视觉上等于半透明浮层。
        using (var background = new SolidBrush(Color.Black))
            g.FillRectangle(background, ClientRectangle);

        float inset = Math.Max(0.5f, 0.5f * _scale);
        var card = new RectangleF(inset, inset, Width - inset * 3f, Height - inset * 3f);
        Theme.FillRounded(g, card, S(6), CardBackground);
        Theme.DrawRounded(g, card, S(6), CardBorder);

        // ---- 标题 ----
        TextRenderer.DrawText(g, "杰哥", _titleFont,
                              new Rectangle(S(8), S(5), Width - S(16), S(15)), TitleColor,
                              TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                              TextFormatFlags.NoPrefix);

        // ---- 目标行（自动换行，最多两行） ----
        TextRenderer.DrawText(g, _targetText, _smallFont,
                              new Rectangle(S(8), S(21), Width - S(16), S(25)), TargetColor,
                              TextFormatFlags.Left | TextFormatFlags.Top |
                              TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);

        // ---- 状态行 ----
        TextRenderer.DrawText(g, _statusText, _smallFont,
                              new Rectangle(S(8), S(72), Width - S(16), Height - S(78)), StatusColor,
                              TextFormatFlags.Left | TextFormatFlags.Top |
                              TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont?.Dispose();
            _smallFont?.Dispose();
        }

        base.Dispose(disposing);
    }
}
