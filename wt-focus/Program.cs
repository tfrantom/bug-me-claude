using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;

namespace wt_focus
{
    internal class Program
    {
        // Windows Terminal uses this window class for its top-level window
        private const string WtWindowClass = "CASCADIA_HOSTING_WINDOW_CLASS";

        static int Main(string[] args)
        {
            if (args.Length == 0)
            {
                Console.Error.WriteLine("Usage:");
                Console.Error.WriteLine("  wt-focus.exe capture              -> prints selected tab name");
                Console.Error.WriteLine("  wt-focus.exe capture-self         -> prints name of tab WE are running in");
                Console.Error.WriteLine("  wt-focus.exe focus \"tab name\"     -> switches to matching tab");
                Console.Error.WriteLine("  wt-focus.exe ask-question --session <guid> --title <title> --question <text> --detail <text>");
                Console.Error.WriteLine("  wt-focus.exe notify-done --session <guid> --title <title> --message <text>");
                return 1;
            }

            string command = args[0].ToLowerInvariant();

            switch (command)
            {
                case "capture":
                    return RunCapture();
                case "capture-self":
                    return RunCaptureSelf();
                case "focus":
                    if (args.Length < 2)
                    {
                        Console.Error.WriteLine("focus requires a tab name argument");
                        return 1;
                    }
                    return RunFocus(args[1]);
                case "ask-question":
                    return RunAskQuestion(args);
                case "notify-done":
                    return RunNotifyDone(args);
                default:
                    Console.Error.WriteLine($"Unknown command: {args[0]}");
                    return 1;
            }
        }

        // ── notify-done ─────────────────────────────────────────────────────────────

        static int RunNotifyDone(string[] args)
        {
            AqLog("=== notify-done START ===");

            var namedArgs = ParseNamedArgs(args);
            namedArgs.TryGetValue("title",   out string? title);
            namedArgs.TryGetValue("message", out string? message);

            message ??= "Done. Ready for review.";
            title   ??= "";

            AqLog($"title=[{title}] message=[{message}]");

            // ── Tab identification (same two signals as ask-question) ─────────────
            string? tabName = null;

            if (!string.IsNullOrWhiteSpace(title))
            {
                tabName = FindTabByTitle(title);
                if (tabName != null)
                    AqLog($"Tab identified via Signal1: [{tabName}]");
            }

            if (tabName == null)
            {
                AqLog("Signal1 did not match, trying Signal2 (process walk)");
                tabName = FindTabByProcessWalk();
                if (tabName != null)
                    AqLog($"Tab identified via Signal2: [{tabName}]");
            }

            if (tabName == null)
                AqLog("Both signals failed — focus step will be skipped");

            // ── TTS ───────────────────────────────────────────────────────────────
            try
            {
                var synth = new SpeechSynthesizer();
                synth.Volume = 90;
                synth.SpeakAsync(message);
            }
            catch (Exception ex)
            {
                AqLog($"TTS error (non-fatal): {ex.Message}");
            }

            // ── WinForms popup ────────────────────────────────────────────────────
            var thread = new System.Threading.Thread(() =>
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var form = new Form
                {
                    Text            = "Claude: Done",
                    Size            = new Size(440, 155),
                    StartPosition   = FormStartPosition.CenterScreen,
                    TopMost         = true,
                    BackColor       = Color.FromArgb(30, 30, 30),
                    ForeColor       = Color.White,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox     = false,
                    MinimizeBox     = false,
                };

                var label = new Label
                {
                    Text      = message,
                    Location  = new Point(15, 18),
                    Size      = new Size(400, 60),
                    Font      = new Font("Segoe UI", 11),
                    ForeColor = Color.White,
                    BackColor = Color.Transparent,
                };

                var okButton = new Button
                {
                    Text         = "OK - take me back",
                    Location     = new Point(130, 88),
                    Size         = new Size(170, 36),
                    Font         = new Font("Segoe UI", 10),
                    DialogResult = DialogResult.OK,
                    BackColor    = Color.FromArgb(60, 60, 60),
                    ForeColor    = Color.White,
                    FlatStyle    = FlatStyle.Flat,
                };

                form.Controls.AddRange(new Control[] { label, okButton });
                form.AcceptButton = okButton;
                form.ShowDialog();
            });

            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join();

