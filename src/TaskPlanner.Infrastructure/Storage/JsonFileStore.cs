using System;
using System.IO;
using System.Text.Json;

namespace TaskPlanner.Infrastructure.Storage
{
    public sealed class NewerDataFormatException : Exception
    {
        public NewerDataFormatException(string message)
            : base(message)
        {
        }
    }

    public sealed class DataFileCorruptException : Exception
    {
        public DataFileCorruptException(string message, Exception? inner)
            : base(message, inner)
        {
        }
    }

    /// <summary>
    /// Reads and writes the app's JSON files. Saves are atomic (write a temp file, then replace), and a file written by a
    /// newer version is refused rather than risk damaging it (SPEC section 14). A refused file is never modified.
    /// </summary>
    public static class JsonFileStore
    {
        public const int CurrentFormatVersion = 1;

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        };

        public static T? Load<T>(string path)
            where T : class, IVersionedData
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path);
            int version;
            try
            {
                using (var doc = JsonDocument.Parse(text))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object
                        || !doc.RootElement.TryGetProperty("formatVersion", out var v)
                        || !v.TryGetInt32(out version))
                    {
                        throw new DataFileCorruptException(Path.GetFileName(path) + " has no formatVersion.", null);
                    }
                }
            }
            catch (JsonException ex)
            {
                throw new DataFileCorruptException(Path.GetFileName(path) + " is not valid JSON.", ex);
            }

            if (version > CurrentFormatVersion)
            {
                throw new NewerDataFormatException(Path.GetFileName(path) + " was written by a newer version of Task Planner (format " + version + "). This version reads format " + CurrentFormatVersion + " and will not open it.");
            }

            if (version < 1)
            {
                throw new DataFileCorruptException(Path.GetFileName(path) + " has an invalid formatVersion.", null);
            }

            try
            {
                return JsonSerializer.Deserialize<T>(text, Options) ?? throw new DataFileCorruptException(Path.GetFileName(path) + " is empty.", null);
            }
            catch (JsonException ex)
            {
                throw new DataFileCorruptException(Path.GetFileName(path) + " could not be read.", ex);
            }
        }

        public static void Save<T>(string path, T value)
            where T : class, IVersionedData
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            value.FormatVersion = CurrentFormatVersion;
            var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(directory);
            var temp = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Options);
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(path))
                {
                    File.Replace(temp, path, null);
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (IOException)
                    {
                    }
                }
            }
        }
    }
}
