using System.Diagnostics;
using System.Globalization;
using System.Text;
using AWCSMARK.Ccip;

namespace TossCheck;

/// <summary>
/// 抛投解算检查：θ=0 与 CCIP 等价、窗口单调、风漂移方向、每帧耗时/分配。
/// 只用于验证，不属于产品代码。
/// </summary>
internal static class Program
{
    private static readonly StringBuilder Diag = new();
    private static int _fail;

    private static int Main()
    {
        try
        {
            Run();
        }
        catch (Exception ex)
        {
            Diag.AppendLine("EXCEPTION: " + ex);
            _fail++;
        }
        finally
        {
            Diag.AppendLine(_fail == 0 ? "RESULT: PASS" : "RESULT: FAIL " + _fail);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "toss_diag.txt"),
                Diag.ToString(), Encoding.UTF8);
            Console.WriteLine(Diag.ToString());
        }
        return _fail == 0 ? 0 : 1;
    }

    private static void Run()
    {
        IReadOnlyList<Weapon> weapons = WeaponDb.Load();
        Diag.AppendLine("source=" + WeaponDb.Source + " error=" + WeaponDb.LastError);
        Diag.AppendLine("keys=" + string.Join(",", weapons.Take(6).Select(w => w.Key)));
        Weapon mk82 = weapons.FirstOrDefault(w => string.Equals(w.Key, "Mk-82", StringComparison.OrdinalIgnoreCase))
                      ?? weapons.First(w => w.Category is "bomb" or "");
        Atmosphere atmosphere = Atmosphere.Standard;

        Diag.AppendLine("weapons=" + weapons.Count + " mk82.mass=" + F(mk82.Mass));

        // ---- 1) θ=0 时应与 CCIP 完全一致 ----
        AircraftState level = LevelState(1500.0, 250.0);
        var terrain = new TerrainField();
        terrain.UpdateFlat(0.0);
        CcipSolution ccip = CcipSolver.Solve(level, mk82, terrain, 0.01, atmosphere, null);
        if (!ccip.Valid) throw new Exception("CCIP invalid: " + ccip.Reason);
        Diag.AppendLine("ccip: impact=(" + F(ccip.Impact.Pos.X) + ", " + F(ccip.Impact.Pos.Z) + ") tof=" + F(ccip.Tof));

        var toss0 = new TossSettings
        {
            TargetX = ccip.Impact.Pos.X,
            TargetZ = ccip.Impact.Pos.Z,
            TargetAltitudeM = 0.0,
            AngleDeg = 0.0,
            Wind = new WindProfile(),
        };
        TossSolution s0 = TossSolver.Solve(level, mk82, toss0, atmosphere, null);
        Check("toss θ=0 valid", s0.Valid);
        Diag.AppendLine("toss θ=0: along=" + F(s0.AlongErrorM) + " cross=" + F(s0.CrossErrorM) +
                        " tof=" + F(s0.Tof));
        Check("toss θ=0 与 CCIP 落点一致 (<2 m)", s0.Valid && Math.Abs(s0.AlongErrorM) < 2.0 &&
                                                  Math.Abs(s0.CrossErrorM) < 2.0);

        // ---- 2) 30° 上抛：射程/窗口/耗时 ----
        AircraftState loft = LoftState(1500.0, 250.0, 30.0);
        double range = EstimateLoftRange(loft, mk82, atmosphere);
        Diag.AppendLine("θ=30° 射程(同高度水平距) = " + F(range) + " m");

        var toss30 = new TossSettings
        {
            TargetX = range,
            TargetZ = 0.0,
            TargetAltitudeM = 0.0,
            AngleDeg = 30.0,
            PullHeightM = 1500.0,
            Wind = new WindProfile(),
        };
        TossWindow window = TossSolver.Window(loft, mk82, toss30, atmosphere);
        TossSolution s30 = TossSolver.Solve(loft, mk82, toss30, atmosphere, null);
        Diag.AppendLine("θ=30°: near=" + F(window.NearM) + " far=" + F(window.FarM) +
                        " suggest=" + F(window.SuggestM) + " valid=" + window.Valid);
        Diag.AppendLine("θ=30°: tof=" + F(s30.Tof) + " along=" + F(s30.AlongErrorM) +
                        " cross=" + F(s30.CrossErrorM) + " fire=" + s30.Fire);
        Check("窗口有效", window.Valid);
        Check("near < far", window.NearM < window.FarM);
        Check("suggest 在窗口内", window.SuggestM >= window.NearM - 1.0 && window.SuggestM <= window.FarM + 1.0);
        Check("目标=射程时投放命中 (<20 m)", Math.Abs(s30.AlongErrorM) < 20.0);

        // ---- 3) 风：20 m/s 来向 270°（向东吹）→ 落点偏右（+Z）----
        Diag.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "mk82 area={0} areaOverride={1} cd={2} cx0={3} caliber={4}",
            F(mk82.Area), F(mk82.AreaOverride), F(mk82.Cd), F(mk82.Cx[0]), F(mk82.Caliber)));

        var windToss = toss30.Clone();
        windToss.Wind = new WindProfile { SurfaceMps = 20.0, At500Mps = 20.0, At2000Mps = 20.0, At8000Mps = 20.0, FromDeg = 270.0 };
        TossSolution sWind = TossSolver.Solve(loft, mk82, windToss, atmosphere, null);
        Diag.AppendLine("wind 20 m/s@270: cross=" + F(sWind.CrossErrorM) + " along=" + F(sWind.AlongErrorM) +
                        " tof=" + F(sWind.Tof));
        Check("风漂移方向为正（向东）", sWind.CrossErrorM > 5.0);

        // 逆风（来向 90°，向西吹）应为负
        var windToss2 = toss30.Clone();
        windToss2.Wind = new WindProfile { SurfaceMps = 20.0, At500Mps = 20.0, At2000Mps = 20.0, At8000Mps = 20.0, FromDeg = 90.0 };
        TossSolution sWind2 = TossSolver.Solve(loft, mk82, windToss2, atmosphere, null);
        Diag.AppendLine("wind 20 m/s@90: cross=" + F(sWind2.CrossErrorM));
        Check("反向风漂移为负", sWind2.CrossErrorM < -5.0);
        Check("正反风对称", Math.Abs(sWind.CrossErrorM + sWind2.CrossErrorM) < 2.0);

        // 风速加倍 → 漂移约加倍（线性响应，证明风是逐点进阻力的）
        var windToss3 = toss30.Clone();
        windToss3.Wind = new WindProfile { SurfaceMps = 40.0, At500Mps = 40.0, At2000Mps = 40.0, At8000Mps = 40.0, FromDeg = 270.0 };
        TossSolution sWind3 = TossSolver.Solve(loft, mk82, windToss3, atmosphere, null);
        double ratio = sWind.CrossErrorM > 1e-6 ? sWind3.CrossErrorM / sWind.CrossErrorM : 0.0;
        Diag.AppendLine("wind 40 m/s@270: cross=" + F(sWind3.CrossErrorM) + " ratio=" + F(ratio));
        Check("风速加倍漂移约加倍 (1.6…2.4)", ratio > 1.6 && ratio < 2.4);

        // ---- 4) 航向差 ----
        var behind = new TossSettings
        {
            TargetX = -5000.0,
            TargetZ = 0.0,
            TargetAltitudeM = 0.0,
            AngleDeg = 30.0,
        };
        TossSolution sBehind = TossSolver.Solve(level, mk82, behind, atmosphere, null);
        Diag.AppendLine("target behind: bearing=" + F(sBehind.BearingDeg) +
                        " heading_error=" + F(sBehind.HeadingErrorDeg));
        Check("目标在后方时航向差接近 180°", Math.Abs(Math.Abs(sBehind.HeadingErrorDeg) - 180.0) < 1.0);

        // ---- 4b) 倒数：目标放远一点，投放点还在前面 ----
        var cdSettings = toss30.Clone();
        cdSettings.TargetX = 7800.0;

        var ahead = new AircraftState
        {
            Seq = loft.Seq,
            T = loft.T,
            Pos = loft.Pos + loft.Vel * 0.4,
            Vel = loft.Vel,
            Pitch = loft.Pitch,
            Bank = loft.Bank,
            Heading = loft.Heading,
            Msl = loft.Msl,
            Agl = loft.Agl,
            Ground = loft.Ground,
            Aircraft = loft.Aircraft,
            ReceivedAt = loft.ReceivedAt,
        };
        TossSolution sNow = TossSolver.Solve(loft, mk82, cdSettings, atmosphere, null);
        TossSolution sAhead = TossSolver.Solve(ahead, mk82, cdSettings, atmosphere, null);
        Diag.AppendLine("countdown: along0=" + F(sNow.AlongErrorM) + " along1=" + F(sAhead.AlongErrorM) +
                        " valid1=" + sAhead.Valid);
        double denom = sNow.AlongErrorM - sAhead.AlongErrorM;
        double estimate = Math.Abs(denom) > 1e-3 ? 0.4 * sNow.AlongErrorM / denom : double.NaN;
        Diag.AppendLine("countdown estimate=" + F(estimate));
        Check("远离投放点时 along<0（近弹）", sNow.AlongErrorM < -100.0);
        Check("倒数估计在 0.5…5 s", estimate > 0.5 && estimate < 5.0);

        // ---- 5) 每帧耗时与分配 ----
        const int iterations = 60;
        TossSolver.Solve(loft, mk82, toss30, atmosphere, null);   // 预热

        long before = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            TossSolver.Solve(loft, mk82, toss30, atmosphere, null);
        }
        sw.Stop();
        long after = GC.GetAllocatedBytesForCurrentThread();

        double msPerSolve = sw.Elapsed.TotalMilliseconds / iterations;
        double bytesPerSolve = (after - before) / (double)iterations;
        Diag.AppendLine("solve: " + F(msPerSolve) + " ms/次, " + F(bytesPerSolve) + " B/次");
        Check("单次解算 < 8 ms", msPerSolve < 8.0);
        Check("单次分配 < 200 KB", bytesPerSolve < 200_000.0);

        var swWindow = Stopwatch.StartNew();
        TossSolver.Window(loft, mk82, toss30, atmosphere);
        swWindow.Stop();
        Diag.AppendLine("window: " + F(swWindow.Elapsed.TotalMilliseconds) + " ms/次");
        Check("窗口 < 20 ms", swWindow.Elapsed.TotalMilliseconds < 20.0);
    }

    /// <summary>30° 上抛、当前速度、当前高度的水平射程（从自己脚下算起）。</summary>
    private static double EstimateLoftRange(AircraftState state, Weapon weapon, Atmosphere atmosphere)
    {
        var settings = new TossSettings
        {
            TargetX = 10000.0,
            TargetZ = 0.0,
            TargetAltitudeM = 0.0,
            AngleDeg = 30.0,
            PullHeightM = state.Msl ?? state.Pos.Y,
        };
        TossWindow window = TossSolver.Window(state, weapon, settings, atmosphere);
        return window.NearM;
    }

    private static AircraftState LevelState(double altitude, double speed) => new()
    {
        Seq = 1,
        T = 1.0,
        Pos = new Vec3(0.0, altitude, 0.0),
        Vel = new Vec3(speed, 0.0, 0.0),
        Pitch = 0.0,
        Bank = 0.0,
        Heading = 0.0,
        Msl = altitude,
        Agl = altitude,
        Ground = 0.0,
        ReceivedAt = DateTime.UtcNow,
    };

    /// <summary>机头抬到 θ、速度沿航迹角 θ 的稳定上抛状态。</summary>
    private static AircraftState LoftState(double altitude, double speed, double pitchDeg)
    {
        double theta = pitchDeg * Math.PI / 180.0;
        return new AircraftState
        {
            Seq = 1,
            T = 1.0,
            Pos = new Vec3(0.0, altitude, 0.0),
            Vel = new Vec3(speed * Math.Cos(theta), speed * Math.Sin(theta), 0.0),
            Pitch = pitchDeg,
            Bank = 0.0,
            Heading = 0.0,
            Msl = altitude,
            Agl = altitude,
            Ground = 0.0,
            ReceivedAt = DateTime.UtcNow,
        };
    }

    private static void Check(string name, bool ok)
    {
        if (!ok) _fail++;
        Diag.AppendLine((ok ? "PASS  " : "FAIL  ") + name);
    }

    private static string F(double value) =>
        value.ToString("F2", CultureInfo.InvariantCulture);
}
