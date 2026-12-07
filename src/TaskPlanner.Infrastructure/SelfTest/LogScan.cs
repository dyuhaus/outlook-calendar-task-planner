using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskPlanner.Infrastructure.SelfTest
{
    /// <summary>
    /// The log checks of the checklist (8, 20, 21, B2), done by the app itself instead of PowerShell commands copied by
    /// hand (Gate 3 log review, 2026-12-07: copying broke checks 8 and B2). Reads the app's own log files; reports counts only.
    /// </summary>
    public sealed class LogScan
    {
        private static readonly Regex Stamp = new Regex(@"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z) ", RegexOptions.CultureInvariant);
        private static readonly Regex WriteCall = new Regex(@" graph\.call method=(POST|PATCH|DELETE) ", RegexOptions.CultureInvariant);
        private static readonly Regex WriteCallWithBlock = new Regex(@" graph\.call method=(POST|PATCH|DELETE) endpoint=/me/calendar/events(/\{id\})? .*block=", RegexOptions.CultureInvariant);

        private static readonly Regex Address = new Regex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}", RegexOptions.CultureInvariant);

        private readonly List<(DateTime? Utc, string Text)> _lines;

        private LogScan(List<(DateTime? Utc, string Text)> lines)
        {
            _lines = lines;
        }

        /// <summary>Every log line, each with the time of the entry it belongs to (continuation lines take their entry's time).</summary>
        public static LogScan Load(string logsDirectory)
        {
            var lines = new List<(DateTime? Utc, string Text)>();
            if (Directory.Exists(logsDirectory))
            {
                foreach (var file in Directory.GetFiles(logsDirectory, "taskplanner-*.log").OrderBy(f => f, StringComparer.Ordinal))
                {
                    lines.AddRange(Parse(ReadShared(file)));
                }
            }

            return new LogScan(lines);
        }

        public static LogScan FromText(string text) => new LogScan(Parse(text).ToList());

        public int LineCount => _lines.Count;

        /// <summary>All log text, for the search for titles, addresses and tokens (check 21).</summary>
        public string AllText => string.Join("\n", _lines.Select(l => l.Text));

        public IEnumerable<string> Since(DateTime utc) => _lines.Where(l => l.Utc != null && l.Utc >= utc).Select(l => l.Text);

        /// <summary>Check 8: the write test's writes since <paramref name="utc"/>: method of each POST/PATCH/DELETE with block=write-test-.</summary>
        public IReadOnlyList<string> WriteTestCalls(DateTime utc) =>
            Since(utc).Where(t => WriteCall.IsMatch(t) && t.Contains(" block=write-test-")).Select(t => WriteCall.Match(t).Groups[1].Value).ToList();

        /// <summary>Check 20: every write in the logs, and those to /me/calendar/events with a block= field. Equal and above 0 passes.</summary>
        public (int Writes, int WithBlock) WriteCalls() => (_lines.Count(l => WriteCall.IsMatch(l.Text)), _lines.Count(l => WriteCallWithBlock.IsMatch(l.Text)));

        /// <summary>
        /// Check 21: how many times any of the values appears in the logs as a whole word or phrase (case-insensitive). Only
        /// distinctive values are searched: several words, or 8 characters or more, so a meeting called "Sync" does not match
        /// the log's own "sync.match". The values are never written.
        /// </summary>
        public int Occurrences(IEnumerable<string> values)
        {
            var text = AllText;
            var n = 0;
            foreach (var v in Searchable(values))
            {
                n += Regex.Matches(text, "(?<![A-Za-z0-9])" + Regex.Escape(v) + "(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Count;
            }

            return n;
        }

        /// <summary>The values <see cref="Occurrences"/> searches for.</summary>
        public static IReadOnlyList<string> Searchable(IEnumerable<string> values) =>
            (values ?? Array.Empty<string>()).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())
                .Where(v => v.Length >= 8 || (v.Contains(" ") && v.Length >= 5)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public int Count(string literal) => _lines.Sum(l => CountIn(l.Text, literal));

        /// <summary>Check 21: text shaped like an e-mail address (name@domain.tld). A bare '@' is not counted: occurrence IDs of repeating tasks are "series@yyyyMMdd" (v1.0.2).</summary>
        public int Addresses() => _lines.Sum(l => Address.Matches(l.Text).Count);

        /// <summary>Lines since <paramref name="utc"/> holding the event name (e.g. "sync.match").</summary>
        public IReadOnlyList<string> Events(DateTime utc, string evt) => Since(utc).Where(t => t.Contains(" " + evt + " ") || t.EndsWith(" " + evt, StringComparison.Ordinal)).ToList();

        private static int CountIn(string text, string literal)
        {
            var n = 0;
            var at = 0;
            while ((at = text.IndexOf(literal, at, StringComparison.Ordinal)) >= 0)
            {
                n++;
                at += literal.Length;
            }

            return n;
        }

        private static IEnumerable<(DateTime? Utc, string Text)> Parse(string text)
        {
            DateTime? current = null;
            foreach (var line in text.Split('\n'))
            {
                var t = line.TrimEnd('\r');
                if (t.Length == 0)
                {
                    continue;
                }

                var m = Stamp.Match(t);
                if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
                {
                    current = utc;
                }

                yield return (current, t);
            }
        }

        private static string ReadShared(string file)
        {
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }
    }
}
