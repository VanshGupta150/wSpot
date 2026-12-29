using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using wSpot.Helpers;
using wSpot.Services;

namespace wSpot.ViewModels
{
    public class LocalItemCard : INotifyPropertyChanged
    {
        public string Name { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public bool IsFolder { get; set; }
        public bool IsApp { get; set; }

        private ImageSource? _icon;
        public ImageSource? Icon
        {
            get => _icon;
            set { _icon = value; OnPropertyChanged(); }
        }

        public string TypeLabel => IsFolder ? "Folder" : (IsApp ? "Application" : "File");
        public string OpenButtonLabel => IsFolder ? "📂 Open Folder" : (IsApp ? "▶ Launch App" : "📄 Open File");

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }

    public class AiChatMessageItem : INotifyPropertyChanged
    {
        public string Role { get; set; } = "user";

        private string _content = string.Empty;
        public string Content
        {
            get => _content;
            set { _content = value; OnPropertyChanged(); }
        }

        public DateTime Timestamp { get; set; } = DateTime.Now;

        private string _modelBadge = string.Empty;
        public string ModelBadge
        {
            get => _modelBadge;
            set { _modelBadge = value; OnPropertyChanged(); }
        }

        public bool IsUser => Role == "user";
        public bool IsAssistant => !IsUser;

        private bool _isThinking;
        public bool IsThinking
        {
            get => _isThinking;
            set { _isThinking = value; OnPropertyChanged(); }
        }

        public ObservableCollection<LocalItemCard> AttachedItems { get; } = new ObservableCollection<LocalItemCard>();

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? propName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }

    public class AiChatViewModel : INotifyPropertyChanged
    {
        private readonly AiService _aiService;
        private readonly AppDatabase _database;
        private readonly FileSearchService? _fileSearch;
        private readonly IconProvider _iconProvider = new IconProvider();
        private CancellationTokenSource? _queryCts;

        public ObservableCollection<AiChatMessageItem> Messages { get; } = new ObservableCollection<AiChatMessageItem>();

        private string _inputText = string.Empty;
        public string InputText
        {
            get => _inputText;
            set { _inputText = value; OnPropertyChanged(); }
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set { _isBusy = value; OnPropertyChanged(); }
        }

        private string _statusText = "Ready";
        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; OnPropertyChanged(); }
        }

        public ObservableCollection<string> ModelChoices { get; } = new ObservableCollection<string>();

        private string _selectedModelChoice = string.Empty;
        public string SelectedModelChoice
        {
            get => _selectedModelChoice;
            set
            {
                if (_selectedModelChoice == value) return;
                _selectedModelChoice = value;
                OnPropertyChanged();
                ApplyModelChoice(value);
            }
        }

        private bool _isApiKeyPanelVisible;
        public bool IsApiKeyPanelVisible
        {
            get => _isApiKeyPanelVisible;
            set { _isApiKeyPanelVisible = value; OnPropertyChanged(); }
        }

        private bool _isEditingApiKey;
        public bool IsEditingApiKey
        {
            get => _isEditingApiKey;
            set { _isEditingApiKey = value; OnPropertyChanged(); }
        }

        public bool IsApiKeyConfigured => !string.IsNullOrWhiteSpace(_aiService.GeminiApiKey);

        public string MaskedApiKey
        {
            get
            {
                string? key = _aiService.GeminiApiKey;
                if (string.IsNullOrWhiteSpace(key)) return "Not configured";
                if (key.Length > 12)
                    return key.Substring(0, 6) + "••••••••" + key.Substring(key.Length - 4);
                return "••••••••••••";
            }
        }

        public string ApiKeyButtonLabel => IsApiKeyConfigured ? "🔑 API Key" : "🔑 Set API Key";

        private string _apiKeyInput = string.Empty;
        public string ApiKeyInput
        {
            get => _apiKeyInput;
            set { _apiKeyInput = value; OnPropertyChanged(); }
        }

        public ICommand SendMessageCommand { get; }
        public ICommand StopGenerationCommand { get; }
        public ICommand RefreshModelsCommand { get; }
        public ICommand ClearChatCommand { get; }
        public ICommand NewChatCommand { get; }
        public ICommand OpenBrowserCommand { get; }
        public ICommand ToggleApiKeyPanelCommand { get; }
        public ICommand SaveApiKeyCommand { get; }
        public ICommand RemoveApiKeyCommand { get; }
        public ICommand EditApiKeyCommand { get; }
        public ICommand CancelEditApiKeyCommand { get; }

