using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace wSpot.Services
{
    public enum WindowsSearchStatus
    {
        Available,
        Unavailable,
        Failed
    }

    public sealed record WindowsSearchResult(
        WindowsSearchStatus Status,
        IReadOnlyList<string> FilePaths,
        IReadOnlyList<string> FolderPaths,
        string Message,
        string TimingNote = "")
    {
        public static WindowsSearchResult Failure(WindowsSearchStatus status, string message) =>
            new WindowsSearchResult(status, Array.Empty<string>(), Array.Empty<string>(), message);
    }

    /// <summary>
    /// Tier 2 file/folder search backed by Windows Search Index (SYSTEMINDEX) via built-in
    /// ADODB COM (Search.CollatorDSO). Requires zero extra NuGet packages and works out of
    /// the box on Windows 10/11 when the WSearch service is running.
    /// </summary>
    public class WindowsSearchClient
    {
        private const string ConnectionString = "Provider=Search.CollatorDSO;Extended Properties='Application=Windows';";
        private const int MaxTerms = 8;
        private const int MaxTermLength = 64;
        private const int CommandTimeoutSeconds = 3;

        private int _warmupStarted;

        /// <summary>
        /// Triggers a lightweight one-time probe in the background so Windows Search's
        /// query cache is warm before the user's first keystroke.
        /// </summary>
        public virtual void WarmUp()
        {
            if (Interlocked.CompareExchange(ref _warmupStarted, 1, 0) != 0)
                return;

            _ = Task.Run(() =>
            {
                try
                {
                    ExecuteQuery("SELECT TOP 1 System.ItemPathDisplay FROM SystemIndex WHERE SCOPE='file:'", 1, CancellationToken.None);
                }
                catch
                {
                    // Warm-up is best-effort; SearchAsync handles unavailability cleanly.
                }
            });
        }

        public virtual Task<WindowsSearchResult> SearchAsync(string query, int maxResults, CancellationToken cancellationToken)
        {
            List<string> terms = BuildTerms(query);
            if (terms.Count == 0)
                return Task.FromResult(new WindowsSearchResult(WindowsSearchStatus.Available, Array.Empty<string>(), Array.Empty<string>(), string.Empty));

            int clampedMax = Math.Clamp(maxResults, 1, 200);

            return Task.Run(() => RunSearch(terms, clampedMax, cancellationToken), cancellationToken);
        }

        private WindowsSearchResult RunSearch(List<string> terms, int maxResults, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var swFolder = Stopwatch.StartNew();
                string folderSql = BuildSql(terms, foldersOnly: true, maxResults, forceLike: false);
                List<string> folders = ExecuteQuery(folderSql, maxResults, cancellationToken);
                swFolder.Stop();

                cancellationToken.ThrowIfCancellationRequested();

                var swFile = Stopwatch.StartNew();
                string fileSql = BuildSql(terms, foldersOnly: false, maxResults, forceLike: false);
                List<string> files = ExecuteQuery(fileSql, maxResults, cancellationToken);
                swFile.Stop();

                // CONTAINS is a fast word-prefix index hit (~25–65 ms). Only fall back to
                // LIKE '%term%' when CONTAINS returns nothing (e.g., mid-word query like "load" -> "Downloads").
                if (folders.Count == 0 && files.Count == 0 && terms.All(IsSimpleWordTerm))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var swLikeFolder = Stopwatch.StartNew();
                    folders = ExecuteQuery(BuildSql(terms, foldersOnly: true, maxResults, forceLike: true), maxResults, cancellationToken);
                    swLikeFolder.Stop();

                    cancellationToken.ThrowIfCancellationRequested();

                    var swLikeFile = Stopwatch.StartNew();
                    files = ExecuteQuery(BuildSql(terms, foldersOnly: false, maxResults, forceLike: true), maxResults, cancellationToken);
                    swLikeFile.Stop();

                    string likeNote = $"d{swFolder.ElapsedMilliseconds + swLikeFolder.ElapsedMilliseconds}-f{swFile.ElapsedMilliseconds + swLikeFile.ElapsedMilliseconds}+like";
                    return new WindowsSearchResult(WindowsSearchStatus.Available, files, folders, string.Empty, likeNote);
                }

                string timingNote = $"d{swFolder.ElapsedMilliseconds}-f{swFile.ElapsedMilliseconds}";
                return new WindowsSearchResult(WindowsSearchStatus.Available, files, folders, string.Empty, timingNote);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (COMException ex)
            {
                return WindowsSearchResult.Failure(WindowsSearchStatus.Unavailable, "Windows Search unavailable: " + ex.Message);
            }
            catch (Exception ex)
            {
                return WindowsSearchResult.Failure(WindowsSearchStatus.Failed, "Windows Search failed: " + ex.Message);
            }
        }

        private static List<string> ExecuteQuery(string sql, int maxResults, CancellationToken cancellationToken)
        {
            Type? connType = Type.GetTypeFromProgID("ADODB.Connection");
            Type? rsType = Type.GetTypeFromProgID("ADODB.Recordset");
            if (connType is null || rsType is null)
                throw new COMException("ADODB is not available on this system.");

            dynamic? connection = null;
            dynamic? recordset = null;
            var results = new List<string>();

            try
            {
                connection = Activator.CreateInstance(connType);
                if (connection is null)
                    throw new COMException("Could not create ADODB.Connection.");

                connection.CommandTimeout = CommandTimeoutSeconds;
                connection.Open(ConnectionString);

                cancellationToken.ThrowIfCancellationRequested();

                recordset = Activator.CreateInstance(rsType);
                if (recordset is null)
                    throw new COMException("Could not create ADODB.Recordset.");

                recordset.Open(sql, connection);

                while (!(bool)recordset.EOF && results.Count < maxResults)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    object? rawValue = recordset.Fields.Item("System.ItemPathDisplay").Value;
                    string? path = rawValue as string;
                    if (!string.IsNullOrWhiteSpace(path) && IsLocalFileSystemPath(path))
                        results.Add(path);

                    recordset.MoveNext();
                }

                return results;
            }
            finally
            {
                if (recordset is not null)
                {
                    try { recordset.Close(); } catch { }
                    try { Marshal.FinalReleaseComObject(recordset); } catch { }
                }

                if (connection is not null)
                {
                    try { connection.Close(); } catch { }
                    try { Marshal.FinalReleaseComObject(connection); } catch { }
                }
            }
        }

        /// <summary>Splits a user query into safe, bounded terms.</summary>
        public static List<string> BuildTerms(string? query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return new List<string>();

            var terms = new List<string>(MaxTerms);
            foreach (string raw in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0) continue;
                if (trimmed.Length > MaxTermLength)
                    trimmed = trimmed.Substring(0, MaxTermLength);

                terms.Add(trimmed);
                if (terms.Count >= MaxTerms) break;
            }

            return terms;
        }

        /// <summary>
        /// Builds a Windows Search SQL query scoped strictly to filesystem items.
        /// Simple alphanumeric terms use fast CONTAINS prefix matching; extensions or
        /// punctuated terms use escaped LIKE substring matching.
        /// </summary>
        public static string BuildSql(IReadOnlyList<string> terms, bool foldersOnly, int maxResults, bool forceLike = false)
        {
            int limit = Math.Clamp(maxResults, 1, 200);
            var where = new List<string>
            {
                "SCOPE='file:'",
                foldersOnly ? "System.ItemType = 'Directory'" : "System.ItemType <> 'Directory'"
            };

            var containsParts = new List<string>();
            var likeParts = new List<string>();

            foreach (string term in terms)
            {
                if (!forceLike && IsSimpleWordTerm(term))
                    containsParts.Add($"\"{term}*\"");
                else
                    likeParts.Add($"System.FileName LIKE '%{EscapeLikePattern(term)}%'");
            }

            if (containsParts.Count > 0)
            {
                string combined = string.Join(" AND ", containsParts);
                where.Add($"CONTAINS(System.FileName, '{EscapeSqlLiteral(combined)}')");
            }

            where.AddRange(likeParts);

            return $"SELECT TOP {limit} System.ItemPathDisplay FROM SystemIndex WHERE {string.Join(" AND ", where)} ORDER BY System.DateModified DESC";
        }

        /// <summary>True for plain ASCII word tokens that map safely to CONTAINS('"token*"').</summary>
        public static bool IsSimpleWordTerm(string term)
        {
            if (string.IsNullOrEmpty(term)) return false;

            foreach (char ch in term)
            {
                bool isAsciiAlphaNum = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9');
                if (!isAsciiAlphaNum) return false;
            }

            return true;
        }

        /// <summary>Filters out non-filesystem URIs (e.g., Outlook mapi16:, OneNote, IE history).</summary>
        public static bool IsLocalFileSystemPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
                return true;
            return path.StartsWith(@"\\", StringComparison.Ordinal);
        }

        private static string EscapeSqlLiteral(string value) =>
            value.Replace("'", "''", StringComparison.Ordinal);

        private static string EscapeLikePattern(string value)
        {
            var sb = new StringBuilder(value.Length + 4);
            foreach (char ch in value)
            {
                switch (ch)
                {
                    case '\'': sb.Append("''"); break;
                    case '[': sb.Append("[[]"); break;
                    case '%': sb.Append("[%]"); break;
                    case '_': sb.Append("[_]"); break;
                    default: sb.Append(ch); break;
                }
            }

            return sb.ToString();
        }
    }
}
