param(
    [string]$Executable = (Join-Path $env:LOCALAPPDATA 'Programs\Qingdu\Qingdu.exe')
)

$ErrorActionPreference = 'Stop'
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
. (Join-Path $PSScriptRoot 'QingduTestTools.ps1')

$projectRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$readme = Join-Path $projectRoot 'README.md'
$previewDir = Join-Path (Split-Path $PSScriptRoot -Parent) 'preview'
$logPath = Join-Path $env:LOCALAPPDATA 'Qingdu\debug.log'
$originalCursor = [QingduTestNative]::GetCursor()
$passes = New-Object System.Collections.Generic.List[string]

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw ('ASSERT FAILED: ' + $Message) }
    $passes.Add($Message)
    Write-Host ('PASS  ' + $Message)
}

function Wait-Until {
    param([scriptblock]$Condition, [int]$TimeoutMilliseconds = 8000, [string]$Message = 'condition')
    $start = [Environment]::TickCount
    while (([Environment]::TickCount - $start) -lt $TimeoutMilliseconds) {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 120
    }
    throw ('TIMEOUT waiting for ' + $Message)
}

function Start-Qingdu {
    param([string]$Arguments)
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $Executable
    $info.Arguments = $Arguments
    $info.WorkingDirectory = Split-Path $Executable
    $info.UseShellExecute = $false
    return [System.Diagnostics.Process]::Start($info)
}

function Get-AppWindow {
    param([string]$Title, [bool]$VisibleOnly = $true)
    $app = Get-QingduTestProcess
    if (-not $app) { return $null }
    return Get-QingduTestWindows -ProcessId $app.Id |
        Where-Object { $_.Title -eq $Title -and (-not $VisibleOnly -or $_.Visible) } |
        Select-Object -First 1
}

function Get-MainWindow {
    $app = Get-QingduTestProcess
    if (-not $app) { return $null }
    return Get-QingduTestWindows -ProcessId $app.Id |
        Where-Object { $_.Visible -and $_.Title -match '· 清读' } |
        Select-Object -First 1
}

function Send-ExplorerFocus {
    param([string]$FileName)
    $window = Find-ExplorerTestWindow
    if ($window -eq 0) { throw 'No File Explorer window with the project folder is open.' }
    Focus-ExplorerTestFile -ExplorerWindow $window -FileName $FileName | Out-Null
}

function Test-PreviewHeading {
    $pv = Get-AppWindow '清读预览'
    if (-not $pv) { return $false }
    try {
        $element = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$pv.Hwnd)
        $typeCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text)
        $nameCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            '清读 · Markdown 查看器')
        $heading = $element.FindFirst(
            [System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.AndCondition($typeCondition, $nameCondition)))
        return $heading -ne $null
    } catch {
        return $false
    }
}

