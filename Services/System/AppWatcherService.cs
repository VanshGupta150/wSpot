using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using wSpot.Models;

namespace wSpot.Services
{
    /// <summary>
    /// Watches the Start Menu shortcut folders in the background and triggers a
    /// debounced app re-scan when programs are installed or uninstalled so newly
    /// added apps show up without restarting wSpot.
    /// </summary>
    public sealed class AppWatcherService : IDisposable
    {
        private static readonly TimeSpan DebounceDelay = TimeSpan.FromSeconds(2);

        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private readonly Action<List<AppEntry>> _onAppsUpdated;
        private readonly object _gate = new object();
        private Timer? _debounceTimer;
        private bool _disposed;
        private int _isScanning;

        public AppWatcherService(Action<List<AppEntry>> onAppsUpdated)
        {
            _onAppsUpdated = onAppsUpdated;
        }

        public void Start()
        {
            if (_disposed) return;

            string[] startMenuFolders =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            };

            foreach (string folder in startMenuFolders)
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                    continue;

                try
                {
                    var watcher = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = true,
                        Filter = "*.lnk",
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };

                    watcher.Created += OnFileSystemChanged;
                    watcher.Deleted += OnFileSystemChanged;
                    watcher.Renamed += OnFileSystemChanged;
                    watcher.Changed += OnFileSystemChanged;
                    watcher.Error += (_, _) => { /* Ignore transient buffer overflows */ };

                    _watchers.Add(watcher);
                }
                catch
                {
                    // Non-fatal: app still works with startup index.
                }
            }
        }

        private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
        {
            if (_disposed) return;

            lock (_gate)
            {
                if (_disposed) return;
                _debounceTimer?.Dispose();
                _debounceTimer = new Timer(_ => RescanInBackground(), null, DebounceDelay, Timeout.InfiniteTimeSpan);
            }
        }

        private void RescanInBackground()
        {
            if (_disposed) return;
            if (Interlocked.CompareExchange(ref _isScanning, 1, 0) != 0)
                return;

            _ = Task.Run(() =>
            {
                try
                {
                    var fresh = AppIndexer.ScanInstalledApps();
                    if (!_disposed)
                        _onAppsUpdated(fresh);
                }
                catch
                {
                    // Never crash background indexing.
                }
                finally
                {
                    Interlocked.Exchange(ref _isScanning, 0);
                }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            lock (_gate)
            {
                _debounceTimer?.Dispose();
                _debounceTimer = null;
            }

            foreach (var watcher in _watchers)
            {
                try
                {
                    watcher.EnableRaisingEvents = false;
                    watcher.Dispose();
                }
                catch { }
            }

            _watchers.Clear();
        }
    }
}
