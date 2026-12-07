using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using TaskPlanner.Infrastructure.Themes;

namespace TaskPlanner.App.Ui
{
    /// <summary>
    /// One global theme for every window (SPEC section 9, CLAUDE.md "UI"). v0.1 has only "Match Windows": Light or Dark
    /// from design/themes.json, following the Windows app mode. Windows contrast themes always win: then the TP.* keys
    /// map to system colours.
    /// </summary>
    internal sealed class ThemeManager : IDisposable
    {
        private readonly System.Windows.Application _app;
        private readonly ThemeCatalog _catalog;
        private ResourceDictionary? _current;
        private string? _appliedKey;

        public ThemeManager(System.Windows.Application app)
        {
            _app = app;
            using (var stream = typeof(ThemeManager).Assembly.GetManifestResourceStream("TaskPlanner.themes.json") ?? throw new InvalidOperationException("themes.json is missing"))
            using (var reader = new StreamReader(stream))
            {
                _catalog = ThemeCatalog.Parse(reader.ReadToEnd());
            }

            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        }

        public event EventHandler? Changed;

        public string ActiveTheme { get; private set; } = "";

        public bool IsDark { get; private set; }

        /// <summary>Settings › Appearance (M3): "matchWindows" or a theme name from design/themes.json.</summary>
        public string Preference { get; set; } = ThemeCatalog.MatchWindows;

        public void Apply()
        {
            var resolved = _catalog.Resolve(Preference, WindowsUsesLightApps(), SystemParameters.HighContrast);
            var key = resolved.Key;
            if (key == _appliedKey)
            {
                ActiveTheme = resolved.Label;
                return; // Windows broadcasts many unrelated setting changes; rebuild only when the theme changes
            }

            _appliedKey = key;
            var dict = key == "contrast" ? HighContrast() : FromCatalog(key);
            ActiveTheme = resolved.Label;
            IsDark = resolved.Dark;

            var merged = _app.Resources.MergedDictionaries;
            if (_current != null)
            {
                merged.Remove(_current);
            }

            merged.Insert(0, dict);
            _current = dict;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        }

        private static bool WindowsUsesLightApps()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    return !(key?.GetValue("AppsUseLightTheme") is int value) || value != 0;
                }
            }
            catch (Exception)
            {
                return true;
            }
        }

        private ResourceDictionary FromCatalog(string theme)
        {
            var dict = new ResourceDictionary();
            foreach (var kv in _catalog.Themes[theme])
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv.Value));
                brush.Freeze();
                dict[kv.Key] = brush;
            }

            return dict;
        }

        private ResourceDictionary HighContrast()
        {
            var dict = new ResourceDictionary();
            var background = new[] { "TP.Bg", "TP.Surface", "TP.Busybg", "TP.Okbg", "TP.Oofbg", "TP.Warnbg", "TP.Previewbg", "TP.Todaycol" };
            foreach (var key in _catalog.Themes["light"].Keys)
            {
                Brush brush;
                if (background.Contains(key))
                {
                    brush = SystemColors.WindowBrush;
                }
                else if (key == "TP.Accent" || key == "TP.Accenthover" || key == "TP.Tint")
                {
                    brush = SystemColors.HighlightBrush;
                }
                else if (key == "TP.Onaccent" || key == "TP.Tinttext" || key == "TP.Tinttext2")
                {
                    brush = SystemColors.HighlightTextBrush;
                }
                else
                {
                    brush = SystemColors.WindowTextBrush;
                }

                dict[key] = brush;
            }

            return dict;
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color || e.Category == UserPreferenceCategory.VisualStyle
                || e.Category == UserPreferenceCategory.Accessibility)
            {
                _app.Dispatcher.BeginInvoke(new Action(Apply));
            }
        }

        private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast))
            {
                _app.Dispatcher.BeginInvoke(new Action(Apply));
            }
        }
    }
}
