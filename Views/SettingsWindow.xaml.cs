using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using wSpot.Services;

namespace wSpot
{
    public partial class SettingsWindow : Window
    {
        private readonly AppDatabase _database;
        private readonly AiService _aiService;
        private readonly FileSearchService _fileSearch;
        private readonly Func<string, (bool Success, string Message)> _applyHotkey;
        private readonly Action _openEverythingSetup;
        private readonly Action<int> _applyLauncherWidth;

        private readonly ObservableCollection<string> _extraFolders = new ObservableCollection<string>();
        private readonly ObservableCollection<string> _excludedFolders = new ObservableCollection<string>();
        private AppearanceSettings _originalAppearance = new AppearanceSettings(
            ThemeService.DefaultThemeId,
            ThemeService.DefaultWindowOpacity,
            ThemeService.DefaultCardOpacity,
            ThemeService.DefaultLauncherWidth);
        private string _selectedThemeId = ThemeService.DefaultThemeId;
        private bool _isLoadingAppearance;
        private bool _isLoadingSearchDepth;
        private bool _saved;

        public SettingsWindow(
            AppDatabase database,
            AiService aiService,
            FileSearchService fileSearch,
            string currentHotkeyId,
            Func<string, (bool Success, string Message)> applyHotkey,
            Action openEverythingSetup,
            Action<int>? applyLauncherWidth = null)
        {
            InitializeComponent();

            _database = database;
            _aiService = aiService;
            _fileSearch = fileSearch;
            _applyHotkey = applyHotkey;
            _openEverythingSetup = openEverythingSetup;
            _applyLauncherWidth = applyLauncherWidth ?? (_ => { });

            LoadCurrentValues(currentHotkeyId);
        }

