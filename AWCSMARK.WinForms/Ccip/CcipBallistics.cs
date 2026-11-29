using System;

namespace AWCSMARK.Ccip;

/// <summary>积分结果。字段对齐 <c>milsight.ballistics.Impact</c>（max_y 只用于内部统计，未暴露）。</summary>
public sealed class Impact
{
    public bool Hit;
    public Vec3 Pos;
    public double T;
    public double Speed;
    public int Steps;
    /// <summary>整条弹道里出现过的最大马赫数。</summary>
    public double MaxMach;
}

/// <summary>
/// 弹道积分器：对 (位置, 速度) 做 RK4，
/// <c>a = 重力 + 阻力 + (可选) 发动机推力</c>，
/// <c>drag = -0.5·rho(h)·|v_rel|·Cx(M)·S/m·v_rel</c>。
/// 逐行对应 <c>F:\milsight\milsight\ballistics.py</c>。
/// </summary>
public static class CcipBallistics
{
    /// <summary>积分器使用的重力加速度（Python <c>GRAVITY</c>）。</summary>
    public const double Gravity = 9.81;

    /// <summary>单次积分的最大步数（Python <c>MAX_STEPS</c>）。</summary>
    public const int MaxSteps = 20000;

    /// <summary>
    /// DCS 跨音速阻力曲线：cx_coeff = (k0 基准, k1 跨音速峰值, k2 上升指数,
    /// k3 超音速基准, k4 下降指数)。
    /// </summary>
    public static double MachDragFactor(double mach, double[] cx)
    {
        if (cx == null || cx.Length < 5) throw new ArgumentException("cx_coeff 需要 5 个系数", nameof(cx));

        double k0 = cx[0], k1 = cx[1], k2 = cx[2], k3 = cx[3], k4 = cx[4];
        double m = mach;
        if (m < 0.6) return k0;
        if (m < 0.9)
        {
            double t = (m - 0.6) / 0.3;
            return k0 + (k1 - k0) * Math.Pow(t, k2);
        }
        if (m < 1.1) return k1;
        if (m < 1.4)
        {
            double t = (m - 1.1) / 0.3;
            return k1 + (k3 - k1) * Math.Pow(t, k4);
        }
        return k3;
    }

