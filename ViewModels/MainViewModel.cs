using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using wSpot.Helpers;
using wSpot.Models;
using wSpot.Services;

namespace wSpot.ViewModels
{
    public enum ActivePanelMode
    {
        Launcher,
        Terminal,
        Ai
    }

    public enum WindowHotkeyAction
    {
        Show,
        BringToFront,
        Hide
    }

    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        // ----- Tuning knobs: the numbers worth experimenting with for the report -----
        private const int MinFileQueryLength = 2;                // no file search for a single letter
        private const int FileSearchDebounceMilliseconds = 35;   // brief typing pause before querying files & folders
        private const int SuggestionCount = 5;                   // rows shown in the empty box
        private const int ConfirmWindowSeconds = 5;              // how long a second Enter still counts as a confirmation
        private const int UsageRetentionDays = 180;              // usage rows older than this are deleted at startup

        private readonly AppDatabase _database;

        private List<AppEntry> _allApps;
        private readonly List<AppEntry> _commands;
        private readonly List<AppEntry> _settingsEntries;
        private readonly FileSearchService _fileSearch = new FileSearchService();
        private readonly AiService _aiService = new AiService();
        private int _isRefreshingSystemState;
        private int _isRunningAsyncAction;

        // Phase 5: what the user has launched, loaded once and kept in step with the database.
        private Dictionary<string, UsageRecord> _usage = new Dictionary<string, UsageRecord>();

        // Files and folders from the most recent file search (Everything or the fallback).
        private List<AppEntry> _fileCandidates = new List<AppEntry>();

        // Cancelled and replaced on every keystroke, so a slow search for old text
        // can never overwrite the results for the current text.
        private CancellationTokenSource _searchCts = new CancellationTokenSource();

        // True once the user presses Up/Down. From then on, results that arrive late
        // must not steal the highlight back to the first row.
        private bool _userNavigated;

        // Latency measurement (Phase 6). Restarted on every keystroke.
        private readonly Stopwatch _queryTimer = new Stopwatch();
        private double _appsMilliseconds;

        // The footer note from the last file search ("Everything not installed..."), kept so
        // it can come back after a "Press Enter again" prompt goes away.
        private string _engineNote = string.Empty;
        private string _hotkeyFallbackNote = string.Empty;
        private readonly ClipboardHistoryService _clipboardHistory;

        /// <summary>Set by the window so the window switcher excludes wSpot itself.</summary>
        public Func<IntPtr?>? SelfWindowHandleProvider { get; set; }

        /// <summary>Set by the window (or tests) to list open windows for the 'w ' switcher.</summary>
        public Func<List<OpenWindowInfo>>? OpenWindowsProvider { get; set; }

        public ClipboardHistoryService ClipboardHistory => _clipboardHistory;

        // Set after the first Enter on a command that needs confirming.
        private string? _pendingConfirmKey;
        private DateTime _pendingConfirmUntilUtc;

