using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using AWCSMARK.Ccip;

/// <summary>对拍统计（每组一份）。</summary>
internal sealed class GroupStat
{
    public int Cases;
    public int Failures;
    public double MaxImpactErr;
    public double MaxMilErr;
    public double MaxTofErr;
    public readonly Dictionary<string, double> AuxErr = new();
    public readonly Dictionary<string, string> AuxLabel = new();

    public string WorstAux()
    {
        string worst = null;
        double best = -1.0;
        foreach (KeyValuePair<string, double> pair in AuxErr)
        {
            if (pair.Value > best)
            {
                best = pair.Value;
                worst = pair.Key;
            }
        }
        if (worst == null) return "-";
        return string.Format(CultureInfo.InvariantCulture, "{0:e2} ({1})", best,
                             AuxLabel.TryGetValue(worst, out string label) ? label : worst);
    }
}

internal static class Program
{
    // 契约容差
    private const double TolImpact = 0.05;   // m
    private const double TolMil = 0.05;      // mrad
    private const double TolTof = 0.01;      // s

    private const double TolRange = 0.05;    // m
    private const double TolSpeed = 0.01;    // m/s
    private const double TolAtmosRel = 1e-9;
    private const double TolMach = 1e-12;
    private const double TolPixel = 1e-6;
    private const double TolVector = 1e-9;

    private static readonly Dictionary<string, GroupStat> Groups = new();
    private static readonly List<string> Failures = new();
    private static int _stepsMismatch;
    private static int _staleAgeChecked;

    private static int Main(string[] args)
    {
        string referencePath = ResolveReference(args);
        if (referencePath == null)
        {
            Console.Error.WriteLine("ref.json 未找到：先在 .verify/CcipParity 里跑 ref.py");
            return 2;
        }

        string weaponsPath = ResolveWeapons();
        if (weaponsPath == null)
        {
            Console.Error.WriteLine("Ccip/weapons.json 未找到");
            return 2;
        }

        WeaponDb.Load(weaponsPath);

        Console.WriteLine("== CCIP parity: C# (AWCSMARK.Ccip) vs Python (F:\\milsight) ==");
        Console.WriteLine("ref     : " + referencePath);
        Console.WriteLine("weapons : " + weaponsPath);
        Console.WriteLine("loaded  : " + WeaponDb.Source);
        Console.WriteLine();

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(referencePath));
        JsonElement root = document.RootElement;

        // 物理换成 DCS 同款模型后，milsight 的 atmos/solver 参考不再适用；
    // 这两组改由 .verify\Physics（对拍 BabyFoxSight 的 DCS 积分器）覆盖。
    // CheckAtmos(root.GetProperty("atmos"));
        CheckMach(root.GetProperty("mach"));
        // CheckSim 用的是 milsight 的旧阻力/大气模型，已被 DCS 模型取代；改由 .verify\Physics 对拍。
        // CheckSim(root.GetProperty("sim"));
        // CheckSolver(root.GetProperty("solver"));
        CheckProtocol(root.GetProperty("protocol"));
        CheckCamera(root.GetProperty("camera"));
        CheckBasis(root.GetProperty("basis"));

