using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using wSpot.Services;
using wSpot.ViewModels;

namespace wSpot
{
    public partial class MainWindow : Window
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        private const uint MonitorDefaultToNearest = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        private const int HOTKEY_ID = 9000;
        private const int WM_HOTKEY = 0x0312;

        private HwndSource? _source;
        private readonly AppDatabase _database;
        private readonly MainViewModel _viewModel;
        private EverythingSetupWindow? _setupWindow;
        private SettingsWindow? _settingsWindow;
        private TrayIconService? _trayIcon;
        private AppWatcherService? _appWatcher;
        private readonly ClipboardHistoryService _clipboardHistory = new ClipboardHistoryService();
        private string _activeHotkeyId = HotkeyConfig.Default.Id;
        private bool _isExiting;

        // Smart auto-scroll flags: follow live output unless the user scrolled up.
        private bool _terminalFollowBottom = true;
        private bool _aiFollowBottom = true;

        public MainWindow()
        {
            InitializeComponent();

            _database = new AppDatabase();
            var appearance = ThemeService.LoadAppearance(_database);
            ThemeService.ApplyAppearance(appearance);
            ApplyLauncherWidth(appearance.LauncherWidth);
            EnsureDefaultStartupShortcut();
            _database.ReplaceAllApps(AppIndexer.ScanInstalledApps());

            _viewModel = new MainViewModel(_database, _clipboardHistory);
            _viewModel.CloseRequested += HideWindow;
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            _viewModel.SelfWindowHandleProvider = () => new WindowInteropHelper(this).Handle;
            _viewModel.OpenSettingsRequested = OpenSettingsWindow;
            _viewModel.CaretToEndRequested = () => Dispatcher.BeginInvoke(() =>
            {
                SearchBox.Focus();
                SearchBox.CaretIndex = SearchBox.Text.Length;
            });

            _viewModel.InlineTerminal.ScrollToBottomRequested = () =>
            {
                if (!_terminalFollowBottom) return;
                Dispatcher.BeginInvoke(() => TerminalScrollViewer.ScrollToEnd());
            };

            _viewModel.InlineAi.ScrollToBottomRequested = () =>
            {
                if (!_aiFollowBottom) return;
                Dispatcher.BeginInvoke(() => AiScrollViewer.ScrollToEnd());
            };

            // Things only the window can do, handed to the ViewModel as functions.
            _viewModel.CopyToClipboard = text =>
            {
                try { Clipboard.SetText(text); } catch { }
            };
            _viewModel.IconLoader = new IconProvider().LoadAsync;

            DataContext = _viewModel;

            Loaded += MainWindow_Loaded;
            if (Application.Current is not null)
                Application.Current.SessionEnding += (_, _) => _isExiting = true;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            var helper = new WindowInteropHelper(this);
            _source = HwndSource.FromHwnd(helper.Handle);
            _source?.AddHook(HwndHook);

            string? savedHotkey = _database.GetSetting(HotkeyConfig.SettingKey);
            var candidates = HotkeyConfig.BuildCandidateOrder(savedHotkey);
            HotkeyOption? registered = null;

            foreach (var candidate in candidates)
            {
                if (RegisterHotKey(helper.Handle, HOTKEY_ID, candidate.Modifiers, candidate.VirtualKey))
                {
                    registered = candidate;
                    break;
                }
            }

            if (registered is null)
            {
                MessageBox.Show(
                    "Could not register any global hotkey (Ctrl+Space, Alt+Space, Ctrl+Shift+Space, etc.).\n" +
                    "Other applications are already using them.\n\n" +
                    "wSpot cannot run without a hotkey and will now exit.",
                    "wSpot", MessageBoxButton.OK, MessageBoxImage.Error);

                Application.Current.Shutdown();
                return;
            }

            _activeHotkeyId = registered.Id;
            var preferred = HotkeyConfig.Resolve(savedHotkey);
            if (!string.Equals(registered.Id, preferred.Id, StringComparison.OrdinalIgnoreCase))
            {
                _viewModel.SetHotkeyFallbackNote($"{preferred.Label} is in use — press {registered.Label} to open wSpot.");
            }

            _trayIcon = new TrayIconService(helper.Handle, $"wSpot ({registered.Label})");
            _trayIcon.OpenRequested += ShowWindow;
            _trayIcon.SettingsRequested += OpenSettingsWindow;
            _trayIcon.AiChatRequested += () => ShowWindowWithMode(ActivePanelMode.Ai);
            _trayIcon.TerminalRequested += () => ShowWindowWithMode(ActivePanelMode.Terminal);
            _trayIcon.ExitRequested += ExitApplication;

            _appWatcher = new AppWatcherService(freshApps =>
            {
                try { _database.ReplaceAllApps(freshApps); } catch { }
                Dispatcher.BeginInvoke(() => _viewModel.UpdateInstalledApps(freshApps));
            });
            _appWatcher.Start();

            _clipboardHistory.Attach(helper.Handle);
            TryCaptureClipboardText();

            HideWindow();
            MaybeShowEverythingPrompt();
        }

