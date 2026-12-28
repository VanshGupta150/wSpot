using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace wSpot.Services
{
    /// <summary>
    /// Typed access to persisted wSpot preferences stored inside AppDatabase's settings table.
    /// </summary>
    public static class AppSettingsService
    {
        public const string ExtraFoldersKey = "extra_search_folders";
        public const string ExcludedFoldersKey = "excluded_search_folders";
        public const string SearchDepthKey = "file_search_depth";
        public const string AiTimeoutSecondsKey = "ai_timeout_seconds";

        public const int DefaultSearchDepth = 8;
        public const int MinSearchDepth = 1;
        public const int MaxSearchDepth = 20;
        public const int WarningSearchDepthThreshold = 11;
        public const int HighWarningSearchDepthThreshold = 15;

        public const int DefaultAiTimeoutSeconds = 180;
        public const int MinAiTimeoutSeconds = 15;
        public const int MaxAiTimeoutSeconds = 300;

        public static List<string> LoadFolderList(AppDatabase database, string key)
        {
            string? raw = database.GetSetting(key);
            if (string.IsNullOrWhiteSpace(raw))
                return new List<string>();

            try
            {
                var parsed = JsonSerializer.Deserialize<List<string>>(raw);
                return NormalizeFolders(parsed);
            }
            catch
            {
                return new List<string>();
            }
        }

        public static void SaveFolderList(AppDatabase database, string key, IEnumerable<string> folders)
        {
            var normalized = NormalizeFolders(folders);
            database.SetSetting(key, JsonSerializer.Serialize(normalized));
        }

        public static List<string> NormalizeFolders(IEnumerable<string>? folders)
        {
            if (folders is null) return new List<string>();

            return folders
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => f.Trim().Trim('"').TrimEnd('\\', '/'))
                .Where(f => f.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static int LoadSearchDepth(AppDatabase database)
        {
            string? raw = database.GetSetting(SearchDepthKey);
            if (int.TryParse(raw, out int depth))
                return ClampSearchDepth(depth);

            return DefaultSearchDepth;
        }

        public static void SaveSearchDepth(AppDatabase database, int depth)
        {
            database.SetSetting(SearchDepthKey, ClampSearchDepth(depth).ToString());
        }

        public static int ClampSearchDepth(int depth) =>
            Math.Max(MinSearchDepth, Math.Min(MaxSearchDepth, depth));

        /// <summary>
        /// Returns a user-facing label, impact description, and warning level for a folder-scan depth.
        /// Severity: 0 = info/normal, 1 = caution (deep), 2 = high warning (very deep).
        /// </summary>
        public static (string Label, string Description, int Severity) DescribeSearchDepth(int depth)
        {
            int d = ClampSearchDepth(depth);
            if (d <= 4)
            {
                return (
                    "Shallow",
                    "Fastest scans and lowest memory use. May miss files nested inside deep project subfolders. Everything and Windows Search Index are unaffected and always search full depth.",
                    0);
            }

            if (d < WarningSearchDepthThreshold)
            {
                return (
                    d == DefaultSearchDepth ? "Balanced (Default)" : "Balanced",
                    "Good balance of speed and coverage for everyday folders. Applies to Folder Scan fallback and extra custom folders; Everything always searches full depth.",
                    0);
            }

            if (d < HighWarningSearchDepthThreshold)
            {
                return (
                    "Deep",
                    "Warning: Deeper scans take longer to refresh in the background and use more CPU/RAM on large folder trees. Item safety caps (40,000 per folder, 200,000 total) still apply.",
                    1);
            }

            return (
                "Very Deep",
                "Warning: High depth can noticeably slow startup/background scans and increase memory & disk activity. Safety caps (40,000 per folder, 200,000 total) still apply — consider installing Everything for instant full-drive search instead.",
                2);
        }

        public static int LoadAiTimeoutSeconds(AppDatabase database)
        {
            string? raw = database.GetSetting(AiTimeoutSecondsKey);
            if (int.TryParse(raw, out int seconds))
                return ClampTimeout(seconds);

            return DefaultAiTimeoutSeconds;
        }

        public static void SaveAiTimeoutSeconds(AppDatabase database, int seconds)
        {
            database.SetSetting(AiTimeoutSecondsKey, ClampTimeout(seconds).ToString());
        }

        public static int ClampTimeout(int seconds) =>
            Math.Max(MinAiTimeoutSeconds, Math.Min(MaxAiTimeoutSeconds, seconds));

        public static bool IsExcludedByUser(string path, IReadOnlyList<string> excludedPrefixes)
        {
            if (excludedPrefixes.Count == 0 || string.IsNullOrWhiteSpace(path))
                return false;

            string normalized = path.EndsWith("\\", StringComparison.Ordinal) ? path : path + "\\";
            foreach (string prefix in excludedPrefixes)
            {
                if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }

    public sealed record HotkeyOption(string Id, string Label, uint Modifiers, uint VirtualKey);

    /// <summary>
    /// Supported global activation hotkeys persisted in wspot.db ("hotkey").
    /// </summary>
    public static class HotkeyConfig
    {
        public const string SettingKey = "hotkey";

        public const uint ModAlt = 0x0001;
        public const uint ModControl = 0x0002;
        public const uint ModShift = 0x0004;
        public const uint VkSpace = 0x20;

        public static readonly IReadOnlyList<HotkeyOption> AllOptions = new[]
        {
            new HotkeyOption("Ctrl+Space", "Ctrl+Space", ModControl, VkSpace),
            new HotkeyOption("Alt+Space", "Alt+Space", ModAlt, VkSpace),
            new HotkeyOption("Ctrl+Shift+Space", "Ctrl+Shift+Space", ModControl | ModShift, VkSpace),
            new HotkeyOption("Alt+Shift+Space", "Alt+Shift+Space", ModAlt | ModShift, VkSpace),
            new HotkeyOption("Ctrl+Alt+Space", "Ctrl+Alt+Space", ModControl | ModAlt, VkSpace)
        };

        public static HotkeyOption Default => AllOptions[0];

        public static HotkeyOption Resolve(string? savedId)
        {
            if (string.IsNullOrWhiteSpace(savedId))
                return Default;

            return AllOptions.FirstOrDefault(o =>
                string.Equals(o.Id, savedId.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Default;
        }

        /// <summary>Returns the preferred hotkey first, followed by fallback candidates in order.</summary>
        public static IReadOnlyList<HotkeyOption> BuildCandidateOrder(string? savedId)
        {
            var preferred = Resolve(savedId);
            var list = new List<HotkeyOption>(AllOptions.Count) { preferred };

            foreach (var opt in AllOptions)
            {
                if (!string.Equals(opt.Id, preferred.Id, StringComparison.OrdinalIgnoreCase))
                    list.Add(opt);
            }

            return list;
        }
    }
}
