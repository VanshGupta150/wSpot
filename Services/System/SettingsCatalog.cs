using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using wSpot.Models;

namespace wSpot.Services
{
    /// <summary>
    /// Curated Windows 10/11 Settings deep-links (ms-settings: URIs) plus direct
    /// quick toggles (Mute, Dark Mode, Bluetooth On/Off, Wi-Fi On/Off).
    /// All rows use ResultKind.Setting so they show a dedicated "Setting" badge
    /// and gear icon (\uE713).
    /// </summary>
    public static class SettingsCatalog
    {
        public const string BluetoothSettingsName = "Bluetooth & Devices";
        public const string ToggleBluetoothName = "Toggle Bluetooth";
        public const string ToggleWiFiName = "Toggle Wi-Fi";
        public const string ToggleMuteName = "Mute / Unmute Sound";
        public const string ToggleDarkModeName = "Toggle Dark Mode";

        public static List<AppEntry> Create() => new List<AppEntry>
        {
            // ----- Direct Quick Toggles (Phase 2) -----
            Toggle(
                ToggleBluetoothName,
                "Turn Bluetooth on or off",
                SystemToggles.ToggleBluetoothAsync,
                keywords: "bluetooth,bt,bluetooth toggle,turn off bluetooth,turn on bluetooth"),

            Toggle(
                ToggleWiFiName,
                "Turn Wi-Fi on or off",
                SystemToggles.ToggleWiFiAsync,
                keywords: "wifi,wi-fi,wireless,wifi toggle,turn off wifi,turn on wifi"),

            Toggle(
                ToggleMuteName,
                "Mute or unmute default audio output",
                SystemToggles.ToggleMuteAsync,
                keywords: "mute,unmute,sound mute,volume mute,audio mute,silence"),

            Toggle(
                ToggleDarkModeName,
                "Switch between Dark Mode and Light Mode",
                SystemToggles.ToggleDarkModeAsync,
                keywords: "dark mode,light mode,theme,appearance,dark theme,light theme"),

            // ----- Sound & Media -----
            Page("Sound Settings", "Output, input, and audio devices", "ms-settings:sound",
                "sound,audio,volume,speaker,speakers,headphones,microphone,output,input"),
            Page("Volume Mixer", "Per-app volume levels and audio routing", "ms-settings:apps-volume",
                "volume mixer,app volume,audio mixer,sound mixer"),

            // ----- Connectivity -----
            Page(BluetoothSettingsName, "Manage Bluetooth and paired devices", "ms-settings:bluetooth",
                "bluetooth,bt,devices,pair,headphones,earbuds,wireless"),
            Page("Wi-Fi Settings", "Connect to wireless networks", "ms-settings:network-wifi",
                "wifi,wi-fi,wireless,internet,network"),
            Page("Network & Internet", "Connection status and network settings", "ms-settings:network-status",
                "network,internet,lan,connection"),
            Page("Ethernet Settings", "Wired network adapter options", "ms-settings:network-ethernet",
                "ethernet,lan,wired,cable"),
            Page("Airplane Mode", "Disable all wireless radios", "ms-settings:network-airplanemode",
                "airplane,flight mode,offline"),
            Page("Mobile Hotspot", "Share your internet connection", "ms-settings:network-mobilehotspot",
                "hotspot,tether,share wifi"),
            Page("VPN Settings", "Manage VPN connections", "ms-settings:network-vpn",
                "vpn,virtual private network"),
            Page("Proxy Settings", "Configure network proxy servers", "ms-settings:network-proxy",
                "proxy,http proxy"),

            // ----- Display & Power -----
            Page("Display Settings", "Resolution, scaling, brightness, and monitors", "ms-settings:display",
                "display,monitor,screen resolution,brightness,scaling,refresh rate,hdr"),
            Page("Night Light", "Reduce blue light at night", "ms-settings:nightlight",
                "night light,blue light,warm screen,eye comfort"),
            Page("Power & Battery", "Sleep, screen timeout, and power mode", "ms-settings:powersleep",
                "power,battery,sleep timeout,power mode,charging"),
            Page("Battery Saver", "Extend battery life settings", "ms-settings:batterysaver",
                "battery saver,energy saver,low battery"),

            // ----- System & Apps -----
            Page("Storage Settings", "Disk space usage and cleanup", "ms-settings:storagesense",
                "storage,disk space,cleanup,temp files"),
            Page("Installed Apps", "Uninstall or manage apps", "ms-settings:appsfeatures",
                "installed apps,programs,uninstall,apps and features"),
            Page("Default Apps", "Choose default browser and file handlers", "ms-settings:defaultapps",
                "default apps,default browser,file associations"),
            Page("Startup Apps", "Choose which apps run at Windows startup", "ms-settings:startupapps",
                "startup,autostart,boot apps,startup apps"),
            Page("Notifications", "App alerts and notification preferences", "ms-settings:notifications",
                "notifications,alerts,banners,toast"),
            Page("Focus & Do Not Disturb", "Silence notifications while focusing", "ms-settings:quiethours",
                "focus,do not disturb,dnd,quiet hours"),
            Page("Multitasking", "Snap windows, desktops, and Alt+Tab", "ms-settings:multitasking",
                "multitasking,snap windows,virtual desktop,alt tab"),
            Page("Clipboard Settings", "Clipboard history and sync", "ms-settings:clipboard",
                "clipboard,clipboard history,copy paste"),
            Page("About PC", "Device name, specs, and Windows version", "ms-settings:about",
                "about,specs,ram,cpu,system info,windows version"),
            Page("Recovery", "Reset PC and advanced startup options", "ms-settings:recovery",
                "recovery,reset pc,advanced startup"),

            // ----- Personalization & Input -----
            Page("Colors & Theme", "Accent color and Dark/Light theme", "ms-settings:colors",
                "colors,theme,accent color,dark mode,light mode,transparency"),
            Page("Background & Wallpaper", "Desktop wallpaper and slideshow", "ms-settings:personalization-background",
                "background,wallpaper,desktop background"),
            Page("Lock Screen Settings", "Lock screen image and status", "ms-settings:lockscreen",
                "lock screen,screensaver,wallpaper"),
            Page("Taskbar Settings", "Taskbar alignment, icons, and behavior", "ms-settings:taskbar",
                "taskbar,system tray,start button"),
            Page("Fonts Settings", "Install and preview system fonts", "ms-settings:fonts",
                "fonts,typeface"),
            Page("Mouse Settings", "Cursor speed and mouse buttons", "ms-settings:mousetouchpad",
                "mouse,pointer,cursor,scroll"),
            Page("Touchpad Settings", "Touchpad gestures and sensitivity", "ms-settings:devices-touchpad",
                "touchpad,trackpad,gestures"),
            Page("Keyboard Settings", "Keyboard layout and typing behavior", "ms-settings:keyboard",
                "keyboard,typing,repeat rate"),
            Page("Date & Time", "Time zone, clock, and automatic sync", "ms-settings:dateandtime",
                "date,time,clock,timezone,time zone"),
            Page("Language & Region", "Display language and regional formats", "ms-settings:regionlanguage",
                "language,region,locale,format"),

            // ----- Security, Privacy & Accessibility -----
            Page("Windows Security", "Antivirus, firewall, and protection", "ms-settings:windowsdefender",
                "security,defender,antivirus,firewall,virus"),
            Page("Camera Privacy", "Manage app camera permissions", "ms-settings:privacy-webcam",
                "camera,webcam,privacy"),
            Page("Microphone Privacy", "Manage app microphone permissions", "ms-settings:privacy-microphone",
                "microphone,mic,privacy"),
            Page("Location Privacy", "Manage app location permissions", "ms-settings:privacy-location",
                "location,gps,privacy"),
            Page("Accessibility", "Text size, contrast, magnifier, and narrator", "ms-settings:easeofaccess",
                "accessibility,ease of access,magnifier,narrator,contrast,text size")
        };