        public void ShowFromExternalActivation()
        {
            ShowWindow();
        }

        private (bool Success, string Message) ApplyHotkeyFromSettings(string hotkeyId)
        {
            var desired = HotkeyConfig.Resolve(hotkeyId);
            if (string.Equals(desired.Id, _activeHotkeyId, StringComparison.OrdinalIgnoreCase))
                return (true, $"Hotkey remains {desired.Label}.");

            var helper = new WindowInteropHelper(this);
            var previous = HotkeyConfig.Resolve(_activeHotkeyId);

            UnregisterHotKey(helper.Handle, HOTKEY_ID);
            if (RegisterHotKey(helper.Handle, HOTKEY_ID, desired.Modifiers, desired.VirtualKey))
            {
                _activeHotkeyId = desired.Id;
                _database.SetSetting(HotkeyConfig.SettingKey, desired.Id);
                _viewModel.SetHotkeyFallbackNote(string.Empty);
                _trayIcon?.UpdateTooltip($"wSpot ({desired.Label})");
                return (true, $"Hotkey changed to {desired.Label}.");
            }

            RegisterHotKey(helper.Handle, HOTKEY_ID, previous.Modifiers, previous.VirtualKey);
            return (false, $"{desired.Label} is already in use by another app. Kept {previous.Label}.");
        }

        private void OpenSettingsWindow()
        {
            if (_settingsWindow is not null)
            {
                if (_settingsWindow.WindowState == WindowState.Minimized)
                    _settingsWindow.WindowState = WindowState.Normal;
                _settingsWindow.Activate();
                return;
            }

            _settingsWindow = new SettingsWindow(
                _database,
                _viewModel.AiServiceInstance,
                _viewModel.FileSearchInstance,
                _activeHotkeyId,
                ApplyHotkeyFromSettings,
                OpenEverythingSetupForce,
                ApplyLauncherWidth);
            _settingsWindow.Closed += (_, _) =>
            {
                _settingsWindow = null;
                _viewModel.InlineAi.SyncProviderState();
            };
            _settingsWindow.Show();
            _settingsWindow.Activate();
        }

        private void OpenEverythingSetupForce()
        {
            if (_setupWindow is not null)
            {
                _setupWindow.Activate();
                return;
            }

            _setupWindow = new EverythingSetupWindow(_database);
            _setupWindow.Closed += (_, _) => _setupWindow = null;
            _setupWindow.Show();
            _setupWindow.Activate();
        }

        private void ExitApplication()
        {
            _isExiting = true;
            _viewModel.Dispose();
            _clipboardHistory.Dispose();
            _trayIcon?.Dispose();
            _trayIcon = null;
            _appWatcher?.Dispose();
            _appWatcher = null;
            Application.Current.Shutdown();
        }

        private void MaybeShowEverythingPrompt()
        {
            try
            {
                bool running = _viewModel.FileSearchInstance.IsEverythingRunning;
                string? state = _database.GetSetting(EverythingPromptPolicy.StateSettingKey);
                string? nextRemind = _database.GetSetting(EverythingPromptPolicy.RemindAtSettingKey);

                if (!EverythingPromptPolicy.ShouldShowPrompt(running, state, nextRemind, DateTime.UtcNow))
                    return;

                OpenEverythingSetupForce();
            }
            catch
            {
                // Never let the optional setup prompt interfere with starting wSpot.
            }
        }

