using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace AWCSMARK.Ccip;

/// <summary>
/// CCIP 准星叠加层：透明、置顶、点击穿透，贴在 DCS 画面上。
/// <para>
/// 性能要点（4.3.6 起）：不再用「整块 DCS 客户区的 TransparencyKey 窗口」，
/// 而是开一个 <see cref="WinW"/>×<see cref="WinH"/> 的小窗口，
/// 用 <c>UpdateLayeredWindow</c> 做逐像素 alpha，只在准星附近更新。
/// 整屏色键窗口会让 DWM 每帧重合成整个 4K 表面，实测会把游戏拖到 ~30 fps。
/// </para>
/// </summary>
public sealed class CcipOverlay : Form
{
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private const int ULW_ALPHA = 0x00000002;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_HIDEWINDOW = 0x0080;

    private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    /// <summary>小窗口尺寸（物理像素）。只覆盖准星 + 右侧文字。</summary>
    private const int WinW = 340;
    private const int WinH = 110;
    /// <summary>准星在窗口内的锚点。</summary>
    private const int AnchorX = 40;
    private const int AnchorY = 48;

    private static readonly Color PipperColor = Color.FromArgb(0, 255, 102);
    private static readonly Font LabelFont = new Font("Consolas", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
    /// <summary>抛投仪表文字（要能显示“投放/已过”）。</summary>
    private static readonly Font TossFont = new Font("Microsoft YaHei UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Pen PipperPen = new Pen(PipperColor, 2f);
    private static readonly SolidBrush PipperBrush = new SolidBrush(PipperColor);

    // ---- 抛投仪表（不用 FOV：纯屏幕空间）----
    /// <summary>gate 半宽 px（总宽 70 px ≈ ±1.4°）。</summary>
    private const float TossGateHalf = 35f;
    /// <summary>gate 两条短竖线半高 px。</summary>
    private const float TossGateCap = 7f;
    /// <summary>水平：每度像素（±5° = ±125 px，加 gate 半宽仍在 340 窗口内）。</summary>
    private const double TossPixelsPerDeg = 25.0;
    /// <summary>gate 中心最大横向偏移 px。</summary>
    private const float TossGateMaxOffset = 133f;
    /// <summary>竖直满量程 s（从底部升到中心点）。</summary>
    private const double TossFullScaleSeconds = 5.0;
    /// <summary>底部 y（gate 起点）。</summary>
    private const float TossBottomY = TossCenterY + 47f;
    private const float TossCenterX = WinW / 2f;
    private const float TossCenterY = WinH / 2f;

    private static readonly Pen TossShadowPen = new Pen(Color.FromArgb(150, 0, 0, 0), 4f);
    private static readonly Pen TossLinePen = new Pen(Color.FromArgb(170, 235, 235, 235), 1.5f);
    /// <summary>「现在拉！」时竖线闪的高亮笔。</summary>
    private static readonly Pen TossLineHotPen = new Pen(PipperColor, 3f);
    private static readonly Pen TossBarPen = new Pen(Color.FromArgb(235, 235, 235), 2f);
    private static readonly Pen TossBarFirePen = new Pen(PipperColor, 2.5f);
    private static readonly Pen TossBarDimPen = new Pen(Color.FromArgb(150, 160, 160, 160), 2f);
    private static readonly SolidBrush TossCenterBrush = new SolidBrush(PipperColor);
    private static readonly SolidBrush TossTextBrush = new SolidBrush(Color.FromArgb(235, 235, 235));
    private static readonly SolidBrush TossTextFireBrush = new SolidBrush(PipperColor);
    private static readonly SolidBrush TossTextDimBrush = new SolidBrush(Color.FromArgb(170, 180, 180, 180));
    private static readonly StringFormat TossTextFormat = new StringFormat
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
        FormatFlags = StringFormatFlags.NoWrap,
    };

    private readonly Bitmap _surface = new Bitmap(WinW, WinH, PixelFormat.Format32bppPArgb);
    private IntPtr _dcsHwnd = IntPtr.Zero;
    private Rectangle _client;              // DCS 客户区（屏幕坐标）
    private DateTime _lastFollow = DateTime.MinValue;
    private double? _px;
    private double? _py;
    private string _label = "";
    private bool _visible;
    private int _shownLeft = int.MinValue;
    private int _shownTop = int.MinValue;

    // 抛投仪表的显示缓存（数值没变就不重推表面）
    private bool _tossDrawn;
    private double _tossHeading;
    private double _tossCountdown = double.NaN;
    private string _tossText = "";
    private bool _tossFire;
    private bool _tossPast;
    private bool _tossValid;
    private bool _tossPullCue;
    private bool _tossBlink;
    private bool _tossAnchored;
    private float _tossAnchorX;
    private float _tossAnchorY;

    /// <summary>抛投仪表当前是否锚在速度矢量（false = 退回屏幕中心）。</summary>
    public bool TossAnchored => _tossAnchored;

    public CcipOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(WinW, WinH);
        SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint, true);
        Visible = false;

