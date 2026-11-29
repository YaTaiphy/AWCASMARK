using System.Globalization;
using System.Text;
using AWCSMARK.Dcs;

internal static class HookSmoke
{
    private static readonly List<string> Lines = new();
    private static readonly string FilePath = Path.Combine(Path.GetTempPath(), "awcs_hook_test.log");
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private static void P(params object[] parts)
    {
        Lines.Add(string.Join(" ", parts.Select(p => Convert.ToString(p, CultureInfo.InvariantCulture))));
    }

    private static void Poll(string label, HookLogReader reader)
    {
        List<DcsMessage> msgs = reader.Poll();
        P(label, msgs.Count, reader.Offset, reader.LastHeartbeat.ToString("F1", CultureInfo.InvariantCulture),
            reader.IsAlive());
        foreach (DcsMessage m in msgs)
        {
            P("  msg", m.Kind, Protocol.Escape(m.Text));
        }
    }

    private static void ResetFile()
    {
        if (File.Exists(FilePath)) File.Delete(FilePath);
    }

    private static void Append(string text) => File.AppendAllText(FilePath, text, Utf8);

    private static void Write(string text) => File.WriteAllText(FilePath, text, Utf8);

    private static void Main()
    {
        double t = 1700000000.0;
        Func<double> clock = () => t;

        P("default-path", Path.GetFileName(HookLogReader.DefaultLogPath()),
            Path.GetFileName(Path.GetDirectoryName(HookLogReader.DefaultLogPath())));

        ResetFile();
        Append("M\t1700000000\tradio\thello\nH\t1700000000\t1\n");
        var r = new HookLogReader(FilePath, 120, 0, clock);
        Poll("p1", r);

        Append("M\t1700000000\tradio\thello\n");
        Poll("p2", r);

        Append("M\t1700000000\tradio\thello\n");
        Poll("p3", r);

        t += 3;
        Append("M\t1700000000\tradio\thello\n");
        Poll("p4", r);

        Append("M\t1699999000\tradio\texpired\n");
        Poll("p5", r);

        Append("H\t1700000005\t0.5\n");
        Poll("p6", r);

        Append("R\n");
        Poll("p7", r);

        Append("M\t1700000003\tradio\thello\n");
        Poll("p8", r);

        Write("H\t1700000010\t1\nM\t1700000009\tradio\tafter\n");
        Poll("p9", r);
        Poll("p10", r);

        // ---- backfill / half-line safety ----
        ResetFile();
        Write("M\t1700000000\tradio\tAAAAAAAAAA\nM\t1700000000\tradio\tBBBBBBBBBB\n");
        var r2 = new HookLogReader(FilePath, 120, 15, clock);
        Poll("b1", r2);
        Append("M\t1700000000\tradio\tCCCCCCCCCC\n");
        Poll("b2", r2);

        // ---- reset ----
        r2.Reset();
        P("reset", r2.Offset, r2.LastHeartbeat.ToString("F1", CultureInfo.InvariantCulture));
        Poll("b3", r2);

        File.WriteAllText(@"F:\AWCSMARK\AWCSMARK.WinForms\.verify\DcsBehavior\Hook\out_cs.txt",
            string.Join("\n", Lines) + "\n", Utf8);
        Console.WriteLine($"wrote {Lines.Count} lines");
        ResetFile();
    }
}
