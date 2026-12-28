using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace wSpot.Services
{
    /// <summary>
    /// Decides when to show the friendly Everything setup prompt (once on first launch,
    /// snoozed for 7 days on "Maybe Later", or permanently silenced on "Don't ask again")
    /// and handles launching the user-confirmed winget installer or download page.
    /// </summary>
    public static class EverythingPromptPolicy
    {
        public const string StateSettingKey = "everything_prompt_state";
        public const string RemindAtSettingKey = "everything_prompt_next_utc";

        public const string StateDismissed = "dismissed";
        public const string StateSnoozed = "snooze";

        public const int SnoozeDays = 7;
        public const string DownloadPageUrl = "https://www.voidtools.com/downloads/";

        public static bool ShouldShowPrompt(
            bool isEverythingRunning,
            string? state,
            string? nextRemindUtcText,
            DateTime nowUtc)
        {
            if (isEverythingRunning)
                return false;

            if (string.Equals(state, StateDismissed, StringComparison.OrdinalIgnoreCase))
                return false;

            if (string.Equals(state, StateSnoozed, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(nextRemindUtcText) &&
                    DateTime.TryParse(nextRemindUtcText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime remindAtUtc))
                {
                    return nowUtc >= remindAtUtc.ToUniversalTime();
                }

                // Missing or corrupted timestamp: show again cleanly rather than silencing forever.
                return true;
            }

            // Never prompted before (first run).
            return true;
        }

        public static void RecordDismissed(AppDatabase database)
        {
            database.SetSetting(StateSettingKey, StateDismissed);
            database.RemoveSetting(RemindAtSettingKey);
        }

        public static void RecordSnooze(AppDatabase database, DateTime nowUtc, int days = SnoozeDays)
        {
            database.SetSetting(StateSettingKey, StateSnoozed);
            database.SetSetting(RemindAtSettingKey, nowUtc.ToUniversalTime().AddDays(days).ToString("o", CultureInfo.InvariantCulture));
        }

        public static string? FindWingetExe()
        {
            string localWindowsApps = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(localWindowsApps))
                return localWindowsApps;

            string? pathVar = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathVar)) return null;

            foreach (string folder in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string cleaned = folder.Trim().Trim('"');
                if (cleaned.Length == 0) continue;

                string candidate = Path.Combine(cleaned, "winget.exe");
                if (File.Exists(candidate))
                    return candidate;
            }

            return null;
        }

        /// <summary>
        /// Explicitly triggered by the user clicking "Install Everything". Uses winget in a
        /// visible console window so the user sees progress and the Windows UAC prompt;
        /// opens voidtools' download page in the browser if winget isn't available.
        /// </summary>
        public static bool LaunchInstallerOrDownloadPage(out string? error)
        {
            error = null;
            try
            {
                string? winget = FindWingetExe();
                if (winget is not null)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c \"\"{winget}\" install --id voidtools.Everything -e --accept-source-agreements --accept-package-agreements & echo. & echo Close this window when finished. & pause >nul\"",
                        UseShellExecute = true
                    };
                    Process.Start(psi)?.Dispose();
                    return true;
                }

                var browserPsi = new ProcessStartInfo
                {
                    FileName = DownloadPageUrl,
                    UseShellExecute = true
                };
                Process.Start(browserPsi)?.Dispose();
                return true;
            }
            catch (Exception ex)
            {
                error = "Couldn't launch Everything installer: " + ex.Message;
                return false;
            }
        }
    }
}
