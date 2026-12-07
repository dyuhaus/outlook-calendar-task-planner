using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Core.Tests.Setup;

/// <summary>
/// The deployment package's install script (build/deploy-tool/package-template/Install-TaskPlanner.ps1) fills in the
/// app registration IDs by writing settings.json itself. These tests hold the script and the app's reader together:
/// what the script writes must load as a set-up app with every other setting at its default, and the app's own
/// settings file must have the one-key layout the script patches.
/// </summary>
[TestClass]
public class DeploymentPackageTests
{
    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    private static string InstallScript => File.ReadAllText(Path.Combine(RepoRoot(), "build", "deploy-tool", "package-template", "Install-TaskPlanner.ps1"));

    /// <summary>The script's $seed string, with PowerShell's escapes and variables resolved as PowerShell would.</summary>
    private static string SeedFromScript(string tenantId, string clientId)
    {
        var m = Regex.Match(InstallScript, "^\\s*\\$seed = \"(.*)\"\\s*$", RegexOptions.Multiline);
        Assert.IsTrue(m.Success, "Install-TaskPlanner.ps1 no longer has a one-line $seed = \"...\"");
        return m.Groups[1].Value
            .Replace("`r", "\r").Replace("`n", "\n").Replace("`\"", "\"")
            .Replace("$TenantId", tenantId).Replace("$ClientId", clientId);
    }

    [TestMethod]
    public void Seeded_settings_load_as_set_up_with_everything_else_at_its_default()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(file, SeedFromScript(Fake.TenantId, Fake.ClientId));

        var s = JsonFileStore.Load<AppSettings>(file)!;
        var d = new AppSettings();

