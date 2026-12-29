using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using wSpot.Services;
using wSpot.ViewModels;
using Xunit;

namespace wSpot.Tests
{
    public class TerminalServiceTests
    {
        [Fact]
        public async Task TerminalService_PowerShell_PersistsWorkingDirectoryAndCapturesOutput()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_term_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var terminal = new TerminalService();
                terminal.SetShell(ShellKind.PowerShell);

                var cdResult = await terminal.RunAsync($"Set-Location -LiteralPath '{tempDir}'", l => lines.Enqueue(l), cts.Token);
                Assert.True(cdResult.ExitCode == 0, $"Exit={cdResult.ExitCode} Out=[{cdResult.Output}] Lines=[{string.Join(" || ", lines)}] Cwd=[{terminal.CurrentDirectory}]");
                Assert.Equal(tempDir, terminal.CurrentDirectory, ignoreCase: true);
                Assert.False(cdResult.ShouldCloseLauncher);

                var echoResult = await terminal.RunAsync("Write-Output 'hello-wspot-inline'", l => lines.Enqueue(l), cts.Token);
                Assert.Equal(0, echoResult.ExitCode);
                Assert.Contains("hello-wspot-inline", echoResult.Output);
                Assert.Equal(2, terminal.Transcript.Count);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TerminalService_Cmd_PersistsWorkingDirectoryAndCapturesOutput()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_cmd_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var terminal = new TerminalService();
                terminal.SetShell(ShellKind.Cmd);

                var cdResult = await terminal.RunAsync($"cd /d \"{tempDir}\"", l => lines.Enqueue(l), cts.Token);
                Assert.True(cdResult.ExitCode == 0, $"Exit={cdResult.ExitCode} Out=[{cdResult.Output}] Lines=[{string.Join(" || ", lines)}] Cwd=[{terminal.CurrentDirectory}]");
                Assert.Equal(tempDir, terminal.CurrentDirectory, ignoreCase: true);

                var echoResult = await terminal.RunAsync("echo cmd-inline-ok", l => lines.Enqueue(l), cts.Token);
                Assert.Equal(0, echoResult.ExitCode);
                Assert.Contains("cmd-inline-ok", echoResult.Output);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TerminalService_StopCurrent_KillsOnlyChildAndKeepsShellAlive()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_ctrlc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                using var terminal = new TerminalService();
                terminal.SetShell(ShellKind.PowerShell);

                var cdResult = await terminal.RunAsync($"Set-Location -LiteralPath '{tempDir}'");
                Assert.Equal(0, cdResult.ExitCode);
                Assert.Equal(tempDir, terminal.CurrentDirectory, ignoreCase: true);

                var runTask = terminal.RunAsync("ping -n 30 127.0.0.1");
                await Task.Delay(900);
                terminal.StopCurrent();

                var completed = await Task.WhenAny(runTask, Task.Delay(5000));
                Assert.Same(runTask, completed);