            // ── Focus restoration ─────────────────────────────────────────────────
            if (!string.IsNullOrWhiteSpace(tabName))
            {
                AqLog($"Restoring focus to tab: [{tabName}]");
                RunFocus(tabName);
            }
            else
            {
                AqLog("Skipping focus restoration (no tab identified)");
            }

            AqLog("=== notify-done END ===");
            return 0;
        }

        // ── ask-question ────────────────────────────────────────────────────────────

        static readonly string AqLogFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude", "bin", "focus-debug.log");

        static void AqLog(string msg)
        {
            try
            {
                string ts = DateTime.Now.ToString("HH:mm:ss.fff");
                string line = $"[{ts}] [AQ] {msg}";
                File.AppendAllText(AqLogFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { /* never crash on logging */ }
        }

        /// <summary>
        /// Parses named args like --session <v> --title <v> --question <v> --detail <v>.
        /// </summary>
        static Dictionary<string, string> ParseNamedArgs(string[] args)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < args.Length - 1; i++)
            {
                if (args[i].StartsWith("--"))
                {
                    string key = args[i].Substring(2);
                    result[key] = args[i + 1];
                    i++; // skip value
                }
            }
            return result;
        }

        /// <summary>
        /// Signal 1: strip leading braille spinner from --title and look for a matching TabItem.
        /// </summary>
        static string? FindTabByTitle(string rawTitle)
        {
            AqLog($"Signal1: rawTitle=[{rawTitle}]");

            // Strip leading braille spinner (U+2800–U+28FF)
            string stripped = rawTitle;
            if (stripped.Length > 0)
            {
                int code = (int)stripped[0];
                if (code >= 0x2800 && code <= 0x28FF)
                    stripped = stripped.Substring(1).TrimStart();
            }

            AqLog($"Signal1: strippedTitle=[{stripped}]");

            if (string.IsNullOrWhiteSpace(stripped))
                return null;

            var tabs = GetWtTabs(out string? error);
            if (tabs == null)
            {
                AqLog($"Signal1: GetWtTabs failed: {error}");
                return null;
            }

            foreach (var (element, index) in tabs)
            {
                try
                {
                    string name = element.Current.Name;
                    if (name.Contains(stripped, StringComparison.OrdinalIgnoreCase))
                    {
                        AqLog($"Signal1: matched tab[{index}] name=[{name}]");
                        return name;
                    }
                }
                catch (ElementNotAvailableException) { }
            }

            AqLog("Signal1: no matching tab found");
            return null;
        }

