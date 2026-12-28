using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class WindowsSearchClientTests
    {
        private sealed class FakeWindowsSearchClient : WindowsSearchClient
        {
            private readonly Func<string, int, WindowsSearchResult> _handler;
            public int CallCount { get; private set; }
            public int WarmUpCount { get; private set; }

            public FakeWindowsSearchClient(Func<string, int, WindowsSearchResult> handler)
            {
                _handler = handler;
            }

            public override void WarmUp() => WarmUpCount++;

            public override Task<WindowsSearchResult> SearchAsync(string query, int maxResults, CancellationToken cancellationToken)
            {
                CallCount++;
                return Task.FromResult(_handler(query, maxResults));
            }
        }

        [Fact]
        public void BuildTerms_SplitsTrimsAndCapsLengthAndCount()
        {
            Assert.Empty(WindowsSearchClient.BuildTerms("   "));

            string longTerm = new string('a', 100);
            var terms = WindowsSearchClient.BuildTerms($"  one   two {longTerm} t4 t5 t6 t7 t8 t9 t10 ");

            Assert.Equal(8, terms.Count);
            Assert.Equal("one", terms[0]);
            Assert.Equal("two", terms[1]);
            Assert.Equal(64, terms[2].Length);
        }

        [Fact]
        public void BuildSql_SimpleWordTerms_UsesScopeFileAndContains()
        {
            string folderSql = WindowsSearchClient.BuildSql(new[] { "screen", "shot" }, foldersOnly: true, maxResults: 50);
            Assert.Contains("SELECT TOP 50 System.ItemPathDisplay FROM SystemIndex", folderSql);
            Assert.Contains("SCOPE='file:'", folderSql);
            Assert.Contains("System.ItemType = 'Directory'", folderSql);
            Assert.Contains("CONTAINS(System.FileName, '\"screen*\" AND \"shot*\"')", folderSql);
            Assert.Contains("ORDER BY System.DateModified DESC", folderSql);

            string fileSql = WindowsSearchClient.BuildSql(new[] { "resume" }, foldersOnly: false, maxResults: 500);
            Assert.Contains("SELECT TOP 200 System.ItemPathDisplay FROM SystemIndex", fileSql);
            Assert.Contains("System.ItemType <> 'Directory'", fileSql);
            Assert.Contains("CONTAINS(System.FileName, '\"resume*\"')", fileSql);
        }

        [Fact]
        public void BuildSql_SpecialCharsAndForceLike_EscapesSafely()
        {
            string extSql = WindowsSearchClient.BuildSql(new[] { "resume", ".pdf" }, foldersOnly: false, maxResults: 20);
            Assert.Contains("CONTAINS(System.FileName, '\"resume*\"')", extSql);
            Assert.Contains("System.FileName LIKE '%.pdf%'", extSql);

            string escapedSql = WindowsSearchClient.BuildSql(new[] { "a'b%_[c]" }, foldersOnly: false, maxResults: 20);
            Assert.DoesNotContain("CONTAINS(", escapedSql);
            Assert.Contains("LIKE '%a''b[%][_][[]c]%'", escapedSql);

            string forcedLike = WindowsSearchClient.BuildSql(new[] { "load" }, foldersOnly: true, maxResults: 20, forceLike: true);
            Assert.DoesNotContain("CONTAINS(", forcedLike);
            Assert.Contains("System.FileName LIKE '%load%'", forcedLike);
        }

        [Fact]
        public void IsSimpleWordTerm_ValidatesAsciiAlnumOnly()
        {
            Assert.True(WindowsSearchClient.IsSimpleWordTerm("Downloads"));
            Assert.True(WindowsSearchClient.IsSimpleWordTerm("ml2026"));
            Assert.False(WindowsSearchClient.IsSimpleWordTerm(""));
            Assert.False(WindowsSearchClient.IsSimpleWordTerm(".pdf"));
            Assert.False(WindowsSearchClient.IsSimpleWordTerm("my_file"));
            Assert.False(WindowsSearchClient.IsSimpleWordTerm("a'b"));
        }

        [Fact]
        public void IsLocalFileSystemPath_FiltersNonFileUris()
        {
            Assert.True(WindowsSearchClient.IsLocalFileSystemPath(@"C:\Users\demo\file.txt"));
            Assert.True(WindowsSearchClient.IsLocalFileSystemPath(@"\\server\share\doc.pdf"));
            Assert.False(WindowsSearchClient.IsLocalFileSystemPath(@"mapi16://{S-1-5}/mail"));
            Assert.False(WindowsSearchClient.IsLocalFileSystemPath(@"iehistory://{S-1-5}/site"));
            Assert.False(WindowsSearchClient.IsLocalFileSystemPath(""));
        }

        [Fact]
        public async Task SearchAsync_EmptyQuery_ReturnsEmptyAvailableWithoutCom()
        {
            var client = new WindowsSearchClient();
            var result = await client.SearchAsync("   ", 20, CancellationToken.None);

            Assert.Equal(WindowsSearchStatus.Available, result.Status);
            Assert.Empty(result.FilePaths);
            Assert.Empty(result.FolderPaths);
        }

        [Fact]
        public async Task FileSearchService_UsesTier2WindowsSearch_FiltersNoiseAndUserExclusions()
        {
            var fakeEverything = new EverythingClient(isEverythingRunning: () => false);
            var fakeWs = new FakeWindowsSearchClient((_, _) => new WindowsSearchResult(
                WindowsSearchStatus.Available,
                new[]
                {
                    @"C:\Users\demo\Documents\report.pdf",
                    @"C:\Users\demo\AppData\Local\cache.json",
                    @"C:\Users\demo\Private\secret.txt"
                },
                new[]
                {
                    @"C:\Users\demo\Pictures\Screenshots",
                    @"C:\Users\TEMP.AG.001\Downloads",
                    @"C:\Users\demo\Private\Sub"
                },
                string.Empty,
                "d12-f34"));

            var service = new FileSearchService(fakeEverything, new FolderScanFileSearcher(Array.Empty<string>()), fakeWs);
            service.UpdateFolderPreferences(Array.Empty<string>(), new[] { @"C:\Users\demo\Private" });
            service.WarmUp();

            Assert.Equal(1, fakeWs.WarmUpCount);

            var result = await service.SearchAsync("report", CancellationToken.None);
            Assert.Equal(FileSearchSource.WindowsSearch, result.Source);
            Assert.Equal("WindowsSearch(d12-f34)", result.EngineName);
            Assert.DoesNotContain("es.exe", result.Note, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Windows Search", result.Note, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(new[] { @"C:\Users\demo\Documents\report.pdf" }, result.Files);
            Assert.Equal(new[] { @"C:\Users\demo\Pictures\Screenshots" }, result.Folders);
        }

        [Fact]
        public async Task FileSearchService_Tier2Unavailable_FallsBackToTier3AndBacksOff()
        {
            string tempRoot = CreateTempDir();
            try
            {
                string file = Path.Combine(tempRoot, "fallback_hit.txt");
                File.WriteAllText(file, "ok");

                var fakeEverything = new EverythingClient(isEverythingRunning: () => false);
                var fakeWs = new FakeWindowsSearchClient((_, _) =>
                    WindowsSearchResult.Failure(WindowsSearchStatus.Unavailable, "WSearch stopped"));

                var service = new FileSearchService(fakeEverything, new FolderScanFileSearcher(new[] { tempRoot }), fakeWs);

                var first = await service.SearchAsync("fallback_hit", CancellationToken.None);
                var second = await service.SearchAsync("fallback_hit", CancellationToken.None);

                Assert.Equal(FileSearchSource.FolderScan, first.Source);
                Assert.Contains(file, first.Files);
                Assert.Equal(FileSearchSource.FolderScan, second.Source);
                Assert.Equal(1, fakeWs.CallCount); // backoff prevented re-probing on next keystroke
            }
            finally
            {
                DeleteTempDir(tempRoot);
            }
        }

        [Fact]
        public async Task FileSearchService_Tier2MergesExtraFoldersWithoutDuplicates()
        {
            string tempRoot = CreateTempDir();
            try
            {
                string extraDir = Path.Combine(tempRoot, "extra");
                string blockedDir = Path.Combine(extraDir, "blocked");
                Directory.CreateDirectory(extraDir);
                Directory.CreateDirectory(blockedDir);

                string sharedFile = Path.Combine(extraDir, "mergetest_one.txt");
                string extraOnlyFile = Path.Combine(extraDir, "mergetest_two.txt");
                string blockedFile = Path.Combine(blockedDir, "mergetest_hidden.txt");
                File.WriteAllText(sharedFile, "1");
                File.WriteAllText(extraOnlyFile, "2");
                File.WriteAllText(blockedFile, "3");

                var fakeEverything = new EverythingClient(isEverythingRunning: () => false);
                var fakeWs = new FakeWindowsSearchClient((_, _) => new WindowsSearchResult(
                    WindowsSearchStatus.Available,
                    new[] { sharedFile },
                    Array.Empty<string>(),
                    string.Empty,
                    "d5-f9"));

                var service = new FileSearchService(fakeEverything, new FolderScanFileSearcher(Array.Empty<string>()), fakeWs);
                service.UpdateFolderPreferences(new[] { extraDir }, new[] { blockedDir });

                var result = await service.SearchAsync("mergetest", CancellationToken.None);

                Assert.Equal(FileSearchSource.WindowsSearch, result.Source);
                Assert.Equal(1, result.Files.Count(p => string.Equals(p, sharedFile, StringComparison.OrdinalIgnoreCase)));
                Assert.Contains(extraOnlyFile, result.Files);
                Assert.DoesNotContain(blockedFile, result.Files);
            }
            finally
            {
                DeleteTempDir(tempRoot);
            }
        }

        private static string CreateTempDir()
        {
            string path = Path.Combine(Path.GetTempPath(), "wspot_wave2_" + Guid.NewGuid().ToString("N"));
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
                // Ignore transient cleanup failures.
            }
        }
    }
}
