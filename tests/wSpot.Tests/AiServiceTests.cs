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

        [Fact]
        public async Task QueryChatStreamingAsync_AutoMode_GeminiFirstChunkTimeout_FallsBackToOllamaAndUsesHeader()
        {
            static int FreePort()
            {
                var p = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                p.Start();
                int port = ((System.Net.IPEndPoint)p.LocalEndpoint).Port;
                p.Stop();
                return port;
            }

            int gemPort = FreePort();
            int ollamaPort = FreePort();
            string? capturedHeaderKey = null;
            string? capturedUrl = null;

            using var gemListener = new System.Net.HttpListener();
            gemListener.Prefixes.Add($"http://127.0.0.1:{gemPort}/");
            gemListener.Start();

            using var ollamaListener = new System.Net.HttpListener();
            ollamaListener.Prefixes.Add($"http://127.0.0.1:{ollamaPort}/");
            ollamaListener.Start();

            var gemTask = Task.Run(async () =>
            {
                var ctx = await gemListener.GetContextAsync();
                capturedHeaderKey = ctx.Request.Headers["x-goog-api-key"];
                capturedUrl = ctx.Request.RawUrl;
                // Stall past AutoGeminiFirstChunkTimeout without sending any bytes.
                await Task.Delay(1500);
                try { ctx.Response.Abort(); } catch { }
            });

            var ollamaTask = Task.Run(async () =>
            {
                // 1. First request is the live /api/tags reachability probe.
                var probeCtx = await ollamaListener.GetContextAsync();
                byte[] tagsBody = System.Text.Encoding.UTF8.GetBytes("{\"models\":[{\"name\":\"mock-backup:1b\"}]}");
                probeCtx.Response.ContentType = "application/json";
                await probeCtx.Response.OutputStream.WriteAsync(tagsBody);
                probeCtx.Response.Close();

                // 2. Second request is the /api/chat fallback after Gemini's first-chunk timeout.
                var ctx = await ollamaListener.GetContextAsync();
                ctx.Response.ContentType = "application/x-ndjson";
                byte[] body = System.Text.Encoding.UTF8.GetBytes("{\"message\":{\"content\":\"Backup reply\"},\"done\":true}\n");
                await ctx.Response.OutputStream.WriteAsync(body);
                ctx.Response.Close();
            });

            var service = new AiService($"http://127.0.0.1:{ollamaPort}", $"http://127.0.0.1:{gemPort}")
            {
                Provider = AiProvider.Auto,
                GeminiApiKey = "TEST_HEADER_KEY",
                OllamaModelName = "mock-backup:1b",
                AutoGeminiFirstChunkTimeout = TimeSpan.FromMilliseconds(250)
            };

            var (answer, provider) = await service.QueryChatStreamingAsync(
                "hello",
                null,
                _ => { },
                CancellationToken.None);

            await Task.WhenAll(ollamaTask, Task.WhenAny(gemTask, Task.Delay(2000)));

            Assert.Equal("TEST_HEADER_KEY", capturedHeaderKey);
            Assert.DoesNotContain("TEST_HEADER_KEY", capturedUrl ?? string.Empty);
            Assert.Equal("Backup reply", answer);
            Assert.Contains("Cloud Backup", provider);
        }

        [Fact]
        public async Task QueryChatStreamingAsync_AutoMode_WhenOllamaUnreachableRightNow_GivesGeminiFullTimeout()
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            int gemPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            using var gemListener = new System.Net.HttpListener();
            gemListener.Prefixes.Add($"http://127.0.0.1:{gemPort}/");
            gemListener.Start();

            var gemTask = Task.Run(async () =>
            {
                var ctx = await gemListener.GetContextAsync();
                // Wait longer than AutoGeminiFirstChunkTimeout (200 ms) to prove full timeout is used.
                await Task.Delay(600);
                ctx.Response.ContentType = "text/event-stream";
                byte[] sse = System.Text.Encoding.UTF8.GetBytes(
                    "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Slow Gemini OK\"}]}}]}\n\n");
                await ctx.Response.OutputStream.WriteAsync(sse);
                ctx.Response.Close();
            });

            // Even if Ollama was running at startup, port 1 is unreachable right now.
            var service = new AiService("http://127.0.0.1:1", $"http://127.0.0.1:{gemPort}")
            {
                Provider = AiProvider.Auto,
                GeminiApiKey = "TEST_FULL_TIMEOUT_KEY",
                AutoGeminiFirstChunkTimeout = TimeSpan.FromMilliseconds(200)
            };

            var (answer, provider) = await service.QueryChatStreamingAsync(
                "hi",
                null,
                _ => { },
                CancellationToken.None);

            await gemTask;

            Assert.Equal("Slow Gemini OK", answer);
            Assert.StartsWith("Gemini", provider);
            Assert.False(service.IsOllamaAvailable);
        }

        [Fact]
        public async Task QueryChatStreamingAsync_GeminiExplicit_TimeoutShowsTimedOut()
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            int gemPort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            using var gemListener = new System.Net.HttpListener();
            gemListener.Prefixes.Add($"http://127.0.0.1:{gemPort}/");
            gemListener.Start();

            var gemTask = Task.Run(async () =>
            {
                var ctx = await gemListener.GetContextAsync();
                await Task.Delay(1200);
                try { ctx.Response.Abort(); } catch { }
            });

            // Spin up a live Ollama /api/tags responder so Auto mode uses AutoGeminiFirstChunkTimeout,
            // then return 500 on /api/chat so Gemini's timeout message is surfaced cleanly.
            var oProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            oProbe.Start();
            int ollamaPort = ((System.Net.IPEndPoint)oProbe.LocalEndpoint).Port;
            oProbe.Stop();

            using var ollamaListener = new System.Net.HttpListener();
            ollamaListener.Prefixes.Add($"http://127.0.0.1:{ollamaPort}/");
            ollamaListener.Start();

            var ollamaTask = Task.Run(async () =>
            {
                var probeCtx = await ollamaListener.GetContextAsync();
                byte[] tagsBody = System.Text.Encoding.UTF8.GetBytes("{\"models\":[]}");
                probeCtx.Response.ContentType = "application/json";
                await probeCtx.Response.OutputStream.WriteAsync(tagsBody);
                probeCtx.Response.Close();

                var chatCtx = await ollamaListener.GetContextAsync();
                chatCtx.Response.StatusCode = 500;
                chatCtx.Response.Close();
            });

            var service = new AiService($"http://127.0.0.1:{ollamaPort}", $"http://127.0.0.1:{gemPort}")
            {
                Provider = AiProvider.Auto,
                GeminiApiKey = "TEST_TIMEOUT_KEY",
                AutoGeminiFirstChunkTimeout = TimeSpan.FromMilliseconds(200)
            };

            var (answer, provider) = await service.QueryChatStreamingAsync("hi", null, _ => { }, CancellationToken.None);
            await Task.WhenAll(ollamaTask, Task.WhenAny(gemTask, Task.Delay(1500)));

            Assert.Equal("Gemini", provider);
            Assert.Contains("timed out", answer, StringComparison.OrdinalIgnoreCase);
        }
    }
}
