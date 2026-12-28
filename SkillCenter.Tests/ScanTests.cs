using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace SkillCenter;

public static class ScanTests
{
    static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    internal static void Junction(string parent, string name, string target)
    {
        // Arguments are test literals, never paths supplied by the user.
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/d /c mklink /J {name} {target}")
        {
            WorkingDirectory = parent, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true
        })!;
        process.WaitForExit();
        Check(process.ExitCode == 0, $"测试联接创建失败 · {name}");
    }

    static string[] Snapshot(string directory) =>
        Directory.EnumerateFiles(directory, "*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
        .Order(StringComparer.Ordinal)
        .Select(file => $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}")
        .ToArray();

    public static void Run(string temp)
    {
        var defaults = InventoryScanner.Defaults(temp);
        Check(defaults.Select(r => r.Agent).SequenceEqual(
            ["共享", "Codex", "Claude Code", "Cursor", "Antigravity", "AG 旧目录", "AG CLI"]), "默认入口");
        var roots = defaults.Take(5).ToList();
        const string manifest = "---\nname: 'same' # check\ndescription: >-\n  两行\n  描述\nmetadata:\n  version: \"1.2\"\n---\n";
        string Make(string directory, string relative, string data)
        {
            var file = Path.Combine(directory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, data);
            return file;
        }
        foreach (var root in roots)
        {
            var folder = Path.Combine(root.Directory, "same");
            Make(folder, "SKILL.md", manifest);
            Make(folder, "scripts/start.txt", root.Agent);
        }
        var boundary = new Root("元数据边界", Path.Combine(temp, "boundary"));
        Make(boundary.Directory,"SKILL.md","---\nname: alpha\n  beta\ndescription: 文字: 示例\n---\n");
        Check(InventoryScanner.Read(boundary,boundary.Directory) is { Name:"alpha beta", Description:"文字: 示例" },
            "兼容既有单行说明时仍须解析完整名称");
        foreach (string input in new[]{"name: first\nname: second", "name: [alpha]", "name: !!str alpha",
            "source: &value alias\nname: *value", "name: alpha: beta", "name: ''", "name: alpha\n...\nname: beta"})
        {
            Make(boundary.Directory,"SKILL.md","---\n"+input+"\n---\n");
            Check(InventoryScanner.Scan([boundary]).Incomplete,"不采信有歧义的字段 "+input);
        }
        Make(boundary.Directory,"SKILL.md","---\n#"+new string('a',65527)+"\n---extra: 1\nname: same\n---\n");
        Check(InventoryScanner.Scan([boundary]).Incomplete,"上限处截断不能作为闭合标记");
        Make(boundary.Directory,"SKILL.md",manifest+new string('a',65536));
        Check(!InventoryScanner.Scan([boundary]).Incomplete,"前置区正常闭合的长正文可以读取");
        Make(boundary.Directory,"SKILL.md","---\nname: 'demo' # '旧版'\nversion: \"1\" # \"prior\"\n---\n");
        Check(InventoryScanner.Read(boundary,boundary.Directory) is { Name:"demo", Version:"1" },
            "字段外的带引号注释不计入名称或版本");
        Make(boundary.Directory,"SKILL.md","---\nname: >- # 说明\n  alpha\n---");
        Check(InventoryScanner.Read(boundary,boundary.Directory).Name=="alpha","带注释的块行名称");
        Make(boundary.Directory,"SKILL.md","---\n'name': >-\n  alpha\n # 注释\n\"version\": 2\n---");
        Check(InventoryScanner.Read(boundary,boundary.Directory) is { Name:"alpha",Version:"2" },
            "字段键可带引号，低缩进注释不能进入名称");
        Make(boundary.Directory,"SKILL.md","---\n\"name\": alpha\ndescription: |-\n  说明\n  # 保留\n---");
        Check(InventoryScanner.Read(boundary,boundary.Directory) is { Name:"alpha",Description:"说明\n# 保留" },
            "块内的有效井号不能被删");
        var shared = Path.Combine(roots[0].Directory, "same");
        var dirA = new Root("目录", Path.Combine(temp, "tree-a"));
        var dirB = new Root("文件", Path.Combine(temp, "tree-b"));
        Make(dirA.Directory, "SKILL.md", manifest);
        Make(dirB.Directory, "SKILL.md", manifest);
        Directory.CreateDirectory(Path.Combine(dirA.Directory, "bin"));
        Make(dirB.Directory, "bin", "data");
        var packageA = InventoryScanner.Read(dirA,dirA.Directory);
        var packageB = InventoryScanner.Read(dirB,dirB.Directory);
        Check(packageA.Directories.Contains("bin") && Review.Compare(packageA,packageB,null,[packageA],true).Changes.Count==0
            && Review.Compare(packageB,packageA,null,[packageB],true).Changes.Count==0, "真实空目录与文件双向冲突");
        var multiple = new List<Skill>{packageA,packageA with {Path="aliasA"},packageB,packageB with {Path="aliasB"}};
        Check(multiple.All(x=>new Listing(x,multiple,Review.Classify(x,multiple)) is {Shared:true,State:"同文异包"}),
            "共享关系与同文异包筛选可同时成立");
        Make(dirB.Directory, "SKILL.md", "---\ndescription: "+new string('a',66000)+"\nname: same\n---");
        Check(InventoryScanner.Scan([dirA,dirB]).Incomplete,"未读完的前置区不可忽略");

        var entries = InventoryScanner.NewEntrances();
        Check(entries.Add("Demo") && entries.Add("demo") && !entries.Add("Demo"), "仅大小写不同的入口应保留");
        var caseRoot = new Root("区分大小写", Path.Combine(temp, "case"));
        Make(caseRoot.Directory, "Demo/SKILL.md", manifest);
        Make(caseRoot.Directory, "Demo/one.cmd", "A");
        if (!Directory.Exists(Path.Combine(caseRoot.Directory, "demo")))
        {
            Make(caseRoot.Directory, "demo/SKILL.md", manifest);
            Make(caseRoot.Directory, "demo/two.cmd", "B");
            var pair = InventoryScanner.Scan([caseRoot, caseRoot]);
            Check(pair.Items.Select(i=>i.Physical).Distinct(StringComparer.Ordinal).Count()==2 &&
                pair.Items.Any(i=>i.Folder=="Demo" && i.Files.Any(f=>f.Relative=="one.cmd")) &&
                pair.Items.Any(i=>i.Folder=="demo" && i.Files.Any(f=>f.Relative=="two.cmd")), "两份独立脚本完整保留");
            Check(!pair.Incomplete && pair.Items.Select(i => i.Folder).Order(StringComparer.Ordinal)
                .SequenceEqual(["Demo", "demo"]), "磁盘大小写入口去重");
        }
        else Console.WriteLine("INFO case-insensitive test volume, exact entry keys tested in memory");
        var overlap = InventoryScanner.Scan([roots[0], new("重叠", shared)]);
        Check(!overlap.Incomplete && overlap.Items.Count == 1, "重叠根仅计一次");
        var remote = new Root("远程", @"\\invalid.example\skills");
        var refused = InventoryScanner.Scan([remote]);
        Check(refused.Incomplete && refused.Warnings.Any(w => w.Contains("仅支持本机")), "扫描拒绝远程根");
        try { InventoryScanner.Read(remote, remote.Directory); throw new Exception("手动读取应拒绝远程目录"); }
        catch (IOException ex) when (ex.Message.Contains("仅支持本机")) { }
        using (File.Open(Path.Combine(shared, "SKILL.md"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var failed = InventoryScanner.Scan(roots.Take(2));
            Check(failed.Incomplete && failed.Items.Count == 2 && failed.Items.Single(i=>i.Issues.Count>0).Path==shared
                && failed.Warnings.Any(w => w.Contains("读取失败")),
                "被锁定的入口不得静默遗漏");
        }
        var resource = Make(shared, "assets/图.dat", new string('a', 200_000));
        Make(shared, ".git/ignored", "ignore");
        Make(roots[1].Directory, "same/SKILL.md.bak", "backup");
        var lockedFile = Make(roots[2].Directory, "same/extra", "local");
        var lockFile = Make(temp, ".agents/.skill-lock.json",
            """{"skills":{"same":{"source":"demo/repo","commit":"1234567890abcdef","sourceUrl":"https://private@example.invalid/?secret"}}}""");
        var original = Snapshot(temp);
        var inventory = InventoryScanner.Scan(roots);
        Check(original.Length > 10 && original.SequenceEqual(Snapshot(temp)), "只读清点不应改文件");
        Check(inventory.Items.Count == 5 && inventory.Warnings.Count == 0, "五处同名均保留");
        Check(inventory.Items.All(i => i.Name == "same" && i.Description == "两行 描述" && i.Version == "1.2"), "包信息");
        Check(inventory.Items.Select(i => i.Files.Single(f => f.Relative == "scripts/start.txt").Hash)
            .Distinct().Count() == 5, "同名脚本应分开计算");
        Check(inventory.Items[0].Files.Count == 3 && inventory.Items[0].Files.Any(f => f.Relative == "assets/图.dat"
            && f.Bytes == 200_000 && f.Hash == Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(resource)))), "完整文件树和长文件");
        Check(inventory.Items[1].Files.Any(f => f.Relative == "SKILL.md.bak"), "备份保留");
        Check(inventory.Items[0].Source.Contains("demo/repo @ 1234567890ab") && !inventory.Items[0].Source.Contains("secret")
            && inventory.Items.Skip(1).All(i => i.Source == ""), "来源只对应共享目录");
        File.WriteAllText(lockFile, """{"skills":{"same":{"source":"https://private@example.invalid/?secret"}}}""");
        Check(!InventoryScanner.Read(roots[0], shared).Source.Contains("private"), "不得暴露来源凭据");
        using (File.Open(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var failed = InventoryScanner.Scan([roots[2]]);
            Check(failed.Items.Single().Issues.Any(s => s.Contains("extra"))
                && failed.Warnings.Any(s => s.Contains("读取失败")), "文件读取失败应明确告警");
        }

        Make(roots[1].Directory, ".system/internal/SKILL.md", "---\nversion: 2\n---");
        var plugin = new Root("插件", Path.Combine(temp, "plugin"), "插件只读");
        Make(plugin.Directory, "pkg/skills/x/SKILL.md", manifest);
        var extras = InventoryScanner.Scan([roots[1], plugin]);
        Check(extras.Items.Single(i => i.Folder == "internal") is { Root.Owner: "系统/插件只读", Version: "2" }
            && extras.Items.Single(i => i.Folder == "x").Root == plugin, "系统与插件技能");
        Directory.CreateDirectory(defaults[5].Directory);
        var unavailable = InventoryScanner.Scan(defaults.Skip(5));
        Check(!unavailable.Incomplete && unavailable.Items.Count == 0 && unavailable.Warnings.Any(w => w.Contains("空目录"))
            && unavailable.Warnings.Any(w => w.Contains("不存在")), "区分空目录与缺目录");
        try { InventoryScanner.Read(defaults[5], defaults[5].Directory); throw new Exception("缺少入口时应报错"); }
        catch (IOException ex) when (ex.Message.Contains("SKILL.md")) { }
        Directory.CreateDirectory(Path.Combine(defaults[5].Directory, "SKILL.md"));
        var invalid = InventoryScanner.Scan([defaults[5]]);
        Check(invalid.Incomplete && invalid.Warnings.Any(w => w.Contains("SKILL.md")), "伪装成入口文件的目录");

        Junction(temp, "ancestor", @".agents\skills");
        Junction(roots[1].Directory, "alias", @"..\..\.agents\skills\same");
        IEnumerable<Root> AliasScan(bool mutate)
        {
            yield return new("原目录",shared);
            var file = Path.Combine(shared,"scripts/start.txt");
            var old = File.ReadAllBytes(file);
            try
            {
                if (mutate) File.AppendAllText(file,"changed");
                yield return new("另一入口",Path.Combine(roots[1].Directory,"alias"));
            }
            finally { if (mutate) File.WriteAllBytes(file,old); }
        }
        Check(InventoryScanner.Scan(AliasScan(false)) is { Incomplete:false, Items.Count:2 },
            "内容稳定的共享目录保留两入口");
        Check(InventoryScanner.Scan(AliasScan(true)) is { Incomplete:true, Items.Count:2 },
            "同一实体经不同入口复读不一致");
        Make(temp,"external/same/SKILL.md",manifest);
        Make(temp,"external/same/scripts/hidden.cmd","hidden");
        Junction(roots[1].Directory, "group", @"..\..\external");
        try{
            var group = InventoryScanner.Scan([roots[1]]);
            Check(group.Incomplete && group.Warnings.Any(w=>w.Contains("group")) &&
                group.Items.All(x=>!x.Path.Contains("group")), "一级联接指向分组时不能忽略隐藏包");
        }finally{Directory.Delete(Path.Combine(roots[1].Directory,"group"));}
        var pluginPackage = Path.Combine(plugin.Directory, "pkg");
        Junction(pluginPackage, "escape", @"..\..\.agents\skills\same");
        Directory.CreateDirectory(Path.Combine(temp, "doomed"));
        Junction(roots[1].Directory, "expired", @"..\..\doomed");
        Directory.Delete(Path.Combine(temp, "doomed"));
        Junction(shared, "loop", ".");
        try
        {
            var aliases = InventoryScanner.Scan([roots[0], roots[1], new("其他", Path.Combine(temp, "ancestor"))]);
            var same = aliases.Items.Where(i => i.Name == "same").ToList();
            Check(same.Count == 4 && same.Select(i => i.Physical).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2
                && same.Count(i => i.Linked) == 2 && same.Any(i => i.Folder == "alias"), "真实路径去重且保留全部入口");
            Check(aliases.Incomplete && aliases.Warnings.Any(w => w.Contains("expired")) && aliases.Warnings.Any(w => w.Contains("loop"))
                && same.First().Files.Count == 3, "失效及循环联接告警");
            var bounded = InventoryScanner.Scan([plugin]);
            Check(bounded.Incomplete && bounded.Items.Single().Folder == "x" && bounded.Warnings.Any(w => w.Contains("escape")),
                "插件目录内未知联接不得跨目录继续发现");
        }
        finally
        {
            Directory.Delete(Path.Combine(shared, "loop"));
            Directory.Delete(Path.Combine(roots[1].Directory, "expired"));
            Directory.Delete(Path.Combine(roots[1].Directory, "alias"));
            Directory.Delete(Path.Combine(pluginPackage, "escape"));
            Directory.Delete(Path.Combine(temp, "ancestor"));
        }
        var canceled = new CancellationToken(true);
        try { InventoryScanner.Scan(roots, canceled); throw new Exception("扫描应取消"); }
        catch (OperationCanceledException) { }
        try { InventoryScanner.Read(roots[0], shared, canceled); throw new Exception("读取应取消"); }
        catch (OperationCanceledException) { }
    }
}
