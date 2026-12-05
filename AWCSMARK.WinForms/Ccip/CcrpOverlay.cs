using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AWCSMARK.Core;

namespace AWCSMARK.Ccip;

/// <summary>CCRP 符号：解算点（菱形）+ 方位线 + FPV + 机头 + 取点准心。</summary>
public sealed class CcrpHud
{
    public bool ShowDiamond;
    public double DiamondX, DiamondY;
    public bool DiamondSolid = true;

    public bool ShowFpv;
    public double FpvX, FpvY;
    /// <summary>FPV 右侧附带的文字（投放倒计时），空=不画。</summary>
    public string FpvText = "";

    public bool ShowNose;
    public double NoseX, NoseY;

    /// <summary>方位线：屏幕 x（与菱形同一竖线），以及菱形在窗口内的 y。</summary>
    public bool ShowAzimuth;
    public double AzimuthX;
    public double AzimuthGapY;
    public double AzimuthTop, AzimuthBottom;

    public bool ShowPickCross;
    public double PickX, PickY;

    /// <summary>HUD 框（客户区像素），用于夹住符号。</summary>
    public double BoxLeft, BoxTop, BoxRight, BoxBottom;
}

/// <summary>
/// CCRP 的多窗口叠加层。每个符号一个极小的分层窗口（比一个大窗便宜得多）：
/// 菱形 44×44、FPV 44×44、机头 44×44、方位线 5×H、取点准心 24×24。
/// Dispose 时逐个关闭并释放位图，避免 GDI/句柄泄漏。
/// </summary>
public sealed class CcrpOverlay : IDisposable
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

    private static readonly Color SymbolColor = Color.FromArgb(0, 255, 102);
    private static readonly Pen SymbolPen = new Pen(SymbolColor, 2f);
    private static readonly Pen ThinPen = new Pen(SymbolColor, 1.5f);

    private readonly SymbolForm _diamond = new SymbolForm(44, 44);
    private readonly SymbolForm _fpv = new SymbolForm(44, 44);
    private readonly SymbolForm _fpvText = new SymbolForm(72, 24);
    private readonly SymbolForm _nose = new SymbolForm(44, 44);
    private readonly SymbolForm _azimuth = new SymbolForm(5, 600);
    private readonly SymbolForm _pick = new SymbolForm(24, 24);
    private readonly Font _textFont = new Font("Consolas", 10f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly SolidBrush _textBrush = new SolidBrush(SymbolColor);

    private IntPtr _dcsHwnd = IntPtr.Zero;
    private Rectangle _client;
    private DateTime _lastFollow = DateTime.MinValue;
    private bool _disposed;

    public IntPtr Handle => _dcsHwnd;
    public Rectangle Client => _client;

    /// <summary>跟随 DCS 窗口（每秒最多查一次）。</summary>
    public bool FollowDcs(bool force = false)
    {
        if (_disposed) return false;
        DateTime now = DateTime.UtcNow;
        if (!force && (now - _lastFollow).TotalMilliseconds < 1000) return _dcsHwnd != IntPtr.Zero;
        _lastFollow = now;

        IntPtr hwnd = CcipOverlay.DcsWindow.Find();
        if (hwnd == IntPtr.Zero) { _dcsHwnd = IntPtr.Zero; _client = Rectangle.Empty; return false; }
        if (!CcipOverlay.DcsWindow.ClientRect(hwnd, out Rectangle rect) || rect.Width <= 0 || rect.Height <= 0)
            return false;
        _dcsHwnd = hwnd;
        _client = rect;
        return true;
    }

    /// <summary>刷新符号。坐标是 DCS 客户区像素。</summary>
    public void Update(CcrpHud hud)
    {
        if (_disposed || hud == null) return;
        if (_dcsHwnd == IntPtr.Zero || _client.Width <= 0)
        {
            if (!FollowDcs(force: true)) { HideAll(); return; }
        }

        if (hud.ShowDiamond)
        {
            _diamond.Render(g => DrawDiamond(g, 22, 22, 12, hud.DiamondSolid));
            _diamond.Place(_client.Left + (int)Math.Round(hud.DiamondX) - 22,
                           _client.Top + (int)Math.Round(hud.DiamondY) - 22);
        }
        else _diamond.HideForm();

        if (hud.ShowFpv)
        {
            _fpv.Render(g => DrawFpv(g, 22, 22));
            _fpv.Place(_client.Left + (int)Math.Round(hud.FpvX) - 22,
                       _client.Top + (int)Math.Round(hud.FpvY) - 22);

            if (!string.IsNullOrEmpty(hud.FpvText))
            {
                string text = hud.FpvText;
                _fpvText.Render(g =>
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.DrawString(text, _textFont, _textBrush, 0f, 1f);
                });
                _fpvText.Place(_client.Left + (int)Math.Round(hud.FpvX) + 22,
                               _client.Top + (int)Math.Round(hud.FpvY) - 12);
            }
            else _fpvText.HideForm();
        }
        else
        {
            _fpv.HideForm();
            _fpvText.HideForm();
        }

        if (hud.ShowNose)
        {
            _nose.Render(g => DrawNose(g, 22, 22));
            _nose.Place(_client.Left + (int)Math.Round(hud.NoseX) - 22,
                        _client.Top + (int)Math.Round(hud.NoseY) - 22);
        }
        else _nose.HideForm();

        if (hud.ShowAzimuth && _client.Height > 0)
        {
            int h = Math.Max(64, _client.Height);
            _azimuth.EnsureSize(5, h);
            float gapY = (float)(hud.AzimuthGapY);
            _azimuth.Render(g =>
            {
                g.DrawLine(ThinPen, 2.5f, 0, 2.5f, Math.Max(0, gapY - 16));
                g.DrawLine(ThinPen, 2.5f, Math.Min(h, gapY + 16), 2.5f, h);
            });
            _azimuth.Place(_client.Left + (int)Math.Round(hud.AzimuthX) - 2, _client.Top);
        }
        else _azimuth.HideForm();

        if (hud.ShowPickCross)
        {
            _pick.Render(g => DrawPick(g, 12, 12));
            _pick.Place(_client.Left + (int)Math.Round(hud.PickX) - 12,
                        _client.Top + (int)Math.Round(hud.PickY) - 12);
        }
        else _pick.HideForm();
    }

    public void HideAll()
    {
        _diamond.HideForm();
        _fpv.HideForm();
        _fpvText.HideForm();
        _nose.HideForm();
        _azimuth.HideForm();
        _pick.HideForm();
    }

    private static void DrawDiamond(Graphics g, float cx, float cy, float half, bool solid)
    {
        PointF[] pts =
        {
            new PointF(cx, cy - half),
            new PointF(cx + half, cy),
            new PointF(cx, cy + half),
            new PointF(cx - half, cy),
        };
        if (solid)
        {
            g.DrawPolygon(SymbolPen, pts);
        }
        else
        {
            // 虚线：只画四段短边（表示"仅有目标方位、还没有解"）
            for (int i = 0; i < 4; i++)
            {
                PointF a = pts[i], b = pts[(i + 1) % 4];
                for (int k = 0; k < 3; k++)
                {
                    float t0 = k / 3f, t1 = t0 + 0.18f;
                    g.DrawLine(ThinPen,
                        a.X + (b.X - a.X) * t0, a.Y + (b.Y - a.Y) * t0,
                        a.X + (b.X - a.X) * t1, a.Y + (b.Y - a.Y) * t1);
                }
            }
        }
    }

    private static void DrawFpv(Graphics g, float cx, float cy)
    {
        const float r = 7f;
        g.DrawEllipse(ThinPen, cx - r, cy - r, r * 2, r * 2);
        g.DrawLine(ThinPen, cx - r - 4, cy, cx - r, cy);
        g.DrawLine(ThinPen, cx + r, cy, cx + r + 4, cy);
        g.DrawLine(ThinPen, cx, cy - r - 4, cx, cy - r);
    }

    private static void DrawNose(Graphics g, float cx, float cy)
    {
        const float arm = 10f;
        g.DrawLine(ThinPen, cx - arm, cy, cx - 3, cy);
        g.DrawLine(ThinPen, cx + 3, cy, cx + arm, cy);
        g.DrawLine(ThinPen, cx, cy - arm, cx, cy - 3);
        g.DrawLine(ThinPen, cx, cy + 3, cx, cy + arm);
    }

    private static void DrawPick(Graphics g, float cx, float cy)
    {
        const float arm = 10f;
        g.DrawLine(SymbolPen, cx - arm, cy, cx + arm, cy);
        g.DrawLine(SymbolPen, cx, cy - arm, cx, cy + arm);
        g.DrawEllipse(ThinPen, cx - 3, cy - 3, 6, 6);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _diamond.Dispose();
        _fpv.Dispose();
        _fpvText.Dispose();
        _nose.Dispose();
        _azimuth.Dispose();
        _pick.Dispose();
        _textFont.Dispose();
        _textBrush.Dispose();
    }

    // =====================================================================
    // 单个符号窗口
    // =====================================================================
    private sealed class SymbolForm : Form
    {
        private Bitmap _surface;
        private int _w, _h;
        private bool _visible;
        private int _left = int.MinValue, _top = int.MinValue;

        public SymbolForm(int w, int h)
        {
            _w = w; _h = h;
            _surface = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(w, h);
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint, true);
            IntPtr _ = Handle;   // 提前建句柄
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

        public void EnsureSize(int w, int h)
        {
            if (w == _w && h == _h) return;
            _surface.Dispose();
            _w = w; _h = h;
            _surface = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            Size = new Size(w, h);
        }

        public void Render(Action<Graphics> draw)
        {
            using Graphics g = Graphics.FromImage(_surface);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            g.Clear(Color.Transparent);
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            draw(g);
        }

        public void Place(int left, int top)
        {
            SetWindowPos(Handle, HWND_TOPMOST, left, top, _w, _h,
                SWP_NOACTIVATE | SWP_SHOWWINDOW);
            _left = left; _top = top;
            Push(left, top);
            _visible = true;
        }

        /// <summary>同一位置重复推送（内容变了但位置没变）。</summary>
        public void Push(int left, int top)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;
            IntPtr memDc = IntPtr.Zero, hBmp = IntPtr.Zero, oldBmp = IntPtr.Zero;
            try
            {
                memDc = CreateCompatibleDC(screenDc);
                hBmp = _surface.GetHbitmap(Color.FromArgb(0));
                oldBmp = SelectObject(memDc, hBmp);
                var size = new SIZE(_w, _h);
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

        public void HideForm()
        {
            if (!_visible) return;
            if (IsHandleCreated)
            {
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW);
            }
            _visible = false;
            _left = int.MinValue;
            _top = int.MinValue;
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _surface?.Dispose();
            base.Dispose(disposing);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; public SIZE(int w, int h) { cx = w; cy = h; } }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; public POINT(int x, int y) { this.x = x; this.y = y; } }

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
            ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
