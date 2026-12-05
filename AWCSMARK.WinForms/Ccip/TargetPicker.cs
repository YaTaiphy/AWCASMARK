using System;
using System.Drawing;
using System.Windows.Forms;

namespace AWCSMARK.Ccip;

/// <summary>
/// 通用「从 F10 地图取点」：进入取点态后在 DCS 窗口正中画准心，
/// 用户把地图拖到目标在准心下，再点一次取样。
/// 取到的点来自 DCS Export 的相机位置（F10 里就是地图焦点）+ 该点地形高。
/// <para>
/// 叠加层**按需创建**：不取点时一个窗口都不存在，取样/退出后立即释放，
/// 避免常驻 5 个隐藏的分层窗口。
/// </para>
/// </summary>
public sealed class TargetPicker : IDisposable
{
    private readonly Func<(bool Ok, double X, double Z, double Alt, string Reason)> _sample;
    private readonly System.Windows.Forms.Timer _timer;

    private CcrpOverlay _overlay;
    private bool _disposed;

    public event Action<double, double, double> Picked;
    public event Action<string> Failed;

    public bool Active { get; private set; }

    public TargetPicker(Func<(bool Ok, double X, double Z, double Alt, string Reason)> sample)
    {
        _sample = sample;
        _timer = new System.Windows.Forms.Timer { Interval = 250 };
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>未取点则进入取点态；已在取点态则取样。</summary>
    public void Toggle()
    {
        if (Active) Sample();
        else Start();
    }

    /// <summary>直接取样（不要求先进取点态）；会顺便收掉准心。</summary>
    public void SampleNow() => Sample();

    public void Start()
    {
        if (_disposed) return;
        Active = true;
        if (_overlay == null)
        {
            _overlay = new CcrpOverlay();
            _overlay.FollowDcs(force: true);
        }
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        if (!Active || _overlay == null) return;
        if (!_overlay.FollowDcs())
        {
            _overlay.HideAll();
            return;
        }
        Rectangle client = _overlay.Client;
        if (client.Width <= 0 || client.Height <= 0) return;
        _overlay.Update(new CcrpHud
        {
            ShowPickCross = true,
            PickX = client.Width / 2.0,
            PickY = client.Height / 2.0,
        });
    }

    private void Sample()
    {
        _timer.Stop();
        Active = false;
        ReleaseOverlay();

        if (_sample == null)
        {
            Failed?.Invoke("没有 DCS 数据源");
            return;
        }

        var result = _sample();
        if (!result.Ok)
        {
            Failed?.Invoke(string.IsNullOrEmpty(result.Reason) ? "取点失败" : result.Reason);
            return;
        }
        Picked?.Invoke(result.X, result.Z, result.Alt);
    }

    private void ReleaseOverlay()
    {
        if (_overlay == null) return;
        try { _overlay.HideAll(); } catch (Exception) { }
        try { _overlay.Dispose(); } catch (Exception) { }
        _overlay = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        ReleaseOverlay();
    }
}