        /// <summary>Updates subtitles of live toggle rows and connected Bluetooth device info in-place.</summary>
        public static void ApplyLiveState(IReadOnlyList<AppEntry> entries, SystemLiveState state)
        {
            foreach (var entry in entries)
            {
                if (entry.Kind != ResultKind.Setting) continue;

                switch (entry.Name)
                {
                    case ToggleBluetoothName:
                        entry.Description = state.IsBluetoothOn switch
                        {
                            true => "Currently ON • Press Enter to turn off",
                            false => "Currently OFF • Press Enter to turn on",
                            _ => "Turn Bluetooth on or off"
                        };
                        break;

                    case ToggleWiFiName:
                        entry.Description = state.IsWiFiOn switch
                        {
                            true => "Currently ON • Press Enter to turn off",
                            false => "Currently OFF • Press Enter to turn on",
                            _ => "Turn Wi-Fi on or off"
                        };
                        break;

                    case ToggleMuteName:
                        entry.Description = state.IsMuted switch
                        {
                            true => "Currently MUTED • Press Enter to unmute",
                            false => "Currently UNMUTED • Press Enter to mute",
                            _ => "Mute or unmute default audio output"
                        };
                        break;

                    case ToggleDarkModeName:
                        entry.Description = state.IsDarkMode switch
                        {
                            true => "Currently Dark • Press Enter to switch to Light",
                            false => "Currently Light • Press Enter to switch to Dark",
                            _ => "Switch between Dark Mode and Light Mode"
                        };
                        break;

                    case BluetoothSettingsName:
                        if (state.ConnectedBluetoothDevices.Count > 0)
                        {
                            string list = string.Join(", ", state.ConnectedBluetoothDevices.Take(3));
                            if (state.ConnectedBluetoothDevices.Count > 3)
                                list += $" (+{state.ConnectedBluetoothDevices.Count - 3} more)";
                            entry.Description = $"Connected: {list} • Enter for settings";
                        }
                        else if (state.IsBluetoothOn == false)
                        {
                            entry.Description = "Bluetooth is OFF • Manage Bluetooth and paired devices";
                        }
                        else
                        {
                            entry.Description = "Manage Bluetooth and paired devices";
                        }
                        break;
                }
            }
        }

        private static AppEntry Page(string name, string description, string uri, string keywords) => new AppEntry
        {
            Kind = ResultKind.Setting,
            Name = name,
            Description = description,
            TargetPath = uri,
            Keywords = keywords
        };

        private static AppEntry Toggle(
            string name,
            string description,
            Func<Task<(bool Success, string Message)>> action,
            string keywords) => new AppEntry
            {
                Kind = ResultKind.Setting,
                Name = name,
                Description = description,
                Keywords = keywords,
                RunAsync = action,
                KeepOpenAfterRun = true
            };
    }
}
