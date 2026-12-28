using wSpot.Models;
using Xunit;

namespace wSpot.Tests
{
    public class AppEntryTests
    {
        [Fact]
        public void UsageKey_ForApp_CombinesKindTargetAndName()
        {
            var app = new AppEntry
            {
                Kind = ResultKind.App,
                Name = "Notepad",
                TargetPath = @"C:\Windows\notepad.exe"
            };

            Assert.Equal(@"app|c:\windows\notepad.exe|notepad", app.UsageKey);
        }

        [Fact]
        public void UsageKey_ForCommand_CombinesKindAndName()
        {
            var cmd = new AppEntry
            {
                Kind = ResultKind.Command,
                Name = "Lock"
            };

            Assert.Equal("command|lock", cmd.UsageKey);
        }

        [Fact]
        public void UsageKey_ForFile_CombinesKindAndTargetPath()
        {
            var file = new AppEntry
            {
                Kind = ResultKind.File,
                Name = "Report.pdf",
                TargetPath = @"D:\Docs\Report.pdf"
            };

            Assert.Equal(@"file|d:\docs\report.pdf", file.UsageKey);
        }

        [Fact]
        public void KindLabel_ReturnsExpectedBadges()
        {
            Assert.Equal("App", new AppEntry { Kind = ResultKind.App }.KindLabel);
            Assert.Equal("File", new AppEntry { Kind = ResultKind.File }.KindLabel);
            Assert.Equal("Folder", new AppEntry { Kind = ResultKind.Folder }.KindLabel);
            Assert.Equal("Command", new AppEntry { Kind = ResultKind.Command }.KindLabel);
            Assert.Equal("Calculator", new AppEntry { Kind = ResultKind.Calculator }.KindLabel);
            Assert.Equal("Web", new AppEntry { Kind = ResultKind.WebSearch }.KindLabel);
            Assert.Equal("AI", new AppEntry { Kind = ResultKind.AiResponse }.KindLabel);
            Assert.Equal("Setting", new AppEntry { Kind = ResultKind.Setting }.KindLabel);
        }

        [Fact]
        public void UsageKey_ForSetting_CombinesKindAndName()
        {
            var setting = new AppEntry
            {
                Kind = ResultKind.Setting,
                Name = "Sound Settings",
                TargetPath = "ms-settings:sound"
            };

            Assert.Equal("setting|sound settings", setting.UsageKey);
        }

        [Fact]
        public void SettingResultItem_UsesGearGlyphAndHidesCopyAndReveal()
        {
            var entry = new AppEntry
            {
                Kind = ResultKind.Setting,
                Name = "Sound Settings",
                TargetPath = "ms-settings:sound"
            };
            var item = new wSpot.ViewModels.ResultItem(entry, null);

            Assert.Equal("\uE713", item.Glyph);
            Assert.False(item.CanReveal);
            Assert.False(item.CanCopyPath);
        }

        [Fact]
        public void AppIndexer_ScansStoreApps()
        {
            var apps = wSpot.Services.AppIndexer.ScanInstalledApps();
            Assert.NotEmpty(apps);

            // Verify store apps are enumerated
            var storeApps = apps.FindAll(a => a.TargetPath.StartsWith(@"shell:AppsFolder\", System.StringComparison.OrdinalIgnoreCase));
            Assert.NotEmpty(storeApps);
        }

        [Fact]
        public void ProcessLauncher_TryReveal_StoreAppReturnsFriendlyError()
        {
            var storeApp = new AppEntry
            {
                Name = "Quick Assist",
                Kind = ResultKind.App,
                TargetPath = @"shell:AppsFolder\MicrosoftCorporationII.QuickAssist_8wekyb3d8bbwe!App"
            };

            bool success = wSpot.Services.ProcessLauncher.TryReveal(storeApp, out string? error);
            Assert.False(success);
            Assert.NotNull(error);
            Assert.Contains("Store app", error);
        }
    }
}
