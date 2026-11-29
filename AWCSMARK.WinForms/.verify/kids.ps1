param([Parameter(Mandatory = $true)][int]$ProcessId, [string]$ClickText = '')

Add-Type -AssemblyName System.Drawing
if (-not ('WinKids' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public class WinKids {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
}

$proc = Get-Process -Id $ProcessId
$main = $proc.MainWindowHandle
$script:list = New-Object System.Collections.ArrayList
$cb = {
    param($h, $l)
    $sb = New-Object System.Text.StringBuilder 256
    [WinKids]::GetWindowText($h, $sb, 256) | Out-Null
    $cn = New-Object System.Text.StringBuilder 128
    [WinKids]::GetClassName($h, $cn, 128) | Out-Null
    $r = New-Object WinKids+RECT
    [WinKids]::GetWindowRect($h, [ref]$r) | Out-Null
    $script:list.Add([pscustomobject]@{
        Handle = $h
        Class = $cn.ToString()
        Text = $sb.ToString()
        Visible = [WinKids]::IsWindowVisible($h)
        X = $r.Left; Y = $r.Top; W = ($r.Right - $r.Left); H = ($r.Bottom - $r.Top)
    }) | Out-Null
    return $true
}
[WinKids]::EnumChildWindows($main, $cb, [IntPtr]::Zero) | Out-Null

if ($ClickText -eq '') {
    $script:list | Where-Object { $_.Visible } | Sort-Object Y, X | Format-Table -AutoSize
}

if ($ClickText -ne '') {
    $target = $script:list | Where-Object { $_.Visible -and $_.Text -eq $ClickText } | Select-Object -First 1
    if ($target) {
        [WinKids]::PostMessage($target.Handle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
        "clicked BM_CLICK on '$ClickText' hwnd=$($target.Handle)"
    } else {
        "no child with text '$ClickText'"
    }
}
