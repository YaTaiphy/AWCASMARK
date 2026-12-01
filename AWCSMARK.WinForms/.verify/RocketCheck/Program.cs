using System;
using System.Globalization;
using System.IO;
using AWCSMARK.Ccip;

namespace RocketCheck;

/// <summary>火箭 wfmnurs 对照：同一条件（900 m、250 m/s、水平、2 m 管段）。</summary>
internal static class Program
{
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

        var cases = new (string Key, double RefX, double RefT)[]
        {
            ("SNEB-68", 9614.72, 13.553),
            ("S-8KOM", 12604.02, 13.553),
        };

        int fail = 0;
        foreach ((string key, double refX, double refT) in cases)
        {
            Weapon weapon = WeaponDb.Find(key);
            if (weapon == null) { Console.WriteLine("未知武器 " + key); fail++; continue; }
            Impact impact = CcipShot.Rocket(state, weapon, null, 0.0, Atmosphere.Standard, null);
            double dx = impact.Pos.X - refX;
            double dt = impact.T - refT;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-10} x={1,9:F2} ref={2,9:F2} dx={3,8:F2} dt={4,6:F3}", key, impact.Pos.X, refX, dx, dt));
            if (Math.Abs(dx) > 150.0) fail++;
        }
        Console.WriteLine(fail == 0 ? "RESULT: CLOSE" : "RESULT: FAR");
        return fail == 0 ? 0 : 1;
    }
}