try {
    New-Item -ItemType Directory -Force -Path $previewDir | Out-Null
    $existing = Get-Process -Name Qingdu -ErrorAction SilentlyContinue
    if ($existing) {
        $helper = Start-Qingdu '--exit'
        $helper.WaitForExit(4000) | Out-Null
        Start-Sleep -Milliseconds 800
        if (Get-Process -Name Qingdu -ErrorAction SilentlyContinue) { throw 'A previous Qingdu instance did not exit.' }
    }

    $explorerWindow = Find-ExplorerTestWindow
    if ($explorerWindow -eq 0) {
        Start-Process -FilePath 'explorer.exe' -ArgumentList ('/select,"' + $readme + '"')
        Wait-Until -Condition { (Find-ExplorerTestWindow) -ne 0 } -TimeoutMilliseconds 8000 -Message 'File Explorer window'
        Start-Sleep -Milliseconds 1200
    }

    $app = Start-Qingdu '--debug-log'
    Wait-Until -Condition { (Get-QingduTestProcess) -ne $null } -Message 'Qingdu process'
    Start-Sleep -Milliseconds 1400

    # If Explorer already had a Markdown file focused, the preview may appear
    # immediately. Move focus to a non-Markdown file first to reset the state.
    if (Get-AppWindow '清读预览') {
        Send-ExplorerFocus 'md-viewer.html'
        Wait-Until -Condition { -not (Get-AppWindow '清读预览') } -Message 'preview to collapse after focus leaves Markdown'
        Start-Sleep -Milliseconds 800
    }
    Assert-True ((Get-AppWindow '清读悬浮球') -ne $null) 'floating ball is visible at rest'
    Assert-True ((Get-MainWindow) -eq $null) 'no main window is shown at rest'
    Assert-True ((Get-AppWindow '清读预览') -eq $null) 'no preview is shown at rest'
    Assert-True (@(Get-Process -Name Qingdu).Count -eq 1) 'exactly one Qingdu process is running'

    $ball = Get-AppWindow '清读悬浮球'
    [QingduTestNative]::SetCursor(900, 500)
    Send-ExplorerFocus 'README.md'
    Wait-Until -Condition { (Get-AppWindow '清读预览') -ne $null } -TimeoutMilliseconds 12000 -Message 'preview opened by Explorer focus'
    Wait-Until -Condition { Test-PreviewHeading } -TimeoutMilliseconds 15000 -Message 'preview document rendered'
    $preview = Get-AppWindow '清读预览'
    $previewWidth = $preview.Right - $preview.Left
    $previewHeight = $preview.Bottom - $preview.Top
    Assert-True ($previewWidth -eq 400 -and $previewHeight -eq 360) 'preview window has the expected 400 x 360 size'
    Assert-True ((Get-AppWindow '清读悬浮球') -eq $null) 'floating ball is hidden while preview is open'
    Assert-True (Test-PreviewHeading) 'preview shows the rendered Markdown heading'
    Save-TestWindowImage -WindowHandle $preview.Hwnd -Path (Join-Path $previewDir 'preview-window.png') -Padding 12

    $insideX = [int](($preview.Left + $preview.Right) / 2)
    $insideY = [int](($preview.Top + $preview.Bottom) / 2)
    [QingduTestNative]::SetCursor($insideX, $insideY)
    Start-Sleep -Milliseconds 500
    [QingduTestNative]::SendWheel($preview.Hwnd, -120, 4, 90)
    Start-Sleep -Milliseconds 900
    $scrollLines = @(Get-Content -LiteralPath $logPath -Encoding UTF8 | Where-Object { $_ -match 'preview scroll' })
    $lastScroll = $scrollLines | Select-Object -Last 1
    Assert-True ($lastScroll -match '\\"y\\":([1-9][0-9]*)') 'mouse wheel scrolled the preview content'
    Save-TestWindowImage -WindowHandle $preview.Hwnd -Path (Join-Path $previewDir 'preview-scrolled.png') -Padding 12

    [QingduTestNative]::SetCursor(600, 420)
    Wait-Until -Condition { (Get-AppWindow '清读悬浮球') -ne $null -and (Get-AppWindow '清读预览') -eq $null } -TimeoutMilliseconds 2500 -Message 'preview to collapse after pointer leaves'
    $collapsedLog = Get-Content -LiteralPath $logPath -Encoding UTF8 -Tail 12
    Assert-True (($collapsedLog -join "`n") -match 'preview collapsed reason=pointer left') 'preview collapse records pointer leave'
    Start-Sleep -Milliseconds 900
    Assert-True ((Get-AppWindow '清读预览') -eq $null) 'same file does not immediately re-open the preview'

    $second = Start-Qingdu ('"' + $readme + '"')
    $second.WaitForExit(5000) | Out-Null
    Wait-Until -Condition { (Get-MainWindow) -ne $null } -TimeoutMilliseconds 8000 -Message 'main reader window from second instance'
    Start-Sleep -Milliseconds 1900
    $main = Get-MainWindow
    Assert-True ($main.Title -eq 'README.md · 清读') 'main window title follows the forwarded Markdown file'
    Assert-True (@(Get-Process -Name Qingdu).Count -eq 1) 'second launch forwarded to the existing single instance'
    Assert-True ([QingduTestNative]::GetForeground().ToInt64() -eq $main.Hwnd) 'main window is in the foreground after opening'
    Save-TestWindowImage -WindowHandle $main.Hwnd -Path (Join-Path $previewDir 'main-window.png') -Padding 0

    [QingduTestNative]::PostSysClose([IntPtr]$main.Hwnd) | Out-Null
    Wait-Until -Condition { (Get-AppWindow '清读悬浮球') -ne $null } -TimeoutMilliseconds 3000 -Message 'ball after closing main window'
    Start-Sleep -Milliseconds 500
    Assert-True ((Get-MainWindow) -eq $null) 'closing the main window hides it instead of exiting'
    Assert-True ((Get-AppWindow '清读悬浮球') -ne $null) 'floating ball returns after closing the main window'
    Assert-True ((Get-Process -Name Qingdu -ErrorAction SilentlyContinue) -ne $null) 'process remains alive in the background'

    Copy-Item -LiteralPath $logPath -Destination (Join-Path $previewDir 'debug-log.txt') -Force
    $helper = Start-Qingdu '--exit'
    $helper.WaitForExit(4000) | Out-Null
    Wait-Until -Condition { (Get-Process -Name Qingdu -ErrorAction SilentlyContinue) -eq $null } -TimeoutMilliseconds 4000 -Message 'clean exit'
    Assert-True ((Get-Process -Name Qingdu -ErrorAction SilentlyContinue) -eq $null) 'the app exits cleanly through its IPC command'

    Write-Host ''
    Write-Host ('DESKTOP SMOKE PASSED (' + $passes.Count + ' assertions)')
}
finally {
    [QingduTestNative]::SetCursor([int]$originalCursor[0], [int]$originalCursor[1])
}
