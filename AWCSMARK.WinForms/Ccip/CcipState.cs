using System;
using System.Collections.Generic;
using System.Globalization;

namespace AWCSMARK.Ccip;

/// <summary>
/// 一帧飞机状态。字段对应 <c>milsight.state.AircraftState</c>；空字段保持 null，绝不猜。
/// </summary>
public sealed class AircraftState
{
    public int Seq;
    public double T;
    public Vec3 Pos;
    public Vec3 Vel;
    public double Pitch;
    public double Bank;
    public double Heading;
    public double? Msl;
    public double? Agl;
    public double? Ground;
    public Vec3? Fwd;
    public Vec3? Up;
    public Vec3? Right;
    public Vec3? CamPos;
    public Vec3? CamFwd;
    public Vec3? CamUp;
    public Vec3? CamRight;
    public double? CamFov;
    /// <summary>相机位置处的地形高（MS 帧第 14 字段；老脚本没有 → null）。</summary>
    public double? CamTerrain;
    public string Aircraft = "";

    /// <summary>本地收到该帧的时间（UTC）。</summary>
    public DateTime ReceivedAt = DateTime.UtcNow;

    /// <summary>速度大小 m/s（Python <c>speed</c>）。</summary>
    public double Speed => Vel.Length;

    /// <summary>帧龄 s（Python <c>age</c>，这里用墙钟 UTC）。</summary>
    public double AgeSeconds => (DateTime.UtcNow - ReceivedAt).TotalSeconds;

    /// <summary>
    /// 按速度外推 <paramref name="seconds"/> 秒：只平移位置和机载相机，姿态/速度不变。
    /// 用于补偿「导出帧率 + 定时器」带来的帧龄（10~30 ms）。
    /// </summary>
    public AircraftState Extrapolate(double seconds)
    {
        if (!(seconds > 0.0)) return this;

        var copy = (AircraftState)MemberwiseClone();
        Vec3 delta = Vel * seconds;
        copy.Pos = Pos + delta;
        if (CamPos.HasValue) copy.CamPos = CamPos.Value + delta;
        return copy;
    }

    /// <summary>
    /// 机体系 + 来源。默认 Euler（pitch/bank/heading 有文档、有单测），
    /// 只有矩阵通过单位长度 / 正交 / 航迹角校验才用矩阵。
    /// </summary>
    public (Vec3 Fwd, Vec3 Up, Vec3 Right, string Source) ValidatedBasis() => ValidatedBasis("euler");

    /// <summary>
    /// 同 <see cref="ValidatedBasis()"/>，但 <paramref name="mode"/> 为 "euler" 时永远用欧拉角；
    /// 其它值（Python 的 "auto"）才尝试矩阵并逐项校验。对应 <c>state.py:69-93</c>。
    /// </summary>
    public (Vec3 Fwd, Vec3 Up, Vec3 Right, string Source) ValidatedBasis(string mode)
    {
        (Vec3 fwd, Vec3 up, Vec3 right) = Vec3.BasisFromEuler(Pitch, Bank, Heading);
        if (mode == "euler" || !(Fwd.HasValue && Up.HasValue && Right.HasValue))
        {
            return (fwd, up, right, "euler");
        }

        Vec3 mf = Fwd.Value, mu = Up.Value, mr = Right.Value;
        (string Name, Vec3 Value)[] axes = { ("fwd", mf), ("up", mu), ("right", mr) };
        foreach ((string name, Vec3 value) in axes)
        {
            double n = value.Length;
            if (Math.Abs(n - 1.0) > 0.05)
            {
                return (fwd, up, right,
                        string.Format(CultureInfo.InvariantCulture, "euler (matrix {0} norm {1:F2})", name, n));
            }
        }

        if (Math.Abs(Vec3.Dot(mf, mu)) > 0.15 || Math.Abs(Vec3.Dot(mf, mr)) > 0.15)
        {
            return (fwd, up, right, "euler (matrix axes not orthogonal)");
        }

        if (Speed > 20.0)
        {
            double cosAngle = Vec3.Dot(mf.Normalized(), Vel.Normalized());
            cosAngle = Math.Max(-1.0, Math.Min(1.0, cosAngle));
            double off = Math.Acos(cosAngle) * (180.0 / Math.PI);
            if (off > 25.0)
            {
                return (fwd, up, right,
                        string.Format(CultureInfo.InvariantCulture,
                                      "euler (matrix fwd {0:F0} deg off flight path)", off));
            }
        }

        return (mf, mu, mr, "matrix");
    }