        Assert.AreEqual(Fake.TenantId, s.TenantId);
        Assert.AreEqual(Fake.ClientId, s.ClientId);
        Assert.AreEqual(JsonFileStore.CurrentFormatVersion, s.FormatVersion);
        Assert.IsNull(s.Binding, "each person's own account is recorded at their first sign-in, never copied");
        Assert.IsFalse(s.BookingEnabled, "a new install starts in Preview");
        Assert.IsFalse(s.Paused);
        Assert.IsFalse(s.WritesStoppedByAuth);
        Assert.IsFalse(s.StartAtSignIn);
        Assert.AreEqual(d.Theme, s.Theme);
        Assert.AreEqual(d.TimeZoneId, s.TimeZoneId);
        Assert.IsNotNull(s.Rules);
        Assert.IsNotNull(s.WriteTest);
    }

    [TestMethod]
    public void Seed_holds_the_two_ids_and_the_format_version_only()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(SeedFromScript(Fake.TenantId, Fake.ClientId));
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[] { "clientId", "formatVersion", "tenantId" }, names);
    }

    [TestMethod]
    public void App_settings_written_before_setup_have_one_null_tenant_and_client_key_the_script_can_fill()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        JsonFileStore.Save(file, new AppSettings { WindowWidth = 900, Theme = "dark" });
        var text = File.ReadAllText(file);

        foreach (var key in new[] { "tenantId", "clientId" })
        {
            Assert.AreEqual(1, Regex.Matches(text, "\"" + key + "\"\\s*:", RegexOptions.IgnoreCase).Count, key);
            Assert.IsTrue(Regex.IsMatch(text, "\"" + key + "\"\\s*:\\s*(null|\"\")", RegexOptions.IgnoreCase), key);
        }

        // The same replacement the script makes.
        text = Regex.Replace(text, "\"tenantId\"\\s*:\\s*(null|\"\")", "\"tenantId\": \"" + Fake.TenantId + "\"", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "\"clientId\"\\s*:\\s*(null|\"\")", "\"clientId\": \"" + Fake.ClientId + "\"", RegexOptions.IgnoreCase);
        File.WriteAllText(file, text);

        var s = JsonFileStore.Load<AppSettings>(file)!;
        Assert.AreEqual(Fake.TenantId, s.TenantId);
        Assert.AreEqual(Fake.ClientId, s.ClientId);
        Assert.AreEqual(900, s.WindowWidth);
        Assert.AreEqual("dark", s.Theme);
    }

    [TestMethod]
    public void Settings_have_no_field_the_deployment_tool_would_treat_as_a_secret()
    {
        // The tool refuses to package when settings.json has such a field; the app must never have one.
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "settings.json");
        var s = new AppSettings { TenantId = Fake.TenantId, ClientId = Fake.ClientId };
        s.Binding = BindingCheck.Create(new ObservedAccount(Fake.TenantId, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "AAMk-calendar"), new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc));
        JsonFileStore.Save(file, s);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        CollectionAssert.Contains(names, "binding");
        foreach (var n in names)
        {
            Assert.IsFalse(Regex.IsMatch(n, "secret|password|certificate|token", RegexOptions.IgnoreCase), n);
        }
    }

    [TestMethod]
    public void Uninstall_script_uses_the_apps_own_paths_and_names()
    {
        // The script repeats what the app's uninstaller does (Install/UninstallWindow.xaml.cs), so its names must match
        // AppInfo exactly, or it would leave entries behind or look in the wrong place.
        var root = RepoRoot();
        var script = File.ReadAllText(Path.Combine(root, "build", "deploy-tool", "package-template", "Uninstall-TaskPlanner.ps1"));
        var appInfo = File.ReadAllText(Path.Combine(root, "src", "TaskPlanner.App", "AppInfo.cs"));
        string Const(string name) => Regex.Match(appInfo, "const string " + name + " = @?\"([^\"]+)\";").Groups[1].Value;

        StringAssert.Contains(script, @"HKCU:\" + Const("UninstallKeyPath"));
        StringAssert.Contains(script, @"HKCU:\" + Const("RunKeyPath"));
        StringAssert.Contains(script, "-Name '" + Const("RunValueName") + "'");
        StringAssert.Contains(script, "'" + Const("ExitEventName") + "'");
        StringAssert.Contains(script, "'" + Const("ShortcutName") + "'");
        StringAssert.Contains(script, "'" + Const("ExeName") + "'");
        StringAssert.Contains(appInfo, "Path.Combine(LocalAppData, \"Programs\", \"TaskPlanner\")");
        StringAssert.Contains(script, @"'Programs\TaskPlanner'");
        StringAssert.Contains(appInfo, "Path.Combine(LocalAppData, \"TaskPlanner\")");
    }

    [TestMethod]
    public void Uninstall_script_keeps_data_unless_asked_and_deletes_only_the_two_known_folders()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "build", "deploy-tool", "package-template", "Uninstall-TaskPlanner.ps1"));
        var removes = Regex.Matches(script, @"Remove-Item -LiteralPath \$(\w+)").Select(m => m.Groups[1].Value).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[] { "Shortcut", "UninstallKey", "full" }, removes, "only the shortcut, the uninstall key and Remove-KnownFolder's checked path");
        var dataDeletes = Regex.Matches(script, @"Remove-KnownFolder \$DataDir").Count;
        Assert.AreEqual(2, dataDeletes);
        foreach (Match m in Regex.Matches(script, @"Remove-KnownFolder \$DataDir"))
        {
            var guard = script.LastIndexOf("if ($RemoveData", m.Index, StringComparison.Ordinal);
            Assert.IsTrue(guard >= 0 && m.Index - guard < 200, "data is deleted only right under an if ($RemoveData ...) check");
        }
    }

    [TestMethod]
    public void Package_templates_hold_no_tenant_details()
    {
        foreach (var f in Directory.GetFiles(Path.Combine(RepoRoot(), "build", "deploy-tool"), "*", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(f);
            Assert.IsFalse(Regex.IsMatch(text, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"), f + " holds a GUID");
        }
    }
}
