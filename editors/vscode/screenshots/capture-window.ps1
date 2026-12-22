# Captures the VS Code window that `npm run screenshots` opened (the Extension Development Host)
# into a PNG. -Resize first sets the window to the given size. Windows only.
param(
    [Parameter(Mandatory)] [string] $Out,
    # The VS Code process that owns the window (drive.ts passes its extension host's parent).
    [Parameter(Mandatory)] [int] $ProcessId,
    [switch] $Resize,
    # Click here first, in the screenshot's coordinates (without the title bar), in unscaled pixels: "x,y".
    [string] $ClickAt,
    [int] $Width = 1280,
    [int] $Height = 800
)

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class LoomWindow {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    public delegate bool EnumProc(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr data);

    public static System.Collections.Generic.List<IntPtr> VisibleWindowsOf(System.Collections.Generic.HashSet<uint> processIds) {
        var found = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((window, data) => {
            uint id;
            GetWindowThreadProcessId(window, out id);
            if (processIds.Contains(id) && IsWindowVisible(window)) { found.Add(window); }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@
[void][LoomWindow]::SetProcessDPIAware()

# The largest visible window of that process (and its parent, in case the window belongs to it).
$ids = [System.Collections.Generic.HashSet[uint]]::new()
[void]$ids.Add([uint]$ProcessId)
$parent = (Get-CimInstance Win32_Process -Filter "ProcessId = $ProcessId").ParentProcessId
if ($parent) { [void]$ids.Add([uint]$parent) }
$window = [LoomWindow]::VisibleWindowsOf($ids) | Sort-Object {
    $r = New-Object LoomWindow+Rect; [void][LoomWindow]::GetWindowRect($_, [ref]$r); ($r.Right - $r.Left) * ($r.Bottom - $r.Top)
} -Descending | Select-Object -First 1
if ($null -eq $window) { throw "No VS Code window from .vscode-test found (processes: $($ids -join ', '))." }
$scale = [LoomWindow]::GetDpiForWindow($window) / 96.0

if ($Resize) {
    [void][LoomWindow]::ShowWindow($window, 9)   # SW_RESTORE, in case it opened maximized
    # The size is in screen pixels, so scale it: the same layout at any display scaling.
    [void][LoomWindow]::SetWindowPos($window, [IntPtr]::Zero, 40, 40, [int]($Width * $scale), [int]($Height * $scale), 0x0004)   # SWP_NOZORDER
    Start-Sleep -Milliseconds 800
}

$rect = New-Object LoomWindow+Rect
[void][LoomWindow]::GetWindowRect($window, [ref]$rect)

if ($ClickAt) {
    $x, $y = $ClickAt.Split(',') | ForEach-Object { [int]$_ }
    $previous = New-Object LoomWindow+Point
    [void][LoomWindow]::GetCursorPos([ref]$previous)
    [void][LoomWindow]::SetForegroundWindow($window)
    Start-Sleep -Milliseconds 300
    [void][LoomWindow]::SetCursorPos($rect.Left + [int](($x + 1) * $scale), $rect.Top + [int](($y + 35) * $scale))
    [LoomWindow]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)   # left button down
    [LoomWindow]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)   # left button up
    [void][LoomWindow]::SetCursorPos($previous.X, $previous.Y)
    Start-Sleep -Milliseconds 800
}

$width = $rect.Right - $rect.Left
$height = $rect.Bottom - $rect.Top
$full = [System.Drawing.Bitmap]::new($width, $height)
$graphics = [System.Drawing.Graphics]::FromImage($full)
$hdc = $graphics.GetHdc()
# PW_RENDERFULLCONTENT: without it a Chromium window captures as black.
[void][LoomWindow]::PrintWindow($window, $hdc, 2)
$graphics.ReleaseHdc($hdc)
$graphics.Dispose()

# Leave out the title bar (it names the test instance) and the window's resize border.
$border = [int][Math]::Round(1 * $scale)
$titleBar = [int][Math]::Round(35 * $scale)
$crop = [System.Drawing.Rectangle]::new($border, $titleBar, $width - 2 * $border, $height - $titleBar - $border)
$shot = $full.Clone($crop, $full.PixelFormat)
$shot.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$full.Dispose()
$shot.Dispose()
"$Out ($($crop.Width)x$($crop.Height))"
