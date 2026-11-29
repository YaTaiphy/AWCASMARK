using System.Globalization;
using System.Text;
using AWCSMARK.Core;
using AWCSMARK.Dcs;

internal static class SmokeProgram
{
    private static readonly List<string> Lines = new();

    private static void P(params object[] parts)
    {
        Lines.Add(string.Join(" ", parts.Select(p => Convert.ToString(p, CultureInfo.InvariantCulture))));
    }

    private static string F9(double v) => v.ToString("F9", CultureInfo.InvariantCulture);

    private static string Keys(IEnumerable<int> keys) => string.Join(",", keys.OrderBy(k => k));

    private static void DumpEnemy(IDictionary<int, EnemyContact> dic, bool withSpeed)
    {
        foreach (int key in dic.Keys.OrderBy(k => k))
        {
            EnemyContact e = dic[key];
            if (withSpeed)
            {
                P("entry", key, F9(e.EnemyAltitude), e.EnemyHeading, F9(e.X), F9(e.Z),
                    e.Condition, F9(e.Speed ?? 0.0), e.Callsign, e.DataMetric, e.Source,
                    e.SourceMode, e.TimeStamp, e.Times);
            }
            else
            {
                P("entry", key, F9(e.EnemyAltitude), e.EnemyHeading, F9(e.X), F9(e.Z),
                    e.Condition, e.DataMetric, e.Source, e.SourceMode, e.TimeStamp, e.Times);
            }
        }
    }

    private static void DumpBullseye(IDictionary<int, BullseyeContact> dic)
    {
        foreach (int key in dic.Keys.OrderBy(k => k))
        {
            BullseyeContact e = dic[key];
            P("entry", key, F9(e.BullsEnemyAltitude), e.EnemyHeading, F9(e.X), F9(e.Z),
                e.Condition, e.DataMetric, e.Source, e.SourceMode, e.TimeStamp, e.Times);
        }
    }

