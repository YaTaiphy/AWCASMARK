using System;

namespace AWCSMARK.Ccip;

/// <summary>
/// 火箭/机炮按 BabyFoxSight 的生产路径算：
/// <list type="bullet">
/// <item>火箭：管内/导轨加速 → 自由飞（推力沿弹体轴、质量流、cx0 16 点阻力、位置二阶）</item>
/// <item>机炮：炮口偏移/方向 + 自适应步长（0.05/0.1/0.2）+ 显式欧拉（先位置后速度）</item>
/// </list>
/// 输入仍只用现有导出帧（位置/速度/姿态/QNH），不新增字段。
/// </summary>
public static class CcipShot
{
    private const double G = CcipBallistics.DcsGravity;

    /// <summary>cannon_shells / 弹药表里的 cx0：16 点，每 0.2 马赫。</summary>
    public static double Cx0(double mach, double[] table)
    {
        if (table == null || table.Length < 2) return 0.0;
        double idx = mach / 0.2;
        if (idx <= 0.0) return table[0];
        int i = (int)idx;
        if (i >= table.Length - 1) return table[^1];
        double frac = idx - i;
        return table[i] + (table[i + 1] - table[i]) * frac;
    }

    public static Impact Rocket(AircraftState state, Weapon weapon,
                                Func<double, double, double?> ground, double? flatGround,
                                Atmosphere atmosphere, FuzeSettings fuze)
    {
        (Vec3 fwd, Vec3 up, Vec3 right, _) = state.ValidatedBasis();
        Vec3 pos = state.Pos;
        Vec3 vel = state.Vel;
        Vec3 nose = fwd;

        LauncherProfile launcher = LauncherDb.Select(state.Aircraft, weapon.LauncherKey);
        double releaseM = 0.0;
        if (launcher != null)
        {
            pos = pos + fwd * launcher.OriginX + up * launcher.OriginY + right * launcher.OriginZ;
            if (launcher.PitchDeg != 0.0)
            {
                double pitch = launcher.PitchDeg * (Math.PI / 180.0);
                nose = (fwd * Math.Cos(pitch) + up * Math.Sin(pitch)).Normalized();
            }
            releaseM = launcher.ReleaseS;
        }

        double mass0 = weapon.Mass;
        double fuelFull = Math.Max(0.0, weapon.RocketFuelMass);
        double work = weapon.RocketWorkTime;
        double mdot = work > 1e-9 ? fuelFull / work : 0.0;
        double thrust = (weapon.RocketImpulse > 0.0 && fuelFull > 0.0 && work > 1e-9)
            ? weapon.RocketImpulse * fuelFull / work * G
            : 0.0;

        // ── 管内/导轨加速 ──
        double tubeTime = 0.0;
        double tubeS = weapon.TubeS;
        if (!weapon.RailOpen && tubeS <= 0.0) tubeS = 2.0;

        if (thrust > 0.0 && mdot > 0.0 && (tubeS > 0.0 || releaseM > 0.0))
        {
            if (releaseM > 0.0)
            {
                double dist = 0.0, speed = 0.0, t = 0.0;
                for (int i = 0; i < 256; i++)
                {
                    double m = mass0 - mdot * t;
                    if (m <= 0.01) break;
                    double a = thrust / m - G * nose.Y;
                    dist += speed * 0.01 + 0.5 * a * 0.01 * 0.01;
                    speed += a * 0.01;
                    t += 0.01;
                    if (dist > releaseM)
                    {
                        pos = pos + vel * t + nose * dist;
                        vel = vel + nose * speed;
                        tubeTime = t;
                        break;
                    }
                }
            }
            else
            {
                double tt = Math.Sqrt(2.0 * tubeS * mass0 / thrust);
                tt = Math.Round(tt / 0.01) * 0.01;
                double consumed = mdot * tt;
                if (consumed > 0.0 && consumed < mass0)
                {
                    double dv = thrust / mdot * Math.Log(mass0 / (mass0 - consumed));
                    pos = pos + vel * tt + nose * tubeS;
                    vel = vel + nose * dv;
                    tubeTime = tt;
                }
            }
        }

        // ── 自由飞 ──
        double dry = Math.Max(0.01, mass0 - fuelFull + mdot * 0.01);
        double fuel = Math.Max(0.0, fuelFull - mdot * tubeTime);
        double area = Math.PI / 4.0 * weapon.Caliber * weapon.Caliber;
        double[] cx0 = weapon.Cx0;
        double[] cx5 = weapon.Cx;

        // 四元数姿态（BabyFoxSight 的 _q_* 模型）：q 的 b1 = 弹体轴
        bool attitude = weapon.Ma > 0.0 && weapon.Mw > 0.0 && weapon.CharLen > 0.0 && weapon.Inertia > 0.0;
        Quat q = Quat.FromAxis(nose);
        double oy = 0.0, oz = 0.0;

        var result = new Impact { Hit = false, Pos = pos, T = 0.0, Speed = 0.0, Steps = 0, MaxMach = 0.0 };
        const double dt = 0.01;
        double time = 0.0;
        bool cleared = pos.Y > (flatGround ?? pos.Y);
        int steps = 0;

        while (time < 120.0)
        {
            steps++;
            Vec3 b1 = attitude ? q.Rot(new Vec3(1.0, 0.0, 0.0)) : nose;
            double m = dry + fuel;
            Vec3 air = vel;
            double speed = air.Length;
            double sound = atmosphere.SpeedOfSound(pos.Y);
            double mach = sound > 1e-6 ? speed / sound : 0.0;
            if (mach > result.MaxMach) result.MaxMach = mach;

            Vec3 acc = new Vec3(0.0, -G, 0.0);
            double rho = atmosphere.Density(pos.Y);
            if (speed > 1e-9 && area > 0.0)
            {
                double cx = cx0 != null && cx0.Length >= 16 ? Cx0(mach, cx0) : CcipBallistics.CxInterp(mach, cx5);
                double drag = 0.5 * rho * speed * area * cx / m;
                acc = acc - air * drag;
            }

            // 风标效应：弹体轴朝气流方向转
            if (attitude && speed > 1e-9 && area > 0.0)
            {
                Vec3 b2 = q.Rot(new Vec3(0.0, 1.0, 0.0));
                Vec3 b3 = q.Rot(new Vec3(0.0, 0.0, 1.0));
                double damping = weapon.Mw * weapon.CharLen /
                    Math.Sqrt(speed * speed + Math.Pow(weapon.CharLen * Math.Sqrt(oy * oy + oz * oz), 2.0));
                double ts = 0.5 * rho * speed * speed * area * weapon.CharLen;
                double ty = (-weapon.Ma * Vec3.Dot(air, b3) / speed - damping * oy) * ts / weapon.Inertia;
                double tz = (weapon.Ma * Vec3.Dot(air, b2) / speed - damping * oz) * ts / weapon.Inertia;
                oy += ty * dt;
                oz += tz * dt;
                Quat dq = Quat.Mul(q, new Quat(0.0, 0.0, oy, oz));
                q = Quat.Norm(q + dq * (0.5 * dt));
                b1 = q.Rot(new Vec3(1.0, 0.0, 0.0));
            }

            if (fuel > 1e-12 && thrust > 0.0)
            {
                acc = acc + b1 * (thrust / m);
            }

            Vec3 oldVel = vel;
            vel = vel + acc * dt;
            pos = pos + oldVel * dt + acc * (0.5 * dt * dt);
            if (fuel > 0.0) fuel = Math.Max(0.0, fuel - mdot * dt);
            time += dt;

            double? gy = GroundAt(ground, pos.X, pos.Z, flatGround);
            if (gy.HasValue && pos.Y <= gy.Value && cleared)
            {
                result.Hit = true;
                result.Pos = pos;
                result.T = time;
                result.Speed = vel.Length;
                result.Steps = steps;
                return result;
            }
            if (gy.HasValue && pos.Y > gy.Value) cleared = true;
        }

        result.Pos = pos;
        result.T = time;
        result.Speed = vel.Length;
        result.Steps = steps;
        return result;
    }

