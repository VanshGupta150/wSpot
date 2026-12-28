using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using wSpot.Models;
using wSpot.Services;
using wSpot.ViewModels;
using Xunit;

namespace wSpot.Tests
{
    public class LauncherModesTests
    {
        [Fact]
        public void QueryModeParser_ParsesAllPrefixesAndLeavesNormalQueriesAlone()
        {
            Assert.Equal(new ParsedQuery(QueryMode.Calculator, "2+2"), QueryModeParser.Parse("=2+2"));
            Assert.Equal(new ParsedQuery(QueryMode.Shell, "ipconfig"), QueryModeParser.Parse(">ipconfig"));
            Assert.Equal(new ParsedQuery(QueryMode.Ai, "what is oop"), QueryModeParser.Parse("? what is oop"));
            Assert.Equal(new ParsedQuery(QueryMode.Ai, "hello"), QueryModeParser.Parse("ai hello"));
            Assert.Equal(new ParsedQuery(QueryMode.FilesOnly, "resume"), QueryModeParser.Parse("f resume"));
            Assert.Equal(new ParsedQuery(QueryMode.AppsOnly, "chrome"), QueryModeParser.Parse("a chrome"));
            Assert.Equal(new ParsedQuery(QueryMode.SettingsOnly, "wifi"), QueryModeParser.Parse("s wifi"));
            Assert.Equal(new ParsedQuery(QueryMode.Windows, "code"), QueryModeParser.Parse("w code"));
            Assert.Equal(new ParsedQuery(QueryMode.Clipboard, ""), QueryModeParser.Parse("cb"));
            Assert.Equal(new ParsedQuery(QueryMode.Clipboard, "http"), QueryModeParser.Parse("clip http"));

            Assert.Equal(new ParsedQuery(QueryMode.All, "fs"), QueryModeParser.Parse("fs"));
            Assert.Equal(new ParsedQuery(QueryMode.All, "app"), QueryModeParser.Parse("app"));
            Assert.Equal(new ParsedQuery(QueryMode.All, "settings"), QueryModeParser.Parse("settings"));
            Assert.Equal(new ParsedQuery(QueryMode.All, "water"), QueryModeParser.Parse("water"));
            Assert.Equal(new ParsedQuery(QueryMode.All, "air"), QueryModeParser.Parse("air"));
        }

        [Fact]
        public void QueryModeParser_PreservesTrailingSpaceForBarePrefixes()
        {
            Assert.Equal(new ParsedQuery(QueryMode.SettingsOnly, ""), QueryModeParser.Parse("s "));
            Assert.Equal(new ParsedQuery(QueryMode.Windows, ""), QueryModeParser.Parse("w "));
            Assert.Equal(new ParsedQuery(QueryMode.FilesOnly, ""), QueryModeParser.Parse("f "));
            Assert.Equal(new ParsedQuery(QueryMode.AppsOnly, ""), QueryModeParser.Parse("a "));
            Assert.Equal(new ParsedQuery(QueryMode.Clipboard, ""), QueryModeParser.Parse("clip "));
            Assert.Equal(new ParsedQuery(QueryMode.Clipboard, ""), QueryModeParser.Parse("cb "));

            Assert.Equal(new ParsedQuery(QueryMode.All, "s"), QueryModeParser.Parse("s"));
            Assert.Equal(new ParsedQuery(QueryMode.All, "w"), QueryModeParser.Parse("w"));
        }

        [Fact]
        public void ClipboardHistoryService_RecordsDedupesPromotesCapsAndFilters()
        {
            var history = new ClipboardHistoryService(maxItems: 3);

            history.RecordText("   ");
            history.RecordText(new string('x', ClipboardHistoryService.MaxClipLength + 1));
            Assert.Equal(0, history.Count);

            history.RecordText("alpha note");
            history.RecordText("https://example.com");
            history.RecordText("gamma");
            history.RecordText("alpha note");

            Assert.Equal(3, history.Count);
            Assert.Equal("alpha note", history.GetClips()[0].Text);

            history.RecordText("delta");
            Assert.Equal(3, history.Count);
            Assert.DoesNotContain(history.GetClips(), c => c.Text == "https://example.com");

            Assert.Single(history.GetClips("del"));

            history.Clear();
            Assert.Equal(0, history.Count);
        }

