param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [Parameter(Mandatory = $true)][string]$OutFile,
    [int]$ClickX = -1,
    [int]$ClickY = -1
)

Add-Type -AssemblyName System.Drawing

if (-not ('WinCap' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class WinCap {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref System.Drawing.Point p);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    public static void MakeDpiAware() { try { SetProcessDpiAwarenessContext((IntPtr)(-4)); } catch { } }
    public static IntPtr MakeLParam(int x, int y) { return (IntPtr)((y << 16) | (x & 0xFFFF)); }
}
'@ -ReferencedAssemblies System.Drawing
}

[WinCap]::MakeDpiAware()

$proc = Get-Process -Id $ProcessId -ErrorAction Stop
$hwnd = $proc.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw "no main window" }

[WinCap]::SetForegroundWindow($hwnd) | Out-Null

if ($ClickX -ge 0 -and $ClickY -ge 0) {
    [WinCap]::PostMessage($hwnd, 0x0200, [IntPtr]::Zero, [WinCap]::MakeLParam($ClickX, $ClickY)) | Out-Null
    [WinCap]::PostMessage($hwnd, 0x0201, [IntPtr]1, [WinCap]::MakeLParam($ClickX, $ClickY)) | Out-Null
    Start-Sleep -Milliseconds 80
    [WinCap]::PostMessage($hwnd, 0x0202, [IntPtr]::Zero, [WinCap]::MakeLParam($ClickX, $ClickY)) | Out-Null
    Start-Sleep -Milliseconds 400
}

$r = New-Object WinCap+RECT
[WinCap]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$w = $r.Right - $r.Left
$h = $r.Bottom - $r.Top

$bmp = New-Object System.Drawing.Bitmap($w, $h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [WinCap]::PrintWindow($hwnd, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()
$bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

"captured=$ok size=${w}x${h} file=$OutFile"
