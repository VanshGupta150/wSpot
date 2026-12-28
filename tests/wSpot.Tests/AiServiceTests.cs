using System;
using System.Collections.Generic;
using wSpot.Models;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class AiServiceTests
    {
        [Fact]
        public async Task WarmUpAsync_WhenServerUnreachable_SetsIsOllamaAvailableFalse()
        {
            var service = new AiService("http://127.0.0.1:1");
            await service.WarmUpAsync();

            Assert.False(service.IsOllamaAvailable);
        }

        [Fact]
        public async Task WarmUpAsync_WhenMockOllamaResponds_ParsesModelsAndMarksAvailable()
        {
            // Find a free loopback port so this test is 100% deterministic in CI without Ollama installed.
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            string prefix = $"http://127.0.0.1:{port}/";
            using var listener = new System.Net.HttpListener();
            listener.Prefixes.Add(prefix);
            listener.Start();

            var serverTask = Task.Run(async () =>
            {
                var ctx = await listener.GetContextAsync();
                byte[] body = System.Text.Encoding.UTF8.GetBytes("{\"models\":[{\"name\":\"mock-model:7b\"}]}");
                ctx.Response.ContentType = "application/json";
                ctx.Response.ContentLength64 = body.Length;
                await ctx.Response.OutputStream.WriteAsync(body);
                ctx.Response.Close();
            });

            var service = new AiService($"http://127.0.0.1:{port}");
            await service.WarmUpAsync();
            await serverTask;

            Assert.True(service.IsOllamaAvailable);
            Assert.Contains("mock-model:7b", service.AvailableOllamaModels);
            Assert.Equal("mock-model:7b", service.OllamaModelName);
        }

        [Fact]
        public void CreateAiEntry_DefaultPrompt_CreatesExpectedEntry()
        {
            var service = new AiService();
            var entry = service.CreateAiEntry("what is oop");

            Assert.Equal(ResultKind.AiResponse, entry.Kind);
            Assert.Contains("what is oop", entry.Name);
            Assert.Contains("https://www.google.com/search?q=what%20is%20oop", entry.TargetPath);
            Assert.False(entry.TrackUsage);
        }

        [Fact]
        public void CreateAiEntry_WithAnswer_SetsNameAndCopiesSubtitle()
        {
            var service = new AiService();
            var entry = service.CreateAiEntry("what is oop", answer: "OOP is object oriented programming.");

            Assert.Equal("OOP is object oriented programming.", entry.Name);
            Assert.Contains("Copied to clipboard", entry.Description);
            Assert.Equal(ResultKind.AiResponse, entry.Kind);
        }

        [Fact]
        public void Rank_ExplicitAiQuery_PutsAiAtTop()
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = "Notepad", TargetPath = "notepad.exe" }
            };

            var aiService = new AiService();
            var aiEntry = aiService.CreateAiEntry("what is oop");

            var results = ResultRanker.Rank(
                "? what is oop",
                apps,
                new List<AppEntry>(),
                new List<AppEntry>(),
                false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow,
                aiEntry);

            Assert.NotEmpty(results);
            Assert.Equal(ResultKind.AiResponse, results[0].Entry.Kind);
            Assert.Equal(ResultKind.WebSearch, results[^1].Entry.Kind);
        }

        [Fact]
        public void Rank_NormalQueryWithAi_AppendsAiAboveWebSearch()
        {
            var apps = new List<AppEntry>
            {
                new AppEntry { Name = "Notepad", TargetPath = "notepad.exe" }
            };

            var aiService = new AiService();
            var aiEntry = aiService.CreateAiEntry("notepad");

            var results = ResultRanker.Rank(
                "note",
                apps,
                new List<AppEntry>(),
                new List<AppEntry>(),
                false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow,
                aiEntry);

            Assert.True(results.Count >= 3);
            Assert.Equal(ResultKind.AiResponse, results[^2].Entry.Kind);
            Assert.Equal(ResultKind.WebSearch, results[^1].Entry.Kind);
        }

        [Fact]
        public void CreateAiEntry_MultiTurnChat_IncludesTurnCount()
        {
            var service = new AiService();
            var entry = service.CreateAiEntry("explain more", turnCount: 2);

            Assert.Contains("Turn 3", entry.Description);
            Assert.Contains("Continue Chat", entry.Name);
        }

        [Fact]
        public void ActiveProviderDescription_ReflectsSelectedProvider()
        {
            var service = new AiService { Provider = AiProvider.Gemini, GeminiModelName = AiService.FallbackGeminiModel };
            Assert.Contains("Gemini", service.ActiveProviderDescription);
            Assert.Contains(AiService.FallbackGeminiModel, service.ActiveProviderDescription);

            service.Provider = AiProvider.Ollama;
            Assert.Contains("Ollama", service.ActiveProviderDescription);
        }

        [Fact]
        public void GeminiModelCatalog_ContainsOnlyLiveModels_NoRetired15Models()
        {
            var service = new AiService();
            Assert.NotEmpty(AiService.GeminiModelCatalog);
            Assert.DoesNotContain(service.AvailableGeminiModels, m => m.Contains("1.5", StringComparison.Ordinal));
            Assert.DoesNotContain(service.AvailableGeminiModels, m => m.Contains("2.0", StringComparison.Ordinal));
            Assert.Contains(AiService.DefaultGeminiModel, service.AvailableGeminiModels);
            Assert.Contains(AiService.FallbackGeminiModel, service.AvailableGeminiModels);
        }

        [Fact]
        public async Task QueryChatAsync_WhenOllamaExplicitlySelected_UsesOllamaProviderBadge()
        {
            var service = new AiService("http://127.0.0.1:1")
            {
                Provider = AiProvider.Ollama,
                OllamaModelName = "qwen2.5:7b",
                GeminiApiKey = "AIzaSyFakeKey123"
            };

            var (answer, providerUsed) = await service.QueryChatAsync("ping", null, CancellationToken.None);

            Assert.StartsWith("Ollama", providerUsed);
            Assert.DoesNotContain("Gemini", providerUsed);
        }

        [Fact]
        public async Task QueryChatAsync_WhenGeminiExplicitlySelected_UsesGeminiProviderBadge()
        {
            var service = new AiService
            {
                Provider = AiProvider.Gemini,
                GeminiModelName = "gemini-3.8-flash",
                GeminiApiKey = null
            };

            var (answer, providerUsed) = await service.QueryChatAsync("ping", null, CancellationToken.None);

            Assert.Contains("Gemini", providerUsed);
            Assert.Contains("API key is not configured", answer);
        }

        [Fact]
        public async Task QueryChatStreamingAsync_OllamaNdjson_StreamsDeltasAndJoinsAnswer()
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            using var listener = new System.Net.HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();

            var serverTask = Task.Run(async () =>
            {
                var ctx = await listener.GetContextAsync();
                ctx.Response.ContentType = "application/x-ndjson";
                ctx.Response.SendChunked = true;

                string[] chunks =
                {
                    "{\"message\":{\"content\":\"Hello \"},\"done\":false}\n",
                    "{\"message\":{\"content\":\"from \"},\"done\":false}\n",
                    "{\"message\":{\"content\":\"stream!\"},\"done\":true}\n"
                };

                foreach (string chunk in chunks)
                {
                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes(chunk);
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    await ctx.Response.OutputStream.FlushAsync();
                }

                ctx.Response.Close();
            });

            var service = new AiService($"http://127.0.0.1:{port}")
            {
                Provider = AiProvider.Ollama,
                OllamaModelName = "mock-stream:1b"
            };

            var deltas = new List<string>();
            string? resolvedModel = null;
            var (answer, provider) = await service.QueryChatStreamingAsync(
                "say hi",
                null,
                delta => deltas.Add(delta),
                CancellationToken.None,
                onProviderResolved: label => resolvedModel = label);

            await serverTask;

            Assert.Equal(new[] { "Hello ", "from ", "stream!" }, deltas);
            Assert.Equal("Hello from stream!", answer);
            Assert.StartsWith("Ollama", provider);
            Assert.Equal("Ollama (mock-stream:1b)", resolvedModel);
            Assert.True(service.IsOllamaAvailable);
        }
    }
}
