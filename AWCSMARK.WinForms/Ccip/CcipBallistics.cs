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
    /// <summary>true = 终点是引信空中起爆（不是触地）。</summary>
    public bool Airburst;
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

    /// <summary>DCS 弹道积分器用的固定重力（ballistics_dcs 里写死 9.8）。</summary>
    public const double DcsGravity = 9.8;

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
    /// <summary>
    /// DCS 的 cx5 曲线（ballistics_dcs.cx_interp）：
    /// M ≤ c2 → c3；M &gt; c4 → c1/√(M²−1)；中间用 Hermite 从 (c2,c3) 过渡到 (c4, c1/√(c4²−1))。
    /// 注意语义和 <see cref="MachDragFactor"/> 完全不同：这里是绝对 Cx，不是倍率。
    /// </summary>
    public static double CxInterp(double mach, double[] cx)
    {
        if (cx == null || cx.Length < 5) return 0.25;
        double c0 = cx[0], c1 = cx[1], c2 = cx[2], c3 = cx[3], c4 = cx[4];

        if (mach <= c2) return c3;
        if (mach > c4)
        {
            double d = mach * mach - 1.0;
            return d > 1e-12 ? c1 / Math.Sqrt(d) : c1;
        }

        double f0 = c3;
        double f1 = c1 / Math.Sqrt(Math.Max(1e-12, c4 * c4 - 1.0));
        double d0 = 0.0;
        double d1 = -c0 * c1 * c4 / Math.Pow(Math.Max(1e-12, c4 * c4 - 1.0), 1.5);
        double h = c4 - c2;
        if (h <= 1e-12) return f0;

        double t = (mach - c2) / h;
        double t2 = t * t, t3 = t2 * t;
        double h00 = 2.0 * t3 - 3.0 * t2 + 1.0;
        double h10 = t3 - 2.0 * t2 + t;
        double h01 = -2.0 * t3 + 3.0 * t2;
        double h11 = t3 - t2;
        return h00 * f0 + h10 * h * d0 + h01 * f1 + h11 * h * d1;
    }

    /// <summary>
    /// 一直积分到弹丸穿过地面（DCS 同款物理）。
    /// 阻力 = 0.5·ρ(h)·v²·(cd·area·cx(M))/m，ρ 用任务大气（缺失时 ISA），
    /// g = 9.81·(R/(R+h))²；支持减速伞（chute）、火箭推力、集束弹子弹药（质心近似）。
    /// </summary>
    public static Impact Simulate(Vec3 pos, Vec3 vel, Weapon weapon,
                                  Func<double, double, double?> ground = null,
                                  double? flatGround = null,
                                  Vec3? thrustDir = null,
                                  double dt = 0.01,
                                  double maxTime = 120.0,
                                  Vec3? wind = null,
                                  Atmosphere atmosphere = null,
                                  FuzeSettings fuze = null,
                                  Func<double, Vec3> windAt = null)
    {
        if (weapon == null) throw new ArgumentNullException(nameof(weapon));
        if (dt <= 0.0) throw new ArgumentOutOfRangeException(nameof(dt), "dt must be positive");

        Atmosphere atmos = atmosphere ?? Atmosphere.Standard;

        double mass0 = weapon.Mass;
        double cd = weapon.Cd;
        // 参考面积：炸弹用 datamine 的 area；火箭/机炮的 area 是 0，
        // 必须回退到 π/4·caliber²（BabyFoxSight 的 simulate_dcs / simulate_wfmnurs 都是这么算的），
        // 否则阻力整项为 0，火箭射程会多出 50% 以上。
        double area = weapon.Area;
        double[] coeff = weapon.Cx ?? new[] { 1.0, 0.29, 0.71, 0.14, 1.28 };
        double chuteDelay = weapon.ChuteOpenDelay ?? double.PositiveInfinity;
        double chuteFactor = weapon.ChuteCxFactor > 1.0 ? weapon.ChuteCxFactor : 1.0;
        double chuteCut = weapon.ChuteCutTime > 0.0 ? weapon.ChuteCutTime : double.PositiveInfinity;
        double chuteCda = weapon.ChuteDragArea;
        if (chuteCda <= 0.0 && weapon.ChuteCx > 0.0 && weapon.ChuteDiam > 0.0)
        {
            chuteCda = weapon.ChuteCx * Math.PI / 4.0 * weapon.ChuteDiam * weapon.ChuteDiam;
        }
        double boosterDelay = weapon.BoosterDelay > 0.0 ? weapon.BoosterDelay : 0.0;

        double fuelMass = weapon.RocketFuelMass > 0.0 ? weapon.RocketFuelMass : 0.0;
        double workTime = weapon.RocketWorkTime > 0.0 ? weapon.RocketWorkTime : 0.0;
        double thrust = (weapon.IsRocket && workTime > 0.0 && fuelMass > 0.0)
            ? weapon.RocketImpulse * fuelMass / workTime * DcsGravity
            : 0.0;

        ClusterSpec cluster = weapon.Cluster;
        Vec3 windVec = wind ?? Vec3.Zero;

        if (weapon.Kind == "gun" && weapon.BoreOffsetM > 0.0 && thrustDir.HasValue)
        {
            pos = pos + thrustDir.Value * weapon.BoreOffsetM;
        }

        var result = new Impact { Hit = false, Pos = pos, T = 0.0, Speed = 0.0, Steps = 0, MaxMach = 0.0 };

        double clusterOpenAt = double.NaN;

        // 引信空爆：非集束弹时 height = 离地起爆高度、time = 起爆延时，弹道停在爆点；
        // 集束弹的 height/time 仍然是「开舱」条件（见 ClusterOpen），这里不重复处理。
        bool fuseIsAirburst = cluster == null || cluster.Mass <= 0.0;
        double airburstHeight = double.NaN;
        double airburstTime = double.NaN;
        if (fuseIsAirburst && fuze != null && fuze.Value > 0.0 && !double.IsNaN(fuze.Value))
        {
            if (fuze.Mode == "height") airburstHeight = fuze.Value;
            else if (fuze.Mode == "time") airburstTime = fuze.Value;
        }

        bool ClusterOpen(double t, Vec3 p)
        {
            if (cluster == null || cluster.Mass <= 0.0) return false;
            if (!double.IsNaN(clusterOpenAt)) return true;
            bool open;
            if (fuze != null && fuze.Mode == "height" && fuze.Value > 0.0)
            {
                double? g = GroundAt(ground, p.X, p.Z, flatGround);
                open = g.HasValue && (p.Y - g.Value) <= fuze.Value;
            }
            else
            {
                double delay = (fuze != null && fuze.Mode == "time" && fuze.Value > 0.0)
                    ? fuze.Value : cluster.OpenDelay;
                open = t >= delay;
            }
            if (open) clusterOpenAt = t;
            return open;
        }

        double BodyMass(double t)
        {
            if (fuelMass <= 0.0 || workTime <= 0.0) return mass0;
            double burn = t - boosterDelay;
            if (burn <= 0.0) return mass0;
            if (burn >= workTime) return mass0 - fuelMass;
            return mass0 - fuelMass * (burn / workTime);
        }

        Vec3 Accel(Vec3 p, Vec3 v, double t)
        {
            double m = BodyMass(t);
            if (m < 0.05) m = 0.05;

            double bodyMass = m;
            double bodyCd = cd;
            double bodyArea = area;
            double bodyCaliber = weapon.Caliber;
            double[] bodyCx = coeff;

            // 集束弹：开箱后按子弹药质心继续飞（无散布）
            bool clusterNow = ClusterOpen(t, p);
            if (clusterNow)
            {
                bodyMass = cluster.Mass;
                bodyCx = cluster.Cx ?? coeff;
                bodyCaliber = cluster.Caliber;
                bodyArea = Math.PI / 4.0 * cluster.Caliber * cluster.Caliber;
                bodyCd = 0.108;
            }

            // 抛投要按高度取风（4 层手填剖面）；不传剖面时用固定风（CCIP 的旧行为）。
            Vec3 windNow = windAt != null ? windAt(p.Y) : windVec;
            Vec3 vrel = v - windNow;
            double spd = vrel.Length;
            double ax = 0.0;
            double ay = -DcsGravity;
            double az = 0.0;

            if (spd > 1e-6)
            {
                double rho = atmos.Density(p.Y);
                double mach = spd / atmos.SpeedOfSound(p.Y);

                double cda;
                if (bodyArea > 0.0 && bodyCx != null)
                {
                    // DCS：参考面积就是 area（口径折算而来）；area=0 的火箭没有阻力项。
                    // 有 16 点 cx0（每 0.2 马赫，实测曲线）时优先用它 —— 5 参数拟合会把
                    // 跨声速阻力峰削平（S-8KOM 实测 0.94 @ M1.2 vs 拟合 ≈0.35），
                    // 射程因此虚高 30%（CCRP 包线 13.4 km vs 实测 ≈9 km）。
                    bool useCx0 = !clusterNow && weapon.Cx0 != null && weapon.Cx0.Length >= 16;
                    double cxNow = useCx0 ? CcipShot.Cx0(mach, weapon.Cx0) : CxInterp(mach, bodyCx);
                    cda = bodyArea * cxNow;
                }
                else if (bodyCd > 0.0 && bodyArea > 0.0)
                {
                    cda = bodyCd * bodyArea;
                }
                else
                {
                    cda = 0.0;
                }

                if (t >= chuteDelay && t < chuteCut)
                {
                    if (chuteCda > 0.0) cda += chuteCda;
                    else cda *= chuteFactor;
                }
                // 集束弹：子弹药自己的伞。BabyFoxSight 的语义是「面积取 max(口径, 伞径)，
                // Cx 用伞的；伞 Cx 缺省时沿用弹体 Cx」，不是把伞面积加到弹体上。
                // 伞的计时也以「子弹药自己的年龄」为准（不是开伞后再计时）。
                if (clusterNow && cluster.ChuteDiam > 0.0)
                {
                    double openT = double.IsNaN(clusterOpenAt) ? cluster.OpenDelay : clusterOpenAt;
                    double childAge = t - openT;
                    bool chuteOn = childAge >= cluster.ChuteOpenDelay &&
                                   (cluster.ChuteCutTime <= 0.0 || childAge < cluster.ChuteCutTime);
                    if (chuteOn)
                    {
                        double d = Math.Max(cluster.Caliber, cluster.ChuteDiam);
                        double chuteCx = cluster.ChuteCx > 0.0 ? cluster.ChuteCx : CxInterp(mach, bodyCx);
                        cda = Math.PI * 0.25 * d * d * chuteCx;
                    }
                }

                double k = 0.5 * rho * spd * cda / bodyMass;
                ax -= k * vrel.X;
                ay -= k * vrel.Y;
                az -= k * vrel.Z;
                if (mach > result.MaxMach) result.MaxMach = mach;
            }

            if (thrust > 0.0 && t >= boosterDelay && t < boosterDelay + workTime)
            {
                Vec3 dir = vrel.Length > 1e-6 ? vrel * (1.0 / vrel.Length) : new Vec3(0.0, 1.0, 0.0);
                ax += dir.X * thrust / m;
                ay += dir.Y * thrust / m;
                az += dir.Z * thrust / m;
            }

            return new Vec3(ax, ay, az);
        }

        double time = 0.0;
        int steps = 0;
        while (time < maxTime && steps < MaxSteps)
        {
            steps++;
            Vec3 p = pos, v = vel;
            // DCS 的积分器是半隐式欧拉（x += v·dt; v += a·dt），不是 RK4
            Vec3 acc = Accel(p, v, time);
            Vec3 nv = new Vec3(v.X + acc.X * dt, v.Y + acc.Y * dt, v.Z + acc.Z * dt);
            Vec3 np = new Vec3(p.X + v.X * dt, p.Y + v.Y * dt, p.Z + v.Z * dt);

            double? gh = GroundAt(ground, np.X, np.Z, flatGround);

            // 引信到点：空中起爆（先于触地判定）
            if (!double.IsNaN(airburstTime) && time + dt >= airburstTime)
            {
                double frac = Math.Min(1.0, Math.Max(0.0, (airburstTime - time) / dt));
                result.Hit = true;
                result.Airburst = true;
                result.Pos = Lerp(p, np, frac);
                result.T = airburstTime;
                result.Speed = Lerp(v, nv, frac).Length;
                result.Steps = steps;
                return result;
            }

            if (!double.IsNaN(airburstHeight) && gh.HasValue)
            {
                double? airPrevH = GroundAt(ground, p.X, p.Z, flatGround);
                if (airPrevH.HasValue)
                {
                    double prevAgl = p.Y - airPrevH.Value;
                    double nowAgl = np.Y - gh.Value;
                    if (prevAgl > airburstHeight && nowAgl <= airburstHeight)
                    {
                        double denom = prevAgl - nowAgl;
                        double frac = denom > 1e-9 ? (prevAgl - airburstHeight) / denom : 1.0;
                        frac = Math.Min(1.0, Math.Max(0.0, frac));
                        result.Hit = true;
                        result.Airburst = true;
                        result.Pos = Lerp(p, np, frac);
                        result.T = time + dt * frac;
                        result.Speed = Lerp(v, nv, frac).Length;
                        result.Steps = steps;
                        return result;
                    }
                }
            }

            if (gh.HasValue && np.Y <= gh.Value)
            {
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
    /// DCS 的 cd 曲线：&lt;0.8 用 cd_sub；0.8~1.0 升到峰值；1.0~1.5 降到超音速值；
    /// 指数用 1/k（对应 DCS 的 cx 表语义）。
    /// </summary>
    public static double DcsMachFactor(double mach, double[] cx)
    {
        if (cx == null || cx.Length < 5) return 1.0;
        double cdSub = cx[0], cdPeak = cx[1], kFront = cx[2], cdSup = cx[3], kRear = cx[4];
        if (mach < 0.8) return cdSub;
        if (mach < 1.0)
        {
            double t = (mach - 0.8) / 0.2;
            double shaped = Math.Pow(t, Math.Max(0.1, 1.0 / Math.Max(kFront, 0.1)));
            return cdSub + (cdPeak - cdSub) * shaped;
        }
        if (mach < 1.5)
        {
            double t = (mach - 1.0) / 0.5;
            double shaped = Math.Pow(t, Math.Max(0.1, 1.0 / Math.Max(kRear, 0.1)));
            return cdPeak + (cdSup - cdPeak) * shaped;
        }
        return cdSup;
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

    /// <summary>线性插值（终止条件落在两步之间时把落点/爆点精确到子步）。</summary>
    private static Vec3 Lerp(Vec3 a, Vec3 b, double t) =>
        new Vec3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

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
