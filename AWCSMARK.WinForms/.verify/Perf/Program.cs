using System;
using System.Diagnostics;
using System.Globalization;
using AWCSMARK.Ccip;

namespace PerfCheck;

/// <summary>
/// 求解器开销测量（不影响产品代码）：回答“加散布圈/补伞参数会不会吃 CPU/内存”。
/// 用法：dotnet run -c Release
/// </summary>
internal static class Program
{
    private static readonly string[] Keys = { "MK-82", "CBU-52B", "BLG-66 Belouga" };

    private static void Main(string[] args)
    {
        WeaponDb.Load(@"F:\AWCSMARK\AWCSMARK.WinForms\Ccip\weapons.json");
        if (args.Length > 0 && args[0] == "cluster") { ClusterCheck(); return; }
        if (args.Length > 0 && args[0] == "airburst") { AirburstCheck(); return; }
        if (args.Length > 0 && args[0] == "ccrp") { CcrpCheck(); return; }
        if (args.Length > 0 && args[0] == "tacview") { TacviewCheck(); return; }
        if (args.Length > 0 && args[0] == "ccrpsweep") { CcrpSweep(); return; }
        Perf();
    }

    /// <summary>CCRP 逆解在典型包线内的收敛率扫描（找出“一直未收敛”的条件）。</summary>
    private static void CcrpSweep()
    {
        Weapon w = WeaponDb.Find("MK-82");
        int total = 0, ok = 0, fails = 0;
        string firstFail = "";
        foreach (double alt in new[] { 300.0, 600.0, 1000.0, 1500.0, 2500.0 })
        foreach (double spd in new[] { 140.0, 180.0, 220.0, 260.0, 300.0 })
        foreach (double rng in new[] { 1000.0, 1500.0, 2000.0, 3000.0, 4000.0, 5000.0, 6000.0 })
        {
            var state = new AircraftState
            {
                Pos = new Vec3(0.0, alt, 0.0),
                Vel = new Vec3(spd, 0.0, 0.0),
                Fwd = new Vec3(1.0, 0.0, 0.0),
                Up = new Vec3(0.0, 1.0, 0.0),
                Right = new Vec3(0.0, 0.0, 1.0),
                Agl = alt, Msl = alt, Ground = 0.0, T = 0.0,
            };
            var input = new CcrpInput
            {
                State = state,
                Weapon = w,
                TargetX = rng,
                TargetZ = 0.0,
                TargetAlt = 0.0,
                Reference = "vel",
            };
            total++;
            input.Table = CcrpSolver.BuildTable(input, 0.0);   // 和 worker 一样先建表
            CcrpSolution sol = CcrpSolver.Solve(input);
            if (sol.Valid) ok++;
            else
            {
                if (fails < 40)
                    Console.WriteLine(FormattableString.Invariant(
                        $"  FAIL alt={alt,4:F0} spd={spd,3:F0} rng={rng / 1000,3:F0}k  env={sol.EnvLoM,5:F0}-{sol.EnvHiM,5:F0}  {sol.Reason}"));
                fails++;
                if (firstFail.Length == 0)
                    firstFail = FormattableString.Invariant($"alt={alt:F0} spd={spd:F0} rng={rng:F0} -> {sol.Reason}");
            }
        }
        Console.WriteLine(FormattableString.Invariant($"valid {ok}/{total} ({100.0 * ok / total:F1}%)"));
        if (firstFail.Length > 0) Console.WriteLine("first fail: " + firstFail);

        // 偏航误差：目标偏出机头时必须非 0（老 bug：只在“有解”分支里赋值，
        // 无解/预引导时状态行永远是 0.0°）
        {
            var st = new AircraftState
            {
                Pos = new Vec3(0.0, 1500.0, 0.0),
                Vel = new Vec3(250.0, 0.0, 0.0),
                Fwd = new Vec3(1.0, 0.0, 0.0),
                Up = new Vec3(0.0, 1.0, 0.0),
                Right = new Vec3(0.0, 0.0, 1.0),
                Agl = 1500.0, Msl = 1500.0, Ground = 0.0, T = 0.0,
            };
            var inp = new CcrpInput
            {
                State = st, Weapon = w,
                TargetX = 4000.0, TargetZ = 3000.0, TargetAlt = 0.0,
                Reference = "nose",
            };
            inp.Table = CcrpSolver.BuildTable(inp, 0.0);
            CcrpSolution s2 = CcrpSolver.Solve(inp);
            bool headingOk = Math.Abs(s2.HeadingErrorDeg + 36.9) <= 1.0;
            Console.WriteLine(FormattableString.Invariant(
                $"  heading: valid={s2.Valid} yaw={s2.HeadingErrorDeg:F1}° (expect ≈ -36.9°) {(headingOk ? "OK" : "FAIL")}"));
        }
    }