    /// <summary>
    /// 一行诊断文本，说明姿态矩阵是否可用（对应 Python <c>matrix_note</c>，只给界面看）。
    /// </summary>
    public string MatrixNote()
    {
        if (!(Fwd.HasValue && Up.HasValue && Right.HasValue)) return "matrix absent";
        double nf = Fwd.Value.Length;
        double nu = Up.Value.Length;
        double off = 0.0;
        if (Speed > 20.0 && nf > 1e-6)
        {
            double c = Vec3.Dot(Fwd.Value.Normalized(), Vel.Normalized());
            off = Math.Acos(Math.Max(-1.0, Math.Min(1.0, c))) * (180.0 / Math.PI);
        }
        return string.Format(CultureInfo.InvariantCulture,
                             "matrix |fwd|={0:F2} |up|={1:F2} off={2:F0}deg", nf, nu, off);
    }
}

/// <summary>低刷新率地形条带：一串 (x, z, 地面高度)。对应 <c>milsight.state.TerrainStrip</c>。</summary>
public sealed class TerrainStrip
{
    public int Seq;
    public (double X, double Z, double H)[] Samples = Array.Empty<(double, double, double)>();
}

/// <summary>
/// DCS 导出脚本的换行分隔 CSV 协议（默认 UDP 42700）：
/// <code>
/// MSH,&lt;script_version&gt;,&lt;dcs_version&gt;,&lt;api_flags&gt;
/// MSA,&lt;type_name&gt;
/// MS,&lt;seq&gt;,&lt;t&gt;,&lt;x&gt;,&lt;y&gt;,&lt;z&gt;,&lt;vx&gt;,&lt;vy&gt;,&lt;vz&gt;,&lt;pitch&gt;,&lt;bank&gt;,&lt;heading&gt;,
///    &lt;msl&gt;,&lt;agl&gt;,&lt;ground&gt;,&lt;fx&gt;,...,&lt;rz&gt;,&lt;cpx&gt;,...,&lt;crz&gt;,&lt;fov&gt;
/// MST,&lt;seq&gt;,&lt;x1&gt;,&lt;z1&gt;, &lt;h1&gt;,...
/// </code>
/// 空字段 = 飞机不发布该值，保留 null；坏行整行丢弃。
/// </summary>
public static class CcipProtocol
{
    /// <summary>MSH 帧（每次会话一次）。</summary>
    public sealed class Hello
    {
        public string ScriptVersion = "";
        public string DcsVersion = "";
        public string Flags = "";
    }

    /// <summary>MSA 帧（机型变化）。</summary>
    public sealed class AircraftChange
    {
        public string Name = "";
    }

    /// <summary>MS 帧。</summary>
    public sealed class StateFrame
    {
        public AircraftState State;
    }

    /// <summary>
    /// 解析一行；返回 <see cref="StateFrame"/> / <see cref="Hello"/> /
    /// <see cref="AircraftChange"/> / <see cref="TerrainStrip"/>，未知或坏行返回 null。
    /// </summary>
    public static object ParseLine(string line, string currentAircraft = "")
    {
        if (line == null) return null;
        line = line.Trim();
        if (line.Length == 0) return null;

