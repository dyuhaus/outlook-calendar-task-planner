using System.Text.RegularExpressions;
using TaskPlanner.Infrastructure.Themes;

namespace TaskPlanner.Core.Tests.Themes;

/// <summary>The app's colours come straight from the approved design/themes.json.</summary>
[TestClass]
public class ThemeCatalogTests
{
    private static string ThemesJson => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "themes.json"));

    [TestMethod]
    public void All_four_approved_themes_define_every_tp_key_as_a_colour()
    {
        var catalog = ThemeCatalog.Parse(ThemesJson);
        CollectionAssert.AreEquivalent(new[] { "light", "dark", "midnight", "warm" }, catalog.Themes.Keys.ToArray());
        foreach (var theme in catalog.Themes)
        {
            Assert.AreEqual(33, theme.Value.Count, theme.Key);
            foreach (var kv in theme.Value)
            {
                StringAssert.StartsWith(kv.Key, "TP.");
                Assert.IsTrue(Regex.IsMatch(kv.Value, "^#[0-9A-F]{6}$"), theme.Key + " " + kv.Key + " " + kv.Value);
            }
        }

        Assert.AreEqual("#005FB8", catalog.Themes["light"]["TP.Accent"]);
        Assert.AreEqual("#1C1C1C", catalog.Themes["dark"]["TP.Bg"]);
    }

    [TestMethod]
    public void A_theme_missing_a_token_is_rejected()
    {
        var json = "{\"tokens\":{\"bg\":{\"wpfKey\":\"TP.Bg\"},\"text\":{\"wpfKey\":\"TP.Text\"}},\"themes\":{\"light\":{\"bg\":\"#FFFFFF\"}}}";
        Assert.ThrowsExactly<FormatException>(() => ThemeCatalog.Parse(json));
    }

    [TestMethod]
    public void A_bad_colour_is_rejected()
    {
        var json = "{\"tokens\":{\"bg\":{\"wpfKey\":\"TP.Bg\"}},\"themes\":{\"light\":{\"bg\":\"blue\"}}}";
        Assert.ThrowsExactly<FormatException>(() => ThemeCatalog.Parse(json));
    }

    [TestMethod]
    public void The_theme_setting_picks_one_theme_and_a_contrast_theme_always_wins()
    {
        var catalog = ThemeCatalog.Parse(ThemesJson);
        Assert.AreEqual(("light", "Match Windows (Light)", false), catalog.Resolve("matchWindows", true, false));
        Assert.AreEqual(("dark", "Match Windows (Dark)", true), catalog.Resolve("matchWindows", false, false));
        Assert.AreEqual(("midnight", "Midnight", true), catalog.Resolve("midnight", true, false));
        Assert.AreEqual(("warm", "Warm", false), catalog.Resolve("warm", false, false));
        Assert.AreEqual("contrast", catalog.Resolve("warm", true, true).Key);
        Assert.AreEqual("light", catalog.Resolve("no-such-theme", true, false).Key, "an unknown value falls back to Match Windows");
        CollectionAssert.IsSubsetOf(ThemeCatalog.Choices.Where(c => c.Key != ThemeCatalog.MatchWindows).Select(c => c.Key).ToArray(), catalog.Themes.Keys.ToArray());
    }
}
