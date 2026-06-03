param(
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$binDir   = "$env:USERPROFILE\.claude\bin"
$claudeDir = "$env:USERPROFILE\.claude"

Write-Host "bug-me-claude installer"
Write-Host "-----------------------"

# Ensure ~/.claude/bin exists
if (-not (Test-Path $binDir)) {
    New-Item -ItemType Directory -Path $binDir | Out-Null
    Write-Host "Created $binDir"
}

# Build wt-focus.exe
if (-not $SkipBuild) {
    Write-Host "Building wt-focus.exe..."
    $wtFocusDir = Join-Path $PSScriptRoot "wt-focus"
    if (-not (Test-Path $wtFocusDir)) {
        Write-Error "wt-focus/ directory not found. Run from the bug-me-claude project root."
    }
    Push-Location $wtFocusDir
    try {
        dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true -o $binDir -c Release
        if ($LASTEXITCODE -ne 0) { Write-Error "dotnet publish failed" }
        Write-Host "wt-focus.exe published to $binDir"
    } finally {
        Pop-Location
    }
} else {
    Write-Host "Skipping build (-SkipBuild)"
}

# Copy PowerShell scripts
Write-Host "Copying scripts..."
$scripts = @("ask-question.ps1", "notify-done.ps1", "focus-by-title.ps1", "focus-by-proc.ps1")
foreach ($script in $scripts) {
    $src = Join-Path $PSScriptRoot "scripts\$script"
    if (Test-Path $src) {
        Copy-Item $src $binDir -Force
        Write-Host "  Copied $script"
    } else {
        Write-Warning "  Not found: $src"
    }
}

# Update settings.json permissions
$settingsPath = "$claudeDir\settings.json"
if (Test-Path $settingsPath) {
    $settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
    if (-not $settings.permissions) {
        $settings | Add-Member -NotePropertyName permissions -NotePropertyValue ([PSCustomObject]@{})
    }
    if (-not $settings.permissions.allow) {
        $settings.permissions | Add-Member -NotePropertyName allow -NotePropertyValue @()
    }
    $needed = @(
        "Bash(powershell.exe*notify-done*)",
        "Bash(powershell.exe*ask-question*)",
        "Bash(powershell.exe*focus-by*)",
        "Bash(*wt-focus*)"
    )
    $existing = @($settings.permissions.allow)
    $added = @()
    foreach ($rule in $needed) {
        if ($existing -notcontains $rule) {
            $existing += $rule
            $added += $rule
        }
    }
    $settings.permissions.allow = $existing
    $settings | ConvertTo-Json -Depth 10 | Set-Content $settingsPath -Encoding UTF8
    if ($added.Count -gt 0) {
        Write-Host "Added permissions to settings.json: $($added -join ', ')"
    } else {
        Write-Host "settings.json permissions already up to date"
    }
} else {
    Write-Warning "~/.claude/settings.json not found -- you may need to add permissions manually"
}

# Print CLAUDE.md snippet
Write-Host ""
Write-Host "Done. Add the following to ~/.claude/CLAUDE.md:"
Write-Host "================================================"
Write-Host @"

## bug-me-claude

You have a notification and check-in skill installed at `$env:USERPROFILE\.claude\bin\`.
Use it during long autonomous tasks to interrupt the user when you need review or have
a blocking question.

notify-done (call when a task finishes):
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "`$env:USERPROFILE\.claude\bin\notify-done.ps1" -Message "Short summary"

ask-question (answer returned as Bash stdout, Claude reads it and continues):
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "`$env:USERPROFILE\.claude\bin\ask-question.ps1" -Question "Brief spoken question" -Detail "Longer popup text"

Default posture: use proactively. The user wants check-ins, not silence.
"@