    /// <summary>
    /// 一直积分到弹丸穿过地面。
    /// <paramref name="ground"/> 返回地面高度（MSL, m），采样不可用时返回 null；
    /// <paramref name="flatGround"/> 是那种情况下的兜底高度。
    /// </summary>
    public static Impact Simulate(Vec3 pos, Vec3 vel, Weapon weapon,
                                  Func<double, double, double?> ground = null,
                                  double? flatGround = null,
                                  Vec3? thrustDir = null,
                                  double dt = 0.01,
                                  double maxTime = 120.0,
                                  Vec3? wind = null)
    {
        if (weapon == null) throw new ArgumentNullException(nameof(weapon));
        if (dt <= 0.0) throw new ArgumentOutOfRangeException(nameof(dt), "dt must be positive");

        double mass0 = weapon.Mass;
        double area = weapon.Area;
        double[] coeff = weapon.Cx;
        double dragScale = weapon.DragScale;
        double? chuteDelay = weapon.ChuteOpenDelay;
        double chuteFactor = weapon.ChuteCxFactor;
        double chuteCda = weapon.ChuteDragArea;
        double burnTime = weapon.IsRocket ? weapon.BurnTime : 0.0;

        // 恒定推力：burn_time 内累计 burn_dv，质量线性下降
        double thrust0;
        double mdot;
        if (burnTime > 0.0 && weapon.BurnDv != 0.0)
        {
            // a = dv/T 在 t=0 按初始质量缩放，保证积分结果正好是 burn_dv
            thrust0 = mass0 * weapon.BurnDv / burnTime;
            mdot = mass0 * 0.9 / burnTime;   // 燃尽时留一点质量
        }
        else
        {
            thrust0 = 0.0;
            mdot = 0.0;
        }

        Vec3 windVec = wind ?? Vec3.Zero;
        Vec3 thrustVec = Vec3.Zero;
        if (thrust0 > 0.0 && thrustDir.HasValue) thrustVec = thrustDir.Value * thrust0;

        if (weapon.Kind == "gun" && weapon.BoreOffsetM > 0.0 && thrustDir.HasValue)
        {
            pos = pos + thrustDir.Value * weapon.BoreOffsetM;
        }

        var result = new Impact { Hit = false, Pos = pos, T = 0.0, Speed = 0.0, Steps = 0, MaxMach = 0.0 };

        Vec3 Accel(Vec3 p, Vec3 v, double t)
        {
            double m = mass0 - mdot * t;
            if (m < 1.0) m = 1.0;
            Vec3 vrel = v - windVec;
            double spd = vrel.Length;
            double ax = 0.0, ay = 0.0, az = 0.0;
            if (spd > 1e-6)
            {
                double rho = CcipAtmos.Density(p.Y);
                double mach = spd / CcipAtmos.SpeedOfSound(p.Y);
                double cx = MachDragFactor(mach, coeff) * dragScale;
                double extraCda = 0.0;
                if (chuteDelay.HasValue && t >= chuteDelay.Value)
                {
                    if (chuteCda > 0.0) extraCda = chuteCda;
                    else cx *= chuteFactor;
                }
                double k = 0.5 * rho * spd * (cx * area + extraCda) / m;
                ax = -k * vrel.X;
                ay = -k * vrel.Y;
                az = -k * vrel.Z;
                if (mach > result.MaxMach) result.MaxMach = mach;
            }
            if (t < burnTime && thrust0 > 0.0)
            {
                ax += thrustVec.X / m;
                ay += thrustVec.Y / m;
                az += thrustVec.Z / m;
            }
            return new Vec3(ax, ay - Gravity, az);
        }

        double time = 0.0;
        int steps = 0;
        while (time < maxTime && steps < MaxSteps)
        {
            steps++;
            Vec3 p = pos, v = vel;
            double half = dt / 2.0;
            double sixth = dt / 6.0;

            Vec3 k1v = Accel(p, v, time);
            Vec3 k1p = v;

            Vec3 k2v = Accel(p + k1p * half, v + k1v * half, time + half);
            Vec3 k2p = v + k1v * half;

            Vec3 k3v = Accel(p + k2p * half, v + k2v * half, time + half);
            Vec3 k3p = v + k2v * half;

            Vec3 k4v = Accel(p + k3p * dt, v + k3v * dt, time + dt);
            Vec3 k4p = v + k3v * dt;

            Vec3 nv = new Vec3(
                v.X + sixth * (k1v.X + 2.0 * k2v.X + 2.0 * k3v.X + k4v.X),
                v.Y + sixth * (k1v.Y + 2.0 * k2v.Y + 2.0 * k3v.Y + k4v.Y),
                v.Z + sixth * (k1v.Z + 2.0 * k2v.Z + 2.0 * k3v.Z + k4v.Z));
            Vec3 np = new Vec3(
                p.X + sixth * (k1p.X + 2.0 * k2p.X + 2.0 * k3p.X + k4p.X),
                p.Y + sixth * (k1p.Y + 2.0 * k2p.Y + 2.0 * k3p.Y + k4p.Y),
                p.Z + sixth * (k1p.Z + 2.0 * k2p.Z + 2.0 * k3p.Z + k4p.Z));

            double? gh = GroundAt(ground, np.X, np.Z, flatGround);
            if (gh.HasValue && np.Y <= gh.Value)
            {
                // 穿越瞬间做线性细化
                double? prevH = GroundAt(ground, p.X, p.Z, flatGround);
                double frac = 1.0;
                if (prevH.HasValue && p.Y > prevH.Value)
                {
                    double denom = (p.Y - prevH.Value) - (np.Y - gh.Value);
                    if (denom > 1e-9)
                    {
                        frac = (p.Y - prevH.Value) / denom;
                        frac = Math.Min(1.0, Math.Max(0.0, frac));
                    }
                }
                Vec3 hp = new Vec3(
                    p.X + (np.X - p.X) * frac,
                    p.Y + (np.Y - p.Y) * frac,
                    p.Z + (np.Z - p.Z) * frac);
                Vec3 hv = new Vec3(
                    v.X + (nv.X - v.X) * frac,
                    v.Y + (nv.Y - v.Y) * frac,
                    v.Z + (nv.Z - v.Z) * frac);
                result.Hit = true;
                result.Pos = hp;
                result.T = time + dt * frac;
                result.Speed = hv.Length;
                result.Steps = steps;
                return result;
            }

            pos = np;
            vel = nv;
            time += dt;
        }

        result.Pos = pos;
        result.T = maxTime;
        result.Speed = vel.Length;
        result.Steps = steps;
        return result;
    }

    /// <summary>
    /// 落点低于机身 fwd 轴的角度，毫弧度；正值表示落点比机头低。
    /// 瞄准具自身的安装偏置由瞄准具 profile 在之后叠加。
    /// </summary>
    public static double DepressionMrad(Vec3 releasePos, Vec3 impactPos, Vec3 fwd, Vec3 up)
    {
        Vec3 d = impactPos - releasePos;
        double along = Vec3.Dot(d, fwd);
        double below = -Vec3.Dot(d, up);
        if (along <= 1e-6) return 0.0;
        return Math.Atan2(below, along) * 1000.0;
    }

    private static double? GroundAt(Func<double, double, double?> ground, double x, double z, double? fallback)
    {
        if (ground != null)
        {
            double? h = ground(x, z);
            if (h.HasValue) return h;
        }
        return fallback;
    }
}
