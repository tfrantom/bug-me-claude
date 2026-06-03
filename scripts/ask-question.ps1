param(
    [string]$Question = "Claude has a question.",
    [string]$Detail   = ""
)

$wtFocusExe = "$env:USERPROFILE\.claude\bin\wt-focus.exe"

Write-Output (& $wtFocusExe ask-question `
    --session  $env:WT_SESSION `
    --title    ([Console]::Title) `
    --question $Question `
    --detail   $Detail)
