using System;

namespace AWCSMARK.Ccip;

/// <summary>
/// DCS 同款大气模型：密度 ρ = p·0.034/(9.8·T)，气压随高度带地球半径修正，
/// 重力 g = 9.81·(R/(R+h))²。
/// <para>
/// <see cref="Standard"/> 是 ISA 兜底；任务里能拿到 QNH/温度时用
/// <see cref="FromMission"/> 建实例（DCS 的 Weather + LoGetBasicAtmospherePressure）。
/// </para>
/// </summary>
public sealed class Atmosphere
{
    public const double EarthRadiusM = 6370000.0;
    public const double Lapse = 0.0065;
    public const double TropopauseK = 216.65;
    public const double Gamma = 1.4;
    public const double RAir = 287.0;
    /// <summary>DCS 的密度系数：ρ = p·0.034/(9.8·T)。</summary>
    public const double DensityPressureCoeff = 0.034;
    public const double DensityGravity = 9.8;
    public const double PressureGravity = 9.81;

    /// <summary>海平面温度 K（任务地表温度；ISA = 288.15）。</summary>
    public double SeaLevelTemperatureK = 288.15;
    /// <summary>海平面气压 Pa（QNH；ISA = 101325）。</summary>
    public double SeaLevelPressurePa = 101325.0;
    /// <summary>数据来源，仅诊断用：isa / mission_qnh / weather。</summary>
    public string Source = "isa";

    public static Atmosphere Standard { get; } = new Atmosphere();

    public static Atmosphere FromMission(double qnhPa, double seaLevelTemperatureK, string source)
    {
        if (!(qnhPa > 20000.0 && qnhPa < 130000.0))
            return new Atmosphere { SeaLevelTemperatureK = SanitizeTemp(seaLevelTemperatureK), Source = source };
        return new Atmosphere
        {
            SeaLevelPressurePa = qnhPa,
            SeaLevelTemperatureK = SanitizeTemp(seaLevelTemperatureK),
            Source = source,
        };
    }

    private static double SanitizeTemp(double kelvin) =>
        kelvin > 180.0 && kelvin < 340.0 ? kelvin : 288.15;

    public double Temperature(double heightM)
    {
        if (heightM > 11000.0) return TropopauseK;
        double t = SeaLevelTemperatureK - Lapse * heightM;
        return t < TropopauseK ? TropopauseK : t;
    }

    /// <summary>DCS 的气压：指数里用随高度衰减的重力。</summary>
    public double Pressure(double heightM)
    {
        double h = heightM;
        if (h > 30000.0) h = 30000.0;
        if (h < -1000.0) h = -1000.0;

        if (h <= 11000.0)
        {
            double ratio = EarthRadiusM / (EarthRadiusM + h);
            double g = PressureGravity * ratio * ratio;
            double exponent = g / (RAir * Lapse);
            return SeaLevelPressurePa * Math.Pow(Temperature(h) / SeaLevelTemperatureK, exponent);
        }

        double pTrop = SeaLevelPressurePa *
                       Math.Pow(TropopauseK / SeaLevelTemperatureK,
                                PressureGravity / (RAir * Lapse));
        return pTrop * Math.Exp(-PressureGravity * (h - 11000.0) / (RAir * TropopauseK));
    }

    /// <summary>DCS 的密度公式。</summary>
    public double Density(double heightM)
    {
        double p = Pressure(heightM);
        double t = Temperature(heightM);
        if (t < 150.0) t = 150.0;
        return p * DensityPressureCoeff / (DensityGravity * t);
    }

    public double SpeedOfSound(double heightM) => Math.Sqrt(Gamma * RAir * Temperature(heightM));

    public double Gravity(double heightM)
    {
        double ratio = EarthRadiusM / (EarthRadiusM + heightM);
        return PressureGravity * ratio * ratio;
    }
}
