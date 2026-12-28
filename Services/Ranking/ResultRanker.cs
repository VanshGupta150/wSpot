using System;
using System.Collections.Generic;
using System.Linq;
using wSpot.Models;

namespace wSpot.Services
{
    /// <summary>One row the ranker chose: its score, and which letters of the name matched (to draw in bold).</summary>
    public sealed record RankedResult(AppEntry Entry, int Score, IEnumerable<int>? MatchedIndices);

    /// <summary>
    /// Turns "what was typed" plus "everything we know about" into the ordered list
    /// the user sees. It has no UI, database or clock access (the clock arrives as a
    /// parameter), so every rule here can be tested with plain objects.
    ///
    /// Ordering rule: score = fuzzy match quality + a scaled bonus for apps and commands
    /// + a frecency boost for things the user opens a lot - depth penalty for deep paths.
    /// A valid calculation always goes first. The web-search row is always last.
    /// </summary>
    public static class ResultRanker
    {
        public const int MaxResults = 15;      // rows in the list, not counting the web-search row
        public const int AppScoreBonus = 10;   // base bonus for apps before scaling
        public const int MinFuzzyScore = 5;    // matches weaker than this are dropped

        // Far above anything the fuzzy matcher can produce, so a valid calculation is always the first row.
        private const int CalculatorScore = 100_000;

