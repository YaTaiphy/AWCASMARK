using System;
using System.Collections.Generic;
using System.Globalization;

namespace AWCSMARK.Ccip;

/// <summary>CCRP 逆解的一次请求（UI 线程组好、不可变，交给求解线程）。</summary>
public sealed class CcrpInput
{
    public AircraftState State;
    public Weapon Weapon;
    public double TargetX;
    public double TargetZ;
    public double TargetAlt;
    /// <summary>nose = 以机头为基准；vel = 以速度矢量为基准。</summary>
    public string Reference = "nose";
    public WindProfile Wind;
    public Atmosphere Atmosphere = Atmosphere.Standard;
    /// <summary>上一解（做种子，加速收敛）。</summary>
    public double SeedPitchDeg = double.NaN;
    /// <summary>俯仰表（可为空；空则本次不建表，只用逆解）。</summary>
    public CcrpTable Table;
    /// <summary>是否算「最优上抛角 / 最大射程」。</summary>
    public bool WantOptimal;
}

/// <summary>俯仰 → 射程表：固定高度/速度/航向扫出来的包线。</summary>
public sealed class CcrpTable
{
    public double[] PitchDeg = Array.Empty<double>();
    public double[] RangeM = Array.Empty<double>();
    public double EnvLoM;
    public double EnvHiM;
    public double KeyHeightM;
    public double KeySpeedMps;
    public double KeyHeadingRad;

    public bool IsValid => PitchDeg.Length > 0 && EnvHiM > 1.0;

    /// <summary>用相邻两点线性插值求某个俯仰对应的射程。</summary>
    public double RangeAt(double pitchDeg)
    {
        if (PitchDeg.Length == 0) return double.NaN;
        int i = 0;
        while (i + 1 < PitchDeg.Length && PitchDeg[i + 1] < pitchDeg) i++;
        if (i + 1 >= PitchDeg.Length) return RangeM[RangeM.Length - 1];
        double t = (pitchDeg - PitchDeg[i]) / Math.Max(1e-9, PitchDeg[i + 1] - PitchDeg[i]);
        return RangeM[i] + (RangeM[i + 1] - RangeM[i]) * Math.Clamp(t, 0.0, 1.0);
    }

    /// <summary>中心差分 dR/dθ（m/deg）。</summary>
    public double SlopeAt(double pitchDeg, double stepDeg = 2.5)
    {
        double a = RangeAt(pitchDeg - stepDeg);
        double b = RangeAt(pitchDeg + stepDeg);
        if (!double.IsFinite(a) || !double.IsFinite(b)) return 0.0;
        return (b - a) / (2.0 * stepDeg);
    }

    /// <summary>给定目标距离，挑一个最接近的俯仰做逆解种子。</summary>
    public double SeedFor(double rangeM)
    {
        if (!IsValid) return double.NaN;
        double best = PitchDeg[0];
        double bestErr = double.MaxValue;
        for (int i = 0; i < PitchDeg.Length; i++)
        {
            double err = Math.Abs(RangeM[i] - rangeM);
            if (err < bestErr) { bestErr = err; best = PitchDeg[i]; }
        }
        return best;
    }
}

/// <summary>CCRP 解（不可变快照；UI 线程只读）。</summary>
public sealed class CcrpSolution
{
    /// <summary>精确解（可用于投放判定）。</summary>
    public bool Valid;
    /// <summary>提前引导（只预览，不可释放）。</summary>
    public bool Preview;
    public string Reason = "";

    /// <summary>所需俯仰角（度，正 = 抬头）。</summary>
    public double PitchDeg;
    public double AimHeadingDeg;
    public double RangeM;
    /// <summary>目标相对基准方向的横向偏差（米，正 = 目标在右）。</summary>
    public double CrossTrackM;

    public double EnvLoM;
    public double EnvHiM;
    /// <summary>dR/dθ（m/deg），用于两次精确解之间的局部修正。</summary>
    public double SlopeMPerDeg;

    /// <summary>当前姿态下投放的脱靶量（沿方位线 / 横向，米）。</summary>
    public double MissAlongM;
    public double MissCrossM;
    public double Tof;

