param(
    [string]$Mode  = "focus",   # "capture" | "focus"
    [string]$Title = ""
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class WinFocusTitle {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
}
"@

$logFile = "$PSScriptRoot\focus-debug.log"
function Write-Log {
    param([string]$Msg)
    $ts = Get-Date -Format "HH:mm:ss.fff"
    "[$ts] [FBT] $Msg" | Add-Content -Path $logFile -Encoding UTF8
}

$wtExe = "$env:LOCALAPPDATA\Microsoft\WindowsApps\wt.exe"

Write-Log "mode=[$Mode] title=[$Title]"

$desktop = [System.Windows.Automation.AutomationElement]::RootElement
$wtCond  = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ClassNameProperty,
    "CASCADIA_HOSTING_WINDOW_CLASS"
)
$tabCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::TabItem
)

$wtWindows = $desktop.FindAll([System.Windows.Automation.TreeScope]::Children, $wtCond)
Write-Log "WT windows found: $($wtWindows.Count)"

if ($Mode -eq "capture") {
    foreach ($wt in $wtWindows) {
        $tabs     = $wt.FindAll([System.Windows.Automation.TreeScope]::Descendants, $tabCond)
        $allNames = $tabs | ForEach-Object { $_.Current.Name }
        Write-Log "capture: all tabs: [$($allNames -join ' | ')]"
        Write-Host "capture-tabs:[$($allNames -join ' | ')]"
        foreach ($tab in $tabs) {
            try {
                $sel = $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
                if ($sel.Current.IsSelected) {
                    Write-Log "capture: selected tab: [$($tab.Current.Name)]"
                    Write-Output $tab.Current.Name
                    exit 0
                }
            } catch {}
        }
    }
    Write-Log "capture: no selected tab found"
    Write-Output ""
    exit 1
}

# focus mode
foreach ($wt in $wtWindows) {
    $hwnd = [IntPtr]$wt.Current.NativeWindowHandle
    $tabs = $wt.FindAll([System.Windows.Automation.TreeScope]::Descendants, $tabCond)

    $targetIndex  = -1
    $currentIndex = -1
    $allTabNames  = @()

    for ($i = 0; $i -lt $tabs.Count; $i++) {
        $name   = $tabs[$i].Current.Name
        $autoId = $tabs[$i].Current.AutomationId
        $allTabNames += $name
        if ($name -like "*$Title*") { $targetIndex = $i }
        try {
            $s = $tabs[$i].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
            if ($s.Current.IsSelected) { $currentIndex = $i }
        } catch {}
        Write-Log "focus: tab[$i] name=[$name] automationId=[$autoId]"
    }

    $tabList = for ($i = 0; $i -lt $allTabNames.Count; $i++) {
        "$i=[$($allTabNames[$i])]"
    }
    Write-Log "focus: tabs: $($tabList -join ', ')  |  cur=$currentIndex  tgt=$targetIndex"
    Write-Host "tabs:[$($allTabNames -join ' | ')]:cur=$currentIndex:tgt=$targetIndex"

    if ($targetIndex -lt 0) {
        Write-Log "focus: no tab matched Title=[$Title] -- skipping this WT window"
        continue
    }

    try {
        $isMinimized = [WinFocusTitle]::IsIconic($hwnd)
        Write-Log "focus: hwnd=$hwnd  minimized=$isMinimized"
        if ($isMinimized) {
            [void][WinFocusTitle]::ShowWindow($hwnd, 9)
        }
        [void][WinFocusTitle]::SetForegroundWindow($hwnd)

        $wtCmd = "$wtExe -w 0 focus-tab -t $targetIndex"
        Write-Log "focus: running: $wtCmd"
        & $wtExe -w 0 focus-tab -t $targetIndex
        $wtExit = $LASTEXITCODE
        Write-Log "focus: wt exit code: $wtExit"

        Write-Output "title:ok:tab=[$($allTabNames[$targetIndex])]"
        exit 0
    } catch {
        Write-Log "focus: exception: $_"
        Write-Output "title:fail:$_"
        exit 1
    }
}

Write-Log "focus: exhausted all WT windows without match for Title=[$Title]"
Write-Output "title:fail:no-tab-matching=[$Title]"
exit 1
