namespace SkillCenter;

internal static class OwnershipTests
{
    internal static void Run(string temp)
    {
        int count = 0;
        void Check(bool success, string name)
        {
            if (!success) throw new InvalidOperationException("ownership: " + name);
            count++;
        }

        string path = Directory.CreateDirectory(Path.Combine(temp, "skill")).FullName;
        Directory.CreateDirectory(Path.Combine(path, "agents"));
        File.WriteAllText(Path.Combine(path, "SKILL.md"), """
            ---
            name: inspect
            description: a service is not the owner
            allowed-tools: [Read, mcp__explicit__read]
            ---
            Example mcp__example_only__tool
            """);
        File.WriteAllText(Path.Combine(path, "agents", "openai.yaml"), """
            dependencies:
              tools:
                - type: mcp
                  value: separate
                  url: https://example.invalid
                - type: other
                  value: ordinary
            """);
        var independent = InventoryScanner.Read(new("Codex",temp),path);
        Check(independent.Dependencies.SequenceEqual(["explicit","separate"]),"declared MCP names only");
        Check(McpDependencies.Read("Use mcp__example__list", "dependencies: {tools: [bad]}").Length==0,
            "no inference from invalid metadata or body");
        const string summary = """{"version":"v","source":"C:/pilot/src","skillCount":0,"targetCount":1,"isProjectMode":false}""";
        const string config = """{"targets":[{"name":"codex","path":"C:/pilot/codex","mode":"merge","skillsEnabled":true}],"sourceSkillCount":0}""";
        const string diff = """{"diffs":[{"target":"codex","items":[]}],"folder_conflicts":null}""";
        var root = new Root("Codex", @"C:\pilot\codex");
        var copy = independent with {Root=root, Folder="inspect", Path=root.Directory+@"\inspect",Physical=root.Directory+@"\inspect"};
        var plugin = new PackageSkill("plugin","kit","1.2","Codex","配置已启用",@"C:\pilot\.codex\plugins\cache\market\kit\1.2\skills\inspect",
            "inspect","plugin description","0.1",["separate"]);
        var builtin = new PackageSkill("builtin","Codex","","Codex","内置",root.Directory+@"\.system\built","built","","",[]);
        var result = new ProviderResult([plugin,builtin],[]);
        CatalogData Build(List<Skill> installed,string? meta=null, string? bundles=null, string changes=diff)
        {
            bool central = meta != null;
            return Catalog.Build(central?summary.Replace("Count\":0","Count\":1"):summary,
                central?config.Replace("Count\":0","Count\":1"):config,changes,central?
                "{\"resources\":[{\"name\":\"inspect\",\"kind\":\"skill\",\"sourcePath\":\"C:/pilot/src/inspect\",\"flatName\":\"inspect\",\"relPath\":\"inspect\",\"disabled\":false"+meta+"}]}":
                """{"resources":[]}""", new(installed,[]),[root],result,bundles);
        }
        var sameName = Build([copy]);
        Check(McpDependencies.Optional("Optional SMTP server for live sessions.").Length==0 &&
            McpDependencies.Optional("Optional renderer MCP server.").SequenceEqual(["renderer"]),
            "non-MCP server is not an MCP hint");
        var fixture = new Root("Samples", Directory.CreateDirectory(Path.Combine(temp,"samples")).FullName);
        void Write(string folder, string name, string fields, string body = "")
        {
            string dir = Directory.CreateDirectory(Path.Combine(fixture.Directory,folder)).FullName;
            File.WriteAllText(Path.Combine(dir,"SKILL.md"), $"---\nname: {name}\n{fields}\n---\n{body}");
        }
        const string author = "metadata: {author: studio-agent-skills}";
        const string optional = "Optional separate-mcp server for live sessions.";
        Write("first","studio-main",author + "\nversion: 1.0\ncompatibility: Works offline. " + optional +
            " Optional Live-mcp server for live sessions.\nallowed-tools: [mcp__declared__read]");
        Write("second","studio-main",author + "\nversion: 2.0");
        Write("mismatch","studio-other","metadata: {author: another-agent-skills}");
        Write("copy1","studio-mixed",author);
        Write("copy2","studio-mixed","description: " + optional,"compatibility: " + optional);
        Write("plain","studio-plain","description: " + optional, "compatibility: " + optional + "\n" + author);
        Write("bad","studio-bad","metadata: {author: [studio-agent-skills]}\ncompatibility: Optional ../../bad server for live sessions.");
        Write("long","studio-long","compatibility: Optional " + new string('x',129) + " server for live sessions.");
        Write("nested","studio-nested","metadata: {compatibility: '" + optional + "'}\nauthor: studio-agent-skills");
        Write("missing","studio-missing","version: 1");
        Write("url","studio-url","compatibility: https://example.invalid.Optional fake server for live sessions.");
        Write("conflict1","studio-art-paint",author);
        Write("conflict2","studio-art-paint","metadata: {author: studio-art-agent-skills}");
        Write("duplicate","studio-invalid",author + "\ncompatibility: " + optional + "\ncompatibility: bad");
        var scanned = InventoryScanner.Scan([fixture]);
        var samples = Catalog.Build(summary,config,diff,"""{"resources":[]}""",scanned,[fixture],result);
        var main = samples.Rows.Single(r=>r.Name=="studio-main");
        Check(main.Intake && main.Owner.Kind=="local" && main.Owner.Family=="studio-agent-skills" &&
            main.Copies.Count==2 && main.Version=="" && main.Copies.Select(c=>c.Version).Order().SequenceEqual(["1.0","2.0"]),
            "same family across versions retains local intake and individual versions");
        Check(main.Owner.OptionalServers.SequenceEqual(["Live-mcp","separate-mcp"]) &&
            main.Owner.Dependencies.SequenceEqual(["declared"]) && main.Owner.Servers.Length==0,
            "optional package server is neither an owner nor a required dependency");
        Check(main.Copies.Single(c=>c.Version=="1.0").OptionalServers?.Length==2 &&
            main.Copies.Single(c=>c.Version=="2.0").OptionalServers?.Length==0 &&
            main.Copies.Single(c=>c.Version=="2.0").Dependencies?.Length==0,
            "MCP declaration belongs to its own copy");
        Check(samples.Rows.Single(r=>r.Name=="studio-mixed").Copies.Count==2 &&
            samples.Rows.Count(r=>r.Intake)==11 && samples.Rows.Where(r=>r!=main).All(r=>
                r.Owner.Family=="" && r.Owner.OptionalServers.Length==0),
            "mixed copies, wrong author, nested keys, prose, invalid and absent metadata give no hints");
        Check(scanned.Items.Single(s=>s.Folder=="duplicate").Issues.Count>0,"invalid document rejected");
        var plain = scanned.Items.Select(s=>s with {Family="",OptionalServers=[]}).ToList();
        var unmarked = Catalog.Build(summary,config,diff,"""{"resources":[]}""",new(plain,[]),[fixture],result);
        Check(unmarked.Rows.Single(r=>r.Name=="studio-main").Id==main.Id &&
            scanned.Items.Select(Review.Fingerprint).SequenceEqual(plain.Select(Review.Fingerprint)),
            "display fields do not affect fingerprint or intake identity");
        Check(sameName.Rows.Count==3 && sameName.Rows.Single(r=>r.Intake).Owner.Dependencies.Contains("separate"),
            "independent same name and MCP stay in intake");
        var external = sameName.Rows.Single(r=>r.Owner.Kind=="plugin");
        Check(external.Owner.Version=="1.2" && external.Version=="0.1" &&
              external.Owner.Servers.Single()=="separate" && !external.Managed && !external.Intake,"package and skill version");
        Check(Library.Route("skill",external.Id,sameName)==null,"no single-skill native edit");
        var store=new Decisions(Path.Combine(temp,"settings"));
        foreach(var row in sameName.Rows.Where(r=>!r.Intake))
        {
            bool rejected=false;
            try {store.Decide(sameName,"ignore",row.Id);}
            catch(InvalidDataException){rejected=true;}
            Check(rejected,"external decision rejected");
        }
        var alias=copy with {Physical=plugin.Path, Linked=true};
        var linked=Build([alias,copy with {Path=builtin.Path,Physical=builtin.Path,Folder="built"}]);
        Check(linked.Rows.Count==2 && !linked.Rows.Any(r=>r.Intake) &&
            linked.Rows.Single(r=>r.Owner.Kind=="plugin").Copies.Count==2,"no duplicate intake via link or system folder");
        var source=copy with {Root=new("中央技能库",@"C:\pilot\src"), Path=@"C:\pilot\src\inspect",Physical=@"C:\pilot\src\inspect"};
        // A declared package, copy target and native managed entry are all required.
        string pack=Directory.CreateDirectory(Path.Combine(temp,".gemini","config","plugins","migrated-settings")).FullName;
        string folder=Directory.CreateDirectory(Path.Combine(pack,"skills")).FullName;
        string location=Directory.CreateDirectory(Path.Combine(folder,"inspect")).FullName;
        File.WriteAllText(Path.Combine(pack,"plugin.json"),"""{"name":"migrated-settings","version":"1"}""");
        File.WriteAllText(Path.Combine(location,"SKILL.md"),"---\nname: inspect\n---");
        var migrated=copy with {Root=new("ag-migrated",folder), Path=location, Physical=location};
        string two=summary.Replace("skillCount\":0","skillCount\":1").Replace("targetCount\":1","targetCount\":2");
        string rules=config.Replace("Count\":0","Count\":1").Replace("}]", "}," +
            """{"name":"ag-migrated","path":"FOLDER","mode":"copy","skillsEnabled":true}]""".Replace("FOLDER",folder.Replace('\\','/')));
        string preview=diff.Replace("[]}]","""[]},{"target":"ag-migrated","items":[]}]""");
        string resources="""{"resources":[{"name":"inspect","kind":"skill","sourcePath":"C:/pilot/src/inspect","flatName":"inspect","relPath":"inspect","disabled":false,"type":"github-subdir"}]}""";
        CatalogData Distributed(Skill value,string? settings=null)=>Catalog.Build(two,settings??rules,preview,resources,
            new([source,copy with {Linked=true,Physical=source.Path},value],[]),[root],ProviderScan.Find(temp));
        string marker=Path.Combine(folder,".skillshare-manifest.json");
        Check(Distributed(migrated).Rows.Any(r=>r.Owner.Package=="migrated-settings"),"no ownership from equal contents");
        File.WriteAllText(marker,"{\"managed\":{\"inspect\":\""+new string('a',64)+"\"}}");
        var combined=Distributed(migrated);
        var item=combined.Rows.Single(r=>r.Managed);
        Check(item.Adoption is { Kind:"distributed",Following:1 } && item.Owner.Kind=="upstream" &&
            item.Copies.Count==2 && item.Copies.Single(c=>c.PluginDistribution).Label=="受管副本" &&
            combined.Rows.All(r=>r.Owner.Package!="migrated-settings"),"single row for managed distribution");
        Check(Distributed(migrated,rules.Replace("\"copy\"","\"merge\"")).Rows.Any(r=>r.Owner.Package=="migrated-settings"),
            "copy target required");
        var delta=Distributed(migrated with {Files=[..migrated.Files,new("extra.md","abc",3)]}).Rows.Single(r=>r.Managed);
        Check(delta.Adoption?.Kind=="partial" && delta.Differences.Count>0 && delta.Copies.Any(c=>c.Attention),
            "local edits are visible");
        var generated=migrated with {Files=[..migrated.Files,new("scripts/__pycache__/test.pyc","hash",3)]};
        Check(Distributed(generated).Rows.Single(r=>r.Managed).Adoption?.Kind=="distributed","ignore generated bytecode");
        File.WriteAllText(marker,"{bad");
        Check(Distributed(migrated).Rows.Any(r=>r.Owner.Package=="migrated-settings"),"broken manifest stays external");

        var imported=Build([source with { Family="studio-agent-skills", OptionalServers=["studio-mcp"] }],"").Rows.Single(r=>r.Managed);
        Check(imported.Owner.Family=="studio-agent-skills" && imported.Owner.OptionalServers.SequenceEqual(["studio-mcp"])
            && imported.Owner.Kind=="central","imported source retains MCP display hints without changing owner");
        var central=Build([source],"").Rows.Single(r=>r.Managed);
        Check(central.Owner.Kind=="central" && central.Owner.Dependencies.Contains("separate"),"MCP dependency leaves central ownership");
        Check(Build([source],",\"type\":\"github\"").Rows.Single(r=>r.Managed).Owner.Kind=="upstream","official upstream");
        var unpacked=Build([source],",\"bundle\":\"native\"",
            """{"bundles":[{"bundle":{"name":"native"},"state":{"version":"1.0"},"installedMcps":["example"]}]}""");
        Check(unpacked.Rows.Single(r=>r.Owner.Package=="native").Owner.Servers.Single()=="example" &&
            unpacked.Rows.All(r=>!r.Intake && !r.Managed),"unpacked bundle is package-owned");
        Check(Build([source],",\"bundle\":\"native\"","bad").Rows.Single(r=>r.Owner.Package=="native").Owner.Kind=="plugin",
            "unavailable optional bundle API preserves protection");
        Check(Build([source with {Physical=plugin.Path,Linked=true}],"").Rows.Count==2,"central alias respects provider");
        string skip=diff.Replace("\"items\":[]","""
            "items":[{"kind":"skill","skill":"inspect","action":"skip","reason":"local copy (sync --force to replace)"}]
            """);
        var collision=Build([source with {Dependencies=[]},copy],",\"bundle\":\"native\"",null,skip);
        bool separate=collision.Rows.Count(r=>r.Intake)==1 &&
            collision.Rows.Single(r=>r.Intake).Owner.Dependencies.Contains("separate") &&
            collision.Rows.Single(r=>r.Owner.Package=="native").Owner.Dependencies.Length==0;
        var broken=Path.Combine(temp,".codex","plugins","cache","market","broken","1");
        var pkg=Directory.CreateDirectory(Path.Combine(broken,"skills","inspect")).FullName;
        File.WriteAllText(Path.Combine(pkg,"SKILL.md"),"---\nname: inspect\n---");
        Directory.CreateDirectory(Path.Combine(broken,".codex-plugin"));
        File.WriteAllText(Path.Combine(broken,".codex-plugin","plugin.json"),"{bad");
        var entry=Directory.CreateDirectory(Path.Combine(temp,"installed")).FullName;
        ScanTests.Junction(entry,"inspect",Path.GetRelativePath(entry,pkg));
        try
        {
            var brokenLink=InventoryScanner.Read(new("Codex",entry),Path.Combine(entry,"inspect"));
            var client=new CatalogAgent("a","Codex","codex",entry,"merge",true,false);
            var physical=new ProviderCatalog(ProviderScan.Find(temp),[client]);
            bool protectedLink=physical.Reserve(brokenLink,client) &&
                physical.Rows().All(r=>!r.Intake && !r.Managed) && physical.Rows().Any();
            Console.WriteLine($"independent skip {separate}, broken-link protected {protectedLink}");
            Check(separate && protectedLink,"independent skip and broken package link");
        }
        finally {Directory.Delete(Path.Combine(entry,"inspect"));}
        static Task<string> Timeout() => Task.FromCanceled<string>(new CancellationToken(true));
        Check(OfficialServer.OptionalBundles(Timeout,default,default).GetAwaiter().GetResult()==null, "optional timeout");
        bool cancelled=false;
        try { OfficialServer.OptionalBundles(Timeout,new CancellationToken(true),default).GetAwaiter().GetResult(); }
        catch(OperationCanceledException) { cancelled=true; }
        Check(cancelled,"explicit cancellation is not a timeout");
        Console.WriteLine($"Ownership OK ({count} checks)");
    }
}
