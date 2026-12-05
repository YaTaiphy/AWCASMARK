using System;
using System.Drawing;
using System.Windows.Forms;

namespace AWCSMARK.Ccip;

/// <summary>
/// 通用「从 F10 地图取点」：进入取点态后在 DCS 窗口正中画准心，
/// 用户把地图拖到目标在准心下，再点一次取样。
/// 取到的点来自 DCS Export 的相机位置（F10 里就是地图焦点）+ 该点地形高。
/// </summary>
public sealed class TargetPicker : IDisposable
{
    private readonly CcrpOverlay _overlay = new CcrpOverlay();
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Func<(bool Ok, double X, double Z, double Alt, string Reason)> _sample;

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

    public void Start()
    {
        Active = true;
        _overlay.FollowDcs(force: true);
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        if (!Active) return;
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
        _overlay.HideAll();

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

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
        _overlay.HideAll();
        _overlay.Dispose();
    }
}