        [Fact]
        public void ClipboardHistoryService_SkipsPasswordManagerAndExcludedClips()
        {
            Assert.True(ClipboardHistoryService.ShouldSkipSensitiveClip(hasExcludeFromMonitorFormat: true, canIncludeInHistoryValue: null));
            Assert.True(ClipboardHistoryService.ShouldSkipSensitiveClip(hasExcludeFromMonitorFormat: false, canIncludeInHistoryValue: 0));
            Assert.False(ClipboardHistoryService.ShouldSkipSensitiveClip(hasExcludeFromMonitorFormat: false, canIncludeInHistoryValue: 1));
            Assert.False(ClipboardHistoryService.ShouldSkipSensitiveClip(hasExcludeFromMonitorFormat: false, canIncludeInHistoryValue: null));

            Assert.Equal(0, ClipboardHistoryService.TryReadDwordFlag(BitConverter.GetBytes(0)));
            Assert.Equal(1, ClipboardHistoryService.TryReadDwordFlag(new MemoryStream(BitConverter.GetBytes(1))));
        }

        [Fact]
        public void DirectPathResolver_IsUncPath_DetectsNetworkPathsOnly()
        {
            Assert.True(DirectPathResolver.IsUncPath(@"\\server\share"));
            Assert.False(DirectPathResolver.IsUncPath(@"C:\Windows"));
            Assert.False(DirectPathResolver.IsUncPath(@"\\"));
        }

        [Fact]
        public void DirectPathResolver_ResolvesFoldersFilesAppsEnvVarsAndMissingPaths()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_path_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string docFile = Path.Combine(tempDir, "notes.txt");
                string exeFile = Path.Combine(tempDir, "tool.exe");
                File.WriteAllText(docFile, "hi");
                File.WriteAllText(exeFile, "bin");

                Assert.True(DirectPathResolver.TryResolve($"\"{tempDir}\"", out var folderEntry, out var missing1));
                Assert.Null(missing1);
                Assert.Equal(ResultKind.Folder, folderEntry!.Kind);
                Assert.Equal(tempDir, folderEntry.TargetPath);

                Assert.True(DirectPathResolver.TryResolve(docFile, out var fileEntry, out _));
                Assert.Equal(ResultKind.File, fileEntry!.Kind);
                Assert.Equal("notes.txt", fileEntry.Name);

                Assert.True(DirectPathResolver.TryResolve(exeFile, out var exeEntry, out _));
                Assert.Equal(ResultKind.App, exeEntry!.Kind);
                Assert.Equal("tool", exeEntry.Name);

                Assert.True(DirectPathResolver.TryResolve("%WINDIR%", out var winDir, out _));
                Assert.Equal(ResultKind.Folder, winDir!.Kind);

                string fakePath = Path.Combine(tempDir, "does_not_exist_12345");
                Assert.False(DirectPathResolver.TryResolve(fakePath, out var noEntry, out var missing2));
                Assert.Null(noEntry);
                Assert.Equal(fakePath, missing2);

                Assert.False(DirectPathResolver.TryResolve("Camera Roll", out _, out var missing3));
                Assert.Null(missing3);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void ShellCommandHelper_BuildsZeroFlashDirectLaunchForGuiCommands()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_shell_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                Assert.True(ShellCommandHelper.TryBuildDirectLaunch("start .", tempDir, out var startDot));
                Assert.Equal(ResultKind.Folder, startDot!.Kind);
                Assert.Equal(tempDir, startDot.TargetPath);

                Assert.True(ShellCommandHelper.TryBuildDirectLaunch("explorer .", tempDir, out var expDot));
                Assert.Equal("explorer.exe", expDot!.TargetPath);
                Assert.Contains(tempDir, expDot.Arguments);

                Assert.True(ShellCommandHelper.TryBuildDirectLaunch("start https://example.com", tempDir, out var startUrl));
                Assert.Equal("https://example.com", startUrl!.TargetPath);

                Assert.True(ShellCommandHelper.TryBuildDirectLaunch($"start \"\" \"{tempDir}\"", tempDir, out var startQuoted));
                Assert.Equal(tempDir, startQuoted!.TargetPath);

                Assert.True(ShellCommandHelper.TryBuildDirectLaunch("notepad", tempDir, out var notepad));
                Assert.Equal("notepad", notepad!.TargetPath);