        /// <summary>
        /// Signal 2: walk own parent chain to WT, find our direct-child slot, map to tab index.
        /// </summary>
        static string? FindTabByProcessWalk()
        {
            AqLog("Signal2: starting process walk");

            // Find WindowsTerminal.exe
            Process[] wtProcs = Process.GetProcessesByName("WindowsTerminal");
            if (wtProcs.Length == 0)
            {
                AqLog("Signal2: WindowsTerminal.exe not found");
                return null;
            }
            Process wtProc = wtProcs[0];
            AqLog($"Signal2: WT PID={wtProc.Id}");

            // Walk our own parent chain up to WT
            int wtPid = wtProc.Id;
            int currentPid = Process.GetCurrentProcess().Id;
            int directChildPid = -1;

            // Build parent map using snapshot
            var parentMap = BuildParentMap();

            // Walk: currentPid -> parent -> ... until parent == wtPid
            int walker = currentPid;
            while (parentMap.TryGetValue(walker, out int parentPid) && parentPid != 0)
            {
                if (parentPid == wtPid)
                {
                    directChildPid = walker;
                    break;
                }
                walker = parentPid;
            }

            if (directChildPid == -1)
            {
                AqLog("Signal2: could not find direct child of WT in own parent chain");
                return null;
            }
            AqLog($"Signal2: direct child of WT in our chain: PID={directChildPid}");

            // Get all direct children of WT, sort by StartTime
            List<Process> children = GetDirectChildren(wtPid);
            children.Sort((a, b) =>
            {
                try { return a.StartTime.CompareTo(b.StartTime); }
                catch { return 0; }
            });

            AqLog($"Signal2: WT has {children.Count} direct children (all)");

            // Filter to shell-only processes — exclude PTY hosts (OpenConsole, conhost)
            // because WT spawns 2 processes per tab: one PTY host + one shell.
            // UIAutomation tab indices correspond only to the shell processes.
            Process ourDirectWtChild;
            try { ourDirectWtChild = Process.GetProcessById(directChildPid); }
            catch
            {
                AqLog($"Signal2: could not open directChildPid={directChildPid}");
                return null;
            }

            var shellChildren = children
                .Where(p => {
                    try
                    {
                        var name = p.ProcessName;
                        return !name.Equals("OpenConsole", StringComparison.OrdinalIgnoreCase)
                            && !name.Equals("conhost", StringComparison.OrdinalIgnoreCase);
                    }
                    catch { return false; }
                })
                .ToList();

            AqLog($"Signal2: shell-only children count={shellChildren.Count}");
            for (int i = 0; i < shellChildren.Count; i++)
            {
                try { AqLog($"Signal2: shellChild[{i}] PID={shellChildren[i].Id} Name={shellChildren[i].ProcessName}"); }
                catch { AqLog($"Signal2: shellChild[{i}] PID={shellChildren[i].Id} Name=?"); }
            }

            int ourIndex = shellChildren.FindIndex(p => p.Id == ourDirectWtChild.Id);
            if (ourIndex == -1)
                AqLog($"Signal2: directChildPid={directChildPid} not found in shell-only list");
            else
                AqLog($"Signal2: matched shell-only index {ourIndex}");

            if (ourIndex == -1)
            {
                AqLog($"Signal2: directChildPid={directChildPid} not found in WT children list");
                return null;
            }

            var tabs = GetWtTabs(out string? tabError);
            if (tabs == null)
            {
                AqLog($"Signal2: GetWtTabs failed: {tabError}");
                return null;
            }

            if (ourIndex >= tabs.Count)
            {
                AqLog($"Signal2: index {ourIndex} out of range ({tabs.Count} tabs)");
                return null;
            }

            try
            {
                string tabName = tabs[ourIndex].element.Current.Name;
                AqLog($"Signal2: tab[{ourIndex}] name=[{tabName}]");
                return tabName;
            }
            catch (ElementNotAvailableException ex)
            {
                AqLog($"Signal2: tab element unavailable: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Builds a PID -> parentPID map for all running processes.
        /// </summary>
        static Dictionary<int, int> BuildParentMap()
        {
            var map = new Dictionary<int, int>();
            IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
                return map;
            try
            {
                var entry = new NativeMethods.PROCESSENTRY32W();
                entry.dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>();
                if (!NativeMethods.Process32FirstW(snapshot, ref entry))
                    return map;
                do
                {
                    map[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
                } while (NativeMethods.Process32NextW(snapshot, ref entry));
            }
            finally
            {
                NativeMethods.CloseHandle(snapshot);
            }
            return map;
        }

        /// <summary>
        /// Full ask-question flow: identify tab, show popup with TTS, return answer to stdout,
        /// then restore focus.
        /// </summary>
        static int RunAskQuestion(string[] args)
        {
            AqLog("=== ask-question START ===");

            var namedArgs = ParseNamedArgs(args);
            namedArgs.TryGetValue("session", out string? session);
            namedArgs.TryGetValue("title",   out string? title);
            namedArgs.TryGetValue("question", out string? question);
            namedArgs.TryGetValue("detail",   out string? detail);

            question ??= "Claude has a question.";
            detail   ??= "";
            title    ??= "";
            session  ??= "";

            AqLog($"session=[{session}] title=[{title}]");
            AqLog($"question=[{question}]");
            AqLog($"detail=[{detail}]");

            // ── Tab identification ────────────────────────────────────────────────
            string? tabName = null;

            // Signal 1: title match
            if (!string.IsNullOrWhiteSpace(title))
            {
                tabName = FindTabByTitle(title);
                if (tabName != null)
                    AqLog($"Tab identified via Signal1: [{tabName}]");
            }

            // Signal 2: process walk fallback
            if (tabName == null)
            {
                AqLog("Signal1 did not match, trying Signal2 (process walk)");
                tabName = FindTabByProcessWalk();
                if (tabName != null)
                    AqLog($"Tab identified via Signal2: [{tabName}]");
            }

            if (tabName == null)
                AqLog("Both signals failed — focus step will be skipped");

            // ── WinForms popup + TTS ──────────────────────────────────────────────
            var (answer, restoreFocus) = ShowAskQuestionDialog(question, detail);
            AqLog($"Answer received: [{answer}] restoreFocus={restoreFocus}");

            // Write answer to stdout so calling PowerShell captures it
            Console.WriteLine(answer);

            // ── Focus restoration ─────────────────────────────────────────────────
            if (restoreFocus && !string.IsNullOrWhiteSpace(tabName))
            {
                AqLog($"Restoring focus to tab: [{tabName}]");
                RunFocus(tabName);
            }
            else if (!restoreFocus)
            {
                AqLog("Skipping focus restoration (user chose 'Send, stay here')");
            }
            else
            {
                AqLog("Skipping focus restoration (no tab identified)");
            }

            AqLog("=== ask-question END ===");
            return 0;
        }

        /// <summary>
        /// Shows the WinForms ask-question popup with TTS, blocks until submitted.
        /// Returns the text the user typed and whether to restore focus.
        /// </summary>
        static (string answer, bool restoreFocus) ShowAskQuestionDialog(string question, string detail)
        {
            // TTS — fire and forget
            try
            {
                var synth = new SpeechSynthesizer();
                synth.Volume = 90;
                synth.SpeakAsync(question);
            }
            catch (Exception ex)
            {
                AqLog($"TTS error (non-fatal): {ex.Message}");
            }

            string answer = "";
            bool restoreFocus = true;

            // WinForms must run on an STA thread
            var thread = new System.Threading.Thread(() =>
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var form = new Form
                {
                    Text          = "Claude: Question",
                    Size          = new Size(480, 280),
                    StartPosition = FormStartPosition.CenterScreen,
                    TopMost       = true,
                    BackColor     = Color.FromArgb(30, 30, 30),
                    ForeColor     = Color.White,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox   = false,
                    MinimizeBox   = false,
                };

                var qLabel = new Label
                {
                    Text     = question,
                    Location = new Point(15, 15),
                    Size     = new Size(445, 40),
                    Font     = new Font("Segoe UI", 11, FontStyle.Bold),
                    ForeColor = Color.White,
                    BackColor = Color.Transparent,
                };

                var dLabel = new Label
                {
                    Text      = detail,
                    Location  = new Point(15, 58),
                    Size      = new Size(445, 40),
                    Font      = new Font("Segoe UI", 9),
                    ForeColor = Color.LightGray,
                    BackColor = Color.Transparent,
                };

                var textBox = new TextBox
                {
                    Location   = new Point(15, 105),
                    Size       = new Size(445, 100),
                    Multiline  = true,
                    ScrollBars = ScrollBars.Vertical,
                    BackColor  = Color.FromArgb(50, 50, 50),
                    ForeColor  = Color.White,
                    Font       = new Font("Consolas", 10),
                };

                var okButton = new Button
                {
                    Text         = "Send answer",
                    Location     = new Point(15, 218),
                    Size         = new Size(215, 36),
                    Font         = new Font("Segoe UI", 10),
                    DialogResult = DialogResult.OK,
                    BackColor    = Color.FromArgb(60, 60, 60),
                    ForeColor    = Color.White,
                    FlatStyle    = FlatStyle.Flat,
                };

                var stayButton = new Button
                {
                    Text         = "Send, stay here",
                    Location     = new Point(245, 218),
                    Size         = new Size(215, 36),
                    Font         = new Font("Segoe UI", 10),
                    DialogResult = DialogResult.No,
                    BackColor    = Color.FromArgb(60, 60, 60),
                    ForeColor    = Color.White,
                    FlatStyle    = FlatStyle.Flat,
                };

                form.Controls.AddRange(new Control[] { qLabel, dLabel, textBox, okButton, stayButton });
                form.AcceptButton = okButton;
                form.Shown += (s, e) => textBox.Focus();

                var result = form.ShowDialog();

                if (result == DialogResult.OK)
                {
                    answer = textBox.Text;
                    restoreFocus = true;
                }
                else if (result == DialogResult.No)
                {
                    answer = textBox.Text;
                    restoreFocus = false;
                }
            });

            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join();

            return (answer, restoreFocus);
        }

        // ── end ask-question ─────────────────────────────────────────────────────

        /// <summary>
        /// Finds the currently selected Windows Terminal tab and prints its name to stdout.
        /// Tries capture-self first; falls back to UIAutomation selected-tab approach.
        /// </summary>
        static int RunCapture()
        {
            // Try capture-self first (works even when tab has been renamed)
            string? selfTabName = TryGetSelfTabName(out string? selfError);
            if (selfTabName != null)
            {
                Console.WriteLine(selfTabName);
                return 0;
            }

            Console.Error.WriteLine($"capture-self fallback failed ({selfError}), using UIAutomation selected-tab approach");

            var tabs = GetWtTabs(out string? error);
            if (tabs == null)
            {
                Console.Error.WriteLine($"capture failed: {error}");
                return 1;
            }

            foreach (var (element, index) in tabs)
            {
                try
                {
                    var sip = element.GetCurrentPattern(SelectionItemPattern.Pattern) as SelectionItemPattern;
                    if (sip != null && sip.Current.IsSelected)
                    {
                        string name = element.Current.Name;
                        Console.WriteLine(name);
                        return 0;
                    }
                }
                catch (ElementNotAvailableException)
                {
                    // Tab disappeared mid-enumeration, skip it
                }
            }

            Console.Error.WriteLine("capture failed: no selected tab found");
            return 1;
        }

        /// <summary>
        /// Identifies which WT tab we are running in by matching WT_SESSION env vars,
        /// then outputs that tab's display name to stdout.
        /// </summary>
        static int RunCaptureSelf()
        {
            string? tabName = TryGetSelfTabName(out string? error);
            if (tabName == null)
            {
                Console.Error.WriteLine($"capture-self failed: {error}");
                return 1;
            }
            Console.WriteLine(tabName);
            return 0;
        }

        /// <summary>
        /// Core logic: find our tab by WT_SESSION matching.
        /// Returns the tab name, or null + error on failure.
        /// </summary>
        static string? TryGetSelfTabName(out string? error)
        {
            error = null;

            // 1. Read our own WT_SESSION GUID
            string? ourSession = Environment.GetEnvironmentVariable("WT_SESSION");
            if (string.IsNullOrEmpty(ourSession))
            {
                error = "WT_SESSION env var not set (not running inside Windows Terminal?)";
                return null;
            }

            Console.Error.WriteLine($"Our WT_SESSION: {ourSession}");

            // 2. Find WindowsTerminal.exe process
            Process[] wtProcs = Process.GetProcessesByName("WindowsTerminal");
            if (wtProcs.Length == 0)
            {
                error = "WindowsTerminal.exe process not found";
                return null;
            }

            // Use the first WT instance (most users have only one)
            Process wtProc = wtProcs[0];
            Console.Error.WriteLine($"Found WindowsTerminal.exe PID={wtProc.Id}");

            // 3. Get all direct children of the WT process
            List<Process> children = GetDirectChildren(wtProc.Id);
            Console.Error.WriteLine($"Found {children.Count} direct child(ren) of WT");

            if (children.Count == 0)
            {
                error = "No child processes found under WindowsTerminal.exe";
                return null;
            }

            // 4. For each child, try to read its WT_SESSION and find the match
            // Sort by StartTime first (creation order = tab left-to-right order)
            children.Sort((a, b) =>
            {
                try { return a.StartTime.CompareTo(b.StartTime); }
                catch { return 0; }
            });

            int ourTabIndex = -1;
            for (int i = 0; i < children.Count; i++)
            {
                Process child = children[i];
                string childName;
                try { childName = child.ProcessName; } catch { childName = "?"; }

                Console.Error.WriteLine($"  Child[{i}] PID={child.Id} Name={childName}");

                try
                {
                    string? childSession = ReadWtSessionFromProcess(child.Id);
                    Console.Error.WriteLine($"    WT_SESSION={childSession ?? "<not found>"}");

                    if (ourSession.Equals(childSession, StringComparison.OrdinalIgnoreCase))
                    {
                        ourTabIndex = i;
                        Console.Error.WriteLine($"    *** MATCH at index {i} ***");
                        break;
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"    Could not read env: {ex.Message}");
                }
            }

            if (ourTabIndex == -1)
            {
                // Try recursing one more level: WT children may themselves spawn shells
                // that then spawn wt-focus. Walk grandchildren too.
                Console.Error.WriteLine("No direct child matched. Trying grandchildren...");
                ourTabIndex = FindSessionInGrandchildren(children, ourSession, out int resolvedIndex);
                if (ourTabIndex != -1)
                {
                    Console.Error.WriteLine($"Matched at grandchild level, parent tab index = {ourTabIndex}");
                }
            }

            if (ourTabIndex == -1)
            {
                error = $"No child of WindowsTerminal.exe has WT_SESSION={ourSession}";
                return null;
            }

            // 5. Use UIAutomation to get the tab name at ourTabIndex
            var tabs = GetWtTabs(out string? tabError);
            if (tabs == null)
            {
                error = $"Found tab index {ourTabIndex} but UIAutomation failed: {tabError}";
                return null;
            }

            if (ourTabIndex >= tabs.Count)
            {
                error = $"Tab index {ourTabIndex} out of range (only {tabs.Count} tab(s) found via UIAutomation)";
                return null;
            }

            try
            {
                string tabName = tabs[ourTabIndex].element.Current.Name;
                Console.Error.WriteLine($"Tab[{ourTabIndex}] name = \"{tabName}\"");
                return tabName;
            }
            catch (ElementNotAvailableException ex)
            {
                error = $"Tab element at index {ourTabIndex} not available: {ex.Message}";
                return null;
            }
        }

        /// <summary>
        /// Searches grandchildren of the given direct-children list for a WT_SESSION match.
        /// Returns the direct-child index (tab index) that owns the matching grandchild.
        /// </summary>
        static int FindSessionInGrandchildren(List<Process> children, string targetSession, out int resolvedIndex)
        {
            resolvedIndex = -1;
            for (int i = 0; i < children.Count; i++)
            {
                List<Process> grandchildren = GetDirectChildren(children[i].Id);
                // Sort grandchildren by start time
                grandchildren.Sort((a, b) =>
                {
                    try { return a.StartTime.CompareTo(b.StartTime); }
                    catch { return 0; }
                });

                foreach (var gc in grandchildren)
                {
                    try
                    {
                        string? gcSession = ReadWtSessionFromProcess(gc.Id);
                        if (targetSession.Equals(gcSession, StringComparison.OrdinalIgnoreCase))
                        {
                            resolvedIndex = i;
                            return i;
                        }
                    }
                    catch { /* skip */ }
                }
            }
            return -1;
        }

        /// <summary>
        /// Returns all direct child processes of the given parent PID.
        /// </summary>
        static List<Process> GetDirectChildren(int parentPid)
        {
            var result = new List<Process>();
            // Use CreateToolhelp32Snapshot to enumerate processes
            IntPtr snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
                return result;

            try
            {
                var entry = new NativeMethods.PROCESSENTRY32W();
                entry.dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>();

                if (!NativeMethods.Process32FirstW(snapshot, ref entry))
                    return result;

                do
                {
                    if (entry.th32ParentProcessID == (uint)parentPid)
                    {
                        try
                        {
                            var proc = Process.GetProcessById((int)entry.th32ProcessID);
                            result.Add(proc);
                        }
                        catch { /* process may have exited */ }
                    }
                } while (NativeMethods.Process32NextW(snapshot, ref entry));
            }
            finally
            {
                NativeMethods.CloseHandle(snapshot);
            }

            return result;
        }

        /// <summary>
        /// Reads the WT_SESSION environment variable from another process via PEB walking.
        /// Returns null if not found or on error.
        /// </summary>
        static string? ReadWtSessionFromProcess(int pid)
        {
            // Open the target process for reading
            IntPtr hProcess = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_VM_READ | NativeMethods.PROCESS_QUERY_INFORMATION,
                false, (uint)pid);

            if (hProcess == IntPtr.Zero)
                return null;

            try
            {
                // Get the PEB address via NtQueryInformationProcess
                var pbi = new NativeMethods.PROCESS_BASIC_INFORMATION();
                int status = NativeMethods.NtQueryInformationProcess(
                    hProcess,
                    0, // ProcessBasicInformation
                    ref pbi,
                    Marshal.SizeOf<NativeMethods.PROCESS_BASIC_INFORMATION>(),
                    out _);

                if (status != 0)
                    return null;

                // Read PEB structure to get ProcessParameters pointer
                // PEB layout (x64):
                //   offset 0x00: InheritedAddressSpace (BYTE)
                //   offset 0x01: ReadImageFileExecOptions (BYTE)
                //   offset 0x02: BeingDebugged (BYTE)
                //   offset 0x03: BitField (BYTE)
                //   offset 0x08: Mutant (PVOID)
                //   offset 0x10: ImageBaseAddress (PVOID)
                //   offset 0x18: Ldr (PVOID)
                //   offset 0x20: ProcessParameters (PRTL_USER_PROCESS_PARAMETERS)
                IntPtr pebAddress = pbi.PebBaseAddress;

                // Read 8 bytes at PEB+0x20 to get ProcessParameters pointer
                byte[] pebBuf = new byte[8];
                if (!NativeMethods.ReadProcessMemory(hProcess, IntPtr.Add(pebAddress, 0x20),
                    pebBuf, pebBuf.Length, out _))
                    return null;

                IntPtr processParams = new IntPtr(BitConverter.ToInt64(pebBuf, 0));

                // RTL_USER_PROCESS_PARAMETERS (x64) offsets:
                //   0x00: MaximumLength (ULONG)
                //   0x04: Length (ULONG)
                //   ...
                //   0x80: Environment (PVOID) -- pointer to env block
                //   0x88: EnvironmentSize (SIZE_T)

                // Read environment pointer at offset 0x80
                byte[] envPtrBuf = new byte[8];
                if (!NativeMethods.ReadProcessMemory(hProcess, IntPtr.Add(processParams, 0x80),
                    envPtrBuf, envPtrBuf.Length, out _))
                    return null;

                IntPtr envPtr = new IntPtr(BitConverter.ToInt64(envPtrBuf, 0));

                // Read environment size at offset 0x88
                byte[] envSizeBuf = new byte[8];
                NativeMethods.ReadProcessMemory(hProcess, IntPtr.Add(processParams, 0x88),
                    envSizeBuf, envSizeBuf.Length, out _);
                long envSize = BitConverter.ToInt64(envSizeBuf, 0);

                // Cap at a reasonable size to avoid reading huge amounts
                if (envSize <= 0 || envSize > 1024 * 1024)
                    envSize = 64 * 1024; // default cap: 64KB

                // Read the environment block
                byte[] envBlock = new byte[envSize];
                if (!NativeMethods.ReadProcessMemory(hProcess, envPtr,
                    envBlock, (int)envSize, out int bytesRead))
                    return null;

                if (bytesRead == 0)
                    return null;

                // Parse the environment block: UTF-16 LE "KEY=VALUE\0KEY=VALUE\0\0"
                return ParseWtSessionFromEnvBlock(envBlock, bytesRead);
            }
            finally
            {
                NativeMethods.CloseHandle(hProcess);
            }
        }

        /// <summary>
        /// Parses a UTF-16LE environment block and returns the value of WT_SESSION, or null.
        /// </summary>
        static string? ParseWtSessionFromEnvBlock(byte[] envBlock, int validBytes)
        {
            // Ensure even number of bytes for UTF-16
            int len = validBytes & ~1;
            int pos = 0;

            while (pos < len - 1)
            {
                // Find the null terminator (two zero bytes)
                int entryStart = pos;
                int entryEnd = pos;
                while (entryEnd < len - 1)
                {
                    if (envBlock[entryEnd] == 0 && envBlock[entryEnd + 1] == 0)
                        break;
                    entryEnd += 2;
                }

                if (entryEnd == entryStart)
                    break; // double-null = end of block

                string entry = Encoding.Unicode.GetString(envBlock, entryStart, entryEnd - entryStart);
                int eq = entry.IndexOf('=');
                if (eq > 0)
                {
                    string key = entry.Substring(0, eq);
                    if (key.Equals("WT_SESSION", StringComparison.OrdinalIgnoreCase))
                        return entry.Substring(eq + 1);
                }

                pos = entryEnd + 2; // skip past the null terminator
            }

            return null;
        }

        /// <summary>
        /// Finds the tab matching the given name (substring match) and calls wt focus-tab -t index.
        /// </summary>
        static int RunFocus(string tabNameFilter)
        {
            var tabs = GetWtTabs(out string? error);
            if (tabs == null)
            {
                Console.Error.WriteLine($"focus failed: {error}");
                return 1;
            }

            Console.Error.WriteLine($"Found {tabs.Count} tab(s) in Windows Terminal");

            int matchIndex = -1;
            string? matchedName = null;

            for (int i = 0; i < tabs.Count; i++)
            {
                var (element, _) = tabs[i];
                try
                {
                    string name = element.Current.Name;
                    Console.Error.WriteLine($"  [{i}] \"{name}\"");

                    if (name.Contains(tabNameFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        // Take the first match
                        if (matchIndex == -1)
                        {
                            matchIndex = i;
                            matchedName = name;
                        }
                    }
                }
                catch (ElementNotAvailableException)
                {
                    Console.Error.WriteLine($"  [{i}] <unavailable>");
                }
            }

            if (matchIndex == -1)
            {
                Console.Error.WriteLine($"focus failed: no tab matching \"{tabNameFilter}\" found");
                return 1;
            }

            Console.Error.WriteLine($"Matched tab [{matchIndex}]: \"{matchedName}\"");
            Console.Error.WriteLine($"Calling: wt -w 0 focus-tab -t {matchIndex}");

            // Call wt.exe to switch focus
            string wtPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "wt.exe");

            // Fall back to PATH resolution if not found at expected location
            if (!System.IO.File.Exists(wtPath))
                wtPath = "wt.exe";

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = wtPath,
                    Arguments = $"-w 0 focus-tab -t {matchIndex}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };

                using var proc = Process.Start(psi)!;
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();

                if (!string.IsNullOrWhiteSpace(stdout))
                    Console.Error.WriteLine($"wt stdout: {stdout}");
                if (!string.IsNullOrWhiteSpace(stderr))
                    Console.Error.WriteLine($"wt stderr: {stderr}");

                Console.Error.WriteLine($"wt exit code: {proc.ExitCode}");

                if (proc.ExitCode == 0)
                {
                    // Write the matched tab name to stdout for the caller
                    Console.WriteLine(matchedName);
                    return 0;
                }
                else
                {
                    Console.Error.WriteLine("focus failed: wt.exe returned non-zero exit code");
                    return 1;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"focus failed: could not launch wt.exe: {ex.Message}");
                return 1;
            }
        }

        /// <summary>
        /// Returns a list of (AutomationElement, index) for all TabItem descendants of
        /// the Windows Terminal window.  Returns null + error string on failure.
        /// </summary>
        static List<(AutomationElement element, int index)>? GetWtTabs(out string? error)
        {
            error = null;

            // Find the Windows Terminal top-level window by class name
            AutomationElement? wtWindow = FindWtWindow();
            if (wtWindow == null)
            {
                error = "Windows Terminal window not found (is it running?)";
                return null;
            }

            Console.Error.WriteLine($"Found WT window: \"{wtWindow.Current.Name}\"  HWND={wtWindow.Current.NativeWindowHandle}");

            // Find all TabItem descendants
            var tabCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem);
            var tabElements = wtWindow.FindAll(TreeScope.Descendants, tabCondition);

            if (tabElements.Count == 0)
            {
                error = "No TabItem elements found under Windows Terminal window";
                return null;
            }

            var result = new List<(AutomationElement, int)>(tabElements.Count);
            for (int i = 0; i < tabElements.Count; i++)
                result.Add((tabElements[i], i));

            return result;
        }

