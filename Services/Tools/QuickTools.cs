using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using wSpot.Models;

namespace wSpot.Services
{
    public sealed record QuickToolResult(
        string Title,
        string Subtitle,
        string CopyValue,
        string? PreviewHexColor = null);

    /// <summary>
    /// Handles lightweight launcher utilities alongside math:
    /// unit conversions, number base conversions (hex/bin/oct/dec),
    /// Unix timestamps, and hex color previews (#RRGGBB / #RGB).
    /// </summary>
    public static class QuickTools
    {
        private static readonly Regex HexColorRegex = new(
            @"^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$",
            RegexOptions.Compiled);

        private static readonly Regex ConversionRegex = new(
            @"^(-?\d+(?:\.\d+)?)\s*([a-zA-Z°]+)\s+(?:to|in)\s+([a-zA-Z°]+)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex BaseConvertRegex = new(
            @"^(0[xXbBoO][0-9a-fA-F]+|-?\d+)\s+(?:to|in)\s+(hex|bin|binary|oct|octal|dec|decimal)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex BaseLiteralRegex = new(
            @"^(0[xX][0-9a-fA-F]{1,15}|0[bB][01]{1,63}|0[oO][0-7]{1,21})$",
            RegexOptions.Compiled);

        private static readonly Regex TimestampRegex = new(
            @"^(?:ts|timestamp)(?:\s+(-?\d{1,13}))?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Linear units mapped to (Category, FactorToBaseUnit, CanonicalLabel)
        private static readonly Dictionary<string, (string Category, double Factor, string Label)> LinearUnits =
            new(StringComparer.OrdinalIgnoreCase)
            {
                // Length (base: meter)
                ["mm"] = ("len", 0.001, "mm"),
                ["millimeter"] = ("len", 0.001, "mm"),
                ["millimeters"] = ("len", 0.001, "mm"),
                ["cm"] = ("len", 0.01, "cm"),
                ["centimeter"] = ("len", 0.01, "cm"),
                ["centimeters"] = ("len", 0.01, "cm"),
                ["m"] = ("len", 1.0, "m"),
                ["meter"] = ("len", 1.0, "m"),
                ["meters"] = ("len", 1.0, "m"),
                ["metre"] = ("len", 1.0, "m"),
                ["metres"] = ("len", 1.0, "m"),
                ["km"] = ("len", 1000.0, "km"),
                ["kilometer"] = ("len", 1000.0, "km"),
                ["kilometers"] = ("len", 1000.0, "km"),
                ["kilometre"] = ("len", 1000.0, "km"),
                ["kilometres"] = ("len", 1000.0, "km"),
                ["in"] = ("len", 0.0254, "in"),
                ["inch"] = ("len", 0.0254, "in"),
                ["inches"] = ("len", 0.0254, "in"),
                ["ft"] = ("len", 0.3048, "ft"),
                ["foot"] = ("len", 0.3048, "ft"),
                ["feet"] = ("len", 0.3048, "ft"),
                ["yd"] = ("len", 0.9144, "yd"),
                ["yard"] = ("len", 0.9144, "yd"),
                ["yards"] = ("len", 0.9144, "yd"),
                ["mi"] = ("len", 1609.344, "mi"),
                ["mile"] = ("len", 1609.344, "mi"),
                ["miles"] = ("len", 1609.344, "mi"),

                // Mass (base: kilogram)
                ["mg"] = ("mass", 0.000001, "mg"),
                ["g"] = ("mass", 0.001, "g"),
                ["gram"] = ("mass", 0.001, "g"),
                ["grams"] = ("mass", 0.001, "g"),
                ["kg"] = ("mass", 1.0, "kg"),
                ["kilogram"] = ("mass", 1.0, "kg"),
                ["kilograms"] = ("mass", 1.0, "kg"),
                ["oz"] = ("mass", 0.028349523125, "oz"),
                ["ounce"] = ("mass", 0.028349523125, "oz"),
                ["ounces"] = ("mass", 0.028349523125, "oz"),
                ["lb"] = ("mass", 0.45359237, "lbs"),
                ["lbs"] = ("mass", 0.45359237, "lbs"),
                ["pound"] = ("mass", 0.45359237, "lbs"),
                ["pounds"] = ("mass", 0.45359237, "lbs"),

                // Data (base: byte, binary 1024)
                ["b"] = ("data", 1.0, "B"),
                ["byte"] = ("data", 1.0, "B"),
                ["bytes"] = ("data", 1.0, "B"),
                ["kb"] = ("data", 1024.0, "KB"),
                ["mb"] = ("data", 1024.0 * 1024.0, "MB"),
                ["gb"] = ("data", 1024.0 * 1024.0 * 1024.0, "GB"),
                ["tb"] = ("data", 1024.0 * 1024.0 * 1024.0 * 1024.0, "TB"),

                // Time (base: second)
                ["ms"] = ("time", 0.001, "ms"),
                ["s"] = ("time", 1.0, "s"),
                ["sec"] = ("time", 1.0, "s"),
                ["secs"] = ("time", 1.0, "s"),
                ["second"] = ("time", 1.0, "s"),
                ["seconds"] = ("time", 1.0, "s"),
                ["min"] = ("time", 60.0, "min"),
                ["mins"] = ("time", 60.0, "min"),
                ["minute"] = ("time", 60.0, "min"),
                ["minutes"] = ("time", 60.0, "min"),
                ["hr"] = ("time", 3600.0, "hr"),
                ["hrs"] = ("time", 3600.0, "hr"),
                ["h"] = ("time", 3600.0, "hr"),
                ["hour"] = ("time", 3600.0, "hr"),
                ["hours"] = ("time", 3600.0, "hr"),
                ["d"] = ("time", 86400.0, "days"),
                ["day"] = ("time", 86400.0, "days"),
                ["days"] = ("time", 86400.0, "days"),
                ["wk"] = ("time", 604800.0, "weeks"),
                ["week"] = ("time", 604800.0, "weeks"),
                ["weeks"] = ("time", 604800.0, "weeks"),

                // Speed (base: km/h)
                ["kmh"] = ("speed", 1.0, "km/h"),
                ["kph"] = ("speed", 1.0, "km/h"),
                ["mph"] = ("speed", 1.609344, "mph"),
                ["kt"] = ("speed", 1.852, "knots"),
                ["knot"] = ("speed", 1.852, "knots"),
                ["knots"] = ("speed", 1.852, "knots"),

                // Volume (base: liter)
                ["ml"] = ("vol", 0.001, "mL"),
                ["l"] = ("vol", 1.0, "L"),
                ["liter"] = ("vol", 1.0, "L"),
                ["liters"] = ("vol", 1.0, "L"),
                ["litre"] = ("vol", 1.0, "L"),
                ["litres"] = ("vol", 1.0, "L"),
                ["gal"] = ("vol", 3.785411784, "gal"),
                ["gallon"] = ("vol", 3.785411784, "gal"),
                ["gallons"] = ("vol", 3.785411784, "gal"),
                ["floz"] = ("vol", 0.0295735295625, "fl oz"),
                ["cup"] = ("vol", 0.2365882365, "cups"),
                ["cups"] = ("vol", 0.2365882365, "cups")
            };

        public static bool TryEvaluate(string? query, DateTime nowUtc, out QuickToolResult result)
        {
            result = null!;
            string trimmed = (query ?? string.Empty).Trim();
            if (trimmed.Length == 0) return false;

            if (TryColorPreview(trimmed, out result)) return true;
            if (TryTimestamp(trimmed, nowUtc, out result)) return true;
            if (TryBaseConversion(trimmed, out result)) return true;
            if (TryBaseLiteral(trimmed, out result)) return true;
            if (TryUnitConversion(trimmed, out result)) return true;

            return false;
        }

        public static AppEntry ToAppEntry(QuickToolResult result) => new AppEntry
        {
            Kind = ResultKind.Calculator,
            Name = result.Title,
            TargetPath = result.CopyValue,
            Description = result.Subtitle,
            PreviewColorHex = result.PreviewHexColor,
            TrackUsage = false
        };

        private static bool TryColorPreview(string text, out QuickToolResult result)
        {
            result = null!;
            var match = HexColorRegex.Match(text);
            if (!match.Success) return false;

            string raw = match.Groups[1].Value;
            string hex6 = raw.Length == 3
                ? $"{raw[0]}{raw[0]}{raw[1]}{raw[1]}{raw[2]}{raw[2]}"
                : raw;

            int r = Convert.ToInt32(hex6.Substring(0, 2), 16);
            int g = Convert.ToInt32(hex6.Substring(2, 2), 16);
            int b = Convert.ToInt32(hex6.Substring(4, 2), 16);
            string canonical = "#" + hex6.ToUpperInvariant();
            string rgb = $"rgb({r}, {g}, {b})";
            string hsl = ToHslString(r, g, b);

            result = new QuickToolResult(
                canonical,
                $"{rgb} • {hsl} • Press Enter to copy RGB",
                rgb,
                canonical);
            return true;
        }

        private static string ToHslString(int rByte, int gByte, int bByte)
        {
            double r = rByte / 255.0;
            double g = gByte / 255.0;
            double b = bByte / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double delta = max - min;

            double l = (max + min) / 2.0;
            double s = delta == 0 ? 0 : delta / (1.0 - Math.Abs(2.0 * l - 1.0));
            double h = 0;

            if (delta != 0)
            {
                if (max == r) h = 60.0 * (((g - b) / delta) % 6.0);
                else if (max == g) h = 60.0 * (((b - r) / delta) + 2.0);
                else h = 60.0 * (((r - g) / delta) + 4.0);
                if (h < 0) h += 360.0;
            }

            return $"hsl({Math.Round(h)}, {Math.Round(s * 100)}%, {Math.Round(l * 100)}%)";
        }

        private static bool TryTimestamp(string text, DateTime nowUtc, out QuickToolResult result)
        {
            result = null!;
            var match = TimestampRegex.Match(text);
            if (!match.Success) return false;

            if (!match.Groups[1].Success)
            {
                long unix = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
                string copy = unix.ToString(CultureInfo.InvariantCulture);
                result = new QuickToolResult(
                    copy,
                    $"Current Unix timestamp (UTC: {nowUtc:yyyy-MM-dd HH:mm:ss}) • Enter to copy",
                    copy);
                return true;
            }

            string num = match.Groups[1].Value;
            if (!long.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
                return false;

            try
            {
                DateTimeOffset dto = num.TrimStart('-').Length >= 12
                    ? DateTimeOffset.FromUnixTimeMilliseconds(value)
                    : DateTimeOffset.FromUnixTimeSeconds(value);

                string iso = dto.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
                string local = dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                result = new QuickToolResult(
                    $"{dto.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC",
                    $"Local: {local} • Enter to copy ISO ({iso})",
                    iso);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        private static bool TryBaseConversion(string text, out QuickToolResult result)
        {
            result = null!;
            var match = BaseConvertRegex.Match(text);
            if (!match.Success) return false;

            if (!TryParseInteger(match.Groups[1].Value, out long number))
                return false;

            string target = match.Groups[2].Value.ToLowerInvariant();
            string formatted = target switch
            {
                "hex" => FormatSigned(number, 16, "0x", upper: true),
                "bin" or "binary" => FormatSigned(number, 2, "0b", upper: false),
                "oct" or "octal" => FormatSigned(number, 8, "0o", upper: false),
                "dec" or "decimal" => number.ToString(CultureInfo.InvariantCulture),
                _ => string.Empty
            };

            if (formatted.Length == 0) return false;

            result = new QuickToolResult(
                formatted,
                $"Converted from {match.Groups[1].Value} • Press Enter to copy",
                formatted);
            return true;
        }

        private static bool TryBaseLiteral(string text, out QuickToolResult result)
        {
            result = null!;
            if (!BaseLiteralRegex.IsMatch(text)) return false;
            if (!TryParseInteger(text, out long number)) return false;

            string dec = number.ToString(CultureInfo.InvariantCulture);
            string hex = FormatSigned(number, 16, "0x", upper: true);
            string bin = FormatSigned(number, 2, "0b", upper: false);
            string oct = FormatSigned(number, 8, "0o", upper: false);

            result = new QuickToolResult(
                dec,
                $"hex: {hex} • bin: {bin} • oct: {oct} • Enter to copy decimal",
                dec);
            return true;
        }

        private static bool TryParseInteger(string raw, out long value)
        {
            value = 0;
            try
            {
                if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    value = Convert.ToInt64(raw.Substring(2), 16);
                    return true;
                }
                if (raw.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
                {
                    value = Convert.ToInt64(raw.Substring(2), 2);
                    return true;
                }
                if (raw.StartsWith("0o", StringComparison.OrdinalIgnoreCase))
                {
                    value = Convert.ToInt64(raw.Substring(2), 8);
                    return true;
                }

                return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            }
            catch
            {
                return false;
            }
        }

        private static string FormatSigned(long number, int radix, string prefix, bool upper)
        {
            if (number < 0)
            {
                string abs = Convert.ToString(Math.Abs(number), radix);
                if (upper) abs = abs.ToUpperInvariant();
                return "-" + prefix + abs;
            }

            string digits = Convert.ToString(number, radix);
            if (upper) digits = digits.ToUpperInvariant();
            return prefix + digits;
        }

        private static bool TryUnitConversion(string text, out QuickToolResult result)
        {
            result = null!;
            var match = ConversionRegex.Match(text);
            if (!match.Success) return false;

            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount))
                return false;

            string fromUnit = match.Groups[2].Value;
            string toUnit = match.Groups[3].Value;

            if (TryTemperature(amount, fromUnit, toUnit, out double tempValue, out string tempLabel))
            {
                string formatted = FormatValue(tempValue);
                result = new QuickToolResult(
                    $"{formatted} {tempLabel}",
                    $"{match.Groups[1].Value} {fromUnit} → {tempLabel} • Press Enter to copy",
                    formatted);
                return true;
            }

            if (!LinearUnits.TryGetValue(fromUnit, out var from) || !LinearUnits.TryGetValue(toUnit, out var to))
                return false;

            if (!string.Equals(from.Category, to.Category, StringComparison.Ordinal))
                return false;

            double converted = (amount * from.Factor) / to.Factor;
            if (double.IsNaN(converted) || double.IsInfinity(converted))
                return false;

            string valueStr = FormatValue(converted);
            result = new QuickToolResult(
                $"{valueStr} {to.Label}",
                $"{FormatValue(amount)} {from.Label} → {to.Label} • Press Enter to copy",
                valueStr);
            return true;
        }

        private static bool TryTemperature(double value, string fromRaw, string toRaw, out double converted, out string label)
        {
            converted = 0;
            label = string.Empty;

            string? from = NormalizeTemp(fromRaw);
            string? to = NormalizeTemp(toRaw);
            if (from is null || to is null) return false;

            double celsius = from switch
            {
                "C" => value,
                "F" => (value - 32.0) * 5.0 / 9.0,
                "K" => value - 273.15,
                _ => value
            };

            converted = to switch
            {
                "C" => celsius,
                "F" => (celsius * 9.0 / 5.0) + 32.0,
                "K" => celsius + 273.15,
                _ => celsius
            };

            label = to switch
            {
                "C" => "°C",
                "F" => "°F",
                "K" => "K",
                _ => to
            };
            return true;
        }

        private static string? NormalizeTemp(string unit) => unit.ToLowerInvariant() switch
        {
            "c" or "°c" or "celsius" => "C",
            "f" or "°f" or "fahrenheit" => "F",
            "k" or "kelvin" => "K",
            _ => null
        };

        private static string FormatValue(double value)
        {
            double clean = Math.Abs(value) < 1e-12 ? 0 : value;
            return Math.Round(clean, 6).ToString("G10", CultureInfo.InvariantCulture);
        }
    }
}
