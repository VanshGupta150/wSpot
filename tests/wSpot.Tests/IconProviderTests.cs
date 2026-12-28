using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using wSpot.Models;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class IconProviderTests
    {
        [Fact]
        public async Task LoadAsync_ForFolder_ReturnsNonNullYellowFolderBitmap()
        {
            var provider = new IconProvider();
            var entry = new AppEntry
            {
                Kind = ResultKind.Folder,
                Name = "Windows",
                TargetPath = Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            };

            var img = await provider.LoadAsync(entry) as BitmapSource;
            Assert.NotNull(img);
            Assert.True(img!.Width > 0 && img.Height > 0);

            int stride = img.PixelWidth * 4;
            byte[] pixels = new byte[img.PixelHeight * stride];
            img.CopyPixels(pixels, stride, 0);

            int yellowPixels = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];
                if (a > 50 && r > 180 && g > 140 && b < 100)
                    yellowPixels++;
            }

            Assert.True(yellowPixels > 50, $"Expected yellow folder pixels, got {yellowPixels}");
        }
    }
}
