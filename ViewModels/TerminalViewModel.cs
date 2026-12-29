using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using wSpot.Helpers;
using wSpot.Services;

namespace wSpot.ViewModels
{
    public class TerminalEntryItem : INotifyPropertyChanged
    {
        public string Command { get; set; } = string.Empty;
        public string WorkingDirectory { get; set; } = string.Empty;
        public ShellKind Shell { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.Now;

        private string _output = string.Empty;
        public string Output
        {
            get => _output;
            set
            {
                _output = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasOutput));
                OnPropertyChanged(nameof(ShowDoneNote));
            }
        }

        private int? _exitCode;
        public int? ExitCode
        {
            get => _exitCode;
            set
            {
                _exitCode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ExitLabel));
                OnPropertyChanged(nameof(ShowDoneNote));
            }
        }

        private bool _isRunning;
        public bool IsRunning
        {
            get => _isRunning;
            set
            {
                _isRunning = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ExitLabel));
                OnPropertyChanged(nameof(ShowDoneNote));
            }
        }

        private bool _openedExternally;
        public bool OpenedExternally
        {
            get => _openedExternally;
            set
            {
                _openedExternally = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ExitLabel));
                OnPropertyChanged(nameof(ShowDoneNote));
            }
        }

        public bool HasOutput => !string.IsNullOrEmpty(_output);
        public bool HasError => _exitCode.HasValue && _exitCode.Value != 0;
        public bool ShowDoneNote => !_isRunning && !_openedExternally && !HasOutput && _exitCode == 0;
        public string PromptPrefix => Shell == ShellKind.PowerShell ? "PS" : "CMD";
        public string DisplayPrompt => $"{WorkingDirectory}> {Command}";
        public string ExitLabel => _isRunning
            ? "running…"
            : (_openedExternally
                ? "real terminal"
                : (_exitCode.HasValue && _exitCode.Value != 0 ? $"exit {_exitCode}" : "Done"));

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }

    public class TerminalViewModel : INotifyPropertyChanged
    {
        private readonly TerminalService _terminal;
        private readonly List<string> _commandHistory = new List<string>();
        private int _historyIndex = -1;
        private CancellationTokenSource? _cts;

        public ObservableCollection<TerminalEntryItem> Entries { get; } = new ObservableCollection<TerminalEntryItem>();

        private string _inputText = string.Empty;
        public string InputText
        {
            get => _inputText;
            set { _inputText = value; OnPropertyChanged(); }
        }

        private bool _isRunning;
        public bool IsRunning
        {
            get => _isRunning;
            private set { _isRunning = value; OnPropertyChanged(); }
        }

        private string _currentDirectory;
        public string CurrentDirectory
        {
            get => _currentDirectory;
            private set { _currentDirectory = value; OnPropertyChanged(); OnPropertyChanged(nameof(PromptLabel)); }
        }

        private ShellKind _selectedShell = ShellKind.PowerShell;
        public ShellKind SelectedShell
        {
            get => _selectedShell;
            set
            {
                if (_selectedShell == value) return;
                _selectedShell = value;
                _terminal.SetShell(value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(PromptLabel));
                OnPropertyChanged(nameof(IsPowerShell));
                OnPropertyChanged(nameof(IsCmd));
                OnPropertyChanged(nameof(ShellBadgeLabel));
                StatusText = $"Switched to {(value == ShellKind.PowerShell ? "PowerShell" : "Command Prompt")} in {CurrentDirectory}";
            }
        }

        public bool IsPowerShell => _selectedShell == ShellKind.PowerShell;
        public bool IsCmd => _selectedShell == ShellKind.Cmd;
        public string ShellBadgeLabel => _selectedShell == ShellKind.PowerShell ? "PS" : "CMD";
        public string PromptLabel => _selectedShell == ShellKind.PowerShell
            ? $"PS {CurrentDirectory}>"
            : $"{CurrentDirectory}>";

        private string _statusText = "Ready • Keeps cd, env & history across commands";
        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; OnPropertyChanged(); }
        }

        public ICommand RunCommand { get; }
        public ICommand StopCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand SwitchToPowerShellCommand { get; }
        public ICommand SwitchToCmdCommand { get; }
        public ICommand OpenExternalCommand { get; }
        public ICommand OpenCurrentFolderCommand { get; }

        public const int RefreshIntervalMilliseconds = 40;
        public const string SilenceHintMessage = "Waiting for input? Press Ctrl+C, then Up and Ctrl+Enter to run it in a real terminal.";

        public TimeSpan SilenceHintTimeout { get; set; } = TimeSpan.FromSeconds(10);

        public Action? ScrollToBottomRequested { get; set; }
        public Action? CloseLauncherRequested { get; set; }
        public Action<string>? CopyToClipboard { get; set; }

        public bool HasEntries => Entries.Count > 0;
        public IReadOnlyList<string> CommandHistory => _commandHistory;

        public event PropertyChangedEventHandler? PropertyChanged;

        public TerminalViewModel(TerminalService? terminal = null)
        {
            _terminal = terminal ?? new TerminalService();
            _currentDirectory = _terminal.CurrentDirectory;

            RunCommand = new RelayCommand(_ => _ = ExecuteCurrentAsync(), _ => !IsRunning && !string.IsNullOrWhiteSpace(InputText));
            StopCommand = new RelayCommand(_ => Stop(), _ => IsRunning);
            ClearCommand = new RelayCommand(_ => Clear());
            SwitchToPowerShellCommand = new RelayCommand(_ => SelectedShell = ShellKind.PowerShell);
            SwitchToCmdCommand = new RelayCommand(_ => SelectedShell = ShellKind.Cmd);
            OpenExternalCommand = new RelayCommand(_ => OpenExternal(null));
            OpenCurrentFolderCommand = new RelayCommand(_ => OpenCurrentFolder());
            Entries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasEntries));
        }

        public void CycleShell()
        {
            SelectedShell = _selectedShell == ShellKind.PowerShell ? ShellKind.Cmd : ShellKind.PowerShell;
        }

        public string? HistoryUpText()
        {
            if (_commandHistory.Count == 0) return null;
            if (_historyIndex < 0) _historyIndex = _commandHistory.Count - 1;
            else if (_historyIndex > 0) _historyIndex--;
            InputText = _commandHistory[_historyIndex];
            return InputText;
        }

        public string? HistoryDownText()
        {
            if (_historyIndex < 0) return null;
            _historyIndex++;
            if (_historyIndex >= _commandHistory.Count)
            {
                _historyIndex = -1;
                InputText = string.Empty;
                return string.Empty;
            }
            InputText = _commandHistory[_historyIndex];
            return InputText;
        }

        public void HistoryUp() => HistoryUpText();

        public void HistoryDown() => HistoryDownText();

        public async Task ExecuteCommandAsync(string command)
        {
            string trimmed = (command ?? string.Empty).Trim();
            if (trimmed.Length == 0 || IsRunning) return;

            _commandHistory.Add(trimmed);
            _historyIndex = -1;

            if (string.Equals(trimmed, "cls", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "clear", StringComparison.OrdinalIgnoreCase))
            {
                Clear();
                return;
            }

            var item = new TerminalEntryItem
            {
                Command = trimmed,
                WorkingDirectory = CurrentDirectory,
                Shell = SelectedShell,
                IsRunning = true,
                Timestamp = DateTime.Now
            };
            Entries.Add(item);
            TrimEntriesToLineCap();
            ScrollToBottomRequested?.Invoke();

            IsRunning = true;
            StatusText = $"Running in {CurrentDirectory}...";

            var lineBuffer = new Queue<string>();
            var gate = new object();
            int droppedLines = 0;
            var sw = Stopwatch.StartNew();
            bool dirty = false;
            bool trailingScheduled = false;
            long lastOutputTick = Stopwatch.GetTimestamp();
            bool showingSilenceHint = false;
            using var flushCts = new CancellationTokenSource();
            _cts = new CancellationTokenSource();

            void PushSnapshot(string snapshot)
            {
                if (flushCts.IsCancellationRequested) return;
                var dispatcher = App.Current?.Dispatcher;
                if (dispatcher is not null)
                {
                    dispatcher.BeginInvoke(() =>
                    {
                        if (flushCts.IsCancellationRequested) return;
                        item.Output = snapshot;
                        if (showingSilenceHint)
                        {
                            showingSilenceHint = false;
                            StatusText = $"Running in {CurrentDirectory}...";
                        }
                        ScrollToBottomRequested?.Invoke();
                    });
                }
                else
                {
                    item.Output = snapshot;
                    if (showingSilenceHint)
                    {
                        showingSilenceHint = false;
                        StatusText = $"Running in {CurrentDirectory}...";
                    }
                }
            }

            string BuildSnapshotLocked()
            {
                if (droppedLines <= 0)
                    return string.Join(Environment.NewLine, lineBuffer);

                string note = $"... ({droppedLines} older line{(droppedLines == 1 ? "" : "s")} trimmed)";
                return lineBuffer.Count == 0
                    ? note
                    : note + Environment.NewLine + string.Join(Environment.NewLine, lineBuffer);
            }

            // Watchdog: if a running command stays silent past SilenceHintTimeout, show a helpful hint.
            _ = Task.Run(async () =>
            {
                try
                {
                    int pollMs = (int)Math.Clamp(SilenceHintTimeout.TotalMilliseconds / 4, 25, 1000);
                    while (!flushCts.IsCancellationRequested)
                    {
                        await Task.Delay(pollMs, flushCts.Token).ConfigureAwait(false);
                        if (flushCts.IsCancellationRequested) break;

                        double silentMs = Stopwatch.GetElapsedTime(Interlocked.Read(ref lastOutputTick)).TotalMilliseconds;
                        if (!showingSilenceHint && silentMs >= SilenceHintTimeout.TotalMilliseconds)
                        {
                            showingSilenceHint = true;
                            var dispatcher = App.Current?.Dispatcher;
                            if (dispatcher is not null)
                            {
                                _ = dispatcher.BeginInvoke(() =>
                                {
                                    if (!flushCts.IsCancellationRequested && IsRunning)
                                        StatusText = SilenceHintMessage;
                                });
                            }
                            else if (IsRunning)
                            {
                                StatusText = SilenceHintMessage;
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { }
            });

            try
            {
                var result = await _terminal.RunAsync(trimmed, line =>
                {
                    Interlocked.Exchange(ref lastOutputTick, Stopwatch.GetTimestamp());
                    string? immediateSnapshot = null;
                    int scheduleDelayMs = 0;

                    lock (gate)
                    {
                        lineBuffer.Enqueue(line);
                        int maxKeep = droppedLines > 0 ? TerminalService.MaxTranscriptLines - 1 : TerminalService.MaxTranscriptLines;
                        while (lineBuffer.Count > maxKeep)
                        {
                            lineBuffer.Dequeue();
                            droppedLines++;
                            maxKeep = TerminalService.MaxTranscriptLines - 1;
                        }

                        long elapsed = sw.ElapsedMilliseconds;
                        if (elapsed >= RefreshIntervalMilliseconds)
                        {
                            sw.Restart();
                            dirty = false;
                            immediateSnapshot = BuildSnapshotLocked();
                        }
                        else
                        {
                            dirty = true;
                            if (!trailingScheduled)
                            {
                                trailingScheduled = true;
                                scheduleDelayMs = (int)Math.Max(1, RefreshIntervalMilliseconds - elapsed);
                            }
                        }
                    }

                    if (immediateSnapshot is not null)
                    {
                        PushSnapshot(immediateSnapshot);
                    }
                    else if (scheduleDelayMs > 0)
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay(scheduleDelayMs, flushCts.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }

                            string? trailingSnapshot = null;
                            lock (gate)
                            {
                                trailingScheduled = false;
                                if (dirty && !flushCts.IsCancellationRequested)
                                {
                                    dirty = false;
                                    sw.Restart();
                                    trailingSnapshot = BuildSnapshotLocked();
                                }
                            }

                            if (trailingSnapshot is not null)
                                PushSnapshot(trailingSnapshot);
                        });
                    }
                }, _cts.Token);

                flushCts.Cancel();
                item.Output = result.Output;
                item.ExitCode = result.ExitCode;
                item.OpenedExternally = result.OpenedExternally;
                CurrentDirectory = _terminal.CurrentDirectory;
                TrimEntriesToLineCap();

                if (result.OpenedExternally)
                {
                    StatusText = $"Opened in real terminal • {CurrentDirectory}";
                }
                else if (result.ExitCode == 0)
                {
                    StatusText = $"Done • {CurrentDirectory}";
                }
                else
                {
                    StatusText = $"Exited with code {result.ExitCode} • {CurrentDirectory}";
                }

                if (result.ShouldCloseLauncher)
                {
                    CloseLauncherRequested?.Invoke();
                }
            }
            catch (Exception ex)
            {
                flushCts.Cancel();
                item.Output = "Error: " + ex.Message;
                item.ExitCode = -1;
                StatusText = "Error: " + ex.Message;
            }
            finally
            {
                flushCts.Cancel();
                item.IsRunning = false;
                IsRunning = false;
                _cts?.Dispose();
                _cts = null;
                ScrollToBottomRequested?.Invoke();
            }
        }

        private void TrimEntriesToLineCap()
        {
            int totalLines = 0;
            for (int i = Entries.Count - 1; i >= 0; i--)
            {
                string text = Entries[i].Output;
                int lines = string.IsNullOrEmpty(text) ? 0 : 1;
                for (int j = 0; j < text.Length; j++)
                    if (text[j] == '\n') lines++;

                totalLines += lines + 1;
                if (totalLines > TerminalService.MaxTranscriptLines && i > 0)
                {
                    for (int k = 0; k < i; k++)
                        Entries.RemoveAt(0);
                    break;
                }
            }
        }

        private Task ExecuteCurrentAsync()
        {
            string cmd = InputText;
            InputText = string.Empty;
            return ExecuteCommandAsync(cmd);
        }

        public void Stop()
        {
            if (!IsRunning) return;
            // Call StopCurrent directly without cancelling _cts so TerminalService
            // runs once: killing only the child program leaves the shell alive.
            StatusText = "Stopping running program...";
            _ = Task.Run(() => _terminal.StopCurrent());
        }

        public void Clear()
        {
            _terminal.ClearTranscript();
            Entries.Clear();
            StatusText = $"Cleared • {CurrentDirectory}";
        }

        public bool OpenExternal(string? pendingCommand = null)
        {
            if (_terminal.OpenInExternalTerminal(SelectedShell, pendingCommand, out string? error))
            {
                StatusText = $"Opened {(SelectedShell == ShellKind.PowerShell ? "PowerShell" : "Command Prompt")} at {CurrentDirectory} with session history.";
                return true;
            }

            StatusText = error ?? "Could not open external terminal.";
            return false;
        }

        private void OpenCurrentFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = CurrentDirectory,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                StatusText = "Could not open folder: " + ex.Message;
            }
        }

        public void Dispose() => _terminal.Dispose();

        private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}