        // 强制创建句柄（CreateParams 里带 layered/透明/不激活样式），但先不显示
        IntPtr _ = Handle;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    /// <summary>是否已经贴住 DCS 窗口。</summary>
    public bool Attached => _dcsHwnd != IntPtr.Zero;

    /// <summary>DCS 客户区宽度（屏幕像素），投影用。</summary>
    public int ViewWidth => _client.Width;

    /// <summary>DCS 客户区高度（屏幕像素），投影用。</summary>
    public int ViewHeight => _client.Height;

    /// <summary>把前台焦点还给 DCS：DCS 失去焦点时会把帧率压到 30 fps。</summary>
    public void FocusDcs()
    {
        if (_dcsHwnd == IntPtr.Zero) return;
        try { SetForegroundWindow(_dcsHwnd); }
        catch (Exception) { }
    }

    /// <summary>DCS 当前是否在前台（诊断用）。</summary>
    public bool IsForegroundDcs => _dcsHwnd != IntPtr.Zero && GetForegroundWindow() == _dcsHwnd;

    /// <summary>没有叠加层时也要能把前台还给 DCS（抛投模式用）。</summary>
    public static void FocusDcsWindow()
    {
        IntPtr hwnd = DcsWindow.Find();
        if (hwnd == IntPtr.Zero) return;
        try { SetForegroundWindow(hwnd); }
        catch (Exception) { }
    }

    /// <summary>
    /// 抛投仪表用：窗口中心对齐 DCS 客户区中心（= HUD 正前方），
    /// 这样中心点就落在飞行员本来就看的位置，不需要 FOV/相机位姿。
    /// </summary>
    public bool CenterOnDcs;

    /// <summary>
    /// 抛投方位/倒数仪表：
    /// 竖直中线 = 速度矢量（HUD 的 FPV），顶部三角 = 目标方位（±5° 满量程），
    /// 水平移动的点 = 剩余秒数（20 px/s，到中心即投放）。
    /// <para>
    /// <paramref name="anchorX"/>/<paramref name="anchorY"/> 是 DCS 客户区里的锚点像素
    /// （由调用方用相机把速度矢量投影得到）。为空时退回客户区中心——即"钉在屏幕正中"，
    /// 用头瞄偏转视角后它会离开 HUD，所以能算 FPV 时一定要传。
    /// </para>
    /// </summary>
    public void UpdateToss(TossStatus toss, double? anchorX = null, double? anchorY = null)
    {
        if (IsDisposed) return;

        if (_dcsHwnd == IntPtr.Zero || _client.Width <= 0)
        {
            if (!FollowDcs(force: true)) { HidePipper(); return; }
        }

        double heading = toss?.HeadingErrorDeg ?? 0.0;
        double countdown = toss?.Countdown ?? double.NaN;
        bool fire = toss?.Fire ?? false;
        bool past = toss?.Phase == "past";
        bool valid = toss?.Valid ?? false;
        bool pullCue = toss?.PullCue ?? false;
        bool blink = toss?.BlinkOn ?? false;
        string text = TossText(toss, countdown, past);

        bool anchored = anchorX.HasValue && anchorY.HasValue &&
                        double.IsFinite(anchorX.Value) && double.IsFinite(anchorY.Value);
        float ax = anchored ? (float)anchorX.Value : _client.Width / 2f;
        float ay = anchored ? (float)anchorY.Value : _client.Height / 2f;

        bool same = _tossDrawn && _visible &&
                    Math.Abs(ax - _tossAnchorX) < 1.0 &&
                    Math.Abs(ay - _tossAnchorY) < 1.0 &&
                    Math.Abs(heading - _tossHeading) < 0.1 &&
                    SameCountdown(countdown, _tossCountdown) &&
                    text == _tossText && fire == _tossFire && past == _tossPast &&
                    valid == _tossValid && pullCue == _tossPullCue && blink == _tossBlink;
        if (same) return;

        _tossDrawn = true;
        _tossAnchored = anchored;
        _tossAnchorX = ax;
        _tossAnchorY = ay;
        _tossHeading = heading;
        _tossCountdown = countdown;
        _tossText = text;
        _tossFire = fire;
        _tossPast = past;
        _tossValid = valid;
        _tossPullCue = pullCue;
        _tossBlink = blink;

        RenderToss(heading, countdown, fire, past, valid, text, pullCue && blink);

        // 仪表内的绘制基准点 (TossCenterX, TossCenterY) 落到锚点上
        int left = _client.Left + (int)Math.Round(ax - TossCenterX);
        int top = _client.Top + (int)Math.Round(ay - TossCenterY);
        // 不允许小窗越出 DCS 客户区（否则会盖到别的窗口上）
        int maxLeft = Math.Max(_client.Left, _client.Right - WinW);
        int maxTop = Math.Max(_client.Top, _client.Bottom - WinH);
        MoveAndPush(Math.Clamp(left, _client.Left, maxLeft), Math.Clamp(top, _client.Top, maxTop));
        _visible = true;
    }

