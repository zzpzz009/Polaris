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