    /// <summary>
    /// 用两份 Tacview 回放的**真实发射条件**校验点质量弹道（真值来自 DCS 录像）：
    ///   S-8KOM（Su-25）：2621 m / 202 m/s / +16.0°，实测落点 ≈10.5 km（最大 701 m/s，顶点 3655 m）
    ///   SNEB-68（Mirage F1）：1404 m / 219.5 m/s / +16.6°，实测 11.20 km（顶点 2861 m）
    /// 容差 8%：回放最后一帧还差最后几米落地，按 1 帧外推补足。
    /// </summary>
    private static void TacviewCheck()
    {
        var cases = new (string Key, Vec3 Pos, Vec3 Vel, double ActualM)[]
        {
            ("S-8KOM", new Vec3(-209877.3, 2621.4, 523345.8), new Vec3(172.3, 55.9, -90.4), 10500.0),
            ("SNEB Type 251 F1B HE", new Vec3(-207078.5, 1403.7, 521899.7), new Vec3(186.3, 62.9, -97.7), 11198.0),
            ("S-5M - unguided rocket 57mm", new Vec3(-205154.7, 1912.1, 520884.6), new Vec3(178.2, 65.0, -95.0), 7268.0),
        };

        int fail = 0;
        foreach ((string key, Vec3 pos, Vec3 vel, double actual) in cases)
        {
            Weapon w = WeaponDb.Find(key);
            if (w == null) { Console.WriteLine("未知武器 " + key); fail++; continue; }
            Impact hit = CcipBallistics.Simulate(pos, vel, w,
                ground: null, flatGround: 21.0, thrustDir: vel.Normalized(),
                dt: 0.01, maxTime: 120.0, wind: null, atmosphere: null, fuze: null, windAt: null);
            double range = Math.Sqrt(Math.Pow(hit.Pos.X - pos.X, 2) + Math.Pow(hit.Pos.Z - pos.Z, 2));
            double pct = (range - actual) / actual * 100.0;
            Console.WriteLine(FormattableString.Invariant(
                $"  {key,-8} model={range,7:F0} m  actual={actual,7:F0} m  delta={pct,6:F1}%  tof={hit.T,5:F1}s  maxmach={hit.MaxMach,4:F2}"));
            if (Math.Abs(pct) > 8.0) fail++;
        }
        Console.WriteLine(fail == 0 ? "TACVIEW: CLOSE" : "TACVIEW: FAR");
    }