    public double LeadS;

    /// <summary>当前朝向与目标方位的偏差（度，正 = 目标在右）。</summary>
    public double HeadingErrorDeg;

    /// <summary>投放质量 0~100（按落点误差占窗口的比例）。</summary>
    public double QualityPct;
    /// <summary>还能保持“可释放”的大致秒数（越接近窗口边缘越小）。</summary>
    public double WindowS;

    /// <summary>
    /// 投放倒数：保持当前速度与姿态不动，还有多少秒按下释放会命中（NaN = 算不出）。
    /// 0 = 就是现在。
    /// </summary>
    public double CountdownS = double.NaN;

    /// <summary>还有多少秒进入包线（已经在包线内 = 0，NaN = 不知道）。</summary>
    public double EnvEntryS = double.NaN;

    /// <summary>当前俯仰（按 reference 取机头或速度矢量），度。</summary>
    public double CurrentPitchDeg;
    /// <summary>0.1° 级对准（俯仰 + 朝向）。</summary>
    public bool Aligned;
    /// <summary>12 m / 10 m 可释放窗。</summary>
    public bool CanRelease;

    /// <summary>同高度最优上抛角与最大射程（参考值，随请求更新）。</summary>
    public double OptimalPitchDeg = double.NaN;
    public double OptimalRangeM = double.NaN;

    public long StampMs;
}

/// <summary>
/// CCRP 逆解：求「现在投，需要多大俯仰/航向才命中」。
/// 误差 = 命中点相对目标的水平 2D 偏差；用 Broyden 迭代，≤12 次弹道。
/// </summary>
public static class CcrpSolver
{
    public const double TolM = 5.0;
    public const int MaxEval = 12;
    private const double TrustDeg = 12.0;
    private const double PitchLo = -60.0;
    private const double PitchHi = 60.0;
    private const double DegToRad = Math.PI / 180.0;

    private const double FireAlongM = 15.0;
    private const double FireCrossM = 12.0;
    private const double AlignTolDeg = 0.1;
    private const double MaxLeadS = 10.0;

