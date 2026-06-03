param([int]$CallingPid = $PID)

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class WinFocus {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int dwProcessId);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
}
"@

function Get-AncestorProcess {
    param([int]$StartPid, [string]$Name)
    $current = $StartPid
    $seen    = @{}
    while ($current -gt 0 -and -not $seen.ContainsKey($current)) {
        $seen[$current] = $true
        $proc = Get-Process -Id $current -ErrorAction SilentlyContinue
        if ($proc -and $proc.Name -eq $Name) { return $proc }
        # Don't break on CimInstance failure -- just stop the walk gracefully
        $wmi = Get-CimInstance Win32_Process -Filter "ProcessId=$current" -ErrorAction SilentlyContinue
        if (-not $wmi -or $wmi.ParentProcessId -eq $current) { break }
        $current = [int]$wmi.ParentProcessId
    }
    return $null
}

$wt = Get-AncestorProcess -StartPid $CallingPid -Name "WindowsTerminal"

# Fallback: if tree walk missed it (deep chain, inaccessible ancestor),
# grab the first WindowsTerminal process -- fine for the common single-instance case
if (-not $wt) {
    $wt = Get-Process -Name "WindowsTerminal" -ErrorAction SilentlyContinue | Select-Object -First 1
}

if ($wt -and $wt.MainWindowHandle -ne [IntPtr]::Zero) {
    [void][WinFocus]::AllowSetForegroundWindow($wt.Id)
    if ([WinFocus]::IsIconic($wt.MainWindowHandle)) {
        [void][WinFocus]::ShowWindow($wt.MainWindowHandle, 9)   # SW_RESTORE only if minimized
    }
    [void][WinFocus]::SetForegroundWindow($wt.MainWindowHandle)
    Write-Output "proc:ok:wt-pid=$($wt.Id)"
} else {
    Write-Output "proc:fail:no-wt-found"
}
