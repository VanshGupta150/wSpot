using System;
using System.IO;
using System.Runtime.InteropServices;

namespace wSpot.Services
{
    /// <summary>
    /// Reads, creates, and removes the user's Windows Startup folder shortcut (wSpot.lnk)
    /// without any external dependencies.
    /// </summary>
    public static class StartupShortcutHelper
    {
        public static string GetShortcutPath() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            "wSpot.lnk");

        public static bool IsEnabled()
        {
            try
            {
                return File.Exists(GetShortcutPath());
            }
            catch
            {
                return false;
            }
        }

        public static bool SetEnabled(bool enabled, string? executablePath, out string? error)
        {
            error = null;
            string linkPath = GetShortcutPath();

            try
            {
                if (!enabled)
                {
                    if (File.Exists(linkPath))
                        File.Delete(linkPath);
                    return true;
                }

                string? target = string.IsNullOrWhiteSpace(executablePath)
                    ? Environment.ProcessPath
                    : executablePath;

                if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
                {
                    error = "Could not locate wSpot.exe to create the startup shortcut.";
                    return false;
                }

                string? workingDir = Path.GetDirectoryName(target);
                Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);

                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType is null)
                {
                    error = "Windows Script Host is unavailable on this PC.";
                    return false;
                }

                dynamic shell = Activator.CreateInstance(shellType)!;
                try
                {
                    dynamic shortcut = shell.CreateShortcut(linkPath);
                    shortcut.TargetPath = target;
                    shortcut.WorkingDirectory = workingDir ?? string.Empty;
                    shortcut.Description = "wSpot Quick Launcher";
                    shortcut.Save();
                    Marshal.FinalReleaseComObject(shortcut);
                }
                finally
                {
                    Marshal.FinalReleaseComObject(shell);
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to update startup setting: " + ex.Message;
                return false;
            }
        }
    }
}
