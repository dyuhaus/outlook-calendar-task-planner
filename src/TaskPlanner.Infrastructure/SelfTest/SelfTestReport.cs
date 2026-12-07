using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TaskPlanner.Core.Logging;

namespace TaskPlanner.Infrastructure.SelfTest
{
    /// <summary>Outcome of one checklist check in the automated test run (SPEC section 16, "Checks on the work PC").</summary>
    public enum CheckResult
    {
        Passed,
        Failed,

        /// <summary>Could not run because an earlier step failed or a precondition was missing.</summary>
        Blocked,

        /// <summary>Needs the owner's eyes or hands (for example a change made in Outlook): listed, never marked Passed here.</summary>
        Manual,

        /// <summary>Informational: no pass or fail (the read diagnostic).</summary>
        Info,
    }

    public sealed class CheckEntry
    {
        public CheckEntry(string id, string section, string name, CheckResult result, string detail)
        {
            Id = id;
            Section = section;
            Name = name;
            Result = result;
            Detail = detail;
        }

        /// <summary>The checklist number (e.g. "9", "B1", "D3").</summary>
        public string Id { get; }
        public string Section { get; }
        public string Name { get; }
        public CheckResult Result { get; }

        /// <summary>Counts, rule codes and plain words only: never a title, an address or an ID.</summary>
        public string Detail { get; }
    }

    /// <summary>
    /// The results of one automated test run (owner's standard of 2026-12-07: no manual steps). Holds counts and rule codes
    /// only. Everything written passes <see cref="SelfTestScrubber"/> first.
    /// </summary>
    public sealed class SelfTestReport
    {
        private readonly List<CheckEntry> _checks = new List<CheckEntry>();

        public SelfTestReport(string appVersion, DateTime startedUtc)
        {
            AppVersion = appVersion;
            StartedUtc = startedUtc;
        }

        public string AppVersion { get; }
        public DateTime StartedUtc { get; }
        public DateTime? FinishedUtc { get; set; }

        /// <summary>Plain-language notes on the run (state restored, what was left as found).</summary>
        public List<string> Notes { get; } = new List<string>();

        public IReadOnlyList<CheckEntry> Checks => _checks;

        public CheckEntry Add(string id, string section, string name, CheckResult result, string detail)
        {
            var entry = new CheckEntry(id, section, name, result, detail ?? string.Empty);
            _checks.Add(entry);
            return entry;
        }

        public CheckEntry Pass(string id, string section, string name, bool passed, string detail) =>
            Add(id, section, name, passed ? CheckResult.Passed : CheckResult.Failed, detail);

        public int Count(CheckResult r) => _checks.Count(c => c.Result == r);

        /// <summary>Overall: Failed if any check failed; Incomplete if any was blocked; otherwise Passed.</summary>
        public string Overall => Count(CheckResult.Failed) > 0 ? "FAILED" : Count(CheckResult.Blocked) > 0 ? "INCOMPLETE" : "PASSED";

        /// <summary>The report as text, scrubbed of every sensitive value and identifier.</summary>
        public string ToText(SelfTestScrubber scrubber)
        {
            var sb = new StringBuilder();
            sb.Append("Task Planner automated test run\n");
            sb.Append("App version: ").Append(AppVersion).Append('\n');
            sb.Append("Started (UTC): ").Append(Stamp(StartedUtc)).Append('\n');
            sb.Append("Finished (UTC): ").Append(FinishedUtc == null ? "-" : Stamp(FinishedUtc.Value)).Append('\n');
            sb.Append("Overall: ").Append(Overall).Append('\n');
            sb.Append("Counts: ").Append(Count(CheckResult.Passed)).Append(" passed, ").Append(Count(CheckResult.Failed)).Append(" failed, ")
                .Append(Count(CheckResult.Blocked)).Append(" blocked, ").Append(Count(CheckResult.Manual)).Append(" manual, ")
                .Append(Count(CheckResult.Info)).Append(" info\n\n");
            string? section = null;
            foreach (var c in _checks)
            {
                if (c.Section != section)
                {
                    section = c.Section;
                    sb.Append("== ").Append(section).Append('\n');
                }

                sb.Append(Pad(c.Result.ToString().ToUpperInvariant(), 8)).Append(' ').Append(Pad(c.Id, 4)).Append(' ').Append(c.Name);
                if (c.Detail.Length > 0)
                {
                    sb.Append("\n              ").Append(c.Detail);
                }

                sb.Append('\n');
            }

            if (Notes.Count > 0)
            {
                sb.Append("\n== Notes\n");
                foreach (var n in Notes)
                {
                    sb.Append("- ").Append(n).Append('\n');
                }
            }

            return scrubber.Scrub(sb.ToString());
        }

        /// <summary>One tab-separated line per check, for pasting into the checklist workbook.</summary>
        public string ToTsv(SelfTestScrubber scrubber)
        {
            var sb = new StringBuilder("Section\t#\tCheck\tResult\tDetail\n");
            foreach (var c in _checks)
            {
                sb.Append(Tsv(c.Section)).Append('\t').Append(Tsv(c.Id)).Append('\t').Append(Tsv(c.Name)).Append('\t').Append(c.Result).Append('\t').Append(Tsv(c.Detail)).Append('\n');
            }

            return scrubber.Scrub(sb.ToString());
        }

        private static string Tsv(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

        private static string Pad(string s, int n) => s.Length >= n ? s : s + new string(' ', n - s.Length);

        private static string Stamp(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Makes text safe to send outside the work PC: removes every registered sensitive value (task titles and notes,
    /// meeting titles, account names), tokens and addresses (<see cref="LogRedactor"/>), then replaces identifiers
    /// (GUIDs, Graph event and request IDs, block IDs) with short stable pseudonyms, so lines can still be followed.
    /// </summary>
    public sealed class SelfTestScrubber
    {
        private static readonly Regex Guid = new Regex(@"\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b", RegexOptions.CultureInvariant);

        /// <summary>Long ID-like tokens (Graph event IDs are base64 of 100+ characters; block IDs are 32 hex).</summary>
        private static readonly Regex LongId = new Regex(@"(?<![A-Za-z0-9])[A-Za-z0-9+/_\-]{20,}={0,2}(?![A-Za-z0-9])", RegexOptions.CultureInvariant);

        private readonly IReadOnlyCollection<string> _sensitive;
        private readonly byte[] _salt;

        public SelfTestScrubber(IEnumerable<string> sensitive, byte[]? salt = null)
        {
            _sensitive = (sensitive ?? Array.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            _salt = salt ?? RandomSalt();
        }

        public string Scrub(string text)
        {
            var redacted = LogRedactor.Redact(text, _sensitive);
            redacted = Guid.Replace(redacted, m => Alias(m.Value));
            return LongId.Replace(redacted, m => KeepWord(m.Value) ? m.Value : Alias(m.Value));
        }

        /// <summary>Known words in logs that are long but carry no identity (event and field names, paths).</summary>
        private static bool KeepWord(string s) =>
            s.IndexOf('-') > 0 && s.All(c => char.IsLower(c) || c == '-' || char.IsDigit(c)) && s.Split('-').All(p => p.Length < 16);

        private string Alias(string value)
        {
            using (var h = new HMACSHA256(_salt))
            {
                var hash = h.ComputeHash(Encoding.UTF8.GetBytes(value));
                return "#" + BitConverter.ToString(hash, 0, 3).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static byte[] RandomSalt()
        {
            var salt = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(salt);
            }

            return salt;
        }
    }
}
