using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using wSpot.Models;

namespace wSpot.Services
{
    /// <summary>
    /// Gets the icon Windows shows in Explorer for an app, a file or a folder.
    ///
    /// Lookups:
    ///   - Folders share the standard Windows folder icon, retrieved via shell attributes.
    ///   - Programs and shortcuts (.exe, .lnk, .ico, ...) have their own icon, so the real file is asked.
    ///   - Every other file type (.pdf, .docx, .png...) shares one icon per extension.
    /// </summary>
    public sealed class IconProvider
    {
        // Extensions whose icon belongs to the individual file.
        private static readonly string[] OwnIconExtensions = { ".exe", ".lnk", ".ico", ".url", ".scr", ".cpl", ".msc" };

        private readonly ConcurrentDictionary<string, Task<ImageSource?>> _cache =
            new ConcurrentDictionary<string, Task<ImageSource?>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Returns the icon for apps, files and folders, or null for everything else (and when
        /// Windows has none). Never throws: an icon is decoration.
        /// </summary>
        public Task<ImageSource?> LoadAsync(AppEntry entry)
        {
            if (entry.Kind != ResultKind.App && entry.Kind != ResultKind.File && entry.Kind != ResultKind.Folder)
            {
                if (entry.Kind != ResultKind.Command || string.IsNullOrWhiteSpace(entry.TargetPath) || !File.Exists(entry.TargetPath))
                    return Task.FromResult<ImageSource?>(null);
            }

            string path = entry.TargetPath;

            if (string.IsNullOrWhiteSpace(path))
                return Task.FromResult<ImageSource?>(null);

            string key = entry.Kind == ResultKind.Folder
                ? "folder"
                : (HasOwnIcon(path) ? path : "ext:" + Path.GetExtension(path));

            return GetOrLoadCached(key, () => Extract(path, entry.Kind == ResultKind.Folder));
        }

        public Task<ImageSource?> LoadForPathAsync(string path, bool isFolder)
        {
            if (string.IsNullOrWhiteSpace(path))
                return Task.FromResult<ImageSource?>(null);

            string key = isFolder
                ? "folder"
                : (HasOwnIcon(path) ? path : "ext:" + Path.GetExtension(path));

            return GetOrLoadCached(key, () => Extract(path, isFolder));
        }

        private Task<ImageSource?> GetOrLoadCached(string key, Func<ImageSource?> loader)
        {
            var task = _cache.GetOrAdd(key, _ => Task.Run(loader));

            // Never permanently cache a transient null extraction failure (e.g. early shell startup).
            if (task.IsCompleted && task.Result is null)
            {
                _cache.TryRemove(key, out _);
                task = _cache.GetOrAdd(key, _ => Task.Run(loader));
            }

            return task;
        }

        private static bool HasOwnIcon(string path)
        {
            if (path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
                return true;

            string extension = Path.GetExtension(path);

            foreach (string own in OwnIconExtensions)
            {
                if (string.Equals(extension, own, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static ImageSource? Extract(string path, bool isFolder)
        {
            if (path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
            {
                return ExtractStoreAppIcon(path);
            }

            IntPtr iconHandle = IntPtr.Zero;

            try
            {
                var info = new SHFILEINFO();
                uint flags = SHGFI_ICON | SHGFI_LARGEICON;
                string lookup = path;
                uint attributes = 0;

                if (isFolder)
                {
                    string realFolder = Directory.Exists(path)
                        ? path
                        : Environment.GetFolderPath(Environment.SpecialFolder.Windows);

                    // 1. Try real folder first (gives the crisp native Windows folder icon reliably).
                    if (Directory.Exists(realFolder))
                    {
                        var realInfo = new SHFILEINFO();
                        IntPtr realRes = SHGetFileInfo(realFolder, 0, ref realInfo, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_LARGEICON);
                        if (realRes != IntPtr.Zero && realInfo.hIcon != IntPtr.Zero)
                        {
                            iconHandle = realInfo.hIcon;
                            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                                iconHandle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            bmp.Freeze();
                            return bmp;
                        }

                        var fallbackBmp = ExtractStoreAppIcon(realFolder);
                        if (fallbackBmp is not null)
                            return fallbackBmp;
                    }

                    // 2. Fallback to virtual folder attribute lookup.
                    flags |= SHGFI_USEFILEATTRIBUTES;
                    attributes = FILE_ATTRIBUTE_DIRECTORY;
                    lookup = "dummyFolder";
                }
                else if (HasOwnIcon(path))
                {
                    if (!File.Exists(path)) return null; // a shortcut's target may be gone
                }
                else
                {
                    // Ask about the type, not the file: "a file called x.pdf", which doesn't have to exist.
                    flags |= SHGFI_USEFILEATTRIBUTES;
                    attributes = FILE_ATTRIBUTE_NORMAL;
                    lookup = "file" + Path.GetExtension(path);
                }

                IntPtr result = SHGetFileInfo(lookup, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);

                if (result != IntPtr.Zero && info.hIcon != IntPtr.Zero)
                {
                    iconHandle = info.hIcon;
                    BitmapSource bitmap = Imaging.CreateBitmapSourceFromHIcon(
                        iconHandle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bitmap.Freeze();
                    return bitmap;
                }

                // Fallback for executables if SHGetFileInfo produced no icon
                if (File.Exists(path) && (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)))
                {
                    if (ExtractIconEx(path, 0, out IntPtr hLarge, out IntPtr hSmall, 1) > 0 && hLarge != IntPtr.Zero)
                    {
                        if (hSmall != IntPtr.Zero) DestroyIcon(hSmall);
                        iconHandle = hLarge;
                        BitmapSource bitmap = Imaging.CreateBitmapSourceFromHIcon(
                            iconHandle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        bitmap.Freeze();
                        return bitmap;
                    }
                }

                return null;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (iconHandle != IntPtr.Zero)
                    DestroyIcon(iconHandle); // the shell gave us ownership of the handle
            }
        }

        private const uint SHGFI_ICON = 0x00000100;
        private const uint SHGFI_LARGEICON = 0x00000000;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x00000010;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(
            string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern uint ExtractIconEx(
            string szFileName, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [In, MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            [In] IntPtr pbc,
            [In, MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            [Out, MarshalAs(UnmanagedType.Interface)] out object ppv);

        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage([In, MarshalAs(UnmanagedType.Struct)] SIZE size, [In] int flags, [Out] out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
            public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; }
        }

        private static ImageSource? ExtractStoreAppIcon(string path)
        {
            try
            {
                var factoryGuid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
                SHCreateItemFromParsingName(path, IntPtr.Zero, factoryGuid, out object factoryObj);
                if (factoryObj is IShellItemImageFactory factory)
                {
                    if (factory.GetImage(new SIZE(32, 32), 0, out IntPtr hBitmap) == 0 && hBitmap != IntPtr.Zero)
                    {
                        try
                        {
                            BitmapSource bitmap = Imaging.CreateBitmapSourceFromHBitmap(
                                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            bitmap.Freeze();
                            return bitmap;
                        }
                        finally
                        {
                            DeleteObject(hBitmap);
                        }
                    }
                }
            }
            catch
            {
                // Fallback to null; WPF automatically displays default application glyph
            }

            return null;
        }
    }
}
