using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AWCSMARK.Ccip;

/// <summary>
/// CCIP 准星叠加层：透明、置顶、点击穿透，盖在 DCS 客户区上。
/// 对应 milsight/overlay.py + window.py（Tk 版用 -transparentcolor，这里用 WinForms 的 TransparencyKey）。
/// </summary>
public sealed class CcipOverlay : Form
{
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private static readonly Color PipperColor = Color.FromArgb(0, 255, 102);
    private static readonly Color KeyColor = Color.Fuchsia;

    private IntPtr _dcsHwnd = IntPtr.Zero;
    private Rectangle _lastBounds;
    private DateTime _lastFollow = DateTime.MinValue;
    private Rectangle _lastPipperRect;
    private double? _px;
    private double? _py;
    private string _label = "";

    public CcipOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = KeyColor;
        TransparencyKey = KeyColor;
        Bounds = new Rectangle(0, 0, 1, 1);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint, true);
        Visible = false;
    }

    /// <summary>永不抢焦点（叠加层在游戏上面，不能把游戏切出去）。</summary>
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

    /// <summary>
    /// 跟随 DCS：每秒最多查一次窗口，窗口不存在/最小化就隐藏自己。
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
            HideOverlay();
            return false;
        }

        if (!DcsWindow.ClientRect(hwnd, out Rectangle rect)) return false;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            HideOverlay();
            return false;
        }

        _dcsHwnd = hwnd;
        if (rect != _lastBounds)
        {
            _lastBounds = rect;
            SetBounds(rect.X, rect.Y, rect.Width, rect.Height);
        }
        if (!Visible) Show();
        return true;
    }

    /// <summary>更新准星位置；null 表示隐藏准星（无解/在视野外）。</summary>
    public void UpdatePipper(double? x, double? y, string label)
    {
        Rectangle old = _lastPipperRect;
        _px = x;
        _py = y;
        _label = label ?? "";

        if (x.HasValue && y.HasValue)
        {
            _lastPipperRect = PipperBounds(x.Value, y.Value);
            Invalidate(old);
            Invalidate(_lastPipperRect);
        }
        else
        {
            _lastPipperRect = Rectangle.Empty;
            if (old != Rectangle.Empty) Invalidate(old);
        }
    }

    private Rectangle PipperBounds(double x, double y)
    {
        // 准星 + 四向刻度 + 右侧文字，留够重绘范围
        int left = (int)Math.Floor(x) - 24;
        int top = (int)Math.Floor(y) - 26;
        int width = 260;
        int height = 60;
        return Rectangle.FromLTRB(left, top, left + width, top + height);
    }

    private void HideOverlay()
    {
        _dcsHwnd = IntPtr.Zero;
        _lastBounds = Rectangle.Empty;
        if (Visible) Hide();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_px.HasValue || !_py.HasValue) return;

        float x = (float)_px.Value;
        float y = (float)_py.Value;
        Graphics g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        using var pen = new Pen(PipperColor, 2f);
        using var brush = new SolidBrush(PipperColor);
        const float r = 9f;

        g.DrawEllipse(pen, x - r, y - r, r * 2, r * 2);
        g.FillEllipse(brush, x - 1.5f, y - 1.5f, 3f, 3f);
        g.DrawLine(pen, x, y - r - 8, x, y - r - 1);
        g.DrawLine(pen, x, y + r + 1, x, y + r + 8);
        g.DrawLine(pen, x - r - 8, y, x - r - 1, y);
        g.DrawLine(pen, x + r + 1, y, x + r + 8, y);

        if (!string.IsNullOrEmpty(_label))
        {
            using var font = new Font("Consolas", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
            g.DrawString(_label, font, brush, x + 18, y - 22);
        }
    }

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
                using Process process = Process.GetProcessById((int)pid);
                return string.Equals(process.ProcessName, "dcs", StringComparison.OrdinalIgnoreCase);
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
            rect = new Rectangle(origin.X, origin.Y, r.Right - r.Left, r.Bottom - r.Top);
            return rect.Width > 0 && rect.Height > 0;
        }
    }
}
