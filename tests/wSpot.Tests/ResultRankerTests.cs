using System;
using System.Collections.Generic;
using wSpot.Models;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class ResultRankerTests
    {
        [Fact]
        public void Rank_CalculatorExpression_CalculationIsFirstRow()
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = "Calculator", TargetPath = "calc.exe" }
            };
            var emptyCommands = new List<AppEntry>();
            var emptyFiles = new List<AppEntry>();
            var emptyUsage = new Dictionary<string, UsageRecord>();

            var results = ResultRanker.Rank(
                "2+3*4",
                apps,
                emptyCommands,
                emptyFiles,
                keepUnmatchedFiles: false,
                emptyUsage,
                DateTime.UtcNow);

            Assert.NotEmpty(results);
            Assert.Equal(ResultKind.Calculator, results[0].Entry.Kind);
            Assert.Equal("14", results[0].Entry.Name);
        }

        [Fact]
        public void Rank_AlwaysAppendsWebSearchAsLastRow()
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = "Notepad", TargetPath = "notepad.exe" }
            };

            var results = ResultRanker.Rank(
                "note",
                apps,
                new List<AppEntry>(),
                new List<AppEntry>(),
                false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            Assert.True(results.Count >= 2);
            var last = results[^1];
            Assert.Equal(ResultKind.WebSearch, last.Entry.Kind);
        }

        [Fact]
        public void Rank_FrecencyBoost_PushesFrequentlyUsedAppToTop()
        {
            var now = DateTime.UtcNow;
            var appA = new AppEntry { Name = "NoteTab", TargetPath = "notetab.exe" };
            var appB = new AppEntry { Name = "Notepad", TargetPath = "notepad.exe" };
            var apps = new List<AppEntry> { appA, appB };

            // Give Notepad a strong usage history (10 launches)
            var usage = new Dictionary<string, UsageRecord>
            {
                [appB.UsageKey] = new UsageRecord(appB.UsageKey, ResultKind.App, appB.Name, appB.TargetPath, 10, 10.0, now, now)
            };

            var results = ResultRanker.Rank(
                "note",
                apps,
                new List<AppEntry>(),
                new List<AppEntry>(),
                false,
                usage,
                now);

            // Notepad should rank above NoteTab due to frecency
            Assert.Equal("Notepad", results[0].Entry.Name);
        }

        [Fact]
        public void Suggest_DangerousCommandsWithConfirmation_ExcludedFromSuggestions()
        {
            var now = DateTime.UtcNow;
            var safeApp = new AppEntry { Name = "Notepad", TargetPath = "notepad.exe" };
            var restartCmd = new AppEntry
            {
                Name = "Restart",
                Kind = ResultKind.Command,
                RequiresConfirmation = true
            };

            var usage = new Dictionary<string, UsageRecord>
            {
                [safeApp.UsageKey] = new UsageRecord(safeApp.UsageKey, ResultKind.App, safeApp.Name, safeApp.TargetPath, 5, 5.0, now, now),
                [restartCmd.UsageKey] = new UsageRecord(restartCmd.UsageKey, ResultKind.Command, restartCmd.Name, "", 10, 10.0, now, now)
            };

            var suggestions = ResultRanker.Suggest(
                new List<AppEntry> { safeApp },
                new List<AppEntry> { restartCmd },
                usage,
                now,
                itemExists: _ => true,
                count: 5);

            Assert.Contains(suggestions, s => s.Name == "Notepad");
            Assert.DoesNotContain(suggestions, s => s.Name == "Restart");
        }

        [Theory]
        [InlineData("on screen keyboard")]
        [InlineData("osk")]
        [InlineData("virtual keyboard")]
        [InlineData("keyboard")]
        public void Rank_OnScreenKeyboard_FoundByMultipleQueries(string query)
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = "On-Screen Keyboard", TargetPath = @"C:\Windows\System32\osk.exe" }
            };
            var commands = QuickCommandCatalog.Create();

            var results = ResultRanker.Rank(
                query,
                apps,
                commands,
                new List<AppEntry>(),
                keepUnmatchedFiles: false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            Assert.Contains(results, r => r.Entry.Name == "On-Screen Keyboard");
        }

        [Fact]
        public void Rank_ExactMatchFolder_RanksAboveScatteredAppAndExcludesExtensionWithoutDot()
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = "Windows Backup", TargetPath = @"C:\Windows\System32\sdclt.exe" }
            };
            var filesAndFolders = new List<AppEntry>
            {
                new AppEntry
                {
                    Name = "db",
                    Kind = ResultKind.Folder,
                    TargetPath = @"C:\Users\user\.antigravity-ide\extensions\lib\third_party\django\db"
                },
                new AppEntry
                {
                    Name = "conversation_summaries.db",
                    Kind = ResultKind.File,
                    TargetPath = @"C:\Users\user\.antigravity\conversation_summaries.db"
                }
            };

            var results = ResultRanker.Rank(
                "db",
                apps,
                new List<AppEntry>(),
                filesAndFolders,
                keepUnmatchedFiles: false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            // Folder "db" must be #1
            Assert.NotEmpty(results);
            Assert.Equal("db", results[0].Entry.Name);
            Assert.Equal(ResultKind.Folder, results[0].Entry.Kind);

            // conversation_summaries.db must not be included because query has no '.'
            Assert.DoesNotContain(results, r => r.Entry.Name == "conversation_summaries.db");

            // Windows Backup must not be included for short query "db"
            Assert.DoesNotContain(results, r => r.Entry.Name == "Windows Backup");
        }

        [Fact]
        public void Rank_QueryWithDot_MatchesFileExtension()
        {
            var files = new List<AppEntry>
            {
                new AppEntry
                {
                    Name = "conversation_summaries.db",
                    Kind = ResultKind.File,
                    TargetPath = @"C:\Users\user\.antigravity\conversation_summaries.db"
                }
            };

            var results = ResultRanker.Rank(
                ".db",
                new List<AppEntry>(),
                new List<AppEntry>(),
                files,
                keepUnmatchedFiles: false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            Assert.Contains(results, r => r.Entry.Name == "conversation_summaries.db");
        }

        [Theory]
        [InlineData("ps", "Windows PowerShell", "VLC media player skinned")]
        [InlineData("np", "Notepad", "Node.js command prompt")]
        [InlineData("gc", "Google Chrome", "Groove Music")]
        public void Rank_FamousAliases_TopRankedOverScatteredMatches(string query, string expectedTop, string scatteredMatch)
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = scatteredMatch, TargetPath = @"C:\apps\other.exe" },
                new AppEntry { Name = expectedTop, TargetPath = @"C:\apps\app.exe" }
            };

            var results = ResultRanker.Rank(
                query,
                apps,
                new List<AppEntry>(),
                new List<AppEntry>(),
                keepUnmatchedFiles: false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            Assert.NotEmpty(results);
            Assert.Equal(expectedTop, results[0].Entry.Name);
            Assert.DoesNotContain(results, r => r.Entry.Name == scatteredMatch);
        }

        [Fact]
        public void Rank_ScreQuery_RanksScreenshotsFolderAboveNestedAndKeywordCommand()
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = "On-Screen Keyboard", TargetPath = @"C:\Windows\System32\osk.exe" }
            };
            var commands = QuickCommandCatalog.Create();
            string picturesDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            string userScreenshots = System.IO.Path.Combine(picturesDir, "Screenshots");

            var filesAndFolders = new List<AppEntry>
            {
                new AppEntry
                {
                    Name = "screenshots",
                    Kind = ResultKind.Folder,
                    TargetPath = @"D:\Projects\Cloud Hardik\seatrush_day4\screenshots"
                },
                new AppEntry
                {
                    Name = "Screenshots",
                    Kind = ResultKind.Folder,
                    TargetPath = userScreenshots
                }
            };

            var screResults = ResultRanker.Rank(
                "screen",
                apps,
                commands,
                filesAndFolders,
                keepUnmatchedFiles: false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            // Screenshots in Pictures must rank above buried project screenshots AND above keyword-only Lock command
            int userFolderIdx = screResults.FindIndex(r => r.Entry.TargetPath == userScreenshots);
            int projectFolderIdx = screResults.FindIndex(r => r.Entry.TargetPath.Contains("seatrush_day4"));
            int lockIdx = screResults.FindIndex(r => r.Entry.Name == "Lock");

            Assert.True(userFolderIdx >= 0, "Pictures\\Screenshots should be included");
            Assert.True(projectFolderIdx >= 0, "Project screenshots should be included");
            Assert.True(userFolderIdx < projectFolderIdx, "Pictures\\Screenshots should outrank nested project screenshots");
            Assert.True(lockIdx < 0 || userFolderIdx < lockIdx, "Pictures\\Screenshots should outrank keyword-only Lock command");
        }

        [Fact]
        public void Rank_ScQuery_KeepsMatchingAppEvenWhenManyFilesAndFoldersMatch()
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = "On-Screen Keyboard", TargetPath = @"C:\Windows\System32\osk.exe" }
            };

            var filesAndFolders = new List<AppEntry>();
            for (int i = 0; i < 20; i++)
            {
                filesAndFolders.Add(new AppEntry
                {
                    Name = $"Screenshot_{i:D2}.png",
                    Kind = ResultKind.File,
                    TargetPath = $@"C:\Users\aniru\Desktop\Screenshot_{i:D2}.png"
                });
            }

            var results = ResultRanker.Rank(
                "sc",
                apps,
                new List<AppEntry>(),
                filesAndFolders,
                keepUnmatchedFiles: false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            Assert.Contains(results, r => r.Entry.Name == "On-Screen Keyboard");
        }
    }
}
