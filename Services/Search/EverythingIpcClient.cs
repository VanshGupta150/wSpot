using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace wSpot.Services
{
    /// <summary>
    /// Fast in-memory Inter-Process Communication (IPC) client for voidtools Everything
    /// using the official Win32 WM_COPYDATA QUERY2W protocol.
    ///
    /// Eliminates spawning external es.exe child processes and temp .txt files on every
    /// keystroke, dropping Everything query latency from ~500-850 ms to a few milliseconds
    /// while requiring zero external SDK DLLs.
    /// </summary>
    public sealed class EverythingIpcClient
    {
        private const string EverythingIpcWndClass = "EVERYTHING_TASKBAR_NOTIFICATION";
        private const string ReplyWindowClassName = "wSpot_EverythingIpcReplyWnd";

        private const uint WM_COPYDATA = 0x004A;
        private const uint WM_APP = 0x8000;
        private const uint WM_RUN_QUERY = WM_APP + 1;
        private const uint WM_CANCEL_QUERY = WM_APP + 2;

        private const int EverythingIpcCopyDataQuery2W = 18;
        private const uint EverythingIpcQuery2RequestName = 0x00000001;
        private const uint EverythingIpcQuery2RequestPath = 0x00000002;
        private const uint EverythingIpcQuery2RequestFullPathAndName = 0x00000004;
        private const uint EverythingIpcSortDateModifiedDescending = 14;

        private const uint MsgFltAllow = 1;
        private const uint SmtoAbortIfHung = 0x0002;
        private const uint QsAllInput = 0x04FF;
        private const uint MwmoInputAvailable = 0x0004;
        private const uint PmRemove = 0x0001;
        private const uint Infinite = 0xFFFFFFFF;
        private const int QueryTimeoutMs = 2500;

        private static readonly IntPtr HwndMessage = new IntPtr(-3);

        private sealed class QueryJob
        {
            public required string SearchString { get; init; }
            public required uint MaxResults { get; init; }
            public required CancellationToken CancellationToken { get; init; }
            public required TaskCompletionSource<(EverythingStatus Status, List<string> Paths, string Message)> Tcs { get; init; }
        }

        private readonly object _initLock = new object();
        private readonly ConcurrentQueue<QueryJob> _jobs = new ConcurrentQueue<QueryJob>();
        private ManualResetEventSlim? _readyEvent;
        private Thread? _ipcThread;
        private IntPtr _replyHwnd;
        private bool _initFailed;

        // Strong reference keeps the WndProc delegate alive for the lifetime of the window class.
        private WndProcDelegate? _wndProcDelegate;

        private int _nextQueryId = 1;
        private uint _activeQueryId;
        private bool _activeReplyReceived;
        private List<string>? _activePaths;

        /// <summary>True when the Everything taskbar IPC window is currently present in this Windows session.</summary>
        public static bool IsEverythingRunning() =>
            FindWindowW(EverythingIpcWndClass, null) != IntPtr.Zero;

        public Task<(EverythingStatus Status, List<string> Paths, string Message)> QueryAsync(
            string searchString, int maxResults, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<(EverythingStatus, List<string>, string)>(cancellationToken);

            if (!IsEverythingRunning())
                return Task.FromResult((EverythingStatus.NotRunning, new List<string>(), "Everything isn't running"));

            if (!EnsureStarted())
                return Task.FromResult((EverythingStatus.Failed, new List<string>(), "IPC window initialization failed"));

            var tcs = new TaskCompletionSource<(EverythingStatus, List<string>, string)>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            _jobs.Enqueue(new QueryJob
            {
                SearchString = searchString,
                MaxResults = (uint)Math.Max(1, maxResults),
                CancellationToken = cancellationToken,
                Tcs = tcs
            });

            PostMessageW(_replyHwnd, WM_RUN_QUERY, IntPtr.Zero, IntPtr.Zero);
            return tcs.Task;
        }

        private bool EnsureStarted()
        {
            if (_replyHwnd != IntPtr.Zero) return true;
            if (_initFailed) return false;

            ManualResetEventSlim ready;
            lock (_initLock)
            {
                if (_replyHwnd != IntPtr.Zero) return true;
                if (_initFailed) return false;

                ready = new ManualResetEventSlim(false);
                _readyEvent = ready;
                _wndProcDelegate = WndProc;

                _ipcThread = new Thread(IpcThreadMain)
                {
                    Name = "wSpot.EverythingIpc",
                    IsBackground = true
                };
                _ipcThread.Start();
            }

            ready.Wait();
            return _replyHwnd != IntPtr.Zero && !_initFailed;
        }

        private void IpcThreadMain()
        {
            try
            {
                IntPtr hInstance = GetModuleHandleW(null);
                var wc = new WNDCLASSEXW
                {
                    cbSize = Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate!),
                    hInstance = hInstance,
                    lpszClassName = ReplyWindowClassName
                };

                ushort atom = RegisterClassExW(ref wc);
                if (atom == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    const int ErrorClassAlreadyExists = 1410;
                    if (err != ErrorClassAlreadyExists)
                    {
                        _initFailed = true;
                        _readyEvent?.Set();
                        return;
                    }
                }

                _replyHwnd = CreateWindowExW(
                    0,
                    ReplyWindowClassName,
                    string.Empty,
                    0,
                    0, 0, 0, 0,
                    HwndMessage,
                    IntPtr.Zero,
                    hInstance,
                    IntPtr.Zero);

                if (_replyHwnd == IntPtr.Zero)
                {
                    _initFailed = true;
                    _readyEvent?.Set();
                    return;
                }

                // Allow WM_COPYDATA back even if Everything runs elevated.
                TryAllowCopyDataMessage(_replyHwnd);
                _readyEvent?.Set();

                while (true)
                {
                    while (_jobs.TryDequeue(out QueryJob? job))
                    {
                        ProcessJob(job);
                    }

                    int gm = GetMessageW(out MSG msg, IntPtr.Zero, 0, 0);
                    if (gm <= 0) break;

                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
            }
            catch
            {
                _initFailed = true;
                _readyEvent?.Set();
            }
        }

        private void ProcessJob(QueryJob job)
        {
            if (job.CancellationToken.IsCancellationRequested)
            {
                job.Tcs.TrySetCanceled(job.CancellationToken);
                return;
            }

            IntPtr everythingHwnd = FindWindowW(EverythingIpcWndClass, null);
            if (everythingHwnd == IntPtr.Zero)
            {
                job.Tcs.TrySetResult((EverythingStatus.NotRunning, new List<string>(), "Everything isn't running"));
                return;
            }

            uint queryId = unchecked((uint)Interlocked.Increment(ref _nextQueryId));
            _activeQueryId = queryId;
            _activeReplyReceived = false;
            _activePaths = null;

            byte[] searchBytes = Encoding.Unicode.GetBytes(job.SearchString + "\0");
            int headerSize = Marshal.SizeOf<EVERYTHING_IPC_QUERY2>();
            int totalBytes = headerSize + searchBytes.Length;

            IntPtr queryPtr = Marshal.AllocHGlobal(totalBytes);
            try
            {
                var query = new EVERYTHING_IPC_QUERY2
                {
                    reply_hwnd = unchecked((uint)_replyHwnd.ToInt64()),
                    reply_copydata_message = queryId,
                    search_flags = 0,
                    offset = 0,
                    max_results = job.MaxResults,
                    request_flags = EverythingIpcQuery2RequestFullPathAndName,
                    sort_type = EverythingIpcSortDateModifiedDescending
                };

                Marshal.StructureToPtr(query, queryPtr, false);
                Marshal.Copy(searchBytes, 0, IntPtr.Add(queryPtr, headerSize), searchBytes.Length);

                var cds = new COPYDATASTRUCT
                {
                    dwData = new IntPtr(EverythingIpcCopyDataQuery2W),
                    cbData = totalBytes,
                    lpData = queryPtr
                };

                using var cancelReg = job.CancellationToken.Register(() =>
                    PostMessageW(_replyHwnd, WM_CANCEL_QUERY, IntPtr.Zero, IntPtr.Zero));

                IntPtr sentOk = SendMessageTimeoutW(
                    everythingHwnd,
                    WM_COPYDATA,
                    _replyHwnd,
                    ref cds,
                    SmtoAbortIfHung,
                    QueryTimeoutMs,
                    out IntPtr ipcResult);

                if (sentOk == IntPtr.Zero || ipcResult == IntPtr.Zero)
                {
                    if (job.CancellationToken.IsCancellationRequested)
                    {
                        job.Tcs.TrySetCanceled(job.CancellationToken);
                        return;
                    }

                    job.Tcs.TrySetResult((EverythingStatus.Failed, new List<string>(), "Everything IPC query was rejected"));
                    return;
                }

                // Wait for Everything's WM_COPYDATA reply on this thread's message queue.
                var timer = Stopwatch.StartNew();
                while (!_activeReplyReceived)
                {
                    if (job.CancellationToken.IsCancellationRequested)
                    {
                        job.Tcs.TrySetCanceled(job.CancellationToken);
                        return;
                    }

                    while (PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, PmRemove))
                    {
                        TranslateMessage(ref msg);
                        DispatchMessageW(ref msg);
                        if (_activeReplyReceived || job.CancellationToken.IsCancellationRequested)
                            break;
                    }

                    if (_activeReplyReceived) break;

                    if (job.CancellationToken.IsCancellationRequested)
                    {
                        job.Tcs.TrySetCanceled(job.CancellationToken);
                        return;
                    }

                    int remainingMs = QueryTimeoutMs - (int)timer.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        job.Tcs.TrySetResult((EverythingStatus.Failed, new List<string>(), "Everything IPC timed out"));
                        return;
                    }

                    MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, (uint)remainingMs, QsAllInput, MwmoInputAvailable);
                }

                job.Tcs.TrySetResult((EverythingStatus.Available, _activePaths ?? new List<string>(), string.Empty));
            }
            catch (Exception ex)
            {
                job.Tcs.TrySetResult((EverythingStatus.Failed, new List<string>(), "Everything IPC error: " + ex.Message));
            }
            finally
            {
                _activeQueryId = 0;
                Marshal.FreeHGlobal(queryPtr);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_COPYDATA && lParam != IntPtr.Zero)
            {
                var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
                uint replyId = unchecked((uint)cds.dwData.ToInt64());

                if (replyId != 0 && replyId == _activeQueryId)
                {
                    _activePaths = ParseList2Reply(cds.lpData, cds.cbData);
                    _activeReplyReceived = true;
                }

                return new IntPtr(1);
            }

            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        public static List<string> ParseList2Reply(IntPtr bufferPtr, int cbData)
        {
            var paths = new List<string>();
            int listHeaderSize = Marshal.SizeOf<EVERYTHING_IPC_LIST2>();
            int itemSize = Marshal.SizeOf<EVERYTHING_IPC_ITEM2>();

            if (bufferPtr == IntPtr.Zero || cbData < listHeaderSize)
                return paths;

            var list = Marshal.PtrToStructure<EVERYTHING_IPC_LIST2>(bufferPtr);
            uint count = list.numitems;
            if (count == 0) return paths;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (uint i = 0; i < count; i++)
            {
                int itemOffset = listHeaderSize + (int)(i * itemSize);
                if (itemOffset + itemSize > cbData) break;

                var item = Marshal.PtrToStructure<EVERYTHING_IPC_ITEM2>(IntPtr.Add(bufferPtr, itemOffset));
                int offset = (int)item.data_offset;
                if (offset < listHeaderSize || offset + 4 > cbData) continue;

                string? fullPath = ExtractFullPath(bufferPtr, cbData, offset, list.request_flags);
                if (!string.IsNullOrWhiteSpace(fullPath) && seen.Add(fullPath))
                    paths.Add(fullPath);
            }

            return paths;
        }

        private static string? ExtractFullPath(IntPtr bufferPtr, int cbData, int dataOffset, uint requestFlags)
        {
            int pos = dataOffset;

            if ((requestFlags & EverythingIpcQuery2RequestName) != 0)
            {
                if (!TrySkipString(bufferPtr, cbData, ref pos)) return null;
            }

            if ((requestFlags & EverythingIpcQuery2RequestPath) != 0)
            {
                if (!TrySkipString(bufferPtr, cbData, ref pos)) return null;
            }

            if ((requestFlags & EverythingIpcQuery2RequestFullPathAndName) != 0)
            {
                if (pos + 4 > cbData) return null;
                int charLen = Marshal.ReadInt32(IntPtr.Add(bufferPtr, pos));
                pos += 4;
                if (charLen < 0 || pos + charLen * 2 > cbData) return null;
                return Marshal.PtrToStringUni(IntPtr.Add(bufferPtr, pos), charLen);
            }

            return null;
        }

        private static bool TrySkipString(IntPtr bufferPtr, int cbData, ref int pos)
        {
            if (pos + 4 > cbData) return false;
            int charLen = Marshal.ReadInt32(IntPtr.Add(bufferPtr, pos));
            if (charLen < 0) return false;
            int next = pos + 4 + (charLen + 1) * 2;
            if (next > cbData) return false;
            pos = next;
            return true;
        }

        private static void TryAllowCopyDataMessage(IntPtr hwnd)
        {
            try
            {
                var filter = new CHANGEFILTERSTRUCT { cbSize = Marshal.SizeOf<CHANGEFILTERSTRUCT>() };
                ChangeWindowMessageFilterEx(hwnd, WM_COPYDATA, MsgFltAllow, ref filter);
            }
            catch
            {
                // Best effort; only matters when Everything runs at a higher integrity level.
            }
        }

        // ----- Win32 P/Invoke definitions -----

        private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct COPYDATASTRUCT
        {
            public IntPtr dwData;
            public int cbData;
            public IntPtr lpData;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct EVERYTHING_IPC_QUERY2
        {
            public uint reply_hwnd;
            public uint reply_copydata_message;
            public uint search_flags;
            public uint offset;
            public uint max_results;
            public uint request_flags;
            public uint sort_type;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct EVERYTHING_IPC_LIST2
        {
            public uint totitems;
            public uint numitems;
            public uint offset;
            public uint request_flags;
            public uint sort_type;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct EVERYTHING_IPC_ITEM2
        {
            public uint flags;
            public uint data_offset;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public int cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
            public uint lPrivate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CHANGEFILTERSTRUCT
        {
            public int cbSize;
            public uint ExtStatus;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowW(string lpClassName, string? lpWindowName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string? lpModuleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd,
            uint Msg,
            IntPtr wParam,
            ref COPYDATASTRUCT lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern uint MsgWaitForMultipleObjectsEx(uint nCount, IntPtr pHandles, uint dwMilliseconds, uint dwWakeMask, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint message, uint action, ref CHANGEFILTERSTRUCT pChangeFilterStruct);
    }
}
