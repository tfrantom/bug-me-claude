param(
    [string]$Message = "Done. Ready for review."
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Speech

$wtFocusExe = "$env:USERPROFILE\.claude\bin\wt-focus.exe"
$scriptDir  = $PSScriptRoot

# Capture tab identity from process context before popup can steal focus
$wtSession   = $env:WT_SESSION
$consoleTitle = [Console]::Title

$synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
$synth.Volume = 90
$synth.SpeakAsync($Message) | Out-Null

$form               = New-Object System.Windows.Forms.Form
$form.Text          = "Claude: Done"
$form.Size          = New-Object System.Drawing.Size(440, 155)
$form.StartPosition = "CenterScreen"
$form.TopMost       = $true
$form.BackColor     = [System.Drawing.Color]::FromArgb(30, 30, 30)
$form.ForeColor     = [System.Drawing.Color]::White

$label              = New-Object System.Windows.Forms.Label
$label.Text         = $Message
$label.Location     = New-Object System.Drawing.Point(15, 18)
$label.Size         = New-Object System.Drawing.Size(400, 60)
$label.Font         = New-Object System.Drawing.Font("Segoe UI", 11)

$okButton           = New-Object System.Windows.Forms.Button
$okButton.Text      = "OK - take me back"
$okButton.Location  = New-Object System.Drawing.Point(130, 88)
$okButton.Size      = New-Object System.Drawing.Size(170, 36)
$okButton.Font      = New-Object System.Drawing.Font("Segoe UI", 10)
$okButton.DialogResult = [System.Windows.Forms.DialogResult]::OK
$okButton.BackColor = [System.Drawing.Color]::FromArgb(60, 60, 60)
$okButton.ForeColor = [System.Drawing.Color]::White
$okButton.FlatStyle = [System.Windows.Forms.FlatStyle]::Flat

$form.Controls.AddRange(@($label, $okButton))
$form.AcceptButton  = $okButton

$result = $form.ShowDialog()

if ($result -eq [System.Windows.Forms.DialogResult]::OK) {
    if (Test-Path $wtFocusExe) {
        # Identify and focus using the same signals as ask-question
        $tabName = (& $wtFocusExe capture-self 2>$null)
        if ([string]::IsNullOrWhiteSpace($tabName)) {
            # fallback: strip spinner from console title, try by name
            $stripped = $consoleTitle
            if ($stripped.Length -gt 0) {
                $code = [int][char]$stripped[0]
                if ($code -ge 0x2800 -and $code -le 0x28FF) {
                    $stripped = $stripped.Substring(1).TrimStart()
                }
            }
            $tabName = $stripped
        }
        if (-not [string]::IsNullOrWhiteSpace($tabName)) {
            & $wtFocusExe focus $tabName 2>$null | Out-Null
        }
    } else {
        # wt-focus.exe not found, fall back to proc approach
        & "$scriptDir\focus-by-proc.ps1"
    }
}