        /// <param name="keepUnmatchedFiles">
        /// True for a fresh result set: Everything already decided those files match
        /// (it may have matched on the folder name), so they stay even if the fuzzy
        /// matcher finds nothing in the file name. False when re-checking files left
        /// over from an earlier query: those must still match, or they drop out.
        /// </param>
        public static List<RankedResult> Rank(
            string query,
            IReadOnlyList<AppEntry> apps,
            IReadOnlyList<AppEntry> commands,
            IReadOnlyList<AppEntry> filesAndFolders,
            bool keepUnmatchedFiles,
            IReadOnlyDictionary<string, UsageRecord> usage,
            DateTime nowUtc,
            AppEntry? aiEntry = null,
            QueryMode mode = QueryMode.All)
        {
            var ranked = new List<RankedResult>();

            if (query.Length == 0 && mode != QueryMode.SettingsOnly)
                return ranked;

            // 1. A calculation or quick tool (unit conversion, hex/bin, timestamp, color swatch).
            if (mode == QueryMode.All || mode == QueryMode.Calculator)
            {
                if (QuickTools.TryEvaluate(query, nowUtc, out QuickToolResult quickTool))
                    ranked.Add(new RankedResult(QuickTools.ToAppEntry(quickTool), CalculatorScore, null));
                else if (ExpressionEvaluator.TryEvaluate(query, out double calculated))
                    ranked.Add(new RankedResult(CreateCalculatorEntry(calculated), CalculatorScore, null));

                if (mode == QueryMode.Calculator)
                    return ranked;
            }

            // 1b. An explicit AI question (e.g. "? what is polymorphism" or "ai who wrote hamlet")
            bool isExplicitAi = mode == QueryMode.Ai || ((query.StartsWith("?") || query.StartsWith("ai ", StringComparison.OrdinalIgnoreCase)) && query.Trim().Length > 1);
            if (isExplicitAi && aiEntry != null)
                ranked.Add(new RankedResult(aiEntry, 90_000, null));

            // Sets for app deduplication and collision avoidance.
            var appTargets = new HashSet<string>(apps.Select(a => a.TargetPath), StringComparer.OrdinalIgnoreCase);
            var appNames = new HashSet<string>(apps.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);

            bool searchingUninstaller = query.Contains("uninst", StringComparison.OrdinalIgnoreCase);

            // 2. Installed apps.
            var seenRankedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (mode == QueryMode.All || mode == QueryMode.AppsOnly)
            foreach (AppEntry app in apps)
            {
                if (!seenRankedNames.Add(app.Name)) continue;

                // Suppress uninstallers from cluttering normal app searches unless explicitly searching for them.
                bool isUninstaller = app.Name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)
                                  || app.Name.EndsWith("Uninstaller", StringComparison.OrdinalIgnoreCase);
                if (isUninstaller && !searchingUninstaller)
                    continue;

                bool isFamousAlias = MatchesFamousAlias(app.Name, query);

                // For short queries (<= 3 characters), require famous alias, prefix, contiguous match,
                // or word initials so 2-letter queries don't match scattered letters across unrelated words.
                if (query.Length <= 3 && !isFamousAlias && !IsValidShortQueryMatch(query, app.Name))
                {
                    continue;
                }

                int? score = FuzzyMatcher.Score(query, app.Name);
                if (!isFamousAlias && (!score.HasValue || score.Value < MinFuzzyScore)) continue;

                int baseScore = score ?? MinFuzzyScore;

                // Priority bonuses:
                int matchBonus = 0;
                if (isFamousAlias)
                    matchBonus = 35; // Famous shortcut (e.g. ps -> PowerShell, np -> Notepad, gc -> Chrome)
                else if (string.Equals(query, app.Name, StringComparison.OrdinalIgnoreCase))
                    matchBonus = 35; // Exact name match
                else if (app.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    matchBonus = 15; // Prefix match
                else if (app.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    matchBonus = 8;  // Contiguous substring match

                int bonus = Math.Min(AppScoreBonus, Math.Max(2, baseScore / 3));
                int total = baseScore + bonus + matchBonus + FrecencyBoost(app, usage, nowUtc);
                ranked.Add(new RankedResult(app, total, FuzzyMatcher.MatchedIndices(query, app.Name)));
            }

            // 3. Quick commands & Windows Settings. Matching their keywords too means "reboot" finds Restart
            //    and "audio" finds Sound Settings. A command is skipped when an installed app with the same
            //    name was already matched.
            if (mode == QueryMode.All || mode == QueryMode.SettingsOnly)
            foreach (AppEntry command in commands)
            {
                bool isSetting = command.Kind == ResultKind.Setting;
                if (mode == QueryMode.SettingsOnly && !isSetting) continue;
                if (mode == QueryMode.SettingsOnly && query.Length == 0)
                {
                    ranked.Add(new RankedResult(command, 10 + FrecencyBoost(command, usage, nowUtc), null));
                    continue;
                }

                if (ranked.Exists(r => string.Equals(r.Entry.Name, command.Name, StringComparison.OrdinalIgnoreCase))) continue;

                bool nameAllowed = !isSetting || query.Length > 3 || IsValidShortQueryMatch(query, command.Name);

                int? nameScore = nameAllowed ? FuzzyMatcher.Score(query, command.Name) : null;
                int[]? indices = nameScore.HasValue ? FuzzyMatcher.MatchedIndices(query, command.Name) : null;

                if (nameScore.HasValue && nameScore.Value >= MinFuzzyScore)
                {
                    int matchBonus = 0;
                    if (string.Equals(query, command.Name, StringComparison.OrdinalIgnoreCase))
                        matchBonus = 35;
                    else if (command.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                        matchBonus = 15;
                    else if (command.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        matchBonus = 8;

                    int bonus = Math.Min(AppScoreBonus, Math.Max(2, nameScore.Value / 3));
                    int total = nameScore.Value + bonus + matchBonus + FrecencyBoost(command, usage, nowUtc);
                    ranked.Add(new RankedResult(command, total, indices));
                    continue;
                }

                // Keyword-only fallback (e.g. "reboot" -> Restart, "lock screen" -> Lock, "bt" -> Bluetooth).
                // Gently lower than direct name matches so hidden keywords don't outrank
                // actual apps or folders sharing the query name.
                int? bestKeyword = null;
                foreach (string keyword in SplitKeywords(command.Keywords))
                {
                    if (isSetting && query.Length <= 3 && !IsValidShortQueryMatch(query, keyword))
                        continue;

                    int? keywordScore = FuzzyMatcher.Score(query, keyword);
                    if (keywordScore.HasValue && (!bestKeyword.HasValue || keywordScore.Value > bestKeyword.Value))
                        bestKeyword = keywordScore;
                }

                if (!bestKeyword.HasValue || bestKeyword.Value < MinFuzzyScore) continue;

                int keywordTotal = Math.Max(MinFuzzyScore, bestKeyword.Value - 15) + FrecencyBoost(command, usage, nowUtc);
                ranked.Add(new RankedResult(command, keywordTotal, null));
            }

            // 4. Files and folders. File names often use "_" or "-" where a person would type a space.
            string compactQuery = new string(query.Where(c => !char.IsWhiteSpace(c)).ToArray());
            bool queryHasDot = query.Contains('.');

            if (mode == QueryMode.All || mode == QueryMode.FilesOnly)
            foreach (AppEntry item in filesAndFolders)
            {
                // Deduplicate: if an app with the same target or name is already in the Start Menu index, drop the file copy.
                if (item.Kind == ResultKind.App && (appTargets.Contains(item.TargetPath) || appNames.Contains(item.Name)))
                    continue;

                // Extension isolation: If query has no dot, match files against their name without extension
                string searchTargetName = item.Name;
                if (item.Kind == ResultKind.File && !queryHasDot)
                {
                    int dotIdx = item.Name.IndexOf('.');
                    if (dotIdx > 0)
                        searchTargetName = item.Name.Substring(0, dotIdx);
                }

                if (compactQuery.Length <= 3 && !IsValidShortQueryMatch(compactQuery, searchTargetName))
                {
                    continue;
                }

                int boost = FrecencyBoost(item, usage, nowUtc);
                int libraryBonus = GetUserLibraryBonus(item.TargetPath);
                int? score = FuzzyMatcher.Score(compactQuery, searchTargetName);

                if (score.HasValue && score.Value >= MinFuzzyScore)
                {
                    // Depth penalty: shallow paths outrank deeply nested ones.
                    int depth = item.TargetPath.Count(c => c == '\\' || c == '/');
                    int depthPenalty = Math.Max(0, depth - 3);

                    // Priority bonuses:
                    int matchBonus = 0;
                    if (string.Equals(compactQuery, searchTargetName, StringComparison.OrdinalIgnoreCase))
                        matchBonus = 35; // Reasonable exact match bonus (beats depth penalties comfortably)
                    else if (searchTargetName.StartsWith(compactQuery, StringComparison.OrdinalIgnoreCase))
                        matchBonus = 15; // Prefix match
                    else if (searchTargetName.IndexOf(compactQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                        matchBonus = 8;  // Contiguous match

                    // Apps found via file search (e.g. Spotify on Desktop) get the scaled app bonus too.
                    int appBonus = item.Kind == ResultKind.App
                        ? Math.Min(AppScoreBonus, Math.Max(2, score.Value / 3))
                        : 0;

                    int total = score.Value + appBonus + matchBonus + libraryBonus + boost - depthPenalty;
                    ranked.Add(new RankedResult(item, total, FuzzyMatcher.MatchedIndices(compactQuery, item.Name)));
                }
                else if (score.HasValue)
                {
                    // Below minimum threshold: drop loose/weak matches
                }
                else if (keepUnmatchedFiles && !queryHasDot)
                {
                    // Only keep unmatched files if their base name contains the query
                    if (searchTargetName.IndexOf(compactQuery, StringComparison.OrdinalIgnoreCase) >= 0)
                        ranked.Add(new RankedResult(item, boost + libraryBonus, null));
                }
            }

            // 5. Best first. OrderByDescending is stable, so equal scores keep insertion order.
            List<RankedResult> ordered = ranked
                .OrderByDescending(r => r.Score)
                .ToList();

            List<RankedResult> top = ordered
                .Take(MaxResults)
                .ToList();

            // Ensure files/folders don't completely crowd out matching Apps or Commands
            // (e.g. 15 "sc*" files/folders hiding "On-Screen Keyboard" when typing "sc").
            if (mode == QueryMode.All)
            {
                const int reservedAppSlots = 3;
                int appsInTop = top.Count(r => r.Entry.Kind == ResultKind.App || r.Entry.Kind == ResultKind.Command);
                if (appsInTop < reservedAppSlots)
                {
                    var hiddenApps = ordered
                        .Skip(MaxResults)
                        .Where(r => r.Entry.Kind == ResultKind.App || r.Entry.Kind == ResultKind.Command)
                        .Take(reservedAppSlots - appsInTop)
                        .ToList();

                    foreach (var appRow in hiddenApps)
                    {
                        int replaceIdx = top.FindLastIndex(r => r.Entry.Kind == ResultKind.File || r.Entry.Kind == ResultKind.Folder);
                        if (replaceIdx >= 0)
                            top[replaceIdx] = appRow;
                    }

                    top = top.OrderByDescending(r => r.Score).ToList();
                }
            }

            // 6. The AI fallback (if available and not already added as explicit AI at top).
            if (mode == QueryMode.All && aiEntry != null && !isExplicitAi)
            {
                top.Add(new RankedResult(aiEntry, 0, null));
            }

            // 7. The web search fallback is always the last row in normal mode (omitted in inline '?' AI mode).
            if (mode == QueryMode.All)
            {
                top.Add(new RankedResult(WebSearch.CreateEntry(query), 0, null));
            }

            return top;
        }

        /// <summary>
        /// What to show in the empty search box: the things launched most (and most
        /// recently), best first. Commands that need confirmation are left out so a
        /// quick Enter can never restart the PC; files that have been deleted are left out.
        /// </summary>
        public static List<AppEntry> Suggest(
            IReadOnlyList<AppEntry> apps,
            IReadOnlyList<AppEntry> commands,
            IReadOnlyDictionary<string, UsageRecord> usage,
            DateTime nowUtc,
            Func<string, bool> itemExists,
            int count = 5)
        {
            var known = new Dictionary<string, AppEntry>(StringComparer.Ordinal);

            foreach (AppEntry app in apps) known.TryAdd(app.UsageKey, app);
            foreach (AppEntry command in commands) known.TryAdd(command.UsageKey, command);

            var scored = new List<(UsageRecord Record, double Current)>();

            foreach (UsageRecord record in usage.Values)
            {
                double current = FrecencyScorer.CurrentScore(record, nowUtc);

                if (current >= FrecencyScorer.MinSuggestionScore)
                    scored.Add((record, current));
            }

            var suggestions = new List<AppEntry>();

            foreach (var (record, _) in scored.OrderByDescending(s => s.Current))
            {
                if (suggestions.Count >= count) break;

                AppEntry? entry = null;

                if (known.TryGetValue(record.Key, out AppEntry? match))
                {
                    entry = match;
                }
                else if ((record.Kind == ResultKind.File || record.Kind == ResultKind.Folder) && itemExists(record.TargetPath))
                {
                    entry = new AppEntry { Kind = record.Kind, Name = record.Name, TargetPath = record.TargetPath };
                }

                if (entry is null || entry.RequiresConfirmation) continue;

                suggestions.Add(entry);
            }

            return suggestions;
        }

        private static int FrecencyBoost(AppEntry entry, IReadOnlyDictionary<string, UsageRecord> usage, DateTime nowUtc)
        {
            if (!entry.TrackUsage) return 0;

            if (usage.TryGetValue(entry.UsageKey, out UsageRecord? record))
                return FrecencyScorer.RankingBoost(FrecencyScorer.CurrentScore(record, nowUtc));

            return 0;
        }

        private static IEnumerable<string> SplitKeywords(string keywords) =>
            keywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private static AppEntry CreateCalculatorEntry(double value)
        {
            string text = ExpressionEvaluator.Format(value);

            return new AppEntry
            {
                Kind = ResultKind.Calculator,
                Name = text,
                TargetPath = text,
                Description = "Press Enter to copy the result",
                TrackUsage = false
            };
        }

        private static readonly Dictionary<string, string[]> FamousAppAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Google Chrome"] = new[] { "gc", "chrome" },
            ["Chrome"] = new[] { "gc", "chrome" },
            ["Notepad"] = new[] { "np", "note" },
            ["Windows PowerShell"] = new[] { "ps", "powershell", "pwsh" },
            ["Windows PowerShell (x86)"] = new[] { "ps", "powershell", "pwsh" },
            ["PowerShell"] = new[] { "ps", "powershell", "pwsh" },
            ["PowerShell 7 (x64)"] = new[] { "ps", "powershell", "pwsh" },
            ["PowerShell 7"] = new[] { "ps", "powershell", "pwsh" },
            ["Command Prompt"] = new[] { "cmd", "terminal" },
            ["Visual Studio Code"] = new[] { "vs", "vsc", "vscode", "code" },
            ["Visual Studio"] = new[] { "vs", "devenv" },
            ["Windows Terminal"] = new[] { "wt", "terminal" },
            ["Microsoft Edge"] = new[] { "edge", "msedge" },
            ["Sublime Text"] = new[] { "subl", "sublime" },
            ["Calculator"] = new[] { "calc" },
            ["Task Manager"] = new[] { "tm", "taskmgr" },
            ["File Explorer"] = new[] { "exp", "explorer" },
            ["On-Screen Keyboard"] = new[] { "osk" },
            ["Microsoft Word"] = new[] { "word", "winword" },
            ["Word"] = new[] { "word", "winword" },
            ["Microsoft Excel"] = new[] { "excel" },
            ["Excel"] = new[] { "excel" },
            ["Microsoft PowerPoint"] = new[] { "ppt", "powerpoint" },
            ["PowerPoint"] = new[] { "ppt", "powerpoint" },
            ["VLC media player"] = new[] { "vlc" }
        };

        private static bool MatchesFamousAlias(string appName, string query)
        {
            foreach (var kvp in FamousAppAliases)
            {
                if (appName.Equals(kvp.Key, StringComparison.OrdinalIgnoreCase) ||
                    appName.StartsWith(kvp.Key + " ", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var alias in kvp.Value)
                    {
                        if (string.Equals(query, alias, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            return false;
        }

        private static readonly string[] UserLibraryRoots = BuildUserLibraryRoots();

        private static string[] BuildUserLibraryRoots()
        {
            var candidates = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            };

            return candidates
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.TrimEnd('\\', '/') + "\\")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static int GetUserLibraryBonus(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath)) return 0;

            foreach (string root in UserLibraryRoots)
            {
                if (targetPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    // Direct child of Pictures/Desktop/Documents/Downloads gets +8, deeper inside gets +4
                    string remainder = targetPath.Substring(root.Length);
                    bool isDirectChild = remainder.IndexOfAny(new[] { '\\', '/' }) < 0;
                    return isDirectChild ? 8 : 4;
                }
            }

            return 0;
        }

        private static bool IsValidShortQueryMatch(string query, string target)
        {
            if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(target))
                return false;

            // 1. Exact match
            if (string.Equals(query, target, StringComparison.OrdinalIgnoreCase))
                return true;

            // 2. Starts with query (prefix)
            if (target.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                return true;

            // 3. Contiguous substring
            if (target.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            // 4. Initials of consecutive words starting from word 0 (e.g. "VS" for "Visual Studio", "VSC" for "Visual Studio Code")
            var words = target.Split(new[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length >= query.Length)
            {
                bool matchesFromStart = true;
                for (int i = 0; i < query.Length; i++)
                {
                    if (char.ToLowerInvariant(words[i][0]) != char.ToLowerInvariant(query[i]))
                    {
                        matchesFromStart = false;
                        break;
                    }
                }
                if (matchesFromStart) return true;
            }

            return false;
        }
    }
}
