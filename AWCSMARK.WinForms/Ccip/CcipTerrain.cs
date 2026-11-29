using System;

namespace AWCSMARK.Ccip;

/// <summary>
/// 地面高度模型（对应 <c>milsight.terrain.TerrainField</c>），按优先级：
/// <list type="bullet">
/// <item><c>strip</c>：导出脚本沿航路推送的若干 <c>LoGetAltitude(x, z)</c> 采样，
/// 落点用附近采样的反距离加权求出。</item>
/// <item><c>flat</c>：完全没有地形数据时，假定整片地面平在机下高度。</item>
/// <item><c>none</c>：什么都不知道 —— 求解器拒绝出解，而不是假装地面在 0。</item>
/// </list>
/// </summary>
public sealed class TerrainField
{
    /// <summary>单个采样的最大影响半径 m（Python <c>max_influence_m</c>）。</summary>
    public double MaxInfluenceM { get; set; } = 900.0;

    public double? FlatHeight { get; private set; }

    /// <summary>(x, z, 地面高度) 采样。</summary>
    public (double X, double Z, double H)[] Samples { get; private set; } =
        Array.Empty<(double, double, double)>();

    /// <summary>条带序号（Python <c>_stamp</c>，只做诊断/排序用）。</summary>
    public int Stamp { get; private set; }

    /// <summary>strip / flat / none。</summary>
    public string Mode
    {
        get
        {
            if (Samples != null && Samples.Length > 0) return "strip";
            if (FlatHeight.HasValue) return "flat";
            return "none";
        }
    }

    public void UpdateFlat(double? height) => FlatHeight = height;

    public void UpdateStrip((double X, double Z, double H)[] samples, int seq = 0)
    {
        Samples = samples ?? Array.Empty<(double, double, double)>();
        Stamp = seq;
    }

    /// <summary>
    /// (x, z) 处的地面高度；条带里没有落在影响半径内的采样时退回平地高度，
    /// 连平地也没有就返回 null。
    /// </summary>
    public double? GroundAt(double x, double z)
    {
        if (Samples != null && Samples.Length > 0)
        {
            double weights = 0.0;
            double acc = 0.0;
            foreach ((double sx, double sz, double sh) in Samples)
            {
                double d = double.Hypot(x - sx, z - sz);
                if (d > MaxInfluenceM) continue;
                double w = 1.0 / ((d + 25.0) * (d + 25.0));
                acc += sh * w;
                weights += w;
            }
            if (weights > 0.0) return acc / weights;
        }
        return FlatHeight;
    }
}
