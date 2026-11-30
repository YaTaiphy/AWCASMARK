using System;
using System.Globalization;

namespace AWCSMARK.Ccip;

/// <summary>投弹页的两种模式。</summary>
public enum CcipMode
{
    Ccip = 0,
    Toss = 1,
}

/// <summary>
/// 抛投用的风剖面：DCS 天气面板给的 4 层风速（地表 / 500 / 2000 / 8000 m）+ 一个风向。
/// 层间按高度线性插值，超过 8000 m 用顶层值；风向按 DCS 习惯填「来向」。
/// 程序不自己读天气，全部由用户手填（对应需求：不考虑自动风，用户自己填）。
/// </summary>
public sealed class WindProfile
{
    public const double Layer0M = 0.0;
    public const double Layer500M = 500.0;
    public const double Layer2000M = 2000.0;
    public const double Layer8000M = 8000.0;

    /// <summary>地表风速 m/s。</summary>
    public double SurfaceMps;
    public double At500Mps;
    public double At2000Mps;
    public double At8000Mps;

    /// <summary>风向「来向」，度，0 = 北，顺时针。</summary>
    public double FromDeg;

    public bool IsZero =>
        SurfaceMps <= 0.0 && At500Mps <= 0.0 && At2000Mps <= 0.0 && At8000Mps <= 0.0;

    /// <summary>按高度取风速（m/s）。0 m 以下取地表值，8000 m 以上取顶层值。</summary>
    public double SpeedAt(double heightM)
    {
        if (!double.IsFinite(heightM)) return 0.0;
        if (heightM <= Layer0M) return Math.Max(0.0, SurfaceMps);
        if (heightM < Layer500M)
        {
            return Lerp(SurfaceMps, At500Mps, heightM / Layer500M);
        }
        if (heightM < Layer2000M)
        {
            return Lerp(At500Mps, At2000Mps, (heightM - Layer500M) / (Layer2000M - Layer500M));
        }
        if (heightM < Layer8000M)
        {
            return Lerp(At2000Mps, At8000Mps, (heightM - Layer2000M) / (Layer8000M - Layer2000M));
        }
        return Math.Max(0.0, At8000Mps);
    }

    /// <summary>按高度取风矢量（世界系 X=北, Z=东）。</summary>
    public Vec3 At(double heightM)
    {
        double speed = SpeedAt(heightM);
        if (speed <= 0.0) return Vec3.Zero;

        // 来向 → 去向
        double toward = (FromDeg + 180.0) * (Math.PI / 180.0);
        return new Vec3(speed * Math.Cos(toward), 0.0, speed * Math.Sin(toward));
    }

    public WindProfile Clone() => (WindProfile)MemberwiseClone();

    public string Signature() => string.Format(CultureInfo.InvariantCulture,
        "{0:F1}|{1:F1}|{2:F1}|{3:F1}|{4:F0}",
        SurfaceMps, At500Mps, At2000Mps, At8000Mps, FromDeg);

    private static double Lerp(double a, double b, double t)
    {
        if (t < 0.0) t = 0.0;
        if (t > 1.0) t = 1.0;
        return a + (b - a) * t;
    }
}

/// <summary>
/// 抛投输入（全部 SI 单位）。目标海拔是「常量平面」：积分终止条件与落点判定都用它，
/// 不用飞机下方的地形（抛投落点在几公里外，飞机下方地面不成立）。
/// </summary>
public sealed class TossSettings
{
    /// <summary>目标 X（北向，m）。</summary>
    public double TargetX;
    /// <summary>目标 Z（东向，m）。</summary>
    public double TargetZ;
    /// <summary>目标海拔 MSL（m）。</summary>
    public double TargetAltitudeM;

    /// <summary>上抛角（投放瞬间的机身俯仰），度。</summary>
    public double AngleDeg = 30.0;

    /// <summary>计划拉起高度 MSL；NaN = 用当前高度。</summary>
    public double PullHeightM = double.NaN;

    /// <summary>瞄准点相对目标靠前多少米（朝载机一侧偏移）。</summary>
    public double OffsetM;

    /// <summary>按键提前量 s：显示值 = 剩余时间 − 该值。</summary>
    public double LeadSeconds;