    /// <summary>CCRP 逆解自检：残差（用解出的俯仰重新正向积分）必须 ≤5 m。</summary>
    private static void CcrpCheck()
    {
        Weapon w = WeaponDb.Find("MK-82");

        foreach (double rangeKm in new[] { 2.0, 3.0, 4.0, 5.0, 6.0, 6.5, 7.0, 7.1 })
        {
            var state = new AircraftState
            {
                Pos = new Vec3(0.0, 1500.0, 0.0),
                Vel = new Vec3(250.0, 0.0, 0.0),
                Fwd = new Vec3(1.0, 0.0, 0.0),
                Up = new Vec3(0.0, 1.0, 0.0),
                Right = new Vec3(0.0, 0.0, 1.0),
                Agl = 1500.0, Msl = 1500.0, Ground = 0.0, T = 0.0,
            };
            var input = new CcrpInput
            {
                State = state,
                Weapon = w,
                TargetX = rangeKm * 1000.0,
                TargetZ = 0.0,
                TargetAlt = 0.0,
                Reference = "vel",
                WantOptimal = true,
            };
            input.Table = CcrpSolver.BuildTable(input, 0.0);
            long t0 = Environment.TickCount64;
            CcrpSolution sol = CcrpSolver.Solve(input);
            long ms = Environment.TickCount64 - t0;

            // 用解出的俯仰再正向积一次，量真实残差
            double residual = double.NaN;
            if (sol.Valid)
            {
                double p = sol.PitchDeg * Math.PI / 180.0;
                Vec3 dir = new Vec3(Math.Cos(p), Math.Sin(p), 0.0);
                Impact hit = CcipBallistics.Simulate(state.Pos, dir * 250.0, w,
                    ground: null, flatGround: 0.0, thrustDir: dir, dt: 0.01, maxTime: 120.0,
                    wind: null, atmosphere: null, fuze: null, windAt: null);
                residual = Math.Sqrt(Math.Pow(hit.Pos.X - input.TargetX, 2) + Math.Pow(hit.Pos.Z - input.TargetZ, 2));
            }

            Console.WriteLine(FormattableString.Invariant(
                $"  {rangeKm,4:F1} km  pitch={sol.PitchDeg,7:F2}  valid={sol.Valid}  residual={residual,6:F1} m  env={sol.EnvLoM:F0}-{sol.EnvHiM:F0}  slope={sol.SlopeMPerDeg,7:F1}  opt={sol.OptimalPitchDeg,5:F1}°/{sol.OptimalRangeM / 1000.0,5:F2}km  cd={sol.CountdownS,6:F1}s  {ms}ms"));
        }
    }

    /// <summary>集束弹落点：与 BabyFoxSight simulate_cluster（零风）对照。</summary>
    private static void ClusterCheck()
    {
        var terrain = new TerrainField();
        terrain.UpdateFlat(0.0);
        var state = new AircraftState
        {
            Pos = new Vec3(0.0, 1500.0, 0.0),
            Vel = new Vec3(250.0, 0.0, 0.0),
            Agl = 1500.0, Msl = 1500.0, Ground = 0.0, T = 0.0,
        };
        // 参考值来自 BabyFoxSight simulate_cluster(dt=0.02, n_samples=8, 零风)
        var cases = new (string Key, double RefX, double RefT)[]
        {
            ("CBU-52B", 3292.8, 19.65),
            ("CBU-87", 2611.6, 22.79),
            ("CBU-97", 427.4, 111.05),
            ("BLG-66 Belouga", 3017.9, 21.21),
            ("BLG-66 AC", 236.0, 118.97),
        };
        foreach ((string key, double refX, double refT) in cases)
        {
            Weapon w = WeaponDb.Find(key);
            if (w == null) { Console.WriteLine(key + ": 缺失"); continue; }
            state.ReceivedAt = DateTime.UtcNow;
            CcipSolution sol = CcipSolver.Solve(state, w, terrain);
            double x = sol?.Impact?.Pos.X ?? double.NaN;
            Console.WriteLine(FormattableString.Invariant(
                $"  {key,-16} x={x,9:F1} ref={refX,9:F1} dx={x - refX,+8:F1} t={sol?.Tof,6:F2} refT={refT,6:F2} chute={w.Cluster?.ChuteDiam:F3}"));
        }
    }

    /// <summary>空爆：同一发弹，触地 vs 定高 vs 定时。</summary>
    private static void AirburstCheck()
    {
        var terrain = new TerrainField();
        terrain.UpdateFlat(0.0);
        var state = new AircraftState
        {
            Pos = new Vec3(0.0, 1500.0, 0.0),
            Vel = new Vec3(250.0, 0.0, 0.0),
            Agl = 1500.0, Msl = 1500.0, Ground = 0.0, T = 0.0,
        };
        Weapon w = WeaponDb.Find("MK-82");
        foreach (var (label, fuze) in new (string, FuzeSettings)[]
                 {
                     ("触地", null),
                     ("定高 300 m", new FuzeSettings { Mode = "height", Value = 300.0 }),
                     ("定时 5 s", new FuzeSettings { Mode = "time", Value = 5.0 }),
                 })
        {
            state.ReceivedAt = DateTime.UtcNow;
            CcipSolution sol = CcipSolver.Solve(state, w, terrain, fuze: fuze);
            Console.WriteLine(FormattableString.Invariant(
                $"  {label,-10} valid={sol?.Valid} airburst={sol?.Airburst} x={sol?.Impact?.Pos.X,8:F1} y={sol?.Impact?.Pos.Y,7:F1} t={sol?.Tof,5:F2}s mil={sol?.Mil,6:F2}"));
        }
    }

