namespace AWCSMARK.Core;

/// <summary>配置里的本机呼号（拆成字母段 + 数字段，用于匹配通报接收方）。</summary>
public sealed class CallSign
{
    public string Text { get; set; } = "abc";
    public string Num { get; set; } = "9527";

    public CallSign Clone() => new() { Text = Text, Num = Num };
}

/// <summary>牛眼坐标（DCS 平面坐标，米）。</summary>
public sealed class Bullseye
{
    public double X { get; set; }
    public double Z { get; set; }

    public Bullseye Clone() => new() { X = X, Z = Z };
}

/// <summary>本机状态，来自 UDP 每帧 17 字段 CSV（对应 Python 的 plane_data 字典）。</summary>
public sealed class OwnShipData
{
    public double Heading { get; set; }   // 航向（度）
    public double X { get; set; }         // 北向（米）
    public double Y { get; set; }         // 高度（米，DCS y）
    public double Z { get; set; }         // 东向（米）
    public double Height { get; set; }    // LatLongAlt.Alt（米）
    public double Pitch { get; set; }
    public double AltBar { get; set; }
    public double AltRad { get; set; }
    public double TrueAirSpeed { get; set; }
    public double IndicatedAirSpeed { get; set; }

    public OwnShipData Clone() => (OwnShipData)MemberwiseClone();
}

/// <summary>一条敌情记录（对应 message_dic 的一个 value）。</summary>
public sealed class EnemyContact
{
    public int Key { get; set; }
    public double EnemyAltitude { get; set; }   // 原始单位：data_metric=nm → 英尺，km → 米
    public int EnemyHeading { get; set; }       // -1 表示未知
    public double X { get; set; }
    public double Z { get; set; }
    public int Condition { get; set; } = Core.Constants.ConditionUnknown;
    public double? Speed { get; set; }          // 马赫
    public string Callsign { get; set; } = "";
    public string DataMetric { get; set; } = "km";
    public string Source { get; set; } = "hook";
    public int SourceMode { get; set; }
    public long TimeStamp { get; set; }
    public int Times { get; set; } = 1;

    public EnemyContact Clone() => (EnemyContact)MemberwiseClone();
}

/// <summary>一条牛眼通报记录（对应 bullseye_dic 的一个 value）。</summary>
public sealed class BullseyeContact
{
    public int Key { get; set; }
    public double BullsEnemyAltitude { get; set; }
    public double X { get; set; }
    public double Z { get; set; }
    public int EnemyHeading { get; set; } = -1;
    public int Condition { get; set; }
    public string DataMetric { get; set; } = "km";
    public string Source { get; set; } = "hook";
    public int SourceMode { get; set; }
    public long TimeStamp { get; set; }
    public int Times { get; set; } = 1;

    public BullseyeContact Clone() => (BullseyeContact)MemberwiseClone();
}

/// <summary>队友同步返回的一条记录（服务器 /team 接口的 JSON）。</summary>
public sealed class TeamMember
{
    public long Id { get; set; }
    public double Heading { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public long Timestamp { get; set; }
    public string CallSign { get; set; } = "";

    public TeamMember Clone() => (TeamMember)MemberwiseClone();
}
