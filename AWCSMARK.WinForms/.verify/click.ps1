param(
    [Parameter(Mandatory = $true)][int]$ProcessId,
    [string]$Text = "",
    [switch]$List
)

if (-not ('WinClick' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public class WinClick {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public static IntPtr LParam(int x, int y) { return (IntPtr)((y << 16) | (x & 0xFFFF)); }
    public static List<IntPtr> TopWindows(uint target) {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { uint pid; GetWindowThreadProcessId(h, out pid); if (pid == target) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static string TextOf(IntPtr h) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
    public static string ClassOf(IntPtr h) { var sb = new StringBuilder(128); GetClassName(h, sb, 128); return sb.ToString(); }
    public static List<IntPtr> Descendants(IntPtr parent) {
        var list = new List<IntPtr>();
        EnumChildWindows(parent, (h, l) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }
    public static void Click(IntPtr h) {
        RECT r; GetClientRect(h, out r);
        int cx = (r.Right - r.Left) / 2, cy = (r.Bottom - r.Top) / 2;
        PostMessage(h, 0x0200, IntPtr.Zero, LParam(cx, cy));      // WM_MOUSEMOVE
        System.Threading.Thread.Sleep(30);
        PostMessage(h, 0x0201, (IntPtr)1, LParam(cx, cy));        // WM_LBUTTONDOWN
        System.Threading.Thread.Sleep(60);
        PostMessage(h, 0x0202, IntPtr.Zero, LParam(cx, cy));      // WM_LBUTTONUP
    }
}
'@
}

$wins = [WinClick]::TopWindows([uint32]$ProcessId)
foreach ($w in $wins) {
    $title = [WinClick]::TextOf($w)
    if ($List) { "TOP hwnd=$w class=$([WinClick]::ClassOf($w)) text='$title'" }
    $kids = [WinClick]::Descendants($w)
    foreach ($k in $kids) {
        $kt = [WinClick]::TextOf($k)
        if ($List) { "   child hwnd=$k class=$([WinClick]::ClassOf($k)) text='$kt'" }
        if ($kt -eq $Text) {
            [WinClick]::Click($k)
            "clicked '$Text' hwnd=$k in window '$title'"
            return
        }
    }
}
"not found: '$Text'"

