using System;

namespace AWCSMARK.Ccip;

/// <summary>
/// 抛投（上抛投弹）解算：把「现在投放会落在哪」积到目标海拔的常量平面，
/// 再和瞄准点比。窗口（最晚/最远拉起距离）另算，低频调用。
/// </summary>
public static class TossSolver
{
    /// <summary>「投放」判据：沿方位线误差 m。</summary>
    public const double FireAlongM = 12.0;
    /// <summary>「投放」判据：横向误差 m。</summary>
    public const double FireCrossM = 10.0;
    /// <summary>预武装（准备投放）阈值 m。</summary>
    public const double ArmAlongM = 60.0;

    private const double MaxTossTime = 90.0;
    private const double DefaultDt = 0.01;
    private const double WindowDt = 0.02;

    /// <summary>瞄准点 = 目标 − 靠前量 × 方位单位向量（水平）。</summary>
    public static Vec3 AimPoint(AircraftState state, TossSettings settings)
    {
        Vec3 target = new Vec3(settings.TargetX, settings.TargetAltitudeM, settings.TargetZ);
        if (settings.OffsetM <= 0.0 || state == null) return target;

        Vec3 unit = settings.AimUnit;
        if (unit.Length < 0.5)
        {
            double dx = settings.TargetX - state.Pos.X;
            double dz = settings.TargetZ - state.Pos.Z;
            double n = Math.Sqrt(dx * dx + dz * dz);
            if (n < 1.0) return target;
            unit = new Vec3(dx / n, 0.0, dz / n);
        }

        return new Vec3(target.X - unit.X * settings.OffsetM,
                        target.Y,
                        target.Z - unit.Z * settings.OffsetM);
    }

    /// <summary>
    /// 单帧解算：从当前状态投放，积到目标海拔平面，返回落点与误差。
    /// 一次调用 = 一次前向积分。
    /// </summary>
    public static TossSolution Solve(AircraftState state, Weapon weapon, TossSettings settings,
                                     Atmosphere atmosphere, FuzeSettings fuze, double dt = DefaultDt)
    {
        var solution = new TossSolution();

        if (state == null) { solution.Reason = "no state"; return solution; }
        if (weapon == null) { solution.Reason = "no weapon"; return solution; }
        if (settings == null || !settings.HasTarget) { solution.Reason = "no target"; return solution; }

        Vec3 aim = AimPoint(state, settings);
        double dx = aim.X - state.Pos.X;
        double dz = aim.Z - state.Pos.Z;
        double range = Math.Sqrt(dx * dx + dz * dz);
        if (!(range > 1.0))
        {
            solution.Reason = "target too close";
            return solution;
        }

        Vec3 unit = new Vec3(dx / range, 0.0, dz / range);
        Vec3 right = new Vec3(-unit.Z, 0.0, unit.X);

        solution.RangeM = range;
        solution.BearingDeg = BearingDeg(unit);
        solution.HeadingErrorDeg = WrapDeg(solution.BearingDeg - state.Heading);
        solution.ClosureMps = Vec3.Dot(state.Vel, unit);

        Impact impact;
        if (weapon.IsRocket)
        {
            impact = CcipShot.Rocket(state, weapon, null, settings.TargetAltitudeM, atmosphere, fuze);
        }
        else
        {
            (Vec3 pos, Vec3 vel, Vec3 thrustDir) = CcipSolver.Release(weapon, state);
            impact = weapon.Kind == "gun"
                ? CcipShot.Gun(pos, vel, thrustDir, weapon, null, settings.TargetAltitudeM, atmosphere)
                : CcipBallistics.Simulate(
                    pos, vel, weapon,
                    ground: null,
                    flatGround: settings.TargetAltitudeM,
                    thrustDir: thrustDir,
                    dt: dt,
                    maxTime: MaxTossTime,
                    wind: null,
                    atmosphere: atmosphere,
                    // 抛投的终点是「目标高度平面」而不是地形，空爆高度会被当成到这个平面的距离，
                    // 没有物理意义；所以只有集束弹的开舱引信在抛投里生效。
                    fuze: weapon.Cluster != null ? fuze : null,
                    windAt: settings.Wind != null && !settings.Wind.IsZero ? settings.Wind.At : (Func<double, Vec3>)null);
        }

        if (!impact.Hit)
        {
            solution.Reason = "no impact within window";
            return solution;
        }

        solution.Impact = impact.Pos;
        solution.Tof = impact.T;

        double ex = impact.Pos.X - aim.X;
        double ez = impact.Pos.Z - aim.Z;
        solution.AlongErrorM = ex * unit.X + ez * unit.Z;
        solution.CrossErrorM = ex * right.X + ez * right.Z;

        solution.Armed = Math.Abs(solution.AlongErrorM) < ArmAlongM;
        solution.Fire = Math.Abs(solution.AlongErrorM) <= FireAlongM &&
                        Math.Abs(solution.CrossErrorM) <= FireCrossM;
        solution.Valid = true;
        return solution;
    }

