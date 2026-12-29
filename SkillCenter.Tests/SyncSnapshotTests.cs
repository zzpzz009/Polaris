namespace SkillCenter;

internal static class SyncSnapshotTests
{
    public static void Run()
    {
        const string overview = """{"isProjectMode":false,"source":"C:/pilot/src","skillCount":0,"targetCount":1}""";
        const string targets = """{"targets":[{"name":"claude","path":"C:/pilot/claude","mode":"merge","skillsEnabled":true}],"sourceSkillCount":0}""";
        const string local = """{"skill":"demo","action":"local","reason":"local only","kind":"skill"}""";
        static string Diff(string items = "") =>
            """{"diffs":[{"target":"claude","items":[""" + items + """]}],"folder_conflicts":[]}""";
        static SyncSnapshot With(string items = "", string mode = "merge") =>
            SyncSnapshot.Parse(overview.Replace("Count\":0", "Count\":1"),
                targets.Replace("Count\":0", "Count\":1").Replace("merge", mode), Diff(items));

        var item = new Skill(new Root("无关客户端", @"C:\pilot\claude"), "demo", "无关声明名", "", "",
            @"C:\pilot\claude\demo", @"C:\pilot\claude\demo", false, [], []);
        var link = item with { Linked = true, Physical = @"C:\pilot\src\demo" };
        int checks = 0;
        void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
            checks++;
        }
        void Expect(SyncSnapshot snapshot, Skill input, string label, bool attention = true)
        {
            var actual = snapshot.Explain(input);
            Check(actual.Label == label && actual.Attention == attention && !string.IsNullOrWhiteSpace(actual.Detail),
                $"{input.Path} expected {label}, got {actual}");
        }
        void Reject(string a, string b, string c)
        {
            try { SyncSnapshot.Parse(a, b, c); }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or
                KeyNotFoundException or InvalidOperationException or ArgumentException) { checks++; return; }
            throw new InvalidOperationException($"Unexpectedly accepted {a} {b} {c}");
        }

        var sample = SyncSnapshot.Parse(overview, targets, Diff(local));
        Check(sample.TargetCount == 1 && sample.SourceCount == 0, "source and target counts");
        Expect(sample, item, "仅在本机");
        Expect(sample, item with { Path = @"C:\pilot\claude-old\demo", Name = "demo" }, "未列为目标", false);
        Expect(sample, item with { Path = @"C:\pilot\claude\sub\demo" }, "需核实");
        Expect(sample, item with { Folder = "different" }, "需核实");
        var off = SyncSnapshot.Parse(overview, targets.Replace("true", "false"), Diff());
        Check(off.TargetCount == 1, "disabled target omitted");
        Expect(off, item, "已停用", false);
        var zero = SyncSnapshot.Parse(overview.Replace("1", "0"), """{"targets":[],"sourceSkillCount":0}""",
            """{"diffs":[],"folder_conflicts":null}""");
        Check(zero.SourceCount == 0 && zero.TargetCount == 0, "empty configuration");
        Expect(zero, item, "未列为目标", false);

        Expect(With(local.Replace("local only", "skill from another tool").Replace("}", ""","foreign":true}""")), item, "其他工具维护");
        const string skip = """{"skill":"demo","action":"skip","reason":"local copy (sync --force to replace)","kind":"skill"}""";
        Expect(With(skip), item, "保留本地副本");
        Expect(With(skip.Replace("local copy", "link from another tool")), link, "其他工具维护");
        Expect(With(skip.Replace("local copy", "other")), link, "需核实");
        string update = local.Replace("\"local\"", "\"update\"").Replace("local only", "content changed");
        Expect(With(update), link, "同步将变更");
        Expect(With(update.Replace("content changed","cannot compute checksum")), item, "可能变更");
        Expect(With(update.Replace("content changed","cannot access target entry")), item, "可能变更");
        var added = local.Replace("\"local\"", "\"link\"").Replace("local only", "source only");
        Check(With(added).Pending(item).SequenceEqual(["claude"]), "target with missing entry");
        Check(With(added.Replace("source only","missing (deleted from target)")).Pending(item).Length==1, "restore missing copy");
        Check(With(added.Replace("demo","demo-2")).Pending(item).Length==0, "avoid prefix collision");
        Check(With(added.Replace("\"skill\"}","\"agent\"}")).Pending(item).Length==0, "ignore non-skill");
        Check(With(added+","+local).Pending(item).Length==0, "ambiguous pending destination");
        Expect(With(update.Replace("update", "prune")), link, "可能移除");
        Expect(With(update.Replace("update", "unexpected")), link, "需核实");
        Expect(With(update.Replace("\"skill\"}", "\"agent\"}")), link, "需核实");
        Expect(With(update + "," + local), link, "需核实");
        Expect(With(update.Replace("demo", "(entire directory)").Replace("update", "link")), link, "需核实");
        Expect(With(), link, "跟随来源", false);
        Expect(With(), link with { Physical = @"C:\pilot\src-old\demo" }, "需核实");
        Expect(With(), link with { Physical = @"C:\other\demo" }, "需核实");
        Expect(With(), link with { Physical = "" }, "需核实");
        Expect(With(), link with { Physical = @"C:\other\..\pilot\src\demo" }, "需核实");
        Expect(With(), link with { Issues = ["不完整"] }, "需核实");
        Expect(With(), item, "需核实");
        Expect(With("", "copy"), item, "未列出变更");
        Expect(SyncSnapshot.Parse(overview, targets, Diff()), link, "需核实");
        Expect(SyncSnapshot.Parse(overview, targets, Diff(local).Replace("[]", "[{}]")), item, "需核实");

        Reject("not json", targets, Diff());
        Reject(overview, "{}", Diff());
        Reject(overview, targets, """{"diffs":[],"folder_conflicts":null}""");
        Reject(overview, targets, Diff().Replace("claude", "unknown"));
        Reject(overview, targets.Replace("true", "false"), Diff(local));
        Reject(overview, targets.Replace("0", "7"), Diff());
        Reject(overview, targets.Replace("C:/pilot/", "../"), Diff());
        Reject(overview.Replace("false", "true"), targets, Diff());
        Reject(overview, targets, Diff(local).Replace("kind", "missing"));
        Reject(overview, targets, Diff().Replace("[]", "null"));
        Console.WriteLine($"OK SyncSnapshot {checks} checks");
    }
}