    public static Impact Gun(Vec3 pos, Vec3 vel, Vec3 dir, Weapon weapon,
                             Func<double, double, double?> ground, double? flatGround,
                             Atmosphere atmosphere)
    {
        double area = Math.PI / 4.0 * weapon.Caliber * weapon.Caliber;
        double mass = weapon.Mass > 0.0 ? weapon.Mass : 0.1;
        double[] cx5 = weapon.Cx;

        var result = new Impact { Hit = false, Pos = pos, T = 0.0, Speed = 0.0, Steps = 0, MaxMach = 0.0 };
        double time = 0.0;
        int steps = 0;
        bool cleared = pos.Y > (flatGround ?? pos.Y);

        while (time < 120.0)
        {
            double dt = steps >= 450 ? 0.2 : (steps >= 300 ? 0.1 : 0.05);
            steps++;

            double speed = vel.Length;
            double sound = atmosphere.SpeedOfSound(pos.Y);
            double mach = sound > 1e-6 ? speed / sound : 0.0;
            if (mach > result.MaxMach) result.MaxMach = mach;

            double rho = atmosphere.Density(pos.Y);
            double cx = CcipBallistics.CxInterp(mach, cx5);
            double ad = 0.5 * rho * cx * area * speed / mass;
            Vec3 acc = new Vec3(-ad * vel.X, -ad * vel.Y - G, -ad * vel.Z);

            Vec3 prev = pos;
            pos = pos + vel * dt;
            vel = vel + acc * dt;
            time += dt;

            double? gy = GroundAt(ground, pos.X, pos.Z, flatGround);
            if (gy.HasValue && pos.Y <= gy.Value && cleared)
            {
                result.Hit = true;
                result.Pos = pos;
                result.T = time;
                result.Speed = vel.Length;
                result.Steps = steps;
                return result;
            }
            if (gy.HasValue && pos.Y > gy.Value) cleared = true;
        }

        result.Pos = pos;
        result.T = time;
        result.Speed = vel.Length;
        result.Steps = steps;
        return result;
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

/// <summary>四元数 (w,x,y,z)，与 BabyFoxSight 的 _q_* 一致。</summary>
internal readonly struct Quat
{
    public readonly double W;
    public readonly double X;
    public readonly double Y;
    public readonly double Z;

    public Quat(double w, double x, double y, double z)
    {
        W = w;
        X = x;
        Y = y;
        Z = z;
    }

    public static Quat operator +(Quat a, Quat b) => new Quat(a.W + b.W, a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Quat operator *(Quat a, double s) => new Quat(a.W * s, a.X * s, a.Y * s, a.Z * s);

    public static Quat Mul(Quat a, Quat b) => new Quat(
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z,
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W);

    public static Quat Conj(Quat q) => new Quat(q.W, -q.X, -q.Y, -q.Z);

    public static Quat Norm(Quat q)
    {
        double n = Math.Sqrt(q.W * q.W + q.X * q.X + q.Y * q.Y + q.Z * q.Z);
        return n < 1e-12 ? new Quat(1.0, 0.0, 0.0, 0.0) : new Quat(q.W / n, q.X / n, q.Y / n, q.Z / n);
    }

    public Vec3 Rot(Vec3 v)
    {
        Quat r = Mul(Mul(this, new Quat(0.0, v.X, v.Y, v.Z)), Conj(this));
        return new Vec3(r.X, r.Y, r.Z);
    }

    public static Quat FromAxis(Vec3 axis)
    {
        double n = axis.Length;
        if (n < 1e-12) return new Quat(1.0, 0.0, 0.0, 0.0);
        double ang = Math.Acos(Math.Clamp(axis.X / n, -1.0, 1.0));
        if (ang < 1e-9) return new Quat(1.0, 0.0, 0.0, 0.0);
        double cy = -axis.Z / n, cz = axis.Y / n;
        double cn = Math.Sqrt(cy * cy + cz * cz);
        if (cn < 1e-9) return new Quat(0.0, 1.0, 0.0, 0.0);
        double s = Math.Sin(ang * 0.5);
        return new Quat(Math.Cos(ang * 0.5), 0.0, cy / cn * s, cz / cn * s);
    }
}
