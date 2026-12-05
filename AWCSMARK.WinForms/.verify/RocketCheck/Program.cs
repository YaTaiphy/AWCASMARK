using System;
using System.Globalization;
using System.IO;
using AWCSMARK.Ccip;

namespace RocketCheck;

/// <summary>
/// 火箭 wfmnurs 对照：同一条件（900 m、250 m/s、水平、发射管段按各弹 tube_s）。
///
/// 参考值来源：BabyFoxSight <c>ballistics_dcs.simulate_wfmnurs</c>，输入用**游戏原始数据**
/// （predefined_fm/engine 导出，2026-12-05；火箭用 cx0 + 正确质量，不再用 5 参数拟合）。
/// 我们自己的 6DOF（CcipShot.Rocket）与 wfmnurs 仍有约 0.7–0.9% 的落点差（管段/姿态细节），
/// 所以容差取 ref 的 1.5%（最低 30 m）：只用于回归报警，不追求逐米一致。
/// 只比落点沿航迹距离：这才是准心距离误差的直接来源。
/// </summary>
internal static class Program
{
    private const double TolerancePct = 0.015;
    private const double ToleranceMinM = 30.0;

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

        // 参考值 = wfmnurs + 游戏原始数据（cx0 / 正确质量）。见文件头说明。
        var cases = new (string Key, double RefX)[]
        {
            ("SNEB-68", 6430.37),
            ("S-8KOM", 6048.43),
        };

        int fail = 0;
        foreach ((string key, double refX) in cases)
        {
            Weapon weapon = WeaponDb.Find(key);
            if (weapon == null) { Console.WriteLine("未知武器 " + key); fail++; continue; }
            Impact impact = CcipShot.Rocket(state, weapon, null, 0.0, Atmosphere.Standard, null);
            double dx = impact.Pos.X - refX;
            double pct = refX != 0.0 ? dx / refX * 100.0 : 0.0;
            double tol = Math.Max(ToleranceMinM, Math.Abs(refX) * TolerancePct);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-10} x={1,9:F2} ref={2,9:F2} dx={3,8:F2} ({4,6:F2}%) t={5,6:F2}s tol={6:F0}m",
                key, impact.Pos.X, refX, dx, pct, impact.T, tol));
            if (Math.Abs(dx) > tol) fail++;
        }
        Console.WriteLine(fail == 0 ? "RESULT: CLOSE" : "RESULT: FAR");
        return fail == 0 ? 0 : 1;
    }
}
