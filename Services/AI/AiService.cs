using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using wSpot.Models;

namespace wSpot.Services
{
    public enum AiProvider
    {
        Auto,    // Gemini first (if key exists), Ollama as local backup
        Gemini,  // Gemini cloud
        Ollama   // Local Ollama
    }

    public record ChatMessage(string Role, string Content);

    public sealed record GeminiModelOption(string Id, string DisplayName, string Description);

    public class AiService
    {
        public const string DefaultGeminiModel = "gemini-3.8-flash";
        public const string FallbackGeminiModel = "gemini-3.5-flash-lite";
        public const int AutoGeminiFirstChunkTimeoutSeconds = 30;
        private const string DefaultGeminiBaseUrl = "https://generativelanguage.googleapis.com";

        /// <summary>Single source of truth for supported Gemini cloud models across all menus and fallbacks.</summary>
        public static readonly IReadOnlyList<GeminiModelOption> GeminiModelCatalog = new[]
        {
            new GeminiModelOption("gemini-3.8-flash", "Gemini 3.8 Flash", "Current flagship fast model from Google"),
            new GeminiModelOption("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite", "Ultra-fast lightweight fallback model")
        };

        private static readonly HttpClient HttpClient = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        private const string DefaultOllamaBaseUrl = "http://127.0.0.1:11434";
        private readonly string _ollamaBaseUrl;
        private readonly string _geminiBaseUrl;

        public bool IsOllamaAvailable { get; private set; }
        public string OllamaModelName { get; set; } = "qwen2.5:7b";
        public string GeminiModelName { get; set; } = DefaultGeminiModel;
        public string? GeminiApiKey { get; set; }
        public int TimeoutSeconds { get; set; } = AppSettingsService.DefaultAiTimeoutSeconds;
        /// <summary>In Auto mode, wait at most this long for Gemini's first chunk before falling back to Ollama.</summary>
        public TimeSpan AutoGeminiFirstChunkTimeout { get; set; } = TimeSpan.FromSeconds(AutoGeminiFirstChunkTimeoutSeconds);
        public AiProvider Provider { get; set; } = AiProvider.Auto;
        public List<string> AvailableOllamaModels { get; } = new List<string> { "qwen2.5:7b" };
        public List<string> AvailableGeminiModels { get; } = GeminiModelCatalog.Select(m => m.Id).ToList();

        public string ModelName => Provider switch
        {
            AiProvider.Gemini => GeminiModelName,
            AiProvider.Ollama => OllamaModelName,
            _ => !string.IsNullOrWhiteSpace(GeminiApiKey) ? GeminiModelName : OllamaModelName
        };

        public AiService(string? ollamaBaseUrl = null, string? geminiBaseUrl = null)
        {
            _ollamaBaseUrl = string.IsNullOrWhiteSpace(ollamaBaseUrl)
                ? DefaultOllamaBaseUrl
                : ollamaBaseUrl.TrimEnd('/');
            _geminiBaseUrl = string.IsNullOrWhiteSpace(geminiBaseUrl)
                ? DefaultGeminiBaseUrl
                : geminiBaseUrl.TrimEnd('/');
            GeminiApiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        }