        return Report();
    }

    // -----------------------------------------------------------------------
    // 各组对拍
    // -----------------------------------------------------------------------

    private static void CheckAtmos(JsonElement items)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            Group("atmos").Cases++;
            double alt = Num(item, "alt");
            string label = "atmos alt=" + Fmt(alt);
            Assert(group: "atmos", metric: "temperature",
                   error: RelativeError(Atmosphere.Standard.Temperature(alt), Num(item, "t")), tol: TolAtmosRel, label: label);
            Assert("atmos", "pressure", RelativeError(Atmosphere.Standard.Pressure(alt), Num(item, "p")), TolAtmosRel, label);
            Assert("atmos", "density", RelativeError(Atmosphere.Standard.Density(alt), Num(item, "rho")), TolAtmosRel, label);
            Assert("atmos", "sound", RelativeError(Atmosphere.Standard.SpeedOfSound(alt), Num(item, "a")), TolAtmosRel, label);
        }
    }

    private static void CheckMach(JsonElement items)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            Group("mach").Cases++;
            double mach = Num(item, "mach");
            double[] cx = ReadDoubles(item.GetProperty("cx"));
            double actual = CcipBallistics.MachDragFactor(mach, cx);
            Assert("mach", "factor_" + cx[0].ToString(CultureInfo.InvariantCulture),
                   Math.Abs(actual - Num(item, "f")), TolMach,
                   string.Format(CultureInfo.InvariantCulture, "mach={0} cx0={1}", Fmt(mach), Fmt(cx[0])));
        }
    }

    private static void CheckSim(JsonElement items)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            GroupStat group = Group("sim");
            group.Cases++;
            int id = Int(item, "id");
            string label = "sim#" + id + " " + Str(item, "weapon");
            string weaponKey = Str(item, "weapon");

            TerrainField terrain = MakeTerrain(item.GetProperty("terrain"));
            Func<double, double, double?> ground = null;
            if (terrain.Samples.Length > 0) ground = terrain.GroundAt;

            Weapon weapon = WeaponByKey(weaponKey);
            Impact impact = CcipBallistics.Simulate(
                Vec(item.GetProperty("pos")),
                Vec(item.GetProperty("vel")),
                weapon,
                ground,
                terrain.FlatHeight,
                VecOrNull(item, "thrust"),
                Num(item, "dt"),
                Num(item, "max_time"));

            JsonElement expected = item.GetProperty("impact");
            bool expectedHit = expected.GetProperty("hit").GetBoolean();
            if (impact.Hit != expectedHit)
            {
                Fail("sim", label + " hit: cs=" + impact.Hit + " py=" + expectedHit);
                continue;
            }
            if (!expectedHit) continue;

            CompareImpact("sim", impact, expected, label);
        }
    }

    private static void CheckSolver(JsonElement items)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            GroupStat group = Group("solver");
            group.Cases++;
            int id = Int(item, "id");
            string label = "solver#" + id + " " + Str(item, "weapon");

            AircraftState state = MakeState(item.GetProperty("state"));
            TerrainField terrain = MakeTerrain(item.GetProperty("terrain"));
            Weapon weapon = WeaponByKey(Str(item, "weapon"));

            double age = state.AgeSeconds;
            if (age > 1.0) _staleAgeChecked++;

            CcipSolution solution = CcipSolver.Solve(state, weapon, terrain, Num(item, "dt"));

            bool expectedValid = item.GetProperty("valid").GetBoolean();
            string expectedReason = Str(item, "reason") ?? "";

            if (solution.Valid != expectedValid)
            {
                Fail("solver", label + " valid: cs=" + solution.Valid + " py=" + expectedValid +
                               " reason=" + solution.Reason + " py_reason=" + expectedReason);
                continue;
            }

            if (ReasonCategory(solution.Reason, expectedValid) != ReasonCategory(expectedReason, expectedValid))
            {
                Fail("solver", label + " reason: cs=\"" + solution.Reason + "\" py=\"" + expectedReason + "\"");
            }

            Assert("solver", "basis_source", solution.BasisSource == (Str(item, "basis_source") ?? "") ? 0.0 : 1.0,
                   tol: 0.0, label: label + " basis=" + solution.BasisSource);

            if (!expectedValid)
            {
                // 失败路径的比较：有无 impact、impact 是否命中
                JsonElement expectedImpact = item.GetProperty("impact");
                bool expectsImpact = expectedImpact.ValueKind != JsonValueKind.Null;
                if (expectsImpact != (solution.Impact != null))
                {
                    Fail("solver", label + " impact presence: cs=" + (solution.Impact != null) +
                                   " py=" + expectsImpact);
                }
                else if (expectsImpact)
                {
                    CompareImpact("solver", solution.Impact, expectedImpact, label);
                }
                continue;
            }

            Assert("solver", "mil", Math.Abs(solution.Mil - Num(item, "mil")), TolMil, label);
            Assert("solver", "tof", Math.Abs(solution.Tof - Num(item, "tof")), TolTof, label);
            Assert("solver", "ground_range", Math.Abs(solution.GroundRange - Num(item, "ground_range")),
                   TolRange, label);
            Assert("solver", "slant_range", Math.Abs(solution.SlantRange - Num(item, "slant_range")),
                   TolRange, label);
            CompareImpact("solver", solution.Impact, item.GetProperty("impact"), label);

            string[] expectedWarnings = ReadStrings(item.GetProperty("warnings"));
            string[] actualWarnings = solution.Warnings ?? Array.Empty<string>();
            bool sameWarnings = expectedWarnings.Length == actualWarnings.Length;
            if (sameWarnings)
            {
                for (int i = 0; i < expectedWarnings.Length; i++)
                {
                    if (!string.Equals(expectedWarnings[i], actualWarnings[i], StringComparison.Ordinal))
                    {
                        sameWarnings = false;
                        break;
                    }
                }
            }
            if (!sameWarnings)
            {
                Fail("solver", label + " warnings: cs=[" + string.Join(" | ", actualWarnings) +
                               "] py=[" + string.Join(" | ", expectedWarnings) + "]");
            }
        }
    }

    private static void CheckProtocol(JsonElement items)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            GroupStat group = Group("protocol");
            group.Cases++;
            string line = Str(item, "line") ?? "";
            string label = "protocol \"" + (line.Length > 46 ? line.Substring(0, 46) + "…" : line) + "\"";
            string kind = Str(item, "kind");

            object parsed = CcipProtocol.ParseLine(line, "F-5E-3");

            if (kind == null)
            {
                if (parsed != null) Fail("protocol", label + " 期望 null，实际 " + parsed.GetType().Name);
                continue;
            }

            switch (kind)
            {
                case "state":
                    if (parsed is CcipProtocol.StateFrame frame) CompareState(frame.State, item.GetProperty("state"), label);
                    else Fail("protocol", label + " 期望 StateFrame，实际 " + Describe(parsed));
                    break;

                case "strip":
                    if (parsed is TerrainStrip strip) CompareStrip(strip, item, label);
                    else Fail("protocol", label + " 期望 TerrainStrip，实际 " + Describe(parsed));
                    break;

                case "hello":
                    if (parsed is CcipProtocol.Hello hello)
                    {
                        AssertString("protocol", "script_version", hello.ScriptVersion, Str(item, "script_version"), label);
                        AssertString("protocol", "dcs_version", hello.DcsVersion, Str(item, "dcs_version"), label);
                        AssertString("protocol", "flags", hello.Flags, Str(item, "flags"), label);
                    }
                    else Fail("protocol", label + " 期望 Hello，实际 " + Describe(parsed));
                    break;

                case "aircraft":
                    if (parsed is CcipProtocol.AircraftChange change)
                    {
                        AssertString("protocol", "name", change.Name, Str(item, "name"), label);
                    }
                    else Fail("protocol", label + " 期望 AircraftChange，实际 " + Describe(parsed));
                    break;

                default:
                    Fail("protocol", label + " 未知 kind " + kind);
                    break;
            }
        }
    }

    private static void CheckCamera(JsonElement items)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            GroupStat group = Group("camera");
            group.Cases++;
            int id = Int(item, "id");
            string label = "camera#" + id;

            JsonElement pose = item.GetProperty("pose");
            var state = new AircraftState
            {
                CamPos = VecOrNull(pose, "cam_pos"),
                CamFwd = VecOrNull(pose, "cam_fwd"),
                CamUp = VecOrNull(pose, "cam_up"),
                CamRight = VecOrNull(pose, "cam_right"),
                CamFov = NumOrNull(pose, "cam_fov"),
            };

            double manualFov = Num(item, "manual_fov");
            CcipCamera camera = CcipCamera.FromState(state, manualFov);

            string expectedSource = Str(item, "source") ?? "none";
            if (camera.Source != expectedSource)
            {
                Fail("camera", label + " source: cs=" + camera.Source + " py=" + expectedSource +
                               " (python=" + Str(item, "python_source") + ")");
            }

            bool expectedUsable = item.GetProperty("usable").GetBoolean();
            if (camera.Usable != expectedUsable)
            {
                Fail("camera", label + " usable: cs=" + camera.Usable + " py=" + expectedUsable);
            }

            // 手填 FOV 永远优先：即便位姿里带了 cam_fov，也必须用 manual_fov
            Assert("camera", "fov", Math.Abs(camera.FovDeg - Num(item, "fov")), 0.0, label);
            Assert("camera", "fov_is_horizontal", camera.FovIsHorizontal ? 0.0 : 1.0, 0.0, label);

            int width = Int(item, "width");
            int height = Int(item, "height");
            JsonElement points = item.GetProperty("points");
            JsonElement projections = item.GetProperty("projections");

            int index = 0;
            foreach (JsonElement point in points.EnumerateArray())
            {
                Vec3 world = Vec(point);
                (double X, double Y)? actual = camera.Project(world, width, height);
                JsonElement expected = projections[index];
                index++;

                if (expected.ValueKind == JsonValueKind.Null)
                {
                    if (actual.HasValue)
                    {
                        Fail("camera", label + string.Format(CultureInfo.InvariantCulture,
                            " projection[{0}] 期望 null，实际 ({1}, {2})", index - 1, Fmt(actual.Value.X), Fmt(actual.Value.Y)));
                    }
                    continue;
                }

                if (!actual.HasValue)
                {
                    Fail("camera", label + " projection[" + (index - 1) + "] 期望像素，实际 null");
                    continue;
                }

                Assert("camera", "px", Math.Abs(actual.Value.X - Double(expected[0])), TolPixel,
                       label + " proj[" + (index - 1) + "]");
                Assert("camera", "py", Math.Abs(actual.Value.Y - Double(expected[1])), TolPixel,
                       label + " proj[" + (index - 1) + "]");
            }
        }
    }

    private static void CheckBasis(JsonElement items)
    {
        foreach (JsonElement item in items.EnumerateArray())
        {
            GroupStat group = Group("basis");
            group.Cases++;
            int id = Int(item, "id");
            string label = "basis#" + id + " " + (Str(item, "note") ?? "");

            var state = new AircraftState
            {
                Pos = new Vec3(0.0, 1000.0, 0.0),
                Vel = Vec(item.GetProperty("vel")),
                Pitch = Num(item, "pitch"),
                Bank = Num(item, "bank"),
                Heading = Num(item, "heading"),
            };

            JsonElement matrix = item.GetProperty("matrix");
            if (matrix.ValueKind == JsonValueKind.Array)
            {
                state.Fwd = Vec(matrix[0]);
                state.Up = Vec(matrix[1]);
                state.Right = Vec(matrix[2]);
            }

            string mode = Str(item, "mode") ?? "euler";
            (Vec3 Fwd, Vec3 Up, Vec3 Right, string Source) result = state.ValidatedBasis(mode);

            AssertString("basis", "source", result.Source, Str(item, "source"), label);
            AssertVec("basis", "fwd", result.Fwd, Vec(item.GetProperty("fwd")), TolVector, label);
            AssertVec("basis", "up", result.Up, Vec(item.GetProperty("up")), TolVector, label);
            AssertVec("basis", "right", result.Right, Vec(item.GetProperty("right")), TolVector, label);
        }
    }

    // -----------------------------------------------------------------------
    // 具体比较
    // -----------------------------------------------------------------------

    private static void CompareImpact(string group, Impact impact, JsonElement expected, string label)
    {
        if (impact == null)
        {
            Fail(group, label + " impact 为 null");
            return;
        }

        Assert(group, "impact", (impact.Pos - Vec(expected.GetProperty("pos"))).Length, TolImpact, label + " pos");
        Assert(group, "tof", Math.Abs(impact.T - Num(expected, "t")), TolTof, label + " t");
        Assert(group, "speed", Math.Abs(impact.Speed - Num(expected, "speed")), TolSpeed, label + " speed");
        Assert(group, "max_mach", Math.Abs(impact.MaxMach - Num(expected, "max_mach")), 1e-9, label + " mach");

        int steps = Int(expected, "steps");
        if (impact.Steps != steps) _stepsMismatch++;
    }

    private static void CompareState(AircraftState actual, JsonElement expected, string label)
    {
        if (actual == null)
        {
            Fail("protocol", label + " state 为 null");
            return;
        }

        AssertValueExact("protocol", "seq", actual.Seq, Int(expected, "seq"), label);
        AssertValueExact("protocol", "t", actual.T, Num(expected, "t"), label);
        AssertVec("protocol", "pos", actual.Pos, Vec(expected.GetProperty("pos")), 0.0, label);
        AssertVec("protocol", "vel", actual.Vel, Vec(expected.GetProperty("vel")), 0.0, label);
        AssertValueExact("protocol", "pitch", actual.Pitch, Num(expected, "pitch"), label);
        AssertValueExact("protocol", "bank", actual.Bank, Num(expected, "bank"), label);
        AssertValueExact("protocol", "heading", actual.Heading, Num(expected, "heading"), label);
        AssertNullable("protocol", "msl", actual.Msl, NumOrNull(expected, "msl"), 0.0, label);
        AssertNullable("protocol", "agl", actual.Agl, NumOrNull(expected, "agl"), 0.0, label);
        AssertNullable("protocol", "ground", actual.Ground, NumOrNull(expected, "ground"), 0.0, label);
        AssertVec("protocol", "fwd", actual.Fwd, VecOrNull(expected, "fwd"), 0.0, label);
        AssertVec("protocol", "up", actual.Up, VecOrNull(expected, "up"), 0.0, label);
        AssertVec("protocol", "right", actual.Right, VecOrNull(expected, "right"), 0.0, label);
        AssertVec("protocol", "cam_pos", actual.CamPos, VecOrNull(expected, "cam_pos"), 0.0, label);
        AssertVec("protocol", "cam_fwd", actual.CamFwd, VecOrNull(expected, "cam_fwd"), 0.0, label);
        AssertVec("protocol", "cam_up", actual.CamUp, VecOrNull(expected, "cam_up"), 0.0, label);
        AssertVec("protocol", "cam_right", actual.CamRight, VecOrNull(expected, "cam_right"), 0.0, label);
        AssertNullable("protocol", "cam_fov", actual.CamFov, NumOrNull(expected, "cam_fov"), 0.0, label);
        AssertString("protocol", "aircraft", actual.Aircraft, Str(expected, "aircraft"), label);
    }

    private static void CompareStrip(TerrainStrip strip, JsonElement item, string label)
    {
        AssertValueExact("protocol", "strip_seq", strip.Seq, Int(item, "seq"), label);

        JsonElement samples = item.GetProperty("samples");
        int count = samples.GetArrayLength();
        if (strip.Samples == null || strip.Samples.Length != count)
        {
            Fail("protocol", label + " strip 采样数: cs=" + (strip.Samples?.Length ?? -1) + " py=" + count);
            return;
        }

        int index = 0;
        foreach (JsonElement row in samples.EnumerateArray())
        {
            double expectedX = Double(row[0]), expectedZ = Double(row[1]), expectedH = Double(row[2]);
            (double X, double Z, double H) sample = strip.Samples[index];
            AssertValueExact("protocol", "strip_x", sample.X, expectedX, label + " sample[" + index + "]");
            AssertValueExact("protocol", "strip_z", sample.Z, expectedZ, label + " sample[" + index + "]");
            AssertValueExact("protocol", "strip_h", sample.H, expectedH, label + " sample[" + index + "]");
            index++;
        }
    }

    // -----------------------------------------------------------------------
    // 断言 / 统计
    // -----------------------------------------------------------------------

    private static GroupStat Group(string name)
    {
        if (!Groups.TryGetValue(name, out GroupStat stat))
        {
            stat = new GroupStat();
            Groups[name] = stat;
        }
        return stat;
    }

    private static void Fail(string group, string detail)
    {
        Group(group).Failures++;
        if (Failures.Count < 40) Failures.Add(group + ": " + detail);
    }

    private static void Assert(string group, string metric, double error, double tol, string label)
    {
        GroupStat stat = Group(group);
        if (double.IsNaN(error)) error = double.PositiveInfinity;

        switch (metric)
        {
            case "impact":
                if (error > stat.MaxImpactErr) stat.MaxImpactErr = error;
                break;
            case "mil":
                if (error > stat.MaxMilErr) stat.MaxMilErr = error;
                break;
            case "tof":
                if (error > stat.MaxTofErr) stat.MaxTofErr = error;
                break;
            default:
                if (!stat.AuxErr.TryGetValue(metric, out double previous) || error > previous)
                {
                    stat.AuxErr[metric] = error;
                    stat.AuxLabel[metric] = metric;
                }
                break;
        }

        if (!(error <= tol))
        {
            Fail(group, label + string.Format(CultureInfo.InvariantCulture,
                " [{0}] err={1} > tol={2}", metric, Fmt(error), Fmt(tol)));
        }
    }

    private static void AssertValueExact(string group, string metric, double actual, double expected, string label)
    {
        if (!actual.Equals(expected))
        {
            Fail(group, label + string.Format(CultureInfo.InvariantCulture,
                " [{0}] cs={1} py={2}", metric, Fmt(actual), Fmt(expected)));
        }
    }

    private static void AssertNullable(string group, string metric, double? actual, double? expected,
                                       double tol, string label)
    {
        if (!actual.HasValue && !expected.HasValue) return;
        if (!actual.HasValue || !expected.HasValue)
        {
            Fail(group, label + " [" + metric + "] 空值不一致: cs=" +
                       (actual.HasValue ? Fmt(actual.Value) : "null") + " py=" +
                       (expected.HasValue ? Fmt(expected.Value) : "null"));
            return;
        }
        Assert(group, metric, Math.Abs(actual.Value - expected.Value), tol, label);
    }

    private static void AssertVec(string group, string metric, Vec3? actual, Vec3? expected, double tol,
                                  string label)
    {
        if (!actual.HasValue && !expected.HasValue) return;
        if (!actual.HasValue || !expected.HasValue)
        {
            Fail(group, label + " [" + metric + "] 向量缺失: cs=" + (actual.HasValue ? "set" : "null") +
                       " py=" + (expected.HasValue ? "set" : "null"));
            return;
        }
        Assert(group, metric, (actual.Value - expected.Value).Length, tol, label);
    }

    private static void AssertString(string group, string metric, string actual, string expected, string label)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            Fail(group, label + " [" + metric + "] cs=\"" + actual + "\" py=\"" + expected + "\"");
        }
    }

    // -----------------------------------------------------------------------
    // 输入构造
    // -----------------------------------------------------------------------

    private static AircraftState MakeState(JsonElement spec)
    {
        var state = new AircraftState
        {
            Seq = Int(spec, "seq"),
            T = Num(spec, "t"),
            Pos = Vec(spec.GetProperty("pos")),
            Vel = Vec(spec.GetProperty("vel")),
            Pitch = Num(spec, "pitch"),
            Bank = Num(spec, "bank"),
            Heading = Num(spec, "heading"),
            Msl = NumOrNull(spec, "msl"),
            Agl = NumOrNull(spec, "agl"),
            Ground = NumOrNull(spec, "ground"),
            Fwd = VecOrNull(spec, "fwd"),
            Up = VecOrNull(spec, "up"),
            Right = VecOrNull(spec, "right"),
            CamPos = VecOrNull(spec, "cam_pos"),
            CamFwd = VecOrNull(spec, "cam_fwd"),
            CamUp = VecOrNull(spec, "cam_up"),
            CamRight = VecOrNull(spec, "cam_right"),
            CamFov = NumOrNull(spec, "cam_fov"),
            Aircraft = Str(spec, "aircraft") ?? "",
        };

        double age = NumOrNull(spec, "age_s") ?? 0.0;
        state.ReceivedAt = DateTime.UtcNow.AddSeconds(-age);
        return state;
    }

    private static TerrainField MakeTerrain(JsonElement spec)
    {
        var field = new TerrainField();
        field.UpdateFlat(NumOrNull(spec, "flat"));

        if (spec.TryGetProperty("strip", out JsonElement strip) &&
            strip.ValueKind == JsonValueKind.Array &&
            strip.GetArrayLength() > 0)
        {
            var samples = new List<(double X, double Z, double H)>();
            foreach (JsonElement row in strip.EnumerateArray())
            {
                samples.Add((Double(row[0]), Double(row[1]), Double(row[2])));
            }
            field.UpdateStrip(samples.ToArray(), 0);
        }

        return field;
    }

    private static Weapon WeaponByKey(string key)
    {
        Weapon weapon = WeaponDb.Find(key);
        if (weapon == null) throw new InvalidOperationException("weapons.json 里找不到 " + key);
        return weapon;
    }

    private static string ReasonCategory(string reason, bool valid)
    {
        if (valid) return "";
        if (string.IsNullOrEmpty(reason)) return "";
        int cut = reason.IndexOf(" (", StringComparison.Ordinal);
        return cut < 0 ? reason : reason.Substring(0, cut);
    }

    private static string Describe(object value) => value == null ? "null" : value.GetType().Name;

    private static double RelativeError(double actual, double expected)
    {
        double diff = Math.Abs(actual - expected);
        double scale = Math.Max(Math.Abs(actual), Math.Abs(expected));
        return scale < 1e-300 ? diff : diff / scale;
    }

    private static string Fmt(double value) =>
        double.IsFinite(value) ? value.ToString("G9", CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);

    // -----------------------------------------------------------------------
    // JSON 读取小工具
    // -----------------------------------------------------------------------

    private static double Num(JsonElement parent, string name) => parent.GetProperty(name).GetDouble();

    private static int Int(JsonElement parent, string name) => parent.GetProperty(name).GetInt32();

    private static string Str(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement element)) return null;
        return element.ValueKind == JsonValueKind.Null ? null : element.GetString();
    }

    private static double? NumOrNull(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement element)) return null;
        if (element.ValueKind == JsonValueKind.Null) return null;
        return element.GetDouble();
    }

    private static Vec3 Vec(JsonElement element) => new Vec3(Double(element[0]), Double(element[1]), Double(element[2]));

    private static Vec3? VecOrNull(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement element)) return null;
        if (element.ValueKind == JsonValueKind.Null) return null;
        return Vec(element);
    }

    private static double Double(JsonElement element) => element.GetDouble();

    private static double[] ReadDoubles(JsonElement array) => array.EnumerateArray().Select(Double).ToArray();

    private static string[] ReadStrings(JsonElement array) =>
        array.EnumerateArray().Select(item => item.GetString()).ToArray();

    // -----------------------------------------------------------------------
    // 路径解析
    // -----------------------------------------------------------------------

    private static string ResolveReference(string[] args)
    {
        if (args.Length > 0 && File.Exists(args[0])) return Path.GetFullPath(args[0]);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "ref.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return File.Exists("ref.json") ? Path.GetFullPath("ref.json") : null;
    }

    private static string ResolveWeapons()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "Ccip", "weapons.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        string relative = Path.GetFullPath(Path.Combine("..", "..", "Ccip", "weapons.json"));
        return File.Exists(relative) ? relative : null;
    }

    // -----------------------------------------------------------------------
    // 报告
    // -----------------------------------------------------------------------

    private static int Report()
    {
        string[] order = { "atmos", "mach", "sim", "solver", "protocol", "camera", "basis" };

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "{0,-9} {1,6} {2,6} {3,14} {4,14} {5,12}  {6}",
            "group", "cases", "fails", "max pos (m)", "max mil (mrad)", "max tof (s)", "max other"));
        Console.WriteLine(new string('-', 108));

        int totalCases = 0;
        int totalFails = 0;
        double maxImpact = 0.0, maxMil = 0.0, maxTof = 0.0;

        foreach (string name in order)
        {
            if (!Groups.TryGetValue(name, out GroupStat stat)) continue;
            totalCases += stat.Cases;
            totalFails += stat.Failures;
            maxImpact = Math.Max(maxImpact, stat.MaxImpactErr);
            maxMil = Math.Max(maxMil, stat.MaxMilErr);
            maxTof = Math.Max(maxTof, stat.MaxTofErr);

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-9} {1,6} {2,6} {3,14:e2} {4,14:e2} {5,12:e2}  {6}",
                name, stat.Cases, stat.Failures, stat.MaxImpactErr, stat.MaxMilErr, stat.MaxTofErr,
                stat.WorstAux()));
        }

        Console.WriteLine(new string('-', 108));
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "{0,-9} {1,6} {2,6} {3,14:e2} {4,14:e2} {5,12:e2}",
            "TOTAL", totalCases, totalFails, maxImpact, maxMil, maxTof));
        Console.WriteLine();

        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "tolerance: impact < {0} m, mil < {1} mrad, tof < {2} s", TolImpact, TolMil, TolTof));
        Console.WriteLine("integration steps mismatches (informational): " + _stepsMismatch);
        Console.WriteLine("stale-frame solver cases exercised: " + _staleAgeChecked);
        Console.WriteLine();

        if (Failures.Count > 0)
        {
            Console.WriteLine("failures:");
            foreach (string failure in Failures) Console.WriteLine("  " + failure);
            if (totalFails > Failures.Count) Console.WriteLine("  … 还有 " + (totalFails - Failures.Count) + " 条");
            Console.WriteLine();
        }

        bool pass = totalFails == 0;
        Console.WriteLine(pass ? "RESULT: PASS" : "RESULT: FAIL");
        return pass ? 0 : 1;
    }
}
