using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class FileSearchFallbackTests
    {
        private static string CreateTempRoot()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"wspot_fallback_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public async Task FileSearchService_WithoutEverything_FallsBackToFolderScanWithFriendlyNote()
        {
            string tempRoot = CreateTempRoot();
            try
            {
                string picturesDir = Path.Combine(tempRoot, "Pictures");
                string musicDir = Path.Combine(tempRoot, "Music");
                string videoDir = Path.Combine(tempRoot, "Videos");
                string hiddenDotDir = Path.Combine(picturesDir, ".vscode");
                Directory.CreateDirectory(Path.Combine(picturesDir, "Vacation2026"));
                Directory.CreateDirectory(musicDir);
                Directory.CreateDirectory(videoDir);
                Directory.CreateDirectory(hiddenDotDir);

                File.WriteAllText(Path.Combine(picturesDir, "trip_photo.jpg"), "img");
                File.WriteAllText(Path.Combine(musicDir, "trip_song.mp3"), "audio");
                File.WriteAllText(Path.Combine(videoDir, "trip_clip.mp4"), "vid");
                File.WriteAllText(Path.Combine(hiddenDotDir, "trip_internal.json"), "{}");

                var fakeEverything = new EverythingClient(isEverythingRunning: () => false);
                var fallback = new FolderScanFileSearcher(new[] { picturesDir, musicDir, videoDir });
                var service = new FileSearchService(fakeEverything, fallback);

                service.WarmUp();
                FileSearchResult result = await service.SearchAsync("trip", CancellationToken.None);

                Assert.Equal(FileSearchSource.FolderScan, result.Source);
                Assert.Equal("FolderScan", result.EngineName);
                Assert.DoesNotContain("es.exe", result.Note, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Everything", result.Note, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(result.Files, p => p.EndsWith("trip_photo.jpg", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(result.Files, p => p.EndsWith("trip_song.mp3", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(result.Files, p => p.EndsWith("trip_clip.mp4", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(result.Files, p => p.Contains(".vscode", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task FolderScanFileSearcher_ReturnsMoreThan25MatchingFolders()
        {
            string tempRoot = CreateTempRoot();
            try
            {
                for (int i = 0; i < 40; i++)
                    Directory.CreateDirectory(Path.Combine(tempRoot, $"ProjectAlpha_{i:D2}"));

                var searcher = new FolderScanFileSearcher(new[] { tempRoot });
                var (_, folders) = await searcher.SearchAsync("ProjectAlpha", 100, CancellationToken.None);

                Assert.Equal(40, folders.Count);
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void EverythingPromptPolicy_RespectsFirstRunSnoozeAndDismissRules()
        {
            DateTime now = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc);

            // Never prompt when Everything is already running.
            Assert.False(EverythingPromptPolicy.ShouldShowPrompt(true, null, null, now));

            // First run without Everything -> show.
            Assert.True(EverythingPromptPolicy.ShouldShowPrompt(false, null, null, now));

            // Permanently dismissed -> never show.
            Assert.False(EverythingPromptPolicy.ShouldShowPrompt(false, EverythingPromptPolicy.StateDismissed, null, now.AddYears(1)));

            // Snoozed for 7 days -> hidden before 7 days, shown at/after 7 days.
            string dbPath = Path.Combine(Path.GetTempPath(), $"wspot_prompt_{Guid.NewGuid():N}.db");
            try
            {
                var db = new AppDatabase(dbPath);
                EverythingPromptPolicy.RecordSnooze(db, now);

                string? state = db.GetSetting(EverythingPromptPolicy.StateSettingKey);
                string? remind = db.GetSetting(EverythingPromptPolicy.RemindAtSettingKey);

                Assert.False(EverythingPromptPolicy.ShouldShowPrompt(false, state, remind, now.AddDays(6.9)));
                Assert.True(EverythingPromptPolicy.ShouldShowPrompt(false, state, remind, now.AddDays(7)));

                // Dismiss clears remind timestamp and silences permanently.
                EverythingPromptPolicy.RecordDismissed(db);
                state = db.GetSetting(EverythingPromptPolicy.StateSettingKey);
                remind = db.GetSetting(EverythingPromptPolicy.RemindAtSettingKey);

                Assert.Equal(EverythingPromptPolicy.StateDismissed, state);
                Assert.Null(remind);
                Assert.False(EverythingPromptPolicy.ShouldShowPrompt(false, state, remind, now.AddDays(30)));
            }
            finally
            {
                try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
            }

            // Corrupted snooze timestamp -> show gracefully instead of silencing forever.
            Assert.True(EverythingPromptPolicy.ShouldShowPrompt(false, EverythingPromptPolicy.StateSnoozed, "not-a-date", now));
        }
    }
}
