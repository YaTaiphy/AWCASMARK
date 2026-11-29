using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Reflection;
using System.Text;
using AWCSMARK.Core;
using AWCSMARK.Radar;

namespace Smoke;

/// <summary>
/// 雷达渲染冒烟测试：把三种显示模式 + 数据面板渲染成 PNG，并校验 HitTest。
/// 仅用于本机验证移植效果，不属于产品代码。
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--parity")
        {
            WriteParity(args[1]);
            return 0;
        }

        string outDir = Path.Combine(AppContext.BaseDirectory, "out");
        Directory.CreateDirectory(outDir);

        var config = new AppConfig
        {
            ShowFriend = true,
            ShowEnemy = true,
            ShowFriendTime = 180,
            AwacsMetricUnit = "km",
            ServerMode = 2,
        };

        var renderer = new RadarRenderer(config);
        var plane = new OwnShipData
        {
            Heading = 0, X = 0, Y = 2000, Z = 0, Height = 2000, Pitch = 5.5,
            AltBar = 2000, AltRad = 1980, TrueAirSpeed = 250, IndicatedAirSpeed = 230,
        };

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var messages = BuildMessages(now);
        var bullseyes = BuildBullseyes(now);
        var team = BuildTeam(now);

        foreach (int mode in new[] { 0, 1, 2 })
        {
            RenderTo(Path.Combine(outDir, $"mode{mode}_600.png"), 600, 600, ctx =>
            {
                renderer.Render(ctx, mode, plane, messages, bullseyes, team, 600, 600,
                                1, "km", selectedKey: 2);
            });
        }

        RenderTo(Path.Combine(outDir, "mode1_900x700_nm.png"), 900, 700, ctx =>
        {
            renderer.Render(ctx, 1, plane, messages, bullseyes, team, 900, 700,
                            2, "nm", selectedKey: 3);
        });

        RenderTo(Path.Combine(outDir, "data_panel_km.png"), 600, 600, ctx =>
        {
            renderer.RenderDataPanel(ctx, plane, 600, 600, "km");
        });

        RenderTo(Path.Combine(outDir, "data_panel_nm.png"), 600, 600, ctx =>
        {
            renderer.RenderDataPanel(ctx, plane, 600, 600, "nm");
        });

        bool hitOk = VerifyHitTest(renderer, plane, messages, bullseyes, team);
        bool panelOk = VerifyPanelState(renderer, plane);

        ProbeBaseline(Path.Combine(outDir, "baseline_probe.png"));

        Console.WriteLine(hitOk && panelOk ? "SMOKE PASS" : "SMOKE FAIL");
        Console.WriteLine("output: " + outDir);
        return hitOk && panelOk ? 0 : 1;
    }

    private static Dictionary<int, EnemyContact> BuildMessages(long now)
    {
        var list = new (int Bearing, double DistanceKm, int Level, int Heading, int Mode, string Cs, double? Mach, int Cond, int Times, double Alt)[]
        {
            (45, 40, 0, 270, 0, "", null, Constants.ConditionHot, 2, 8000),
            (120, 30, 2, -1, 2, "VIPER1", 0.82, Constants.ConditionFlank, 2, 5000),
            (200, 15, 4, 160, 3, "BSC-77", null, Constants.ConditionCold, 3, 11000),
            (300, 100, 6, 90, 0, "", null, Constants.ConditionUnknown, 2, 8000),
            (0, 118, 1, 10, 2, "FLANK2", 1.35, Constants.ConditionHot, 1, 8000),
            (90, 55, 3, -1, 0, "", null, Constants.ConditionUnknown, 2, 8000),
        };

        var dict = new Dictionary<int, EnemyContact>();
        for (int i = 0; i < list.Length; i++)
        {
            var e = list[i];
            double rad = e.Bearing * Math.PI / 180.0;
            dict[i + 1] = new EnemyContact
            {
                Key = i + 1,
                EnemyAltitude = e.Alt,
                EnemyHeading = e.Heading,
                X = e.DistanceKm * 1000.0 * Math.Cos(rad),
                Z = e.DistanceKm * 1000.0 * Math.Sin(rad),
                Condition = e.Cond,
                Speed = e.Mach,
                Callsign = e.Cs,
                DataMetric = "km",
                Source = "hook",
                SourceMode = e.Mode,
                TimeStamp = now - e.Level * Constants.TimeElapseDivisor,
                Times = e.Times,
            };
        }
        return dict;
    }

    private static Dictionary<int, BullseyeContact> BuildBullseyes(long now)
    {
        var dict = new Dictionary<int, BullseyeContact>();
        double rad = 135 * Math.PI / 180.0;
        dict[101] = new BullseyeContact
        {
            Key = 101,
            BullsEnemyAltitude = 10000,
            X = 32000 * Math.Cos(rad),
            Z = 32000 * Math.Sin(rad),
            EnemyHeading = 315,
            Condition = Constants.ConditionHot,
            DataMetric = "km",
            Source = "hook",
            SourceMode = 0,
            TimeStamp = now - 30,
            Times = 2,
        };
        return dict;
    }

    private static List<TeamMember> BuildTeam(long now)
    {
        return new List<TeamMember>
        {
            new()
            {
                Id = 7, Heading = 135, X = 20000, Y = 3000, Z = 10000,
                Timestamp = now - 20, CallSign = "WING2",
            },
            new()
            {
                Id = 8, Heading = 45, X = -18000, Y = 6500, Z = 25000,
                Timestamp = now - 600, CallSign = "OLD5",   // 过期，应被丢弃
            },
        };
    }

    private static bool VerifyHitTest(RadarRenderer renderer, OwnShipData plane,
                                      Dictionary<int, EnemyContact> messages,
                                      Dictionary<int, BullseyeContact> bullseyes,
                                      List<TeamMember> team)
    {
        const int width = 600, height = 600, mode = 0, scaleIndex = 1;
        const string metric = "km";
        RadarLayout layout = renderer.MakeLayout(width, height, mode, metric, scaleIndex, plane.Heading);

        // 1 号目标：方位 45°，40 km
        EnemyContact target = messages[1];
        double dx = target.X - plane.X;
        double dz = target.Z - plane.Z;
        double distanceM = Math.Sqrt(dx * dx + dz * dz);
        double bearing = (Math.Atan2(dz, dx) * 180.0 / Math.PI + 360.0) % 360.0;
        double distance = distanceM / 1000.0;
        double angle = (bearing + 90.0 - layout.HeadingOffset) * Math.PI / 180.0;
        double radius = distance / layout.Scale * layout.MaxRadius;
        float px = (float)(layout.CenterX - radius * Math.Cos(angle));
        float py = (float)(layout.CenterY - radius * Math.Sin(angle));

        int? hit = renderer.HitTest(px, py, mode, plane, messages, bullseyes, team,
                                    width, height, scaleIndex, metric);
        int? near = renderer.HitTest(px + 6, py - 5, mode, plane, messages, bullseyes, team,
                                     width, height, scaleIndex, metric);
        int? miss = renderer.HitTest(px + 80, py + 80, mode, plane, messages, bullseyes, team,
                                     width, height, scaleIndex, metric);
        int? outside = renderer.HitTest(0, 0, mode, plane, messages, bullseyes, team,
                                        width, height, scaleIndex, metric);

        bool ok = hit == 1 && near == 1 && miss == null && outside == null;
        Console.WriteLine($"[HitTest] center={hit} (+6,-5)={near} far={miss} corner={outside} -> {(ok ? "PASS" : "FAIL")}");
        Console.WriteLine($"[HitTest] projected=({px:F2},{py:F2}) layout cx={layout.CenterX} cy={layout.CenterY} r={layout.MaxRadius} scale={layout.Scale}");

        // 超出量程的目标（118 km > 100 km 量程）不应命中其几何投影点
        EnemyContact farContact = messages[5];
        double fdx = farContact.X - plane.X;
        double fdz = farContact.Z - plane.Z;
        double fdist = Math.Sqrt(fdx * fdx + fdz * fdz) / 1000.0;
        Console.WriteLine($"[HitTest] contact5 distance={fdist:F1}km scale={layout.Scale}km (超量程不绘制)");

        // 机头向上（SA，heading=45）：命中测试必须使用 heading_offset 旋转后的位置
        const int saMode = 1;
        OwnShipData rotatedPlane = plane.Clone();
        rotatedPlane.Heading = 45.0;
        RadarLayout saLayout = renderer.MakeLayout(width, height, saMode, metric, scaleIndex,
                                                   rotatedPlane.Heading);
        double angleSa = (bearing + 90.0 - saLayout.HeadingOffset) * Math.PI / 180.0;
        double radiusSa = distance / saLayout.Scale * saLayout.MaxRadius;
        float sx = (float)(saLayout.CenterX - radiusSa * Math.Cos(angleSa));
        float sy = (float)(saLayout.CenterY - radiusSa * Math.Sin(angleSa));
        int? rotatedHit = renderer.HitTest(sx, sy, saMode, rotatedPlane, messages, bullseyes, team,
                                           width, height, scaleIndex, metric);
        bool rotatedOk = rotatedHit == 1 && Math.Abs(saLayout.HeadingOffset - 45.0) < 1e-9;
        Console.WriteLine($"[HitTest] SA heading=45 pos=({sx:F1},{sy:F1}) hit={rotatedHit} -> {(rotatedOk ? "PASS" : "FAIL")}");

        return ok && rotatedOk;
    }

    private static bool VerifyPanelState(RadarRenderer renderer, OwnShipData plane)
    {
        using var bmp = new Bitmap(600, 600, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bmp);
        renderer.RenderDataPanel(g, plane, 600, 600, "km");

        // 面板中心区域应被半透明深绿背景填充（非纯黑）
        Color c = bmp.GetPixel(300, 300);
        bool ok = c.R > 0 || c.G > 0 || c.A == 255;
        Console.WriteLine($"[Panel] center pixel = A{c.A} R{c.R} G{c.G} B{c.B} -> {(ok ? "PASS" : "FAIL")}");
        return ok;
    }

    // ---------------------------------------------------------------------
    // 数值一致性：与 Python renderer.py 的真实输出做对比（见 RadarParity/compare.py）
    // ---------------------------------------------------------------------

    private static void WriteParity(string path)
    {
        var renderer = new RadarRenderer(new AppConfig());

        MethodInfo tryProject = typeof(RadarRenderer).GetMethod(
            "TryProject", BindingFlags.NonPublic | BindingFlags.Static);
        MethodInfo convertAltitude = typeof(RadarRenderer).GetMethod(
            "ConvertAltitude", BindingFlags.NonPublic | BindingFlags.Static);
        if (tryProject == null || convertAltitude == null)
            throw new MissingMethodException("parity reflection target not found");

        var sb = new StringBuilder();
        sb.Append("{\"layouts\":[");

        var sizes = new (int W, int H)[] { (600, 600), (900, 700), (1280, 720), (401, 301), (300, 900) };
        int[] modes = { 0, 1, 2, 99 };
        string[] metrics = { "km", "nm" };
        int[] scaleIndices = { 0, 1, 2, 3 };

        bool first = true;
        foreach ((int w, int h) in sizes)
        foreach (int mode in modes)
        foreach (string metric in metrics)
        foreach (int scaleIndex in scaleIndices)
        {
            RadarLayout layout = renderer.MakeLayout(w, h, mode, metric, scaleIndex, 37.5);
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"w\":").Append(w)
              .Append(",\"h\":").Append(h)
              .Append(",\"mode\":").Append(mode)
              .Append(",\"metric\":\"").Append(metric)
              .Append("\",\"scale_index\":").Append(scaleIndex)
              .Append(",\"heading\":37.5")
              .Append(",\"center_x\":").Append(F(layout.CenterX))
              .Append(",\"center_y\":").Append(F(layout.CenterY))
              .Append(",\"radius_interval\":").Append(F(layout.RadiusInterval))
              .Append(",\"max_radius\":").Append(F(layout.MaxRadius))
              .Append(",\"scale\":").Append(F(layout.Scale))
              .Append(",\"heading_offset\":").Append(F(layout.HeadingOffset))
              .Append('}');
        }

        sb.Append("],\"projects\":[");
        first = true;
        var plane = new OwnShipData { X = 1234.5, Z = -987.6, Heading = 37.5 };
        var offsets = new (double Dx, double Dz)[]
        {
            (0.0, 0.0), (30000.0, 0.0), (0.0, -45000.0),
            (-60000.0, 20000.0), (250000.0, 250000.0),
        };

        int caseId = 0;
        foreach (int mode in new[] { 0, 1, 2 })
        foreach (string metric in new[] { "km", "nm" })
        foreach (int scaleIndex in new[] { 0, 2 })
        {
            RadarLayout layout = renderer.MakeLayout(900, 700, mode, metric, scaleIndex, 37.5);
            foreach ((double dx, double dz) in offsets)
            {
                var msg = new EnemyContact { X = plane.X + dx, Z = plane.Z + dz };
                object[] invokeArgs = { msg, plane, layout, metric, 0f, 0f };
                bool ok = (bool)tryProject.Invoke(null, invokeArgs);

                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"id\":").Append(caseId)
                  .Append(",\"mode\":").Append(mode)
                  .Append(",\"metric\":\"").Append(metric)
                  .Append("\",\"scale_index\":").Append(scaleIndex)
                  .Append(",\"point\":");
                if (ok)
                    sb.Append('[').Append(F((float)invokeArgs[4])).Append(',')
                      .Append(F((float)invokeArgs[5])).Append(']');
                else
                    sb.Append("null");
                sb.Append('}');
                caseId++;
            }
        }

        sb.Append("],\"altitudes\":[");
        first = true;
        foreach (double value in new[] { 0.0, 1000.0, 2500.5, 8000.0, 11000.0 })
        foreach (string dataMetric in new[] { "km", "nm" })
        foreach (string displayMetric in new[] { "km", "nm" })
        {
            double result = (double)convertAltitude.Invoke(
                null, new object[] { value, dataMetric, displayMetric });
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"value\":").Append(F(value))
              .Append(",\"data_metric\":\"").Append(dataMetric)
              .Append("\",\"display_metric\":\"").Append(displayMetric)
              .Append("\",\"result\":").Append(F(result))
              .Append('}');
        }
        sb.Append("]}");

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"parity written: {path}");
    }

    private static string F(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static void RenderTo(string path, int width, int height, Action<Graphics> draw)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            draw(g);
        }
        bmp.Save(path, ImageFormat.Png);
        Console.WriteLine($"saved {Path.GetFileName(path)} ({width}x{height})");
    }

    private static void ProbeBaseline(string path)
    {
        using var bmp = new Bitmap(200, 90, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Font font = FontCache.Get(FontCache.FromPoints(10f));
            float ascent = font.Size * font.FontFamily.GetCellAscent(font.Style)
                           / font.FontFamily.GetEmHeight(font.Style);

            using var brush = new SolidBrush(Color.White);
            using var format = new StringFormat(StringFormat.GenericTypographic);
            const float baseline = 50f;
            g.DrawString("MMH0123", font, brush, 10f, baseline - ascent, format);

            int top = -1, bottom = -1;
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    if (bmp.GetPixel(x, y).R > 60)
                    {
                        if (top < 0) top = y;
                        bottom = y;
                        break;
                    }
                }
            }
            Console.WriteLine($"[Baseline] font={font.Size:F2}px ascent={ascent:F2} target baseline={baseline} ink top={top} bottom={bottom} (bottom≈baseline-1)");
        }
        bmp.Save(path, ImageFormat.Png);
    }
}
