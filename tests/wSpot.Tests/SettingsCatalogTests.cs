using System;
using System.Collections.Generic;
using System.Linq;
using wSpot.Models;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class SettingsCatalogTests
    {
        [Fact]
        public void Create_AllEntriesAreValidUniqueSettings()
        {
            var settings = SettingsCatalog.Create();
            var quickNames = new HashSet<string>(
                QuickCommandCatalog.Create().Select(c => c.Name),
                StringComparer.OrdinalIgnoreCase);

            Assert.NotEmpty(settings);

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in settings)
            {
                Assert.Equal(ResultKind.Setting, entry.Kind);
                Assert.False(string.IsNullOrWhiteSpace(entry.Name));
                Assert.False(string.IsNullOrWhiteSpace(entry.Description));
                Assert.True(seenNames.Add(entry.Name), $"Duplicate setting name: {entry.Name}");
                Assert.False(quickNames.Contains(entry.Name), $"Setting duplicates QuickCommandCatalog entry: {entry.Name}");

                if (entry.RunAsync is not null)
                {
                    Assert.True(entry.KeepOpenAfterRun, $"Toggle '{entry.Name}' should keep launcher open to display status.");
                }
                else
                {
                    Assert.StartsWith("ms-settings:", entry.TargetPath, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        [Fact]
        public void ApplyLiveState_UpdatesToggleSubtitlesAndConnectedBluetoothDevices()
        {
            var settings = SettingsCatalog.Create();
            var state = new SystemLiveState(
                IsMuted: true,
                IsDarkMode: true,
                IsBluetoothOn: true,
                IsWiFiOn: false,
                ConnectedBluetoothDevices: new[] { "AirPods Pro", "MX Master 3" });

            SettingsCatalog.ApplyLiveState(settings, state);

            Assert.Contains("MUTED", settings.Single(s => s.Name == SettingsCatalog.ToggleMuteName).Description);
            Assert.Contains("Dark", settings.Single(s => s.Name == SettingsCatalog.ToggleDarkModeName).Description);
            Assert.Contains("ON", settings.Single(s => s.Name == SettingsCatalog.ToggleBluetoothName).Description);
            Assert.Contains("OFF", settings.Single(s => s.Name == SettingsCatalog.ToggleWiFiName).Description);

            string btDesc = settings.Single(s => s.Name == SettingsCatalog.BluetoothSettingsName).Description;
            Assert.Contains("AirPods Pro", btDesc);
            Assert.Contains("MX Master 3", btDesc);
        }

        [Theory]
        [InlineData("sound", "Sound Settings")]
        [InlineData("bluetooth", "Bluetooth & Devices")]
        [InlineData("bt", "Bluetooth & Devices")]
        [InlineData("wifi", "Wi-Fi Settings")]
        [InlineData("mute", "Mute / Unmute Sound")]
        [InlineData("dark mode", "Toggle Dark Mode")]
        [InlineData("display", "Display Settings")]
        public void Rank_SettingsQueries_SurfaceExpectedSettings(string query, string expectedName)
        {
            var commands = QuickCommandCatalog.Create();
            commands.AddRange(SettingsCatalog.Create());

            var results = ResultRanker.Rank(
                query,
                new List<AppEntry>(),
                commands,
                new List<AppEntry>(),
                keepUnmatchedFiles: false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            Assert.Contains(results, r => r.Entry.Name == expectedName);
        }

        [Fact]
        public void Rank_ShortMlQuery_DoesNotMatchUnrelatedSettings()
        {
            var commands = QuickCommandCatalog.Create();
            commands.AddRange(SettingsCatalog.Create());

            var mlFolder = new AppEntry
            {
                Kind = ResultKind.Folder,
                Name = "ML",
                TargetPath = @"D:\Sem 5\ML"
            };

            var results = ResultRanker.Rank(
                "ml",
                new List<AppEntry>(),
                commands,
                new List<AppEntry> { mlFolder },
                keepUnmatchedFiles: false,
                new Dictionary<string, UsageRecord>(),
                DateTime.UtcNow);

            Assert.Equal("ML", results[0].Entry.Name);
            Assert.DoesNotContain(results, r => r.Entry.Kind == ResultKind.Setting);
        }
    }
}
