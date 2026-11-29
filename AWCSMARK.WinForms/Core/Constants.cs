using System.Drawing;

namespace AWCSMARK.Core;

/// <summary>项目中所有魔法数字和常量的集中定义（对应 Python 版 constants.py）。</summary>
public static class Constants
{
    // ---- 定时器间隔（毫秒） ----
    public const int TimerTeamMs = 4000;        // 队友同步周期
    public const int RefreshIntervalMs = 33;    // 界面重绘间隔（约 30 fps）
    public const int HookPollMs = 200;          // 钩子日志轮询间隔

    // ---- 网络默认值 ----
    public const string DefaultServerHost = "121.41.75.139";
    public const int DefaultServerPort = 10386;
    public const string UdpListenHost = "127.0.0.1";
    public const int UdpListenPort = 12345;
    public const int UdpBufferSize = 1024;

    // ---- 雷达显示 ----
    public const int NumCircles = 5;
    public const int AngleStep = 30;

    public static readonly Color GridColor = Color.FromArgb(0, 180, 80);
    public const float GridLineWidth = 1f;
    public static readonly Color TextColor = Color.FromArgb(160, 255, 160);
    public static readonly Color CenterColor = Color.FromArgb(255, 70, 70);
    public static readonly Color ArrowColor = Color.FromArgb(255, 180, 0);
    public static readonly Color ArrowHeadFill = Color.FromArgb(255, 180, 0);
    public static readonly Color AltitudeLabelColor = Color.FromArgb(220, 255, 200, 100);
    public static readonly Color AircraftLabelColor = Color.FromArgb(200, 230, 255);
    public static readonly Color FriendsColor = Color.FromArgb(200, 100, 200, 255);

    public static readonly float[] DashPattern = { 5f, 3f };

    /// <summary>敌机标记时间衰减颜色（0 最新 → 7 最旧）。对应 TIME_COLOR_MAP。</summary>
    public static readonly Color[] TimeColorMap =
    {
        Color.FromArgb(0, 230, 230),
        Color.FromArgb(220, 0, 200, 230),
        Color.FromArgb(200, 30, 140, 255),
        Color.FromArgb(170, 60, 100, 255),
        Color.FromArgb(130, 70, 70, 220),
        Color.FromArgb(90, 50, 50, 180),
        Color.FromArgb(50, 40, 40, 140),
        Color.FromArgb(20, 30, 30, 100),
    };

    public const int OpacityMin = 20;
    public const int OpacityMax = 100;

    // ---- 单位换算 ----
    public const double NmToM = 1852.0;
    public const double KmToM = 1000.0;
    public const double MToFt = 3.28084;
    public const double MpsToKmh = 3.6;
    public const double MpsToKts = 1.94384;
    public const double KtsToMach = 1.852 * 0.0008098477486;
    public const double KmhToMach = 0.0008098477486;

    // ---- 敌机标记衰减 ----
    public const int TimeElapseDivisor = 10;
    public const int TimeElapseMaxLevel = 6;

    // ---- 显示模式 ----
    public const int DisplayModeNgas = 0;        // 中心绝对方位（北向上）
    public const int DisplayModeSa = 1;          // 底部中心 / 机头向上
    public const int DisplayModeCenterSa = 2;    // 中心 / 机头向上

    // ---- 消息格式 ----
    public const string FormatAuto = "auto";
    public const string FormatSps = "sps";
    public const string FormatAwacs = "awacs";
    public const string FormatAwacsEn = "awacs_en";
    public const string FormatBsc = "bsc";

    public static readonly (string Value, string Label)[] FormatChoices =
    {
        (FormatAuto, "auto（自动识别，推荐）"),
        (FormatSps, "SPS 面板（TYPE/BRG 表）"),
        (FormatAwacs, "传统预警机（中文 BRA）"),
        (FormatAwacsEn, "传统预警机（英文 BRA）"),
        (FormatBsc, "BSC 面板"),
    };

    // ---- 接敌状态 ----
    public const int ConditionHot = 1;
    public const int ConditionCold = -1;
    public const int ConditionFlank = 0;
    public const int ConditionUnknown = -2;
}
