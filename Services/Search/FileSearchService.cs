using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace wSpot.Services
{
    public enum FileSearchSource
    {
        Everything,
        WindowsSearch,
        FolderScan
    }

    /// <summary>
    /// What a file search found, and which engine found it. Note is empty when all is
    /// well, or a short explanation for the UI when we had to fall back.
    /// </summary>
    public sealed record FileSearchResult(
        IReadOnlyList<string> Files,
        IReadOnlyList<string> Folders,
        FileSearchSource Source,
        string Note,
        string EngineName = "");

    /// <summary>
    /// The one place the rest of the app asks for files. Uses a 3-tier fallback chain:
    ///   Tier 1: Everything IPC (fastest, full-drive)
    ///   Tier 2: Windows Search Index (SYSTEMINDEX via ADODB, built into Windows)
    ///   Tier 3: Built-in FolderScan across 6 user folders + custom folders
    /// </summary>
    public class FileSearchService
    {
        // How many candidate files to ask for; the ViewModel then ranks and trims them.
        private const int CandidateCount = 100;

        // After Everything or Windows Search fails we back off briefly so we don't repeat
        // failing IPC/COM calls on every keystroke.
        private static readonly TimeSpan EverythingRetryDelay = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan WindowsSearchRetryDelay = TimeSpan.FromSeconds(30);

        private readonly EverythingClient _everything;
        private readonly WindowsSearchClient? _windowsSearch;
        private readonly FolderScanFileSearcher _fallback;

        private volatile string[] _excludedPrefixes = Array.Empty<string>();
        private volatile FolderScanFileSearcher? _extraFolderScanner;
        private DateTime _everythingRetryAtUtc = DateTime.MinValue;
        private DateTime _windowsSearchRetryAtUtc = DateTime.MinValue;
        private string _everythingStatusPrefix = string.Empty;
        private string _fallbackNote = string.Empty;

        /// <summary>Default production constructor with all 3 search tiers enabled.</summary>
        public FileSearchService()
            : this(new EverythingClient(), new FolderScanFileSearcher(), new WindowsSearchClient())
        {
        }

        /// <summary>
        /// Injectable constructor for tests. When callers inject fakes without specifying
        /// <paramref name="windowsSearch"/>, Tier 2 stays disabled so tests remain deterministic
        /// regardless of whether the host machine has WSearch running.
        /// </summary>
        public FileSearchService(
            EverythingClient? everything,
            FolderScanFileSearcher? fallback,
            WindowsSearchClient? windowsSearch = null)
        {
            _everything = everything ?? new EverythingClient();
            _fallback = fallback ?? new FolderScanFileSearcher();
            _windowsSearch = windowsSearch;
        }

        /// <summary>Applies user-configured extra folders, excluded folder prefixes, and optional max scan depth.</summary>
        public void UpdateFolderPreferences(IReadOnlyList<string> extraFolders, IReadOnlyList<string> excludedFolders, int? maxFolderDepth = null)
        {
            string[] normalizedExcluded = excludedFolders
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => f.Trim().TrimEnd('\\', '/') + "\\")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            _excludedPrefixes = normalizedExcluded;

            int effectiveDepth = maxFolderDepth.HasValue
                ? AppSettingsService.ClampSearchDepth(maxFolderDepth.Value)
                : _fallback.MaxFolderDepth;

            string[] validExtra = extraFolders
                .Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (validExtra.Length > 0)
            {
                var extraScanner = new FolderScanFileSearcher(validExtra);
                extraScanner.UpdatePreferences(Array.Empty<string>(), excludedFolders, warmUp: false, maxFolderDepth: effectiveDepth);
                _extraFolderScanner = extraScanner;
            }
            else
            {
                _extraFolderScanner = null;
            }

            _fallback.UpdatePreferences(extraFolders, excludedFolders, warmUp: true, maxFolderDepth: effectiveDepth);
        }

        /// <summary>True when Everything is currently running and reachable via IPC.</summary>
        public bool IsEverythingRunning => _everything.IsEverythingRunning;

        /// <summary>True when Windows Search Tier 2 fallback is configured on this service.</summary>
        public bool IsWindowsSearchEnabled => _windowsSearch is not null;

        /// <summary>
        /// Call once at startup. Warms up whichever fallback tier will be used if Everything
        /// isn't running, so the first search feels fast on every PC.
        /// </summary>
        public void WarmUp()
        {
            if (_everything.IsEverythingRunning)
                return;

            if (_windowsSearch is not null)
                _windowsSearch.WarmUp();
            else
                _fallback.WarmUp();
        }

        public async Task<FileSearchResult> SearchAsync(string query, CancellationToken cancellationToken)
        {
            string[] excluded = _excludedPrefixes;

            // Tier 1: Everything IPC (full-drive, ~10–100 ms)
            if (DateTime.UtcNow >= _everythingRetryAtUtc)
            {
                EverythingResult result = await _everything
                    .SearchAsync(query, CandidateCount, cancellationToken)
                    .ConfigureAwait(false);

                if (result.Status == EverythingStatus.Available)
                {
                    List<string> files = result.FilePaths
                        .Where(path => !FileResultFilter.IsNoise(path) && !AppSettingsService.IsExcludedByUser(path, excluded))
                        .ToList();
                    List<string> folders = result.FolderPaths
                        .Where(path => !FileResultFilter.IsInNoiseFolder(path + "\\") && !AppSettingsService.IsExcludedByUser(path, excluded))
                        .ToList();
                    string engineTag = result.UsedIpc
                        ? (string.IsNullOrEmpty(result.TimingNote) ? "EverythingIPC" : $"EverythingIPC({result.TimingNote})")
                        : "EverythingCLI";

                    return new FileSearchResult(
                        files,
                        folders,
                        FileSearchSource.Everything,
                        string.Empty,
                        engineTag);
                }

                _everythingRetryAtUtc = DateTime.UtcNow + EverythingRetryDelay;
                (_everythingStatusPrefix, _fallbackNote) = result.Status switch
                {
                    EverythingStatus.NotInstalled => (
                        "Using Windows Search Index (install Everything for faster full-drive search)",
                        "Everything not installed — searching user folders (install Everything for full-drive search)"),
                    EverythingStatus.NotRunning => (
                        "Everything isn't running — using Windows Search Index",
                        "Everything isn't running — searching user folders (start Everything for full-drive search)"),
                    _ => (
                        result.Message + " — using Windows Search Index",
                        result.Message + " — searching user folders only")
                };
            }

            // Tier 2: Windows Search Index (SYSTEMINDEX via ADODB)
            if (_windowsSearch is not null && DateTime.UtcNow >= _windowsSearchRetryAtUtc)
            {
                WindowsSearchResult wsResult = await _windowsSearch
                    .SearchAsync(query, CandidateCount, cancellationToken)
                    .ConfigureAwait(false);

                if (wsResult.Status == WindowsSearchStatus.Available)
                {
                    List<string> files = wsResult.FilePaths
                        .Where(path => !FileResultFilter.IsNoise(path) && !AppSettingsService.IsExcludedByUser(path, excluded))
                        .ToList();
                    List<string> folders = wsResult.FolderPaths
                        .Where(path => !FileResultFilter.IsInNoiseFolder(path + "\\") && !AppSettingsService.IsExcludedByUser(path, excluded))
                        .ToList();

                    // Also include custom folders explicitly added in wSpot Settings, because Windows Search
                    // often doesn't index secondary drives (e.g., D:\Projects) by default.
                    FolderScanFileSearcher? extraScanner = _extraFolderScanner;
                    if (extraScanner is not null)
                    {
                        var (extraFiles, extraFolders) = await extraScanner
                            .SearchAsync(query, CandidateCount, cancellationToken)
                            .ConfigureAwait(false);

                        MergeUnique(files, extraFiles, excluded);
                        MergeUnique(folders, extraFolders, excluded);
                    }

                    string wsTag = string.IsNullOrEmpty(wsResult.TimingNote)
                        ? "WindowsSearch"
                        : $"WindowsSearch({wsResult.TimingNote})";

                    string note = string.IsNullOrEmpty(_everythingStatusPrefix)
                        ? "Using Windows Search Index (install Everything for faster full-drive search)"
                        : _everythingStatusPrefix;

                    return new FileSearchResult(files, folders, FileSearchSource.WindowsSearch, note, wsTag);
                }

                _windowsSearchRetryAtUtc = DateTime.UtcNow + WindowsSearchRetryDelay;
                _fallback.WarmUp();
            }

            // Tier 3: Built-in FolderScan fallback across 6 user folders + extra folders
            var fallback = await _fallback
                .SearchAsync(query, CandidateCount, cancellationToken)
                .ConfigureAwait(false);

            return new FileSearchResult(fallback.Files, fallback.Folders, FileSearchSource.FolderScan, _fallbackNote, "FolderScan");
        }

        private static void MergeUnique(List<string> target, IReadOnlyList<string> additions, string[] excluded)
        {
            if (additions.Count == 0) return;

            var seen = new HashSet<string>(target, StringComparer.OrdinalIgnoreCase);
            foreach (string path in additions)
            {
                if (!AppSettingsService.IsExcludedByUser(path, excluded) && seen.Add(path))
                    target.Add(path);
            }
        }
    }
}
