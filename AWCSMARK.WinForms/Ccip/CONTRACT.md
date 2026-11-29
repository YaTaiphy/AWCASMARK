# CCIP 移植契约（C# 侧对外 API）

> 这是 `AWCSMARK.WinForms/Ccip/` 的公共契约。UI/叠加层按此调用；实现方不要改签名，
> 需要新增成员可以，但不要改已有成员的名字/类型。

## 命名空间

`AWCSMARK.Ccip`

## 类型

```csharp
public readonly struct Vec3
{
    public double X, Y, Z;
    public Vec3(double x, double y, double z);
    public static Vec3 operator +(Vec3 a, Vec3 b);
    public static Vec3 operator -(Vec3 a, Vec3 b);
    public static Vec3 operator *(Vec3 a, double k);
    public static double Dot(Vec3 a, Vec3 b);
    public double Length { get; }
    public Vec3 Normalized();
    public bool IsFinite { get; }
    public static Vec3 Lerp(Vec3 a, Vec3 b, double t);
}

public static class CcipAtmos
{
    public static double Temperature(double altM);
    public static double Pressure(double altM);
    public static double Density(double altM);
    public static double SpeedOfSound(double altM);
}

public sealed class Weapon
{
    public string Key, Kind, Display, Status, Notes;   // Kind: bomb/gun/rocket
    public double Mass, Caliber, DragScale;
    public double[] Cx;                                 // 5 个系数
    public double? ChuteOpenDelay;                      // null = 无伞
    public double ChuteCxFactor, ChuteDragArea;
    public double BurnTime, BurnDv, MuzzleVelocity, BoreOffsetM;
    public double Area { get; }                         // π/4·caliber²
    public bool IsRocket { get; }
    public bool IsBomb { get; }
}

public static class WeaponDb
{
    /// <summary>从嵌入资源 Ccip.weapons.json 载入；overridePath 非空且存在时优先。</summary>
    public static IReadOnlyList<Weapon> Load(string overridePath = null);
    public static Weapon Find(string key);              // 大小写/连字符不敏感
}

public sealed class AircraftState
{
    public int Seq; public double T;
    public Vec3 Pos, Vel;
    public double Pitch, Bank, Heading;
    public double? Msl, Agl, Ground;
    public Vec3? Fwd, Up, Right;
    public Vec3? CamPos, CamFwd, CamUp, CamRight;
    public double? CamFov;
    public string Aircraft;
    public DateTime ReceivedAt;                          // 本地收到时间
    public double Speed { get; }
    public double AgeSeconds { get; }                    // (UtcNow - ReceivedAt)
    public (Vec3 Fwd, Vec3 Up, Vec3 Right, string Source) ValidatedBasis();
}

public sealed class TerrainStrip
{
    public int Seq;
    public (double X, double Z, double H)[] Samples;
}

public sealed class TerrainField
{
    public double? FlatHeight { get; }
    public (double X, double Z, double H)[] Samples { get; }
    public string Mode { get; }                          // strip / flat / none
    public void UpdateFlat(double? height);
    public void UpdateStrip((double X, double Z, double H)[] samples, int seq = 0);
    public double? GroundAt(double x, double z);
}

public sealed class Impact
{
    public bool Hit;
    public Vec3 Pos;
    public double T, Speed;
    public int Steps;
    public double MaxMach;
}

public sealed class CcipSolution
{
    public bool Valid;
    public string Reason;                                // 空串表示 valid
    public Weapon Weapon;
    public Impact Impact;
    public double Mil, Tof, GroundRange, SlantRange;
    public string BasisSource;
    public string[] Warnings;
}

public static class CcipBallistics
{
    public static double MachDragFactor(double mach, double[] cx);
    public static Impact Simulate(Vec3 pos, Vec3 vel, Weapon weapon,
                                  Func<double, double, double?> ground = null,
                                  double? flatGround = null,
                                  Vec3? thrustDir = null,
                                  double dt = 0.01, double maxTime = 120.0);
    public static double DepressionMrad(Vec3 releasePos, Vec3 impactPos, Vec3 fwd, Vec3 up);
}

public static class CcipSolver
{
    public static CcipSolution Solve(AircraftState state, Weapon weapon, TerrainField terrain,
                                     double dt = 0.01);
}

public sealed class CcipCamera
{
    public Vec3 Pos, Fwd, Up, Right;
    public double FovDeg;
    public bool FovIsHorizontal;
    public string Source;                                // manual / none
    public bool Usable { get; }
    /// <summary>手动 FOV 优先（本产品只用填的值）；位姿仍来自游戏。</summary>
    public static CcipCamera FromState(AircraftState state, double manualFovDeg);
    public (double X, double Y)? Project(Vec3 world, int width, int height);
    public bool InView(double px, double py, int width, int height);
}

public static class CcipProtocol
{
    /// <summary>解析一行；返回 StateFrame / Hello / AircraftChange / TerrainStrip，未知返回 null。</summary>
    public static object ParseLine(string line, string currentAircraft = "");
    public sealed class Hello { public string ScriptVersion, DcsVersion, Flags; }
    public sealed class AircraftChange { public string Name; }
    public sealed class StateFrame { public AircraftState State; }
}
```

## 行为要求

- 全部浮点解析/格式化用 `CultureInfo.InvariantCulture`；空字段 → `null`，绝不猜。
- `ValidatedBasis` 与 Python 一致：默认 Euler，只有矩阵通过单位长度/正交/航迹角校验才用矩阵。
- 相机：`FromState` 只用 `manualFovDeg`（本产品的手填 FOV），位姿从 `CamPos/CamFwd/CamUp/CamRight` 取；位姿缺失 → `Usable=false`。
- `Simulate` 的 RK4、开伞（CdA 优先于倍数）、机炮膛口偏移、火箭推力段，逐行对齐 `F:\milsight\milsight\ballistics.py`。
- 无地面基准（`FlatHeight==null` 且 `Samples` 为空且 `Ground==null`）→ 求解失败，原因包含 "ground"。
- 帧龄 > 1.0 s → 失败，原因 "no fresh export frame"。
- 速度 < 15 m/s → 失败；|pitch| > 80° → 失败；AGL < 5 m → 失败。

## 离线对拍（必须做）

用 `F:\milsight\.venv\Scripts\python.exe` 跑 Python 参考实现，生成固定用例 JSON；
C# 用同一批用例跑，比较 `valid/mil/落点/tof`。容差：落点 < 0.05 m、mil < 0.05 mrad、tof < 0.01 s。
用例要覆盖：炸弹（Mk-82 / SAMP-400 LD / SAMP-400 HD / Mk-82 Snakeye）、高度 200~3000 m、
速度 150~300 m/s、俯仰 -30~10°、平地/无地面/地形条带；以及协议解析（空字段、坏行、相机缺失）。

对拍工程放 `AWCSMARK.WinForms/.verify/CcipParity/`，Python 参考脚本也放那里；
最终报告要给出：用例数、最大误差、哪些用例未通过（应为 0）。
