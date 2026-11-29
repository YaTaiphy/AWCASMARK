using System;
using System.Globalization;

namespace AWCSMARK.Ccip;

/// <summary>
/// 最小三维向量（DCS 世界轴：X = 北, Y = 上, Z = 东，右手系）。
/// 逐行对应 <c>F:\milsight\milsight\vec.py</c>；<see cref="Normalized"/> 在长度小于 1e-9
/// 时返回零向量，与 Python 的 <c>normalize</c> 一致。
/// </summary>
public readonly struct Vec3
{
    public readonly double X;
    public readonly double Y;
    public readonly double Z;

    public static readonly Vec3 Zero = new Vec3(0.0, 0.0, 0.0);
    public static readonly Vec3 UpAxis = new Vec3(0.0, 1.0, 0.0);

    public Vec3(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);

    public static Vec3 operator *(Vec3 a, double k) => new Vec3(a.X * k, a.Y * k, a.Z * k);

    public static Vec3 operator *(double k, Vec3 a) => new Vec3(a.X * k, a.Y * k, a.Z * k);

    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>叉积（Python <c>vec.cross</c>，本移植内部需要）。</summary>
    public static Vec3 Cross(Vec3 a, Vec3 b) =>
        new Vec3(a.Y * b.Z - a.Z * b.Y,
                 a.Z * b.X - a.X * b.Z,
                 a.X * b.Y - a.Y * b.X);

    public double Length => Math.Sqrt(Dot(this, this));

    public Vec3 Normalized()
    {
        double n = Length;
        if (n < 1e-9) return Zero;
        return new Vec3(X / n, Y / n, Z / n);
    }

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public static Vec3 Lerp(Vec3 a, Vec3 b, double t) =>
        new Vec3(a.X + (b.X - a.X) * t,
                 a.Y + (b.Y - a.Y) * t,
                 a.Z + (b.Z - a.Z) * t);

    /// <summary>水平距离（Python <c>vec.horizontal_length</c>）。</summary>
    public double HorizontalLength => double.Hypot(X, Z);

    /// <summary>
    /// 由 DCS 欧拉角构造机体系（前/上/右），逐行对应 <c>vec.basis_from_euler</c>。
    /// heading 0° = 北，pitch 正 = 抬头，bank 正 = 右翼下沉。
    /// </summary>
    public static (Vec3 Fwd, Vec3 Up, Vec3 Right) BasisFromEuler(double pitchDeg, double bankDeg, double headingDeg)
    {
        double p = pitchDeg * (Math.PI / 180.0);
        double b = bankDeg * (Math.PI / 180.0);
        double h = headingDeg * (Math.PI / 180.0);

        double sp = Math.Sin(p), cp = Math.Cos(p);
        double sb = Math.Sin(b), cb = Math.Cos(b);
        double sh = Math.Sin(h), ch = Math.Cos(h);

        // 机头：北/东投影 + 抬高
        Vec3 fwd = new Vec3(cp * ch, sp, cp * sh);

        // 右翼：水平面内 heading + 90°，再绕前向轴滚转
        Vec3 right0 = new Vec3(-sh, 0.0, ch);
        Vec3 up0 = Cross(right0, fwd);   // right x forward = up

        Vec3 up = up0 * cb + right0 * sb;
        Vec3 right = right0 * cb + up0 * (-sb);
        return (fwd, up.Normalized(), right.Normalized());
    }

    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "({0:R}, {1:R}, {2:R})", X, Y, Z);
}
