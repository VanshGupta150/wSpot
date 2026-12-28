using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class ThemeServiceTests
    {
        [Fact]
        public void AllThemes_UsesMinimalistCuratedSetWithClassicDefault()
        {
            Assert.Equal("classic", ThemeService.DefaultThemeId);
            Assert.Equal("Classic Dark", ThemeService.Default.Name);
            Assert.Equal(6, ThemeService.AllThemes.Count);
            Assert.Contains(ThemeService.AllThemes, t => t.Id == "classic" && t.Name == "Classic Dark");
            Assert.Contains(ThemeService.AllThemes, t => t.Id == "prism" && t.Name == "wSpot Prism");
            Assert.Contains(ThemeService.AllThemes, t => t.Id == "midnight");
            Assert.Contains(ThemeService.AllThemes, t => t.Id == "nord");
            Assert.Contains(ThemeService.AllThemes, t => t.Id == "forest");
            Assert.Contains(ThemeService.AllThemes, t => t.Id == "soft-light" && t.Name == "Soft Mist");

            // Removed loud/unused themes must stay absent.
            Assert.DoesNotContain(ThemeService.AllThemes, t => t.Id == "sunset" || t.Id == "amethyst");

            Assert.Equal(
                ThemeService.AllThemes.Count,
                ThemeService.AllThemes.Select(t => t.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void Resolve_HandlesIdNameCaseInsensitiveAndInvalidFallback()
        {
            Assert.Equal("classic", ThemeService.Resolve(null).Id);
            Assert.Equal("classic", ThemeService.Resolve("").Id);
            Assert.Equal("classic", ThemeService.Resolve("does-not-exist").Id);
            Assert.Equal("prism", ThemeService.Resolve("PRISM").Id);
            Assert.Equal("soft-light", ThemeService.Resolve("Soft Mist").Id);
            Assert.Equal("nord", ThemeService.Resolve("  nord ").Id);
        }

        [Fact]
        public void ApplyTheme_PopulatesValidFrozenBrushesForEveryTheme()
        {
            var dict = new ResourceDictionary();
            foreach (var theme in ThemeService.AllThemes)
            {
                string applied = ThemeService.ApplyTheme(theme.Id, dict);
                Assert.Equal(theme.Id, applied);
                Assert.IsAssignableFrom<Brush>(dict["ShellBackdropBrush"]);
                Assert.IsAssignableFrom<Brush>(dict["BgSurfaceBrush"]);
                Assert.IsAssignableFrom<Brush>(dict["AccentGradientBrush"]);
                Assert.IsAssignableFrom<Brush>(dict["TextPrimaryBrush"]);
                Assert.IsAssignableFrom<Brush>(dict["MatchHighlightBrush"]);
                Assert.IsAssignableFrom<Brush>(dict["CodeCardBgBrush"]);
            }
        }

        [Fact]
        public void Appearance_UsesConfiguredDefaultsClampsAndAppliesAlpha()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "wspot_appearance_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var db = new AppDatabase(Path.Combine(tempDir, "test.db"));

                var defaults = ThemeService.LoadAppearance(db);
                Assert.Equal("classic", defaults.ThemeId);
                Assert.Equal(90, defaults.WindowOpacityPercent);
                Assert.Equal(100, defaults.CardOpacityPercent);
                Assert.Equal(1000, defaults.LauncherWidth);

                ThemeService.SaveAppearance(db, new AppearanceSettings("prism", 10, 200, 3000));
                var clamped = ThemeService.LoadAppearance(db);
                Assert.Equal("prism", clamped.ThemeId);
                Assert.Equal(ThemeService.MinWindowOpacity, clamped.WindowOpacityPercent);
                Assert.Equal(ThemeService.MaxCardOpacity, clamped.CardOpacityPercent);
                Assert.Equal(ThemeService.MaxLauncherWidth, clamped.LauncherWidth);

                var dict = new ResourceDictionary();
                ThemeService.ApplyAppearance(new AppearanceSettings("classic", 70, 80, 1020), dict);
                var shell = (LinearGradientBrush)dict["ShellBackdropBrush"];
                var surface = (SolidColorBrush)dict["BgSurfaceBrush"];
                Assert.Equal((byte)Math.Round(70 * 2.55), shell.GradientStops[0].Color.A);
                Assert.Equal((byte)Math.Round(80 * 2.55), surface.Color.A);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
