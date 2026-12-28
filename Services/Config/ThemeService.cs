using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace wSpot.Services
{
    public sealed record ThemeDefinition(
        string Id,
        string Name,
        string Description,
        string ShellStart,
        string ShellEnd,
        string HeaderStart,
        string HeaderEnd,
        string Surface,
        string Elevated,
        string Input,
        string Hover,
        string Chip,
        string BorderGlass,
        string BorderSubtle,
        string AccentPrimary,
        string AccentSecondary,
        string AccentGradEnd,
        string AccentHoverStart,
        string AccentHoverEnd,
        string SelectedStart,
        string SelectedEnd,
        string SelectedBorder,
        string AiBubbleBorder,
        string Emerald,
        string Amber,
        string Rose,
        string TextPrimary,
        string TextSecondary,
        string TextMuted,
        string MatchHighlight,
        string CodeCardBg,
        string CodeHeaderBg,
        string CodeText,
        string InlineCodeBg,
        string InlineCodeFg);

    public sealed record AppearanceSettings(
        string ThemeId,
        int WindowOpacityPercent,
        int CardOpacityPercent,
        int LauncherWidth);

    /// <summary>
    /// Curated minimalist theme library with instant live switching across all open
    /// wSpot windows (no restart required). Persisted in SQLite under "app_theme".
    /// </summary>
    public static class ThemeService
    {
        public const string SettingKey = "app_theme";
        public const string WindowOpacityKey = "ui_window_opacity";
        public const string CardOpacityKey = "ui_card_opacity";
        public const string LauncherWidthKey = "ui_launcher_width";

        public const string DefaultThemeId = "classic";
        public const int DefaultWindowOpacity = 90;
        public const int MinWindowOpacity = 50;
        public const int MaxWindowOpacity = 100;

        public const int DefaultCardOpacity = 100;
        public const int MinCardOpacity = 60;
        public const int MaxCardOpacity = 100;

        public const int DefaultLauncherWidth = 1000;
        public const int MinLauncherWidth = 760;
        public const int MaxLauncherWidth = 1160;

        public static readonly IReadOnlyList<ThemeDefinition> AllThemes = new[]
        {
            // 1. Default theme: Classic Dark
            new ThemeDefinition(
                Id: "classic",
                Name: "Classic Dark",
                Description: "Clean charcoal & VS Code blue (default)",
                ShellStart: "#DB252526", ShellEnd: "#DB1E1E20",
                HeaderStart: "#E6252526", HeaderEnd: "#E6252526",
                Surface: "#FF28282B", Elevated: "#FF252526", Input: "#FF1B1B1E", Hover: "#FF2D2D30", Chip: "#FF3A3A3F",
                BorderGlass: "#FF3E3E42", BorderSubtle: "#FF333337",
                AccentPrimary: "#FF0E639C", AccentSecondary: "#FF4EC9B0", AccentGradEnd: "#FF007ACC",
                AccentHoverStart: "#FF1177BB", AccentHoverEnd: "#FF0E8AD8",
                SelectedStart: "#FF094771", SelectedEnd: "#FF094771", SelectedBorder: "#FF0E639C",
                AiBubbleBorder: "#FF3E3E42",
                Emerald: "#FF6AC26B", Amber: "#FFE5B567", Rose: "#FFFF6B68",
                TextPrimary: "#FFFFFFFF", TextSecondary: "#FFC8C8C8", TextMuted: "#FF9D9D9D",
                MatchHighlight: "#FFFFC66D",
                CodeCardBg: "#FF18181A", CodeHeaderBg: "#FF252526", CodeText: "#FFDCDCAA",
                InlineCodeBg: "#FF2D2D30", InlineCodeFg: "#FFCE9178"),

            // 2. Minimalist logo-inspired theme
            new ThemeDefinition(
                Id: "prism",
                Name: "wSpot Prism",
                Description: "Minimalist obsidian inspired by the wSpot logo (cyan → cobalt → soft violet)",
                ShellStart: "#DB0D1018", ShellEnd: "#DB090B11",
                HeaderStart: "#E611141F", HeaderEnd: "#E60E111A",
                Surface: "#FF131620", Elevated: "#FF181C29", Input: "#FF0B0D14", Hover: "#14FFFFFF", Chip: "#14FFFFFF",
                BorderGlass: "#24FFFFFF", BorderSubtle: "#14FFFFFF",
                AccentPrimary: "#FF38BDF8", AccentSecondary: "#FFA78BFA", AccentGradEnd: "#FF6366F1",
                AccentHoverStart: "#FF7DD3FC", AccentHoverEnd: "#FF818CF8",
                SelectedStart: "#FF16213A", SelectedEnd: "#FF1B1C38", SelectedBorder: "#4D6366F1",
                AiBubbleBorder: "#3D818CF8",
                Emerald: "#FF34D399", Amber: "#FFFBBF24", Rose: "#FFFB7185",
                TextPrimary: "#FFF1F5F9", TextSecondary: "#FF9CA7BA", TextMuted: "#FF647087",
                MatchHighlight: "#FF7DD3FC",
                CodeCardBg: "#FF080A10", CodeHeaderBg: "#FF111520", CodeText: "#FFE2E8F0",
                InlineCodeBg: "#266366F1", InlineCodeFg: "#FFA5B4FC"),

            // 3. Midnight Glass
            new ThemeDefinition(
                Id: "midnight",
                Name: "Midnight Glass",
                Description: "Deep obsidian with calm electric blue & cyan accents",
                ShellStart: "#DB131620", ShellEnd: "#DB0D0F15",
                HeaderStart: "#E6171B26", HeaderEnd: "#E6141722",
                Surface: "#FF171A22", Elevated: "#FF1E222D", Input: "#FF0D0F14", Hover: "#14FFFFFF", Chip: "#14FFFFFF",
                BorderGlass: "#28FFFFFF", BorderSubtle: "#16FFFFFF",
                AccentPrimary: "#FF3B82F6", AccentSecondary: "#FF22D3EE", AccentGradEnd: "#FF06B6D4",
                AccentHoverStart: "#FF60A5FA", AccentHoverEnd: "#FF22D3EE",
                SelectedStart: "#FF192B49", SelectedEnd: "#FF142138", SelectedBorder: "#443B82F6",
                AiBubbleBorder: "#4438BDF8",
                Emerald: "#FF34D399", Amber: "#FFFBBF24", Rose: "#FFF87171",
                TextPrimary: "#FFF3F4F6", TextSecondary: "#FFA1A8B8", TextMuted: "#FF646C7E",
                MatchHighlight: "#FFFFC66D",
                CodeCardBg: "#FF0B0D13", CodeHeaderBg: "#FF141824", CodeText: "#FFE2E8F0",
                InlineCodeBg: "#283B82F6", InlineCodeFg: "#FF7DD3FC"),

            // 4. Nord Frost
            new ThemeDefinition(
                Id: "nord",
                Name: "Nord Frost",
                Description: "Calm arctic slate inspired by the Nord palette",
                ShellStart: "#DB2E3440", ShellEnd: "#DB242933",
                HeaderStart: "#E63B4252", HeaderEnd: "#E6343A48",
                Surface: "#FF3B4252", Elevated: "#FF434C5E", Input: "#FF272C36", Hover: "#18ECEFF4", Chip: "#16ECEFF4",
                BorderGlass: "#FF4C566A", BorderSubtle: "#28ECEFF4",
                AccentPrimary: "#FF5E81AC", AccentSecondary: "#FF88C0D0", AccentGradEnd: "#FF81A1C1",
                AccentHoverStart: "#FF81A1C1", AccentHoverEnd: "#FF8FBCBB",
                SelectedStart: "#FF3E5168", SelectedEnd: "#FF384A5E", SelectedBorder: "#6688C0D0",
                AiBubbleBorder: "#5588C0D0",
                Emerald: "#FFA3BE8C", Amber: "#FFEBCB8B", Rose: "#FFBF616A",
                TextPrimary: "#FFECEFF4", TextSecondary: "#FFD8DEE9", TextMuted: "#FF909BB0",
                MatchHighlight: "#FFEBCB8B",
                CodeCardBg: "#FF242933", CodeHeaderBg: "#FF2E3440", CodeText: "#FFD8DEE9",
                InlineCodeBg: "#2E88C0D0", InlineCodeFg: "#FF88C0D0"),

            // 5. Emerald Forest
            new ThemeDefinition(
                Id: "forest",
                Name: "Emerald Forest",
                Description: "Muted pine slate with gentle emerald highlights",
                ShellStart: "#DB0D1613", ShellEnd: "#DB09100E",
                HeaderStart: "#E6111D18", HeaderEnd: "#E60E1814",
                Surface: "#FF121F1A", Elevated: "#FF182822", Input: "#FF0A110E", Hover: "#14FFFFFF", Chip: "#14FFFFFF",
                BorderGlass: "#2634D399", BorderSubtle: "#1634D399",
                AccentPrimary: "#FF10B981", AccentSecondary: "#FF34D399", AccentGradEnd: "#FF059669",
                AccentHoverStart: "#FF34D399", AccentHoverEnd: "#FF10B981",
                SelectedStart: "#FF133328", SelectedEnd: "#FF0F2920", SelectedBorder: "#4D10B981",
                AiBubbleBorder: "#4434D399",
                Emerald: "#FF6EE7B7", Amber: "#FFFCD34D", Rose: "#FFFB7185",
                TextPrimary: "#FFECFDF5", TextSecondary: "#FF9CB8AB", TextMuted: "#FF627E72",
                MatchHighlight: "#FF6EE7B7",
                CodeCardBg: "#FF080F0C", CodeHeaderBg: "#FF111E18", CodeText: "#FFD1FAE5",
                InlineCodeBg: "#2810B981", InlineCodeFg: "#FF6EE7B7"),

            // 6. Low-glare warm premium light theme (no harsh pure-white eye strain)
            new ThemeDefinition(
                Id: "soft-light",
                Name: "Soft Mist",
                Description: "Warm low-glare stone light that pairs comfortably with dark apps",
                ShellStart: "#E8EAE6DE", ShellEnd: "#E8DFDBD2",
                HeaderStart: "#EFEFECE6", HeaderEnd: "#EFE9E5DC",
                Surface: "#FFF5F3EE", Elevated: "#FFF7F5F0", Input: "#FFE5E2DA", Hover: "#12232730", Chip: "#12232730",
                BorderGlass: "#2E232730", BorderSubtle: "#18232730",
                AccentPrimary: "#FF3B6B9E", AccentSecondary: "#FF5E5AA8", AccentGradEnd: "#FF4F6DA8",
                AccentHoverStart: "#FF4B7EB3", AccentHoverEnd: "#FF6B7EB8",
                SelectedStart: "#FFD9E2EE", SelectedEnd: "#FFDDDDE8", SelectedBorder: "#593B6B9E",
                AiBubbleBorder: "#333B6B9E",
                Emerald: "#FF2F7D57", Amber: "#FF9A6A1D", Rose: "#FFB5444F",
                TextPrimary: "#FF232730", TextSecondary: "#FF4D5462", TextMuted: "#FF6E7583",
                MatchHighlight: "#FF275285",
                CodeCardBg: "#FF222630", CodeHeaderBg: "#FF2C313D", CodeText: "#FFE6E9EF",
                InlineCodeBg: "#1F3B6B9E", InlineCodeFg: "#FF275285")
        };

        public static ThemeDefinition Default => AllThemes[0];

        public static ThemeDefinition Resolve(string? themeId)
        {
            if (string.IsNullOrWhiteSpace(themeId))
                return Default;

            string trimmed = themeId.Trim();
            return AllThemes.FirstOrDefault(t =>
                string.Equals(t.Id, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase)) ?? Default;
        }

        public static string LoadSavedThemeId(AppDatabase database) =>
            Resolve(database.GetSetting(SettingKey)).Id;

        public static void SaveThemeId(AppDatabase database, string themeId) =>
            database.SetSetting(SettingKey, Resolve(themeId).Id);

        public static int ClampWindowOpacity(int percent) => Math.Clamp(percent, MinWindowOpacity, MaxWindowOpacity);
        public static int ClampCardOpacity(int percent) => Math.Clamp(percent, MinCardOpacity, MaxCardOpacity);
        public static int ClampLauncherWidth(int width) => Math.Clamp(width, MinLauncherWidth, MaxLauncherWidth);

        public static AppearanceSettings LoadAppearance(AppDatabase database)
        {
            string themeId = LoadSavedThemeId(database);
            int windowOpacity = int.TryParse(database.GetSetting(WindowOpacityKey), out int wo)
                ? ClampWindowOpacity(wo)
                : DefaultWindowOpacity;
            int cardOpacity = int.TryParse(database.GetSetting(CardOpacityKey), out int co)
                ? ClampCardOpacity(co)
                : DefaultCardOpacity;
            int width = int.TryParse(database.GetSetting(LauncherWidthKey), out int lw)
                ? ClampLauncherWidth(lw)
                : DefaultLauncherWidth;

            return new AppearanceSettings(themeId, windowOpacity, cardOpacity, width);
        }

        public static void SaveAppearance(AppDatabase database, AppearanceSettings settings)
        {
            database.SetSetting(SettingKey, Resolve(settings.ThemeId).Id);
            database.SetSetting(WindowOpacityKey, ClampWindowOpacity(settings.WindowOpacityPercent).ToString());
            database.SetSetting(CardOpacityKey, ClampCardOpacity(settings.CardOpacityPercent).ToString());
            database.SetSetting(LauncherWidthKey, ClampLauncherWidth(settings.LauncherWidth).ToString());
        }

        public static string ApplyTheme(string? themeId, ResourceDictionary? targetResources = null) =>
            ApplyAppearance(new AppearanceSettings(Resolve(themeId).Id, DefaultWindowOpacity, DefaultCardOpacity, DefaultLauncherWidth), targetResources);

        public static string ApplyAppearance(AppearanceSettings settings, ResourceDictionary? targetResources = null)
        {
            var theme = Resolve(settings.ThemeId);
            var resources = targetResources ?? Application.Current?.Resources;
            if (resources is null)
                return theme.Id;

            int shellAlpha = ClampWindowOpacity(settings.WindowOpacityPercent);
            int headerAlpha = Math.Min(100, shellAlpha + 6);
            int cardAlpha = ClampCardOpacity(settings.CardOpacityPercent);

            resources["ShellBackdropBrush"] = MakeGradient(WithAlpha(theme.ShellStart, shellAlpha), WithAlpha(theme.ShellEnd, shellAlpha), 0, 0, 1, 1);
            resources["HeaderBackdropBrush"] = MakeGradient(WithAlpha(theme.HeaderStart, headerAlpha), WithAlpha(theme.HeaderEnd, headerAlpha), 0, 0, 1, 0);
            resources["BgSurfaceBrush"] = MakeSolid(WithAlpha(theme.Surface, cardAlpha));
            resources["BgElevatedBrush"] = MakeSolid(theme.Elevated);
            resources["BgInputBrush"] = MakeSolid(WithAlpha(theme.Input, cardAlpha));
            resources["BgHoverBrush"] = MakeSolid(theme.Hover);
            resources["BgChipBrush"] = MakeSolid(theme.Chip);
            resources["BorderGlassBrush"] = MakeSolid(theme.BorderGlass);
            resources["BorderSubtleBrush"] = MakeSolid(theme.BorderSubtle);
            resources["AccentBlueBrush"] = MakeSolid(theme.AccentPrimary);
            resources["AccentCyanBrush"] = MakeSolid(theme.AccentSecondary);
            resources["AccentEmeraldBrush"] = MakeSolid(theme.Emerald);
            resources["AccentAmberBrush"] = MakeSolid(theme.Amber);
            resources["AccentRoseBrush"] = MakeSolid(theme.Rose);
            resources["AccentGradientBrush"] = MakeGradient(theme.AccentPrimary, theme.AccentGradEnd, 0, 0, 1, 1);
            resources["AccentGradientHoverBrush"] = MakeGradient(theme.AccentHoverStart, theme.AccentHoverEnd, 0, 0, 1, 1);
            resources["SelectedRowGradientBrush"] = MakeGradient(theme.SelectedStart, theme.SelectedEnd, 0, 0, 1, 0);
            resources["SelectedRowBorderBrush"] = MakeSolid(theme.SelectedBorder);
            resources["AiBubbleBorderBrush"] = MakeSolid(theme.AiBubbleBorder);
            resources["TextPrimaryBrush"] = MakeSolid(theme.TextPrimary);
            resources["TextSecondaryBrush"] = MakeSolid(theme.TextSecondary);
            resources["TextMutedBrush"] = MakeSolid(theme.TextMuted);
            resources["MatchHighlightBrush"] = MakeSolid(theme.MatchHighlight);
            resources["CodeCardBgBrush"] = MakeSolid(theme.CodeCardBg);
            resources["CodeHeaderBgBrush"] = MakeSolid(theme.CodeHeaderBg);
            resources["CodeTextBrush"] = MakeSolid(theme.CodeText);
            resources["InlineCodeBgBrush"] = MakeSolid(theme.InlineCodeBg);
            resources["InlineCodeFgBrush"] = MakeSolid(theme.InlineCodeFg);

            return theme.Id;
        }

        public static Color WithAlpha(string hex, int percent)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            byte a = (byte)Math.Round(Math.Clamp(percent, 0, 100) * 2.55);
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        private static SolidColorBrush MakeSolid(string hex) => MakeSolid((Color)ColorConverter.ConvertFromString(hex));

        private static SolidColorBrush MakeSolid(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static LinearGradientBrush MakeGradient(string startHex, string endHex, double x1, double y1, double x2, double y2) =>
            MakeGradient((Color)ColorConverter.ConvertFromString(startHex), (Color)ColorConverter.ConvertFromString(endHex), x1, y1, x2, y2);

        private static LinearGradientBrush MakeGradient(Color startColor, Color endColor, double x1, double y1, double x2, double y2)
        {
            var brush = new LinearGradientBrush(startColor, endColor, new Point(x1, y1), new Point(x2, y2));
            brush.Freeze();
            return brush;
        }
    }
}