    private static void Perf()
    {
        var terrain = new TerrainField();
        terrain.UpdateFlat(0.0);

        var state = new AircraftState
        {
            Pos = new Vec3(0.0, 1500.0, 0.0),
            Vel = new Vec3(250.0, 0.0, 0.0),
            Agl = 1500.0,
            Msl = 1500.0,
            Ground = 0.0,
            T = 0.0,
        };

        Console.WriteLine("== CcipSolver.Solve（单条弹道）==");
        foreach (string key in Keys)
        {
            Weapon w = WeaponDb.Find(key);
            if (w == null) { Console.WriteLine(key + ": 缺失"); continue; }
            Bench($"  {key,-16} dt=0.01", () => SolveOnce(state, w, terrain, 0.01), out double ms, out int steps, out long bytes);
            Console.WriteLine(FormattableString.Invariant($"    -> {ms:F3} ms/次, steps={steps}, 分配={bytes / 1024.0:F1} KB/次"));
        }

        Weapon mk82 = WeaponDb.Find("MK-82");
        if (mk82 != null)
        {
            Bench("  MK-82 dt=0.005", () => SolveOnce(state, mk82, terrain, 0.005), out double ms, out int steps, out long bytes);
            Console.WriteLine(FormattableString.Invariant($"    -> {ms:F3} ms/次, steps={steps}, 分配={bytes / 1024.0:F1} KB/次"));
        }

        Console.WriteLine();
        Console.WriteLine("== 带 0.4 m 伞的子弹药（模拟 BLG-66 的慢降，max_time=300 s）==");
        var chuteChild = new Weapon
        {
            Key = "SyntheticChute",
            Kind = "bomb",
            Mass = 1.2,
            Caliber = 0.066,
            Cx = new[] { 1.0, 0.39, 0.6, 0.168, 1.31 },
            ChuteOpenDelay = 0.05,
            ChuteDiam = 0.4,
            ChuteCx = 1.0,
            ChuteCutTime = 9999.0,
        };
        foreach (double dt in new[] { 0.01, 0.02, 0.05 })
        {
            var sw = Stopwatch.StartNew();
            long alloc0 = GC.GetAllocatedBytesForCurrentThread();
            Impact impact = null;
            for (int i = 0; i < 20; i++)
            {
                impact = CcipBallistics.Simulate(
                    new Vec3(0.0, 1450.0, 0.0), new Vec3(250.0, -5.0, 0.0), chuteChild,
                    ground: null, flatGround: 0.0, thrustDir: null,
                    dt: dt, maxTime: 300.0, wind: null, atmosphere: null, fuze: null);
            }
            sw.Stop();
            long alloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
            Console.WriteLine(FormattableString.Invariant(
                $"  dt={dt:F2}  -> {sw.Elapsed.TotalMilliseconds / 20.0:F2} ms/条, steps={impact?.Steps}, tof={impact?.T:F1}s, 分配={alloc / 20.0 / 1024.0:F1} KB/条"));
        }

        Console.WriteLine();
        Console.WriteLine("== 8 条采样（P1 散布圈的代价，按上面的单条成本估算）==");
        Console.WriteLine("  说明：8 条 = 8 × 单条成本；若只在 5 Hz 更新则是 1/12 的摊薄。");
    }

    private static void Bench(string label, Func<(Impact impact, int steps)> body,
                              out double ms, out int steps, out long bytes)
    {
        for (int i = 0; i < 5; i++) body();
        long alloc0 = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        int n = 50;
        int last = 0;
        for (int i = 0; i < n; i++) last = body().steps;
        sw.Stop();
        bytes = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        ms = sw.Elapsed.TotalMilliseconds / n;
        steps = last;
        bytes /= n;
        GC.KeepAlive(label);
    }

    private static (Impact, int) SolveOnce(AircraftState state, Weapon weapon, TerrainField terrain, double dt)
    {
        state.ReceivedAt = DateTime.UtcNow;
        CcipSolution solution = CcipSolver.Solve(state, weapon, terrain, dt);
        return (solution?.Impact, solution?.Impact?.Steps ?? 0);
    }
}