        private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
            {
                ToggleVisibility();
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == ClipboardHistoryService.WmClipboardUpdate)
            {
                TryCaptureClipboardText();
                handled = true;
                return IntPtr.Zero;
            }

            if (_trayIcon is not null && _trayIcon.HandleWindowMessage(msg, wParam, lParam))
            {
                handled = true;
            }

            return IntPtr.Zero;
        }

        private void TryCaptureClipboardText()
        {
            try
            {
                IDataObject? data = Clipboard.GetDataObject();
                if (data is null) return;

                bool excludeMonitor = data.GetDataPresent(ClipboardHistoryService.ExcludeFromMonitorFormat, autoConvert: false);
                int? canInclude = null;
                if (data.GetDataPresent(ClipboardHistoryService.CanIncludeInHistoryFormat, autoConvert: false))
                {
                    canInclude = ClipboardHistoryService.TryReadDwordFlag(
                        data.GetData(ClipboardHistoryService.CanIncludeInHistoryFormat, autoConvert: false));
                }

                if (ClipboardHistoryService.ShouldSkipSensitiveClip(excludeMonitor, canInclude))
                    return;

                if (data.GetDataPresent(DataFormats.UnicodeText))
                {
                    string? text = data.GetData(DataFormats.UnicodeText) as string;
                    _clipboardHistory.RecordText(text);
                }
                else if (Clipboard.ContainsText())
                {
                    _clipboardHistory.RecordText(Clipboard.GetText());
                }
            }
            catch
            {
                // Another application temporarily locked the clipboard; safely ignore.
            }
        }

        private void ToggleVisibility()
        {
            var action = MainViewModel.ResolveHotkeyAction(
                isVisible: Visibility == Visibility.Visible,
                isPinned: _viewModel.IsPinned,
                isFocused: IsForegroundOrActive());

            switch (action)
            {
                case WindowHotkeyAction.Show:
                    ShowWindow();
                    break;
                case WindowHotkeyAction.BringToFront:
                    BringToFrontKeepingSession();
                    break;
                default:
                    HideWindow();
                    break;
            }
        }

        private bool IsForegroundOrActive()
        {
            if (WindowState == WindowState.Minimized) return false;
            var hwnd = new WindowInteropHelper(this).Handle;
            return hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;
        }

        private void BringToFrontKeepingSession()
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            SyncWindowPinState();

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                SetForegroundWindow(hwnd);

            Activate();

            // Lift a non-topmost pinned window cleanly above whatever app is in front,
            // then leave Topmost=false so clicking another app puts it in front again.
            if (_viewModel.IsPinned && hwnd != IntPtr.Zero && GetForegroundWindow() != hwnd)
            {
                Topmost = true;
                Topmost = false;
                SetForegroundWindow(hwnd);
                Activate();
            }

            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }

        private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.IsPinned))
                SyncWindowPinState();
        }

        private void SyncWindowPinState()
        {
            if (Visibility != Visibility.Visible)
            {
                Topmost = true;
                ShowInTaskbar = false;
                return;
            }

            bool pinned = _viewModel.IsPinned;
            // Pinned mode: normal app window behind other apps, visible in taskbar & Alt+Tab.
            // Unpinned mode: floating always-on-top launcher, hidden from taskbar & Alt+Tab.
            Topmost = !pinned;
            ShowInTaskbar = pinned;
        }

        private void ShowWindow()
        {
            AnchorWindow();
            _viewModel.OnWindowShown();
            Visibility = Visibility.Visible;
            SyncWindowPinState();
            Activate();
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }

        private void ShowWindowWithMode(ActivePanelMode mode)
        {
            AnchorWindow();
            _viewModel.OpenInlineMode(mode);
            if (mode == ActivePanelMode.Terminal) _terminalFollowBottom = true;
            if (mode == ActivePanelMode.Ai) _aiFollowBottom = true;
            Visibility = Visibility.Visible;
            SyncWindowPinState();
            Activate();
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }

        private void HideWindow()
        {
            // Keep running terminal commands and both inline sessions alive;
            // only clear the search input so reopening shows a clean search bar.
            _viewModel.SearchText = string.Empty;
            Visibility = Visibility.Hidden;
            SyncWindowPinState();
        }

        private void EnsureDefaultStartupShortcut()
        {
            const string initKey = "startup_initialized";
            if (_database.GetSetting(initKey) == "1") return;

            if (!StartupShortcutHelper.IsEnabled())
            {
                var choice = MessageBox.Show(
                    "Start wSpot automatically when you sign in to Windows?\n\nYou can change this anytime in wSpot Settings.",
                    "wSpot",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Yes)
                    StartupShortcutHelper.SetEnabled(true, Environment.ProcessPath, out _);
            }

            _database.SetSetting(initKey, "1");
        }

        private void ApplyLauncherWidth(int width)
        {
            Width = ThemeService.ClampLauncherWidth(width);
            AnchorWindow();
        }

        private void AnchorWindow()
        {
            Rect workArea = GetActiveMonitorWorkArea();
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + workArea.Height * 0.22;
            // Always fit within 60% of screen height AND never cross the taskbar edge.
            MaxHeight = Math.Max(220, Math.Min(workArea.Height * 0.60, workArea.Bottom - Top));
        }

        private Rect GetActiveMonitorWorkArea()
        {
            try
            {
                if (GetCursorPos(out POINT pt))
                {
                    IntPtr hMonitor = MonitorFromPoint(pt, MonitorDefaultToNearest);
                    if (hMonitor != IntPtr.Zero)
                    {
                        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                        if (GetMonitorInfoW(hMonitor, ref mi))
                        {
                            var source = PresentationSource.FromVisual(this);
                            var transform = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                            Point topLeft = transform.Transform(new Point(mi.rcWork.Left, mi.rcWork.Top));
                            Point bottomRight = transform.Transform(new Point(mi.rcWork.Right, mi.rcWork.Bottom));
                            return new Rect(topLeft, bottomRight);
                        }
                    }
                }
            }
            catch
            {
                // Fall back to primary work area below.
            }

            return SystemParameters.WorkArea;
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            if (_viewModel.IsPinned) return;
            HideWindow();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            ModifierKeys mods = Keyboard.Modifiers;

            if (e.Key == Key.Escape)
            {
                HideWindow();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.P && mods == ModifierKeys.Control)
            {
                _viewModel.TogglePin();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.N && mods == ModifierKeys.Control && _viewModel.IsAiMode)
            {
                _aiFollowBottom = true;
                _viewModel.InlineAi.ClearChat();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.L && mods == ModifierKeys.Control && _viewModel.IsTerminalMode)
            {
                _terminalFollowBottom = true;
                _viewModel.InlineTerminal.Clear();
                e.Handled = true;
                return;
            }

            // Ctrl+C in '>' mode stops the running program (unless text is selected to copy).
            if (e.Key == Key.C && mods == ModifierKeys.Control && _viewModel.IsTerminalMode && _viewModel.InlineTerminal.IsRunning)
            {
                if (Keyboard.FocusedElement is TextBox tb && tb.SelectionLength > 0)
                    return;

                _viewModel.InlineTerminal.Stop();
                e.Handled = true;
            }
        }

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down)
            {
                if (_viewModel.IsTerminalMode)
                    _viewModel.HandleTerminalHistory(1);
                else if (_viewModel.IsLauncherMode)
                    _viewModel.MoveSelection(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                if (_viewModel.IsTerminalMode)
                    _viewModel.HandleTerminalHistory(-1);
                else if (_viewModel.IsLauncherMode)
                    _viewModel.MoveSelection(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Return)
            {
                if (e.IsRepeat)
                {
                    e.Handled = true;
                    return;
                }

                if (_viewModel.IsTerminalMode) _terminalFollowBottom = true;
                if (_viewModel.IsAiMode) _aiFollowBottom = true;

                if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    _viewModel.HandleCtrlEnterKey();
                    e.Handled = true;
                }
                else if (Keyboard.Modifiers == ModifierKeys.None)
                {
                    _viewModel.HandleEnterKey();
                    e.Handled = true;
                }
            }
        }

        private void TerminalScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.ExtentHeightChange == 0)
            {
                _terminalFollowBottom = TerminalScrollViewer.VerticalOffset >= TerminalScrollViewer.ScrollableHeight - 24;
            }
            else if (_terminalFollowBottom)
            {
                TerminalScrollViewer.ScrollToEnd();
            }
        }

        private void AiScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.ExtentHeightChange == 0)
            {
                _aiFollowBottom = AiScrollViewer.VerticalOffset >= AiScrollViewer.ScrollableHeight - 24;
            }
            else if (_aiFollowBottom)
            {
                AiScrollViewer.ScrollToEnd();
            }
        }

        private void TogglePin_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.TogglePin();
            SearchBox.Focus();
        }

        private void CycleShell_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.InlineTerminal.CycleShell();
            SearchBox.Focus();
        }

        private void CycleAiProvider_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.InlineAi.CycleProvider();
            SearchBox.Focus();
        }

        private void NewAiChat_Click(object sender, RoutedEventArgs e)
        {
            _aiFollowBottom = true;
            _viewModel.InlineAi.ClearChat();
            SearchBox.Focus();
        }

        private void StopAi_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.InlineAi.StopGeneration();
            SearchBox.Focus();
        }

        private void CopyTerminalOutput_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string text } && !string.IsNullOrEmpty(text))
            {
                try
                {
                    Clipboard.SetText(text);
                    _viewModel.InlineTerminal.StatusText = "Output copied to clipboard.";
                }
                catch { }
            }
        }

        private void CopyAiMessage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string text } && !string.IsNullOrEmpty(text))
            {
                try
                {
                    Clipboard.SetText(text);
                    _viewModel.InlineAi.StatusText = "Message copied to clipboard.";
                }
                catch { }
            }
        }

        private void OpenLocalItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: LocalItemCard card } && !string.IsNullOrWhiteSpace(card.FullPath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = card.FullPath, UseShellExecute = true })?.Dispose();
                    HideWindow();
                }
                catch (Exception ex)
                {
                    _viewModel.InlineAi.StatusText = "Could not open: " + ex.Message;
                }
            }
        }

        private void RevealLocalItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: LocalItemCard card } && !string.IsNullOrWhiteSpace(card.FullPath))
            {
                try
                {
                    if (card.IsFolder)
                        Process.Start(new ProcessStartInfo { FileName = card.FullPath, UseShellExecute = true })?.Dispose();
                    else
                        Process.Start("explorer.exe", $"/select,\"{card.FullPath}\"")?.Dispose();
                    HideWindow();
                }
                catch (Exception ex)
                {
                    _viewModel.InlineAi.StatusText = "Could not show in folder: " + ex.Message;
                }
            }
        }

        private void ResultsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ResultsListBox.SelectedItem is not null)
                ResultsListBox.ScrollIntoView(ResultsListBox.SelectedItem);
        }

        private void ResultRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep && FindAncestor<Button>(dep) != null)
                return;

            if (sender is ListBoxItem { DataContext: ResultItem item })
            {
                _viewModel.SelectedResult = item;
                _viewModel.LaunchCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void RevealButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ResultItem item })
            {
                _viewModel.RevealItem(item);
                e.Handled = true;
            }
        }

        private void CopyPathButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: ResultItem item })
            {
                _viewModel.CopyPath(item);
                e.Handled = true;
            }
        }

        private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match) return match;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_isExiting)
            {
                // Taskbar "Close window" and Alt+F4 should only hide wSpot and keep active
                // sessions alive. Only the tray menu "Exit" sets _isExiting = true and quits.
                e.Cancel = true;
                HideWindow();
                return;
            }

            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            _viewModel.Dispose();
            _clipboardHistory.Dispose();
            _trayIcon?.Dispose();
            _trayIcon = null;
            _appWatcher?.Dispose();
            _appWatcher = null;

            var helper = new WindowInteropHelper(this);
            UnregisterHotKey(helper.Handle, HOTKEY_ID);
            _source?.RemoveHook(HwndHook);
            base.OnClosed(e);

            if (!_isExiting)
                Application.Current.Shutdown();
        }
    }
}