        public Action<string>? CopyToClipboard { get; set; }
        public Action? ScrollToBottomRequested { get; set; }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string ProviderBadgeLabel => _aiService.Provider switch
        {
            AiProvider.Gemini => "Gemini",
            AiProvider.Ollama => "Ollama",
            _ => "Auto"
        };

        public string ProviderTooltip => _aiService.ActiveProviderDescription + " (click to switch)";

        public bool HasMessages => Messages.Count > 0;

        public AiChatViewModel(AiService aiService, AppDatabase database, FileSearchService? fileSearch = null, bool autoWarmUp = true)
        {
            _aiService = aiService;
            _database = database;
            _fileSearch = fileSearch;

            Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMessages));

            SendMessageCommand = new RelayCommand(_ => SendCurrentMessage(), _ => !IsBusy && !string.IsNullOrWhiteSpace(InputText));
            StopGenerationCommand = new RelayCommand(_ => StopGeneration(), _ => IsBusy);
            RefreshModelsCommand = new RelayCommand(_ => _ = RefreshModelsAsync());
            ClearChatCommand = new RelayCommand(_ => ClearChat());
            NewChatCommand = new RelayCommand(_ => ClearChat());
            OpenBrowserCommand = new RelayCommand(_ => OpenBrowserForCurrentTopic());

            ToggleApiKeyPanelCommand = new RelayCommand(_ =>
            {
                IsApiKeyPanelVisible = !IsApiKeyPanelVisible;
                if (IsApiKeyPanelVisible)
                {
                    IsEditingApiKey = !IsApiKeyConfigured;
                    ApiKeyInput = string.Empty;
                }
            });

            SaveApiKeyCommand = new RelayCommand(_ => SaveApiKey());
            RemoveApiKeyCommand = new RelayCommand(_ => RemoveApiKey());
            EditApiKeyCommand = new RelayCommand(_ =>
            {
                IsEditingApiKey = true;
                ApiKeyInput = string.Empty;
            });
            CancelEditApiKeyCommand = new RelayCommand(_ =>
            {
                IsEditingApiKey = false;
                ApiKeyInput = string.Empty;
            });

            IsEditingApiKey = !IsApiKeyConfigured;

            PopulateModelChoices();

            if (autoWarmUp)
            {
                _ = Task.Run(async () =>
                {
                    await _aiService.WarmUpAsync();
                    App.Current?.Dispatcher?.Invoke(() =>
                    {
                        PopulateModelChoices();
                        NotifyProviderProperties();
                    });
                });
            }
        }

        public void CycleProvider()
        {
            AiProvider next = _aiService.Provider switch
            {
                AiProvider.Auto => AiProvider.Gemini,
                AiProvider.Gemini => AiProvider.Ollama,
                _ => AiProvider.Auto
            };

            _aiService.Provider = next;
            _database.SetSetting("ai_provider", next.ToString());
            _selectedModelChoice = string.Empty;
            PopulateModelChoices();
            NotifyProviderProperties();
            StatusText = $"Active: {_aiService.ActiveProviderDescription}";
        }

        private void NotifyProviderProperties()
        {
            OnPropertyChanged(nameof(ProviderBadgeLabel));
            OnPropertyChanged(nameof(ProviderTooltip));
        }

        public void PopulateModelChoices()
        {
            string currentSelected = _selectedModelChoice;
            ModelChoices.Clear();
            ModelChoices.Add("Auto (Gemini Cloud + Ollama Backup)");

            foreach (var gem in AiService.GeminiModelCatalog)
                ModelChoices.Add($"{gem.DisplayName} (Cloud)");

            foreach (var ollamaModel in _aiService.AvailableOllamaModels)
                ModelChoices.Add($"Ollama: {ollamaModel} (Local)");

            // Keep currently selected if still valid
            if (!string.IsNullOrWhiteSpace(currentSelected) && ModelChoices.Contains(currentSelected))
            {
                _selectedModelChoice = currentSelected;
            }
            else if (_aiService.Provider == AiProvider.Auto)
                _selectedModelChoice = ModelChoices[0];
            else if (_aiService.Provider == AiProvider.Gemini)
            {
                var gemOption = AiService.GeminiModelCatalog.FirstOrDefault(
                    g => string.Equals(g.Id, _aiService.GeminiModelName, StringComparison.OrdinalIgnoreCase));
                var match = gemOption is not null
                    ? ModelChoices.FirstOrDefault(c => c.StartsWith(gemOption.DisplayName, StringComparison.OrdinalIgnoreCase))
                    : null;
                _selectedModelChoice = match ?? ModelChoices.ElementAtOrDefault(1) ?? ModelChoices[0];
            }
            else
            {
                var match = ModelChoices.FirstOrDefault(c => c.Contains(_aiService.OllamaModelName, StringComparison.OrdinalIgnoreCase));
                _selectedModelChoice = match ?? ModelChoices.LastOrDefault() ?? ModelChoices[0];
            }

            OnPropertyChanged(nameof(SelectedModelChoice));
        }

        private void ApplyModelChoice(string choice)
        {
            if (string.IsNullOrWhiteSpace(choice)) return;

            if (choice.StartsWith("Auto", StringComparison.OrdinalIgnoreCase))
            {
                _aiService.Provider = AiProvider.Auto;
                _database.SetSetting("ai_provider", "Auto");
                StatusText = "Active: Auto (Gemini Cloud + Ollama Backup)";
            }
            else if (AiService.GeminiModelCatalog.FirstOrDefault(g =>
                choice.StartsWith(g.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                choice.Contains(g.Id, StringComparison.OrdinalIgnoreCase)) is { } matchedGem)
            {
                _aiService.Provider = AiProvider.Gemini;
                _aiService.GeminiModelName = matchedGem.Id;
                _database.SetSetting("ai_provider", "Gemini");
                _database.SetSetting("gemini_model", matchedGem.Id);
                StatusText = $"Active: {matchedGem.DisplayName} (Cloud)";
            }
            else if (choice.StartsWith("Ollama", StringComparison.OrdinalIgnoreCase))
            {
                _aiService.Provider = AiProvider.Ollama;
                int start = choice.IndexOf(':') + 1;
                int end = choice.IndexOf('(');
                if (start > 0 && end > start)
                {
                    string mName = choice.Substring(start, end - start).Trim();
                    _aiService.OllamaModelName = mName;
                }
                _database.SetSetting("ai_provider", "Ollama");
                _database.SetSetting("ollama_model", _aiService.OllamaModelName);
                StatusText = $"Active: Ollama ({_aiService.OllamaModelName}) (Local)";
            }

            NotifyProviderProperties();
        }

        public async Task StartNewChatAsync(string prompt)
        {
            _queryCts?.Cancel();
            Messages.Clear();
            await StartNewOrContinueChatAsync(prompt);
        }

        public async Task StartNewOrContinueChatAsync(string prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return;

            var userMsg = new AiChatMessageItem
            {
                Role = "user",
                Content = prompt.Trim(),
                Timestamp = DateTime.Now
            };
            Messages.Add(userMsg);
            ScrollToBottomRequested?.Invoke();

            var botMsg = new AiChatMessageItem
            {
                Role = "assistant",
                Content = "Thinking...",
                Timestamp = DateTime.Now,
                ModelBadge = "Thinking…",
                IsThinking = true
            };
            Messages.Add(botMsg);
            ScrollToBottomRequested?.Invoke();

            IsBusy = true;
            StatusText = $"Generating answer using {_aiService.ActiveProviderDescription}...";

            _queryCts?.Cancel();
            var myCts = new CancellationTokenSource();
            _queryCts = myCts;

            try
            {
                var (localGrounding, cards, targetName, canAnswerDirectly) = await TryGetLocalFileGroundingAsync(prompt, myCts.Token);

                // Privacy: only attach full local file paths when staying strictly on local Ollama.
                // Never auto-send private filesystem paths to cloud Gemini.
                bool maySendLocalPaths = _aiService.Provider == AiProvider.Ollama ||
                    (_aiService.Provider == AiProvider.Auto && string.IsNullOrWhiteSpace(_aiService.GeminiApiKey));
                string promptToSend = (!maySendLocalPaths || string.IsNullOrWhiteSpace(localGrounding))
                    ? prompt
                    : $"{prompt}\n\n[Local System Search Grounding]:\n{localGrounding}";

                foreach (var card in cards)
                {
                    botMsg.AttachedItems.Add(card);

                    // Load icon asynchronously
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var icon = await _iconProvider.LoadForPathAsync(card.FullPath, card.IsFolder);
                            if (icon != null)
                            {
                                App.Current?.Dispatcher?.Invoke(() => card.Icon = icon);
                            }
                        }
                        catch { }
                    });
                }

                // Pure location lookups ("where is ML", "what is the ml folder in sem 5", etc.)
                // answer instantaneously from the local indexer instead of spinning "Thinking..."
                // while Gemini/Ollama repeats or guesses about paths already found on disk.
                if (canAnswerDirectly && cards.Count > 0)
                {
                    var topCard = cards[0];
                    string lowerPrompt = prompt.ToLowerInvariant();
                    bool wantsContents = topCard.IsFolder &&
                        (lowerPrompt.StartsWith("what is ", StringComparison.Ordinal) ||
                         lowerPrompt.StartsWith("what's ", StringComparison.Ordinal) ||
                         lowerPrompt.Contains("inside ", StringComparison.Ordinal) ||
                         lowerPrompt.Contains("contents", StringComparison.Ordinal)) &&
                        System.IO.Directory.Exists(topCard.FullPath);

                    if (wantsContents)
                    {
                        try
                        {
                            var entries = System.IO.Directory.EnumerateFileSystemEntries(topCard.FullPath)
                                .Take(15)
                                .Select(p =>
                                {
                                    bool isDir = System.IO.Directory.Exists(p);
                                    string n = System.IO.Path.GetFileName(p);
                                    return isDir ? $"- 📁 **{n}**" : $"- `{n}`";
                                })
                                .ToList();

                            botMsg.Content = entries.Count > 0
                                ? $"Found **`{topCard.FullPath}`** ({entries.Count}{(entries.Count == 15 ? "+" : "")} item(s)):\n\n" + string.Join("\n", entries)
                                : $"Found **`{topCard.FullPath}`** — the folder is currently empty.";
                        }
                        catch
                        {
                            botMsg.Content = $"Found **`{topCard.FullPath}`** on your PC — click **Open** or **Reveal** below:";
                        }
                    }
                    else
                    {
                        botMsg.Content = cards.Count == 1
                            ? $"Found **`{topCard.FullPath}`** on your PC — click **Open** or **Reveal** below:"
                            : $"Found **{cards.Count}** matching items for **`{targetName}`** — best match first:";
                    }

                    botMsg.ModelBadge = "wSpot Indexer";
                    botMsg.IsThinking = false;
                    StatusText = $"Found {cards.Count} match(es) instantly via wSpot Indexer.";
                    return;
                }

                // Always update status text back after the local indexer check completes.
                StatusText = (!maySendLocalPaths && cards.Count > 0)
                    ? $"Local matches shown below (paths not sent to cloud) • Generating answer..."
                    : $"Generating answer using {_aiService.ActiveProviderDescription}...";

                var history = BuildHistoryForRequest(Messages, userMsg, botMsg, isCloudRequest: !maySendLocalPaths);

                // Stream tokens into the bubble with ~50 ms UI throttling so Markdown renders smoothly.
                var streamBuffer = new System.Text.StringBuilder();
                var bufferGate = new object();
                var flushWatch = System.Diagnostics.Stopwatch.StartNew();
                bool firstChunk = true;

                void FlushBuffer(bool force)
                {
                    if (!force && flushWatch.ElapsedMilliseconds < 50) return;

                    string snapshot;
                    lock (bufferGate)
                    {
                        snapshot = streamBuffer.ToString();
                        flushWatch.Restart();
                    }

                    if (string.IsNullOrEmpty(snapshot)) return;

                    var dispatcher = App.Current?.Dispatcher;
                    if (dispatcher is not null)
                    {
                        dispatcher.BeginInvoke(() =>
                        {
                            botMsg.Content = snapshot;
                            if (firstChunk)
                            {
                                firstChunk = false;
                                StatusText = $"Streaming from {botMsg.ModelBadge}...";
                            }
                            ScrollToBottomRequested?.Invoke();
                        });
                    }
                    else
                    {
                        botMsg.Content = snapshot;
                    }
                }

                var (answer, engineUsed) = await _aiService.QueryChatStreamingAsync(
                    promptToSend,
                    history,
                    delta =>
                    {
                        lock (bufferGate)
                        {
                            streamBuffer.Append(delta);
                        }
                        FlushBuffer(force: false);
                    },
                    myCts.Token,
                    onReset: () =>
                    {
                        lock (bufferGate)
                        {
                            streamBuffer.Clear();
                            firstChunk = true;
                        }
                        var dispatcher = App.Current?.Dispatcher;
                        if (dispatcher is not null)
                            dispatcher.BeginInvoke(() => botMsg.Content = "Switching to local Ollama backup…");
                        else
                            botMsg.Content = "Switching to local Ollama backup…";
                    },
                    onProviderResolved: actualModel =>
                    {
                        var dispatcher = App.Current?.Dispatcher;
                        if (dispatcher is not null)
                        {
                            dispatcher.BeginInvoke(() =>
                            {
                                botMsg.ModelBadge = actualModel;
                                StatusText = $"Streaming from {actualModel}...";
                            });
                        }
                        else
                        {
                            botMsg.ModelBadge = actualModel;
                        }
                    });

                botMsg.Content = answer;
                botMsg.ModelBadge = engineUsed;
                botMsg.IsThinking = false;

                if (ReferenceEquals(_queryCts, myCts))
                    StatusText = $"Answered by {engineUsed}";
            }
            catch (OperationCanceledException)
            {
                if (botMsg.IsThinking && (botMsg.Content == "Thinking..." || string.IsNullOrWhiteSpace(botMsg.Content)))
                    botMsg.Content = "[Request cancelled]";
                else
                    botMsg.Content += "\n\n*[Stopped]*";
                botMsg.IsThinking = false;
                if (ReferenceEquals(_queryCts, myCts))
                    StatusText = "Request stopped.";
            }
            catch (Exception ex)
            {
                botMsg.Content = $"Error: {ex.Message}";
                botMsg.IsThinking = false;
                if (ReferenceEquals(_queryCts, myCts))
                    StatusText = $"Error: {ex.Message}";
            }
            finally
            {
                if (ReferenceEquals(_queryCts, myCts))
                    IsBusy = false;
                ScrollToBottomRequested?.Invoke();
            }
        }

        public void SendCurrentMessage()
        {
            string text = InputText.Trim();
            if (string.IsNullOrWhiteSpace(text) || IsBusy) return;

            InputText = string.Empty;
            _ = StartNewOrContinueChatAsync(text);
        }

        public void StopGeneration()
        {
            if (!IsBusy) return;
            _queryCts?.Cancel();
        }

        public async Task RefreshModelsAsync()
        {
            StatusText = "Checking local Ollama models...";
            await _aiService.WarmUpAsync();
            var dispatcher = App.Current?.Dispatcher;
            if (dispatcher is not null)
            {
                dispatcher.Invoke(() =>
                {
                    PopulateModelChoices();
                    StatusText = _aiService.IsOllamaAvailable
                        ? $"Found {_aiService.AvailableOllamaModels.Count} Ollama model(s)."
                        : "Ollama not reachable (Gemini cloud still available if key is set).";
                });
            }
            else
            {
                PopulateModelChoices();
            }
        }

        public void ClearChat()
        {
            _queryCts?.Cancel();
            Messages.Clear();
            InputText = string.Empty;
            IsBusy = false;
            StatusText = "Chat cleared. Start a new topic.";
        }

        public void SaveApiKey()
        {
            string key = ApiKeyInput?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(key)) return;

            _database.SetSetting("gemini_api_key", key);
            _aiService.GeminiApiKey = key;
            _aiService.Provider = AiProvider.Auto;
            _database.SetSetting("ai_provider", "Auto");

            IsEditingApiKey = false;
            ApiKeyInput = string.Empty;
            IsApiKeyPanelVisible = false;

            OnPropertyChanged(nameof(IsApiKeyConfigured));
            OnPropertyChanged(nameof(MaskedApiKey));
            OnPropertyChanged(nameof(ApiKeyButtonLabel));

            PopulateModelChoices();
            NotifyProviderProperties();
            StatusText = "Gemini API key saved! Google Cloud Gemini is now active.";
        }

        public void RemoveApiKey()
        {
            _aiService.GeminiApiKey = null;
            _database.RemoveSetting("gemini_api_key");

            ApiKeyInput = string.Empty;
            IsEditingApiKey = true;

            if (_aiService.Provider == AiProvider.Gemini)
            {
                _aiService.Provider = AiProvider.Auto;
                _database.SetSetting("ai_provider", "Auto");
            }

            OnPropertyChanged(nameof(IsApiKeyConfigured));
            OnPropertyChanged(nameof(MaskedApiKey));
            OnPropertyChanged(nameof(ApiKeyButtonLabel));

            PopulateModelChoices();
            NotifyProviderProperties();
            StatusText = "Gemini API key removed. Using local Ollama.";
        }

        public void SyncProviderState()
        {
            _selectedModelChoice = string.Empty;
            PopulateModelChoices();
            NotifyProviderProperties();
            OnPropertyChanged(nameof(IsApiKeyConfigured));
            OnPropertyChanged(nameof(MaskedApiKey));
        }

        public void OpenBrowserForCurrentTopic(string? overridePrompt = null)
        {
            string topic = !string.IsNullOrWhiteSpace(overridePrompt)
                ? overridePrompt.Trim()
                : (Messages.LastOrDefault(m => m.IsUser)?.Content ?? InputText);
            if (string.IsNullOrWhiteSpace(topic)) topic = "AI";

            string url = WebSearch.BuildUrl(topic);
            ProcessLauncher.TryLaunch(new Models.AppEntry
            {
                Kind = Models.ResultKind.WebSearch,
                TargetPath = url
            }, out _);
        }

        public void CopyMessage(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return;
            CopyToClipboard?.Invoke(content);
            StatusText = "Message copied to clipboard!";
        }

        /// <summary>
        /// Builds multi-turn chat history for the next AI call. For cloud requests, replaces
        /// instant local indexer replies (which contain private paths/folder listings) with
        /// "[local file results]" so local paths never leak into follow-up Gemini calls.
        /// </summary>
        public static List<ChatMessage> BuildHistoryForRequest(
            IEnumerable<AiChatMessageItem> messages,
            AiChatMessageItem currentUserMsg,
            AiChatMessageItem currentBotMsg,
            bool isCloudRequest) =>
            messages
                .Where(m => !m.IsThinking && m != currentUserMsg && m != currentBotMsg)
                .Select(m => new ChatMessage(
                    m.Role,
                    isCloudRequest && string.Equals(m.ModelBadge, "wSpot Indexer", StringComparison.OrdinalIgnoreCase)
                        ? "[local file results]"
                        : m.Content))
                .TakeLast(20)
                .ToList();

        public static bool IsLocalLocationQuery(string? prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt)) return false;
            string lower = prompt.Trim().ToLowerInvariant();

            bool explicitMachineRef =
                lower.Contains("my pc") || lower.Contains("my computer") ||
                lower.Contains("my laptop") || lower.Contains("my system") ||
                lower.Contains("on disk") || lower.Contains("on my drive");

            // Exclude general how-to / conceptual questions unless the user explicitly mentions their PC.
            if (!explicitMachineRef &&
                (lower.StartsWith("how do i ") || lower.StartsWith("how to ") ||
                 lower.StartsWith("how can i ") || lower.StartsWith("how does ") ||
                 lower.StartsWith("what is a ") || lower.StartsWith("what is an ") ||
                 lower.StartsWith("why does ") || lower.StartsWith("why do ") ||
                 lower.StartsWith("explain ") || lower.StartsWith("difference between ") ||
                 lower.StartsWith("define ")))
            {
                return false;
            }

            if (explicitMachineRef)
                return lower.Contains("folder") || lower.Contains("file") || lower.Contains("directory") ||
                       lower.Contains("where") || lower.Contains("find") || lower.Contains("locate");

            if (lower.Contains("where is ") || lower.Contains("where's ") ||
                lower.Contains("which directory") || lower.Contains("which folder") ||
                lower.Contains("path of ") || lower.Contains("find file") ||
                lower.Contains("find folder") || lower.Contains("find my ") ||
                lower.Contains("locate file") || lower.Contains("locate folder") ||
                lower.Contains("locate my ") || lower.StartsWith("locate ") ||
                lower.Contains("search my ") || lower.Contains("my folder") ||
                lower.Contains("my file") || lower.Contains("folder in ") ||
                lower.Contains("folder under "))
            {
                return true;
            }

            // Handle bare "find <name>" without catching "find out ...".
            if (lower.StartsWith("find ") && !lower.StartsWith("find out ") && lower.Length > 5)
                return true;

            return false;
        }

        private async Task<(string GroundingText, List<LocalItemCard> Cards, string TargetName, bool CanAnswerDirectly)> TryGetLocalFileGroundingAsync(string prompt, CancellationToken ct)
        {
            var cards = new List<LocalItemCard>();
            if (_fileSearch == null) return (string.Empty, cards, string.Empty, false);

            string lower = prompt.ToLowerInvariant();
            if (!IsLocalLocationQuery(prompt)) return (string.Empty, cards, string.Empty, false);

            var (candidate, parentHint) = ExtractTargetAndParentHint(prompt);
            if (string.IsNullOrWhiteSpace(candidate) || candidate.Length < 2) return (string.Empty, cards, string.Empty, false);

            bool asksForReasoning =
                lower.Contains("explain") || lower.Contains("summarize") || lower.Contains("how ") ||
                lower.Contains("why ") || lower.Contains("compare") || lower.Contains("organize") ||
                lower.Contains("what is inside") || lower.Contains("what's inside") || lower.Contains("write ");

            try
            {
                StatusText = $"Searching your PC for '{candidate}' via wSpot indexer...";

                // 1. Search matching installed apps from local database
                try
                {
                    var appMatches = _database.GetAllApps()
                        .Where(a => a.Name.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                        .Take(2)
                        .ToList();

                    foreach (var app in appMatches)
                    {
                        cards.Add(new LocalItemCard
                        {
                            Name = app.Name,
                            FullPath = app.TargetPath,
                            IsFolder = false,
                            IsApp = true
                        });
                    }
                }
                catch { }

                // 2. Search folders and files via FileSearchService, then rank exact/starts-with
                //    and parent-hint matches first so e.g. "fxml" never clutters "ML".
                var result = await _fileSearch.SearchAsync(candidate, ct);

                var candidates = new List<LocalItemCard>();
                foreach (var folder in result.Folders)
                {
                    string fName = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/'));
                    if (string.IsNullOrWhiteSpace(fName)) fName = folder;
                    candidates.Add(new LocalItemCard
                    {
                        Name = fName,
                        FullPath = folder,
                        IsFolder = true,
                        IsApp = false
                    });
                }

                foreach (var file in result.Files)
                {
                    bool isExe = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                    candidates.Add(new LocalItemCard
                    {
                        Name = System.IO.Path.GetFileName(file),
                        FullPath = file,
                        IsFolder = false,
                        IsApp = isExe
                    });
                }

                var scored = candidates
                    .Select(c => (Card: c, Score: ScoreLocalCard(c, candidate, parentHint)))
                    .Where(x => x.Score > 0)
                    .OrderByDescending(x => x.Score)
                    .ThenBy(x => x.Card.FullPath.Length)
                    .ToList();

                // If strong exact/prefix/hint matches exist, suppress weak mid-word noise (e.g. "fxml" for "ML").
                bool hasStrongMatch = scored.Any(x => x.Score >= 100);
                var filtered = hasStrongMatch
                    ? scored.Where(x => x.Score >= 60).ToList()
                    : scored;

                foreach (var entry in filtered.Where(x => x.Card.IsFolder).Take(4))
                    cards.Add(entry.Card);
                foreach (var entry in filtered.Where(x => !x.Card.IsFolder).Take(3))
                    cards.Add(entry.Card);

                if (cards.Count == 0)
                {
                    return ($"wSpot searched all indexed drives for '{candidate}', but no matching files, folders, or apps were found on this computer.", cards, candidate, false);
                }

                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"wSpot searched all indexed drives for '{candidate}' and found:");
                foreach (var card in cards)
                {
                    sb.AppendLine($"- {(card.IsFolder ? "Folder" : (card.IsApp ? "Application" : "File"))}: {card.FullPath}");
                }

                return (sb.ToString(), cards, candidate, !asksForReasoning);
            }
            catch
            {
                return (string.Empty, cards, string.Empty, false);
            }
        }

        public static int ScoreLocalCard(LocalItemCard card, string target, string parentHint)
        {
            string name = card.Name;
            string nameNoExt = System.IO.Path.GetFileNameWithoutExtension(name);
            int score = 0;

            if (string.Equals(name, target, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(nameNoExt, target, StringComparison.OrdinalIgnoreCase))
                score = 200;
            else if (name.StartsWith(target, StringComparison.OrdinalIgnoreCase))
                score = 120;
            else if (name.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries)
                         .Any(w => string.Equals(w, target, StringComparison.OrdinalIgnoreCase)))
                score = 80;
            else if (name.IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0)
                score = 20;

            if (score == 0) return 0;

            if (score >= 80 && !string.IsNullOrWhiteSpace(parentHint))
            {
                string compactPath = card.FullPath.Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty);
                string compactHint = parentHint.Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty);
                if (compactPath.IndexOf(compactHint, StringComparison.OrdinalIgnoreCase) >= 0)
                    score += 500;
            }

            if (card.IsFolder) score += 10;
            return score;
        }

        public static string ExtractTargetName(string prompt) =>
            ExtractTargetAndParentHint(prompt).Target;

        public static (string Target, string ParentHint) ExtractTargetAndParentHint(string prompt)
        {
            // Match double quotes anywhere, or single-quoted strings only at word boundaries
            // so apostrophes ("where's my friend's photos folder") are never mistaken for quotes.
            var doubleQuoteMatch = System.Text.RegularExpressions.Regex.Match(prompt, "\"([^\"]+)\"");
            if (doubleQuoteMatch.Success)
            {
                return (doubleQuoteMatch.Groups[1].Value.Trim(), string.Empty);
            }

            var singleQuoteMatch = System.Text.RegularExpressions.Regex.Match(prompt, @"(?:^|[\s(\[])'([^']+)'(?:$|[\s.,!?;:)\]])");
            if (singleQuoteMatch.Success)
            {
                return (singleQuoteMatch.Groups[1].Value.Trim(), string.Empty);
            }

            // Strip generic machine references first so e.g. "ML is the folder in my Pc under sem5"
            // splits on "under sem5" rather than "in my Pc".
            string normalized = System.Text.RegularExpressions.Regex.Replace(
                prompt,
                @"\b(?:in|on)\s+(?:my\s+|the\s+)?(?:pc|computer|system|laptop|machine)\b",
                " ",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

            string targetPart = normalized;
            string parentHint = string.Empty;

            // Split optional parent-folder hints such as "ml folder in sem 5" or "ML under sem5".
            var hintMatch = System.Text.RegularExpressions.Regex.Match(
                normalized,
                @"\b(?:under|inside|within|in(?:\s+the)?)\s+(.+)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (hintMatch.Success &&
                hintMatch.Index > 0 &&
                !hintMatch.Groups[1].Value.TrimStart().StartsWith("which ", StringComparison.OrdinalIgnoreCase))
            {
                targetPart = normalized.Substring(0, hintMatch.Index).Trim();
                parentHint = hintMatch.Groups[1].Value;
            }

            var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "in", "which", "directory", "directories", "my", "folder", "folders",
                "is", "are", "the", "where", "where's", "find", "locate", "search",
                "path", "of", "to", "a", "an", "can", "you", "show", "tell", "me",
                "about", "on", "computer", "pc", "system", "file", "files", "it",
                "located", "stored", "at", "whats", "what's", "what", "does", "exist",
                "under", "inside", "within", "called", "named", "that", "has", "with",
                "from", "this", "these", "those", "there", "here", "please", "check",
                "give", "list"
            };

            string CleanTokens(string text) => string.Join(" ", text
                .Split(new[] { ' ', '\t', '\r', '\n', '?', '!', ',', ':', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.TrimEnd('.'))
                .Where(w => !stopWords.Contains(w))).Trim();

            string cleanedTarget = CleanTokens(targetPart);
            string cleanedHint = CleanTokens(parentHint);

            // If splitting left target empty (e.g. "find in downloads"), treat the hint as target instead.
            if (string.IsNullOrWhiteSpace(cleanedTarget))
                return (cleanedHint, string.Empty);

            return (cleanedTarget, cleanedHint);
        }

        protected void OnPropertyChanged([CallerMemberName] string? propName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }
}
