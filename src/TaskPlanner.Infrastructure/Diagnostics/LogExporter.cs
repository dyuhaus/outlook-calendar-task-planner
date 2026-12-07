using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using TaskPlanner.Core.Logging;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Infrastructure.Diagnostics
{
    public sealed class ExportEntry
    {
        public ExportEntry(string name, string text)
        {
            Name = name;
            Text = text;
        }

        public string Name { get; }
        public string Text { get; }
    }

    public sealed class LogExport
    {
        public LogExport(IReadOnlyList<ExportEntry> entries)
        {
            Entries = entries;
        }

        /// <summary>Exactly what the ZIP will contain, for the preview shown before saving.</summary>
        public IReadOnlyList<ExportEntry> Entries { get; }

        public byte[] ToZip()
        {
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    foreach (var e in Entries)
                    {
                        var entry = zip.CreateEntry(e.Name, CompressionLevel.Optimal);
                        using (var stream = entry.Open())
                        {
                            var bytes = new UTF8Encoding(false).GetBytes(e.Text);
                            stream.Write(bytes, 0, bytes.Length);
                        }
                    }
                }

                return ms.ToArray();
            }
        }
    }

    /// <summary>"Export logs" (SPEC section 12): recent logs, app version, settings with identifiers masked. Every text is redacted again.</summary>
    public static class LogExporter
    {
        public static LogExport Build(AppPaths paths, AppSettings? settings, IReadOnlyList<KeyValuePair<string, string>> diagnostics, SensitiveValues sensitive, DateTime nowUtc)
        {
            var secrets = sensitive.Snapshot();
            var entries = new List<ExportEntry>();

            var about = new StringBuilder();
            about.Append("Task Planner diagnostics\n");
            about.Append("Exported (UTC): ").Append(nowUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append('\n');
            foreach (var kv in diagnostics)
            {
                about.Append(kv.Key).Append(": ").Append(kv.Value).Append('\n');
            }

            entries.Add(new ExportEntry("about.txt", LogRedactor.Redact(about.ToString(), secrets)));
            entries.Add(new ExportEntry("settings.json", LogRedactor.Redact(MaskedSettings(settings), secrets)));

            if (Directory.Exists(paths.LogsDirectory))
            {
                var oldest = nowUtc.Date - FileLog.Retention;
                foreach (var file in Directory.GetFiles(paths.LogsDirectory, "taskplanner-*.log").OrderBy(f => f, StringComparer.Ordinal))
                {
                    var stamp = Path.GetFileNameWithoutExtension(file).Substring("taskplanner-".Length);
                    if (!DateTime.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date < oldest)
                    {
                        continue;
                    }

                    entries.Add(new ExportEntry("logs/" + Path.GetFileName(file), LogRedactor.Redact(ReadShared(file), secrets)));
                }
            }

            return new LogExport(entries);
        }

        /// <summary>"****e1f2" style mask that keeps only the last 4 characters.</summary>
        public static string MaskIdentifier(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "(not set)";
            }

            return value!.Length <= 4 ? "****" : "****" + value.Substring(value.Length - 4);
        }

        private static void WriteNumberOrNull(Utf8JsonWriter w, string name, double? value)
        {
            if (value == null || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
            {
                w.WriteNull(name);
            }
            else
            {
                w.WriteNumber(name, value.Value);
            }
        }

        private static string MaskedSettings(AppSettings? s)
        {
            if (s == null)
            {
                return "(no settings file)\n";
            }

            using (var ms = new MemoryStream())
            {
                using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    w.WriteStartObject();
                    w.WriteNumber("formatVersion", s.FormatVersion);
                    w.WriteString("tenantId", MaskIdentifier(s.TenantId));
                    w.WriteString("clientId", MaskIdentifier(s.ClientId));
                    w.WriteString("timeZoneId", s.TimeZoneId);
                    w.WriteBoolean("startAtSignIn", s.StartAtSignIn);
                    w.WriteString("theme", s.Theme);
                    if (s.Binding == null)
                    {
                        w.WriteNull("binding");
                    }
                    else
                    {
                        w.WriteStartObject("binding");
                        w.WriteString("tenantId", MaskIdentifier(s.Binding.TenantId));
                        w.WriteString("userObjectId", MaskIdentifier(s.Binding.UserObjectId));
                        w.WriteString("calendarId", MaskIdentifier(s.Binding.CalendarId));
                        w.WriteString("boundAtUtc", s.Binding.BoundAtUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                        w.WriteEndObject();
                    }

                    // Planning rules and booking state hold no personal data (Gate 2 log review: they were missing).
                    var r = s.Rules ?? new Core.Planning.PlanningRules();
                    w.WriteStartObject("rules");
                    w.WriteStartArray("workDays");
                    foreach (var d in r.WorkDays ?? new System.Collections.Generic.List<DayOfWeek>())
                    {
                        w.WriteStringValue(d.ToString());
                    }

                    w.WriteEndArray();
                    w.WriteNumber("dayStartMinutes", r.DayStartMinutes);
                    w.WriteNumber("dayEndMinutes", r.DayEndMinutes);
                    w.WriteNumber("minBlockMinutes", r.MinBlockMinutes);
                    w.WriteNumber("maxBlockMinutes", r.MaxBlockMinutes);
                    w.WriteNumber("gapMinutes", r.GapMinutes);
                    w.WriteNumber("meetingBufferMinutes", r.MeetingBufferMinutes);
                    w.WriteNumber("keepFreePercent", r.KeepFreePercent);
                    w.WriteNumber("protectMinutes", r.ProtectMinutes);
                    w.WriteEndObject();
                    w.WriteBoolean("bookingEnabled", s.BookingEnabled);
                    w.WriteBoolean("paused", s.Paused);
                    var t = s.WriteTest ?? new Sync.WriteTestState();
                    w.WriteStartObject("writeTest");
                    w.WriteString("step", t.Step.ToString());
                    w.WriteString("eventId", MaskIdentifier(t.EventId));
                    if (t.PassedUtc == null)
                    {
                        w.WriteNull("passedUtc");
                    }
                    else
                    {
                        w.WriteString("passedUtc", t.PassedUtc.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                    }

                    w.WriteEndObject();

                    // The kept window size and place (Gate 3 log review, 2026-12-07): no personal data.
                    w.WriteStartObject("window");
                    WriteNumberOrNull(w, "width", s.WindowWidth);
                    WriteNumberOrNull(w, "height", s.WindowHeight);
                    WriteNumberOrNull(w, "left", s.WindowLeft);
                    WriteNumberOrNull(w, "top", s.WindowTop);
                    w.WriteBoolean("maximized", s.WindowMaximized);
                    w.WriteEndObject();

                    w.WriteEndObject();
                }

                return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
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
