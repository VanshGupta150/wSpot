using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace wSpot.Services
{
    public enum ShellKind
    {
        PowerShell,
        Cmd
    }

    public sealed record TerminalTranscriptItem(
        string Command,
        string WorkingDirectory,
        string Output,
        ShellKind Shell,
        int? ExitCode,
        DateTime Timestamp,
        bool OpenedExternally = false,
        bool ShouldCloseLauncher = false);

    /// <summary>
    /// Runs a persistent hidden PowerShell or cmd.exe session so users can chain
    /// commands inline (keeping cd/env state), strip ANSI codes, stop only the active
    /// child program on Ctrl+C (restarting the shell only if needed), route interactive
    /// commands to a real terminal, and hand off seamlessly to Windows Terminal (wt.exe).
    /// </summary>
    public sealed class TerminalService : IDisposable
    {
        public const int MaxTranscriptLines = 5000;

        // Matches ANSI CSI color/cursor codes and OSC title sequences.
        private static readonly Regex AnsiEscapeRegex = new Regex(
            @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\))",
            RegexOptions.Compiled);

        private readonly object _procGate = new object();
        private Process? _process;
        private StreamWriter? _stdin;
        private ShellKind _activeShell = ShellKind.PowerShell;
        private string _currentDirectory = ShellCommandHelper.GetDefaultWorkingDirectory();
        private readonly List<TerminalTranscriptItem> _transcript = new List<TerminalTranscriptItem>();
        private Action<string>? _activeLineCallback;
        private TaskCompletionSource<(string Cwd, int ExitCode)>? _activeMarker;
        private string? _activeSentinel;
        private Dictionary<int, long> _preCommandChildren = new Dictionary<int, long>();
        private int _isRunning;
        private bool _disposed;

        public ShellKind ActiveShell => _activeShell;
        public string CurrentDirectory => _currentDirectory;
        public bool IsRunning => Volatile.Read(ref _isRunning) == 1;
        public IReadOnlyList<TerminalTranscriptItem> Transcript
        {
            get { lock (_transcript) { return _transcript.ToArray(); } }
        }

        public static string StripAnsi(string? text) =>
            string.IsNullOrEmpty(text) ? string.Empty : AnsiEscapeRegex.Replace(text, string.Empty);

        public static string EscapeForWindowsTerminal(string value) =>
            (value ?? string.Empty).Replace(";", @"\;", StringComparison.Ordinal);

        public void SetShell(ShellKind shell)
        {
            if (_activeShell == shell) return;
            StopAndResetProcess();
            _activeShell = shell;
        }

        public void ClearTranscript()
        {
            lock (_transcript) { _transcript.Clear(); }
        }

        public void SetWorkingDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
            _currentDirectory = Path.GetFullPath(path);
            StopAndResetProcess();
        }

        public async Task<TerminalTranscriptItem> RunAsync(
            string command,
            Action<string>? onLine = null,
            CancellationToken ct = default)
        {
            string trimmed = (command ?? string.Empty).Trim();
            if (trimmed.Length == 0)
                return new TerminalTranscriptItem(string.Empty, _currentDirectory, string.Empty, _activeShell, 0, DateTime.Now);

            if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
                return new TerminalTranscriptItem(trimmed, _currentDirectory, "Another command is still running. Press Ctrl+C to stop it.", _activeShell, -1, DateTime.Now);

            string startDir = _currentDirectory;
            ShellKind shell = _activeShell;
            var outputLines = new Queue<string>();
            var outputGate = new object();
            int? exitCode = null;

            string BuildOutputSnapshot()
            {
                lock (outputGate)
                {
                    return string.Join(Environment.NewLine, outputLines);
                }
            }

            void AppendOutputLine(string clean)
            {
                lock (outputGate)
                {
                    outputLines.Enqueue(clean);
                    while (outputLines.Count > MaxTranscriptLines)
                        outputLines.Dequeue();
                }
            }

            try
            {
                // Built-in clear shortcut.
                if (string.Equals(trimmed, "cls", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, "clear", StringComparison.OrdinalIgnoreCase))
                {
                    ClearTranscript();
                    return new TerminalTranscriptItem(trimmed, startDir, string.Empty, shell, 0, DateTime.Now);
                }

                // Rule 5: Route interactive commands (ssh, vim, nano, bare python/node, npm init, git commit without -m)
                // straight to a real external terminal with a short note in the panel.
                if (ShellCommandHelper.IsInteractiveCommand(trimmed))
                {
                    bool opened = OpenInExternalTerminal(shell, trimmed, out string? openErr);
                    string note = opened
                        ? $"Opened '{trimmed}' in a real terminal (interactive command)."
                        : (openErr ?? "Could not open external terminal.");
                    onLine?.Invoke(note);
                    var interItem = new TerminalTranscriptItem(trimmed, startDir, note, shell, opened ? 0 : 1, DateTime.Now, OpenedExternally: opened);
                    AddTranscriptItem(interItem);
                    return interItem;
                }

                // Rules 1 & 2: Unchained GUI openers (start, explorer, notepad, calc, mspaint, wt) launch
                // directly without flashing a console. "code" stays in the hidden shell because it's code.cmd!
                bool isOpener = ShellCommandHelper.IsOpenerCommand(trimmed);
                if (ShellCommandHelper.TryBuildDirectLaunch(trimmed, startDir, out var directEntry) && directEntry is not null)
                {
                    bool launched = ProcessLauncher.TryLaunch(directEntry, out string? error);
                    string msg = launched
                        ? $"Opened {directEntry.TargetPath}"
                        : (error ?? "Could not launch target.");
                    onLine?.Invoke(msg);
                    var directItem = new TerminalTranscriptItem(trimmed, startDir, msg, shell, launched ? 0 : 1, DateTime.Now, ShouldCloseLauncher: launched && isOpener);
                    AddTranscriptItem(directItem);
                    return directItem;
                }

                EnsureProcessStarted(shell);

                int shellPid = 0;
                lock (_procGate)
                {
                    if (_process is { HasExited: false })
                    {
                        try { shellPid = _process.Id; } catch { shellPid = 0; }
                    }
                }

                // Snapshot existing child processes (e.g. apps opened earlier from wSpot like
                // charmap) so Ctrl+C kills only processes started by THIS command.
                var preChildren = shellPid > 0 ? SnapshotChildProcesses(shellPid) : new Dictionary<int, long>();

                string sentinel = $"__WSPOT_END_{Guid.NewGuid():N}__";
                var tcs = new TaskCompletionSource<(string Cwd, int ExitCode)>(TaskCreationOptions.RunContinuationsAsynchronously);

                lock (_procGate)
                {
                    _activeSentinel = sentinel;
                    _activeMarker = tcs;
                    _preCommandChildren = preChildren;
                    _activeLineCallback = line =>
                    {
                        string clean = StripAnsi(line);
                        AppendOutputLine(clean);
                        onLine?.Invoke(clean);
                    };

                    if (_stdin is null)
                        throw new InvalidOperationException("Shell input stream is unavailable.");

                    if (shell == ShellKind.PowerShell)
                    {
                        _stdin.WriteLine(trimmed);
                        _stdin.WriteLine($"$__ws_ec = if ($?) {{ 0 }} elseif ($LASTEXITCODE) {{ $LASTEXITCODE }} else {{ 1 }}; [Console]::Out.WriteLine(\"{sentinel}|$($PWD.Path)|$__ws_ec\")");
                    }
                    else
                    {
                        _stdin.WriteLine(trimmed);
                        _stdin.WriteLine($"echo {sentinel}^|%CD%^|%ERRORLEVEL%");
                    }

                    _stdin.Flush();
                }

                using var reg = ct.Register(() => StopCurrent());
                var (newCwd, ec) = await tcs.Task.ConfigureAwait(false);
                exitCode = ec;

                if (!string.IsNullOrWhiteSpace(newCwd) && Directory.Exists(newCwd))
                    _currentDirectory = newCwd;

                // Close wSpot after unchained opener commands (e.g. `code .` run silently in the hidden shell)
                // when they succeed with no error output.
                string finalOutput = BuildOutputSnapshot();
                bool closeAfter = isOpener && ec == 0 && string.IsNullOrWhiteSpace(finalOutput);
                var doneItem = new TerminalTranscriptItem(trimmed, startDir, finalOutput, shell, exitCode, DateTime.Now, ShouldCloseLauncher: closeAfter);
                AddTranscriptItem(doneItem);
                return doneItem;
            }
            catch (OperationCanceledException)
            {
                AppendOutputLine("[Stopped]");
                exitCode = -1;
            }
            catch (Exception ex)
            {
                StopAndResetProcess();
                AppendOutputLine("Error: " + ex.Message);
                exitCode = -1;
            }
            finally
            {
                lock (_procGate)
                {
                    _activeSentinel = null;
                    _activeMarker = null;
                    _activeLineCallback = null;
                    _preCommandChildren = new Dictionary<int, long>();
                }
                Interlocked.Exchange(ref _isRunning, 0);
            }

            var item = new TerminalTranscriptItem(trimmed, startDir, BuildOutputSnapshot(), shell, exitCode, DateTime.Now);
            AddTranscriptItem(item);
            return item;
        }

        /// <summary>
        /// Rule 4: Kills only child process(es) started by the command running right now
        /// (skipping any apps opened earlier from wSpot, e.g. `start charmap`, as well as
        /// the hidden shell's own console host). Falls back to restarting only the shell
        /// process itself (never killing earlier child apps) if no new child exists.
        /// </summary>
        public void StopCurrent()
        {
            int shellPid = 0;
            Dictionary<int, long> preChildren;
            TaskCompletionSource<(string Cwd, int ExitCode)>? pending;

            lock (_procGate)
            {
                pending = _activeMarker;
                preChildren = new Dictionary<int, long>(_preCommandChildren);
                if (_process is { HasExited: false })
                {
                    try { shellPid = _process.Id; } catch { shellPid = 0; }
                }
            }

            if (shellPid > 0)
            {
                int killed = KillNewChildProcesses(shellPid, preChildren);
                if (killed > 0)
                {
                    // Child program(s) from the current command terminated; keep parent shell
                    // and any earlier opened apps alive!
                    return;
                }
            }

            // Fallback: no new child process (e.g., stuck native PowerShell loop) or child kill failed.
            // Kill ONLY the shell itself (killTree: false) so earlier apps stay open!
            Process? proc;
            StreamWriter? stdin;
            lock (_procGate)
            {
                (proc, stdin) = DetachProcessLocked();
            }

            KillAndDisposeDetached(proc, stdin, killTree: false);
            pending?.TrySetCanceled();
        }

        /// <summary>
        /// Rule 7: Opens Windows Terminal (wt.exe) if installed (else powershell.exe/cmd.exe)
        /// at the current folder, prints the earlier transcript from a temp file (deleted right
        /// after printing), appends earlier commands to PSReadLine history (PowerShell only),
        /// and optionally runs whatever command is currently typed in the box.
        /// </summary>
        public bool OpenInExternalTerminal(ShellKind? targetShell, string? commandToRun, out string? error)
        {
            error = null;
            ShellKind shell = targetShell ?? _activeShell;
            string workDir = Directory.Exists(_currentDirectory)
                ? _currentDirectory
                : ShellCommandHelper.GetDefaultWorkingDirectory();

            IReadOnlyList<TerminalTranscriptItem> snapshot = Transcript;
            string pendingCmd = (commandToRun ?? string.Empty).Trim();

            try
            {
                if (shell == ShellKind.PowerShell && snapshot.Count > 0)
                    AppendPowerShellHistory(snapshot.Select(s => s.Command));

                string? transcriptFile = null;
                if (snapshot.Count > 0)
                {
                    transcriptFile = Path.Combine(Path.GetTempPath(), $"wspot_transcript_{Guid.NewGuid():N}.txt");
                    var sb = new StringBuilder();
                    sb.AppendLine("=== Continued from wSpot ===");
                    foreach (var entry in snapshot)
                    {
                        string prompt = entry.Shell == ShellKind.PowerShell ? "PS " : "";
                        sb.AppendLine($"{prompt}{entry.WorkingDirectory}> {entry.Command}");
                        if (!string.IsNullOrWhiteSpace(entry.Output))
                            sb.AppendLine(entry.Output);
                        sb.AppendLine();
                    }
                    sb.AppendLine("============================");
                    File.WriteAllText(transcriptFile, sb.ToString(), new UTF8Encoding(false));
                }

                string? wtPath = FindWindowsTerminalExe();

                if (shell == ShellKind.PowerShell)
                {
                    var scriptParts = new List<string>();
                    if (transcriptFile is not null)
                    {
                        string ef = transcriptFile.Replace("'", "''");
                        scriptParts.Add($"Get-Content -LiteralPath '{ef}'");
                        scriptParts.Add($"Remove-Item -LiteralPath '{ef}' -ErrorAction SilentlyContinue");
                    }
                    string ed = workDir.Replace("'", "''");
                    scriptParts.Add($"Set-Location -LiteralPath '{ed}'");
                    if (pendingCmd.Length > 0)
                        scriptParts.Add(pendingCmd);

                    string psCommand = string.Join("; ", scriptParts);

                    if (wtPath is not null)
                    {
                        string wtArgs = $"-d \"{workDir}\" powershell.exe -NoExit -Command \"{EscapeForWindowsTerminal(psCommand).Replace("\"", "\\\"")}\"";
                        Process.Start(new ProcessStartInfo { FileName = wtPath, Arguments = wtArgs, UseShellExecute = true })?.Dispose();
                    }
                    else
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "powershell.exe",
                            Arguments = $"-NoExit -Command \"{psCommand.Replace("\"", "\\\"")}\"",
                            WorkingDirectory = workDir,
                            UseShellExecute = true
                        })?.Dispose();
                    }
                }
                else
                {
                    var cmdParts = new List<string>();
                    if (transcriptFile is not null)
                    {
                        cmdParts.Add($"type \"{transcriptFile}\"");
                        cmdParts.Add($"del /q \"{transcriptFile}\" >nul 2>&1");
                    }
                    if (pendingCmd.Length > 0)
                        cmdParts.Add(pendingCmd);

                    string cmdLine = cmdParts.Count > 0 ? string.Join(" & ", cmdParts) : string.Empty;

                    if (wtPath is not null)
                    {
                        string wtInner = cmdLine.Length > 0 ? $"/k \"{EscapeForWindowsTerminal(cmdLine)}\"" : string.Empty;
                        string wtArgs = $"-d \"{workDir}\" cmd.exe {wtInner}".Trim();
                        Process.Start(new ProcessStartInfo { FileName = wtPath, Arguments = wtArgs, UseShellExecute = true })?.Dispose();
                    }
                    else
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = cmdLine.Length > 0 ? $"/k \"{cmdLine}\"" : string.Empty,
                            WorkingDirectory = workDir,
                            UseShellExecute = true
                        })?.Dispose();
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "Could not open external terminal: " + ex.Message;
                return false;
            }
        }

        public static string? FindWindowsTerminalExe()
        {
            string localWt = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "wt.exe");
            if (File.Exists(localWt)) return localWt;

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        string candidate = Path.Combine(dir.Trim().Trim('"'), "wt.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch { }
                }
            }

            return null;
        }

        private static void AppendPowerShellHistory(IEnumerable<string> commands)
        {
            try
            {
                string histDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Microsoft", "Windows", "PowerShell", "PSReadLine");
                Directory.CreateDirectory(histDir);
                string histFile = Path.Combine(histDir, "ConsoleHost_history.txt");

                var linesToAdd = commands
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Select(c => c.Trim())
                    .ToList();
                if (linesToAdd.Count == 0) return;

                File.AppendAllLines(histFile, linesToAdd, new UTF8Encoding(false));
            }
            catch
            {
                // Best-effort: never fail terminal hand-off if history file is locked or missing.
            }
        }

        private void AddTranscriptItem(TerminalTranscriptItem item)
        {
            lock (_transcript)
            {
                _transcript.Add(item);

                // Keep only the last 5,000 output lines across the session transcript.
                int totalLines = 0;
                for (int i = _transcript.Count - 1; i >= 0; i--)
                {
                    totalLines += CountLines(_transcript[i].Output) + 1;
                    if (totalLines > MaxTranscriptLines && i > 0)
                    {
                        _transcript.RemoveRange(0, i);
                        break;
                    }
                }
            }
        }

        private static int CountLines(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int count = 1;
            foreach (char c in text)
                if (c == '\n') count++;
            return count;
        }

        private void EnsureProcessStarted(ShellKind shell)
        {
            lock (_procGate)
            {
                if (_process is { HasExited: false } && _activeShell == shell)
                    return;

                var (staleProc, staleStdin) = DetachProcessLocked();
                _activeShell = shell;

                string workDir = Directory.Exists(_currentDirectory)
                    ? _currentDirectory
                    : ShellCommandHelper.GetDefaultWorkingDirectory();

                var psi = new ProcessStartInfo
                {
                    FileName = shell == ShellKind.PowerShell ? "powershell.exe" : "cmd.exe",
                    Arguments = shell == ShellKind.PowerShell
                        ? "-NoLogo -NoProfile -Command -"
                        : "/Q /K",
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.OutputDataReceived += (_, e) => HandleOutputLine(e.Data);
                proc.ErrorDataReceived += (_, e) => HandleErrorLine(e.Data);
                proc.Exited += (_, _) =>
                {
                    lock (_procGate)
                    {
                        _activeMarker?.TrySetCanceled();
                    }
                };

                if (!proc.Start())
                    throw new InvalidOperationException($"Failed to start {psi.FileName}.");

                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                _process = proc;
                _stdin = proc.StandardInput;
                _stdin.AutoFlush = true;

                if (shell == ShellKind.PowerShell)
                {
                    _stdin.WriteLine("[Console]::OutputEncoding = [System.Text.Encoding]::UTF8");
                    _stdin.WriteLine("function prompt { '' }");
                }
                else
                {
                    _stdin.WriteLine("@echo off");
                    _stdin.WriteLine("chcp 65001 >nul");
                }

                if (staleProc is not null || staleStdin is not null)
                    _ = Task.Run(() => KillAndDisposeDetached(staleProc, staleStdin, killTree: false));
            }
        }

        private void HandleOutputLine(string? line)
        {
            if (line is null) return;

            string? sentinel;
            TaskCompletionSource<(string Cwd, int ExitCode)>? marker;
            Action<string>? cb;

            lock (_procGate)
            {
                sentinel = _activeSentinel;
                marker = _activeMarker;
                cb = _activeLineCallback;
            }

            if (sentinel is not null)
            {
                int idx = line.IndexOf(sentinel + "|", StringComparison.Ordinal);
                if (idx >= 0)
                {
                    string[] parts = line.Substring(idx).Split('|');
                    string cwd = parts.Length >= 2 ? parts[1].Trim() : _currentDirectory;
                    int ec = parts.Length >= 3 && int.TryParse(parts[2].Trim(), out int parsedEc) ? parsedEc : 0;
                    marker?.TrySetResult((cwd, ec));
                    return;
                }
            }

            if (marker is null) return;
            cb?.Invoke(line);
        }

        private void HandleErrorLine(string? line)
        {
            if (line is null) return;

            Action<string>? cb;
            TaskCompletionSource<(string Cwd, int ExitCode)>? marker;
            lock (_procGate)
            {
                marker = _activeMarker;
                cb = _activeLineCallback;
            }

            if (marker is null) return;
            cb?.Invoke(line);
        }

        private void StopAndResetProcess()
        {
            Process? proc;
            StreamWriter? stdin;
            int shellPid = 0;
            Dictionary<int, long> preChildren;
            TaskCompletionSource<(string Cwd, int ExitCode)>? pending;
            bool hasActiveCommand;

            lock (_procGate)
            {
                pending = _activeMarker;
                hasActiveCommand = _activeMarker is not null;
                preChildren = new Dictionary<int, long>(_preCommandChildren);
                if (_process is { HasExited: false })
                {
                    try { shellPid = _process.Id; } catch { shellPid = 0; }
                }
                (proc, stdin) = DetachProcessLocked();
                _activeSentinel = null;
                _activeMarker = null;
                _activeLineCallback = null;
                _preCommandChildren = new Dictionary<int, long>();
            }

            // If a command is currently running during shell reset or app exit, stop ONLY
            // processes started by that command (and their entire subtrees, e.g. `cmd /c ping -t`),
            // while leaving apps opened by earlier commands untouched.
            if (hasActiveCommand && shellPid > 0)
                KillNewChildProcesses(shellPid, preChildren);

            KillAndDisposeDetached(proc, stdin, killTree: false);
            pending?.TrySetCanceled();
        }

        private (Process? Proc, StreamWriter? Stdin) DetachProcessLocked()
        {
            var proc = _process;
            var stdin = _stdin;
            _process = null;
            _stdin = null;
            return (proc, stdin);
        }

        private static void KillAndDisposeDetached(Process? proc, StreamWriter? stdin, bool killTree)
        {
            if (proc is not null)
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: killTree);
                }
                catch { }
            }

            try { stdin?.Dispose(); } catch { }

            if (proc is not null)
            {
                try { proc.CancelOutputRead(); } catch { }
                try { proc.CancelErrorRead(); } catch { }
                try { proc.Dispose(); } catch { }
            }
        }

        private static Dictionary<int, long> SnapshotChildProcesses(int parentPid)
        {
            var result = new Dictionary<int, long>();
            foreach (int childPid in EnumerateChildPids(parentPid))
            {
                result[childPid] = TryGetStartTimeTicks(childPid);
            }
            return result;
        }

        private static int KillNewChildProcesses(int parentPid, IReadOnlyDictionary<int, long> preCommandChildren)
        {
            int killed = 0;
            foreach (int childPid in EnumerateChildPids(parentPid))
            {
                if (preCommandChildren.TryGetValue(childPid, out long prevStartTicks))
                {
                    long curStartTicks = TryGetStartTimeTicks(childPid);
                    // Same PID and same start time (or unreadable timestamp) => pre-existing app; leave it open!
                    if (prevStartTicks == 0 || curStartTicks == 0 || curStartTicks == prevStartTicks)
                        continue;
                }

                try
                {
                    using var child = Process.GetProcessById(childPid);
                    if (!child.HasExited)
                    {
                        child.Kill(entireProcessTree: true);
                        killed++;
                    }
                }
                catch { }
            }

            return killed;
        }

        private static long TryGetStartTimeTicks(int pid)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                return proc.StartTime.ToFileTimeUtc();
            }
            catch
            {
                return 0;
            }
        }

        private static List<int> EnumerateChildPids(int parentPid)
        {
            var children = new List<int>();
            IntPtr snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
                return children;

            try
            {
                var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };

                if (Process32First(snapshot, ref entry))
                {
                    do
                    {
                        if (entry.th32ParentProcessID == (uint)parentPid && entry.th32ProcessID != (uint)parentPid)
                        {
                            string exeName = entry.szExeFile ?? string.Empty;
                            // Never kill the hidden shell's own console host; doing so breaks stdout
                            // and prevents fallback restart when no real child program is running.
                            if (exeName.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase) ||
                                exeName.Equals("OpenConsole.exe", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            children.Add((int)entry.th32ProcessID);
                        }
                    }
                    while (Process32Next(snapshot, ref entry));
                }
            }
            catch { }
            finally
            {
                CloseHandle(snapshot);
            }

            return children;
        }

        private const uint Th32csSnapProcess = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32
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

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StopAndResetProcess();
        }
    }
}
