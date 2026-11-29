using System;

namespace AWCSMARK.Ccip;

/// <summary>集束弹的布撒引信：按时间（秒）或离地高度（米）开舱。</summary>
public sealed class FuzeSettings
{
    /// <summary>time / height；空或 fixed 表示用武器自带的 DCS 时序。</summary>
    public string Mode = "";
    public double Value;

    public bool IsSet => (Mode == "time" || Mode == "height") && Value > 0.0 && !double.IsNaN(Value);
}
