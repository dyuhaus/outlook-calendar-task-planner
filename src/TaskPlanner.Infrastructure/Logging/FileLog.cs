using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using TaskPlanner.Core.Logging;

namespace TaskPlanner.Infrastructure.Logging
{
    /// <summary>
    /// Daily log files under the logs folder, kept 14 days (SPEC section 12). One line per entry:
    /// UTC time, level, component, app version, event, then key=value fields.
    /// Each write opens, appends and closes the file, so nothing stays locked and a crash loses nothing.
    /// Every string value, the event name and the finished line pass through <see cref="LogRedactor"/>.
    /// </summary>
    public sealed class FileLog : ILog
    {
        public static readonly TimeSpan Retention = TimeSpan.FromDays(14);

        private const int MaxValueLength = 500;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        private readonly object _gate = new object();
        private readonly string _version;
        private readonly SensitiveValues _sensitive;
        private readonly Func<DateTime> _utcNow;

        public FileLog(string logsDirectory, string appVersion, SensitiveValues sensitive, Func<DateTime> utcNow)
        {
            LogsDirectory = logsDirectory ?? throw new ArgumentNullException(nameof(logsDirectory));
            _version = appVersion ?? "0.0.0";
            _sensitive = sensitive ?? throw new ArgumentNullException(nameof(sensitive));
            _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
        }

        public string LogsDirectory { get; }

        public static string FileNameFor(DateTime utc) => "taskplanner-" + utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log";

        public void Write(LogLevel level, string component, string evt, params LogField[] fields)
        {
            var now = _utcNow();
            Append(now, Header(now, level, component, evt) + RenderFields(fields));
        }

        public void Exception(LogLevel level, string component, string evt, Exception exception, params LogField[] fields)
        {
            var now = _utcNow();
            var sb = new StringBuilder(Header(now, level, component, evt));
            sb.Append(RenderFields(fields));
            if (exception != null)
            {
                sb.Append(" type=").Append(Clean(exception.GetType().FullName ?? "?"));
                sb.Append(" hresult=0x").Append(exception.HResult.ToString("X8", CultureInfo.InvariantCulture));
                var depth = 0;
                for (var e = exception; e != null && depth < 6; e = e.InnerException, depth++)
                {
                    sb.Append('\n').Append(depth == 0 ? "    " : "    ---> ").Append(e.GetType().FullName).Append(": ").Append(Clean(Redact(e.Message)));
                    if (!string.IsNullOrEmpty(e.StackTrace))
                    {
                        foreach (var line in e.StackTrace!.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            sb.Append('\n').Append("    ").Append(Clean(Redact(line.TrimEnd())));
                        }
                    }
                }
            }

            Append(now, sb.ToString());
        }

        /// <summary>Deletes this app's log files older than <see cref="Retention"/>. Returns how many were deleted.</summary>
        public int PurgeOld()
        {
            if (!Directory.Exists(LogsDirectory))
            {
                return 0;
            }

            var threshold = _utcNow().Date - Retention;
            var deleted = 0;
            foreach (var file in Directory.GetFiles(LogsDirectory, "taskplanner-*.log"))
            {
                var name = Path.GetFileNameWithoutExtension(file).Substring("taskplanner-".Length);
                if (DateTime.TryParseExact(name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date < threshold)
                {
                    try
                    {
                        File.Delete(file);
                        deleted++;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }

            return deleted;
        }

        private static string LevelText(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Debug:
                    return "DEBUG";
                case LogLevel.Info:
                    return "INFO ";
                case LogLevel.Warn:
                    return "WARN ";
                case LogLevel.Error:
                    return "ERROR";
                default:
                    return "FATAL";
            }
        }

        private string Header(DateTime now, LogLevel level, string component, string evt) =>
            now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + " " + LevelText(level) + " " + Word(component) + " v" + Word(_version) + " " + Word(evt);

        private string RenderFields(LogField[]? fields)
        {
            if (fields == null || fields.Length == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            foreach (var f in fields)
            {
                sb.Append(' ').Append(Word(f.Key)).Append('=').Append(Render(f.Value));
            }

            return sb.ToString();
        }

        private string Render(object? value)
        {
            switch (value)
            {
                case null:
                    return "-";
                case string s:
                    return Quote(Clean(Redact(s)));
                case bool b:
                    return b ? "true" : "false";
                case TimeSpan ts:
                    return ((long)ts.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
                case DateTime dt:
                    return (dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                case DateTimeOffset dto:
                    return dto.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                case Enum e:
                    return e.ToString();
                case IFormattable f:
                    return Quote(Clean(Redact(f.ToString(null, CultureInfo.InvariantCulture))));
                default:
                    return Quote(Clean(Redact(value.ToString())));
            }
        }

        private string Redact(string? s) => LogRedactor.Redact(s, _sensitive.Snapshot());

        /// <summary>Event names, components and keys: one word, no spaces or line breaks.</summary>
        private string Word(string? s)
        {
            var cleaned = Clean(Redact(s));
            var sb = new StringBuilder(cleaned.Length);
            foreach (var c in cleaned)
            {
                sb.Append(char.IsWhiteSpace(c) || c == '=' || c == '"' ? '_' : c);
            }

            return sb.Length == 0 ? "-" : sb.ToString();
        }

        /// <summary>No control characters, so a value can never start a new (forged) line.</summary>
        private static string Clean(string? s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(Math.Min(s!.Length, MaxValueLength + 1));
            foreach (var c in s)
            {
                if (sb.Length >= MaxValueLength)
                {
                    sb.Append('…');
                    break;
                }

                sb.Append(char.IsControl(c) ? ' ' : c);
            }

            return sb.ToString();
        }

        private static string Quote(string s)
        {
            if (s.Length == 0)
            {
                return "\"\"";
            }

            return s.IndexOf(' ') >= 0 || s.IndexOf('"') >= 0 || s.IndexOf('=') >= 0 ? "\"" + s.Replace('"', '\'') + "\"" : s;
        }

        private void Append(DateTime now, string text)
        {
            var line = LogRedactor.Redact(text, _sensitive.Snapshot()) + "\n";
            var path = Path.Combine(LogsDirectory, FileNameFor(now));
            var bytes = Utf8.GetBytes(line);
            lock (_gate)
            {
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    try
                    {
                        Directory.CreateDirectory(LogsDirectory);
                        using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                        {
                            fs.Write(bytes, 0, bytes.Length);
                        }

                        return;
                    }
                    catch (IOException)
                    {
                        Thread.Sleep(20);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return; // Logging must never stop the app.
                    }
                }
            }
        }
    }
}
