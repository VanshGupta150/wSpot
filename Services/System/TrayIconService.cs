using System;
using System.Runtime.InteropServices;
using System.Text;

namespace wSpot.Services
{
    /// <summary>
    /// Lightweight pure-Win32 system tray icon (Shell_NotifyIconW + native popup menu).
    /// Avoids pulling in System.Windows.Forms so zero extra runtime bloat is added.
    /// </summary>
    public sealed class TrayIconService : IDisposable
    {
        public const int CallbackMessageId = 0x8000 + 50; // WM_APP + 50

        private const int TrayIconId = 1;
        private const uint NimAdd = 0x00000000;
        private const uint NimModify = 0x00000001;
        private const uint NimDelete = 0x00000002;

        private const uint NifMessage = 0x00000001;
        private const uint NifIcon = 0x00000002;
        private const uint NifTip = 0x00000004;

        private const uint WmLButtonUp = 0x0202;
        private const uint WmLButtonDblClk = 0x0203;
        private const uint WmRButtonUp = 0x0205;
        private const uint WmContextMenu = 0x007B;

        private const uint MfString = 0x00000000;
        private const uint MfSeparator = 0x00000800;
        private const uint TpmRightButton = 0x0002;
        private const uint TpmReturnCmd = 0x0100;
        private const uint TpmNonotify = 0x0080;

        private const uint MenuOpen = 1001;
        private const uint MenuSettings = 1002;
        private const uint MenuAiChat = 1003;
        private const uint MenuTerminal = 1004;
        private const uint MenuExit = 1005;

        private static readonly IntPtr IdiApplication = new IntPtr(32512);

        private readonly IntPtr _hwnd;
        private readonly uint _taskbarCreatedMsg;
        private IntPtr _iconHandle;
        private bool _ownsIconHandle;
        private bool _added;
        private bool _disposed;
        private string _tooltip = "wSpot";

        public event Action? OpenRequested;
        public event Action? SettingsRequested;
        public event Action? AiChatRequested;
        public event Action? TerminalRequested;
        public event Action? ExitRequested;

        public TrayIconService(IntPtr hwnd, string tooltip = "wSpot")
        {
            _hwnd = hwnd;
            _tooltip = tooltip;
            _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

            LoadAppIcon();
            AddIcon();
        }

        public void UpdateTooltip(string tooltip)
        {
            if (_disposed) return;
            _tooltip = string.IsNullOrWhiteSpace(tooltip) ? "wSpot" : tooltip;
            if (!_added) return;

            var data = CreateNotifyIconData();
            data.uFlags = NifTip;
            Shell_NotifyIconW(NimModify, ref data);
        }

        /// <summary>Handles tray callback and TaskbarCreated messages from the owning window's WndProc.</summary>
        public bool HandleWindowMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            if (_disposed) return false;

            if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
            {
                // Explorer restarted — re-add the tray icon automatically.
                AddIcon();
                return true;
            }

            if (msg != CallbackMessageId) return false;

            uint evt = (uint)(lParam.ToInt64() & 0xFFFF);
            if (evt == WmLButtonUp || evt == WmLButtonDblClk)
            {
                OpenRequested?.Invoke();
                return true;
            }

            if (evt == WmRButtonUp || evt == WmContextMenu)
            {
                ShowContextMenu();
                return true;
            }

            return false;
        }

        private void LoadAppIcon()
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    ushort iconIndex = 0;
                    var pathBuffer = new StringBuilder(exePath, Math.Max(260, exePath.Length + 1));
                    IntPtr extracted = ExtractAssociatedIconW(IntPtr.Zero, pathBuffer, ref iconIndex);
                    if (extracted != IntPtr.Zero)
                    {
                        _iconHandle = extracted;
                        _ownsIconHandle = true;
                        return;
                    }
                }
            }
            catch
            {
                // Fall back to standard application icon below.
            }

            _iconHandle = LoadIconW(IntPtr.Zero, IdiApplication);
            _ownsIconHandle = false;
        }

        private void AddIcon()
        {
            var data = CreateNotifyIconData();
            data.uFlags = NifMessage | NifIcon | NifTip;
            _added = Shell_NotifyIconW(NimAdd, ref data);
        }

        private void ShowContextMenu()
        {
            IntPtr menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return;

            try
            {
                AppendMenuW(menu, MfString, MenuOpen, "Open wSpot");
                AppendMenuW(menu, MfString, MenuSettings, "Settings...");
                AppendMenuW(menu, MfString, MenuAiChat, "AI Chat...");
                AppendMenuW(menu, MfString, MenuTerminal, "Terminal...");
                AppendMenuW(menu, MfSeparator, 0, string.Empty);
                AppendMenuW(menu, MfString, MenuExit, "Exit");

                SetMenuDefaultItem(menu, MenuOpen, fByPos: false);

                GetCursorPos(out POINT pt);
                // Required by Win32 so the popup dismisses cleanly when clicking elsewhere.
                SetForegroundWindow(_hwnd);

                uint selected = TrackPopupMenuEx(
                    menu,
                    TpmRightButton | TpmReturnCmd | TpmNonotify,
                    pt.X, pt.Y,
                    _hwnd,
                    IntPtr.Zero);

                PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

                switch (selected)
                {
                    case MenuOpen: OpenRequested?.Invoke(); break;
                    case MenuSettings: SettingsRequested?.Invoke(); break;
                    case MenuAiChat: AiChatRequested?.Invoke(); break;
                    case MenuTerminal: TerminalRequested?.Invoke(); break;
                    case MenuExit: ExitRequested?.Invoke(); break;
                }
            }
            finally
            {
                DestroyMenu(menu);
            }
        }

        private NOTIFYICONDATAW CreateNotifyIconData() => new NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uCallbackMessage = CallbackMessageId,
            hIcon = _iconHandle,
            szTip = _tooltip.Length > 127 ? _tooltip.Substring(0, 127) : _tooltip
        };

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_added)
            {
                var data = CreateNotifyIconData();
                Shell_NotifyIconW(NimDelete, ref data);
                _added = false;
            }

            if (_ownsIconHandle && _iconHandle != IntPtr.Zero)
            {
                DestroyIcon(_iconHandle);
                _iconHandle = IntPtr.Zero;
            }
        }

        // ----- Win32 P/Invoke definitions -----

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATAW
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;

            public uint dwState;
            public uint dwStateMask;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;

            public uint uTimeoutOrVersion;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;

            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr ExtractAssociatedIconW(IntPtr hInst, StringBuilder lpIconPath, ref ushort lpiIcon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);

        [DllImport("user32.dll")]
        private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, bool fByPos);

        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    }
}