    /// <summary>
    /// 拉起窗口：在计划拉起高度按 θ 投放的射程 = 最近（再近必远弹）；
    /// 爬到能量上限的高度按 θ 投放的射程 = 最远（再远必近弹）。
    /// 一次调用 = 两次前向积分，只该在低频（约 1 Hz）调用。
    /// </summary>
    public static TossWindow Window(AircraftState state, Weapon weapon, TossSettings settings,
                                    Atmosphere atmosphere, double dt = WindowDt)
    {
        var window = new TossWindow();
        if (state == null || weapon == null || settings == null || !settings.HasTarget) return window;

        double speed = state.Vel.Length;
        if (!(speed > 30.0)) return window;

        double pullHeight = double.IsFinite(settings.PullHeightM)
            ? settings.PullHeightM
            : (state.Msl ?? state.Pos.Y);
        if (!double.IsFinite(pullHeight)) return window;

        double theta = Math.Max(0.0, Math.Min(80.0, settings.AngleDeg)) * (Math.PI / 180.0);
        double sinTheta = Math.Sin(theta);
        double cosTheta = Math.Cos(theta);

        Vec3 aim = AimPoint(state, settings);
        double dx = aim.X - state.Pos.X;
        double dz = aim.Z - state.Pos.Z;
        double n = Math.Sqrt(dx * dx + dz * dz);
        if (!(n > 1.0)) return window;
        Vec3 unit = new Vec3(dx / n, 0.0, dz / n);
        Vec3 dir = (unit * cosTheta + Vec3.UpAxis * sinTheta).Normalized();

        Func<double, Vec3> windAt = settings.Wind != null && !settings.Wind.IsZero
            ? settings.Wind.At
            : null;

        double near = RangeAt(dir, speed, pullHeight, settings.TargetAltitudeM, weapon, atmosphere, windAt, dt);
        if (!double.IsFinite(near)) return window;

        double climb = speed * sinTheta * Math.Clamp(settings.ExtraPullSeconds, 1.0, 20.0);
        double far = RangeAt(dir, speed, pullHeight + climb, settings.TargetAltitudeM, weapon, atmosphere, windAt, dt);
        if (!double.IsFinite(far)) far = near;

        window.NearM = near;
        window.FarM = Math.Max(near, far);
        window.SuggestM = Math.Min(window.FarM,
            near + Math.Max(0.0, speed * cosTheta) * Math.Max(0.0, settings.SuggestMarginSeconds));
        window.Valid = window.FarM > 1.0;
        return window;
    }

    /// <summary>方位角（度，0 = 北，顺时针到 360）。</summary>
    public static double BearingDeg(Vec3 horizontalUnit)
    {
        double deg = Math.Atan2(horizontalUnit.Z, horizontalUnit.X) * (180.0 / Math.PI);
        return deg < 0.0 ? deg + 360.0 : deg;
    }

    /// <summary>角差包到 (−180, 180]；正 = 目标在右侧。</summary>
    public static double WrapDeg(double deg)
    {
        double value = (deg + 180.0) % 360.0;
        if (value < 0.0) value += 360.0;
        return value - 180.0;
    }

    private static double RangeAt(Vec3 dir, double speed, double heightM, double targetAltitudeM,
                                  Weapon weapon, Atmosphere atmosphere, Func<double, Vec3> windAt, double dt)
    {
        Vec3 pos = new Vec3(0.0, heightM, 0.0);
        Vec3 vel = dir * speed;

        Impact impact = CcipBallistics.Simulate(
            pos, vel, weapon,
            ground: null,
            flatGround: targetAltitudeM,
            thrustDir: dir,
            dt: dt,
            maxTime: MaxTossTime,
            wind: null,
            atmosphere: atmosphere,
            fuze: null,
            windAt: windAt);

        if (!impact.Hit) return double.NaN;
        return Math.Sqrt(impact.Pos.X * impact.Pos.X + impact.Pos.Z * impact.Pos.Z);
    }
}
