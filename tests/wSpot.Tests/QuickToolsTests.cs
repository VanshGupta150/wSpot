using System;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class QuickToolsTests
    {
        [Fact]
        public void UnitConversions_ConvertSupportedCategoriesAndRejectMismatches()
        {
            var now = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

            Assert.True(QuickTools.TryEvaluate("10 km to miles", now, out var km));
            Assert.StartsWith("6.21371", km.CopyValue);

            Assert.True(QuickTools.TryEvaluate("100 c to f", now, out var cToF));
            Assert.Equal("212", cToF.CopyValue);

            Assert.True(QuickTools.TryEvaluate("32 f in c", now, out var fToC));
            Assert.Equal("0", fToC.CopyValue);

            Assert.True(QuickTools.TryEvaluate("2 gb to mb", now, out var data));
            Assert.Equal("2048", data.CopyValue);

            Assert.True(QuickTools.TryEvaluate("90 min to hr", now, out var time));
            Assert.Equal("1.5", time.CopyValue);

            Assert.True(QuickTools.TryEvaluate("1 kg to lbs", now, out var mass));
            Assert.StartsWith("2.20462", mass.CopyValue);

            Assert.False(QuickTools.TryEvaluate("10 km to kg", now, out _));
        }

        [Fact]
        public void BaseConversionsAndLiterals_WorkAccurately()
        {
            var now = DateTime.UtcNow;

            Assert.True(QuickTools.TryEvaluate("255 to hex", now, out var toHex));
            Assert.Equal("0xFF", toHex.CopyValue);

            Assert.True(QuickTools.TryEvaluate("10 to bin", now, out var toBin));
            Assert.Equal("0b1010", toBin.CopyValue);

            Assert.True(QuickTools.TryEvaluate("0xFF", now, out var hexLit));
            Assert.Equal("255", hexLit.CopyValue);
            Assert.Contains("0b11111111", hexLit.Subtitle);

            Assert.True(QuickTools.TryEvaluate("0b1010 to hex", now, out var binToHex));
            Assert.Equal("0xA", binToHex.CopyValue);
        }

        [Fact]
        public void TimestampsAndColors_ParseCorrectly()
        {
            var now = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

            Assert.True(QuickTools.TryEvaluate("ts", now, out var currentTs));
            Assert.Equal(new DateTimeOffset(now).ToUnixTimeSeconds().ToString(), currentTs.CopyValue);

            Assert.True(QuickTools.TryEvaluate("timestamp 1700000000", now, out var secTs));
            Assert.Equal("2023-11-14T22:13:20Z", secTs.CopyValue);

            Assert.True(QuickTools.TryEvaluate("ts 1700000000000", now, out var msTs));
            Assert.Equal("2023-11-14T22:13:20Z", msTs.CopyValue);

            Assert.True(QuickTools.TryEvaluate("#FF5733", now, out var fullColor));
            Assert.Equal("#FF5733", fullColor.PreviewHexColor);
            Assert.Equal("rgb(255, 87, 51)", fullColor.CopyValue);
            Assert.Contains("hsl(", fullColor.Subtitle);

            Assert.True(QuickTools.TryEvaluate("#F53", now, out var shortColor));
            Assert.Equal("#FF5533", shortColor.PreviewHexColor);

            Assert.False(QuickTools.TryEvaluate("#12345", now, out _));
        }
    }
}
