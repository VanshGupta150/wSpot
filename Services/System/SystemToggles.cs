using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using wSpot.Models;

namespace wSpot.Services
{
    /// <summary>Snapshot of live system toggle states and connected Bluetooth devices.</summary>
    public sealed record SystemLiveState(
        bool? IsMuted,
        bool? IsDarkMode,
        bool? IsBluetoothOn,
        bool? IsWiFiOn,
        IReadOnlyList<string> ConnectedBluetoothDevices);

    /// <summary>
    /// Reliable direct Windows toggles (Mute, Dark Mode, Bluetooth On/Off, Wi-Fi On/Off)
    /// plus lightweight read-only detection of connected Bluetooth devices.
    /// Every operation degrades gracefully to opening the matching ms-settings: page
    /// if the adapter, permission, or audio endpoint is unavailable.
    /// </summary>
    public static class SystemToggles
    {
        private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const uint WmSettingChange = 0x001A;
        private const uint SmtoAbortIfHung = 0x0002;
        private static readonly IntPtr HwndBroadcast = new IntPtr(0xFFFF);

        private const int DataFlowRender = 0;       // eRender (speakers/headphones)
        private const int RoleMultimedia = 1;       // eMultimedia
        private const int ClsCtxAll = 23;

        /// <summary>Reads current mute, theme, radio states, and connected Bluetooth devices off the UI thread.</summary>
        public static async Task<SystemLiveState> ReadLiveStateAsync()
        {
            bool? isMuted = IsMuted();
            bool? isDarkMode = IsDarkMode();

            bool? isBluetoothOn = null;
            bool? isWiFiOn = null;
            IReadOnlyList<string> connectedDevices = Array.Empty<string>();

            try
            {
                var radioTask = ReadRadioStatesAsync();
                var completed = await Task.WhenAny(radioTask, Task.Delay(2000)).ConfigureAwait(false);
                if (completed == radioTask)
                {
                    (isBluetoothOn, isWiFiOn) = await radioTask.ConfigureAwait(false);
                }
            }
            catch
            {
                // Keep nulls if radio API is unavailable on this machine.
            }

            if (isBluetoothOn == true)
            {
                connectedDevices = await GetConnectedBluetoothDevicesAsync().ConfigureAwait(false);
            }

            return new SystemLiveState(isMuted, isDarkMode, isBluetoothOn, isWiFiOn, connectedDevices);
        }

        // ----- Audio Mute / Unmute (Windows Core Audio COM) -----

        public static bool? IsMuted()
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioEndpointVolume? volume = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                int hr = enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out device);
                if (hr != 0 || device is null) return null;

