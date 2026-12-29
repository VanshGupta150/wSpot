using System;
using System.IO;
using System.Linq;
using wSpot.Services;
using wSpot.ViewModels;
using Xunit;

namespace wSpot.Tests
{
    public class AiChatViewModelTests
    {
        private (AppDatabase Database, string TempPath) CreateIsolatedDb()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"wspot_test_{Guid.NewGuid():N}.db");
            var db = new AppDatabase(tempFile);
            return (db, tempFile);
        }

        [Fact]
        public void InitialState_PopulatesModelChoices()
        {
            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                var aiService = new AiService();
                var vm = new AiChatViewModel(aiService, db);

                Assert.NotEmpty(vm.ModelChoices);
                Assert.Contains(vm.ModelChoices, m => m.Contains("Gemini 3.8 Flash"));
                Assert.DoesNotContain(vm.ModelChoices, m => m.Contains("1.5"));
                Assert.Contains(vm.ModelChoices, m => m.Contains("Auto"));
                Assert.False(string.IsNullOrWhiteSpace(vm.SelectedModelChoice));
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        [Fact]
        public void ClearChat_RemovesAllMessages()
        {
            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                var aiService = new AiService();
                var vm = new AiChatViewModel(aiService, db);

                vm.Messages.Add(new AiChatMessageItem { Content = "Test", Role = "user" });
                Assert.Single(vm.Messages);

                vm.ClearChat();
                Assert.Empty(vm.Messages);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        [Fact]
        public void SaveApiKey_And_RemoveApiKey_UpdatesServiceAndDatabase()
        {
            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                var aiService = new AiService();
                var vm = new AiChatViewModel(aiService, db);

                vm.ApiKeyInput = "AIzaSyTestKey_9876543210";
                vm.SaveApiKey();

                Assert.Equal("AIzaSyTestKey_9876543210", aiService.GeminiApiKey);
                Assert.Equal("AIzaSyTestKey_9876543210", db.GetSetting("gemini_api_key"));
                Assert.True(vm.IsApiKeyConfigured);
                Assert.Contains("AIzaSy", vm.MaskedApiKey);
                Assert.Contains("••••••••", vm.MaskedApiKey);
                Assert.False(vm.IsApiKeyPanelVisible);

                // Remove key
                vm.RemoveApiKey();
                Assert.Null(aiService.GeminiApiKey);
                Assert.Null(db.GetSetting("gemini_api_key"));
                Assert.False(vm.IsApiKeyConfigured);
                Assert.Equal("Not configured", vm.MaskedApiKey);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        [Fact]
        public void ModelSwitching_UpdatesProviderAndModelName()
        {
            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                var aiService = new AiService();
                var vm = new AiChatViewModel(aiService, db);

                var gemini2Choice = vm.ModelChoices.FirstOrDefault(c => c.Contains("Gemini 2.0 Flash") || c.Contains("Gemini 3.8 Flash"));
                if (gemini2Choice != null)
                {
                    vm.SelectedModelChoice = gemini2Choice;
                    Assert.Equal(AiProvider.Gemini, aiService.Provider);
                    Assert.True(aiService.GeminiModelName == "gemini-3.8-flash" || aiService.GeminiModelName == "gemini-2.0-flash");
                }
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        [Fact]
        public void ModelSwitching_OllamaChoice_UpdatesProviderAndDatabase()
        {
            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                var aiService = new AiService();
                var vm = new AiChatViewModel(aiService, db);

                var ollamaChoice = vm.ModelChoices.FirstOrDefault(c => c.StartsWith("Ollama", StringComparison.OrdinalIgnoreCase));
                Assert.NotNull(ollamaChoice);

                vm.SelectedModelChoice = ollamaChoice!;
                Assert.Equal(AiProvider.Ollama, aiService.Provider);
                Assert.Equal("Ollama", db.GetSetting("ai_provider"));
                Assert.Equal(aiService.OllamaModelName, db.GetSetting("ollama_model"));
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }
        [Fact]
        public void ExtractTargetName_IdentifiesFileAndFolderKeywords()
        {
            Assert.Equal("db_project", AiChatViewModel.ExtractTargetName("in which directory my db_project folder is"));
            Assert.Equal("resume.pdf", AiChatViewModel.ExtractTargetName("where is my resume.pdf"));
            Assert.Equal("my_secret_folder", AiChatViewModel.ExtractTargetName("find folder \"my_secret_folder\""));
            Assert.Equal("report.docx", AiChatViewModel.ExtractTargetName("where is 'report.docx'"));
            Assert.Equal("ML", AiChatViewModel.ExtractTargetName("ML is the folder in my Pc which is under sem5 folder"));
        }

        [Fact]
        public void ExtractTargetAndParentHint_AndScoreLocalCard_PrioritizeExactAndHintMatches()
        {
            var (target, hint) = AiChatViewModel.ExtractTargetAndParentHint("ML is the folder in my Pc which is under sem5 folder");
            Assert.Equal("ML", target);
            Assert.Equal("sem5", hint);

            var (target2, hint2) = AiChatViewModel.ExtractTargetAndParentHint("what is the ml folder in sem 5");
            Assert.Equal("ml", target2);
            Assert.Equal("sem 5", hint2);

            var (target3, hint3) = AiChatViewModel.ExtractTargetAndParentHint("in which directory my db_project folder is");
            Assert.Equal("db_project", target3);
            Assert.Equal("", hint3);

            var mlExact = new LocalItemCard { Name = "ML", FullPath = @"D:\Sem 5\ML", IsFolder = true };
            var mlProject = new LocalItemCard { Name = "ML Project", FullPath = @"D:\Projects\ML Project", IsFolder = true };
            var fxml = new LocalItemCard { Name = "fxml", FullPath = @"D:\Projects\JAVA\ClassSync\target\classes\fxml", IsFolder = true };

            int sExact = AiChatViewModel.ScoreLocalCard(mlExact, target, hint);
            int sProject = AiChatViewModel.ScoreLocalCard(mlProject, target, hint);
            int sFxml = AiChatViewModel.ScoreLocalCard(fxml, target, hint);

            Assert.True(sExact > sProject);
            Assert.True(sProject > sFxml);
            Assert.True(sFxml < 60);

            // Weak mid-word/extension matches under Sem 5 (e.g. App.xaml containing "ml")
            // must NOT receive the +500 parent-folder boost.
            var appXaml = new LocalItemCard { Name = "App.xaml", FullPath = @"D:\Sem 5\SE\Project - Github\wSpot\App.xaml", IsFolder = false };
            int sAppXaml = AiChatViewModel.ScoreLocalCard(appXaml, "ML", "sem 5");
            Assert.True(sAppXaml < 60, $"Expected App.xaml score < 60, got {sAppXaml}");
        }

        [Fact]
        public async Task StartNewOrContinueChatAsync_WhenLocalFolderFound_ExcludesAppXamlUnderSem5()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"wspot_ai_xaml_{Guid.NewGuid():N}");
            string semDir = Path.Combine(tempRoot, "Sem 5");
            string mlDir = Path.Combine(semDir, "ML");
            string projDir = Path.Combine(semDir, "SE", "wSpot");
            Directory.CreateDirectory(mlDir);
            Directory.CreateDirectory(projDir);
            File.WriteAllText(Path.Combine(projDir, "App.xaml"), "<Application />");

            var (db, tempDb) = CreateIsolatedDb();
            try
            {
                var aiService = new AiService("http://127.0.0.1:1") { Provider = AiProvider.Ollama, GeminiApiKey = null };
                var fileSearch = new FileSearchService(
                    new EverythingClient(isEverythingRunning: () => false),
                    new FolderScanFileSearcher(new[] { tempRoot }));
                var vm = new AiChatViewModel(aiService, db, fileSearch, autoWarmUp: false);

                await vm.StartNewOrContinueChatAsync("what is the ml folder in sem 5");

                var botMsg = vm.Messages.Last();
                Assert.Contains(botMsg.AttachedItems, c => string.Equals(c.FullPath, mlDir, StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(botMsg.AttachedItems, c => c.Name.Equals("App.xaml", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
                try { if (File.Exists(tempDb)) File.Delete(tempDb); } catch { }
            }
        }

        [Fact]
        public async Task StartNewOrContinueChatAsync_WhenLocalFolderFound_AnswersInstantlyWithoutCallingAi()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"wspot_ai_local_{Guid.NewGuid():N}");
            string semDir = Path.Combine(tempRoot, "Sem 5");
            string mlDir = Path.Combine(semDir, "ML");
            Directory.CreateDirectory(mlDir);
            var (db, tempDb) = CreateIsolatedDb();
            try
            {
                // Unreachable AI endpoint proves we never wait on Gemini/Ollama when local lookup answers directly.
                var aiService = new AiService("http://127.0.0.1:1") { Provider = AiProvider.Ollama, GeminiApiKey = null };
                var fileSearch = new FileSearchService(
                    new EverythingClient(isEverythingRunning: () => false),
                    new FolderScanFileSearcher(new[] { tempRoot }));
                var vm = new AiChatViewModel(aiService, db, fileSearch);

                await vm.StartNewOrContinueChatAsync("what is the ml folder in sem 5");

                var botMsg = vm.Messages.Last();
                Assert.False(botMsg.IsThinking);
                Assert.Equal("wSpot Indexer", botMsg.ModelBadge);
                Assert.Contains(botMsg.AttachedItems, c => string.Equals(c.FullPath, mlDir, StringComparison.OrdinalIgnoreCase));
                Assert.Contains(mlDir, botMsg.Content, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Thinking", botMsg.Content);
                Assert.Contains("wSpot Indexer", vm.StatusText);
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
                try { if (File.Exists(tempDb)) File.Delete(tempDb); } catch { }
            }
        }

        [Fact]
        public void MarkdownViewer_RendersHeadingsListsAndFormatting()
        {
            var thread = new System.Threading.Thread(() =>
            {
                var panel = new System.Windows.Controls.StackPanel();
                string md = "### Title\n1. **Item 1**: First\n- Bullet item\n```\ncode here\n```";
                wSpot.Helpers.MarkdownViewer.Render(panel, md);

                Assert.True(panel.Children.Count >= 4);
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            thread.Join();
        }

        [Fact]
        public void InlineAi_CycleProvider_CyclesAutoGeminiOllamaAndPersists()
        {
            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                var aiService = new AiService { Provider = AiProvider.Auto };
                var vm = new AiChatViewModel(aiService, db, autoWarmUp: false);

                Assert.Equal("Auto", vm.ProviderBadgeLabel);

                vm.CycleProvider();
                Assert.Equal(AiProvider.Gemini, aiService.Provider);
                Assert.Equal("Gemini", vm.ProviderBadgeLabel);
                Assert.Equal("Gemini", db.GetSetting("ai_provider"));

                vm.CycleProvider();
                Assert.Equal(AiProvider.Ollama, aiService.Provider);
                Assert.Equal("Ollama", vm.ProviderBadgeLabel);
                Assert.Equal("Ollama", db.GetSetting("ai_provider"));

                vm.CycleProvider();
                Assert.Equal(AiProvider.Auto, aiService.Provider);
                Assert.Equal("Auto", vm.ProviderBadgeLabel);
                Assert.Equal("Auto", db.GetSetting("ai_provider"));
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        [Fact]
        public void ResultRanker_AiMode_OmitsWebSearchRow()
        {
            var aiService = new AiService();
            var aiEntry = aiService.CreateAiEntry("what is recursion");
            var results = ResultRanker.Rank(
                "what is recursion",
                Array.Empty<wSpot.Models.AppEntry>(),
                Array.Empty<wSpot.Models.AppEntry>(),
                Array.Empty<wSpot.Models.AppEntry>(),
                false,
                new System.Collections.Generic.Dictionary<string, wSpot.Models.UsageRecord>(),
                DateTime.UtcNow,
                aiEntry,
                QueryMode.Ai);

            Assert.DoesNotContain(results, r => r.Entry.Kind == wSpot.Models.ResultKind.WebSearch);
        }

        [Fact]
        public void IsLocalLocationQuery_DoesNotOverTriggerOnGeneralQuestions()
        {
            Assert.False(AiChatViewModel.IsLocalLocationQuery("how do I open a port in the firewall"));
            Assert.False(AiChatViewModel.IsLocalLocationQuery("how to open a file in python"));
            Assert.False(AiChatViewModel.IsLocalLocationQuery("what is a folder in git"));
            Assert.False(AiChatViewModel.IsLocalLocationQuery("find out why my code crashes"));

            Assert.True(AiChatViewModel.IsLocalLocationQuery("where is my ML folder"));
            Assert.True(AiChatViewModel.IsLocalLocationQuery("where's my friend's photos folder"));
            Assert.True(AiChatViewModel.IsLocalLocationQuery("find my resume"));
            Assert.True(AiChatViewModel.IsLocalLocationQuery("locate db_project"));
        }

        [Fact]
        public void ExtractTargetAndParentHint_IgnoresApostrophesInsideWords()
        {
            var (target, _) = AiChatViewModel.ExtractTargetAndParentHint("where's my friend's photos folder");
            Assert.DoesNotContain("s my friend", target, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("photos", target, StringComparison.OrdinalIgnoreCase);

            var (quotedTarget, _) = AiChatViewModel.ExtractTargetAndParentHint("find folder 'my secret folder'");
            Assert.Equal("my secret folder", quotedTarget);
        }

        [Fact]
        public void AppDatabase_EncryptsApiKeyWithDpapi_MigratesPlaintext_AndPurgesLeakedUsageRows()
        {
            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                const string secret = "AIzaSySecretKey_ShouldBeEncrypted_123";
                db.SetSetting("gemini_api_key", secret);

                // Reading via AppDatabase returns decrypted plaintext.
                Assert.Equal(secret, db.GetSetting("gemini_api_key"));

                // Raw SQLite row on disk MUST start with dpapi: and MUST NOT contain plaintext.
                using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={tempPath}"))
                {
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT value FROM settings WHERE key = 'gemini_api_key';";
                    string raw = (string)cmd.ExecuteScalar()!;
                    Assert.StartsWith(SecretProtector.Prefix, raw);
                    Assert.DoesNotContain(secret, raw);

                    // Seed a legacy plaintext key + leaked usage_stats row + retired model.
                    using var seed = conn.CreateCommand();
                    seed.CommandText =
                        """
                        UPDATE settings SET value = 'LEGACY_PLAIN_KEY' WHERE key = 'gemini_api_key';
                        INSERT INTO settings (key, value) VALUES ('gemini_model', 'gemini-1.5-flash')
                            ON CONFLICT(key) DO UPDATE SET value = 'gemini-1.5-flash';
                        INSERT INTO usage_stats (usage_key, kind, name, target_path, launch_count, score, score_updated_utc, last_launched_utc)
                            VALUES ('command|save gemini api key: "leaked"', 3, 'Save Gemini API Key: "LEAKED"', '', 1, 1.0, '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                        """;
                    seed.ExecuteNonQuery();
                }

                // Re-opening AppDatabase migrates plaintext key, migrates retired model, and purges leaked usage row.
                var reopened = new AppDatabase(tempPath);
                Assert.Equal("LEGACY_PLAIN_KEY", reopened.GetSetting("gemini_api_key"));
                Assert.Equal(AiService.DefaultGeminiModel, reopened.GetSetting("gemini_model"));
                Assert.Empty(reopened.GetAllUsage());

                using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={tempPath}"))
                {
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT value FROM settings WHERE key = 'gemini_api_key';";
                    string rawAfter = (string)cmd.ExecuteScalar()!;
                    Assert.StartsWith(SecretProtector.Prefix, rawAfter);
                    Assert.DoesNotContain("LEGACY_PLAIN_KEY", rawAfter);
                }
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        [Fact]
        public void MainViewModel_AiKeyCommand_DoesNotTrackUsageAndMasksKey()
        {
            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                using var vm = new MainViewModel(db);
                const string fakeKey = "AIzaSyVeryLongSecretTestKey999";
                vm.SearchText = $"ai-key {fakeKey}";

                Assert.NotEmpty(vm.Results);
                var row = vm.Results[0];
                Assert.False(row.Entry.TrackUsage);
                Assert.DoesNotContain(fakeKey, row.Name);
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        [Fact]
        public async Task StartNewOrContinueChatAsync_FollowUpToGemini_RedactsIndexerPathsFromHistory()
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            int gemPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            string? capturedBody = null;
            using var gemListener = new System.Net.HttpListener();
            gemListener.Prefixes.Add($"http://127.0.0.1:{gemPort}/");
            gemListener.Start();

            var gemTask = Task.Run(async () =>
            {
                var ctx = await gemListener.GetContextAsync();
                using (var reader = new StreamReader(ctx.Request.InputStream, System.Text.Encoding.UTF8))
                    capturedBody = await reader.ReadToEndAsync();

                ctx.Response.ContentType = "text/event-stream";
                byte[] sse = System.Text.Encoding.UTF8.GetBytes(
                    "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Got it!\"}]}}]}\n\n");
                await ctx.Response.OutputStream.WriteAsync(sse);
                ctx.Response.Close();
            });

            var (db, tempPath) = CreateIsolatedDb();
            try
            {
                var aiService = new AiService("http://127.0.0.1:1", $"http://127.0.0.1:{gemPort}")
                {
                    Provider = AiProvider.Gemini,
                    GeminiApiKey = "TEST_KEY_NO_PATHS"
                };
                var vm = new AiChatViewModel(aiService, db, autoWarmUp: false);

                // Seed a previous instant indexer turn containing private local file paths & folder listing.
                vm.Messages.Add(new AiChatMessageItem { Role = "user", Content = "where is my secrets folder" });
                vm.Messages.Add(new AiChatMessageItem
                {
                    Role = "assistant",
                    ModelBadge = "wSpot Indexer",
                    Content = "Found **`D:\\Private\\Secrets`** (1 item):\n\n- `passwords.txt`"
                });

                // Follow-up request goes to cloud Gemini: must redact the indexer reply!
                await vm.StartNewOrContinueChatAsync("thanks, summarize what I should do next");
                await gemTask;

                Assert.NotNull(capturedBody);
                Assert.Contains("[local file results]", capturedBody);
                Assert.DoesNotContain(@"Private", capturedBody, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("passwords.txt", capturedBody, StringComparison.OrdinalIgnoreCase);

                // Confirm local Ollama history still keeps full indexer details.
                var localHistory = AiChatViewModel.BuildHistoryForRequest(
                    vm.Messages, vm.Messages[^2], vm.Messages[^1], isCloudRequest: false);
                Assert.Contains(localHistory, m => m.Content.Contains("passwords.txt"));
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }
    }
}
