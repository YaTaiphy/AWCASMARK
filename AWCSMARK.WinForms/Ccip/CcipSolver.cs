using System;
using System.Collections.Generic;
using System.Globalization;

namespace AWCSMARK.Ccip;

/// <summary>一次 CCIP 解算结果。字段对应 <c>milsight.solver.Solution</c>。</summary>
public sealed class CcipSolution
{
    public bool Valid;
    /// <summary>空串表示 valid。</summary>
    public string Reason = "";
    public Weapon Weapon;
    public Impact Impact;
    /// <summary>落点相对机身 fwd 轴的下视角，毫弧度。</summary>
    public double Mil;
    public double Tof;
    /// <summary>水平距离 m。</summary>
    public double GroundRange;
    /// <summary>投放到落点的斜距 m。</summary>
    public double SlantRange;
    /// <summary>机体系来源：euler / matrix / euler (matrix ...)。</summary>
    public string BasisSource = "";
    public string[] Warnings = Array.Empty<string>();
    /// <summary>true = 终点来自引信空中起爆（空爆/延时），不是触地。</summary>
    public bool Airburst;
}

/// <summary>
/// 把飞机状态变成瞄准具下压量。整条链路就是：
/// 飞机状态 → 积分弹道 → 落点 → 相对机身 X 轴的下视角（毫弧度）→ 瞄准具刻度。
/// 逐行对应 <c>F:\milsight\milsight\solver.py</c>。
/// </summary>
public static class CcipSolver
{
    /// <summary>低于此速度（m/s）落点解无意义。</summary>
    public const double MinSpeed = 15.0;
    /// <summary>最小离地高度 m。</summary>
    public const double MinAgl = 5.0;
    /// <summary>允许的俯仰绝对值 |deg|。</summary>
    public const double MaxPitch = 80.0;

    public static CcipSolution Solve(AircraftState state, Weapon weapon, TerrainField terrain,
                                     double dt = 0.01, Atmosphere atmosphere = null, FuzeSettings fuze = null)
    {
        if (state == null) return new CcipSolution { Reason = "no state" };
        // C# 侧比 Python 多一层保护：界面允许「未选武器」，Python 的调用方永远有 weapon。
        if (weapon == null) return new CcipSolution { Reason = "no weapon selected" };
        if (terrain == null) terrain = new TerrainField();

        var warnings = new List<string>();

        double age = state.AgeSeconds;
        if (age > 1.0)
        {
            return Fail(string.Format(CultureInfo.InvariantCulture, "no fresh export frame ({0:F1} s old)", age));
        }

        if (state.Speed < MinSpeed)
        {
            return Fail(string.Format(CultureInfo.InvariantCulture, "airspeed too low ({0:F0} m/s)", state.Speed));
        }

        if (Math.Abs(state.Pitch) > MaxPitch)
        {
            return Fail(string.Format(CultureInfo.InvariantCulture, "pitch outside +/-{0:F0} deg", MaxPitch));
        }

        double? flat = terrain.FlatHeight;
        if (flat == null)
        {
            if (state.Ground.HasValue) flat = state.Ground.Value;
            else if (state.Msl.HasValue && state.Agl.HasValue) flat = state.Msl.Value - state.Agl.Value;
        }

        Func<double, double, double?> ground;
        bool groundOk;
        (double X, double Z, double H)[] samples = terrain.Samples;
        if (samples != null && samples.Length > 0)
        {
            ground = terrain.GroundAt;
            groundOk = true;
        }
        else if (flat != null)
        {
            ground = null;
            groundOk = true;
        }
        else
        {
            ground = null;
            groundOk = false;
        }

        if (!groundOk)
        {
            return Fail("no ground reference (LoGetAltitude and AGL both missing)");
        }

        double? agl = state.Msl.HasValue ? state.Msl.Value - flat : state.Agl;
        if (agl.HasValue && agl.Value < MinAgl)
        {
            return Fail(string.Format(CultureInfo.InvariantCulture, "too low (AGL {0:F0} m)", agl.Value));
        }

        // 火箭走 BabyFoxSight 的 wfmnurs 路径（管口/管段加速 + 弹体轴推力 + 质量流 + cx0）；
        // 机炮走 cannon_dcs 路径（炮口偏移/方向 + 自适应步长 + 显式欧拉）；炸弹仍是点质量 DCS 模型。
        Vec3 pos = state.Pos;
        Vec3 vel = state.Vel;
        Vec3 thrustDir = state.ValidatedBasis().Fwd;
        Impact impact;
        if (weapon.IsRocket)
        {
            impact = CcipShot.Rocket(state, weapon, ground, flat, atmosphere ?? Atmosphere.Standard, fuze);
        }
        else
        {
            (pos, vel, thrustDir) = Release(weapon, state);
            impact = weapon.Kind == "gun"
                ? CcipShot.Gun(pos, vel, thrustDir, weapon, ground, flat, atmosphere ?? Atmosphere.Standard)
                : CcipBallistics.Simulate(pos, vel, weapon, ground, flat, thrustDir, dt,
                                          // 带伞的子弹药要飘两分钟（BLG-66 实测 119 s），
                                          // 集束弹给足 300 s，普通弹维持 120 s
                                          maxTime: weapon.Cluster != null ? 300.0 : 120.0,
                                          atmosphere: atmosphere, fuze: fuze);
        }
        if (!impact.Hit)
        {
            return new CcipSolution
            {
                Valid = false,
                Reason = "no impact within the integration window",
                Weapon = weapon,
                Impact = impact,
            };
        }

        (Vec3 fwd, Vec3 up, _, string basisSource) = state.ValidatedBasis();
        double mil = CcipBallistics.DepressionMrad(pos, impact.Pos, fwd, up);

        if (mil < -20.0) warnings.Add("impact point is above the nose (negative depression)");
        if (basisSource != "euler" && basisSource != "matrix") warnings.Add("basis: " + basisSource);
        if (weapon.Status != "ok") warnings.Add("weapon data " + weapon.Status);
        if (terrain.Mode != "strip") warnings.Add("flat ground assumption");

        double groundRange = double.Hypot(impact.Pos.X - pos.X, impact.Pos.Z - pos.Z);
        double slateX = impact.Pos.X - pos.X;
        double slateY = impact.Pos.Y - pos.Y;
        double slateZ = impact.Pos.Z - pos.Z;
        double slant = Math.Sqrt(slateX * slateX + slateY * slateY + slateZ * slateZ);

        return new CcipSolution
        {
            Valid = true,
            Reason = "",
            Weapon = weapon,
            Impact = impact,
            Mil = mil,
            Tof = impact.T,
            GroundRange = groundRange,
            SlantRange = slant,
            BasisSource = basisSource,
            Warnings = warnings.ToArray(),
            Airburst = impact.Airburst,
        };
    }