                Guid iid = typeof(IAudioEndpointVolume).GUID;
                hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object epObj);
                if (hr != 0 || epObj is not IAudioEndpointVolume endpoint) return null;

                volume = endpoint;
                hr = volume.GetMute(out bool muted);
                return hr == 0 ? muted : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                ReleaseCom(volume);
                ReleaseCom(device);
                ReleaseCom(enumerator);
            }
        }

        public static Task<(bool Success, string Message)> ToggleMuteAsync()
        {
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioEndpointVolume? volume = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                int hr = enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out device);
                if (hr != 0 || device is null)
                    return Task.FromResult(FallbackToSettings("ms-settings:sound", "No default audio device found — opened Sound Settings."));

                Guid iid = typeof(IAudioEndpointVolume).GUID;
                hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object epObj);
                if (hr != 0 || epObj is not IAudioEndpointVolume endpoint)
                    return Task.FromResult(FallbackToSettings("ms-settings:sound", "Couldn't access audio controls — opened Sound Settings."));

                volume = endpoint;
                hr = volume.GetMute(out bool currentMuted);
                if (hr != 0)
                    return Task.FromResult(FallbackToSettings("ms-settings:sound", "Couldn't read mute state — opened Sound Settings."));

                bool targetMuted = !currentMuted;
                hr = volume.SetMute(targetMuted, IntPtr.Zero);
                if (hr != 0)
                    return Task.FromResult(FallbackToSettings("ms-settings:sound", "Couldn't change mute state — opened Sound Settings."));

                return Task.FromResult((true, targetMuted ? "Sound muted." : "Sound unmuted."));
            }
            catch
            {
                return Task.FromResult(FallbackToSettings("ms-settings:sound", "Couldn't toggle sound mute — opened Sound Settings."));
            }
            finally
            {
                ReleaseCom(volume);
                ReleaseCom(device);
                ReleaseCom(enumerator);
            }
        }

        // ----- Dark / Light Mode (Registry + WM_SETTINGCHANGE) -----

        public static bool? IsDarkMode()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
                if (key is null) return null;

                object? val = key.GetValue("AppsUseLightTheme");
                if (val is int intVal)
                    return intVal == 0;

                return null;
            }
            catch
            {
                return null;
            }
        }

        public static Task<(bool Success, string Message)> ToggleDarkModeAsync()
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: true)
                                         ?? Registry.CurrentUser.CreateSubKey(PersonalizeKeyPath, writable: true);
                if (key is null)
                    return Task.FromResult(FallbackToSettings("ms-settings:colors", "Couldn't open theme registry key — opened Colors Settings."));

                int currentLight = key.GetValue("AppsUseLightTheme") is int existing ? existing : 1;
                int targetLight = currentLight == 0 ? 1 : 0;

                key.SetValue("AppsUseLightTheme", targetLight, RegistryValueKind.DWord);
                key.SetValue("SystemUsesLightTheme", targetLight, RegistryValueKind.DWord);

                SendMessageTimeoutW(
                    HwndBroadcast,
                    WmSettingChange,
                    IntPtr.Zero,
                    "ImmersiveColorSet",
                    SmtoAbortIfHung,
                    1000,
                    out _);

                return Task.FromResult((true, targetLight == 0 ? "Switched to Dark Mode." : "Switched to Light Mode."));
            }
            catch
            {
                return Task.FromResult(FallbackToSettings("ms-settings:colors", "Couldn't switch theme — opened Colors Settings."));
            }
        }

        // ----- Bluetooth & Wi-Fi Radios (WinRT Windows.Devices.Radios) -----

        public static Task<(bool Success, string Message)> ToggleBluetoothAsync() =>
            ToggleRadioAsync(RadioKind.Bluetooth, "Bluetooth", "ms-settings:bluetooth");

        public static Task<(bool Success, string Message)> ToggleWiFiAsync() =>
            ToggleRadioAsync(RadioKind.WiFi, "Wi-Fi", "ms-settings:network-wifi");

        private static async Task<(bool? BluetoothOn, bool? WiFiOn)> ReadRadioStatesAsync()
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed)
                return (null, null);

            var radios = await Radio.GetRadiosAsync();
            bool? btOn = null;
            bool? wifiOn = null;

            foreach (var radio in radios)
            {
                if (radio.Kind == RadioKind.Bluetooth)
                    btOn = radio.State == RadioState.On;
                else if (radio.Kind == RadioKind.WiFi)
                    wifiOn = radio.State == RadioState.On;
            }

            return (btOn, wifiOn);
        }

        private static async Task<(bool Success, string Message)> ToggleRadioAsync(
            RadioKind kind, string label, string fallbackUri)
        {
            try
            {
                var access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed)
                    return FallbackToSettings(fallbackUri, $"{label} control denied by Windows — opened {label} Settings.");

                var radios = await Radio.GetRadiosAsync();
                Radio? targetRadio = null;
                foreach (var radio in radios)
                {
                    if (radio.Kind == kind)
                    {
                        targetRadio = radio;
                        break;
                    }
                }

                if (targetRadio is null)
                    return FallbackToSettings(fallbackUri, $"No {label} adapter found — opened {label} Settings.");

                RadioState desired = targetRadio.State == RadioState.On ? RadioState.Off : RadioState.On;
                RadioAccessStatus result = await targetRadio.SetStateAsync(desired);

                if (result != RadioAccessStatus.Allowed)
                    return FallbackToSettings(fallbackUri, $"Couldn't toggle {label} — opened {label} Settings.");

                return (true, $"{label} turned {(desired == RadioState.On ? "ON" : "OFF")}.");
            }
            catch
            {
                return FallbackToSettings(fallbackUri, $"Couldn't toggle {label} — opened {label} Settings.");
            }
        }

        // ----- Read-only connected Bluetooth device names -----

        public static async Task<IReadOnlyList<string>> GetConnectedBluetoothDevicesAsync()
        {
            try
            {
                var queryTask = QueryConnectedBluetoothNamesAsync();
                var completed = await Task.WhenAny(queryTask, Task.Delay(2500)).ConfigureAwait(false);
                if (completed == queryTask)
                    return await queryTask.ConfigureAwait(false);
            }
            catch
            {
                // Non-fatal: simply omit device list if unavailable.
            }

            return Array.Empty<string>();
        }

        private static async Task<IReadOnlyList<string>> QueryConnectedBluetoothNamesAsync()
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string classicSelector = BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);
            string bleSelector = BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected);

            var classicDevices = await DeviceInformation.FindAllAsync(classicSelector);
            foreach (var d in classicDevices)
            {
                string name = d.Name?.Trim() ?? string.Empty;
                if (name.Length > 0 && seen.Add(name))
                    names.Add(name);
            }

            var bleDevices = await DeviceInformation.FindAllAsync(bleSelector);
            foreach (var d in bleDevices)
            {
                string name = d.Name?.Trim() ?? string.Empty;
                if (name.Length > 0 && seen.Add(name))
                    names.Add(name);
            }

            return names;
        }

        private static (bool Success, string Message) FallbackToSettings(string uri, string message)
        {
            ProcessLauncher.TryLaunch(new AppEntry
            {
                Kind = ResultKind.Setting,
                Name = uri,
                TargetPath = uri,
                TrackUsage = false
            }, out _);

            return (false, message);
        }

        private static void ReleaseCom(object? obj)
        {
            if (obj is not null && Marshal.IsComObject(obj))
            {
                try { Marshal.ReleaseComObject(obj); } catch { }
            }
        }

        // ----- Win32 / Core Audio COM definitions -----

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(
                ref Guid iid,
                int dwClsCtx,
                IntPtr pActivationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport]
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }
    }
}
