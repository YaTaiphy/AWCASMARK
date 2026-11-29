using System;

namespace AWCSMARK.Ccip;

/// <summary>
/// 轨迹积分用的国际标准大气（ISA）。常数与 DCS 自身弹道一致：
/// R = 287.05、gamma = 1.4、递减率 0.0065 K/m、g = 9.80665。
/// 逐行对应 <c>F:\milsight\milsight\atmos.py</c>。
/// </summary>
public static class CcipAtmos
{
    /// <summary>海平面温度，K。</summary>
    public const double T0 = 288.15;
    /// <summary>海平面气压，Pa。</summary>
    public const double P0 = 101325.0;
    /// <summary>温度递减率，K/m。</summary>
    public const double Lapse = 0.0065;
    /// <summary>空气气体常数，J/(kg*K)。</summary>
    public const double RAir = 287.05;
    /// <summary>重力加速度，m/s^2。</summary>
    public const double G0 = 9.80665;
    /// <summary>比热比。</summary>
    public const double Gamma = 1.4;
    /// <summary>对流层顶，m。</summary>
    public const double Tropopause = 11000.0;
    /// <summary>对流层顶温度，K。</summary>
    public const double TTropopause = T0 - Lapse * Tropopause;

    public static double Temperature(double altM)
    {
        if (altM < Tropopause) return T0 - Lapse * altM;
        return TTropopause;
    }

    public static double Pressure(double altM)
    {
        if (altM < Tropopause)
            return P0 * Math.Pow(Temperature(altM) / T0, G0 / (RAir * Lapse));
        double pTrop = P0 * Math.Pow(TTropopause / T0, G0 / (RAir * Lapse));
        return pTrop * Math.Exp(-G0 * (altM - Tropopause) / (RAir * TTropopause));
    }

    /// <summary>空气密度 kg/m^3；在 30 km / -1000 m 处截断以保护积分器。</summary>
    public static double Density(double altM)
    {
        if (altM > 30000.0) altM = 30000.0;
        if (altM < -1000.0) altM = -1000.0;
        return Pressure(altM) / (RAir * Temperature(altM));
    }

    public static double SpeedOfSound(double altM) =>
        Math.Sqrt(Gamma * RAir * Temperature(altM));
}
