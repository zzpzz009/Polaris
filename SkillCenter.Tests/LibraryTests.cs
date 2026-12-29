namespace SkillCenter;

internal static class LibraryTests
{
    internal static void Run(string temp)
    {
        static void Check(bool success, string name)
        {
            if (!success) throw new InvalidOperationException(name);
            Console.WriteLine("OK " + name);
        }
        var html = Library.Page();
        Check(html.Contains("window.receive") && html.Contains("default-src 'none'") &&
              html.Contains("script nonce=") && !html.Contains("src=\"Library.") &&
              html.Contains("data-page=\"inbox\""), "embedded library shell with CSP");
        var id = new string('A', 64);
        var found = new CatalogRow(id, false, "", "test", "", "", "", "", [], [], []);
        var managed = found with { Id = new string('B', 64), Managed = true, Key = "team__two" };
        var agent = new CatalogAgent("a", "Code", "codex", "", "copy", true, false);
        var catalog = new CatalogData("v", [agent], [found,managed], []);
        Check(Library.Route("target", "a", catalog) == "/targets/codex" &&
            Library.Route("skill", managed.Id, catalog) == "/skills/team__two" &&
            Library.Route("sync", "", catalog) == "/sync", "native target, flat skill and sync routes");
        foreach (var invalid in new[] {"..", "a/../b", @"..\server", "a%2fb", "", "?force", "#", "https://example.com"})
            Check(Library.Route("target", "a", catalog with { Agents = [agent with { Target = invalid }] }) == null,
                "reject untrusted target " + invalid);
        Check(Library.Route("skill", id, catalog) == null && Library.Route("target", "b", catalog) == null &&
            Library.Route("delete", "", catalog) == null && Library.Route("sync","a", catalog) == null,
            "no arbitrary action, path or unmanaged skill route");

        string dir = Path.Combine(temp, "decisions");
        var store = new Decisions(dir);
        var update = store.Decide(catalog, "independent", id);
        Check(update.Rows[0].Hold == "independent" && new Decisions(dir).Apply(catalog).Rows[0].Hold == "independent",
            "local decision survives restart");
        Check(store.Apply(catalog with { Rows = [found with { Id = new string('C',64) }] }).Rows[0].Hold == "",
            "changed fingerprint reopens intake");
        Check(store.Decide(update, "restore", id).Rows[0].Hold == "" &&
            store.Decide(catalog, "ignore", id).Rows[0].Hold == "ignored", "restore and ignore");
        bool blocked = false;
        try { store.Decide(catalog, "ignore", managed.Id); }
        catch (InvalidDataException) { blocked = true; }
        Check(blocked, "never hide a central row");
        var path = Path.Combine(dir, "intake.json");
        File.WriteAllText(path, "{bad");
        var safe = store.Apply(catalog);
        Check(safe.Warnings.Count > 0 && safe.Rows[0].Hold == "" && File.ReadAllText(path) == "{bad",
            "invalid ledger cannot suppress entries");
    }
}
