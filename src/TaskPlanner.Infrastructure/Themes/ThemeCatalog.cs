using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TaskPlanner.Infrastructure.Themes
{
    /// <summary>Theme colours from design/themes.json, keyed by WPF resource key (TP.*).</summary>
    public sealed class ThemeCatalog
    {
        private static readonly Regex Colour = new Regex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant);

        private ThemeCatalog(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> themes, ISet<string> dark)
        {
            Themes = themes;
            DarkThemes = dark;
        }

        /// <summary>Themes whose colorScheme is "dark" (window frame and scroll bars follow).</summary>
        public ISet<string> DarkThemes { get; }

        /// <summary>
        /// The one global theme setting (SPEC section 9, Settings › Appearance): "matchWindows" (default), or a theme name.
        /// A Windows contrast theme always wins. Returns the theme to apply ("contrast" for system colours), its label and
        /// whether it is dark.
        /// </summary>
        public (string Key, string Label, bool Dark) Resolve(string? preference, bool windowsUsesLightApps, bool highContrast)
        {
            if (highContrast)
            {
                return ("contrast", "Windows contrast theme", false);
            }

            if (!string.IsNullOrEmpty(preference) && preference != MatchWindows && Themes.ContainsKey(preference!))
            {
                return (preference!, Title(preference!), DarkThemes.Contains(preference!));
            }

            var key = windowsUsesLightApps ? "light" : "dark";
            return (key, "Match Windows (" + Title(key) + ")", DarkThemes.Contains(key));
        }

        public const string MatchWindows = "matchWindows";

        /// <summary>Choices for Settings › Appearance, in the mockup's order.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> Choices = new[]
        {
            new KeyValuePair<string, string>(MatchWindows, "Match Windows"),
            new KeyValuePair<string, string>("light", "Light"),
            new KeyValuePair<string, string>("dark", "Dark"),
            new KeyValuePair<string, string>("midnight", "Midnight"),
            new KeyValuePair<string, string>("warm", "Warm"),
        };

        private static string Title(string key) => key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key.Substring(1);

        /// <summary>Theme name (light, dark, midnight, warm) to WPF key to "#RRGGBB".</summary>
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Themes { get; }

        public static ThemeCatalog Parse(string json)
        {
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    var tokens = new List<KeyValuePair<string, string>>();
                    foreach (var token in Require(root, "tokens").EnumerateObject())
                    {
                        var key = token.Value.ValueKind == JsonValueKind.Object && token.Value.TryGetProperty("wpfKey", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                        if (string.IsNullOrEmpty(key) || !key!.StartsWith("TP.", StringComparison.Ordinal))
                        {
                            throw new FormatException("Token " + token.Name + " has no TP.* wpfKey.");
                        }

                        tokens.Add(new KeyValuePair<string, string>(token.Name, key));
                    }

                    var themes = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
                    var dark = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var theme in Require(root, "themes").EnumerateObject())
                    {
                        var colours = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var token in tokens)
                        {
                            if (!theme.Value.TryGetProperty(token.Key, out var value) || value.ValueKind != JsonValueKind.String || !Colour.IsMatch(value.GetString()!))
                            {
                                throw new FormatException("Theme " + theme.Name + " has no valid colour for " + token.Key + ".");
                            }

                            colours[token.Value] = value.GetString()!.ToUpperInvariant();
                        }

                        themes[theme.Name] = colours;
                        if (theme.Value.TryGetProperty("colorScheme", out var scheme) && scheme.ValueKind == JsonValueKind.String && scheme.GetString() == "dark")
                        {
                            dark.Add(theme.Name);
                        }
                    }

                    return new ThemeCatalog(themes, dark);
                }
            }
            catch (JsonException ex)
            {
                throw new FormatException("themes.json is not valid JSON.", ex);
            }
        }

        private static JsonElement Require(JsonElement root, string name)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("themes.json has no \"" + name + "\" object.");
            }

            return value;
        }
    }
}
