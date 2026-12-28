using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace wSpot.Services
{
    public sealed record ClipboardClip(string Text, DateTime CopiedAt);

    /// <summary>
    /// Keeps an in-memory rolling history of recent text copies (up to 50 items, never
    /// written to disk for privacy). Listens via Win32 AddClipboardFormatListener.
    /// </summary>
    public sealed class ClipboardHistoryService : IDisposable
    {
        public const int WmClipboardUpdate = 0x031D;
        public const int DefaultMaxItems = 50;
        public const int MaxClipLength = 65_536;
        public const string ExcludeFromMonitorFormat = "ExcludeClipboardContentFromMonitorProcessing";
        public const string CanIncludeInHistoryFormat = "CanIncludeInClipboardHistory";

        public static bool ShouldSkipSensitiveClip(bool hasExcludeFromMonitorFormat, int? canIncludeInHistoryValue) =>
            hasExcludeFromMonitorFormat || (canIncludeInHistoryValue.HasValue && canIncludeInHistoryValue.Value == 0);

        public static int? TryReadDwordFlag(object? data)
        {
            if (data is int intVal) return intVal;
            if (data is uint uintVal) return unchecked((int)uintVal);
            if (data is byte[] bytes && bytes.Length >= 4) return BitConverter.ToInt32(bytes, 0);
            if (data is System.IO.MemoryStream ms && ms.Length >= 4)
            {
                byte[] buf = ms.ToArray();
                return BitConverter.ToInt32(buf, 0);
            }
            return null;
        }

        private readonly object _gate = new object();
        private readonly List<ClipboardClip> _clips = new List<ClipboardClip>();
        private readonly int _maxItems;
        private IntPtr _hwnd;
        private bool _listening;
        private bool _disposed;

        public ClipboardHistoryService(int maxItems = DefaultMaxItems)
        {
            _maxItems = Math.Max(1, maxItems);
        }

        public void Attach(IntPtr hwnd)
        {
            if (_disposed || _listening || hwnd == IntPtr.Zero) return;
            _hwnd = hwnd;
            try
            {
                _listening = AddClipboardFormatListener(hwnd);
            }
            catch
            {
                _listening = false;
            }
        }

        /// <summary>Adds a text clip if non-empty and within size limits; promotes duplicates to top.</summary>
        public void RecordText(string? text, DateTime? timestamp = null)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxClipLength)
                return;

            lock (_gate)
            {
                int existingIdx = _clips.FindIndex(c => string.Equals(c.Text, text, StringComparison.Ordinal));
                if (existingIdx >= 0)
                    _clips.RemoveAt(existingIdx);

                _clips.Insert(0, new ClipboardClip(text, timestamp ?? DateTime.Now));

                if (_clips.Count > _maxItems)
                    _clips.RemoveRange(_maxItems, _clips.Count - _maxItems);
            }
        }

        public List<ClipboardClip> GetClips(string? filter = null)
        {
            string query = (filter ?? string.Empty).Trim();
            lock (_gate)
            {
                if (query.Length == 0)
                    return _clips.ToList();

                return _clips
                    .Where(c => c.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _clips.Clear();
            }
        }

        public int Count
        {
            get
            {
                lock (_gate) { return _clips.Count; }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_listening && _hwnd != IntPtr.Zero)
            {
                try { RemoveClipboardFormatListener(_hwnd); } catch { }
                _listening = false;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    }
}
