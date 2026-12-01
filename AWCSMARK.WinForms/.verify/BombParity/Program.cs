using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AWCSMARK.Ccip;

namespace BombParity;

/// <summary>
/// 全量炸弹/火箭对照：同一投放条件（1500 m、250 m/s），C# 积分器 vs BabyFoxSight 的 DCS 积分器。
/// 基线由 gen_all.py 生成。
/// </summary>
internal static class Program
{
    private static int Main()
    {
        try
        {
            string dir = AppContext.BaseDirectory;
            string refPath = Path.Combine(dir, "ref_all.json");
            string weaponsPath = Path.Combine(dir, "Ccip", "weapons.json");
            if (!File.Exists(refPath)) { Console.WriteLine("缺少 ref_all.json（先跑 gen_all.py）"); return 2; }
            if (!File.Exists(weaponsPath)) { Console.WriteLine("缺少 Ccip/weapons.json"); return 2; }

            WeaponDb.Load(weaponsPath);
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(refPath));

            var rows = new List<(string Key, double Dx, double Dt, double Ref)>();
            int total = 0, fail = 0;
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                total++;
                string key = item.GetProperty("weapon").GetString() ?? "";
                Weapon weapon = WeaponDb.Find(key);
                if (weapon == null) { Console.WriteLine("未知武器 " + key); fail++; continue; }

                Vec3 pos = Vec(item.GetProperty("pos"));
                Vec3 vel = Vec(item.GetProperty("vel"));
                Impact impact = CcipBallistics.Simulate(pos, vel, weapon, null, 0.0,
                    null, 0.01, 120.0, null, Atmosphere.Standard);

                double ex = item.GetProperty("x").GetDouble();
                double et = item.GetProperty("t").GetDouble();
                double dx = impact.Pos.X - ex;
                double dt = impact.T - et;
                double tol = Math.Max(2.0, Math.Abs(ex) * 0.015);
                bool ok = Math.Abs(dx) <= tol && Math.Abs(dt) <= Math.Max(0.02, et * 0.015);
                if (!ok) fail++;
                rows.Add((key, dx, dt, ex));
            }

            var ordered = rows.OrderByDescending(r => Math.Abs(r.Dx)).ToList();
            var sb = new StringBuilder();
            sb.AppendLine("cases=" + total + " failures=" + fail);
            sb.AppendLine("最差 20 条（dx 正 = 我们飞得更远）:");
            foreach (var row in ordered.Take(20))
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-28} dx={1,8:F1} m  dt={2,6:F2} s  ref={3,8:F1} m", row.Key, row.Dx, row.Dt, row.Ref));
            }
            File.WriteAllText(Path.Combine(dir, "bomb_parity.txt"), sb.ToString(), Encoding.UTF8);
            Console.Write(sb.ToString());
            Console.WriteLine(fail == 0 ? "RESULT: PASS" : "RESULT: FAIL");
            return fail == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("EXCEPTION: " + ex);
            return 3;
        }
    }

    private static Vec3 Vec(JsonElement array) => new Vec3(
        array[0].GetDouble(), array[1].GetDouble(), array[2].GetDouble());
}