                // Parent shell must stay alive with the same working directory!
                Assert.Equal(tempDir, terminal.CurrentDirectory, ignoreCase: true);
                var followUp = await terminal.RunAsync("Write-Output $PWD.Path");
                Assert.Equal(0, followUp.ExitCode);
                Assert.Contains(tempDir, followUp.Output, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TerminalService_StopCurrent_KeepsEarlierOpenedAppAlive()
        {
            int earlierPid = 0;
            try
            {
                using var terminal = new TerminalService();
                terminal.SetShell(ShellKind.PowerShell);

                // 1. Open an earlier background app from inside the shell (simulating e.g. `start charmap`).
                var launchRes = await terminal.RunAsync(
                    "$__w = Start-Process -FilePath ping.exe -ArgumentList '-n','60','127.0.0.1' -WindowStyle Hidden -PassThru; Write-Output \"EARLIER_PID=$($__w.Id)\"");
                Assert.Equal(0, launchRes.ExitCode);

                var match = System.Text.RegularExpressions.Regex.Match(launchRes.Output, @"EARLIER_PID=(\d+)");
                Assert.True(match.Success, $"Expected EARLIER_PID in output, got [{launchRes.Output}]");
                earlierPid = int.Parse(match.Groups[1].Value);

                using var earlierProc = System.Diagnostics.Process.GetProcessById(earlierPid);
                Assert.False(earlierProc.HasExited);

                // 2. Run a new foreground command and press Ctrl+C -> must kill ONLY the new command.
                var fgTask = terminal.RunAsync("ping -n 30 127.0.0.1");
                await Task.Delay(900);
                terminal.StopCurrent();

                var fgCompleted = await Task.WhenAny(fgTask, Task.Delay(5000));
                Assert.Same(fgTask, fgCompleted);

                earlierProc.Refresh();
                Assert.False(earlierProc.HasExited, "Ctrl+C killed a process that was opened earlier from wSpot!");

                // 3. Even if Ctrl+C hits a stuck native loop (fallback shell restart), earlier app MUST stay open.
                var loopTask = terminal.RunAsync("while ($true) { Start-Sleep -Milliseconds 100 }");
                await Task.Delay(500);
                terminal.StopCurrent();

                var loopCompleted = await Task.WhenAny(loopTask, Task.Delay(5000));
                Assert.Same(loopTask, loopCompleted);

                earlierProc.Refresh();
                Assert.False(earlierProc.HasExited, "Fallback shell restart killed an earlier opened app!");
            }
            finally
            {
                if (earlierPid > 0)
                {
                    try
                    {
                        using var cleanup = System.Diagnostics.Process.GetProcessById(earlierPid);
                        if (!cleanup.HasExited) cleanup.Kill(entireProcessTree: true);
                    }
                    catch { }
                }
            }
        }

        [Fact]
        public async Task TerminalService_SilentNonOpenerCommand_DoesNotCloseLauncher()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_silent_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                using var terminal = new TerminalService();
                terminal.SetShell(ShellKind.Cmd);

                string subDir = Path.Combine(tempDir, "created_dir");
                var res = await terminal.RunAsync($"mkdir \"{subDir}\"");
                Assert.Equal(0, res.ExitCode);
                Assert.False(res.ShouldCloseLauncher);
                Assert.True(string.IsNullOrEmpty(res.Output));
                Assert.True(Directory.Exists(subDir));

                var vmItem = new TerminalEntryItem
                {
                    Command = "mkdir foo",
                    Output = res.Output,
                    ExitCode = res.ExitCode,
                    IsRunning = false,
                    OpenedExternally = false
                };
                Assert.True(vmItem.ShowDoneNote);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TerminalService_TranscriptCapsAt5000Lines()
        {
            using var terminal = new TerminalService();
            terminal.SetShell(ShellKind.PowerShell);

            for (int i = 0; i < 4; i++)
            {
                var res = await terminal.RunAsync("1..2000 | ForEach-Object { \"line-$_\" }");
                Assert.Equal(0, res.ExitCode);
            }

            int totalLines = terminal.Transcript.Sum(t =>
                string.IsNullOrEmpty(t.Output) ? 1 : t.Output.Count(c => c == '\n') + 2);
            Assert.True(totalLines <= TerminalService.MaxTranscriptLines + 2001,
                $"Expected transcript to drop older entries beyond {TerminalService.MaxTranscriptLines} lines, got {totalLines} across {terminal.Transcript.Count} entries.");
            Assert.True(terminal.Transcript.Count < 4);
        }

        [Fact]
        public async Task TerminalService_SingleCommandOutput_CapsAt5000Lines()
        {
            using var terminal = new TerminalService();
            terminal.SetShell(ShellKind.PowerShell);

            var res = await terminal.RunAsync("1..6200 | ForEach-Object { \"L-$_\" }");
            Assert.Equal(0, res.ExitCode);

            int lineCount = res.Output.Split('\n').Length;
            Assert.Equal(TerminalService.MaxTranscriptLines, lineCount);
            Assert.StartsWith("... (", res.Output);
            Assert.Contains("older lines trimmed)", res.Output);
            Assert.Contains("L-6200", res.Output);
            Assert.DoesNotContain("L-1\r", res.Output);
            Assert.DoesNotContain("L-1\n", res.Output);
        }

        [Fact]
        public async Task TerminalService_PowerShell_UnclosedQuoteAndTrailingPipe_DoNotHang_AndPreserveState()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_psb64_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var terminal = new TerminalService();
                terminal.SetShell(ShellKind.PowerShell);

                var badQuote = await terminal.RunAsync("echo \"abc", ct: cts.Token);
                Assert.NotEqual(0, badQuote.ExitCode);
                Assert.False(string.IsNullOrWhiteSpace(badQuote.Output));

                var badPipe = await terminal.RunAsync("Get-ChildItem |", ct: cts.Token);
                Assert.NotEqual(0, badPipe.ExitCode);
                Assert.False(string.IsNullOrWhiteSpace(badPipe.Output));

                var setVar = await terminal.RunAsync($"Set-Location -LiteralPath '{tempDir}'; $wsVal = 42", ct: cts.Token);
                Assert.Equal(0, setVar.ExitCode);
                Assert.Equal(tempDir, terminal.CurrentDirectory, ignoreCase: true);

                var readVar = await terminal.RunAsync("Write-Output \"VAL=$wsVal\"", ct: cts.Token);
                Assert.Equal(0, readVar.ExitCode);
                Assert.Contains("VAL=42", readVar.Output);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TerminalService_Cmd_InFolderNamedRAndD_PreservesCwdAndExitCode()
        {
            string rdDir = Path.Combine(Path.GetTempPath(), "wspot_R&D_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(rdDir);
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var terminal = new TerminalService();
                terminal.SetShell(ShellKind.Cmd);
                terminal.SetWorkingDirectory(rdDir);

                var okRes = await terminal.RunAsync("echo rd-ok", ct: cts.Token);
                Assert.Equal(0, okRes.ExitCode);
                Assert.Contains("rd-ok", okRes.Output);
                Assert.Equal(rdDir, terminal.CurrentDirectory, ignoreCase: true);

                var errRes = await terminal.RunAsync("cmd /c exit 7", ct: cts.Token);
                Assert.Equal(7, errRes.ExitCode);
                Assert.Equal(rdDir, terminal.CurrentDirectory, ignoreCase: true);
            }
            finally
            {
                try { Directory.Delete(rdDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TerminalService_BuildExternalTerminalStartInfo_HandlesDriveRootsBackslashesSpacesAndEncodedCommand()
        {
            string tempWithSpaces = @"C:\Users\Test User\Temp Folder\wspot transcript.txt";

            // PowerShell via Windows Terminal at drive root D:\
            var psWt = TerminalService.BuildExternalTerminalStartInfo(
                ShellKind.PowerShell, @"D:\", tempWithSpaces, "echo hi; echo \"bye\"", @"C:\wt\wt.exe");
            Assert.False(psWt.UseShellExecute);
            Assert.Equal(@"C:\wt\wt.exe", psWt.FileName);
            Assert.Contains("-d", psWt.ArgumentList);
            Assert.Contains(@"D:\", psWt.ArgumentList);
            Assert.Contains("-EncodedCommand", psWt.ArgumentList);

            string encoded = psWt.ArgumentList[^1];
            string decoded = System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(encoded));
            Assert.Contains(tempWithSpaces, decoded);
            Assert.Contains(@"Set-Location -LiteralPath 'D:\'", decoded);
            Assert.Contains("echo hi; echo \"bye\"", decoded);

            // CMD via Windows Terminal with launcher .cmd script (handles ; & quotes & spaces cleanly)
            string cmdScript = @"C:\Users\Test User\Temp Folder\wspot_launch.cmd";
            var cmdScriptWt = TerminalService.BuildExternalTerminalStartInfo(
                ShellKind.Cmd, @"D:\", tempWithSpaces, "set X=a;b", @"C:\wt\wt.exe", cmdScript);
            Assert.False(cmdScriptWt.UseShellExecute);
            Assert.Equal(new[] { "-d", @"D:\", "cmd.exe", "/k", cmdScript }, cmdScriptWt.ArgumentList);

            // CMD direct fallback via Windows Terminal (no extra outer quotes around cmdLine!)
            var cmdWt = TerminalService.BuildExternalTerminalStartInfo(
                ShellKind.Cmd, @"D:\", tempWithSpaces, @"echo C:\ & echo a;b", @"C:\wt\wt.exe");
            Assert.False(cmdWt.UseShellExecute);
            Assert.Contains("/s", cmdWt.ArgumentList);
            Assert.Contains("/k", cmdWt.ArgumentList);
            string innerCmd = cmdWt.ArgumentList[^1];
            Assert.False(innerCmd.StartsWith("\""), "Extra outer quotes cause wt.exe to pass literal quoted command to cmd.exe");
            Assert.Contains($"type \"{tempWithSpaces}\"", innerCmd);
            Assert.Contains(@"echo C:\", innerCmd);
            Assert.Contains(@"a\;b", innerCmd);

            // Standalone CMD without wt.exe uses /s /k "..."
            var cmdRaw = TerminalService.BuildExternalTerminalStartInfo(
                ShellKind.Cmd, @"D:\", tempWithSpaces, @"echo C:\", null);
            Assert.True(cmdRaw.UseShellExecute);
            Assert.StartsWith("/s /k \"", cmdRaw.Arguments);
            Assert.Contains($"type \"{tempWithSpaces}\"", cmdRaw.Arguments);
        }

        [Fact]
        public async Task TerminalViewModel_TrailingFlushAndSilenceHint_WorkWhileCommandIsStillRunning()
        {
            var vm = new TerminalViewModel();
            try
            {
                vm.SilenceHintTimeout = TimeSpan.FromMilliseconds(200);

                var runTask = vm.ExecuteCommandAsync("Write-Output 'FIRST_BURST'; Start-Sleep -Milliseconds 1500; Write-Output 'AFTER_WAIT'");

                // Wait deterministically for the trailing 40 ms flush of FIRST_BURST while still running.
                var waitBurst = System.Diagnostics.Stopwatch.StartNew();
                while (!vm.Entries[0].Output.Contains("FIRST_BURST") && waitBurst.ElapsedMilliseconds < 2000)
                    await Task.Delay(25);
                Assert.True(vm.IsRunning);
                Assert.Contains("FIRST_BURST", vm.Entries[0].Output);

                // Wait deterministically for the silence hint while Start-Sleep keeps running.
                var waitHint = System.Diagnostics.Stopwatch.StartNew();
                while (vm.StatusText != TerminalViewModel.SilenceHintMessage && waitHint.ElapsedMilliseconds < 1200)
                    await Task.Delay(25);
                Assert.Equal(TerminalViewModel.SilenceHintMessage, vm.StatusText);

                await runTask;
                Assert.False(vm.IsRunning);
                Assert.Contains("AFTER_WAIT", vm.Entries[0].Output);
            }
            finally
            {
                vm.Dispose();
            }
        }

        [Fact]
        public void TerminalService_StripAnsiAndEscapeForWindowsTerminal()
        {
            Assert.Equal("hello world", TerminalService.StripAnsi("\u001b[32mhello\u001b[0m \u001b[1;34mworld\u001b[0m"));
            Assert.Equal("clean", TerminalService.StripAnsi("\u001b]0;Window Title\u0007clean"));
            Assert.Equal(@"a\; b\; c", TerminalService.EscapeForWindowsTerminal("a; b; c"));
        }

        [Fact]
        public void ShellCommandHelper_ClassifiesOpenersChainingAndInteractiveCommands()
        {
            string tempDir = Path.GetTempPath();

            // Chaining operators outside quotes only.
            Assert.True(ShellCommandHelper.HasChainingOperator("start . && dir"));
            Assert.True(ShellCommandHelper.HasChainingOperator("dir | sort"));
            Assert.True(ShellCommandHelper.HasChainingOperator("echo hi; ls"));
            Assert.False(ShellCommandHelper.HasChainingOperator("echo \"a & b; c | d\""));

            // Openers close wSpot only when unchained.
            Assert.True(ShellCommandHelper.IsOpenerCommand("start ."));
            Assert.True(ShellCommandHelper.IsOpenerCommand("explorer ."));
            Assert.True(ShellCommandHelper.IsOpenerCommand("code ."));
            Assert.True(ShellCommandHelper.IsOpenerCommand("notepad notes.txt"));
            Assert.False(ShellCommandHelper.IsOpenerCommand("start . && dir"));
            Assert.False(ShellCommandHelper.IsOpenerCommand("code . ; echo done"));
            Assert.False(ShellCommandHelper.IsOpenerCommand("mkdir foo"));
            Assert.False(ShellCommandHelper.IsOpenerCommand("git add ."));
            Assert.False(ShellCommandHelper.IsOpenerCommand("set FOO=1"));

            // Rule 2: code runs inside the hidden shell (not direct launch) to avoid flashing code.cmd.
            Assert.False(ShellCommandHelper.TryBuildDirectLaunch("code .", tempDir, out _));
            Assert.True(ShellCommandHelper.TryBuildDirectLaunch("start .", tempDir, out _));

            // Interactive commands go straight to a real terminal.
            Assert.True(ShellCommandHelper.IsInteractiveCommand("ssh user@server"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("vim main.cs"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("nano notes.txt"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("python"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("py"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("py.exe"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("node"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("cmd"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("cmd.exe"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("powershell"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("powershell.exe"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("pwsh"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("pwsh.exe"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("wsl"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("npm init"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("diskpart"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("git rebase -i HEAD~2"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("git commit"));
            Assert.True(ShellCommandHelper.IsInteractiveCommand("git commit --amend"));

            // Non-interactive variants stay inline.
            Assert.False(ShellCommandHelper.IsInteractiveCommand("python script.py"));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("py script.py"));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("node app.js"));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("cmd /c echo hi"));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("powershell -Command \"1+1\""));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("pwsh -c \"1+1\""));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("wsl ls"));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("npm init -y"));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("git commit -m \"save\""));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("git commit -am \"save all\""));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("git commit --amend --no-edit"));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("git commit --no-edit"));
            Assert.False(ShellCommandHelper.IsInteractiveCommand("git status"));
        }

        [Fact]
        public void MainViewModel_InlineTerminalAndPin_WorkAndPreserveSessionAcrossHide()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_vmterm_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var db = new AppDatabase(Path.Combine(tempDir, "test.db"));
                using var vm = new MainViewModel(db);

                // Default pin states: Launcher off, inline Terminal and inline AI pinned ON.
                Assert.False(vm.IsPinned);

                vm.SearchText = "> ipconfig";
                Assert.Equal(ActivePanelMode.Terminal, vm.ActiveMode);
                Assert.True(vm.IsTerminalMode);
                Assert.True(vm.IsPinned);
                Assert.Empty(vm.Results);

                // Unpinning Terminal leaves AI pinned ON and Launcher unpinned.
                vm.TogglePin();
                Assert.False(vm.IsPinned);

                vm.SearchText = "? hello";
                Assert.True(vm.IsAiMode);
                Assert.True(vm.IsPinned);

                vm.SearchText = "> ";
                Assert.False(vm.IsPinned);

                vm.InlineTerminal.Entries.Add(new TerminalEntryItem
                {
                    Command = "echo kept",
                    WorkingDirectory = tempDir,
                    Output = "kept",
                    ExitCode = 0
                });

                // Simulate hide -> clean reopen -> type '>' again.
                vm.SearchText = string.Empty;
                Assert.Equal(ActivePanelMode.Launcher, vm.ActiveMode);
                Assert.False(vm.IsPinned);
                Assert.Single(vm.InlineTerminal.Entries);

                vm.SearchText = "> ";
                Assert.True(vm.IsTerminalMode);
                Assert.Single(vm.InlineTerminal.Entries);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TerminalService_StopResetAndDispose_StopCommandTreeAndKeepEarlierAppOpen()
        {
            var earlierPids = new System.Collections.Generic.List<int>();

            static System.Collections.Generic.HashSet<int> GetPingPids() =>
                System.Diagnostics.Process.GetProcessesByName("PING")
                    .Select(p => { using (p) return p.Id; })
                    .ToHashSet();

            static async Task<int[]> WaitForNewPingPidsAsync(System.Collections.Generic.HashSet<int> baseline)
            {
                for (int i = 0; i < 30; i++)
                {
                    var fresh = GetPingPids().Except(baseline).ToArray();
                    if (fresh.Length > 0) return fresh;
                    await Task.Delay(100);
                }
                return Array.Empty<int>();
            }

            static async Task<bool> WaitForExitedAsync(int pid, int timeoutMs = 3000)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    try
                    {
                        using var p = System.Diagnostics.Process.GetProcessById(pid);
                        if (p.HasExited) return true;
                    }
                    catch (ArgumentException)
                    {
                        return true;
                    }
                    await Task.Delay(100);
                }
                return false;
            }

            static async Task<int> StartEarlierAppAsync(TerminalService terminal)
            {
                var launchRes = await terminal.RunAsync(
                    "$__w = Start-Process -FilePath ping.exe -ArgumentList '-n','90','127.0.0.1' -WindowStyle Hidden -PassThru; Write-Output \"EARLIER_PID=$($__w.Id)\"");
                Assert.Equal(0, launchRes.ExitCode);
                var match = System.Text.RegularExpressions.Regex.Match(launchRes.Output, @"EARLIER_PID=(\d+)");
                Assert.True(match.Success, $"Expected EARLIER_PID, got [{launchRes.Output}]");
                return int.Parse(match.Groups[1].Value);
            }

            try
            {
                // A. Ctrl+C (StopCurrent) and shell reset (SetShell) on `cmd /c ping -t 127.0.0.1`
                using (var terminal = new TerminalService())
                {
                    terminal.SetShell(ShellKind.PowerShell);
                    int earlierPid = await StartEarlierAppAsync(terminal);
                    earlierPids.Add(earlierPid);

                    // A1: Ctrl+C stops cmd.exe + its PING grandchild, keeps earlier app open.
                    var base1 = GetPingPids();
                    var run1 = terminal.RunAsync("cmd /c ping -t 127.0.0.1");
                    var newPings1 = await WaitForNewPingPidsAsync(base1);
                    Assert.NotEmpty(newPings1);

                    terminal.StopCurrent();
                    Assert.Same(run1, await Task.WhenAny(run1, Task.Delay(5000)));
                    foreach (int pid in newPings1)
                        Assert.True(await WaitForExitedAsync(pid), $"Ctrl+C left grandchild PING PID {pid} running!");

                    using (var earlier = System.Diagnostics.Process.GetProcessById(earlierPid))
                        Assert.False(earlier.HasExited, "Ctrl+C killed earlier opened app!");

                    // A2: Shell reset (SetShell) stops cmd.exe + its PING grandchild, keeps earlier app open.
                    var base2 = GetPingPids();
                    var run2 = terminal.RunAsync("cmd /c ping -t 127.0.0.1");
                    var newPings2 = await WaitForNewPingPidsAsync(base2);
                    Assert.NotEmpty(newPings2);

                    terminal.SetShell(ShellKind.Cmd);
                    Assert.Same(run2, await Task.WhenAny(run2, Task.Delay(5000)));
                    foreach (int pid in newPings2)
                        Assert.True(await WaitForExitedAsync(pid), $"Shell reset left grandchild PING PID {pid} running!");

                    using (var earlier = System.Diagnostics.Process.GetProcessById(earlierPid))
                        Assert.False(earlier.HasExited, "Shell reset killed earlier opened app!");
                }

                // B. Quitting wSpot (Dispose) stops `cmd /c ping -t 127.0.0.1` + grandchild, keeps earlier app open.
                {
                    var terminal = new TerminalService();
                    terminal.SetShell(ShellKind.PowerShell);
                    int earlierPid = await StartEarlierAppAsync(terminal);
                    earlierPids.Add(earlierPid);

                    var base3 = GetPingPids();
                    var run3 = terminal.RunAsync("cmd /c ping -t 127.0.0.1");
                    var newPings3 = await WaitForNewPingPidsAsync(base3);
                    Assert.NotEmpty(newPings3);

                    terminal.Dispose();
                    Assert.Same(run3, await Task.WhenAny(run3, Task.Delay(5000)));
                    foreach (int pid in newPings3)
                        Assert.True(await WaitForExitedAsync(pid), $"Dispose (quit) left grandchild PING PID {pid} running!");

                    using (var earlier = System.Diagnostics.Process.GetProcessById(earlierPid))
                        Assert.False(earlier.HasExited, "Dispose (quit) killed earlier opened app!");
                }
            }
            finally
            {
                foreach (int pid in earlierPids)
                {
                    try
                    {
                        using var p = System.Diagnostics.Process.GetProcessById(pid);
                        if (!p.HasExited) p.Kill(entireProcessTree: true);
                    }
                    catch { }
                }
            }
        }

        [Fact]
        public void MainViewModel_PinnedTerminal_CloseLauncherStillClosesWindow()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_pinclose_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var db = new AppDatabase(Path.Combine(tempDir, "test.db"));
                using var vm = new MainViewModel(db);
                bool closeFired = false;
                vm.CloseRequested += () => closeFired = true;

                vm.OpenInlineMode(ActivePanelMode.Terminal);
                Assert.True(vm.IsPinned);

                vm.InlineTerminal.CloseLauncherRequested?.Invoke();
                Assert.True(closeFired);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void MainViewModel_ResolveHotkeyAction_HandlesPinnedBehindFocusedAndHidden()
        {
            Assert.Equal(WindowHotkeyAction.Show, MainViewModel.ResolveHotkeyAction(isVisible: false, isPinned: false, isFocused: false));
            Assert.Equal(WindowHotkeyAction.Show, MainViewModel.ResolveHotkeyAction(isVisible: false, isPinned: true, isFocused: false));
            Assert.Equal(WindowHotkeyAction.BringToFront, MainViewModel.ResolveHotkeyAction(isVisible: true, isPinned: true, isFocused: false));
            Assert.Equal(WindowHotkeyAction.Hide, MainViewModel.ResolveHotkeyAction(isVisible: true, isPinned: true, isFocused: true));
            Assert.Equal(WindowHotkeyAction.Hide, MainViewModel.ResolveHotkeyAction(isVisible: true, isPinned: false, isFocused: false));
            Assert.Equal(WindowHotkeyAction.Hide, MainViewModel.ResolveHotkeyAction(isVisible: true, isPinned: false, isFocused: true));
        }

        [Fact]
        public void TerminalViewModel_ShellToggleAndCycleWork()
        {
            var vm = new TerminalViewModel();
            Assert.Equal(ShellKind.PowerShell, vm.SelectedShell);
            Assert.Equal("PS", vm.ShellBadgeLabel);

            vm.CycleShell();
            Assert.Equal(ShellKind.Cmd, vm.SelectedShell);
            Assert.Equal("CMD", vm.ShellBadgeLabel);
            Assert.True(vm.IsCmd);
            Assert.False(vm.IsPowerShell);
            vm.Dispose();
        }
    }
}
