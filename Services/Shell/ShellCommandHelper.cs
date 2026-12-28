using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using wSpot.Models;

namespace wSpot.Services
{
    /// <summary>
    /// Handles '>' shell commands: explicit working directory, chained-operator detection,
    /// interactive command detection, and silent/zero-flash launches for GUI openers
    /// ("start", "explorer", "code", "notepad").
    /// </summary>
    public static class ShellCommandHelper
    {
        private static readonly string[] OpenerCommands = { "start", "explorer", "code", "notepad", "calc", "mspaint", "wt" };

        private static readonly string[] AlwaysInteractiveCommands =
        {
            "ssh", "vim", "nvim", "nano", "emacs", "vi", "htop", "less", "more",
            "diskpart", "telnet", "ftp", "sftp", "top"
        };

        private static readonly string[] ReplIfBareCommands =
        {
            "python", "python3", "py", "node", "irb", "psql", "mysql", "sqlite3",
            "wsl", "cmd", "powershell", "pwsh"
        };

        public static string GetDefaultWorkingDirectory()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile) && Directory.Exists(profile))
                return profile;

            return Environment.CurrentDirectory;
        }

        /// <summary>True when a command chains multiple statements using &amp;, |, or ; outside quotes.</summary>
        public static bool HasChainingOperator(string? command)
        {
            if (string.IsNullOrEmpty(command)) return false;

            bool inSingle = false;
            bool inDouble = false;

            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (c == '\'' && !inDouble) { inSingle = !inSingle; continue; }
                if (c == '"' && !inSingle) { inDouble = !inDouble; continue; }

                if (!inSingle && !inDouble && (c == '&' || c == '|' || c == ';'))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// True when a command is an unchained "open something" command (start, explorer,
        /// code, notepad, calc, mspaint, wt) whose completion should close wSpot automatically.
        /// </summary>
        public static bool IsOpenerCommand(string? command)
        {
            string trimmed = (command ?? string.Empty).Trim();
            if (trimmed.Length == 0 || HasChainingOperator(trimmed))
                return false;

            string first = FirstToken(trimmed);
            return OpenerCommands.Contains(first, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>True for bare `cd` / `Set-Location` / `sl` / `chdir` directory changes.</summary>
        public static bool IsDirectoryChangeCommand(string? command)
        {
            string trimmed = (command ?? string.Empty).Trim();
            if (trimmed.Length == 0 || HasChainingOperator(trimmed))
                return false;

            string first = FirstToken(trimmed);
            return first.Equals("cd", StringComparison.OrdinalIgnoreCase)
                || first.Equals("chdir", StringComparison.OrdinalIgnoreCase)
                || first.Equals("Set-Location", StringComparison.OrdinalIgnoreCase)
                || first.Equals("sl", StringComparison.OrdinalIgnoreCase)
                || first.Equals("pushd", StringComparison.OrdinalIgnoreCase)
                || first.Equals("popd", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True for commands that require an interactive console (TUI, REPL, password prompt,
        /// or editor) and must be sent straight to a real external terminal.
        /// </summary>
        public static bool IsInteractiveCommand(string? command)
        {
            string trimmed = (command ?? string.Empty).Trim();
            if (trimmed.Length == 0) return false;

            // Even if chained, check the first segment? Only route pure interactive commands or leading TUI.
            if (HasChainingOperator(trimmed)) return false;

            string[] tokens = SplitTopLevelTokens(trimmed);
            if (tokens.Length == 0) return false;

            string cmd = Path.GetFileNameWithoutExtension(Unquote(tokens[0])).ToLowerInvariant();

            if (AlwaysInteractiveCommands.Contains(cmd, StringComparer.OrdinalIgnoreCase))
                return true;

            if (ReplIfBareCommands.Contains(cmd, StringComparer.OrdinalIgnoreCase) && tokens.Length == 1)
                return true;

            // "npm init" (unless non-interactive -y / --yes)
            if (cmd == "npm" && tokens.Length >= 2 && tokens[1].Equals("init", StringComparison.OrdinalIgnoreCase))
            {
                bool hasYes = tokens.Any(t => t.Equals("-y", StringComparison.OrdinalIgnoreCase) || t.Equals("--yes", StringComparison.OrdinalIgnoreCase));
                if (!hasYes) return true;
            }

            // "git rebase -i" / "git rebase --interactive"
            if (cmd == "git" && tokens.Length >= 2 && tokens[1].Equals("rebase", StringComparison.OrdinalIgnoreCase))
            {
                if (tokens.Any(t => t.Equals("-i", StringComparison.OrdinalIgnoreCase) || t.Equals("--interactive", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }

            // "git commit" without -m (including bundled short flags like -am) / --message / --no-edit
            if (cmd == "git" && tokens.Length >= 2 && tokens[1].Equals("commit", StringComparison.OrdinalIgnoreCase))
            {
                bool nonInteractive = tokens.Skip(2).Any(t =>
                    t.Equals("-m", StringComparison.OrdinalIgnoreCase) ||
                    (t.Length >= 2 && t[0] == '-' && t[1] != '-' && t.Substring(1).Contains('m')) ||
                    t.Equals("--message", StringComparison.OrdinalIgnoreCase) ||
                    t.StartsWith("--message=", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("--no-edit", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("--reuse-message", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("-C", StringComparison.Ordinal));
                if (!nonInteractive) return true;
            }

            return false;
        }

        public static bool TryBuildDirectLaunch(string command, string workingDirectory, out AppEntry? entry)
        {
            entry = null;
            string trimmed = (command ?? string.Empty).Trim();
            if (trimmed.Length == 0 || HasChainingOperator(trimmed))
                return false;

            // 1. "start <target>" — bypass cmd.exe completely so no console window flashes.
            if (TryStripCommandPrefix(trimmed, "start", out string startArg))
            {
                string target = UnwrapStartTitle(startArg).Trim();
                if (target.Length == 0)
                    return false;

                return TryBuildTargetLaunch(target, workingDirectory, out entry);
            }

            // 2. "explorer" or "explorer <path>"
            if (string.Equals(trimmed, "explorer", StringComparison.OrdinalIgnoreCase))
            {
                entry = new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = "Open File Explorer",
                    Description = "Launches directly (no terminal window)",
                    TargetPath = "explorer.exe",
                    TrackUsage = false
                };
                return true;
            }

            if (TryStripCommandPrefix(trimmed, "explorer", out string expArg))
            {
                string resolved = ResolveRelativePath(Unquote(expArg), workingDirectory);
                entry = new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = $"Open in Explorer: {resolved}",
                    Description = "Launches directly (no terminal window)",
                    TargetPath = "explorer.exe",
                    Arguments = $"\"{resolved}\"",
                    WorkingDirectory = workingDirectory,
                    TrackUsage = false
                };
                return true;
            }

            // 3. "code" / "code <path>" — code is code.cmd on Windows; return false here so
            //    TerminalService executes it inside the hidden shell (zero console flash!).
            if (string.Equals(trimmed, "code", StringComparison.OrdinalIgnoreCase) ||
                TryStripCommandPrefix(trimmed, "code", out _))
            {
                return false;
            }

            // 4. Bare GUI commands ("notepad", "notepad foo.txt", "calc", "mspaint", "wt")
            if (TryMatchGuiProgram(trimmed, workingDirectory, out entry))
                return true;

            return false;
        }

        private static bool TryBuildTargetLaunch(string rawTarget, string workingDirectory, out AppEntry? entry)
        {
            entry = null;
            string target = Unquote(rawTarget);

            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
            {
                entry = new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = $"Open {target}",
                    Description = "Opens directly (no terminal window)",
                    TargetPath = target,
                    TrackUsage = false
                };
                return true;
            }

            string candidatePath = ResolveRelativePath(target, workingDirectory);
            if (Directory.Exists(candidatePath))
            {
                entry = new AppEntry
                {
                    Kind = ResultKind.Folder,
                    Name = $"Open folder: {candidatePath}",
                    Description = "Opens directly in Explorer (no terminal window)",
                    TargetPath = candidatePath,
                    WorkingDirectory = workingDirectory,
                    TrackUsage = false
                };
                return true;
            }

            if (File.Exists(candidatePath))
            {
                entry = new AppEntry
                {
                    Kind = ResultKind.File,
                    Name = $"Open file: {Path.GetFileName(candidatePath)}",
                    Description = $"{candidatePath} • Opens directly (no terminal window)",
                    TargetPath = candidatePath,
                    WorkingDirectory = workingDirectory,
                    TrackUsage = false
                };
                return true;
            }

            if (!target.Contains(' ', StringComparison.Ordinal))
            {
                entry = new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = $"Open {target}",
                    Description = $"Launches directly from {workingDirectory} (no terminal window)",
                    TargetPath = target,
                    WorkingDirectory = workingDirectory,
                    TrackUsage = false
                };
                return true;
            }

            return false;
        }

        private static bool TryMatchGuiProgram(string trimmed, string workingDirectory, out AppEntry? entry)
        {
            entry = null;
            string[] guiNames = { "notepad", "calc", "mspaint", "wt" };

            foreach (string name in guiNames)
            {
                if (string.Equals(trimmed, name, StringComparison.OrdinalIgnoreCase))
                {
                    entry = new AppEntry
                    {
                        Kind = ResultKind.Command,
                        Name = $"Open {name}",
                        Description = $"Launches directly from {workingDirectory} (no terminal window)",
                        TargetPath = name,
                        WorkingDirectory = workingDirectory,
                        TrackUsage = false
                    };
                    return true;
                }

                if (TryStripCommandPrefix(trimmed, name, out string arg))
                {
                    entry = new AppEntry
                    {
                        Kind = ResultKind.Command,
                        Name = $"Open {name} {arg}",
                        Description = $"Launches directly from {workingDirectory} (no terminal window)",
                        TargetPath = name,
                        Arguments = arg,
                        WorkingDirectory = workingDirectory,
                        TrackUsage = false
                    };
                    return true;
                }
            }

            return false;
        }

        private static string FirstToken(string trimmed)
        {
            int idx = trimmed.IndexOfAny(new[] { ' ', '\t' });
            return idx < 0 ? trimmed : trimmed.Substring(0, idx);
        }

        private static string[] SplitTopLevelTokens(string text) =>
            Regex.Matches(text, "(?:\"[^\"]*\"|'[^']*'|\\S)+")
                 .Select(m => m.Value)
                 .ToArray();

        private static bool TryStripCommandPrefix(string text, string prefix, out string remainder)
        {
            remainder = string.Empty;
            if (text.Length > prefix.Length &&
                text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                char.IsWhiteSpace(text[prefix.Length]))
            {
                remainder = text.Substring(prefix.Length).Trim();
                return true;
            }

            return false;
        }

        private static string UnwrapStartTitle(string arg)
        {
            if (arg.StartsWith("\"\"", StringComparison.Ordinal) && arg.Length > 2 && char.IsWhiteSpace(arg[2]))
                return arg.Substring(2).Trim();
            return arg;
        }

        private static string Unquote(string s)
        {
            string t = s.Trim();
            if (t.Length >= 2 && ((t[0] == '"' && t[^1] == '"') || (t[0] == '\'' && t[^1] == '\'')))
                return t.Substring(1, t.Length - 2);
            return t;
        }

        private static string ResolveRelativePath(string target, string workingDirectory)
        {
            string expanded = DirectPathResolver.NormalizeCandidate(target);
            if (expanded == ".") return workingDirectory;
            if (DirectPathResolver.LooksLikePath(expanded)) return expanded;

            try
            {
                return Path.GetFullPath(Path.Combine(workingDirectory, expanded));
            }
            catch
            {
                return expanded;
            }
        }
    }
}