                Assert.False(ShellCommandHelper.TryBuildDirectLaunch("ipconfig", tempDir, out _));
                Assert.False(ShellCommandHelper.TryBuildDirectLaunch("git status", tempDir, out _));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void ResultRanker_QuickModes_FilterStrictlyAndIncludeColorSwatch()
        {
            var apps = new List<AppEntry> { new AppEntry { Name = "AlphaApp", TargetPath = @"C:\Alpha.exe", Kind = ResultKind.App } };
            var commands = new List<AppEntry>
            {
                new AppEntry { Name = "AlphaSetting", TargetPath = "ms-settings:display", Kind = ResultKind.Setting },
                new AppEntry { Name = "AlphaCommand", TargetPath = "cmd", Kind = ResultKind.Command }
            };
            var files = new List<AppEntry> { new AppEntry { Name = "alpha.txt", TargetPath = @"C:\alpha.txt", Kind = ResultKind.File } };
            var usage = new Dictionary<string, UsageRecord>();
            var now = DateTime.UtcNow;

            var filesOnly = ResultRanker.Rank("alpha", apps, commands, files, true, usage, now, null, QueryMode.FilesOnly);
            Assert.Single(filesOnly);
            Assert.Equal(ResultKind.File, filesOnly[0].Entry.Kind);

            var appsOnly = ResultRanker.Rank("alpha", apps, commands, files, true, usage, now, null, QueryMode.AppsOnly);
            Assert.Single(appsOnly);
            Assert.Equal(ResultKind.App, appsOnly[0].Entry.Kind);

            var settingsOnly = ResultRanker.Rank("alpha", apps, commands, files, true, usage, now, null, QueryMode.SettingsOnly);
            Assert.Single(settingsOnly);
            Assert.Equal(ResultKind.Setting, settingsOnly[0].Entry.Kind);

            var calcOnly = ResultRanker.Rank("#FF5733", apps, commands, files, true, usage, now, null, QueryMode.Calculator);
            Assert.Single(calcOnly);
            Assert.Equal(ResultKind.Calculator, calcOnly[0].Entry.Kind);
            Assert.Equal("#FF5733", calcOnly[0].Entry.PreviewColorHex);
        }

        [Fact]
        public void MainViewModel_ModesDirectPathsAndStartDotWorkEndToEnd()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_modes_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var db = new AppDatabase(Path.Combine(tempDir, "test.db"));
                var clipboard = new ClipboardHistoryService();
                clipboard.RecordText("git status");
                clipboard.RecordText("https://github.com");

                var vm = new MainViewModel(db, clipboard)
                {
                    OpenWindowsProvider = () => new List<OpenWindowInfo>
                    {
                        new OpenWindowInfo(new IntPtr(101), "MainViewModel.cs - Visual Studio Code", "Code"),
                        new OpenWindowInfo(new IntPtr(102), "Inbox - Browser", "chrome")
                    }
                };

                vm.SearchText = "w code";
                Assert.Single(vm.Results);
                Assert.Equal(ResultKind.Window, vm.Results[0].Entry.Kind);
                Assert.Contains("Visual Studio Code", vm.Results[0].Name);

                vm.SearchText = "cb status";
                Assert.Single(vm.Results);
                Assert.Equal(ResultKind.Clipboard, vm.Results[0].Entry.Kind);
                Assert.Equal("git status", vm.Results[0].Name);

                vm.SearchText = "s ";
                Assert.NotEmpty(vm.Results);
                Assert.All(vm.Results, r => Assert.Equal(ResultKind.Setting, r.Entry.Kind));

                vm.SearchText = tempDir;
                Assert.Single(vm.Results);
                Assert.Equal(ResultKind.Folder, vm.Results[0].Entry.Kind);
                Assert.Equal(tempDir, vm.Results[0].Entry.TargetPath);

                vm.SearchText = ">ipconfig";
                Assert.Equal(ActivePanelMode.Terminal, vm.ActiveMode);
                Assert.Empty(vm.Results);

                vm.SearchText = "? what is recursion";
                Assert.Equal(ActivePanelMode.Ai, vm.ActiveMode);
                Assert.Empty(vm.Results);

                vm.SearchText = "=10 km to miles";
                Assert.Single(vm.Results);
                Assert.Equal(ResultKind.Calculator, vm.Results[0].Entry.Kind);
                Assert.Contains("mi", vm.Results[0].Name);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
