using System;
using System.Collections.Generic;

namespace TaskPlanner.Infrastructure.Logging
{
    public enum LogLevel
    {
        Debug,
        Info,
        Warn,
        Error,
        Fatal,
    }

    /// <summary>A key and a value. Values are rendered invariantly; strings pass through <see cref="Core.Logging.LogRedactor"/>.</summary>
    public readonly struct LogField
    {
        public LogField(string key, object? value)
        {
            Key = key;
            Value = value;
        }

        public string Key { get; }
        public object? Value { get; }

        public static LogField Of(string key, object? value) => new LogField(key, value);
    }

    /// <summary>
    /// Structured log. Callers log IDs, codes and numbers, never titles, meeting details or tokens (SPEC section 12).
    /// </summary>
    public interface ILog
    {
        void Write(LogLevel level, string component, string evt, params LogField[] fields);

        void Exception(LogLevel level, string component, string evt, Exception exception, params LogField[] fields);
    }

    public static class LogExtensions
    {
        public static void Info(this ILog log, string component, string evt, params LogField[] fields) => log.Write(LogLevel.Info, component, evt, fields);

        public static void Warn(this ILog log, string component, string evt, params LogField[] fields) => log.Write(LogLevel.Warn, component, evt, fields);

        public static void Error(this ILog log, string component, string evt, params LogField[] fields) => log.Write(LogLevel.Error, component, evt, fields);
    }

    /// <summary>Values that must never reach a log or export: task titles, notes, account names. Thread-safe.</summary>
    public sealed class SensitiveValues
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _values =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        public void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                _values.TryAdd(value!.Trim(), 0);
            }
        }

        public IReadOnlyCollection<string> Snapshot() => new List<string>(_values.Keys);
    }
}