        string[] parts = line.Split(',');
        string tag = parts[0];
        switch (tag)
        {
            case "MS":
                AircraftState state = ParseState(parts, currentAircraft ?? "");
                return state == null ? null : new StateFrame { State = state };

            case "MSA":
                return new AircraftChange { Name = parts.Length > 1 ? parts[1].Trim() : "" };

            case "MSH":
                return new Hello
                {
                    ScriptVersion = parts.Length > 1 ? parts[1] : "",
                    DcsVersion = parts.Length > 2 ? parts[2] : "",
                    Flags = parts.Length > 3 ? parts[3] : "",
                };

            case "MST":
                return ParseStrip(parts);

            case "ATM":
                return ParseAtmosphere(parts);

            case "MSP":
                return ParsePayload(parts);

            default:
                return null;
        }
    }

    /// <summary>解析 MS 帧的字段数组（parts[0] == "MS"）。</summary>
    public static AircraftState ParseState(string[] parts, string aircraft = "")
    {
        if (parts == null || parts.Length < 15) return null;

        double? seq = Num(parts[1]);
        double? t = Num(parts[2]);
        double? x = Num(parts[3]), y = Num(parts[4]), z = Num(parts[5]);
        double? vx = Num(parts[6]), vy = Num(parts[7]), vz = Num(parts[8]);
        if (seq == null || t == null || x == null || y == null || z == null ||
            vx == null || vy == null || vz == null)
        {
            return null;
        }

        double? pitch = Num(parts[9]);
        double? bank = Num(parts[10]);
        double? heading = Num(parts[11]);

        var state = new AircraftState
        {
            Seq = (int)seq.Value,
            T = t.Value,
            Pos = new Vec3(x.Value, y.Value, z.Value),
            Vel = new Vec3(vx.Value, vy.Value, vz.Value),
            Pitch = pitch ?? 0.0,
            Bank = bank ?? 0.0,
            Heading = heading ?? 0.0,
            Msl = Num(parts[12]),
            Agl = parts.Length > 13 ? Num(parts[13]) : null,
            Ground = parts.Length > 14 ? Num(parts[14]) : null,
            Aircraft = aircraft ?? "",
        };

        if (parts.Length >= 24)
        {
            double? fx = Num(parts[15]), fy = Num(parts[16]), fz = Num(parts[17]);
            double? ux = Num(parts[18]), uy = Num(parts[19]), uz = Num(parts[20]);
            double? rx = Num(parts[21]), ry = Num(parts[22]), rz = Num(parts[23]);
            if (fx.HasValue && fy.HasValue && fz.HasValue &&
                ux.HasValue && uy.HasValue && uz.HasValue &&
                rx.HasValue && ry.HasValue && rz.HasValue)
            {
                state.Fwd = new Vec3(fx.Value, fy.Value, fz.Value);
                state.Up = new Vec3(ux.Value, uy.Value, uz.Value);
                state.Right = new Vec3(rx.Value, ry.Value, rz.Value);
            }
        }

        if (parts.Length >= 37)
        {
            double?[] cam = new double?[14];
            int camCount = Math.Min(14, parts.Length - 24);
            for (int i = 0; i < camCount; i++) cam[i] = Num(parts[24 + i]);

            bool poseOk = true;
            for (int i = 0; i < 12; i++)
            {
                if (!cam[i].HasValue)
                {
                    poseOk = false;
                    break;
                }
            }
            if (poseOk)
            {
                state.CamPos = new Vec3(cam[0].Value, cam[1].Value, cam[2].Value);
                state.CamFwd = new Vec3(cam[3].Value, cam[4].Value, cam[5].Value);
                state.CamUp = new Vec3(cam[6].Value, cam[7].Value, cam[8].Value);
                state.CamRight = new Vec3(cam[9].Value, cam[10].Value, cam[11].Value);
                state.CamFov = cam[12];
                // 第 14 字段（新脚本才有）：相机位置处的地形高，F10 取点用
                state.CamTerrain = cam[13];
            }
        }

        return state;
    }