        /// <summary>
        /// Probes 127.0.0.1:11434 silently to see if Ollama is running and get the preferred model.
        /// </summary>
        public async Task WarmUpAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var response = await HttpClient.GetAsync($"{_ollamaBaseUrl}/api/tags", cts.Token);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync(cts.Token);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("models", out var models) && models.GetArrayLength() > 0)
                    {
                        AvailableOllamaModels.Clear();
                        foreach (var m in models.EnumerateArray())
                        {
                            string? name = m.GetProperty("name").GetString();
                            if (!string.IsNullOrWhiteSpace(name))
                                AvailableOllamaModels.Add(name);
                        }

                        if (AvailableOllamaModels.Count > 0 && !AvailableOllamaModels.Contains(OllamaModelName))
                            OllamaModelName = AvailableOllamaModels[0];
                    }
                    IsOllamaAvailable = true;
                }
            }
            catch
            {
                IsOllamaAvailable = false;
            }
        }

        public bool IsAiAvailable => IsOllamaAvailable || !string.IsNullOrWhiteSpace(GeminiApiKey);

        public string ActiveProviderDescription => Provider switch
        {
            AiProvider.Gemini => $"Cloud (Gemini {GeminiModelName})",
            AiProvider.Ollama => $"Local (Ollama {OllamaModelName})",
            _ => !string.IsNullOrWhiteSpace(GeminiApiKey)
                ? $"Auto (Gemini {GeminiModelName} + Ollama Backup)"
                : (IsOllamaAvailable ? $"Local (Ollama {OllamaModelName})" : "Not configured")
        };

        public Task<string> QueryAsync(string prompt, CancellationToken ct) =>
            QueryAsync(prompt, null, ct);

        public async Task<string> QueryAsync(string prompt, IReadOnlyList<ChatMessage>? history, CancellationToken ct)
        {
            var (answer, _) = await QueryChatAsync(prompt, history, ct);
            return answer;
        }

        public Task<(string Answer, string ProviderUsed)> QueryChatAsync(
            string prompt, IReadOnlyList<ChatMessage>? history, CancellationToken ct) =>
            QueryChatStreamingAsync(prompt, history, onDelta: null, ct, onReset: null, onProviderResolved: null);

        public async Task<(string Answer, string ProviderUsed)> QueryChatStreamingAsync(
            string prompt,
            IReadOnlyList<ChatMessage>? history,
            Action<string>? onDelta,
            CancellationToken ct,
            Action? onReset = null,
            Action<string>? onProviderResolved = null)
        {
            string cleanPrompt = prompt.TrimStart('?', ' ').Trim();
            if (string.IsNullOrWhiteSpace(cleanPrompt))
                return ("Please enter a question.", "None");

            // 1. Explicit Ollama (Local) selection - strictly queries Ollama, never calls Gemini
            if (Provider == AiProvider.Ollama)
            {
                string label = $"Ollama ({OllamaModelName})";
                onProviderResolved?.Invoke(label);
                try
                {
                    string answer = await QueryOllamaAsync(cleanPrompt, history, onDelta, ct);
                    IsOllamaAvailable = true;
                    return (answer, label);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    IsOllamaAvailable = false;
                    string friendlyMsg = ex is HttpRequestException
                        ? $"Ollama error: Could not connect to local Ollama at {_ollamaBaseUrl}. Make sure Ollama is running and model '{OllamaModelName}' is downloaded."
                        : $"Ollama error: {ex.Message}";
                    return (friendlyMsg, label);
                }
            }

            // 2. Explicit Gemini (Cloud) selection - strictly queries Gemini, never calls Ollama
            if (Provider == AiProvider.Gemini)
            {
                if (string.IsNullOrWhiteSpace(GeminiApiKey))
                    return ("Gemini API key is not configured. Open Settings to enter your Gemini key.", "Gemini");

                try
                {
                    onProviderResolved?.Invoke($"Gemini {GeminiModelName}");
                    string answer = await QueryGeminiAsync(cleanPrompt, history, onDelta, ct, onProviderResolved);
                    return (answer, $"Gemini {GeminiModelName}");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return ($"Gemini error: {ex.Message}", $"Gemini {GeminiModelName}");
                }
            }

            // 3. Auto mode ("Gemini Cloud + Ollama Backup")
            if (!string.IsNullOrWhiteSpace(GeminiApiKey))
            {
                // Apply the shorter 30 s first-chunk limit ONLY if Ollama is actually reachable
                // right now (don't rely on the cached startup flag). Otherwise give Gemini the full timeout.
                bool ollamaLive = await ProbeOllamaReachableAsync(ct);
                TimeSpan? firstChunkLimit = ollamaLive ? AutoGeminiFirstChunkTimeout : null;

                try
                {
                    onProviderResolved?.Invoke($"Gemini {GeminiModelName}");
                    string answer = await QueryGeminiAsync(
                        cleanPrompt,
                        history,
                        onDelta,
                        ct,
                        onProviderResolved,
                        firstChunkTimeout: firstChunkLimit);
                    return (answer, $"Gemini {GeminiModelName}");
                }
                catch (Exception geminiEx) when (geminiEx is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // Fall back to Ollama cleanly on errors AND timeouts (discard partial Gemini text).
                    try
                    {
                        onReset?.Invoke();
                        string fallbackLabel = $"Ollama ({OllamaModelName}) [Cloud Backup]";
                        onProviderResolved?.Invoke(fallbackLabel);
                        string fallbackAnswer = await QueryOllamaAsync(cleanPrompt, history, onDelta, ct);
                        IsOllamaAvailable = true;
                        return (fallbackAnswer, fallbackLabel);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        return ($"Gemini error: {geminiEx.Message}", "Gemini");
                    }
                }
            }

            // Auto mode without Gemini key -> use local Ollama
            try
            {
                string label = $"Ollama ({OllamaModelName})";
                onProviderResolved?.Invoke(label);
                string answer = await QueryOllamaAsync(cleanPrompt, history, onDelta, ct);
                IsOllamaAvailable = true;
                return (answer, label);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return ($"Local Ollama error: {ex.Message}. Make sure Ollama is running or add a Gemini API key.", "None");
            }
        }

        /// <summary>
        /// Fast live check against the configured Ollama endpoint so Auto mode decides
        /// whether a reachable local backup exists right now (updates IsOllamaAvailable).
        /// </summary>
        public async Task<bool> ProbeOllamaReachableAsync(CancellationToken ct = default)
        {
            try
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
                using var response = await HttpClient.GetAsync($"{_ollamaBaseUrl}/api/tags", probeCts.Token);
                bool ok = response.IsSuccessStatusCode;
                IsOllamaAvailable = ok;
                return ok;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                IsOllamaAvailable = false;
                return false;
            }
        }

        private async Task<string> QueryOllamaAsync(string prompt, IReadOnlyList<ChatMessage>? history, Action<string>? onDelta, CancellationToken ct)
        {
            var messages = new List<object>
            {
                new
                {
                    role = "system",
                    content = "You are a helpful, intelligent desktop AI assistant. Always answer strictly in English. Provide detailed, well-structured, thorough, and helpful answers. Format explanations with clean bullet points, numbered steps, or code blocks whenever appropriate. In computing or technology contexts, interpret acronyms appropriately (e.g., LLM = Large Language Model)."
                }
            };

            if (history != null)
            {
                foreach (var turn in history)
                {
                    messages.Add(new { role = turn.Role, content = turn.Content });
                }
            }

            messages.Add(new { role = "user", content = prompt });

            bool shouldStream = onDelta is not null;
            var payload = new
            {
                model = OllamaModelName,
                messages = messages,
                stream = shouldStream
            };

            int timeoutSec = AppSettingsService.ClampTimeout(TimeoutSeconds);
            TimeSpan idleTimeout = TimeSpan.FromSeconds(timeoutSec);
            string jsonContent = JsonSerializer.Serialize(payload);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(idleTimeout);

            try
            {
                if (shouldStream)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, $"{_ollamaBaseUrl}/api/chat")
                    {
                        Content = new StringContent(jsonContent, Encoding.UTF8, "application/json")
                    };

                    using var streamResponse = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
                    streamResponse.EnsureSuccessStatusCode();

                    using var stream = await streamResponse.Content.ReadAsStreamAsync(timeoutCts.Token);
                    using var reader = new StreamReader(stream, Encoding.UTF8);

                    var sb = new StringBuilder();
                    string? line;
                    while ((line = await reader.ReadLineAsync(timeoutCts.Token)) is not null)
                    {
                        // Reset the idle timeout on each streamed line so long answers aren't cut off.
                        timeoutCts.CancelAfter(idleTimeout);
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        using var doc = JsonDocument.Parse(line);
                        if (doc.RootElement.TryGetProperty("message", out var msgEl) &&
                            msgEl.TryGetProperty("content", out var contentEl))
                        {
                            string? chunk = contentEl.GetString();
                            if (!string.IsNullOrEmpty(chunk))
                            {
                                sb.Append(chunk);
                                onDelta!(chunk);
                            }
                        }

                        if (doc.RootElement.TryGetProperty("done", out var doneEl) && doneEl.ValueKind == JsonValueKind.True)
                            break;
                    }

                    string streamedText = System.Text.RegularExpressions.Regex.Replace(sb.ToString().Trim(), @"(\r?\n){3,}", "\n\n");
                    return string.IsNullOrWhiteSpace(streamedText) ? "No response received from model." : streamedText;
                }

                using var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");
                var response = await HttpClient.PostAsync($"{_ollamaBaseUrl}/api/chat", content, timeoutCts.Token);
                response.EnsureSuccessStatusCode();

                string responseJson = await response.Content.ReadAsStringAsync(timeoutCts.Token);
                using var responseDoc = JsonDocument.Parse(responseJson);

                if (responseDoc.RootElement.TryGetProperty("message", out var msgElement) &&
                    msgElement.TryGetProperty("content", out var contentElement))
                {
                    string text = contentElement.GetString()?.Trim() ?? string.Empty;
                    text = System.Text.RegularExpressions.Regex.Replace(text, @"(\r?\n){3,}", "\n\n");
                    return string.IsNullOrWhiteSpace(text) ? "No response received from model." : text;
                }

                return "Unexpected response format from Ollama.";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Ollama timed out after {timeoutSec}s with no new output.");
            }
        }

        private async Task<string> QueryGeminiAsync(
            string prompt,
            IReadOnlyList<ChatMessage>? history,
            Action<string>? onDelta,
            CancellationToken ct,
            Action<string>? onProviderResolved = null,
            TimeSpan? firstChunkTimeout = null)
        {
            if (string.IsNullOrWhiteSpace(GeminiApiKey))
                throw new InvalidOperationException("Gemini API key is not set. Type 'ai-key <your_key>' to configure.");

            if (string.Equals(GeminiModelName, "gemini-2.0-flash", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(GeminiModelName, "gemini-1.5-flash", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(GeminiModelName, "gemini-1.5-pro", StringComparison.OrdinalIgnoreCase))
            {
                GeminiModelName = DefaultGeminiModel;
            }

            bool shouldStream = onDelta is not null;
            // Send the API key in the x-goog-api-key header rather than the URL query string.
            string BuildUrl(string model) => shouldStream
                ? $"{_geminiBaseUrl}/v1beta/models/{model}:streamGenerateContent?alt=sse"
                : $"{_geminiBaseUrl}/v1beta/models/{model}:generateContent";

            HttpRequestMessage BuildRequest(string model, string body)
            {
                var req = new HttpRequestMessage(HttpMethod.Post, BuildUrl(model))
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                req.Headers.Add("x-goog-api-key", GeminiApiKey);
                return req;
            }

            var contents = new List<object>();

            if (history != null)
            {
                foreach (var turn in history)
                {
                    contents.Add(new
                    {
                        role = turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ? "model" : "user",
                        parts = new[] { new { text = turn.Content } }
                    });
                }
            }

            contents.Add(new
            {
                role = "user",
                parts = new[] { new { text = prompt } }
            });

            var payload = new
            {
                system_instruction = new
                {
                    parts = new[] { new { text = "You are a helpful, intelligent desktop AI assistant. Always answer strictly in English. Provide detailed, well-structured, thorough, and helpful answers. Format explanations with clean bullet points, numbered steps, or code blocks whenever appropriate." } }
                },
                contents = contents
            };

            int timeoutSec = AppSettingsService.ClampTimeout(TimeoutSeconds);
            TimeSpan idleTimeout = TimeSpan.FromSeconds(timeoutSec);
            TimeSpan initialTimeout = firstChunkTimeout.HasValue && firstChunkTimeout.Value < idleTimeout
                ? firstChunkTimeout.Value
                : idleTimeout;
            string jsonContent = JsonSerializer.Serialize(payload);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(initialTimeout);
            bool gotFirstChunk = false;

            try
            {
                HttpResponseMessage response;
                using (var req = BuildRequest(GeminiModelName, jsonContent))
                {
                    response = await HttpClient.SendAsync(
                        req,
                        shouldStream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                        timeoutCts.Token);
                }

                // If the model was retired (HTTP 404), fall back to the live alternate Gemini model.
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    response.Dispose();
                    string fallbackModel = GeminiModelName.Equals(DefaultGeminiModel, StringComparison.OrdinalIgnoreCase)
                        ? FallbackGeminiModel
                        : DefaultGeminiModel;

                    GeminiModelName = fallbackModel;
                    onProviderResolved?.Invoke($"Gemini {GeminiModelName}");
                    using var retryReq = BuildRequest(GeminiModelName, jsonContent);
                    response = await HttpClient.SendAsync(
                        retryReq,
                        shouldStream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                        timeoutCts.Token);
                }

                using (response)
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        string errBody = await response.Content.ReadAsStringAsync(timeoutCts.Token);
                        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                            throw new InvalidOperationException("Gemini free rate limit reached (HTTP 429). Please wait a moment.");
                        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
                            throw new InvalidOperationException("Invalid Gemini API request or expired key.");

                        throw new InvalidOperationException($"HTTP {(int)response.StatusCode}: {errBody}");
                    }

                    if (shouldStream)
                    {
                        using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
                        using var reader = new StreamReader(stream, Encoding.UTF8);

                        var sb = new StringBuilder();
                        string? line;
                        while ((line = await reader.ReadLineAsync(timeoutCts.Token)) is not null)
                        {
                            // Keep the shorter first-chunk deadline active until real text arrives,
                            // then switch to the full idle timeout between subsequent chunks.
                            if (gotFirstChunk)
                                timeoutCts.CancelAfter(idleTimeout);

                            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                            string json = line.Substring(5).Trim();
                            if (string.IsNullOrWhiteSpace(json) || json == "[DONE]") continue;

                            using var doc = JsonDocument.Parse(json);
                            string? chunk = ExtractGeminiText(doc.RootElement);
                            if (!string.IsNullOrEmpty(chunk))
                            {
                                gotFirstChunk = true;
                                timeoutCts.CancelAfter(idleTimeout);
                                sb.Append(chunk);
                                onDelta!(chunk);
                            }
                        }

                        string result = sb.ToString().Trim();
                        return string.IsNullOrWhiteSpace(result) ? "No response text received from Gemini." : result;
                    }

                    string responseJson = await response.Content.ReadAsStringAsync(timeoutCts.Token);
                    using var docNonStream = JsonDocument.Parse(responseJson);
                    string? text = ExtractGeminiText(docNonStream.RootElement)?.Trim();
                    return string.IsNullOrWhiteSpace(text) ? "No response text received from Gemini." : text;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                TimeSpan hitTimeout = gotFirstChunk ? idleTimeout : initialTimeout;
                double waitedSec = hitTimeout.TotalSeconds;
                throw new TimeoutException($"Gemini timed out after {(waitedSec >= 1 ? $"{Math.Round(waitedSec)}s" : $"{hitTimeout.TotalMilliseconds:0}ms")} with no new output.");
            }
        }

        private static string? ExtractGeminiText(JsonElement root)
        {
            if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
            {
                var candidate = candidates[0];
                if (candidate.TryGetProperty("content", out var contentObj) &&
                    contentObj.TryGetProperty("parts", out var parts) && parts.GetArrayLength() > 0 &&
                    parts[0].TryGetProperty("text", out var textEl))
                {
                    return textEl.GetString();
                }
            }

            return null;
        }

        public AppEntry CreateAiEntry(string query, string? answer = null, bool isThinking = false, int turnCount = 0, string? engineName = null)
        {
            string clean = query.TrimStart('?', ' ').Trim();
            string title;
            string subtitle;
            string engineLabel = engineName ?? ActiveProviderDescription;

            if (isThinking)
            {
                title = $"Thinking with {engineLabel}...";
                subtitle = "Generating response • Press Ctrl+Enter to open browser";
            }
            else if (!string.IsNullOrEmpty(answer))
            {
                title = answer;
                subtitle = $"{engineLabel} • Copied to clipboard • Enter to open chat window • Ctrl+Enter for web";
            }
            else
            {
                title = turnCount > 0 ? $"Continue Chat: \"{clean}\"" : $"Ask AI: \"{clean}\"";
                subtitle = turnCount > 0
                    ? $"AI Chat (Turn {turnCount + 1}) • {engineLabel} • Enter to chat • 'ai-clear' to reset"
                    : $"{engineLabel} • Enter to chat • Ctrl+Enter for web fallback";
            }

            return new AppEntry
            {
                Kind = ResultKind.AiResponse,
                Name = title,
                Description = subtitle,
                TargetPath = WebSearch.BuildUrl(clean),
                TrackUsage = false
            };
        }
    }
}