    private static void Main()
    {
        var cs = new CallSign { Text = "uzi", Num = "11" };
        var csEn = new CallSign { Text = "Dodge", Num = "4" };

        // ------------------------------------------------------------ protocol
        P("== protocol ==");
        string[] protoLines =
        {
            "M\t1700000000\tradio\tA\\nB\\\\C",
            "M\t1700000001.9\t\thello\\t tab",
            "H\t1700000000\t1.5",
            "R",
            "Z\t1",
            "M\tbad\tx\ty",
            "",
        };
        foreach (string line in protoLines)
        {
            HookRecord r = Protocol.ParseLine(line);
            if (r == null)
            {
                P("parse none");
                continue;
            }
            string kind = r is DcsMessage m ? m.Kind : "-";
            string text = r is DcsMessage m2 ? Protocol.Escape(m2.Text) : "-";
            P("parse", r.GetType().Name, r.Ts, kind, text);
        }
        P("escape", Protocol.Escape(Protocol.Escape("a\\b\nc\td")));
        P("unescape", Protocol.Escape(Protocol.Unescape("a\\\\b\\nc\\td\\q")));

        // ------------------------------------------------------------ parser
        P("== convert ==");
        P("dist", F9(DcsParser.ConvertDistance(1.5, "nm")),
            F9(DcsParser.ConvertDistance(1.5, "km")),
            F9(DcsParser.ConvertDistance(1.5, "auto")));
        P("alt", F9(DcsParser.ConvertAltitude(25000, "nm", "km")),
            F9(DcsParser.ConvertAltitude(8000, "km", "nm")),
            F9(DcsParser.ConvertAltitude(25000, "nm", "nm")),
            F9(DcsParser.ConvertAltitude(8000, "km", "km")));

        P("== bra zh ==");
        string[] zhLines =
        {
            "预警机 (Overlord1-1): Uzi 1-1, 128, 敌情 (BRA), 351 方位, 距离 210, 高度 11000, 迎头",
            "预警机 (Overlord1-1): Uzi 1-1, 128, 敌情 (BRA), 351 方位, 距离 210, 高度 11000, 追击",
            "预警机 (Overlord1-1): Nobody, 128, 敌情 (BRA), 100 方位, 距离 50, 高度 5000, 侧对",
            "短行, 没有方位",
        };
        foreach (BraItem i in DcsParser.ParseAwacsBra(zhLines, cs, "nm", 1000.0, 2000.0))
        {
            P("bra", i.EnemyAltitude, i.EnemyHeading, F9(i.X), F9(i.Z),
                i.Condition, i.Bearing, F9(i.Distance));
        }

        P("== bullseye zh ==");
        string[] beLines = { "敌方机队 351 方位, 40, 高度 25000", "whatever, 10, 20" };
        foreach (BullseyeItem i in DcsParser.ParseBullseye(beLines, "km", 500.0, 600.0))
        {
            P("bull", i.BullsEnemyAltitude, F9(i.X), F9(i.Z), i.EnemyHeading, i.Condition);
        }

        P("== sps ==");
        string[] spsLines =
        {
            "Mirage F1 350 53.6NM 25000ft 450Knts 170 hot right",
            "Su-27 090 100km 8000m 950km/h 270 cold",
            "TYPE BRG RNG ALT SPD HDG ASPECT",
            "F-16 080 20nm 15000ft 400kts 260 beam",
        };
        foreach (string metric in new[] { "auto", "nm", "km" })
        {
            foreach (SpsItem i in DcsParser.ParseSpsPanel(spsLines, metric))
            {
                P("sps", metric, i.Callsign, i.Bearing, F9(i.Distance), F9(i.Height),
                    F9(i.Speed), i.Heading, i.DistanceUnit, i.HeightUnit);
            }
        }

        P("== bsc ==");
        string[] bscLines = { "MiG29 350° 20nm 25000ft hot", "Su-33 100° 30km 9000m cold", "nothing here" };
        foreach (string metric in new[] { "nm", "km" })
        {
            foreach (BscItem i in DcsParser.ParseBscPanel(bscLines, metric))
            {
                P("bsc", metric, i.Callsign, i.Bearing, F9(i.Distance), F9(i.Height),
                    i.Heading, i.Condition);
            }
        }

        P("== bra en ==");
        string[] enLines =
        {
            "Dodge 4, Overlord1-1, pop-up group, 060 for 130, at altitude 500, hot",
            "Dodge 4, Overlord1-1, pop-up group, 120 for 40.5, at altitude 5,000, flanking",
            "Nobody 9, Overlord1-1, pop-up group, 200 for 30, at altitude 400, cold",
        };
        foreach (BraItem i in DcsParser.ParseAwacsBraEn(enLines, csEn, "nm", 100.0, 200.0))
        {
            P("braen", i.EnemyAltitude, i.EnemyHeading, F9(i.X), F9(i.Z),
                i.Condition, i.Bearing, F9(i.Distance));
        }

        P("== bullseye en ==");
        string[] enbe =
        {
            "First group at bullseye 060 for 40, at altitude 4500",
            "Additional group at bulls 104 for 16",
        };
        foreach (BullseyeItem i in DcsParser.ParseBullseyeEn(enbe, "nm", 10.0, 20.0))
        {
            P("bullen", i.BullsEnemyAltitude, F9(i.X), F9(i.Z), i.EnemyHeading, i.Condition);
        }

        // ------------------------------------------------------------ router
        P("== router ==");
        var ctx = new RouteContext
        {
            CallSign = cs,
            MetricUnit = "auto",
            PlaneX = 1000.0,
            PlaneZ = 2000.0,
            BullseyeX = 100.0,
            BullseyeZ = 200.0,
            Source = "hook",
            Now = 1700000000,
        };
        string spsMsgText = string.Join("\n", new[]
        {
            "Contention EWR | Picture Report",
            "TYPE BRG RNG ALT SPD HDG ASPECT",
            "Mirage F1 350 53.6NM 25000ft 450Knts 170 hot right",
        });
        var routeCases = new (string Label, DcsMessage Msg)[]
        {
            ("bra zh", new DcsMessage { Ts = 1700000000, Kind = "radio", Text = zhLines[0] }),
            ("player echo", new DcsMessage { Ts = 1700000000, Kind = "radio", Text = "  Player: Uzi 1-1, request" }),
            ("chat", new DcsMessage { Ts = 1700000000, Kind = "chat", Text = "hello there" }),
            ("sps trigger", new DcsMessage { Ts = 1700000000, Kind = "trigger", Text = spsMsgText }),
            ("empty", new DcsMessage { Ts = 1700000000, Kind = "radio", Text = "   \n  \n" }),
        };
        foreach (var (label, msg) in routeCases)
        {
            ctx.MessageDic = new Dictionary<int, EnemyContact>();
            ctx.BullseyeDic = new Dictionary<int, BullseyeContact>();
            string mode = Router.Route(msg, ctx);
            P("route", label, mode, ctx.MessageDic.Count, ctx.BullseyeDic.Count, Keys(ctx.MessageDic.Keys));
        }

        foreach (string fmt in new[] { "sps", "bsc", "awacs", "awacs_en" })
        {
            ctx.MessageDic = new Dictionary<int, EnemyContact>();
            ctx.BullseyeDic = new Dictionary<int, BullseyeContact>();
            ctx.Format = fmt;
            string mode = Router.Route(
                new DcsMessage { Ts = 1700000000, Kind = "chat", Text = "hello" }, ctx);
            P("forced", fmt, mode, ctx.MessageDic.Count);
        }
        ctx.Format = "auto";

        // ------------------------------------------------------------ pipeline
        P("== pipeline ==");
        var dic = new Dictionary<int, EnemyContact>();
        var bdic = new Dictionary<int, BullseyeContact>();
        int n = Pipeline.ApplyAwacs(zhLines, cs, "nm", 1000.0, 2000.0, 100.0, 200.0, dic, bdic,
            "hook", 1700000000);
        P("apply_awacs", n, dic.Count, bdic.Count);
        DumpEnemy(dic, false);
        DumpBullseye(bdic);

        n = Pipeline.ApplyAwacs(zhLines, cs, "nm", 1000.0, 2000.0, 100.0, 200.0, dic, bdic,
            "hook", 1700000010);
        P("again", n, string.Join(";", dic.Keys.OrderBy(k => k)
            .Select(k => $"{k}:{dic[k].Times}:{dic[k].TimeStamp}")));
        Pipeline.PurgeExpired(dic, 5, 1700000020);
        P("purge", dic.Count);

        var sd = new Dictionary<int, EnemyContact>();
        n = Pipeline.ApplySps(spsLines, "auto", 10.0, 20.0, sd, "hook", 1700000000);
        P("apply_sps", n, sd.Count);
        DumpEnemy(sd, true);

        var ed = new Dictionary<int, BullseyeContact>();
        n = Pipeline.ApplyAwacsEn(enLines, csEn, "nm", 100.0, 200.0, 10.0, 20.0,
            new Dictionary<int, EnemyContact>(), ed, "ocr", 1700000000);
        P("apply_awacs_en", n, ed.Count);

        File.WriteAllText(@"F:\AWCSMARK\AWCSMARK.WinForms\.verify\DcsBehavior\out_cs.txt",
            string.Join("\n", Lines) + "\n", new UTF8Encoding(false));
        Console.WriteLine($"wrote {Lines.Count} lines");
    }
}