    /// <summary>
    /// 倒数点/数字的变化阈值：0.1 s 对应 2 px，视觉上仍然连续，
    /// 但把表面重推（GetHbitmap + UpdateLayeredWindow）降到约 10 Hz。
    /// </summary>
    private const double TossCountdownStep = 0.1;

    private static bool SameCountdown(double a, double b) =>
        double.IsNaN(a) && double.IsNaN(b) || Math.Abs(a - b) < TossCountdownStep;

    private static string TossText(TossStatus toss, double countdown, bool past)
    {
        if (toss == null) return "—";
        if (toss.Fire) return "投放！";
        if (!double.IsNaN(countdown))
        {
            return countdown.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "s";
        }
        return past ? "已过" : "—";
    }

    private void RenderToss(double heading, double countdown, bool fire, bool past, bool valid, string text,
                            bool blinkHot)
    {
        using (Graphics g = Graphics.FromImage(_surface))
        {
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.Clear(Color.Transparent);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            float cx = TossCenterX;
            float cy = TossCenterY;
            float top = cy - 49f;
            float bottom = cy + 49f;

            // 深色描边 + 浅色芯：亮天空也能看清；「现在拉！」时整条线闪绿
            g.DrawLine(TossShadowPen, cx, top, cx, bottom);
            g.DrawLine(blinkHot ? TossLineHotPen : TossLinePen, cx, top, cx, bottom);

            // gate：横杆 + 两端短竖线。水平位置 = 偏航（25 px/°），
            // 中线落在两条短竖线正中 = 对正。
            double yaw = Math.Clamp(heading, -6.0, 6.0);
            float bx = cx + (float)(yaw * TossPixelsPerDeg);
            bx = Math.Clamp(bx, cx - TossGateMaxOffset, cx + TossGateMaxOffset);

            // 竖直位置 = 剩余时间（5 s 满量程，从底部升到中心点）
            float barY;
            if (fire) barY = cy;
            else if (!double.IsNaN(countdown))
            {
                double clamp = Math.Clamp(countdown, 0.0, TossFullScaleSeconds);
                barY = cy + (float)(clamp / TossFullScaleSeconds * (TossBottomY - cy));
            }
            else
            {
                barY = past ? cy - 6f : TossBottomY;
            }

            Pen pen = !valid ? TossBarDimPen
                    : fire ? TossBarFirePen
                    : past ? TossBarDimPen
                    : TossBarPen;

            float left = bx - TossGateHalf;
            float right = bx + TossGateHalf;

            // 阴影（暗背景/亮天空都能看清）
            g.DrawLine(TossShadowPen, left, barY, right, barY);
            g.DrawLine(TossShadowPen, left, barY - TossGateCap, left, barY + TossGateCap);
            g.DrawLine(TossShadowPen, right, barY - TossGateCap, right, barY + TossGateCap);

            g.DrawLine(pen, left, barY, right, barY);
            g.DrawLine(pen, left, barY - TossGateCap, left, barY + TossGateCap);
            g.DrawLine(pen, right, barY - TossGateCap, right, barY + TossGateCap);

            // 中心点最后画，杆穿过来时压在杆上面
            g.FillEllipse(TossCenterBrush, cx - 3.5f, cy - 3.5f, 7f, 7f);

            // 数字跟着 gate 走（在杆上方居中）
            var textRect = new RectangleF(bx - 50f, barY - 26f, 100f, 16f);
            var brush = !valid ? TossTextDimBrush : (fire ? TossTextFireBrush : TossTextBrush);
            g.DrawString(text, TossFont, brush, textRect, TossTextFormat);
        }
    }

    /// <summary>
    /// 跟随 DCS：每秒最多查一次窗口；窗口不存在/最小化就隐藏自己。
    /// 返回是否贴住。
    /// </summary>
    public bool FollowDcs(bool force = false)
    {
        DateTime now = DateTime.UtcNow;
        if (!force && (now - _lastFollow).TotalMilliseconds < 1000) return Attached;
        _lastFollow = now;

        IntPtr hwnd = DcsWindow.Find();
        if (hwnd == IntPtr.Zero)
        {
            HidePipper();
            _dcsHwnd = IntPtr.Zero;
            _client = Rectangle.Empty;
            return false;
        }

        if (!DcsWindow.ClientRect(hwnd, out Rectangle rect)) return false;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            HidePipper();
            return false;
        }

