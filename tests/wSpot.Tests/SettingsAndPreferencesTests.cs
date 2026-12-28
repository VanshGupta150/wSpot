using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using wSpot.Models;
using wSpot.Services;
using wSpot.ViewModels;
using Xunit;

namespace wSpot.Tests
{
    public class SettingsAndPreferencesTests
    {
        [Fact]
        public void HotkeyConfig_Resolve_HandlesDefaultCaseInsensitiveAndInvalid()
        {
            Assert.Equal("Ctrl+Space", HotkeyConfig.Resolve(null).Id);
            Assert.Equal("Ctrl+Space", HotkeyConfig.Resolve("").Id);
            Assert.Equal("Ctrl+Space", HotkeyConfig.Resolve("Unknown+Key").Id);
            Assert.Equal("Alt+Space", HotkeyConfig.Resolve("  alt+space  ").Id);
            Assert.Equal("Ctrl+Shift+Space", HotkeyConfig.Resolve("CTRL+SHIFT+SPACE").Id);
        }

        [Fact]
        public void HotkeyConfig_BuildCandidateOrder_PutsPreferredFirstWithoutDuplicates()
        {
            var order = HotkeyConfig.BuildCandidateOrder("Alt+Space");

            Assert.Equal("Alt+Space", order[0].Id);
            Assert.Equal(HotkeyConfig.AllOptions.Count, order.Count);
            Assert.Equal(order.Count, order.Select(o => o.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void AppSettingsService_FolderList_RoundTripsDedupesAndHandlesCorruptJson()
        {
            WithTempDb(db =>
            {
                AppSettingsService.SaveFolderList(db, AppSettingsService.ExtraFoldersKey, new[]
                {
                    "  \"D:\\Projects\\\"  ",
                    "d:\\projects",
                    "D:\\Notes/",
                    "   ",
                    ""
                });

                var loaded = AppSettingsService.LoadFolderList(db, AppSettingsService.ExtraFoldersKey);
                Assert.Equal(new[] { "D:\\Projects", "D:\\Notes" }, loaded);

                db.SetSetting(AppSettingsService.ExtraFoldersKey, "{not valid json");
                Assert.Empty(AppSettingsService.LoadFolderList(db, AppSettingsService.ExtraFoldersKey));
            });
        }

        [Fact]
        public void AppSettingsService_SearchDepth_ClampsDefaultsAndDescribesWarnings()
        {
            WithTempDb(db =>
            {
                Assert.Equal(AppSettingsService.DefaultSearchDepth, AppSettingsService.LoadSearchDepth(db));
                Assert.Equal(AppSettingsService.MinSearchDepth, AppSettingsService.ClampSearchDepth(0));
                Assert.Equal(AppSettingsService.MaxSearchDepth, AppSettingsService.ClampSearchDepth(99));

                AppSettingsService.SaveSearchDepth(db, 0);
                Assert.Equal(AppSettingsService.MinSearchDepth, AppSettingsService.LoadSearchDepth(db));

                AppSettingsService.SaveSearchDepth(db, 14);
                Assert.Equal(14, AppSettingsService.LoadSearchDepth(db));

                db.SetSetting(AppSettingsService.SearchDepthKey, "not-a-number");
                Assert.Equal(AppSettingsService.DefaultSearchDepth, AppSettingsService.LoadSearchDepth(db));
            });

            Assert.Equal(0, AppSettingsService.DescribeSearchDepth(3).Severity);
            Assert.Equal(0, AppSettingsService.DescribeSearchDepth(AppSettingsService.DefaultSearchDepth).Severity);
            Assert.Equal(1, AppSettingsService.DescribeSearchDepth(AppSettingsService.WarningSearchDepthThreshold).Severity);
            Assert.Equal(2, AppSettingsService.DescribeSearchDepth(AppSettingsService.HighWarningSearchDepthThreshold).Severity);
        }

        [Fact]
        public async Task FolderScanFileSearcher_RespectsCustomMaxFolderDepth()
        {
            string tempRoot = CreateTempDir();
            try
            {
                string level1 = Path.Combine(tempRoot, "L1");
                string level2 = Path.Combine(level1, "L2");
                string level3 = Path.Combine(level2, "L3");
                Directory.CreateDirectory(level3);

                string shallowFile = Path.Combine(level1, "depthcheck_shallow.txt");
                string deepFile = Path.Combine(level3, "depthcheck_deep.txt");
                File.WriteAllText(shallowFile, "shallow");
                File.WriteAllText(deepFile, "deep");

                var shallowSearcher = new FolderScanFileSearcher(new[] { tempRoot });
                shallowSearcher.UpdatePreferences(Array.Empty<string>(), Array.Empty<string>(), warmUp: false, maxFolderDepth: 1);
                Assert.Equal(1, shallowSearcher.MaxFolderDepth);
                var (shallowResults, _) = await shallowSearcher.SearchAsync("depthcheck", 50, CancellationToken.None);
                Assert.Contains(shallowFile, shallowResults);
                Assert.DoesNotContain(deepFile, shallowResults);

                var deepSearcher = new FolderScanFileSearcher(new[] { tempRoot });
                deepSearcher.UpdatePreferences(Array.Empty<string>(), Array.Empty<string>(), warmUp: false, maxFolderDepth: 4);
                Assert.Equal(4, deepSearcher.MaxFolderDepth);
                var (deepResults, _) = await deepSearcher.SearchAsync("depthcheck", 50, CancellationToken.None);
                Assert.Contains(shallowFile, deepResults);
                Assert.Contains(deepFile, deepResults);
            }
            finally
            {
                DeleteTempDir(tempRoot);
            }
        }

        [Fact]
        public void AppSettingsService_AiTimeout_ClampsAndDefaults()
        {
            WithTempDb(db =>
            {
                Assert.Equal(AppSettingsService.DefaultAiTimeoutSeconds, AppSettingsService.LoadAiTimeoutSeconds(db));
                Assert.Equal(AppSettingsService.MinAiTimeoutSeconds, AppSettingsService.ClampTimeout(3));
                Assert.Equal(AppSettingsService.MaxAiTimeoutSeconds, AppSettingsService.ClampTimeout(9999));

                AppSettingsService.SaveAiTimeoutSeconds(db, 5);
                Assert.Equal(AppSettingsService.MinAiTimeoutSeconds, AppSettingsService.LoadAiTimeoutSeconds(db));

                AppSettingsService.SaveAiTimeoutSeconds(db, 90);
                Assert.Equal(90, AppSettingsService.LoadAiTimeoutSeconds(db));

                db.SetSetting(AppSettingsService.AiTimeoutSecondsKey, "abc");
                Assert.Equal(AppSettingsService.DefaultAiTimeoutSeconds, AppSettingsService.LoadAiTimeoutSeconds(db));
            });
        }

        [Fact]
        public void AppSettingsService_IsExcludedByUser_MatchesPrefixCaseInsensitivelyWithBoundary()
        {
            var excluded = new[] { @"D:\Secret\", @"C:\Work\Tmp\" };

            Assert.True(AppSettingsService.IsExcludedByUser(@"D:\Secret", excluded));
            Assert.True(AppSettingsService.IsExcludedByUser(@"d:\secret\notes.txt", excluded));
            Assert.True(AppSettingsService.IsExcludedByUser(@"C:\Work\Tmp\sub\a.pdf", excluded));
            Assert.False(AppSettingsService.IsExcludedByUser(@"D:\Secrets\public.txt", excluded));
            Assert.False(AppSettingsService.IsExcludedByUser(@"D:\Public\notes.txt", excluded));
            Assert.False(AppSettingsService.IsExcludedByUser(@"D:\Secret\a.txt", Array.Empty<string>()));
        }

        [Fact]
        public async Task FolderScanFileSearcher_UpdatePreferences_IndexesExtraAndHidesExcluded()
        {
            string tempRoot = CreateTempDir();
            try
            {
                string baseDir = Path.Combine(tempRoot, "base");
                string extraDir = Path.Combine(tempRoot, "extra");
                string blockedDir = Path.Combine(baseDir, "blocked");
                Directory.CreateDirectory(baseDir);
                Directory.CreateDirectory(extraDir);
                Directory.CreateDirectory(blockedDir);

                string baseFile = Path.Combine(baseDir, "wave1keep.txt");
                string extraFile = Path.Combine(extraDir, "wave1extra.txt");
                string blockedFile = Path.Combine(blockedDir, "wave1hidden.txt");
                File.WriteAllText(baseFile, "keep");
                File.WriteAllText(extraFile, "extra");
                File.WriteAllText(blockedFile, "hidden");

                var searcher = new FolderScanFileSearcher(new[] { baseDir });
                searcher.UpdatePreferences(new[] { extraDir }, new[] { blockedDir });

                var (files, folders) = await searcher.SearchAsync("wave1", 50, CancellationToken.None);
                Assert.Contains(baseFile, files);
                Assert.Contains(extraFile, files);
                Assert.DoesNotContain(blockedFile, files);
                Assert.DoesNotContain(blockedDir, folders);
            }
            finally
            {
                DeleteTempDir(tempRoot);
            }
        }

        [Fact]
        public async Task FileSearchService_UpdateFolderPreferences_ForwardsToFallbackSearcher()
        {
            string tempRoot = CreateTempDir();
            try
            {
                string baseDir = Path.Combine(tempRoot, "base");
                string extraDir = Path.Combine(tempRoot, "extra");
                string excludedDir = Path.Combine(extraDir, "skip");
                Directory.CreateDirectory(baseDir);
                Directory.CreateDirectory(extraDir);
                Directory.CreateDirectory(excludedDir);

                string includedFile = Path.Combine(extraDir, "projnote.txt");
                string skippedFile = Path.Combine(excludedDir, "projnote_skip.txt");
                File.WriteAllText(includedFile, "ok");
                File.WriteAllText(skippedFile, "skip");

                var service = new FileSearchService(
                    new EverythingClient(isEverythingRunning: () => false),
                    new FolderScanFileSearcher(new[] { baseDir }));

                service.UpdateFolderPreferences(new[] { extraDir }, new[] { excludedDir });

                var result = await service.SearchAsync("projnote", CancellationToken.None);
                Assert.Equal(FileSearchSource.FolderScan, result.Source);
                Assert.Contains(includedFile, result.Files);
                Assert.DoesNotContain(skippedFile, result.Files);
            }
            finally
            {
                DeleteTempDir(tempRoot);
            }
        }

        [Fact]
        public void AiService_TimeoutSeconds_DefaultsTo180AndCanBeUpdated()
        {
            var service = new AiService("http://127.0.0.1:1");
            Assert.Equal(AppSettingsService.DefaultAiTimeoutSeconds, service.TimeoutSeconds);

            service.TimeoutSeconds = 45;
            Assert.Equal(45, service.TimeoutSeconds);
        }

        [Fact]
        public void MainViewModel_UpdateInstalledApps_SwapsSearchableAppsCleanly()
        {
            WithTempDb(db =>
            {
                var vm = new MainViewModel(db);
                vm.UpdateInstalledApps(new List<AppEntry>
                {
                    new AppEntry { Name = "ZebraLauncherTestApp", TargetPath = @"C:\Fake\zebra.exe", Kind = ResultKind.App }
                });

                vm.SearchText = "ZebraLauncherTestApp";
                Assert.Contains(vm.Results, r => r.Name == "ZebraLauncherTestApp");
            });
        }

        private static void WithTempDb(Action<AppDatabase> action)
        {
            string tempDir = CreateTempDir();
            try
            {
                string dbPath = Path.Combine(tempDir, "test.db");
                var db = new AppDatabase(dbPath);
                action(db);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                DeleteTempDir(tempDir);
            }
        }

        private static string CreateTempDir()
        {
            string path = Path.Combine(Path.GetTempPath(), "wspot_wave1_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void DeleteTempDir(string path)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
            }
            catch
            {
                // Ignore transient cleanup failures in test teardown.
            }
        }
    }
}