        private ActivePanelMode _activeMode = ActivePanelMode.Launcher;
        public ActivePanelMode ActiveMode
        {
            get => _activeMode;
            private set
            {
                if (_activeMode == value) return;
                _activeMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsLauncherMode));
                OnPropertyChanged(nameof(IsTerminalMode));
                OnPropertyChanged(nameof(IsAiMode));
                OnPropertyChanged(nameof(IsPinned));
                OnPropertyChanged(nameof(ShowEmptyLauncherFooter));
                OnPropertyChanged(nameof(ShowLauncherStatusBar));
            }
        }

        public bool IsLauncherMode => _activeMode == ActivePanelMode.Launcher;
        public bool IsTerminalMode => _activeMode == ActivePanelMode.Terminal;
        public bool IsAiMode => _activeMode == ActivePanelMode.Ai;
        public bool ShowEmptyLauncherFooter => IsLauncherMode && SearchText.Length == 0;
        public bool ShowLauncherStatusBar => IsLauncherMode && !string.IsNullOrEmpty(StatusMessage);

        // Pin defaults: inline Terminal ('>') and inline AI ('?') stay pinned open by default
        // so clicking another window doesn't dismiss active output/chats; normal Launcher hides
        // on click-outside unless the user pins it explicitly with Ctrl+P.
        private bool _isLauncherPinned;
        private bool _isTerminalPinned = true;
        private bool _isAiPinned = true;

        public bool IsPinned
        {
            get => _activeMode switch
            {
                ActivePanelMode.Terminal => _isTerminalPinned,
                ActivePanelMode.Ai => _isAiPinned,
                _ => _isLauncherPinned
            };
            set
            {
                if (IsPinned == value) return;
                switch (_activeMode)
                {
                    case ActivePanelMode.Terminal: _isTerminalPinned = value; break;
                    case ActivePanelMode.Ai: _isAiPinned = value; break;
                    default: _isLauncherPinned = value; break;
                }
                OnPropertyChanged();
            }
        }

        public void TogglePin() => IsPinned = !IsPinned;

        /// <summary>
        /// Decides what Ctrl+Space should do:
        /// - Hidden -> Show clean launcher
        /// - Visible, pinned, and behind another app -> Bring to front keeping the active session
        /// - Otherwise (unpinned or already focused) -> Hide
        /// </summary>
        public static WindowHotkeyAction ResolveHotkeyAction(bool isVisible, bool isPinned, bool isFocused)
        {
            if (!isVisible) return WindowHotkeyAction.Show;
            if (isPinned && !isFocused) return WindowHotkeyAction.BringToFront;
            return WindowHotkeyAction.Hide;
        }

        public string InlinePlaceholderText
        {
            get
            {
                if (IsTerminalMode)
                    return InlineTerminal.HasEntries ? "next command" : "run a command (cd, ipconfig, git status…)";
                if (IsAiMode)
                    return InlineAi.HasMessages ? "ask a follow-up" : "ask anything or find a file…";
                return "Search apps, files, paths, settings, or ask AI...";
            }
        }

        public bool ShowInlinePlaceholder
        {
            get
            {
                if (IsLauncherMode) return SearchText.Length == 0;
                ParsedQuery parsed = QueryModeParser.Parse(SearchText);
                return parsed.InnerQuery.Length == 0;
            }
        }

        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (_searchText == value) return;
                _searchText = value;
                OnPropertyChanged();
                OnSearchTextChanged();
                OnPropertyChanged(nameof(ShowEmptyLauncherFooter));
                OnPropertyChanged(nameof(ShowInlinePlaceholder));
                OnPropertyChanged(nameof(InlinePlaceholderText));
            }
        }

        public ObservableCollection<ResultItem> Results { get; } = new ObservableCollection<ResultItem>();

        private ResultItem? _selectedResult;
        public ResultItem? SelectedResult
        {
            get => _selectedResult;
            set { _selectedResult = value; OnPropertyChanged(); }
        }

        // One line of small grey text under the list: which engine is searching
        // files when it isn't Everything, a "Press Enter again" prompt, or why the
        // last launch failed.
        private string _statusMessage = string.Empty;
        public string StatusMessage
        {
            get => _statusMessage;
            private set
            {
                if (_statusMessage == value) return;
                _statusMessage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowLauncherStatusBar));
            }
        }

        // Small grey heading above the list. "Frequently used" while the box is empty.
        private string _listHeader = string.Empty;
        public string ListHeader
        {
            get => _listHeader;
            private set
            {
                if (_listHeader == value) return;
                _listHeader = value;
                OnPropertyChanged();
            }
        }

        public RelayCommand LaunchCommand { get; }

        /// <summary>Ctrl+Enter: open the folder that holds the selected file, folder or app.</summary>
        public RelayCommand RevealCommand { get; }

        /// <summary>
        /// Set by the window: puts text on the clipboard. The ViewModel doesn't call
        /// the Clipboard class itself, which keeps it free of window-specific code.
        /// </summary>
        public Action<string>? CopyToClipboard { get; set; }

        /// <summary>Set by the window: fetches the Windows icon for an app or file (see IconProvider).</summary>
        public Func<AppEntry, Task<ImageSource?>>? IconLoader { get; set; }

        /// <summary>Raised when opening the wSpot Settings Window.</summary>
        public Action? OpenSettingsRequested { get; set; }

        /// <summary>Persistent inline Terminal session displayed directly inside MainWindow when typing '&gt;'.</summary>
        public TerminalViewModel InlineTerminal { get; }

        /// <summary>Persistent inline AI session displayed directly inside MainWindow when typing '?' or 'ai '.</summary>
        public AiChatViewModel InlineAi { get; }

        /// <summary>Raised when the window should move the search box caret to the end (e.g. after resetting to '&gt; ' or '? ').</summary>
        public Action? CaretToEndRequested { get; set; }

        public AiService AiServiceInstance => _aiService;
        public FileSearchService FileSearchInstance => _fileSearch;

        /// <summary>Raised after something launched successfully, so the window can hide itself.</summary>
        public event Action? CloseRequested;

        public event PropertyChangedEventHandler? PropertyChanged;

        public MainViewModel(AppDatabase database, ClipboardHistoryService? clipboardHistory = null)
        {
            _database = database;
            _clipboardHistory = clipboardHistory ?? new ClipboardHistoryService();
            _allApps = _database.GetAllApps(); // loaded once, not re-queried per keystroke

            _commands = QuickCommandCatalog.Create();
            _commands.Add(CreateClearHistoryCommand());
            _commands.Add(CreateOpenSettingsCommand());
            _commands.Add(CreateOpenTerminalCommand());
            _settingsEntries = SettingsCatalog.Create();
            _commands.AddRange(_settingsEntries);

            try
            {
                _database.PruneUsage(DateTime.UtcNow.AddDays(-UsageRetentionDays));
                _usage = _database.GetAllUsage();
            }
            catch (Exception)
            {
                // A damaged stats table must never stop the launcher from starting:
                // it simply starts with no history.
            }

            // Load persistent AI settings
            string? savedKey = _database.GetSetting("gemini_api_key");
            if (!string.IsNullOrWhiteSpace(savedKey))
                _aiService.GeminiApiKey = savedKey;

            string? savedProvider = _database.GetSetting("ai_provider");
            if (Enum.TryParse<AiProvider>(savedProvider, out var p))
                _aiService.Provider = p;

            string? savedGeminiModel = _database.GetSetting("gemini_model");
            if (!string.IsNullOrWhiteSpace(savedGeminiModel))
                _aiService.GeminiModelName = savedGeminiModel;

            string? savedOllamaModel = _database.GetSetting("ollama_model");
            if (!string.IsNullOrWhiteSpace(savedOllamaModel))
                _aiService.OllamaModelName = savedOllamaModel;

            _aiService.TimeoutSeconds = AppSettingsService.LoadAiTimeoutSeconds(_database);

            var extraFolders = AppSettingsService.LoadFolderList(_database, AppSettingsService.ExtraFoldersKey);
            var excludedFolders = AppSettingsService.LoadFolderList(_database, AppSettingsService.ExcludedFoldersKey);
            int searchDepth = AppSettingsService.LoadSearchDepth(_database);
            _fileSearch.UpdateFolderPreferences(extraFolders, excludedFolders, searchDepth);

            InlineTerminal = new TerminalViewModel();
            InlineTerminal.CloseLauncherRequested = () => CloseRequested?.Invoke();
            InlineTerminal.CopyToClipboard = text => CopyToClipboard?.Invoke(text);
            InlineTerminal.Entries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(InlinePlaceholderText));

            InlineAi = new AiChatViewModel(_aiService, _database, _fileSearch, autoWarmUp: false);
            InlineAi.CopyToClipboard = text => CopyToClipboard?.Invoke(text);
            InlineAi.Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(InlinePlaceholderText));

            LaunchCommand = new RelayCommand(_ => HandleEnterKey());
            RevealCommand = new RelayCommand(_ => HandleCtrlEnterKey());

            _fileSearch.WarmUp();
            _ = Task.Run(async () =>
            {
                await _aiService.WarmUpAsync();
                App.Current?.Dispatcher?.Invoke(() =>
                {
                    InlineAi.SyncProviderState();
                    if (IsLauncherMode && !string.IsNullOrWhiteSpace(SearchText))
                        ShowResults(SearchText.Trim(), keepUnmatchedFiles: true);
                });
            });
        }

        /// <summary>Sets a gentle notice when Ctrl+Space was taken and a fallback hotkey is active.</summary>
        public void SetHotkeyFallbackNote(string note)
        {
            _hotkeyFallbackNote = note ?? string.Empty;
            if (string.IsNullOrEmpty(StatusMessage) && !string.IsNullOrEmpty(_hotkeyFallbackNote))
                StatusMessage = _hotkeyFallbackNote;
        }

        /// <summary>Called by the window just before it appears, so the empty box shows up-to-date suggestions.</summary>
        public void OnWindowShown()
        {
            if (!_aiService.IsAiAvailable)
                _ = _aiService.WarmUpAsync();

            _ = RefreshSystemStateAsync();

            if (SearchText.Trim().Length == 0)
            {
                ActiveMode = ActivePanelMode.Launcher;
                if (!string.IsNullOrEmpty(_hotkeyFallbackNote))
                    StatusMessage = _hotkeyFallbackNote;
                ShowSuggestions();
            }
        }

        public void OpenInlineMode(ActivePanelMode mode)
        {
            SearchText = mode switch
            {
                ActivePanelMode.Terminal => "> ",
                ActivePanelMode.Ai => "? ",
                _ => string.Empty
            };
            CaretToEndRequested?.Invoke();
        }

        private async Task RefreshSystemStateAsync()
        {
            if (Interlocked.CompareExchange(ref _isRefreshingSystemState, 1, 0) != 0)
                return;

            try
            {
                SystemLiveState state = await Task.Run(SystemToggles.ReadLiveStateAsync).ConfigureAwait(false);
                var dispatcher = App.Current?.Dispatcher;
                if (dispatcher is null)
                {
                    SettingsCatalog.ApplyLiveState(_settingsEntries, state);
                    return;
                }

                dispatcher.Invoke(() =>
                {
                    SettingsCatalog.ApplyLiveState(_settingsEntries, state);
                    if (SearchText.Trim().Length > 0 && Results.Any(r => r.Entry.Kind == ResultKind.Setting))
                        ShowResults(SearchText.Trim(), keepUnmatchedFiles: true);
                });
            }
            catch
            {
                // Live state badges are best-effort; never interrupt searching.
            }
            finally
            {
                Interlocked.Exchange(ref _isRefreshingSystemState, 0);
            }
        }

        /// <summary>Moves the highlight by one row (-1 = up, +1 = down). Called from the window's key handler.</summary>
        public void MoveSelection(int direction)
        {
            if (Results.Count == 0) return;

            ClearPendingConfirmation();

            int currentIndex = SelectedResult is null ? -1 : Results.IndexOf(SelectedResult);
            int newIndex = Math.Max(0, Math.Min(Results.Count - 1, currentIndex + direction));

            _userNavigated = true;
            SelectedResult = Results[newIndex];
        }

        private void OnSearchTextChanged()
        {
            // Whatever search was still running for the previous text is now out of date.
            _searchCts.Cancel();
            _searchCts = new CancellationTokenSource();

            _userNavigated = false;
            ClearPendingConfirmation();

            // Only trim leading whitespace so trailing spaces after single-letter prefixes
            // like "s ", "w ", "f ", "a " reach QueryModeParser intact.
            string query = SearchText.TrimStart();

            if (query.Trim().Length == 0)
            {
                ActiveMode = ActivePanelMode.Launcher;
                _fileCandidates = new List<AppEntry>();
                _engineNote = string.Empty;
                StatusMessage = string.Empty;
                ShowSuggestions();
                return;
            }

            ParsedQuery parsed = QueryModeParser.Parse(query);

            // '>' opens the persistent inline Terminal panel right below the search bar.
            if (parsed.Mode == QueryMode.Shell)
            {
                ActiveMode = ActivePanelMode.Terminal;
                _fileCandidates = new List<AppEntry>();
                _engineNote = string.Empty;
                ListHeader = string.Empty;
                StatusMessage = string.Empty;
                Results.Clear();
                SelectedResult = null;
                return;
            }

            // '?' or 'ai ' opens the persistent inline AI panel right below the search bar.
            if (parsed.Mode == QueryMode.Ai)
            {
                ActiveMode = ActivePanelMode.Ai;
                _fileCandidates = new List<AppEntry>();
                _engineNote = string.Empty;
                ListHeader = string.Empty;
                StatusMessage = string.Empty;
                Results.Clear();
                SelectedResult = null;
                return;
            }

            ActiveMode = ActivePanelMode.Launcher;
            ListHeader = parsed.Mode switch
            {
                QueryMode.FilesOnly => "Files & Folders  (f)",
                QueryMode.AppsOnly => "Apps  (a)",
                QueryMode.SettingsOnly => "Settings & Toggles  (s)",
                QueryMode.Windows => "Open Windows  (w)",
                QueryMode.Clipboard => "Clipboard History  (cb)",
                QueryMode.Calculator => "Calculator & Quick Tools  (=)",
                _ => string.Empty
            };
            _queryTimer.Restart();

            bool isDirectPath = DirectPathResolver.LooksLikePath(DirectPathResolver.NormalizeCandidate(parsed.InnerQuery));
            bool wantsFiles = !isDirectPath && (parsed.Mode == QueryMode.All || parsed.Mode == QueryMode.FilesOnly);
            if (!wantsFiles || parsed.InnerQuery.Length < MinFileQueryLength)
                _fileCandidates = new List<AppEntry>();

            // Step 1, instant: apps, commands, a calculation, windows, clipboard, shell, plus cached files.
            ShowResults(query, keepUnmatchedFiles: false);
            _appsMilliseconds = _queryTimer.Elapsed.TotalMilliseconds;

            // Step 2, in the background: ask for files and folders when mode allows it.
            if (wantsFiles && parsed.InnerQuery.Length >= MinFileQueryLength)
                _ = SearchFilesAsync(parsed.InnerQuery, _searchCts.Token, query);
            else
                LogSearch(query.Length, _appsMilliseconds, null, parsed.Mode.ToString().ToLowerInvariant(), Results.Count);
        }

        private async Task SearchFilesAsync(string fileQuery, CancellationToken token, string fullQuery)
        {
            try
            {
                // Debounce: if the user types again during this pause, the token is
                // cancelled and this method ends here without searching anything.
                await Task.Delay(FileSearchDebounceMilliseconds, token);

                FileSearchResult result = await _fileSearch.SearchAsync(fileQuery, token);
                token.ThrowIfCancellationRequested();

                // Build file/folder candidate objects off the UI thread so large batches never stall rendering.
                var candidates = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    var list = new List<AppEntry>(result.Files.Count + result.Folders.Count);
                    foreach (string path in result.Files)
                        list.Add(CreateFileEntry(path));
                    foreach (string path in result.Folders)
                        list.Add(CreateFolderEntry(path));
                    return list;
                }, token);

                token.ThrowIfCancellationRequested();

                // Back on the UI thread with ready-to-rank entries.
                _fileCandidates = candidates;

                _engineNote = result.Note;
                if (_pendingConfirmKey is null)
                    StatusMessage = result.Note;

                ShowResults(fullQuery, keepUnmatchedFiles: true);

                string engineLabel = string.IsNullOrEmpty(result.EngineName)
                    ? result.Source.ToString()
                    : result.EngineName;

                LogSearch(fileQuery.Length, _appsMilliseconds, _queryTimer.Elapsed.TotalMilliseconds,
                          engineLabel, Results.Count);
            }
            catch (OperationCanceledException)
            {
                // The user typed something else; a newer search has taken over.
            }
            catch (Exception ex)
            {
                StatusMessage = "File search failed: " + ex.Message;
            }
        }

        /// <summary>Ranks everything against the query (see ResultRanker) and shows the result.</summary>
        private void ShowResults(string query, bool keepUnmatchedFiles)
        {
            ParsedQuery parsed = QueryModeParser.Parse(query);

            if (parsed.Mode == QueryMode.Windows)
            {
                ShowOpenWindowResults(parsed.InnerQuery);
                return;
            }

            if (parsed.Mode == QueryMode.Clipboard)
            {
                ShowClipboardResults(parsed.InnerQuery);
                return;
            }

            if (parsed.Mode == QueryMode.Calculator && parsed.InnerQuery.Length == 0)
            {
                StatusMessage = "Examples: 2+2*5  •  10 km to miles  •  255 to hex  •  ts  •  #FF5733";
                ReplaceResults(new List<RankedResult>(), selectFirst: false);
                return;
            }

            if ((parsed.Mode == QueryMode.FilesOnly || parsed.Mode == QueryMode.AppsOnly) && parsed.InnerQuery.Length == 0)
            {
                StatusMessage = parsed.Mode == QueryMode.FilesOnly
                    ? "Type at least 2 letters after 'f ' to search files and folders."
                    : "Type an app name after 'a ' to search installed apps.";
                ReplaceResults(new List<RankedResult>(), selectFirst: false);
                return;
            }

            // Direct filesystem path (e.g. C:\Users\name\Pictures\Camera Roll, %APPDATA%, ~)
            // UNC network paths (\\server\share) are resolved asynchronously off the UI thread so
            // an unreachable server can never freeze wSpot while typing.
            if ((parsed.Mode == QueryMode.All || parsed.Mode == QueryMode.FilesOnly) && parsed.InnerQuery.Length > 0)
            {
                string normalizedCandidate = DirectPathResolver.NormalizeCandidate(parsed.InnerQuery);
                if (DirectPathResolver.IsUncPath(normalizedCandidate))
                {
                    StatusMessage = $"Checking network path: {normalizedCandidate}...";
                    ReplaceResults(new List<RankedResult>(), selectFirst: false);
                    _ = ResolveUncPathAsync(parsed.InnerQuery, _searchCts.Token);
                    return;
                }

                if (DirectPathResolver.TryResolve(parsed.InnerQuery, out AppEntry? directPathEntry, out string? missingPath) &&
                    directPathEntry is not null)
                {
                    StatusMessage = directPathEntry.Kind == ResultKind.Folder
                        ? $"Direct path • Enter to open folder: {directPathEntry.TargetPath}"
                        : $"Direct path • Enter to open: {directPathEntry.TargetPath}";
                    ReplaceResults(new List<RankedResult> { new RankedResult(directPathEntry, 120_000, null) }, selectFirst: true);
                    return;
                }

                if (missingPath is not null)
                {
                    StatusMessage = $"Path not found: {missingPath}";
                    ReplaceResults(new List<RankedResult>(), selectFirst: false);
                    return;
                }
            }

            if (parsed.Mode == QueryMode.SettingsOnly)
            {
                StatusMessage = "Settings & Toggles • Type to filter (e.g. s wifi, s dark, s bt)";
            }

            var directCommands = parsed.Mode == QueryMode.All ? GetAiCommands(query) : new List<AppEntry>();
            if (directCommands.Count > 0)
            {
                var directRanked = directCommands.Select(c => new RankedResult(c, 100_000, null)).ToList();
                ReplaceResults(directRanked, selectFirst: true);
                return;
            }

            AppEntry? aiEntry = null;
            if (parsed.Mode == QueryMode.All && _aiService.IsAiAvailable)
            {
                aiEntry = _aiService.CreateAiEntry(query, turnCount: InlineAi.Messages.Count / 2);
            }

            string rankQuery = parsed.Mode == QueryMode.All ? query : parsed.InnerQuery;
            List<RankedResult> ranked = ResultRanker.Rank(
                rankQuery, _allApps, _commands, _fileCandidates, keepUnmatchedFiles, _usage, DateTime.UtcNow, aiEntry, parsed.Mode);

            // Quick prefix helpers (f / a / s / w / cb / =)
            if (parsed.Mode == QueryMode.All)
            {
                StatusMessage = _pendingConfirmKey is null ? _engineNote : StatusMessage;
            }

            ReplaceResults(ranked, selectFirst: true);
        }

        private void ShowOpenWindowResults(string filter)
        {
            List<OpenWindowInfo> windows = OpenWindowsProvider?.Invoke()
                ?? WindowSwitcherService.GetOpenWindows(SelfWindowHandleProvider?.Invoke());

            var rows = new List<RankedResult>();
            foreach (var win in windows)
            {
                int score = 100;
                int[]? indices = null;

                if (filter.Length > 0)
                {
                    int? titleScore = FuzzyMatcher.Score(filter, win.Title);
                    int? procScore = string.IsNullOrEmpty(win.ProcessName) ? null : FuzzyMatcher.Score(filter, win.ProcessName);
                    int best = Math.Max(titleScore ?? -1, procScore ?? -1);
                    if (best < ResultRanker.MinFuzzyScore) continue;
                    score = best;
                    indices = titleScore.HasValue ? FuzzyMatcher.MatchedIndices(filter, win.Title) : null;
                }

                var entry = new AppEntry
                {
                    Kind = ResultKind.Window,
                    Name = win.Title,
                    Description = string.IsNullOrWhiteSpace(win.ProcessName) ? "Open window • Enter to switch" : $"{win.ProcessName} • Enter to switch",
                    TargetPath = win.Handle.ToString(),
                    TrackUsage = false,
                    Run = () =>
                    {
                        WindowSwitcherService.SwitchTo(win.Handle);
                        return null;
                    }
                };
                rows.Add(new RankedResult(entry, score, indices));
            }

            StatusMessage = rows.Count == 0
                ? (filter.Length == 0 ? "No open windows found." : $"No open windows match \"{filter}\".")
                : $"{rows.Count} open window(s) • Enter to bring to front";

            ReplaceResults(rows.OrderByDescending(r => r.Score).Take(20).ToList(), selectFirst: true);
        }

        private void ShowClipboardResults(string filter)
        {
            var clips = _clipboardHistory.GetClips(filter);
            var rows = new List<RankedResult>();

            foreach (var clip in clips.Take(25))
            {
                string preview = clip.Text.Replace("\r\n", " ↵ ").Replace("\n", " ↵ ").Replace("\r", " ↵ ").Trim();
                if (preview.Length > 120)
                    preview = preview.Substring(0, 117) + "...";

                string captured = clip.Text;
                var entry = new AppEntry
                {
                    Kind = ResultKind.Clipboard,
                    Name = preview,
                    Description = $"Copied {clip.CopiedAt:HH:mm:ss} • {clip.Text.Length} chars • Enter to copy",
                    TargetPath = string.Empty,
                    TrackUsage = false,
                    Run = () => CopyResult(captured)
                };
                rows.Add(new RankedResult(entry, 100, null));
            }

            if (_clipboardHistory.Count > 0 && filter.Length == 0)
            {
                rows.Add(new RankedResult(new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = "Clear clipboard history",
                    Description = $"Removes {_clipboardHistory.Count} saved clip(s) from memory",
                    TrackUsage = false,
                    Run = () =>
                    {
                        _clipboardHistory.Clear();
                        StatusMessage = "Clipboard history cleared.";
                        return null;
                    }
                }, 1, null));
            }

            StatusMessage = clips.Count == 0
                ? (filter.Length == 0 ? "Clipboard history is empty. Copy some text and press cb again." : $"No saved clips match \"{filter}\".")
                : "In-memory only (not saved to disk) • Enter to copy selected clip";

            ReplaceResults(rows, selectFirst: true);
        }

        private async Task ResolveUncPathAsync(string rawQuery, CancellationToken token)
        {
            try
            {
                await Task.Delay(120, token);
                var (ok, entry, missing) = await Task.Run(() =>
                {
                    bool found = DirectPathResolver.TryResolve(rawQuery, out AppEntry? resolved, out string? miss);
                    return (found, resolved, miss);
                }, token);

                token.ThrowIfCancellationRequested();

                if (ok && entry is not null)
                {
                    StatusMessage = entry.Kind == ResultKind.Folder
                        ? $"Direct path • Enter to open folder: {entry.TargetPath}"
                        : $"Direct path • Enter to open: {entry.TargetPath}";
                    ReplaceResults(new List<RankedResult> { new RankedResult(entry, 120_000, null) }, selectFirst: true);
                }
                else if (missing is not null)
                {
                    StatusMessage = $"Network path not found or unreachable: {missing}";
                    ReplaceResults(new List<RankedResult>(), selectFirst: false);
                }
            }
            catch (OperationCanceledException)
            {
                // Newer keystroke cancelled this lookup.
            }
            catch (Exception ex)
            {
                StatusMessage = $"Could not check network path: {ex.Message}";
            }
        }

        private List<AppEntry> GetAiCommands(string query)
        {
            var list = new List<AppEntry>();
            string lower = query.Trim().ToLowerInvariant();

            if (lower.Equals("ai", StringComparison.OrdinalIgnoreCase) ||
                lower.Equals("chat", StringComparison.OrdinalIgnoreCase) ||
                lower.StartsWith("ai-chat", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = "Open Inline AI Assistant",
                    Description = "Ask Gemini or local Ollama right inside wSpot (same as typing '? ')",
                    KeepOpenAfterRun = true,
                    TrackUsage = false,
                    Run = () =>
                    {
                        OpenInlineMode(ActivePanelMode.Ai);
                        return null;
                    }
                });
            }

            if (lower.StartsWith("ai-key"))
            {
                string keyPart = query.Trim().Length > 6 ? query.Trim().Substring(6).Trim() : string.Empty;
                if (!string.IsNullOrEmpty(keyPart))
                {
                    string masked = keyPart.Length > 10
                        ? $"{keyPart.Substring(0, 4)}•••{keyPart.Substring(keyPart.Length - 3)}"
                        : "••••••";
                    list.Add(new AppEntry
                    {
                        Kind = ResultKind.Command,
                        Name = $"Save Gemini API Key ({masked})",
                        Description = "Press Enter to encrypt and save this API key locally (DPAPI)",
                        TrackUsage = false,
                        Run = () =>
                        {
                            _database.SetSetting("gemini_api_key", keyPart);
                            _aiService.GeminiApiKey = keyPart;
                            InlineAi.SyncProviderState();
                            StatusMessage = "Gemini API key saved securely (DPAPI)! Cloud AI active with local Ollama backup.";
                            SearchText = string.Empty;
                            return null;
                        }
                    });
                }
                else
                {
                    string statusDesc = !string.IsNullOrWhiteSpace(_aiService.GeminiApiKey)
                        ? "API key is configured. Type 'ai-key <new-key>' to change it."
                        : "Type 'ai-key <YOUR_KEY>' to configure your free Gemini API key.";
                    list.Add(new AppEntry
                    {
                        Kind = ResultKind.Command,
                        Name = "Set Gemini API Key",
                        Description = statusDesc,
                        TrackUsage = false,
                        Run = () =>
                        {
                            StatusMessage = "Type 'ai-key YOUR_API_KEY' in the search bar and press Enter.";
                            return null;
                        }
                    });
                }
            }

            if (lower.StartsWith("ai-model") || lower.StartsWith("ai-provider"))
            {
                list.Add(new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = "Switch AI to: Auto (Gemini Cloud + Ollama Local Backup)",
                    Description = _aiService.Provider == AiProvider.Auto ? "[ACTIVE] Uses Gemini online, falls back to Ollama" : "Uses Gemini online, falls back to Ollama",
                    TrackUsage = false,
                    Run = () =>
                    {
                        _aiService.Provider = AiProvider.Auto;
                        _database.SetSetting("ai_provider", "Auto");
                        InlineAi.SyncProviderState();
                        StatusMessage = "AI mode set to Auto (Gemini Cloud with Ollama backup).";
                        SearchText = string.Empty;
                        return null;
                    }
                });

                foreach (var gem in AiService.GeminiModelCatalog)
                {
                    bool isActive = _aiService.Provider == AiProvider.Gemini &&
                        string.Equals(_aiService.GeminiModelName, gem.Id, StringComparison.OrdinalIgnoreCase);
                    var captured = gem;
                    list.Add(new AppEntry
                    {
                        Kind = ResultKind.Command,
                        Name = $"Switch AI to: {captured.DisplayName} (Cloud)",
                        Description = isActive ? $"[ACTIVE] {captured.Description}" : captured.Description,
                        TrackUsage = false,
                        Run = () =>
                        {
                            _aiService.Provider = AiProvider.Gemini;
                            _aiService.GeminiModelName = captured.Id;
                            _database.SetSetting("ai_provider", "Gemini");
                            _database.SetSetting("gemini_model", captured.Id);
                            InlineAi.SyncProviderState();
                            StatusMessage = $"Switched to {captured.DisplayName}.";
                            SearchText = string.Empty;
                            return null;
                        }
                    });
                }

                list.Add(new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = $"Switch AI to: Ollama ({_aiService.OllamaModelName}) (Local)",
                    Description = _aiService.Provider == AiProvider.Ollama ? "[ACTIVE] 100% offline, runs entirely on your PC" : "100% offline, runs entirely on your PC",
                    TrackUsage = false,
                    Run = () =>
                    {
                        _aiService.Provider = AiProvider.Ollama;
                        _database.SetSetting("ai_provider", "Ollama");
                        InlineAi.SyncProviderState();
                        StatusMessage = $"Switched to local Ollama ({_aiService.OllamaModelName}).";
                        SearchText = string.Empty;
                        return null;
                    }
                });
            }

            if (lower.StartsWith("ai-clear") || lower.StartsWith("clear-chat"))
            {
                list.Add(new AppEntry
                {
                    Kind = ResultKind.Command,
                    Name = "Clear AI Chat History",
                    Description = $"Clears {InlineAi.Messages.Count / 2} conversation turn(s) so next prompt starts fresh.",
                    TrackUsage = false,
                    Run = () =>
                    {
                        InlineAi.ClearChat();
                        StatusMessage = "AI conversation history cleared.";
                        SearchText = string.Empty;
                        return null;
                    }
                });
            }

            return list;
        }

        /// <summary>
        /// What the empty box shows: the things the user launches most. None of them is
        /// highlighted, so Ctrl+Space followed by a stray Enter launches nothing; Down
        /// picks the first one.
        /// </summary>
        private void ShowSuggestions()
        {
            List<AppEntry> suggestions = ResultRanker.Suggest(
                _allApps, _commands, _usage, DateTime.UtcNow, SuggestionItemExists, SuggestionCount);

            ListHeader = suggestions.Count > 0 ? "Frequently used" : string.Empty;

            List<RankedResult> rows = suggestions.Select(s => new RankedResult(s, 0, null)).ToList();
            ReplaceResults(rows, selectFirst: false);
        }

        private static bool SuggestionItemExists(string path) =>
            path.StartsWith(@"\\", StringComparison.Ordinal) || File.Exists(path) || Directory.Exists(path);

        private void ReplaceResults(List<RankedResult> ranked, bool selectFirst)
        {
            // Remember what the user had highlighted, but only if they moved it themselves.
            ResultItem? previous = _userNavigated ? SelectedResult : null;

            Results.Clear(); // the ListBox reports "nothing selected" back to SelectedResult here

            var items = new List<ResultItem>(ranked.Count);

            foreach (RankedResult row in ranked)
            {
                var item = new ResultItem(row.Entry, row.MatchedIndices);
                items.Add(item);
                Results.Add(item);
            }

            ResultItem? toSelect = null;

            if (previous is not null)
            {
                AppEntry wanted = previous.Entry;
                toSelect = items.FirstOrDefault(i => IsSameResult(i.Entry, wanted));
            }

            SelectedResult = toSelect ?? (selectFirst ? items.FirstOrDefault() : null);

            // Icons arrive a moment later and fill themselves in. Cached ones are set at once.
            foreach (ResultItem item in items)
                _ = LoadIconAsync(item);
        }

        private async Task LoadIconAsync(ResultItem item)
        {
            if (IconLoader is null) return;

            try
            {
                ImageSource? icon = await IconLoader(item.Entry); // resumes on the UI thread
                if (icon is not null)
                    item.SetIcon(icon);
            }
            catch (Exception)
            {
                // An icon is decoration. A row without one still works.
            }
        }

        // Entries are rebuilt on every search, so two entries for the same file are
        // different objects. Compare by content, not by reference.
        private static bool IsSameResult(AppEntry a, AppEntry b) =>
            a.Kind == b.Kind
            && string.Equals(a.TargetPath, b.TargetPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

        private static AppEntry CreateFolderEntry(string path) => new AppEntry
        {
            Kind = ResultKind.Folder,
            Name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            TargetPath = path
        };

        private static AppEntry CreateFileEntry(string path)
        {
            string extension = Path.GetExtension(path);

            if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return new AppEntry
                {
                    Kind = ResultKind.App,
                    Name = Path.GetFileNameWithoutExtension(path),
                    TargetPath = path
                };
            }

            return new AppEntry
            {
                Kind = ResultKind.File,
                Name = Path.GetFileName(path),
                TargetPath = path
            };
        }

        // ----- inline panel keyboard actions -----

        public void HandleEnterKey()
        {
            if (IsTerminalMode)
            {
                SubmitInlineTerminalCommand();
                return;
            }

            if (IsAiMode)
            {
                SubmitInlineAiPrompt();
                return;
            }

            LaunchSelected();
        }

        public void HandleCtrlEnterKey()
        {
            if (IsTerminalMode)
            {
                OpenExternalTerminalFromSearch();
                return;
            }

            if (IsAiMode)
            {
                OpenAiBrowserFromSearch();
                return;
            }

            RevealSelected();
        }

        public void SubmitInlineTerminalCommand()
        {
            ParsedQuery parsed = QueryModeParser.Parse(SearchText);
            string command = parsed.InnerQuery;
            if (command.Length == 0) return;

            if (InlineTerminal.IsRunning)
            {
                InlineTerminal.StatusText = "A command is still running — press Ctrl+C to stop it.";
                return;
            }

            SearchText = "> ";
            CaretToEndRequested?.Invoke();
            _ = InlineTerminal.ExecuteCommandAsync(command);
        }

        public void SubmitInlineAiPrompt()
        {
            ParsedQuery parsed = QueryModeParser.Parse(SearchText);
            string prompt = parsed.InnerQuery;
            if (prompt.Length == 0) return;

            if (InlineAi.IsBusy)
            {
                InlineAi.StatusText = "Still answering — wait or start a new chat with Ctrl+N.";
                return;
            }

            SearchText = "? ";
            CaretToEndRequested?.Invoke();
            _ = InlineAi.StartNewOrContinueChatAsync(prompt);
        }

        public void HandleTerminalHistory(int direction)
        {
            string? next = direction < 0 ? InlineTerminal.HistoryUpText() : InlineTerminal.HistoryDownText();
            if (next is null) return;
            SearchText = "> " + next;
            CaretToEndRequested?.Invoke();
        }

        public void OpenExternalTerminalFromSearch()
        {
            ParsedQuery parsed = QueryModeParser.Parse(SearchText);
            string pending = parsed.Mode == QueryMode.Shell ? parsed.InnerQuery : string.Empty;
            if (InlineTerminal.OpenExternal(pending))
            {
                CloseRequested?.Invoke();
            }
        }

        public void OpenAiBrowserFromSearch()
        {
            ParsedQuery parsed = QueryModeParser.Parse(SearchText);
            string pending = parsed.Mode == QueryMode.Ai ? parsed.InnerQuery : string.Empty;
            InlineAi.OpenBrowserForCurrentTopic(pending);
            CloseRequested?.Invoke();
        }

        // ----- launching -----

        private void LaunchSelected()
        {
            if (SelectedResult is null) return;

            AppEntry entry = SelectedResult.Entry;

            // AI row handling: switches cleanly into the inline AI panel below the search bar.
            if (entry.Kind == ResultKind.AiResponse)
            {
                ParsedQuery parsedAi = QueryModeParser.Parse(SearchText);
                string clean = parsedAi.Mode == QueryMode.Ai
                    ? parsedAi.InnerQuery
                    : SearchText.TrimStart('?', ' ').Trim();
                if (clean.Length == 0) return;

                OpenInlineMode(ActivePanelMode.Ai);
                _ = InlineAi.StartNewOrContinueChatAsync(clean);
                return;
            }

            // Restart, Shut down, Sign out and Clear history need a second Enter.
            if (entry.RequiresConfirmation && !IsConfirmed(entry))
            {
                ArmConfirmation(entry);
                return;
            }

            if (entry.RunAsync is not null)
            {
                _ = RunAsyncActionAsync(entry);
                return;
            }

            string? error = Execute(entry);

            if (error is not null)
            {
                StatusMessage = error;
                return;
            }

            RecordUsage(entry);
            if (!entry.KeepOpenAfterRun)
                CloseRequested?.Invoke();
        }

        private async Task RunAsyncActionAsync(AppEntry entry)
        {
            if (Interlocked.CompareExchange(ref _isRunningAsyncAction, 1, 0) != 0)
                return;

            try
            {
                StatusMessage = $"Updating {entry.Name}...";
                (bool success, string message) result = await entry.RunAsync!();

                StatusMessage = result.message;
                if (result.success)
                {
                    RecordUsage(entry);
                    await RefreshSystemStateAsync();
                    if (!entry.KeepOpenAfterRun)
                        CloseRequested?.Invoke();
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Couldn't run \"{entry.Name}\": {ex.Message}";
            }
            finally
            {
                Interlocked.Exchange(ref _isRunningAsyncAction, 0);
            }
        }

        /// <summary>Does whatever the row means. Returns an error message, or null when it worked.</summary>
        private string? Execute(AppEntry entry)
        {
            if (entry.Kind == ResultKind.Calculator)
                return CopyResult(entry.TargetPath);

            if (entry.Run is not null)
            {
                try
                {
                    return entry.Run();
                }
                catch (Exception ex)
                {
                    return $"Couldn't run \"{entry.Name}\": {ex.Message}";
                }
            }

            return ProcessLauncher.TryLaunch(entry, out string? error)
                ? null
                : error ?? "Couldn't open that item.";
        }

        private string? CopyResult(string text)
        {
            if (CopyToClipboard is null)
                return "Copying isn't available.";

            try
            {
                CopyToClipboard(text);
                return null;
            }
            catch (Exception ex)
            {
                return "Couldn't copy to the clipboard: " + ex.Message;
            }
        }

        private void RevealSelected()
        {
            if (SelectedResult is null) return;
            RevealItem(SelectedResult);
        }

        public void RevealItem(ResultItem? item)
        {
            if (item is null) return;

            if (item.Entry.Kind == ResultKind.AiResponse)
            {
                ProcessLauncher.TryLaunch(new AppEntry
                {
                    Kind = ResultKind.WebSearch,
                    TargetPath = item.Entry.TargetPath
                }, out _);
                CloseRequested?.Invoke();
                return;
            }

            if (ProcessLauncher.TryReveal(item.Entry, out string? error))
                CloseRequested?.Invoke();
            else
                StatusMessage = error ?? "Couldn't show that item in its folder.";
        }

        public void CopyPath(ResultItem? item)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Entry.TargetPath)) return;

            CopyToClipboard?.Invoke(item.Entry.TargetPath);
            StatusMessage = $"Copied path to clipboard: {item.Entry.TargetPath}";
        }

        // ----- confirmation for risky commands -----
        // A MessageBox would take focus from the launcher window, which hides itself
        // as soon as it loses focus. So the confirmation is a second Enter, with a
        // prompt in the footer.

        private bool IsConfirmed(AppEntry entry) =>
            _pendingConfirmKey == entry.UsageKey && DateTime.UtcNow <= _pendingConfirmUntilUtc;

        private void ArmConfirmation(AppEntry entry)
        {
            _pendingConfirmKey = entry.UsageKey;
            _pendingConfirmUntilUtc = DateTime.UtcNow.AddSeconds(ConfirmWindowSeconds);
            StatusMessage = "Press Enter again to confirm: " + entry.Name;
        }

        private void ClearPendingConfirmation()
        {
            if (_pendingConfirmKey is null) return;

            _pendingConfirmKey = null;
            StatusMessage = _engineNote;
        }

        // ----- frecency (Phase 5) -----

        private void RecordUsage(AppEntry entry)
        {
            if (!entry.TrackUsage) return;

            _usage.TryGetValue(entry.UsageKey, out UsageRecord? existing);
            UsageRecord updated = FrecencyScorer.RecordLaunch(existing, entry, DateTime.UtcNow);

            _usage[updated.Key] = updated;

            try
            {
                _database.SaveUsage(updated);
            }
            catch (Exception)
            {
                // Losing one launch count isn't worth interrupting the launch with an error.
            }
        }

        // ----- built-in command that needs the database -----

        /// <summary>Replaces the in-memory app list safely after background Start Menu re-indexing.</summary>
        public void UpdateInstalledApps(List<AppEntry> freshApps)
        {
            _allApps = freshApps;
            if (SearchText.Trim().Length > 0)
                ShowResults(SearchText.Trim(), keepUnmatchedFiles: true);
            else
                ShowSuggestions();
        }

        private AppEntry CreateOpenSettingsCommand() => new AppEntry
        {
            Kind = ResultKind.Command,
            Name = "wSpot Settings",
            Description = "Configure hotkey, startup, folders, and AI options",
            Keywords = "preferences,hotkey,startup,tray,wspot settings,ai settings",
            TrackUsage = false,
            Run = () =>
            {
                OpenSettingsRequested?.Invoke();
                return null;
            }
        };

        private AppEntry CreateOpenTerminalCommand() => new AppEntry
        {
            Kind = ResultKind.Command,
            Name = "wSpot Terminal",
            Description = "Persistent inline PowerShell / CMD session with history & hand-off",
            Keywords = "shell,console,powershell,cmd,terminal,cli",
            KeepOpenAfterRun = true,
            TrackUsage = false,
            Run = () =>
            {
                OpenInlineMode(ActivePanelMode.Terminal);
                return null;
            }
        };

        private AppEntry CreateClearHistoryCommand() => new AppEntry
        {
            Kind = ResultKind.Command,
            Name = "Clear wSpot history",
            Description = "Forget which apps and files you open most",
            Keywords = "reset,forget,usage",
            RequiresConfirmation = true,
            TrackUsage = false,
            Run = ClearUsageHistory
        };

        private string? ClearUsageHistory()
        {
            try
            {
                _database.ClearUsage();
            }
            catch (Exception ex)
            {
                return "Couldn't clear the history: " + ex.Message;
            }

            _usage.Clear();
            return null;
        }

        // ----- latency log (Phase 6) -----

        private static void LogSearch(int queryLength, double appsMilliseconds, double? filesMilliseconds, string engine, int resultCount)
        {
            // On a worker thread, so a slow disk can never slow down typing.
            _ = Task.Run(() => SearchLog.Record(queryLength, appsMilliseconds, filesMilliseconds, engine, resultCount));
        }

        public void Dispose()
        {
            InlineTerminal.Dispose();
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