        _dcsHwnd = hwnd;
        _client = rect;
        return true;
    }

    /// <summary>更新准星位置；null 表示隐藏准星（无解/在视野外）。</summary>
    public void UpdatePipper(double? x, double? y, string label)
    {
        if (!x.HasValue || !y.HasValue || IsDisposed)
        {
            HidePipper();
            return;
        }

        if (_dcsHwnd == IntPtr.Zero || _client.Width <= 0)
        {
            if (!FollowDcs(force: true)) return;
        }

        string text = label ?? "";
        // 位置没变、文字也没变 → 完全不碰 DWM
        if (_visible && _px.HasValue && _py.HasValue &&
            Math.Abs(_px.Value - x.Value) < 0.5 && Math.Abs(_py.Value - y.Value) < 0.5 &&
            text == _label)
        {
            return;
        }

        _px = x;
        _py = y;
        _label = text;

        int left = _client.Left + (int)Math.Round(x.Value) - AnchorX;
        int top = _client.Top + (int)Math.Round(y.Value) - AnchorY;

        RenderSurface();
        MoveAndPush(left, top);
        _visible = true;
    }

    private void RenderSurface()
    {
        using (Graphics g = Graphics.FromImage(_surface))
        {
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.Clear(Color.Transparent);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            float x = AnchorX;
            float y = AnchorY;
            const float r = 9f;

            g.DrawEllipse(PipperPen, x - r, y - r, r * 2, r * 2);
            g.FillEllipse(PipperBrush, x - 1.5f, y - 1.5f, 3f, 3f);
            g.DrawLine(PipperPen, x, y - r - 8, x, y - r - 1);
            g.DrawLine(PipperPen, x, y + r + 1, x, y + r + 8);
            g.DrawLine(PipperPen, x - r - 8, y, x - r - 1, y);
            g.DrawLine(PipperPen, x + r + 1, y, x + r + 8, y);

            if (!string.IsNullOrEmpty(_label))
            {
                g.DrawString(_label, LabelFont, PipperBrush, x + 18, y - 22);
            }
        }
    }

    private void MoveAndPush(int left, int top)
    {
        if (left == _shownLeft && top == _shownTop && _visible)
        {
            PushSurface(left, top);
            return;
        }

        SetWindowPos(Handle, HWND_TOPMOST, left, top, WinW, WinH,
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
        _shownLeft = left;
        _shownTop = top;
        PushSurface(left, top);
    }

    private void PushSurface(int left, int top)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr oldBmp = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            hBmp = _surface.GetHbitmap(Color.FromArgb(0));
            oldBmp = SelectObject(memDc, hBmp);

            var size = new SIZE(WinW, WinH);
            var src = new POINT(0, 0);
            var dst = new POINT(left, top);
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AC_SRC_ALPHA,
            };

            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            if (oldBmp != IntPtr.Zero) SelectObject(memDc, oldBmp);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void HidePipper()
    {
        _px = null;
        _py = null;
        _label = "";
        if (!_visible && _shownLeft == int.MinValue) return;
        if (IsHandleCreated)
        {
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW);
        }
        _visible = false;
        _shownLeft = int.MinValue;
        _shownTop = int.MinValue;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // 画面全部由 UpdateLayeredWindow 提供，WinForms 不要擦背景
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // 同上：不要走 GDI+ 的窗口绘制路径
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _surface.Dispose();
        }
        base.Dispose(disposing);
    }

    // =====================================================================
    // Win32
    // =====================================================================

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
        public SIZE(int w, int h) { cx = w; cy = h; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
        public POINT(int x, int y) { this.x = x; this.y = y; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst,
        ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend,
        int dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y,
        int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    /// <summary>找 DCS 主窗口：标题含 "Digital Combat Simulator" 或进程名 dcs.exe。</summary>
    internal static class DcsWindow
    {
        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        public static IntPtr Find()
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                string title = TitleOf(hwnd);
                if (title.Contains("Digital Combat Simulator", StringComparison.OrdinalIgnoreCase))
                {
                    found = hwnd;
                    return false;
                }
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0 && IsDcsProcess(pid))
                {
                    found = hwnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static string TitleOf(IntPtr hwnd)
        {
            int length = GetWindowTextLength(hwnd);
            if (length <= 0) return "";
            var sb = new StringBuilder(length + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static bool IsDcsProcess(uint pid)
        {
            try
            {
                Process p = Process.GetProcessById((int)pid);
                return string.Equals(p.ProcessName, "dcs", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool ClientRect(IntPtr hwnd, out Rectangle rect)
        {
            rect = Rectangle.Empty;
            if (!GetClientRect(hwnd, out Rect r)) return false;
            var origin = new Point(0, 0);
            if (!ClientToScreen(hwnd, ref origin)) return false;
            rect = new Rectangle(origin.X, origin.Y,
                Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top));
            return true;
        }
    }
}
