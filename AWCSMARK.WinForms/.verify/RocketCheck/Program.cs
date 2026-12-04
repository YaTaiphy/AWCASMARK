using System;
using System.Globalization;
using System.IO;
using AWCSMARK.Ccip;

namespace RocketCheck;

/// <summary>
/// 火箭 wfmnurs 对照：同一条件（900 m、250 m/s、水平、2 m 管段）。
///
/// 参考值来源：BabyFoxSight <c>ballistics_dcs.simulate_wfmnurs</c>，
/// 条件 = 高度 900 m AGL、速度 250 m/s 水平、无风、tube_s = 2.0（rail_open=false 的发射管段）。
/// 我们的实现（CcipShot.Rocket，6DOF 风标姿态）对齐后残差约 +5 m / +10 m，
/// 所以容差取 30 m —— 比原来的 150 m 更严，弹道一旦漂移会立刻报警。
/// 只比落点沿航迹距离：这才是准心距离误差的直接来源；飞行时间差异会体现在这里。
/// </summary>
internal static class Program
{
    private const double ToleranceM = 30.0;

    private static int Main()
    {
        string weapons = Path.Combine(AppContext.BaseDirectory, "Ccip", "weapons.json");
        if (!File.Exists(weapons)) { Console.WriteLine("缺少 weapons.json"); return 2; }
        WeaponDb.Load(weapons);

        var state = new AircraftState
        {
            Pos = new Vec3(0.0, 900.0, 0.0),
            Vel = new Vec3(250.0, 0.0, 0.0),
            Agl = 900.0,
            Msl = 900.0,
            Ground = 0.0,
        };

        var cases = new (string Key, double RefX)[]
        {
            ("SNEB-68", 6477.49),
            ("S-8KOM", 6091.03),
        };

        int fail = 0;
        foreach ((string key, double refX) in cases)
        {
            Weapon weapon = WeaponDb.Find(key);
            if (weapon == null) { Console.WriteLine("未知武器 " + key); fail++; continue; }
            Impact impact = CcipShot.Rocket(state, weapon, null, 0.0, Atmosphere.Standard, null);
            double dx = impact.Pos.X - refX;
            double pct = refX != 0.0 ? dx / refX * 100.0 : 0.0;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-10} x={1,9:F2} ref={2,9:F2} dx={3,8:F2} ({4,6:F2}%) t={5,6:F2}s tol={6:F0}m",
                key, impact.Pos.X, refX, dx, pct, impact.T, ToleranceM));
            if (Math.Abs(dx) > ToleranceM) fail++;
        }
        Console.WriteLine(fail == 0 ? "RESULT: CLOSE" : "RESULT: FAR");
        return fail == 0 ? 0 : 1;
    }
}
