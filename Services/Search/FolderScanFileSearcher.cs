using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace wSpot.Services
{
    /// <summary>
    /// The fallback for when Everything isn't available. It walks a few well-known
    /// folders (Desktop, Documents, Downloads) once in the background, keeps the file
    /// paths in memory, and matches typed words against that list.
    ///
    /// Far smaller in scope than Everything (three folders instead of every drive),
    /// but it works on any Windows PC with nothing extra installed, which is what
    /// keeps wSpot usable on a machine we don't control (for example, a demo laptop).
    ///
    /// Matching follows the same rule as Everything: a file matches when its NAME
    /// contains every typed word. Fuzzy ranking happens afterwards, in the ViewModel.
    /// </summary>
    public class FolderScanFileSearcher
    {
        private const int MaxIndexedFiles = 200_000;
        private const int MaxItemsPerRoot = 40_000; // prevents one huge folder from starving other user folders
        private static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(1);

        private static readonly EnumerationOptions ScanOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false, // we recurse ourselves so we can skip noise folders
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
        };

        private string[] _roots;
        private readonly string[] _baseRoots;
        private string[] _excludedPrefixes = Array.Empty<string>();
        private int _maxFolderDepth = AppSettingsService.DefaultSearchDepth;
        private readonly object _lock = new object();

        public int MaxFolderDepth
        {
            get { lock (_lock) return _maxFolderDepth; }
        }

        private (List<string> Files, List<string> Folders)? _index; // finished file and folder paths
        private Task? _buildTask;              // the scan currently running or last run
        private DateTime _builtAtUtc = DateTime.MinValue;

        public FolderScanFileSearcher(IEnumerable<string>? roots = null)
        {
            _baseRoots = (roots ?? DefaultRoots())
                .Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _roots = _baseRoots;
        }

        /// <summary>Updates extra user-configured folders, excluded prefixes, and optional max recursion depth, optionally triggering a background refresh.</summary>
        public void UpdatePreferences(IReadOnlyList<string> extraFolders, IReadOnlyList<string> excludedFolders, bool warmUp = true, int? maxFolderDepth = null)
        {
            string[] mergedRoots = _baseRoots
                .Concat(extraFolders.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            string[] normalizedExclusions = excludedFolders
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => f.Trim().TrimEnd('\\', '/') + "\\")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            lock (_lock)
            {
                _roots = mergedRoots;
                _excludedPrefixes = normalizedExclusions;
                if (maxFolderDepth.HasValue)
                    _maxFolderDepth = AppSettingsService.ClampSearchDepth(maxFolderDepth.Value);
                _builtAtUtc = DateTime.MinValue;
            }

            if (warmUp)
                EnsureFresh();
        }

        /// <summary>Human-readable list of what gets searched, e.g. "Desktop, Documents, Downloads".</summary>
        public string Description =>
            _roots.Length == 0
                ? "no folders"
                : string.Join(", ", _roots.Select(r => Path.GetFileName(r.TrimEnd('\\', '/'))));

        /// <summary>Starts the first scan in the background so it's ready by the first search.</summary>
        public void WarmUp() => EnsureFresh();

        public async Task<(IReadOnlyList<string> Files, IReadOnlyList<string> Folders)> SearchAsync(string query, int maxResults, CancellationToken cancellationToken)
        {
            EnsureFresh();

            (List<string> Files, List<string> Folders)? snapshot;
            Task? building;

            lock (_lock)
            {
                snapshot = _index;
                building = _buildTask;
            }

            // Very first search: there is nothing to search yet, so wait for the first scan.
            if (snapshot is null && building is not null)
            {
                await building.WaitAsync(cancellationToken).ConfigureAwait(false);

                lock (_lock)
                {
                    snapshot = _index;
                }
            }

            if (snapshot is null) return (Array.Empty<string>(), Array.Empty<string>());

            var index = snapshot.Value;
            return await Task.Run(() =>
            {
                var matchedFiles = Match(index.Files, query, maxResults, cancellationToken);
                var matchedFolders = Match(index.Folders, query, Math.Max(50, maxResults), cancellationToken);
                return ((IReadOnlyList<string>)matchedFiles, (IReadOnlyList<string>)matchedFolders);
            }, cancellationToken).ConfigureAwait(false);
        }

        private static IEnumerable<string> DefaultRoots()
        {
            // Ordered by everyday launcher priority so important folders are scanned first.
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        }

        /// <summary>
        /// Starts a rescan if there is none yet, or the last one is over a minute old,
        /// so a file you just downloaded shows up. Searches keep using the old list
        /// until the new one is ready.
        /// </summary>
        private void EnsureFresh()
        {
            lock (_lock)
            {
                if (_buildTask is { IsCompleted: false }) return;                               // a scan is already running
                if (_index is not null && DateTime.UtcNow - _builtAtUtc < RefreshAfter) return; // current enough

                _buildTask = Task.Run(() =>
                {
                    var fresh = BuildIndex();

                    lock (_lock)
                    {
                        _index = fresh;
                        _builtAtUtc = DateTime.UtcNow;
                    }
                });
            }
        }

        private (List<string> Files, List<string> Folders) BuildIndex()
        {
            string[] rootsSnapshot;
            string[] excludedSnapshot;
            int maxDepthSnapshot;
            lock (_lock)
            {
                rootsSnapshot = _roots;
                excludedSnapshot = _excludedPrefixes;
                maxDepthSnapshot = _maxFolderDepth;
            }

            var files = new List<string>();
            var folders = new List<string>();

            foreach (string root in rootsSnapshot)
            {
                if (AppSettingsService.IsExcludedByUser(root, excludedSnapshot))
                    continue;

                int remainingTotal = MaxIndexedFiles - (files.Count + folders.Count);
                if (remainingTotal <= 0) break;

                int rootBudget = Math.Min(MaxItemsPerRoot, remainingTotal);
                int rootCount = 0;
                Scan(root, root, 0, maxDepthSnapshot, excludedSnapshot, files, folders, ref rootCount, rootBudget);
            }

            return (files, folders);
        }

        private static void Scan(string root, string directory, int depth, int maxFolderDepth, string[] excludedPrefixes, List<string> files, List<string> folders, ref int rootCount, int rootBudget)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory, "*", ScanOptions))
                {
                    if (IsRelativeFileNoise(root, file) || AppSettingsService.IsExcludedByUser(file, excludedPrefixes)) continue;

                    files.Add(file);
                    if (++rootCount >= rootBudget) return;
                }

                if (depth >= maxFolderDepth) return;

                foreach (string subfolder in Directory.EnumerateDirectories(directory, "*", ScanOptions))
                {
                    if (AppSettingsService.IsExcludedByUser(subfolder, excludedPrefixes)) continue;

                    // Check relative to the scanned root so explicit roots (e.g. temp/test or custom paths)
                    // aren't skipped as a whole, while nested node_modules/.git/.vscode/bin\Debug still are.
                    string relativeSub = Path.GetRelativePath(root, subfolder);
                    if (FileResultFilter.IsInNoiseFolder("\\" + relativeSub + "\\")) continue;

                    folders.Add(subfolder);
                    if (++rootCount >= rootBudget) return;

                    Scan(root, subfolder, depth + 1, maxFolderDepth, excludedPrefixes, files, folders, ref rootCount, rootBudget);
                    if (rootCount >= rootBudget) return;
                }
            }
            catch (Exception)
            {
                // A folder we can't read (permissions, vanished, path too long...) is skipped.
            }
        }

        private static bool IsRelativeFileNoise(string root, string filePath)
        {
            // Check extension noise (dll, sys, tmp, etc.) on the file name itself.
            if (FileResultFilter.IsNoise(Path.GetFileName(filePath))) return true;

            string relativeDir = Path.GetDirectoryName(Path.GetRelativePath(root, filePath)) ?? string.Empty;
            if (relativeDir.Length == 0 || relativeDir == ".") return false;

            return FileResultFilter.IsInNoiseFolder("\\" + relativeDir + "\\");
        }

        private static List<string> Match(List<string> index, string query, int maxResults, CancellationToken cancellationToken)
        {
            string[] terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length == 0) return new List<string>();

            string compactQuery = string.Concat(terms);
            var matches = new List<(string FullPath, int Score)>();
            int checkedCount = 0;

            foreach (string fullPath in index)
            {
                // Looking at the cancellation flag every few thousand files is cheap enough.
                if ((++checkedCount & 0x0FFF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                string name = Path.GetFileName(fullPath);
                if (!ContainsAllTerms(name, terms)) continue;

                matches.Add((fullPath, FuzzyMatcher.Score(compactQuery, name) ?? 0));
            }

            return matches
                .OrderByDescending(m => m.Score)
                .Take(maxResults)
                .Select(m => m.FullPath)
                .ToList();
        }

        private static bool ContainsAllTerms(string name, string[] terms)
        {
            foreach (string term in terms)
            {
                if (name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) return false;
            }

            return true;
        }
    }
}
