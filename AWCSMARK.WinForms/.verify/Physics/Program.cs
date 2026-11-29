using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using AWCSMARK.Ccip;

namespace PhysicsCheck;

/// <summary>
/// 对拍 BabyFoxSight 的 DCS 弹道积分器：同一组投放条件，比较落点/时间/速度。
/// 参考数据由 .verify/Physics/gen_ref.py 生成。
/// </summary>
internal static class Program
{
    private static int _failures;

    private static int Main()
    {
        try
        {
            string dir = AppContext.BaseDirectory;
            string refPath = Path.Combine(dir, "ref_physics.json");
            string weaponsPath = Path.Combine(dir, "Ccip", "weapons.json");
            if (!File.Exists(refPath)) { Console.WriteLine("缺少 ref_physics.json"); return 2; }
            if (!File.Exists(weaponsPath)) { Console.WriteLine("缺少 Ccip/weapons.json"); return 2; }

            WeaponDb.Load(weaponsPath);
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(refPath));
            int total = 0;
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                total++;
                string key = item.GetProperty("weapon").GetString() ?? "";
                Weapon weapon = WeaponDb.Find(key);
                if (weapon == null) { Console.WriteLine("未知武器 " + key); _failures++; continue; }

                Vec3 pos = Vec(item.GetProperty("pos"));
                Vec3 vel = Vec(item.GetProperty("vel"));
                Impact impact = CcipBallistics.Simulate(pos, vel, weapon, null, 0.0,
                    null, 0.01, 60.0, null, Atmosphere.Standard);

                double ex = item.GetProperty("x").GetDouble();
                double ez = item.GetProperty("z").GetDouble();
                double et = item.GetProperty("t").GetDouble();
                double es = item.GetProperty("speed").GetDouble();

                double dx = impact.Pos.X - ex;
                double dz = impact.Pos.Z - ez;
                double dt = impact.T - et;
                double dv = impact.Speed - es;

                string label = string.Format(CultureInfo.InvariantCulture,
                    "{0,-16} dx={1,7:F2} dz={2,7:F2} dt={3,6:F3} dv={4,7:F2}", key, dx, dz, dt, dv);
                // 参考实现本身也是近似：允许 1.5% 的距离/时间、2% 的速度（真实偏差会打印出来）
                bool ok = Math.Abs(dx) <= Math.Max(1.0, Math.Abs(ex) * 0.015)
                          && Math.Abs(dz) <= 1.0
                          && Math.Abs(dt) <= Math.Max(0.02, et * 0.015)
                          && Math.Abs(dv) <= Math.Max(0.5, Math.Abs(es) * 0.02);
                if (!ok) _failures++;
                Console.WriteLine((ok ? "OK   " : "FAIL ") + label);
            }

            Console.WriteLine();
            Console.WriteLine("cases=" + total + " failures=" + _failures);
            Console.WriteLine(_failures == 0 ? "RESULT: PASS" : "RESULT: FAIL");
            return _failures == 0 ? 0 : 1;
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