    /// <summary>MSP 帧：当前挂载（LoGetPayloadInfo）。</summary>
    public sealed class PayloadFrame
    {
        public int Seq;
        public string Aircraft = "";
        public (string Clsid, int Count)[] Stations = Array.Empty<(string, int)>();
    }

    /// <summary>解析 MST 帧的字段数组（parts[0] == "MST"）。</summary>
    public static TerrainStrip ParseStrip(string[] parts)
    {
        if (parts == null || parts.Length < 5) return null;

        double? seq = Num(parts[1]);
        int bodyLength = parts.Length - 2;
        var samples = new List<(double X, double Z, double H)>();

        for (int i = 0; i < bodyLength - 2; i += 3)
        {
            double? x = Num(parts[2 + i]);
            double? z = Num(parts[2 + i + 1]);
            double? h = Num(parts[2 + i + 2]);
            if (x == null || z == null || h == null) continue;   // 坏三元组跳过
            samples.Add((x.Value, z.Value, h.Value));
        }

        if (samples.Count == 0) return null;
        return new TerrainStrip { Seq = (int)(seq ?? 0.0), Samples = samples.ToArray() };
    }

    /// <summary>空字段 → null；无法解析或非有限值 → null。</summary>
    /// <summary>ATM 帧：任务大气（QNH / 地表温度 / 气压）。</summary>
    public sealed class AtmosphereFrame
    {
        public int Seq;
        public double? QnhPa;
        public double? TemperatureK;
        public double? PressurePa;
        public double? HeightM;
        public string Source = "";

        public Atmosphere Build()
        {
            double qnh = QnhPa ?? 101325.0;
            double temp = TemperatureK ?? 288.15;
            if (TemperatureK.HasValue && HeightM.HasValue)
            {
                temp = TemperatureK.Value + Atmosphere.Lapse * HeightM.Value;
            }
            return Atmosphere.FromMission(qnh, temp,
                string.IsNullOrEmpty(Source) ? "mission" : Source);
        }
    }

    private static AtmosphereFrame ParseAtmosphere(string[] parts)
    {
        if (parts == null || parts.Length < 3) return null;
        var frame = new AtmosphereFrame
        {
            Seq = (int)(Num(parts[1]) ?? 0.0),
            QnhPa = parts.Length > 2 ? Num(parts[2]) : null,
            TemperatureK = parts.Length > 3 ? Num(parts[3]) : null,
            PressurePa = parts.Length > 4 ? Num(parts[4]) : null,
            HeightM = parts.Length > 5 ? Num(parts[5]) : null,
            Source = parts.Length > 6 ? parts[6].Trim() : "",
        };
        if (frame.QnhPa == null && frame.TemperatureK == null) return null;
        return frame;
    }

    /// <summary>MSP,seq,aircraft,clsid|count,...</summary>
    private static PayloadFrame ParsePayload(string[] parts)
    {
        if (parts == null || parts.Length < 4) return null;
        var frame = new PayloadFrame
        {
            Seq = (int)(Num(parts[1]) ?? 0.0),
            Aircraft = parts[2].Trim(),
        };
        var stations = new List<(string, int)>();
        for (int i = 3; i < parts.Length; i++)
        {
            string field = parts[i].Trim();
            if (field.Length == 0) continue;
            int bar = field.LastIndexOf('|');
            if (bar <= 0) continue;
            string clsid = field.Substring(0, bar).Trim();
            if (!int.TryParse(field.Substring(bar + 1), NumberStyles.Integer,
                              CultureInfo.InvariantCulture, out int count) || count <= 0)
            {
                continue;
            }
            stations.Add((clsid, count));
        }
        frame.Stations = stations.ToArray();
        return frame;
    }

    /// <summary>空字段 → null；无法解析或非有限值 → null。</summary>
    private static double? Num(string text)
    {
        if (text == null) return null;
        string trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) return null;
        if (!double.IsFinite(value)) return null;
        return value;
    }
}