    /// <summary>拉起窗口的「太早」余量 s（爬升能量上限）。</summary>
    public double ExtraPullSeconds = 8.0;

    /// <summary>建议拉起点相对最近拉起点多留几秒。</summary>
    public double SuggestMarginSeconds = 2.5;

    public WindProfile Wind = new WindProfile();

    /// <summary>开始瞬间冻结的方位单位向量（水平）；零 = 每帧按当前位置算。</summary>
    internal Vec3 AimUnit;

    public bool HasTarget =>
        double.IsFinite(TargetX) && double.IsFinite(TargetZ) && double.IsFinite(TargetAltitudeM);

    public TossSettings Clone()
    {
        var copy = (TossSettings)MemberwiseClone();
        copy.Wind = Wind?.Clone() ?? new WindProfile();
        return copy;
    }

    /// <summary>冻结瞄准方向（开始 / 改目标时调用）。</summary>
    public void FreezeAim(AircraftState state)
    {
        AimUnit = Vec3.Zero;
        if (state == null || !HasTarget) return;
        double dx = TargetX - state.Pos.X;
        double dz = TargetZ - state.Pos.Z;
        double n = Math.Sqrt(dx * dx + dz * dz);
        if (n < 1.0) return;
        AimUnit = new Vec3(dx / n, 0.0, dz / n);
    }
}

/// <summary>抛投的可行距离窗口（米，相对瞄准点）。</summary>
public sealed class TossWindow
{
    /// <summary>窗口是否可用（速度/高度/武器数据够）。</summary>
    public bool Valid;
    /// <summary>最近：再近就永远是远弹（最晚拉起距离）。</summary>
    public double NearM;
    /// <summary>最远：爬到能量上限也够不着。</summary>
    public double FarM;
    /// <summary>建议拉起距离（Near 再留一点余量）。</summary>
    public double SuggestM;

    public bool Contains(double rangeM) => Valid && rangeM >= NearM && rangeM <= FarM;
}

/// <summary>抛投一次解算的结果。</summary>
public sealed class TossSolution
{
    public bool Valid;
    public string Reason = "";

    public Vec3 Impact;
    public double Tof;

    /// <summary>到瞄准点的水平距离 m。</summary>
    public double RangeM;
    /// <summary>瞄准方位角（度，0=北，顺时针）。</summary>
    public double BearingDeg;
    /// <summary>方位 − 当前航向，度；正 = 需要右转。</summary>
    public double HeadingErrorDeg;
    /// <summary>沿方位线误差 m；正 = 远弹（越过瞄准点）。</summary>
    public double AlongErrorM;
    /// <summary>横向误差 m；正 = 偏右。</summary>
    public double CrossErrorM;
    /// <summary>沿方位线的接近速度 m/s（正 = 正在接近）。</summary>
    public double ClosureMps;

    /// <summary>进入「可以投放」的预武装区。</summary>
    public bool Armed;
    /// <summary>此刻投放会命中（判据内）。</summary>
    public bool Fire;
}

/// <summary>给页面显示的抛投状态（全部字符串在运行时格式化）。</summary>
public sealed class TossStatus
{
    public bool HasState;
    public bool Valid;

    public double RangeM;
    public double BearingDeg;
    public double HeadingErrorDeg;
    public double AlongErrorM;
    public double CrossErrorM;

    public bool InWindow;
    public bool PastLatest;
    public bool TooFar;

    /// <summary>对齐 / 等待 / 可拉 / 爬升 / 投放 / 过近 / 无解。</summary>
    public string Phase = "idle";

    /// <summary>到建议拉起点的秒数（null = 未知）。</summary>
    public double? SecondsToPull;
    /// <summary>到投放点的秒数（已扣提前量，null = 未知）。</summary>
    public double? Countdown;

    public bool Fire;

    /// <summary>「现在拉！」提示（窗口内、到了建议拉起点）。</summary>
    public bool PullCue;
    /// <summary>提示闪烁的相位：true = 亮，false = 暗。</summary>
    public bool BlinkOn;

    /// <summary>诊断条文字（空 = 正常）。</summary>
    public string Diagnostic = "";
    /// <summary>诊断条是否为告警（红）。</summary>
    public bool DiagnosticWarn;

    public double WindowNearM;
    public double WindowFarM;
    public double WindowSuggestM;
}