    /// <summary>投放瞬间的 (位置, 速度, 推力方向)。抛投解算复用同一套投放几何。</summary>
    internal static (Vec3 Pos, Vec3 Vel, Vec3 ThrustDir) Release(Weapon weapon, AircraftState state)
    {
        (Vec3 fwd, Vec3 up, Vec3 right, string _) = state.ValidatedBasis();
        Vec3 pos = state.Pos;
        Vec3 vel = state.Vel;
        if (weapon.Kind == "gun")
        {
            // 炮口偏移 + 炮口方向都来自 DCS 的炮位安装表（机体系 前/上/右）
            Vec3 dir = fwd;
            if (weapon.BoreDir != null && weapon.BoreDir.Length >= 3)
            {
                Vec3 custom = fwd * weapon.BoreDir[0] + up * weapon.BoreDir[1] + right * weapon.BoreDir[2];
                if (custom.Length > 1e-6) dir = custom.Normalized();
            }
            if (weapon.BoreOffsetX != 0.0 || weapon.BoreOffsetY != 0.0 || weapon.BoreOffsetZ != 0.0)
            {
                pos = pos + fwd * weapon.BoreOffsetX + up * weapon.BoreOffsetY + right * weapon.BoreOffsetZ;
            }
            // 炮弹沿炮膛方向离开，已经带着飞机速度
            vel = vel + dir * weapon.MuzzleVelocity;
            return (pos, vel, dir);
        }
        if (weapon.IsRocket)
        {
            LauncherProfile launcher = LauncherDb.Select(state.Aircraft, weapon.LauncherKey);
            if (launcher != null)
            {
                double pitch = launcher.PitchDeg * (Math.PI / 180.0);
                Vec3 dir = (fwd * Math.Cos(pitch) + up * Math.Sin(pitch)).Normalized();
                pos = pos + fwd * launcher.OriginX + up * launcher.OriginY + right * launcher.OriginZ;
                if (launcher.ReleaseS > 0.0) pos = pos + vel * launcher.ReleaseS;
                return (pos, vel, dir);
            }
        }
        // 固定布撒器：投放瞬间带一个弹射速度（机体系 前/上/右），例如 CBU-38/A 向下 10 m/s
        if (weapon.FixedDispenser && weapon.DispenserEject != null && weapon.DispenserEject.Length >= 3)
        {
            vel = vel + fwd * weapon.DispenserEject[0]
                      + up * weapon.DispenserEject[1]
                      + right * weapon.DispenserEject[2];
        }
        return (pos, vel, fwd);
    }

    private static CcipSolution Fail(string reason) => new CcipSolution { Valid = false, Reason = reason };
}