        /// <summary>
        /// Finds the top-level Windows Terminal window using UIAutomation.
        /// </summary>
        static AutomationElement? FindWtWindow()
        {
            // Search desktop children for WT window class
            var classCondition = new PropertyCondition(AutomationElement.ClassNameProperty, WtWindowClass);
            var desktop = AutomationElement.RootElement;
            var wtWindow = desktop.FindFirst(TreeScope.Children, classCondition);
            return wtWindow;
        }
    }

    /// <summary>
    /// P/Invoke declarations for process enumeration and memory reading.
    /// </summary>
    internal static class NativeMethods
    {
        public const uint PROCESS_VM_READ = 0x0010;
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint TH32CS_SNAPPROCESS = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_BASIC_INFORMATION
        {
            public IntPtr Reserved1;
            public IntPtr PebBaseAddress;
            public IntPtr Reserved2_0;
            public IntPtr Reserved2_1;
            public IntPtr UniqueProcessId;
            public IntPtr Reserved3;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("ntdll.dll")]
        public static extern int NtQueryInformationProcess(
            IntPtr processHandle,
            int processInformationClass,
            ref PROCESS_BASIC_INFORMATION processInformation,
            int processInformationLength,
            out int returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(
            uint dwDesiredAccess,
            bool bInheritHandle,
            uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ReadProcessMemory(
            IntPtr hProcess,
            IntPtr lpBaseAddress,
            byte[] lpBuffer,
            int nSize,
            out int lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateToolhelp32Snapshot(
            uint dwFlags,
            uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Process32FirstW(
            IntPtr hSnapshot,
            ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Process32NextW(
            IntPtr hSnapshot,
            ref PROCESSENTRY32W lppe);
    }
}