    public static CcrpTable BuildTable(CcrpInput input, double headingRad, double stepDeg = 5.0)
    {
        var table = new CcrpTable
        {
            KeyHeightM = input.State.Msl ?? input.State.Pos.Y,
            KeySpeedMps = input.State.Speed,
            KeyHeadingRad = headingRad,
        };
        var pitches = new List<double>();
        var ranges = new List<double>();
        for (double p = -30.0; p <= 60.0 + 1e-9; p += stepDeg)
        {
            if (!Evaluate(input, p, headingRad, out Vec3 impact, out _)) continue;
            double dx = impact.X - input.State.Pos.X;
            double dz = impact.Z - input.State.Pos.Z;
            double r = dx * Math.Cos(headingRad) + dz * Math.Sin(headingRad);
            if (!double.IsFinite(r) || r <= 0.0) continue;
            pitches.Add(p);
            ranges.Add(r);
        }
        table.PitchDeg = pitches.ToArray();
        table.RangeM = ranges.ToArray();
        if (ranges.Count == 0)
        {
            // 常规范围（-30…60°）一个点都没有：常见于目标海拔高于本机，
            // 需要更大的上抛角才够得着，放宽到 -60…85° 再扫一遍。
            for (double p = -60.0; p <= 85.0 + 1e-9; p += stepDeg)
            {
                if (!Evaluate(input, p, headingRad, out Vec3 impact, out _)) continue;
                double dx = impact.X - input.State.Pos.X;
                double dz = impact.Z - input.State.Pos.Z;
                double r = dx * Math.Cos(headingRad) + dz * Math.Sin(headingRad);
                if (!double.IsFinite(r) || r <= 0.0) continue;
                pitches.Add(p);
                ranges.Add(r);
            }
            table.PitchDeg = pitches.ToArray();
            table.RangeM = ranges.ToArray();
        }
        if (ranges.Count > 0)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (double r in ranges) { if (r < lo) lo = r; if (r > hi) hi = r; }
            table.EnvLoM = lo;
            table.EnvHiM = hi;
        }
        return table;
    }

    public static CcrpSolution Solve(CcrpInput input)
    {
        var solution = new CcrpSolution { StampMs = Environment.TickCount64 };

        if (input?.State == null) { solution.Reason = "无飞机状态"; return solution; }
        if (input.Weapon == null) { solution.Reason = "未选武器"; return solution; }
        if (!double.IsFinite(input.TargetX) || !double.IsFinite(input.TargetZ)) { solution.Reason = "无目标"; return solution; }

        AircraftState state = input.State;
        double dx = input.TargetX - state.Pos.X;
        double dz = input.TargetZ - state.Pos.Z;
        double range = Math.Sqrt(dx * dx + dz * dz);
        solution.RangeM = range;
        if (!(range > 1.0)) { solution.Reason = "已到达目标"; return solution; }

        bool noseRef = !string.Equals(input.Reference, "vel", StringComparison.OrdinalIgnoreCase);
        Vec3 fwd = state.Fwd ?? new Vec3(1, 0, 0);
        double noseHeading = Math.Atan2(fwd.Z, fwd.X);
        double velHeading = Math.Atan2(state.Vel.Z, state.Vel.X);
        double baseHeading = noseRef ? noseHeading : velHeading;
        double aimHeading = Math.Atan2(dz, dx);

        solution.CurrentPitchDeg = noseRef
            ? Math.Asin(Math.Clamp(fwd.Y, -1.0, 1.0)) / DegToRad
            : Math.Atan2(state.Vel.Y, Math.Sqrt(state.Vel.X * state.Vel.X + state.Vel.Z * state.Vel.Z)) / DegToRad;

        double crossTrack = -dx * Math.Sin(baseHeading) + dz * Math.Cos(baseHeading);
        solution.CrossTrackM = crossTrack;

        // 偏航误差与当前俯仰先算好：无解/预引导时状态行也要显示，否则会一直停在 0°
        solution.HeadingErrorDeg = WrapRad(baseHeading - aimHeading) / DegToRad;

        if (input.Table != null && input.Table.IsValid)
        {
            solution.EnvLoM = input.Table.EnvLoM;
            solution.EnvHiM = input.Table.EnvHiM;
        }

        // 逆解：1D 括区（沿航向距离 vs 俯仰）——天然单调、不会跳到高支解。
        // 俯仰-射程曲线在约 37° 有极大值，同一距离有两个解；这里只取**第一个**穿零点，
        // 也就是浅俯仰那一支（符合抛投语义），不再用 2D 牛顿。
        double heading = aimHeading;
        bool ok = SolvePitchLowBranch(input, heading, range, out double pitchDeg, out double along, out double cross, out double tof);

        // 横向（侧风/偏流）修正：按横向误差微调航向，再解一次俯仰，最多 2 次
        for (int k = 0; ok && k < 2 && Math.Abs(cross) > 2.0; k++)
        {
            heading += Math.Atan2(cross, Math.Max(range, 1.0));
            ok = SolvePitchLowBranch(input, heading, range, out pitchDeg, out along, out cross, out tof);
        }

        if (ok)
        {
            solution.Valid = true;
            solution.PitchDeg = pitchDeg;
            solution.AimHeadingDeg = heading / DegToRad;
            solution.MissAlongM = along;
            solution.MissCrossM = cross;
            solution.Tof = tof;
            solution.SlopeMPerDeg = input.Table?.SlopeAt(pitchDeg) ?? 0.0;

            // 可释放窗 / 质量 / 倒数都用**当前姿态真实投放**的脱靶量。
            // 之前用的是“按解算俯仰投放”的残差（恒 ≈0），所以质量永远是 100%、
            // 一直显示“投放！”，和倒数（按当前姿态算）自相矛盾。
            double alongNow, crossNow;
            bool nowOk = MissIfReleasedNow(input, heading, 0.0, out alongNow, out crossNow);
            solution.MissAlongM = nowOk ? alongNow : along;
            solution.MissCrossM = nowOk ? crossNow : cross;

            double qAlong = nowOk ? 1.0 - Math.Abs(alongNow) / FireAlongM : 0.0;
            double qCross = nowOk ? 1.0 - Math.Abs(crossNow) / FireCrossM : 0.0;
            solution.QualityPct = Math.Clamp(Math.Min(qAlong, qCross) * 100.0, 0.0, 100.0);
            solution.CanRelease = nowOk && Math.Abs(alongNow) <= FireAlongM && Math.Abs(crossNow) <= FireCrossM;

            double closure = (dx * state.Vel.X + dz * state.Vel.Z) / Math.Max(range, 1e-6);
            solution.WindowS = solution.CanRelease
                ? Math.Max(0.0, (FireAlongM - Math.Abs(alongNow)) / Math.Max(5.0, Math.Abs(closure)))
                : 0.0;

            // 投放倒数：保持当前航迹不动，多久之后按键会命中。
            // 注意用**速度矢量**而不是机头：炸弹继承的是飞机速度，机头只影响弹射/悬挂。
            solution.CountdownS = solution.CanRelease ? 0.0 : ReleaseCountdown(input, heading);
            solution.EnvEntryS = 0.0;

            // LOCK：俯仰与朝向都进 0.1°（这是“完美对准”，不是投放条件）
            solution.Aligned = Math.Abs(solution.CurrentPitchDeg - pitchDeg) < AlignTolDeg
                               && Math.Abs(solution.HeadingErrorDeg) < AlignTolDeg;
        }
        else
        {
            // 无解：不给任何“兜底角度”（以前用视线角，看起来就是菱形突然跳下来/跳上去）。
            // PitchDeg 置 NaN，由运行层决定“保持上一份有效解”还是“隐藏菱形”。
            solution.PitchDeg = double.NaN;
            solution.AimHeadingDeg = aimHeading / DegToRad;

            double envHi = solution.EnvHiM;
            double closing = (dx * state.Vel.X + dz * state.Vel.Z) / Math.Max(range, 1e-6);
            if (envHi > 1.0 && range > envHi && closing > 1.0)
            {
                double lead = Math.Min(MaxLeadS, (range - envHi + 5.0) / closing);
                if (lead > 0.2 && TryPreview(input, lead, aimHeading, out CcrpSolution preview))
                {
                    preview.Preview = true;
                    preview.LeadS = lead;
                    preview.HeadingErrorDeg = solution.HeadingErrorDeg;
                    preview.CurrentPitchDeg = solution.CurrentPitchDeg;
                    preview.Reason = string.Format(CultureInfo.InvariantCulture, "提前引导 {0:F1} s，尚不可释放", lead);
                    FillOptimal(input, preview);
                    return preview;
                }
                solution.Reason = string.Format(CultureInfo.InvariantCulture, "超远界：目标 {0:F1} km > 包线 {1:F1} km", range / 1000.0, envHi / 1000.0);
            }
            else if (solution.EnvLoM > 1.0 && range < solution.EnvLoM)
            {
                solution.Reason = string.Format(CultureInfo.InvariantCulture, "过近界：目标 {0:F0} m < 包线 {1:F0} m", range, solution.EnvLoM);
            }
            else
            {
                solution.Reason = "未收敛：保持姿态等待精确解";
            }

            // 还有多少秒进入包线（超远界时给个“再飞 X 秒”的提示）
            double closingRate = (dx * state.Vel.X + dz * state.Vel.Z) / Math.Max(range, 1e-6);
            solution.EnvEntryS = solution.EnvHiM > 1.0 && range > solution.EnvHiM && closingRate > 0.5
                ? (range - solution.EnvHiM) / closingRate
                : 0.0;
        }

        FillOptimal(input, solution);
        return solution;
    }

    /// <summary>同高度最优上抛角与最大射程（取目标海拔平面，扫俯仰找最远）。</summary>
    public static void FillOptimal(CcrpInput input, CcrpSolution solution)
    {
        if (input == null || !input.WantOptimal || input.State == null) return;
        double bestRange = -1.0, bestPitch = double.NaN;
        for (double p = -10.0; p <= 60.0 + 1e-9; p += 2.5)
        {
            if (!Evaluate(input, p, 0.0, out Vec3 impact, out _)) continue;
            double r = Math.Sqrt((impact.X - input.State.Pos.X) * (impact.X - input.State.Pos.X) +
                                 (impact.Z - input.State.Pos.Z) * (impact.Z - input.State.Pos.Z));
            if (r > bestRange) { bestRange = r; bestPitch = p; }
        }
        if (bestRange > 0.0)
        {
            solution.OptimalPitchDeg = bestPitch;
            solution.OptimalRangeM = bestRange;
        }
    }

    /// <summary>
    /// 投放倒数：保持当前**航迹**（速度矢量）不动，求「从现在起 t 秒后投放、
    /// 沿航向落点误差过零」的 t。用割线法，约 6 次弹道；e(0) 已经≈0 时返回 0。
    /// 已经越过目标（e0 &gt; 0 且仍在接近）时返回 NaN——再怎么等也不会准。
    /// </summary>
    private static double ReleaseCountdown(CcrpInput input, double aimHeading)
    {
        double e0, c0;
        if (!MissIfReleasedNow(input, aimHeading, 0.0, out e0, out c0)) return double.NaN;
        if (Math.Abs(e0) <= 1.0) return 0.0;

        AircraftState s = input.State;
        double closure = (s.Vel.X * (input.TargetX - s.Pos.X) + s.Vel.Z * (input.TargetZ - s.Pos.Z)) /
                         Math.Max(1.0, Math.Sqrt((input.TargetX - s.Pos.X) * (input.TargetX - s.Pos.X) +
                                                 (input.TargetZ - s.Pos.Z) * (input.TargetZ - s.Pos.Z)));
        if (e0 > 0.0 && closure >= 0.0) return double.NaN;   // 已经偏长，继续接近只会更长

        double t0 = 0.0, ePrev = e0;
        double t1 = 1.0;
        double c1;
        if (!MissIfReleasedNow(input, aimHeading, t1, out double e1, out c1)) return double.NaN;

        for (int i = 0; i < 8; i++)
        {
            if (Math.Abs(e1) <= 1.0) return Math.Max(0.0, t1);
            double denom = e1 - ePrev;
            if (Math.Abs(denom) < 1e-6) return double.NaN;
            double t2 = t1 - e1 * (t1 - t0) / denom;
            if (!double.IsFinite(t2) || t2 < 0.0 || t2 > 120.0) return double.NaN;
            t0 = t1;
            ePrev = e1;
            t1 = t2;
            if (!MissIfReleasedNow(input, aimHeading, t1, out e1, out c1)) return double.NaN;
            if (Math.Abs(t1 - t0) < 0.05) return Math.Max(0.0, t1);
        }
        return Math.Max(0.0, Math.Min(t1, 120.0));
    }

    /// <summary>
    /// 假设 t 秒后投放（航迹不变）时的脱靶量：沿航向 / 横向（米）。
    /// 释放速度用**飞机速度矢量**——炸弹继承的是速度，机头姿态只影响弹射/悬挂，
    /// 之前按机头方向给初速，AoA 差几度就会让射程差几百米（倒数因此偏 2–3 s）。
    /// </summary>
    private static bool MissIfReleasedNow(CcrpInput input, double aimHeading, double t,
                                          out double along, out double cross)
    {
        along = 0.0;
        cross = 0.0;

        AircraftState s = input.State;
        Vec3 vel = s.Vel;
        double speed = vel.Length;
        if (!(speed > 20.0)) return false;

        Vec3 pos = s.Pos + vel * t;
        Impact hit = CcipBallistics.Simulate(
            pos, vel, input.Weapon,
            ground: null,
            flatGround: input.TargetAlt,
            thrustDir: vel.Normalized(),
            dt: 0.01,
            maxTime: input.Weapon.Cluster != null ? 300.0 : 120.0,
            wind: null,
            atmosphere: input.Atmosphere,
            fuze: input.Weapon.Cluster != null ? new FuzeSettings() : null,
            windAt: input.Wind != null && !input.Wind.IsZero ? input.Wind.At : null);

        if (!hit.Hit) return false;
        double dx = hit.Pos.X - input.TargetX;
        double dz = hit.Pos.Z - input.TargetZ;
        along = dx * Math.Cos(aimHeading) + dz * Math.Sin(aimHeading);
        cross = -dx * Math.Sin(aimHeading) + dz * Math.Cos(aimHeading);
        return true;
    }

    /// <summary>
    /// 沿给定航向、在「浅俯仰支」上解俯仰：表括区 → 二分。
    /// 俯仰-射程在约 37° 有极大值、同一距离双解；这里取**第一个**穿零点（浅支），
    /// 因此不会像 2D 牛顿那样跳到高支解（菱形瞬移的主因）。
    /// 返回 false = 该航向/高度/速度下够不着目标。
    /// </summary>
    private static bool SolvePitchLowBranch(CcrpInput input, double headingRad, double targetRange,
                                            out double pitchDeg, out double along, out double cross, out double tof)
    {
        pitchDeg = 0.0; along = 0.0; cross = 0.0; tof = 0.0;

        double lo = double.NaN, hi = double.NaN;
        CcrpTable table = input.Table;
        if (table != null && table.IsValid)
        {
            for (int i = 0; i + 1 < table.PitchDeg.Length; i++)
            {
                if (table.RangeM[i] <= targetRange && table.RangeM[i + 1] >= targetRange)
                {
                    lo = table.PitchDeg[i];
                    hi = table.PitchDeg[i + 1];
                    break;
                }
            }
        }
        if (double.IsNaN(lo))
        {
            double prevP = PitchLo;
            double prevR = RangeAtPitch(input, headingRad, prevP, out _);
            for (double p = PitchLo + 5.0; p <= PitchHi + 1e-9; p += 5.0)
            {
                double r = RangeAtPitch(input, headingRad, p, out _);
                if (prevR <= targetRange && r >= targetRange) { lo = prevP; hi = p; break; }
                prevP = p;
                prevR = r;
            }
        }
        if (double.IsNaN(lo) || double.IsNaN(hi)) return false;

        double fLo = RangeAtPitch(input, headingRad, lo, out _) - targetRange;
        if (fLo > 0.0)
        {
            // 表首点就已经越过目标：把下界推到最小俯仰
            lo = PitchLo;
            fLo = RangeAtPitch(input, headingRad, lo, out _) - targetRange;
            if (fLo > 0.0) return false;
        }

        pitchDeg = 0.5 * (lo + hi);
        for (int i = 0; i < 36; i++)
        {
            double mid = 0.5 * (lo + hi);
            pitchDeg = mid;
            double f = RangeAtPitch(input, headingRad, mid, out _) - targetRange;
            if (!double.IsFinite(f)) return false;
            if (Math.Abs(f) < 0.5) break;
            if ((f < 0.0) == (fLo < 0.0)) { lo = mid; fLo = f; } else { hi = mid; }
            if (hi - lo < 0.02) break;
        }

        if (!Evaluate(input, pitchDeg, headingRad, out Vec3 hit, out tof)) return false;
        double dx = hit.X - input.TargetX;
        double dz = hit.Z - input.TargetZ;
        along = dx * Math.Cos(headingRad) + dz * Math.Sin(headingRad);
        cross = -dx * Math.Sin(headingRad) + dz * Math.Cos(headingRad);
        return true;
    }

    /// <summary>给定俯仰/航向的“沿航向落点距离”（投放点 → 命中点）。</summary>
    private static double RangeAtPitch(CcrpInput input, double headingRad, double pitchDeg, out double tof)
    {
        tof = 0.0;
        if (!Evaluate(input, pitchDeg, headingRad, out Vec3 hit, out tof)) return double.NaN;
        double dx = hit.X - input.State.Pos.X;
        double dz = hit.Z - input.State.Pos.Z;
        return dx * Math.Cos(headingRad) + dz * Math.Sin(headingRad);
    }

    private static bool TryPreview(CcrpInput input, double lead, double aimHeading, out CcrpSolution preview)
    {
        preview = null;
        AircraftState s = input.State;
        var moved = new AircraftState
        {
            Pos = s.Pos + s.Vel * lead,
            Vel = s.Vel,
            Fwd = s.Fwd,
            Up = s.Up,
            Right = s.Right,
            Msl = s.Msl.HasValue ? s.Msl.Value + s.Vel.Y * lead : (double?)null,
            CamPos = s.CamPos,
            CamFwd = s.CamFwd,
            CamUp = s.CamUp,
            CamRight = s.CamRight,
            CamFov = s.CamFov,
            ReceivedAt = DateTime.UtcNow,
        };
        var future = new CcrpInput
        {
            State = moved,
            Weapon = input.Weapon,
            TargetX = input.TargetX,
            TargetZ = input.TargetZ,
            TargetAlt = input.TargetAlt,
            Reference = input.Reference,
            Wind = input.Wind,
            Atmosphere = input.Atmosphere,
            SeedPitchDeg = input.SeedPitchDeg,
            Table = null,
            WantOptimal = false,
        };
        if (!TryInverse(future, double.IsFinite(input.SeedPitchDeg) ? input.SeedPitchDeg : 10.0, aimHeading,
                        out double pitch, out double mx, out double mz, out double tof)) return false;
        preview = new CcrpSolution
        {
            StampMs = Environment.TickCount64,
            Valid = false,
            PitchDeg = pitch,
            AimHeadingDeg = aimHeading / DegToRad,
            RangeM = Math.Sqrt((input.TargetX - s.Pos.X) * (input.TargetX - s.Pos.X) + (input.TargetZ - s.Pos.Z) * (input.TargetZ - s.Pos.Z)),
            MissAlongM = mx * Math.Cos(aimHeading) + mz * Math.Sin(aimHeading),
            MissCrossM = -mx * Math.Sin(aimHeading) + mz * Math.Cos(aimHeading),
            Tof = tof,
            CurrentPitchDeg = 0.0,
            EnvLoM = input.Table?.EnvLoM ?? 0.0,
            EnvHiM = input.Table?.EnvHiM ?? 0.0,
        };
        return true;
    }

    /// <summary>Broyden 2×2：解 e(θ,ψ)=(0,0)。</summary>
    private static bool TryInverse(CcrpInput input, double seedPitchDeg, double headingRad,
                                   out double pitchDeg, out double missX, out double missZ, out double tof)
    {
        pitchDeg = seedPitchDeg;
        missX = missZ = 0.0;
        tof = 0.0;

        double p = Math.Clamp(seedPitchDeg, PitchLo, PitchHi);
        double h = headingRad;
        if (!Evaluate(input, p, h, out Vec3 hit, out tof)) return false;
        double ex = hit.X - input.TargetX;
        double ez = hit.Z - input.TargetZ;

        double[,] jac = null;
        int calls = 1;
        double trust = TrustDeg;

        for (int iter = 0; iter < MaxEval; iter++)
        {
            double norm = Math.Sqrt(ex * ex + ez * ez);
            if (norm <= TolM) { pitchDeg = p; missX = ex; missZ = ez; return true; }
            if (calls >= MaxEval) break;

            if (jac == null)
            {
                double dp = 0.25;
                double dh = 0.25 * DegToRad;
                Vec3 ep, eh;
                double useDp = dp, useDh = dh;
                if (!Evaluate(input, p + dp, h, out ep, out _))
                {
                    if (!Evaluate(input, p - dp, h, out ep, out _)) break;   // 两点都失败才放弃
                    useDp = -dp;
                }
                calls += 2;
                if (!Evaluate(input, p, h + dh, out eh, out _))
                {
                    if (!Evaluate(input, p, h - dh, out eh, out _))
                    {
                        --calls;    // 上面 h+dh 那次失败也算了一次无效尝试
                        break;
                    }
                    useDh = -dh;
                }
                calls += 1;
                double epx = ep.X - ex, epz = ep.Z - ez;
                double ehx = eh.X - ex, ehz = eh.Z - ez;
                jac = new[,] { { epx / useDp, ehx / useDh }, { epz / useDp, ehz / useDh } };
            }

            double a = jac[0, 0], b = jac[0, 1], c = jac[1, 0], d = jac[1, 1];
            double det = a * d - b * c;
            if (!double.IsFinite(det) || Math.Abs(det) < 1e-9)
            {
                jac = null;
                p = Math.Clamp(p - 5.0, PitchLo, PitchHi);
                if (!Evaluate(input, p, h, out hit, out tof)) break;
                calls++;
                ex = hit.X - input.TargetX; ez = hit.Z - input.TargetZ;
                continue;
            }

            double stepP = (b * ez - d * ex) / det;
            double stepH = (c * ex - a * ez) / det;
            double scale = Math.Min(1.0, trust / Math.Max(Math.Abs(stepP), Math.Abs(stepH) / DegToRad + 1e-9));
            double tp = Math.Clamp(p + stepP * scale, PitchLo, PitchHi);
            double th = h + stepH * scale;

            if (!Evaluate(input, tp, th, out Vec3 nh, out double ntof)) break;
            calls++;
            double nex = nh.X - input.TargetX;
            double nez = nh.Z - input.TargetZ;
            if (Math.Sqrt(nex * nex + nez * nez) >= norm)
            {
                trust *= 0.5;
                jac = null;
                if (trust < 1.0) break;
                continue;
            }

            double sp = tp - p, sh = th - h;
            double len2 = sp * sp + sh * sh;
            if (len2 > 1e-12)
            {
                double rx = (nex - ex) - (a * sp + b * sh);
                double rz = (nez - ez) - (c * sp + d * sh);
                jac[0, 0] = a + rx * sp / len2; jac[0, 1] = b + rx * sh / len2;
                jac[1, 0] = c + rz * sp / len2; jac[1, 1] = d + rz * sh / len2;
            }
            p = tp; h = th; ex = nex; ez = nez; tof = ntof;
            trust = Math.Min(TrustDeg, trust * 1.5);
        }

        double final = Math.Sqrt(ex * ex + ez * ez);
        if (final <= TolM * 2.0)
        {
            pitchDeg = p; missX = ex; missZ = ez; return true;
        }
        return false;
    }

    private static double WrapRad(double v)
    {
        while (v > Math.PI) v -= 2.0 * Math.PI;
        while (v < -Math.PI) v += 2.0 * Math.PI;
        return v;
    }

    /// <summary>按给定俯仰/航向模拟一次，返回命中点。</summary>
    private static bool Evaluate(CcrpInput input, double pitchDeg, double headingRad, out Vec3 impact, out double tof)
    {
        impact = Vec3.Zero;
        tof = 0.0;
        AircraftState s = input.State;
        double speed = s.Speed;
        if (!(speed > 20.0)) return false;

        double p = pitchDeg * DegToRad;
        double cp = Math.Cos(p), sp = Math.Sin(p);
        Vec3 dir = new Vec3(cp * Math.Cos(headingRad), sp, cp * Math.Sin(headingRad));
        Vec3 up = new Vec3(-sp * Math.Cos(headingRad), cp, -sp * Math.Sin(headingRad));
        Vec3 right = new Vec3(-Math.Sin(headingRad), 0.0, Math.Cos(headingRad));
        Vec3 vel = dir * speed;

        Weapon w = input.Weapon;
        if (w.FixedDispenser && w.DispenserEject != null && w.DispenserEject.Length >= 3)
        {
            vel = vel + dir * w.DispenserEject[0] + up * w.DispenserEject[1] + right * w.DispenserEject[2];
        }

        Func<double, Vec3> windAt = input.Wind != null && !input.Wind.IsZero ? input.Wind.At : null;
        Impact hit = CcipBallistics.Simulate(
            s.Pos, vel, w,
            ground: null,
            flatGround: input.TargetAlt,
            thrustDir: dir,
            dt: 0.01,
            maxTime: w.Cluster != null ? 300.0 : 120.0,
            wind: null,
            atmosphere: input.Atmosphere,
            fuze: w.Cluster != null ? new FuzeSettings() : null,
            windAt: windAt);

        if (!hit.Hit) return false;
        impact = hit.Pos;
        tof = hit.T;
        return true;
    }
}
