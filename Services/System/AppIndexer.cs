using System;
using System.Collections.Generic;
using System.IO;
using wSpot.Models;

namespace wSpot.Services
{
    /// <summary>
    /// Scans the two Start Menu locations Windows uses — the all-users
    /// folder and the current user's own folder — for .lnk shortcuts,
    /// and resolves each one via ShortcutResolver.
    /// </summary>
    public static class AppIndexer
    {
        public static List<AppEntry> ScanInstalledApps()
        {
            var results = new List<AppEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var startMenuFolders = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            };

            foreach (var folder in startMenuFolders)
            {
                if (!Directory.Exists(folder)) continue;

                var shortcuts = Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories);

                foreach (var shortcutPath in shortcuts)
                {
                    try
                    {
                        string name = Path.GetFileNameWithoutExtension(shortcutPath);
                        if (!seen.Add(name)) continue;

                        var (targetPath, arguments) = ShortcutResolver.Resolve(shortcutPath);

                        // If ShortcutResolver cannot extract an exe path (e.g. UWP / Windows Store apps,
                        // shell links), keep the shortcut path itself so UseShellExecute can launch it.
                        string effectiveTarget = string.IsNullOrWhiteSpace(targetPath) ? shortcutPath : targetPath;

                        results.Add(new AppEntry
                        {
                            Name = name,
                            TargetPath = effectiveTarget,
                            Arguments = arguments
                        });
                    }
                    catch
                    {
                        continue;
                    }
                }
            }

            // Also enumerate Microsoft Store (UWP) apps from shell:AppsFolder
            try
            {
                ScanStoreApps(results, seen);
            }
            catch
            {
                // Non-fatal: if Store apps cannot be enumerated on this system, classic apps still work
            }

            return results;
        }

        private static void ScanStoreApps(List<AppEntry> results, HashSet<string> seen)
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return;

            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return;

            dynamic? folder = shell.NameSpace("shell:AppsFolder");
            if (folder == null) return;

            foreach (dynamic item in folder.Items())
            {
                try
                {
                    string name = item.Name;
                    string path = item.Path;

                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith("@{", StringComparison.Ordinal))
                        continue;

                    // Only UWP / Store apps have an AppUserModelID containing '!'
                    // Classic apps already have .lnk shortcuts scanned from Start Menu
                    if (string.IsNullOrWhiteSpace(path) || !path.Contains("!"))
                        continue;

                    if (!seen.Add(name))
                        continue;

                    results.Add(new AppEntry
                    {
                        Name = name,
                        TargetPath = @"shell:AppsFolder\" + path,
                        Arguments = string.Empty
                    });
                }
                catch
                {
                    continue;
                }
            }
        }
    }
}
