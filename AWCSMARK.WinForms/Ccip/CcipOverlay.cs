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
    private static readonly Pen PipperPen = new Pen(PipperColor, 2f);
    private static readonly SolidBrush PipperBrush = new SolidBrush(PipperColor);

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
    private static class DcsWindow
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
