# Helper functions for the desktop smoke test. Dot-source this file from a
# Windows PowerShell 5.1 session. It only observes and drives the test app.

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

if (-not ('QingduTestNative' -as [type])) {
    $nativeSource = @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class QingduTestNative
{
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    public sealed class WindowInfo
    {
        public long Hwnd;
        public string Title;
        public string ClassName;
        public bool Visible;
        public int Left, Top, Right, Bottom;
        public override string ToString()
        {
            return "hwnd=" + Hwnd + " visible=" + Visible + " title=[" + Title + "] rect=" +
                   Left + "," + Top + "," + Right + "," + Bottom;
        }
    }

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out RECT rect, int size);

    static string ClassOf(IntPtr hWnd)
    {
        var builder = new StringBuilder(256);
        GetClassName(hWnd, builder, builder.Capacity);
        return builder.ToString();
    }

    static string TitleOf(IntPtr hWnd)
    {
        var builder = new StringBuilder(1024);
        GetWindowText(hWnd, builder, builder.Capacity);
        return builder.ToString();
    }

    public static WindowInfo[] TopWindows(int processId)
    {
        var result = new List<WindowInfo>();
        EnumWindows((hWnd, lParam) =>
        {
            uint pid;
            GetWindowThreadProcessId(hWnd, out pid);
            if (pid != (uint)processId) return true;
            RECT rect;
            GetWindowRect(hWnd, out rect);
            result.Add(new WindowInfo
            {
                Hwnd = hWnd.ToInt64(),
                Title = TitleOf(hWnd),
                ClassName = ClassOf(hWnd),
                Visible = IsWindowVisible(hWnd),
                Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Bottom
            });
            return true;
        }, IntPtr.Zero);
        return result.ToArray();
    }

    public static long FindWindow(int processId, string titleContains, bool visibleOnly)
    {
        long found = 0;
        EnumWindows((hWnd, lParam) =>
        {
            uint pid;
            GetWindowThreadProcessId(hWnd, out pid);
            if (pid != (uint)processId) return true;
            if (visibleOnly && !IsWindowVisible(hWnd)) return true;
            if (TitleOf(hWnd).IndexOf(titleContains, StringComparison.Ordinal) >= 0) found = hWnd.ToInt64();
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static long FindItemsView(long explorerWindow)
    {
        long found = 0;
        EnumChildWindows(new IntPtr(explorerWindow), (hWnd, lParam) =>
        {
            if (ClassOf(hWnd) != "DirectUIHWND") return true;
            if (ClassOf(GetParent(hWnd)) == "SHELLDLL_DefView") found = hWnd.ToInt64();
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static IntPtr ForceForeground(long windowHandle)
    {
        var window = new IntPtr(windowHandle);
        uint ignored;
        var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out ignored);
        var currentThread = GetCurrentThreadId();
        AttachThreadInput(currentThread, foregroundThread, true);
        ShowWindow(window, 9);
        BringWindowToTop(window);
        SetForegroundWindow(window);
        AttachThreadInput(currentThread, foregroundThread, false);
        return GetForegroundWindow();
    }

    public static bool PostClose(IntPtr window)
    {
        return PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
    }

    public static bool PostSysClose(IntPtr window)
    {
        return PostMessage(window, 0x0112, new IntPtr(0xF060), IntPtr.Zero);
    }

    public static void ClickClient(long windowHandle, int x, int y)
    {
        var lParam = new IntPtr((y << 16) | (x & 0xFFFF));
        PostMessage(new IntPtr(windowHandle), 0x0201, new IntPtr(1), lParam);
        System.Threading.Thread.Sleep(60);
        PostMessage(new IntPtr(windowHandle), 0x0202, IntPtr.Zero, lParam);
    }

    public static void SendWheel(long windowHandle, int delta, int count, int delayMilliseconds)
    {
        long wp = ((long)(ushort)(short)delta) << 16;
        for (var i = 0; i < count; i++)
        {
            PostMessage(new IntPtr(windowHandle), 0x020A, new IntPtr(wp), IntPtr.Zero);
            System.Threading.Thread.Sleep(delayMilliseconds);
        }
    }

    public static int[] GetCursor()
    {
        POINT point;
        GetCursorPos(out point);
        return new int[] { point.X, point.Y };
    }

    public static void SetCursor(int x, int y)
    {
        SetCursorPos(x, y);
    }

    public static IntPtr GetForeground()
    {
        return GetForegroundWindow();
    }

    public static int[] VisibleFrame(long windowHandle)
    {
        RECT rect;
        if (DwmGetWindowAttribute(new IntPtr(windowHandle), 9, out rect, Marshal.SizeOf(typeof(RECT))) != 0)
        {
            RECT fallback;
            if (!GetWindowRect(new IntPtr(windowHandle), out fallback)) return new int[] { 0, 0, 0, 0 };
            rect = fallback;
        }
        return new int[] { rect.Left, rect.Top, rect.Right, rect.Bottom };
    }
}
'@
    Add-Type -TypeDefinition $nativeSource
}

function Get-QingduTestProcess {
    Get-Process -Name Qingdu -ErrorAction SilentlyContinue | Sort-Object StartTime -Descending | Select-Object -First 1
}

function Get-QingduTestWindows {
    param([int]$ProcessId)
    [QingduTestNative]::TopWindows($ProcessId)
}

function Find-ExplorerTestWindow {
    param([string]$FolderLeaf = 'md-viewer')
    $shell = New-Object -ComObject Shell.Application
    foreach ($window in $shell.Windows()) {
        try {
            if ($window.LocationName -eq $FolderLeaf -and $window.LocationURL -match '/md-viewer$') {
                return [long]$window.HWND
            }
        } catch {}
    }
    return 0
}

function Focus-ExplorerTestFile {
    param(
        [Parameter(Mandatory = $true)][long]$ExplorerWindow,
        [Parameter(Mandatory = $true)][string]$FileName
    )
    $itemsView = [QingduTestNative]::FindItemsView($ExplorerWindow)
    if ($itemsView -eq 0) { throw '未找到资源管理器的文件项目视图' }
    $view = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$itemsView)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $FileName)
    $item = $view.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (-not $item) { throw "未找到文件项目：$FileName" }
    $item.SetFocus()
    $foreground = [QingduTestNative]::ForceForeground($ExplorerWindow)
    if ($foreground.ToInt64() -ne $ExplorerWindow) { throw '无法将资源管理器切到前台' }
    Start-Sleep -Milliseconds 400
    return $item
}

function Save-TestWindowImage {
    param(
        [Parameter(Mandatory = $true)][long]$WindowHandle,
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$Padding = 12
    )
    $app = Get-QingduTestProcess
    if (-not $app) { throw '未找到清读进程' }
    $all = [QingduTestNative]::TopWindows($app.Id)
    $frame = [QingduTestNative]::VisibleFrame($WindowHandle)
    if ($frame[2] -le $frame[0] -or $frame[3] -le $frame[1]) { throw '无法获取窗口矩形' }
    $x = [Math]::Max(0, $frame[0] - $Padding)
    $y = [Math]::Max(0, $frame[1] - $Padding)
    $right = [Math]::Min(1920, $frame[2] + $Padding)
    $bottom = [Math]::Min(1080, $frame[3] + $Padding)
    $width = $right - $x
    $height = $bottom - $y
    $bitmap = [System.Drawing.Bitmap]::new($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($x, $y, 0, 0, [System.Drawing.Size]::new($width, $height))
    $graphics.Dispose()
    $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}

function Save-TestRegion {
    param([int]$X, [int]$Y, [int]$Width, [int]$Height, [string]$Path)
    $bitmap = [System.Drawing.Bitmap]::new($Width, $Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($X, $Y, 0, 0, [System.Drawing.Size]::new($Width, $Height))
    $graphics.Dispose()
    $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}
