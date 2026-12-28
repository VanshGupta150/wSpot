using System;

namespace wSpot.Services
{
    public enum QueryMode
    {
        All,
        Calculator,
        Shell,
        FilesOnly,
        AppsOnly,
        SettingsOnly,
        Windows,
        Clipboard,
        Ai
    }

    public sealed record ParsedQuery(QueryMode Mode, string InnerQuery);

    /// <summary>
    /// Parses quick-mode launcher prefixes so power users can narrow results instantaneously:
    ///   =  calculator / units / color / timestamp
    ///   >  run shell command (PowerShell / cmd)
    ///   f  files &amp; folders only ("f report")
    ///   a  apps only ("a chrome")
    ///   s  settings &amp; toggles only ("s wifi")
    ///   w  open window switcher ("w code")
    ///   cb / clip  clipboard history ("cb" or "clip http")
    ///   ? / ai     AI assistant ("? what is oop")
    /// </summary>
    public static class QueryModeParser
    {
        public static ParsedQuery Parse(string? rawQuery)
        {
            // Only trim leading whitespace so trailing spaces after single-letter prefixes
            // like "s ", "w ", "f ", "a " are preserved and trigger the mode immediately.
            string text = (rawQuery ?? string.Empty).TrimStart();
            if (text.Length == 0)
                return new ParsedQuery(QueryMode.All, string.Empty);

            if (text.StartsWith("=", StringComparison.Ordinal))
                return new ParsedQuery(QueryMode.Calculator, text.Substring(1).Trim());

            if (text.StartsWith(">", StringComparison.Ordinal))
                return new ParsedQuery(QueryMode.Shell, text.Substring(1).Trim());

            if (text.StartsWith("?", StringComparison.Ordinal))
                return new ParsedQuery(QueryMode.Ai, text.Substring(1).Trim());

            if (text.StartsWith("ai ", StringComparison.OrdinalIgnoreCase))
                return new ParsedQuery(QueryMode.Ai, text.Substring(3).Trim());

            string trimmed = text.TrimEnd();
            if (string.Equals(trimmed, "cb", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "clip", StringComparison.OrdinalIgnoreCase))
                return new ParsedQuery(QueryMode.Clipboard, string.Empty);

            if (text.StartsWith("cb ", StringComparison.OrdinalIgnoreCase))
                return new ParsedQuery(QueryMode.Clipboard, text.Substring(3).Trim());

            if (text.StartsWith("clip ", StringComparison.OrdinalIgnoreCase))
                return new ParsedQuery(QueryMode.Clipboard, text.Substring(5).Trim());

            if (text.StartsWith("f ", StringComparison.OrdinalIgnoreCase))
                return new ParsedQuery(QueryMode.FilesOnly, text.Substring(2).Trim());

            if (text.StartsWith("a ", StringComparison.OrdinalIgnoreCase))
                return new ParsedQuery(QueryMode.AppsOnly, text.Substring(2).Trim());

            if (text.StartsWith("s ", StringComparison.OrdinalIgnoreCase))
                return new ParsedQuery(QueryMode.SettingsOnly, text.Substring(2).Trim());

            if (text.StartsWith("w ", StringComparison.OrdinalIgnoreCase))
                return new ParsedQuery(QueryMode.Windows, text.Substring(2).Trim());

            return new ParsedQuery(QueryMode.All, trimmed);
        }
    }
}
