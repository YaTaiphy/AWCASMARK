using System;

namespace AWCSMARK.Ccip;

/// <summary>
/// 相机模型与世界→屏幕投影（对应 <c>milsight.camera.Camera</c>）。
/// <para>
/// 位姿来自 DCS 的 <c>LoGetCameraPosition</c>（p = 位置, x = 前, y = 上, z = 右，米）。
/// FOV 优先用 Hook 实时值（<c>DCS.getCurrentFOV</c>，水平、度），其次游戏导出的值
/// （<see cref="AircraftState.CamFov"/>），再次界面手填；位姿缺失就不可用，绝不凭空编一个相机。
/// </para>
/// </summary>
public sealed class CcipCamera
{
    public Vec3 Pos;
    public Vec3 Fwd = new Vec3(1.0, 0.0, 0.0);
    public Vec3 Up = new Vec3(0.0, 1.0, 0.0);
    public Vec3 Right = new Vec3(0.0, 0.0, 1.0);
    public double FovDeg;
    /// <summary>FovDeg 按水平视角解释。</summary>
    public bool FovIsHorizontal = true;
    /// <summary>export = 用游戏导出的 FOV；manual = 用界面手填；none = 没有位姿。</summary>
    public string Source = "none";

    /// <summary>
    /// 手填 FOV 不能替代相机位姿：没有真实位置和朝向时投影就是编的。
    /// </summary>
    public bool Usable
    {
        get
        {
            if (Source == "none") return false;
            if (!(FovDeg > 1.0 && FovDeg < 179.0)) return false;
            if (Math.Abs(Fwd.Length - 1.0) > 0.05) return false;
            if (Math.Abs(Up.Length - 1.0) > 0.05) return false;
            if (Math.Abs(Right.Length - 1.0) > 0.05) return false;
            if (Math.Abs(Vec3.Dot(Fwd, Up)) > 0.1) return false;
            return true;
        }
    }

    /// <summary>
    /// 从导出的相机字段建相机：位姿（CamPos/CamFwd/CamUp/CamRight）必须有。
    /// FOV 优先级：Hook 实时值（<paramref name="hookFovDeg"/>）→ 导出的
    /// <see cref="AircraftState.CamFov"/>（10°~170° 才认）→ 手填 <paramref name="manualFovDeg"/>。
    /// 位姿缺失 → <see cref="Source"/> = "none"。
    /// </summary>
    public static CcipCamera FromState(AircraftState state, double manualFovDeg, double? hookFovDeg = null)
    {
        var camera = new CcipCamera
        {
            FovDeg = manualFovDeg,
            FovIsHorizontal = true,
            Source = "none",
        };

        if (state == null) return camera;
        if (!state.CamPos.HasValue || !state.CamFwd.HasValue ||
            !state.CamUp.HasValue || !state.CamRight.HasValue)
        {
            return camera;   // 位姿缺失：FOV 留着做诊断，但不可用
        }

        camera.Pos = state.CamPos.Value;
        camera.Fwd = state.CamFwd.Value.Normalized();
        camera.Up = state.CamUp.Value.Normalized();
        camera.Right = state.CamRight.Value.Normalized();
        camera.Source = "manual";

        // FOV 优先级：Hook 实时值 → Export 导出值 → 手填兜底
        // Hook 值是 DCS.getCurrentFOV()（水平、度），随缩放实时变，且现版本 Export
        // 侧根本没有 FOV 字段（LoGetCameraPosition 只返回 p/x/y/z），所以它是主力。
        double? hook = hookFovDeg;
        double? exported = state.CamFov;
        if (hook.HasValue && hook.Value >= 10.0 && hook.Value <= 170.0)
        {
            camera.FovDeg = hook.Value;
            camera.Source = "hook";
        }
        else if (exported.HasValue && exported.Value >= 10.0 && exported.Value <= 170.0)
        {
            camera.FovDeg = exported.Value;
            camera.Source = "export";
        }
        return camera;
    }

    /// <summary>
    /// 世界点 → 屏幕像素；在相机后方或不可用时返回 null。
    /// <paramref name="pitchOffsetPx"/> 供叠加层做像素级校准（Python 同名参数）。
    /// </summary>
    public (double X, double Y)? Project(Vec3 world, int width, int height, double pitchOffsetPx = 0.0)
    {
        if (width <= 0 || height <= 0 || !Usable) return null;

        Vec3 d = world - Pos;
        double fwd = Vec3.Dot(d, Fwd);
        double up = Vec3.Dot(d, Up);
        double right = Vec3.Dot(d, Right);
        if (fwd <= 0.5) return null;

        double tanAz = right / fwd;
        double tanEl = up / fwd;
        double aspect = (double)width / height;

        double fovH;
        double fovV;
        if (FovIsHorizontal)
        {
            fovH = FovDeg * (Math.PI / 180.0);
            fovV = 2.0 * Math.Atan(Math.Tan(fovH / 2.0) / aspect);
        }
        else
        {
            fovV = FovDeg * (Math.PI / 180.0);
            fovH = 2.0 * Math.Atan(Math.Tan(fovV / 2.0) * aspect);
        }

        double tanH = Math.Tan(fovH / 2.0);
        double tanV = Math.Tan(fovV / 2.0);
        if (tanH <= 1e-6 || tanV <= 1e-6) return null;

        double px = width / 2.0 + tanAz / tanH * (width / 2.0);
        double py = height / 2.0 - tanEl / tanV * (height / 2.0) + pitchOffsetPx;
        if (!double.IsFinite(px) || !double.IsFinite(py)) return null;
        return (px, py);
    }

    public bool InView(double px, double py, int width, int height) =>
        px >= 0.0 && px <= width && py >= 0.0 && py <= height;
}
