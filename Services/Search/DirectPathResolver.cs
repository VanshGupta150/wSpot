using System;
using System.IO;
using wSpot.Models;

namespace wSpot.Services
{
    /// <summary>
    /// Detects direct filesystem paths typed or pasted into wSpot (including quoted paths,
    /// ~ for the user profile, and %ENV% variables) so users can open any file, folder,
    /// or executable immediately without waiting on search indexing.
    /// </summary>
    public static class DirectPathResolver
    {
        public static bool TryResolve(string? rawQuery, out AppEntry? entry, out string? missingPath)
        {
            entry = null;
            missingPath = null;

            string cleaned = NormalizeCandidate(rawQuery);
            if (!LooksLikePath(cleaned))
                return false;

            try
            {
                if (cleaned.Length == 2 && char.IsAsciiLetter(cleaned[0]) && cleaned[1] == ':')
                    cleaned += "\\";

                string fullPath = Path.GetFullPath(cleaned);

                if (Directory.Exists(fullPath))
                {
                    string folderName = Path.GetFileName(fullPath.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(folderName))
                        folderName = fullPath;

                    entry = new AppEntry
                    {
                        Kind = ResultKind.Folder,
                        Name = folderName,
                        TargetPath = fullPath,
                        Description = fullPath,
                        TrackUsage = true
                    };
                    return true;
                }

                if (File.Exists(fullPath))
                {
                    string ext = Path.GetExtension(fullPath);
                    bool isAppLike = ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                                  || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                                  || ext.Equals(".msi", StringComparison.OrdinalIgnoreCase);

                    entry = new AppEntry
                    {
                        Kind = isAppLike ? ResultKind.App : ResultKind.File,
                        Name = isAppLike ? Path.GetFileNameWithoutExtension(fullPath) : Path.GetFileName(fullPath),
                        TargetPath = fullPath,
                        Description = fullPath,
                        TrackUsage = true
                    };
                    return true;
                }

                missingPath = fullPath;
                return false;
            }
            catch
            {
                return false;
            }
        }

        public static string NormalizeCandidate(string? rawQuery)
        {
            string s = (rawQuery ?? string.Empty).Trim();
            if (s.Length >= 2 &&
                ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            {
                s = s.Substring(1, s.Length - 2).Trim();
            }

            if (s.Length == 0) return string.Empty;

            if (s == "~" || s.StartsWith("~\\", StringComparison.Ordinal) || s.StartsWith("~/", StringComparison.Ordinal))
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(profile))
                    s = s.Length == 1 ? profile : Path.Combine(profile, s.Substring(2));
            }

            if (s.Contains('%', StringComparison.Ordinal))
                s = Environment.ExpandEnvironmentVariables(s);

            return s.Replace('/', '\\');
        }

        public static bool IsUncPath(string candidate) =>
            !string.IsNullOrWhiteSpace(candidate) && candidate.StartsWith(@"\\", StringComparison.Ordinal) && candidate.Length > 2;

        public static bool LooksLikePath(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                return false;

            // Drive root or drive path: C: , C:\...
            if (candidate.Length >= 2 && char.IsAsciiLetter(candidate[0]) && candidate[1] == ':')
                return candidate.Length == 2 || candidate[2] == '\\';

            // UNC path: \\server\share...
            if (IsUncPath(candidate))
                return true;

            return false;
        }
    }
}
