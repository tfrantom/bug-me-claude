# bug-me-claude

A notification and check-in skill for [Claude Code](https://claude.ai/code) on Windows.
Lets Claude interrupt you during long autonomous tasks -- either to say it's done, or to
ask a blocking question and wait for your answer.

## What it does

**notify-done** -- Claude signals task completion. A popup appears, TTS speaks the message,
clicking OK returns focus to Claude's terminal tab.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File "$env:USERPROFILE\.claude\bin\notify-done.ps1" `
  -Message "Tests are passing, ready for review"
```

**ask-question** -- Claude has a blocking question. A popup appears with a text input,
TTS speaks the question, you type an answer and click Send. The answer comes back as the
stdout of the Bash tool call -- Claude reads it and keeps going. No polling, no extra turns.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File "$env:USERPROFILE\.claude\bin\ask-question.ps1" `
  -Question "Should I rewrite the auth module or patch the existing one?" `
  -Detail "Rewriting takes ~2 hours. Patching leaves tech debt."
```

## Prerequisites

- Windows 10/11
- [Windows Terminal](https://aka.ms/terminal) version 1.24 or later
  (versions 1.23.x had a regression where `focus-tab` opened new tabs instead of switching)
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (for building wt-focus.exe)
- PowerShell 5.1 (ships with Windows 10)

## Installation

```powershell
cd C:\path\to\bug-me-claude
powershell.exe -NoProfile -ExecutionPolicy Bypass -File install.ps1
```

The installer will:
1. Build and publish `wt-focus.exe` to `~/.claude/bin/`
2. Copy the PowerShell scripts to `~/.claude/bin/`
3. Add the required permissions to `~/.claude/settings.json`
4. Print a snippet to add to `~/.claude/CLAUDE.md`

## How to tell Claude to use it

Add this to your `~/.claude/CLAUDE.md`:

```markdown
## bug-me-claude

You have a notification and check-in skill installed at `$env:USERPROFILE\.claude\bin\`.
Use it during long autonomous tasks to interrupt the user when you need review or have a
blocking question.

notify-done (call when a task finishes):
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\.claude\bin\notify-done.ps1" -Message "Short summary"

ask-question (answer returned as Bash stdout, Claude reads it and continues):
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\.claude\bin\ask-question.ps1" -Question "Brief spoken question" -Detail "Longer popup text"

Default posture: use proactively. The user wants check-ins, not silence.
```

## How it works

### Tab focus restoration

The tricky part is getting focus back to the right Windows Terminal tab after the popup
closes. WT uses XAML Islands for its tab UI, which means classic Win32 tricks (SendMessage,
synthetic mouse clicks, UIAutomation SelectionItemPattern) all fail. The only thing that
works is `wt.exe focus-tab -t N`, WT's own CLI.

**Tab identification** is the hard part. The index N must be determined before the popup
appears, because by the time the user dismisses it they may have been on a different tab
for the entire task duration. The approach:

1. `ask-question.ps1` reads `$env:WT_SESSION` (unique GUID per WT tab, instant from
   process context) and `[Console]::Title` (the process title) at startup -- before TTS,
   before the popup, while still in the correct tab.
2. Both signals are passed to `wt-focus.exe` as CLI args.
3. C# tries two identification strategies:
   - **Signal 1**: strip Claude Code's braille spinner prefix from Console.Title, look for
     a UIAutomation TabItem whose name contains that string. Works for default tab names.
   - **Signal 2**: walk the process parent chain to find our direct WT child ancestor,
     then filter WT's direct children to shell-only processes (excluding OpenConsole, conhost),
     sort by StartTime, and use our shell's position as the UIAutomation tab index. Works
     for renamed tabs.

The key discovery: WT spawns exactly 2 direct child processes per tab (OpenConsole PTY
host + shell). Without filtering out OpenConsole, the sorted index is doubled and points
to the wrong tab. Shell-only filtering gives the correct 1:1 mapping.

## Project structure

```
bug-me-claude/
  install.ps1               one-click installer
  README.md                 this file
  scripts/
    ask-question.ps1        thin shim: captures WT_SESSION + title, calls wt-focus.exe
    notify-done.ps1         popup + TTS notification with focus restoration
    focus-by-proc.ps1       fallback: walk process tree to find WT, SetForegroundWindow
    focus-by-title.ps1      UIAutomation tab enumeration + wt focus-tab
  wt-focus/
    Program.cs              C# source: capture, focus, ask-question modes
    wt-focus.csproj         .NET 10, UseWPF + UseWindowsForms, System.Speech NuGet
  session-context.md        context dump for resuming dev sessions
```

## wt-focus.exe modes

```
wt-focus.exe capture                    print name of currently selected tab
wt-focus.exe capture-self              print name of tab our process is running in
wt-focus.exe focus "tab name"          switch to tab matching name (substring)
wt-focus.exe ask-question              (see ask-question.ps1 for full usage)
  --session <WT_SESSION_GUID>
  --title   <ConsoleTitle>
  --question <text>
  --detail  <text>
```