        private void LoadCurrentValues(string currentHotkeyId)
        {
            // Appearance / Themes / Transparency / Width
            _isLoadingAppearance = true;
            _originalAppearance = ThemeService.LoadAppearance(_database);
            _selectedThemeId = _originalAppearance.ThemeId;
            WindowOpacitySlider.Value = _originalAppearance.WindowOpacityPercent;
            CardOpacitySlider.Value = _originalAppearance.CardOpacityPercent;
            LauncherWidthSlider.Value = _originalAppearance.LauncherWidth;
            UpdateAppearanceLabels();
            BuildThemeSwatches();
            _isLoadingAppearance = false;

            // General
            HotkeyCombo.ItemsSource = HotkeyConfig.AllOptions.Select(o => o.Label).ToList();
            HotkeyCombo.SelectedItem = HotkeyConfig.Resolve(currentHotkeyId).Label;
            StartWithWindowsCheck.IsChecked = StartupShortcutHelper.IsEnabled();

            // File search
            EverythingStatusText.Text = _fileSearch.IsEverythingRunning
                ? "Everything: Connected (fast full-drive IPC active)."
                : (_fileSearch.IsWindowsSearchEnabled
                    ? "Everything: Not running (using Windows Search Index + extra folders, or Folder Scan fallback)."
                    : "Everything: Not running (searching your 6 user folders + extra folders below).");

            _isLoadingSearchDepth = true;
            SearchDepthSlider.Minimum = AppSettingsService.MinSearchDepth;
            SearchDepthSlider.Maximum = AppSettingsService.MaxSearchDepth;
            SearchDepthSlider.Value = AppSettingsService.LoadSearchDepth(_database);
            UpdateSearchDepthUi();
            _isLoadingSearchDepth = false;

            foreach (string folder in AppSettingsService.LoadFolderList(_database, AppSettingsService.ExtraFoldersKey))
                _extraFolders.Add(folder);
            ExtraFoldersList.ItemsSource = _extraFolders;

            foreach (string folder in AppSettingsService.LoadFolderList(_database, AppSettingsService.ExcludedFoldersKey))
                _excludedFolders.Add(folder);
            ExcludedFoldersList.ItemsSource = _excludedFolders;

            // AI
            string providerTag = _aiService.Provider.ToString();
            foreach (ComboBoxItem item in AiProviderCombo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), providerTag, StringComparison.OrdinalIgnoreCase))
                {
                    AiProviderCombo.SelectedItem = item;
                    break;
                }
            }

            GeminiModelCombo.ItemsSource = _aiService.AvailableGeminiModels.ToList();
            GeminiModelCombo.SelectedItem = _aiService.AvailableGeminiModels.FirstOrDefault(
                m => string.Equals(m, _aiService.GeminiModelName, StringComparison.OrdinalIgnoreCase))
                ?? _aiService.AvailableGeminiModels.FirstOrDefault();

            UpdateGeminiKeyStatus();

            foreach (string m in _aiService.AvailableOllamaModels)
                OllamaModelCombo.Items.Add(m);
            OllamaModelCombo.Text = _aiService.OllamaModelName;

            TimeoutBox.Text = AppSettingsService.LoadAiTimeoutSeconds(_database).ToString();
        }

        private void UpdateGeminiKeyStatus()
        {
            if (string.IsNullOrWhiteSpace(_aiService.GeminiApiKey))
            {
                GeminiKeyStatusText.Text = "No API key saved. Enter one above or leave blank to use local Ollama.";
            }
            else
            {
                string key = _aiService.GeminiApiKey;
                string masked = key.Length > 10
                    ? $"{key[..5]}••••{key[^4..]}"
                    : "••••••••";
                GeminiKeyStatusText.Text = $"Saved key: {masked} (leave box empty to keep it).";
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? current = dep;
                while (current != null && current != sender)
                {
                    if (current is ButtonBase) return;
                    current = VisualTreeHelper.GetParent(current);
                }
            }

            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        private void AddExtraFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Choose an extra folder for wSpot to scan" };
            if (dialog.ShowDialog(this) == true && !_extraFolders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
                _extraFolders.Add(dialog.FolderName);
        }

        private void RemoveExtraFolder_Click(object sender, RoutedEventArgs e)
        {
            if (ExtraFoldersList.SelectedItem is string selected)
                _extraFolders.Remove(selected);
        }

        private void AddExcludedFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Choose a folder to hide from wSpot search results" };
            if (dialog.ShowDialog(this) == true && !_excludedFolders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
                _excludedFolders.Add(dialog.FolderName);
        }

        private void RemoveExcludedFolder_Click(object sender, RoutedEventArgs e)
        {
            if (ExcludedFoldersList.SelectedItem is string selected)
                _excludedFolders.Remove(selected);
        }

        private void EverythingSetup_Click(object sender, RoutedEventArgs e)
        {
            _openEverythingSetup();
        }

        private void RemoveGeminiKey_Click(object sender, RoutedEventArgs e)
        {
            _aiService.GeminiApiKey = null;
            _database.RemoveSetting("gemini_api_key");
            GeminiKeyBox.Text = string.Empty;
            UpdateGeminiKeyStatus();
            StatusText.Text = "Gemini API key removed.";
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // 1. Hotkey
            string selectedHotkey = HotkeyCombo.SelectedItem as string ?? HotkeyConfig.Default.Id;
            var (hotkeyOk, hotkeyMsg) = _applyHotkey(selectedHotkey);
            if (!hotkeyOk)
            {
                StatusText.Text = hotkeyMsg;
                StatusText.Foreground = Brushes.LightCoral;
                return;
            }

            // 2. Start with Windows
            bool startEnabled = StartWithWindowsCheck.IsChecked == true;
            if (!StartupShortcutHelper.SetEnabled(startEnabled, Environment.ProcessPath, out string? startupError))
            {
                StatusText.Text = startupError ?? "Failed to update startup shortcut.";
                StatusText.Foreground = Brushes.LightCoral;
                return;
            }

            // 3. Folders & search depth
            var extraList = _extraFolders.ToList();
            var excludedList = _excludedFolders.ToList();
            int searchDepth = AppSettingsService.ClampSearchDepth((int)Math.Round(SearchDepthSlider.Value));
            AppSettingsService.SaveFolderList(_database, AppSettingsService.ExtraFoldersKey, extraList);
            AppSettingsService.SaveFolderList(_database, AppSettingsService.ExcludedFoldersKey, excludedList);
            AppSettingsService.SaveSearchDepth(_database, searchDepth);
            _fileSearch.UpdateFolderPreferences(extraList, excludedList, searchDepth);

            // 4. AI settings
            if (AiProviderCombo.SelectedItem is ComboBoxItem { Tag: string tag } &&
                Enum.TryParse<AiProvider>(tag, out var provider))
            {
                _aiService.Provider = provider;
                _database.SetSetting("ai_provider", provider.ToString());
            }

            if (GeminiModelCombo.SelectedItem is string geminiModel && !string.IsNullOrWhiteSpace(geminiModel))
            {
                _aiService.GeminiModelName = geminiModel;
                _database.SetSetting("gemini_model", geminiModel);
            }

            string newKey = GeminiKeyBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(newKey))
            {
                _aiService.GeminiApiKey = newKey;
                _database.SetSetting("gemini_api_key", newKey);
            }

            string ollamaModel = OllamaModelCombo.Text.Trim();
            if (!string.IsNullOrWhiteSpace(ollamaModel))
            {
                _aiService.OllamaModelName = ollamaModel;
                _database.SetSetting("ollama_model", ollamaModel);
            }

            if (int.TryParse(TimeoutBox.Text.Trim(), out int timeoutSeconds))
            {
                int clamped = AppSettingsService.ClampTimeout(timeoutSeconds);
                _aiService.TimeoutSeconds = clamped;
                AppSettingsService.SaveAiTimeoutSeconds(_database, clamped);
            }

            // 5. Appearance (persisted only after validation succeeds)
            var updatedAppearance = GetPendingAppearance();
            ThemeService.SaveAppearance(_database, updatedAppearance);
            ThemeService.ApplyAppearance(updatedAppearance);
            _applyLauncherWidth(updatedAppearance.LauncherWidth);
            _saved = true;

            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(106, 194, 107));
            StatusText.Text = "Settings saved.";
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            if (!_saved)
            {
                ThemeService.ApplyAppearance(_originalAppearance);
                _applyLauncherWidth(_originalAppearance.LauncherWidth);
            }

            base.OnClosed(e);
        }

        private AppearanceSettings GetPendingAppearance() => new AppearanceSettings(
            _selectedThemeId,
            (int)Math.Round(WindowOpacitySlider.Value),
            (int)Math.Round(CardOpacitySlider.Value),
            (int)Math.Round(LauncherWidthSlider.Value));

        private void UpdateAppearanceLabels()
        {
            WindowOpacityText.Text = $"{(int)Math.Round(WindowOpacitySlider.Value)}%";
            CardOpacityText.Text = $"{(int)Math.Round(CardOpacitySlider.Value)}%";
            LauncherWidthText.Text = $"{(int)Math.Round(LauncherWidthSlider.Value)} px";
        }

        private void ApplyLiveAppearancePreview()
        {
            if (_isLoadingAppearance || !IsLoaded) return;
            var preview = GetPendingAppearance();
            UpdateAppearanceLabels();
            ThemeService.ApplyAppearance(preview);
            _applyLauncherWidth(preview.LauncherWidth);
        }

        private void AppearanceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            ApplyLiveAppearancePreview();
        }

        private void SearchDepthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isLoadingSearchDepth || !IsLoaded) return;
            UpdateSearchDepthUi();
        }

        private void UpdateSearchDepthUi()
        {
            int depth = AppSettingsService.ClampSearchDepth((int)Math.Round(SearchDepthSlider.Value));
            SearchDepthValueText.Text = depth == 1 ? "1 level" : $"{depth} levels";

            var (label, description, severity) = AppSettingsService.DescribeSearchDepth(depth);
            SearchDepthTierText.Text = severity > 0 ? $"⚠ {label}" : label;
            SearchDepthNoteText.Text = description;

            string accentKey = severity switch
            {
                2 => "AccentRoseBrush",
                1 => "AccentAmberBrush",
                _ => "AccentCyanBrush"
            };
            string borderKey = severity switch
            {
                2 => "AccentRoseBrush",
                1 => "AccentAmberBrush",
                _ => "BorderSubtleBrush"
            };
            string noteKey = severity > 0 ? "TextSecondaryBrush" : "TextMutedBrush";

            if (TryFindResource(accentKey) is Brush accentBrush)
                SearchDepthTierText.Foreground = accentBrush;
            if (TryFindResource(borderKey) is Brush borderBrush)
                SearchDepthInfoBox.BorderBrush = borderBrush;
            if (TryFindResource(noteKey) is Brush noteBrush)
                SearchDepthNoteText.Foreground = noteBrush;
        }

        private void ResetAppearance_Click(object sender, RoutedEventArgs e)
        {
            _isLoadingAppearance = true;
            _selectedThemeId = ThemeService.DefaultThemeId;
            WindowOpacitySlider.Value = ThemeService.DefaultWindowOpacity;
            CardOpacitySlider.Value = ThemeService.DefaultCardOpacity;
            LauncherWidthSlider.Value = ThemeService.DefaultLauncherWidth;
            _isLoadingAppearance = false;

            UpdateAppearanceLabels();
            var defaults = GetPendingAppearance();
            ThemeService.ApplyAppearance(defaults);
            _applyLauncherWidth(defaults.LauncherWidth);
            BuildThemeSwatches();
        }

        private void BuildThemeSwatches()
        {
            ThemeSwatchesPanel.Children.Clear();
            var activeTheme = ThemeService.Resolve(_selectedThemeId);
            SelectedThemeLabel.Text = activeTheme.Name;

            foreach (var theme in ThemeService.AllThemes)
            {
                bool isSelected = string.Equals(theme.Id, activeTheme.Id, StringComparison.OrdinalIgnoreCase);

                var card = new Border
                {
                    Width = 192,
                    Margin = new Thickness(4),
                    Padding = new Thickness(10, 8, 10, 8),
                    CornerRadius = new CornerRadius(9),
                    Cursor = Cursors.Hand,
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(theme.Surface)),
                    BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(isSelected ? theme.AccentPrimary : theme.BorderGlass)),
                    BorderThickness = new Thickness(isSelected ? 2 : 1),
                    ToolTip = theme.Description
                };

                var stack = new StackPanel();

                // Color preview bar (shell bg dot + accent gradient strip)
                var bar = new Border
                {
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    Margin = new Thickness(0, 0, 0, 7),
                    Background = new LinearGradientBrush(
                        (Color)ColorConverter.ConvertFromString(theme.AccentPrimary),
                        (Color)ColorConverter.ConvertFromString(theme.AccentGradEnd),
                        new Point(0, 0),
                        new Point(1, 0))
                };
                stack.Children.Add(bar);

                var row = new DockPanel();
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Margin = new Thickness(0, 0, 7, 0),
                    Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(theme.ShellStart)),
                    Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(theme.TextSecondary)),
                    StrokeThickness = 1,
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);

                var label = new TextBlock
                {
                    Text = theme.Name,
                    FontSize = 11.5,
                    FontWeight = isSelected ? FontWeights.Bold : FontWeights.Medium,
                    Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(theme.TextPrimary)),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                row.Children.Add(label);
                stack.Children.Add(row);

                card.Child = stack;
                string capturedId = theme.Id;
                card.MouseLeftButtonDown += (_, _) =>
                {
                    _selectedThemeId = capturedId;
                    ThemeService.ApplyAppearance(GetPendingAppearance());
                    BuildThemeSwatches();
                };

                ThemeSwatchesPanel.Children.Add(card);
            }
        }
    }
}
