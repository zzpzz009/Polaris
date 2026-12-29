namespace SkillCenter;

internal static class CatalogTests
{
    internal static void Run()
    {
        const string summary = """{"version":"v0.38.10","source":"C:/pilot/src","skillCount":1,"variantCount":1,"targetCount":2,"isProjectMode":false}""";
        const string config = """
            {"targets":[
                {"name":"alpha","path":"C:/pilot/alpha","mode":"copy","skillsEnabled":true},
                {"name":"off","path":"C:/pilot/off","mode":"merge","skillsEnabled":false}],
                "sourceSkillCount":1,"sourceVariantCount":1}
            """;
        const string diff = """{"diffs":[{"target":"alpha","items":[]},{"target":"off","items":[]}],"folder_conflicts":null}""";
        const string resources = """
            {"resources":[{"name":"demo","kind":"skill","sourcePath":"C:/pilot/src/set/demo",
                "flatName":"set__demo","relPath":"set/demo","version":"commit","disabled":false}]}
            """;
        const string empty = """{"resources":null}""";
        const string add = """{"skill":"set__demo","action":"link","reason":"missing (deleted from target)","kind":"skill"}""";
        var missing = diff.Replace("\"alpha\",\"items\":[]", "\"alpha\",\"items\":[" + add + "]");
        var alpha = new Root("工具 A", @"C:\pilot\alpha");
        var shared = new Root("共享", @"C:\pilot\.agents\skills");
        var src = new Root("中央技能库", @"C:\pilot\src");
        int checks = 0;
        void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException("Catalog " + reason);
            checks++;
        }
        void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { checks++; return; }
            throw new InvalidOperationException("Catalog accepted invalid response");
        }
        static Skill Sample(Root root, string folder, string version = "1", string hash = "script")
        {
            var path = Path.Combine(root.Directory, folder);
            return new(root, Path.GetFileName(path), "demo", "desc", version, path, path, false,
                [new("SKILL.md", "body", 4), new("scripts/a.py", hash, 2)], []);
        }

        var source = Sample(src, @"set\demo");
        var old = Sample(alpha, "set__demo", "2", "different");
        var common = Sample(shared, "demo");
        var linked = Sample(new("B", @"C:\pilot\b"), "demo") with { Physical = common.Path, Linked = true };
        var local = Sample(new("C", @"C:\pilot\alpha-old"), "set__demo", "", "third");
        var zero = summary.Replace("Count\":1", "Count\":0");
        var noSkills = config.Replace("Count\":1", "Count\":0");
        CatalogData Empty(params Skill[] skills) => Catalog.Build(zero, noSkills, diff, empty, new([.. skills], []));
        var beta = new Root("共享", @"C:\pilot\off");
        var two = noSkills.Replace("false", "true");
        const string only = """{"skill":"demo","action":"local","reason":"local only","kind":"skill"}""";
        var locals = diff.Replace("\"items\":[]", "\"items\":[" + only + "]");
        var one = Sample(alpha, "demo", "");
        var other = Sample(beta, "demo", "");
        CatalogData Compare(Skill second) => Catalog.Build(zero, two, locals, empty, new([one, second], []));
        var match = Compare(other);
        Check(match.Rows.Single().Adoption is { Kind: "same", Distinct: 2, Uncovered.Length: 0 } a &&
            a.SourceId == match.Agents.Single(c => c.Shared).Id, "identical unversioned copies suggest shared source");
        Check(Compare(Sample(beta, "demo", "", "changed")).Rows.Single().Adoption is { Kind: "review", SourceId: "" },
            "different script blocks consolidation");
        Check(Compare(other with { Source = "installer" }).Rows.Single().Adoption?.Kind == "review" &&
            Compare(other with { Linked = true, Physical = one.Path }).Rows.Single().Adoption?.Kind == "review" &&
            Compare(other with { Issues = ["unreadable"] }).Rows.Single().Adoption?.Kind == "review" &&
            Compare(other with { Version = "2" }).Rows.Single().Adoption?.Kind == "review", "unverified origins and versions");
        Check(Catalog.Build(zero, two, locals, empty, new([one], [])).Rows.Single().Adoption is
            { Kind: "single", Uncovered.Length: 1 }, "other configured targets are not promises of distribution");
        var junction = old with { Physical = source.Physical, Linked = true, Files = source.Files, Version = source.Version };
        Check(Catalog.Build(summary, config, diff, resources, new([source, junction], [])).Rows.Single().Adoption is
            { Kind: "linked", Following: 1, Distinct: 1 }, "physical link to central verified");
        Check(Catalog.Build(summary, config, diff, resources, new([source, junction with { Physical = old.Path, Linked = false }], []))
            .Rows.Single().Adoption is { Kind: "partial", Following: 0 }, "same bytes do not imply central link");
        var none = Empty();
        Check(none.Rows.Count == 0 && none.Warnings.Count > 0, "zero scan guard");
        var rows = Empty(common, linked, local);
        var family = rows.Rows.Single();
        Check(!family.Managed && family.Copies.Count == 3 && family.Key == "", "local only");
        Check(family.Copies.Select(c => c.Group).Distinct().Count() == 2, "same physical");
        Check(rows.Agents.Single(a => a.Shared).Target == "", "shared directory");
        Check(rows.Agents.Single(a => a.Target == "off").Enabled == false, "disabled target");
        Check(rows.Agents.Single(a => a.Path == local.Root.Directory).Target == "", "similar path");
        Check(family.Warning.Contains("版本未知") && family.Differences.Single().Contains("脚本"), "unknown and script");
        Check(family.Id.Length == 64 && family.Id.All(char.IsAsciiHexDigit) &&
            family.Id == Empty(linked, local, common).Rows.Single().Id, "stable fingerprint");
        Check(family.Id != Empty(linked, common).Rows.Single().Id &&
            family.Id != Empty(linked, common, local with { Files = common.Files }).Rows.Single().Id &&
            family.Id != Empty(linked, common, local with { Path = local.Root.Directory + @"\renamed", Folder = "renamed" }).Rows.Single().Id,
            "changed fingerprint");
        Check(Empty(common with { Source = "锁文件线索" }).Rows.Single().Warning.Contains("安装器"), "installer hint");
        var marked = common with { Files = [.. common.Files, new(".test-managed-skill", "mark", 3)] };
        var markedGroup = Empty(marked, local).Rows.Single();
        Check(markedGroup.Warning.Contains("安装器") && markedGroup.Differences
            .Any(s => s.Contains(".test-managed-skill") && s.Contains(local.Root.Agent)), "marker and missing file location");
        var sourceGroup = Empty(old).Rows.Single();
        var intake = Empty(old);
        Check(Library.TargetHint(intake, sourceGroup.Copies[0].AgentId, sourceGroup.Id).Contains("「set__demo」")
            && !Library.TargetHint(intake, sourceGroup.Copies[0].AgentId, "other").Contains("set__demo"), "use verified target folder in reminder");

        var actual = Catalog.Build(summary, config, diff, resources, new([source, old, local], []));
        var managed = actual.Rows.Single(r => r.Managed);
        Check(actual.Rows.Count == 2 && managed.Key == "set__demo" && managed.Version == "1", "flat source");
        Check(managed.Copies.Single().Path == old.Path && managed.Warning.Contains("版本不同") &&
            managed.Differences.Single().Contains("scripts/a.py") && managed.Pending.Count == 0, "copy differences");
        var gone = Catalog.Build(summary, config, missing, resources, new([source, local], []));
        var updated = gone.Rows.Single(r => r.Managed);
        Check(updated.Pending.Single() == gone.Agents.Single(a => a.Target == "alpha").Id &&
            updated.Copies.Count == 0, "single copy deleted");
        Check(Catalog.Build(summary, config, missing.Replace("missing (deleted from target)", "source only"),
            resources, new([source], [])).Rows.Single().Pending.Count == 1, "new copy");
        Check(Catalog.Build(summary, config, missing, resources, new([source, old], [])).Rows.Single().Pending.Count == 0,
            "contradictory pending");
        Check(Catalog.Build(summary, config, diff, resources, new([], [])).Rows.Single().Version == "", "commit is not a version");
        Check(Catalog.Build(zero, noSkills, diff, resources.Replace("false", "true"), new([source], []))
            .Rows.Single().Warning.Contains("停用"), "disabled resource");
        var roots = Catalog.Roots(summary, config, [alpha, shared]);
        Check(roots.Count == 4 && roots.Contains(alpha) && roots.Contains(src), "root deduplication");
        Check(Catalog.Build(summary, config, diff, resources, new([source], []), roots)
            .Agents.Any(a => a.Name == alpha.Agent && a.Target == "alpha"), "preserve scanned names");
        var foreign = missing.Replace("\"link\"", "\"local\"").Replace("missing (deleted from target)", "local only");
        var separate = Catalog.Build(summary, config, foreign, resources, new([source, old], []));
        Check(separate.Rows.Single(r => !r.Managed).Copies.Count == 1 &&
            separate.Rows.Single(r => r.Managed).Copies.Count == 0, "same name local only");
        foreach (var bad in new[] { "C:/", "C:/Users/Admin", "C:/Windows/System32", "C:/pilot/NUL", "C:/pilot/../x", "//host/share", "relative", "C:/pilot/src" })
            Reject(() => Catalog.Roots(summary, config.Replace("C:/pilot/alpha", bad), []));
        Reject(() => Catalog.Build(summary, config, diff, empty, new([], [])));
        Reject(() => Catalog.Build(summary, config, diff, resources.Replace("src/", "other/"), new([], [])));
        Reject(() => Catalog.Build(summary, config, diff, resources.Replace("set__demo", "demo"), new([], [])));
        Reject(() => Catalog.Build(summary, config, "{}", resources, new([], [])));
        Reject(() => Catalog.Build(summary, config, diff, "{}", new([], [])));
        Reject(() => Catalog.Build(summary, config, diff, resources, new([old with { Root = shared }], [])));
        Console.WriteLine($"Catalog OK ({checks} checks)");
    }
}
