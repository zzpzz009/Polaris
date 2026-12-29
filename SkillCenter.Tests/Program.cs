using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;

namespace SkillCenter;
internal static class Program
{
    static void Check(bool success,string detail)
    {
        if(!success)throw new InvalidOperationException(detail);
        Console.WriteLine("OK "+detail);
    }

    [STAThread]
    static int Main(string[] args)
    {
        var temp=Directory.CreateTempSubdirectory("center-test-").FullName;
        string New(string name)=>Directory.CreateDirectory(Path.Combine(temp,name)).FullName;
        try{
            if(args.Length==2 && args[0]=="--probe"){
                var report=SkillshareProbe.CheckAsync(args[1]).GetAwaiter().GetResult();
                Console.WriteLine(report);
                return report.Contains("停用")?1:0;
            }
            if(args.Length==2 && args[0]=="--inventory"){
                var scan=InventoryScanner.Scan(InventoryScanner.Defaults(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
                if(scan.Items.Count==0)throw new InvalidOperationException("empty inventory");
                using var output=new FileStream(args[1],FileMode.CreateNew);
                JsonSerializer.Serialize(output,scan);
                return 0;
            }
            var origin=new Uri("http://127.0.0.1:19427/");
            Check(CenterWindow.LocalPage(origin,"http://127.0.0.1:19427/sync?mode=light"),"official loopback UI");
            foreach(var bad in new[]{"http://127.0.0.1:19428/","https://127.0.0.1:19427/",
                "http://127.0.0.1:19427@invalid.example/","http://user@127.0.0.1:19427/","file:///C:/test","about:blank"})
                Check(!CenterWindow.LocalPage(origin,bad),"reject navigation "+bad);
            using(var theme=JsonDocument.Parse(typeof(CenterWindow).Assembly.GetManifestResourceStream("PolarisTheme")!))
                Check(theme.RootElement.GetProperty("v").GetInt32()==1 &&
                    theme.RootElement.GetProperty("base").GetString()=="clean" &&
                    theme.RootElement.GetProperty("accent").GetString()=="#1d5dbf","embedded Polaris theme");
            ScanTests.Run(New("scan"));
            LedgerTests.Run(New("ledger"));
            ProbeTests.Run(New("probe"));
            SyncSnapshotTests.Run();
            CatalogTests.Run();
            VersionTests.Run(New("versions"));
            LibraryTests.Run(temp);
            ProviderScanTests.Run(New("providers"));
            OwnershipTests.Run(New("ownership"));
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            var outcome=1;
            app.Startup+=async (_,_)=>{
                try{
                    await LibraryCountTests.Run(temp).WaitAsync(TimeSpan.FromSeconds(25));
                    await RunUi(temp,args);
                    outcome=0;
                }catch(Exception e){Console.Error.WriteLine(e);}
                finally{app.Shutdown();}
            };
            app.Run();
            if(outcome==0)Console.WriteLine("SKILL CENTER PASS");
            return outcome;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        finally{Directory.Delete(temp,true);}
    }

    sealed class AfterRead(SynchronizationContext ui,Action restore,int pending=1):SynchronizationContext
    {
        public bool Restored {get;private set;}
        public override void Post(SendOrPostCallback d,object? state) => ui.Post(_=>{
            if(!Restored && --pending==0){restore();Restored=true;}
            d(state);
        },null);
    }

    static async Task RunUi(string temp,string[] args)
    {
        var roots=InventoryScanner.Defaults(temp).Take(5).ToList();
        string Package(string path,string? file,string body="text"){
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path,"SKILL.md"),$"---\nname: build-demo\ndescription: 生成技术文档并检查各客户端专用脚本\nversion: 1.0\n---\n{body}");
            if(file!=null)File.WriteAllText(Path.Combine(path,file),"untouched");
            return path;
        }
        foreach(var root in roots)Package(Path.Combine(root.Directory,"build-demo"),root.Agent+".cmd");
        Package(Path.Combine(roots[1].Directory,"unrelated"),null,"another");
        var other=Path.Combine(roots[1].Directory,"unrelated","SKILL.md");
        File.WriteAllText(other,File.ReadAllText(other).Replace("build-demo","unrelated"));
        var sample=InventoryScanner.Scan([roots[0],new Root("其他",Path.Combine(roots[0].Directory,"build-demo"))]);
        Check(sample.Items.Count==1,"overlap preserves one physical entrance per path");
        Skill snapshot=sample.Items.Single();
        Skill lower=snapshot with {Files=[..snapshot.Files,new("asset/icon.svg","a",1)]};
        Skill upper=snapshot with {Files=[..snapshot.Files,new("asset/Icon.svg","a",1)]};
        Check(Review.Compare(lower,upper,null,[lower,upper],false).Changes.Any(c=>c.Action!="相同"),
            "case-only differences never silently equated");
        Skill ambiguous=lower with {Files=[..lower.Files,new("asset/Icon.svg","b",1)]};
        Check(Review.Compare(ambiguous,upper,null,[ambiguous,upper],false).Changes.Count>0,"case-sensitive folders remain comparable");
        var local=lower with {Files=[..lower.Files,new("scripts/run.ps1","mine",4)]};
        var original=lower with {Files=[..lower.Files,new("scripts/run.ps1","old",3)]};
        var merge=Review.Compare(local,original,original,[local],true);
        Check(merge.Changes.Any(c=>c.File=="scripts/run.ps1" && c.Action=="保留本地"),"only target changed");
        Check(Review.Compare(local,original,original with {Name="other"},[local],true).Changes.Count==0,
            "wrong baseline cannot be used to infer local edits");
        Check(Review.Compare(upper,lower,null,[upper],true).Changes.Count==0,"case collision blocks preview");
        var next=Package(Path.Combine(temp,"next"),null,"version two");
        var prior=Package(Path.Combine(temp,"prior"),"共享.cmd");
        var data=Path.Combine(temp,"local-data");
        var sync=SyncSnapshot.Parse(
            JsonSerializer.Serialize(new{isProjectMode=false,source=Path.Combine(temp,"central"),skillCount=1,targetCount=2}),
            JsonSerializer.Serialize(new{sourceSkillCount=1,targets=roots.Take(2).Select((r,i)=>
                new{name="target"+i,path=r.Directory,mode="merge",skillsEnabled=true})}),
            """
            {"diffs":[
                {"target":"target0","items":[{"kind":"skill","skill":"build-demo","action":"skip","reason":"local copy (sync --force to replace)"}]},
                {"target":"target1","items":[{"kind":"skill","skill":"build-demo","action":"prune","reason":"orphan copy"}]}
            ],"folder_conflicts":[]}
            """);
        Func<Task<SyncSnapshot>> read=()=>Task.FromResult(sync);
        MainWindow win=new(roots,data,_=>read()){WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000,
            ShowActivated=false,ShowInTaskbar=false};
        win.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await win.Ready;
        Check(win.Results.Items.Count==6 && win.Agents.Items.Count==6,"five roots and separate package");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture("inventory");
        win.Search.Text="build-demo";
        Check(win.Results.Items.Count==5,"search preserves five copies");
        win.Filter.SelectedIndex=2;
        Check(win.Results.Items.Count==5,"detect equal body and different scripts");
        win.Agents.SelectedIndex=1;
        Check(win.Results.Items.Count==1 && win.Peers.Items.Count==4,"filter does not hide comparison peers");
        var current=((Listing)win.Results.SelectedItem).Item;
        Check(win.Files.Items.Count==2 && win.PairTable.Items.Count==3,"entire tree and both unique scripts");
        Check(win.Evidence.Text.Contains("未验证") && !win.Evidence.Text.Contains("已核实实际调用"),"no invented client success");
        Check(win.ImpactTab.IsSelected && win.SyncSummary.Text.Contains("已配置 2 个目标") &&
            win.SyncGuidance.Text.Contains("附带文件不同"),"sync impact is the landing view");
        var impact=win.ImpactRows.Items.Cast<ImpactRow>().ToList();
        Check(impact.Count==5 && impact[0].Current && impact[0].Advice.Label=="保留本地副本" &&
            impact.Count(r=>r.Advice.Label=="未列为目标")==3,"filtered inventory still explains all five entries");
        var risk=impact.Single(r=>r.Advice.Label=="可能移除");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
        var container=win.ImpactRows.ItemContainerGenerator.ContainerFromItem(risk);
        static System.Windows.Controls.Button? FindCompare(DependencyObject parent){
            if(parent is System.Windows.Controls.Button b)return b;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                if(FindCompare(VisualTreeHelper.GetChild(parent,i)) is {} result)return result;
            return null;
        }
        var compare=FindCompare(container)!;
        compare.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(win.CompareTab.IsSelected && win.Peers.SelectedItem is Listing peer && peer.Item==risk.Item &&
            win.PairTable.Items.Count==3,"impact button opens the exact matching peer");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture("compare");
        win.InvalidateSync();
        Check(win.ImpactRows.Items.Cast<ImpactRow>().All(r=>r.Advice.Label=="未核实"),
            "official write or disconnect clears previous advice");
        read=()=>Task.FromException<SyncSnapshot>(new InvalidDataException());
        await win.Reload();
        Check(win.SyncSummary.Text.Contains("同步状态未核实") && win.Files.Items.Count==2 &&
            win.PairTable.Items.Count==3,"local comparison survives incompatible API");
        var pending=new TaskCompletionSource<SyncSnapshot>();
        read=()=>pending.Task;
        var reload=win.Reload();
        for(int i=0;i<100 && !win.Results.IsEnabled;i++)await Task.Delay(20);
        Check(win.Results.IsEnabled && win.PairTable.Items.Count==3 && win.SyncSummary.Text.Contains("正在核对"),
            "slow official API does not block local comparison");
        win.InvalidateSync();
        pending.SetResult(sync);
        await reload;
        Check(win.SyncSummary.Text.Contains("同步状态未核实"),"write invalidates an in-flight snapshot");
        read=()=>Task.FromResult(sync);
        await win.Reload();
        Check(win.ImpactRows.Items.Cast<ImpactRow>().Any(r=>r.Advice.Label=="可能移除"),
            "rescan restores official advice");
        win.PreviewTab.IsSelected=true;
        await win.CompareAsync(next,null);
        var changes=win.PreviewTable.Items.Cast<Change>().ToList();
        Check(changes.Any(c=>c.Action=="保留待核" && c.File=="共享.cmd") &&
            changes.Any(c=>c.Action=="替换" && c.File=="SKILL.md") &&
            win.PreviewInfo.Text.Contains("缺少"),"no baseline and unique script protected");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture("preview");
        using(var locked=new FileStream(Path.Combine(next,"incomplete.txt"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
            await win.CompareAsync(next,prior);
            Check(win.PreviewTable.Items.Count==0 && win.PreviewInfo.Text.Contains("不完整"),"partial candidate blocks plan");
        }
        File.Delete(Path.Combine(next,"incomplete.txt"));
        using(var locked=new FileStream(Path.Combine(prior,"incomplete.txt"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
            await win.CompareAsync(next,prior);
            Check(win.PreviewTable.Items.Count==0 && win.PreviewInfo.Text.Contains("不完整"),"partial baseline blocks plan");
        }
        File.Delete(Path.Combine(prior,"incomplete.txt"));
        string neighbor=Path.Combine(roots[1].Directory,"build-demo","peer.asset");
        File.WriteAllText(neighbor,"changed");
        await win.CompareAsync(next,prior);
        Check(win.PreviewTable.Items.Count==0 && win.PreviewInfo.Text.Contains("重新扫描"),"peer changes invalidate analysis");
        File.Delete(neighbor);
        var script=Path.Combine(current.Path,"共享.cmd");
        File.WriteAllText(script,"private");
        await win.CompareAsync(next,prior);
        Check(win.PreviewTable.Items.Count==0 && win.PreviewInfo.Text.Contains("重新扫描"),"stale inventory invalidates preview");
        await win.Reload();
        await win.CompareAsync(next,prior);
        Check(win.PreviewTable.Items.Cast<Change>().Any(c=>c.Action=="冲突" && c.File=="共享.cmd"),"target edit versus upstream deletion");
        Check(File.ReadAllText(script)=="private" && !File.Exists(Path.Combine(next,"共享.cmd")),"preview leaves both directories unchanged");
        var failures=new List<string>();
        void Regression(bool ok,string name){
            Console.WriteLine((ok?"OK ":"FAIL ")+name);
            if(!ok)failures.Add(name);
        }
        bool Blocked(string why)=>win.PreviewTable.Items.Count==0 && win.PreviewInfo.Text.Contains(why);
        var baseScript=Path.Combine(prior,"共享.cmd");
        File.WriteAllText(baseScript,"private");
        await win.CompareAsync(next,prior);
        Regression(Blocked("基准"),"baseline changed on recheck stops old plan");
        await win.CompareAsync(next,prior);
        Regression(Blocked("基准"),"repeated recheck cannot accept changed baseline");
        await win.Reload();
        await win.CompareAsync(next,prior);
        Check(win.PreviewTable.Items.Count>0,"new selection captures new snapshot");
        File.WriteAllText(Path.Combine(next,"new.txt"),"after");
        await win.CompareAsync(next,prior);
        Regression(Blocked("候选"),"candidate changed on recheck stops old plan");
        File.Delete(Path.Combine(next,"new.txt"));
        win.Filter.SelectedIndex=0;
        var lockedPeer=Path.Combine(roots[1].Directory,"build-demo","SKILL.md");
        using(var held=File.Open(lockedPeer,FileMode.Open,FileAccess.Read,FileShare.None)){
            await win.Reload();
            await win.CompareAsync(next,null);
            Regression(Blocked("不完整"),"peer locked before first scan blocks preview");
        }
        await win.Reload();
        await win.CompareAsync(next,null);
        Check(win.PreviewTable.Items.Count>0,"unlocked peer restores preview after scan");
        Regression(Review.Compare(local,original,null,[local],true).Changes.Any(c=>
            c.File=="scripts/run.ps1" && c.Action=="保留待核"),"no baseline never assumes equal-path scripts replaceable");
        foreach(var path in new[]{"scripts/backup.ps1","run.bat","scripts/custom","bin/opaque"}){
            var before=lower with {Files=[..lower.Files,new(path,"v1",2)]};
            var after=lower with {Files=[..lower.Files,new(path,"v2",2)]};
            Regression(Review.Compare(before,after,null,[before],true).Changes.Any(c=>
                c.File==path && c.Action=="保留待核"),"protect changed file without baseline "+path);
        }
        Skill Dual(string hash)=>snapshot with {Files=[new("SKILL.MD","same",4),new("SKILL.md",hash,4)]};
        Regression(Review.Classify(Dual("mine"),[Dual("mine"),Dual("next") with {Physical="other"}])=="读取不全",
            "ambiguous manifest cannot be classified by first match");
        var nested=Directory.CreateDirectory(Path.Combine(roots[1].Directory,"group")).FullName;
        ScanTests.Junction(nested,"alias","..\\build-demo");
        try{
            await win.Reload();
            await win.CompareAsync(next,null);
            Regression(Blocked("不完整"),"nested linked peer blocks incomplete preview");
        }finally{Directory.Delete(Path.Combine(nested,"alias"));Directory.Delete(nested);}
        await win.Reload();
        using(var held=File.Open(Path.Combine(prior,"SKILL.md"),FileMode.Open,FileAccess.Read,FileShare.None)){
            await win.CompareAsync(next,prior);
            Check(win.PreviewTable.Items.Count==0,"locked baseline blocks initial comparison");
        }
        File.WriteAllText(Path.Combine(next,"new.txt"),"after");
        await win.CompareAsync(next,prior);
        Regression(Blocked("候选"),"candidate captured even when baseline was locked");
        File.Delete(Path.Combine(next,"new.txt"));
        await win.Reload();
        Skill Extra(string file)=>snapshot with {Files=[..snapshot.Files,new(file,"file",4)]};
        foreach(var (a,b) in new[]{("bin","bin/run.cmd"),("bin/run.cmd","bin"),("bin","BIN/a/b"),("a/B","a/b/x")}){
            var mixed=Review.Compare(Extra(a),Extra(b),snapshot,[Extra(a)],true);
            Regression(mixed.Changes.Count==0 && mixed.Alerts.Any(x=>x.Contains("冲突")),"block file/folder conflict "+a+" vs "+b);
        }
        var separate=Review.Compare(Extra("bin/local"),Extra("bin/extra"),snapshot,[Extra("bin/local")],true);
        Regression(separate.Changes.Any(x=>x.Action=="新增") && separate.Changes.Any(x=>x.Action=="保留本地"),
            "different files in one directory are valid");
        var opaque=Extra("bin/opaque");
        Regression(Review.Compare(opaque,snapshot,opaque,[opaque],true).Changes.Any(c=>
            c.File=="bin/opaque" && c.Action=="保留待核" && c.Note.Contains("删除")),"protect removal regardless of file type");
        var group=Package(Path.Combine(temp,"external","build-demo"),"hidden.cmd");
        ScanTests.Junction(roots[1].Directory,"group","..\\..\\external");
        try{
            await win.Reload();
            await win.CompareAsync(next,null);
            Regression(Blocked("不完整"),"top level linked group blocks incomplete preview");
            File.WriteAllText(Path.Combine(group,"hidden.cmd"),"modified");
            await win.CompareAsync(next,null);
            Regression(Blocked("不完整"),"hidden script change cannot produce a plan");
        }finally{Directory.Delete(Path.Combine(roots[1].Directory,"group"));}
        await win.Reload();
        await win.CompareAsync(next,null);
        Check(win.PreviewTable.Items.Count>0,"removing linked group then rescanning restores preview");
        win.Filter.SelectedIndex=0;
        var bin=Path.Combine(current.Path,"bin");
        var targetBin=Path.Combine(next,"bin");
        File.WriteAllText(targetBin,"file");
        await win.Reload();
        await win.CompareAsync(next,null);
        Check(win.PreviewTable.Items.Count>0,"file addition without directory is valid");
        Directory.CreateDirectory(bin);
        await win.CompareAsync(next,null);
        Regression(Blocked("重新扫描"),"new empty folder invalidates active preview");
        await win.Reload();
        await win.CompareAsync(next,null);
        Regression(Blocked("冲突"),"empty folder vs incoming file");
        Directory.Delete(bin);
        File.Delete(targetBin);
        File.WriteAllText(bin,"file");
        Directory.CreateDirectory(targetBin);
        await win.Reload();
        await win.CompareAsync(next,null);
        Regression(Blocked("冲突"),"existing file vs incoming empty folder");
        Directory.Delete(targetBin);
        File.Delete(bin);
        var normal=File.ReadAllText(other);
        File.WriteAllText(other,"---\n#"+new string('a',65527)+"\n---extra: 1\nname: build-demo\n---\n");
        await win.Reload();
        await win.CompareAsync(next,null);
        Regression(Blocked("不完整"),"metadata cap never invents a closing delimiter");
        File.WriteAllText(other,normal+new string('b',68000));
        await win.Reload();
        await win.CompareAsync(next,null);
        Check(win.PreviewTable.Items.Count>0,"complete metadata with large body still works");
        string Duo(int root){
            var path=Package(Path.Combine(roots[root].Directory,"client-duo"),"tool"+root+".cmd");
            var manifest=Path.Combine(path,"SKILL.md");
            File.WriteAllText(manifest,File.ReadAllText(manifest).Replace("build-demo","client-duo"));
            return manifest;
        }
        Duo(0);
        string second=Duo(1);
        win.Search.Text="client-duo";
        using(var held=File.Open(second,FileMode.Open,FileAccess.Read,FileShare.None)){
            await win.Reload();
            Regression(win.Results.SelectedItem is Listing {State:"读取不全"},"locked twin cannot imply a unique package");
        }
        await win.Reload();
        Check(win.Results.SelectedItem is Listing {State:"同文异包"},"unlocked twin restores comparison");
        win.Search.Text="build-demo";
        var sameText=snapshot with {Directories=["blank"]};
        Regression(Review.Compare(sameText,snapshot,null,[sameText,snapshot],false).Changes.Any(
            x=>x.File=="blank/" && x.Action=="仅当前"),"empty folder difference is visible");
        File.WriteAllText(other,"---\ndescription: "+new string('a',66000)+"\nname: build-demo\n---\n");
        await win.Reload();
        await win.CompareAsync(next,null);
        Regression(Blocked("不完整"),"truncated metadata hides possible peer");
        var hiddenFile=Path.Combine(Path.GetDirectoryName(other)!,"peer.cmd");
        File.WriteAllText(hiddenFile,"changed");
        await win.CompareAsync(next,null);
        Regression(Blocked("不完整"),"hidden peer script change blocks preview");
        File.Delete(hiddenFile);
        File.WriteAllText(other,normal.Replace("unrelated","build-demo"));
        await win.Reload();
        await win.CompareAsync(next,null);
        Check(win.PreviewTable.Items.Count>0 && win.Peers.Items.Count==5,"restoring peer metadata recovers comparison");
        File.WriteAllText(other,normal);
        await win.Reload();
        string Quoted(int index,string name,string text){
            string path=Package(Path.Combine(roots[index].Directory,name),"unique"+index+".cmd");
            File.WriteAllText(Path.Combine(path,"SKILL.md"),"---\nname: "+text+"\n---\n");
            return path;
        }
        var qa=Quoted(0,"qa","'client-comment'");
        var qb=Quoted(1,"qb","'client-comment' # '旧版'");
        await win.Reload();
        win.Search.Text="client-comment";
        Regression(win.Peers.Items.Count==1 && win.PairTable.Items.Cast<Change>().Count(x=>x.File.EndsWith(".cmd"))==2,
            "quoted comments do not split paired skills");
        win.Client.Text="client-one";win.Level.SelectedIndex=1;win.Proof.Text="saved for first";
        win.Record.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        win.Search.Text="build-demo";
        win.Proof.Text="second draft";
        for(int i=0;i<200 && !win.Record.IsEnabled;i++)await Task.Delay(20);
        var switched=new Ledger(data);
        switched.Load();
        Regression(switched.Items.Count==1 && switched.Items.Single().Path==qa && win.Proof.Text=="second draft",
            "saving during selection change commits only the original record");
        var protectedDir=Package(Path.Combine(temp,"protected"),"check.ps1");
        ScanTests.Junction(temp,"alias-data","protected");
        try{
            var pkg=InventoryScanner.Read(new("protected",protectedDir),protectedDir);
            foreach(var dir in new[]{protectedDir,Path.Combine(temp,"alias-data","records"),Path.Combine(protectedDir,"nested")}){
                var blocked=false;
                try{new Ledger(dir).Save(pkg,"client",1,"no-write");}
                catch(IOException){blocked=true;}
                Regression(blocked,"refuse record storage inside a package "+Path.GetFileName(dir));
            }
            Regression(!Directory.EnumerateDirectories(protectedDir).Any() &&
                Directory.GetFiles(protectedDir).Length==2,"no lock or observation file inside package");
        }finally{Directory.Delete(Path.Combine(temp,"alias-data"));}
        string Folded(string path,string name,string payload){
            Package(path,"start.cmd");
            File.WriteAllText(Path.Combine(path,"SKILL.md"),"---\nname: >- # 说明\n  "+name+"\n---\n");
            File.WriteAllText(Path.Combine(path,"start.cmd"),payload);
            return path;
        }
        Folded(Path.Combine(roots[0].Directory,"grouped-a"),"alpha","old");
        Folded(Path.Combine(roots[1].Directory,"grouped-b"),"alpha","custom");
        var newFile=Folded(Path.Combine(temp,"proposal"),"alpha","new");
        var oldFile=Folded(Path.Combine(temp,"previous"),"beta","old");
        win.Search.Text="grouped-a";
        await win.Reload();
        Regression(win.TitleText.Text=="alpha" && win.Peers.Items.Count==1,"folded name with header comment groups correctly");
        await win.CompareAsync(newFile,oldFile);
        Regression(Blocked("基准名称"),"mismatched folded baseline blocks preview");
        await win.CompareAsync(newFile,null);
        Check(win.PreviewTable.Items.Count>0,"folded name usable in clean comparison");
        var dummy=Path.Combine(temp,"skillshare.exe");
        File.WriteAllText(dummy,"not executable");
        var tmp=Environment.GetEnvironmentVariable("TMP");
        var tempVar=Environment.GetEnvironmentVariable("TEMP");
        ScanTests.Junction(temp,"alias-temp","protected");
        try{
            foreach(var dir in new[]{protectedDir,Path.Combine(temp,"alias-temp")}){
                int writes=0;
                using var monitor=new FileSystemWatcher(protectedDir){IncludeSubdirectories=true};
                monitor.Created+=(_,_)=>Interlocked.Increment(ref writes);
                monitor.EnableRaisingEvents=true;
                string result;
                try{
                    Environment.SetEnvironmentVariable("TMP",dir);
                    Environment.SetEnvironmentVariable("TEMP",dir);
                    result=await SkillshareProbe.CheckAsync(dummy);
                }finally{
                    Environment.SetEnvironmentVariable("TMP",tmp);
                    Environment.SetEnvironmentVariable("TEMP",tempVar);
                }
                await Task.Delay(150);
                Regression(writes==0 && result.Contains("临时目录"),"no temporary writes to "+Path.GetFileName(dir)+" observed="+writes);
            }
        }finally{Directory.Delete(Path.Combine(temp,"alias-temp"));}
        win.Search.Text="build-demo";
        string Keyed(string parent,string name,string payload){
            string folder=Path.Combine(parent,"demo");
            Package(folder,"start.cmd");
            File.WriteAllText(Path.Combine(folder,"SKILL.md"),"---\n\"name\": "+name+"\n---\n");
            File.WriteAllText(Path.Combine(folder,"start.cmd"),payload);
            return folder;
        }
        Keyed(roots[0].Directory,"keyed","A");
        var badBase=Keyed(Path.Combine(temp,"badbase"),"wrong","A");
        var goodBase=Keyed(Path.Combine(temp,"goodbase"),"keyed","A");
        var keyedProposal=Keyed(Path.Combine(temp,"keyed"),"keyed","B");
        win.Search.Text=Path.Combine(roots[0].Directory,"demo");
        await win.Reload();
        await win.CompareAsync(keyedProposal,badBase);
        Regression(Blocked("基准名称"),"quoted name keys reject unrelated same-folder baseline");
        await win.CompareAsync(keyedProposal,goodBase);
        Check(win.PreviewTable.Items.Count>0,"same named quoted baseline works");
        string low=Quoted(0,"low-comment",">-\n  shared-alpha\n # 旧版");
        Quoted(1,"low-plain","shared-alpha");
        win.Search.Text=low;
        await win.Reload();
        Regression(win.TitleText.Text=="shared-alpha" && win.Peers.Items.Count==1 &&
            win.PairTable.Items.Cast<Change>().Count(c=>c.File.EndsWith(".cmd"))==2,
            "low indentation comments must not change the folded name");
        Regression(Review.Compare(snapshot with {Name=""},snapshot,snapshot with {Name=""},[snapshot],true).Changes.Count==0,
            "unknown name never accepted as baseline");
        win.Search.Text="build-demo";
        Regression(Review.Compare(snapshot,snapshot,snapshot with {Name=""},[snapshot],true).Changes.Count==0,
            "unknown baseline alone cannot authorize preview");
        Regression(Review.Compare(snapshot,snapshot with {Name="other"},snapshot,[snapshot],true).Changes.Count==0,
            "different candidate alone cannot authorize preview");
        var continued=Keyed(Path.Combine(temp,"continued"),"keyed\n  beta","A");
        win.Search.Text=Path.Combine(roots[0].Directory,"demo");
        await win.Reload();
        await win.CompareAsync(keyedProposal,continued);
        Regression(Blocked("基准"),"plain continuation cannot identify wrong baseline");
        void InvalidName(string dir,byte bad) => File.WriteAllBytes(Path.Combine(dir,"SKILL.md"),
            [..System.Text.Encoding.UTF8.GetBytes("---\nname: bad"),bad,..System.Text.Encoding.UTF8.GetBytes("\n---\n")]);
        InvalidName(Path.Combine(roots[0].Directory,"demo"),0xff);
        InvalidName(keyedProposal,0xfe);
        await win.Reload();
        await win.CompareAsync(keyedProposal,null);
        Regression(Blocked("不完整"),"invalid UTF-8 bytes must not merge distinct names");
        Keyed(roots[0].Directory,"中文技能","A");
        Keyed(Path.Combine(temp,"keyed"),"中文技能","B");
        await win.Reload();
        await win.CompareAsync(keyedProposal,null);
        Regression(win.PreviewTable.Items.Count>0 && win.TitleText.Text=="中文技能","valid UTF-8 after repair");
        string fileToCheck=Path.Combine(keyedProposal,"SKILL.md");
        byte[] prefix=File.ReadAllBytes(fileToCheck);
        foreach (int padding in new[]{0,65536})
        {
            File.WriteAllBytes(fileToCheck,[..prefix,..System.Text.Encoding.ASCII.GetBytes(new string('a',padding)),0xff,..System.Text.Encoding.ASCII.GetBytes(new string('a',65536))]);
            await win.Reload();
            await win.CompareAsync(keyedProposal,null);
            Regression(win.PreviewTable.Items.Count==0 && win.PreviewInfo.Text.Contains("不完整"),
                "reject bad UTF-8 inside long unbroken body offset "+(prefix.Length+padding));
        }
        byte[] body=System.Text.Encoding.UTF8.GetBytes(new string('x',65535-prefix.Length)+"中"+new string('y',65536));
        File.WriteAllBytes(fileToCheck,[..prefix,..body]);
        await win.Reload();
        await win.CompareAsync(keyedProposal,null);
        Regression(win.PreviewTable.Items.Count>0,"valid Chinese scalar crosses buffer in long body");
        File.WriteAllBytes(fileToCheck,[..prefix,..body,0xe4]);
        await win.Reload();
        await win.CompareAsync(keyedProposal,null);
        Regression(Blocked("不完整"),"reject unfinished UTF-8 at EOF");
        foreach(string value in new[]{"null","~","Null","NULL"})
        {
            Keyed(roots[0].Directory,"'"+value+"'","A");
            Keyed(Path.Combine(temp,"keyed"),"'"+value+"'","B");
            var nullBase=Keyed(Path.Combine(temp,"nullable"),value,"A");
            await win.Reload();
            await win.CompareAsync(keyedProposal,nullBase);
            Regression(win.PreviewTable.Items.Count==0,"reject YAML null baseline "+value);
            Keyed(Path.Combine(temp,"nullable"),"'"+value+"'","A");
            await win.Reload();
            await win.CompareAsync(keyedProposal,nullBase);
            Regression(win.PreviewTable.Items.Count>0,"quoted name remains text "+value);
        }
        Keyed(roots[0].Directory,"verified","A");
        Keyed(Path.Combine(temp,"keyed"),"verified","B");
        foreach (var extra in new[]{"{k: 1, k: 2}", "[{keys: [{k: 1, k: 2}]}]", "{k: 1, z: 2}"})
        {
            bool valid=extra.Contains("z:");
            File.WriteAllText(fileToCheck,"---\nname: verified\nextra: "+extra+"\n---\n");
            await win.Reload();
            var isolated=InventoryScanner.Scan([new Root("test",keyedProposal)]);
            await win.CompareAsync(keyedProposal,null);
            Regression(isolated.Incomplete!=valid && (valid ? win.PreviewTable.Items.Count>0 : Blocked("不完整")),
                "validate nested mapping "+extra);
        }
        var realNotes=Path.Combine(temp,"actual","notes");
        new Ledger(realNotes).Save(snapshot,"client",2,"test");
        var ordinary=new Ledger(realNotes);
        ordinary.Load();
        Regression(ordinary.Error==null && ordinary.Items.Single().Describe(snapshot).Contains("已核实实际调用"),
            "ordinary record load");
        ScanTests.Junction(temp,"notes-link","actual");
        try{
            var redirected=new Ledger(Path.Combine(temp,"notes-link","notes"));
            redirected.Load();
            Regression(redirected.Error!=null && redirected.Items.Count==0,
                "refuse matching record via redirected ancestor");
        }finally{Directory.Delete(Path.Combine(temp,"notes-link"));}
        string overlapRoot=Path.Combine(temp,"overlap");
        var originalDir=Keyed(Path.Combine(overlapRoot,"inner"),"verified","A");
        var overlapScript=Path.Combine(originalDir,"start.cmd");
        Root inner=new("inner",Path.Combine(overlapRoot,"inner")), outer=new("outer",overlapRoot);
        IEnumerable<Root> Repeat(string action){
            yield return inner;
            var manifest=Path.Combine(originalDir,"SKILL.md");
            var bytes=File.ReadAllBytes(manifest);
            string parked=Path.Combine(temp,"parked");
            if(action=="move")Directory.Move(originalDir,parked);
            if(action=="missing")File.Delete(manifest);
            if(action=="change")File.WriteAllText(overlapScript,"C");
            using var guard=action=="lock"?File.Open(overlapScript,FileMode.Open,FileAccess.Read,FileShare.None):null;
            try{yield return outer;}
            finally{if(action=="move")Directory.Move(parked,originalDir);if(action=="missing")File.WriteAllBytes(manifest,bytes);if(action=="change")File.WriteAllText(overlapScript,"A");}
        }
        foreach(var action in new[]{"change","lock","missing","move","stable"}){
            var twice=InventoryScanner.Scan(Repeat(action));
            bool stable=action=="stable";
            var found=twice.Items.Single();
            Regression(twice.Incomplete!=stable && (stable ? found.Issues.Count==0 :
                Review.Classify(found,[found])=="读取不全"),"overlap read "+action);
        }
        string parentTree=Path.Combine(temp,"hierarchy");
        string testGroup=Path.Combine(parentTree,"testGroup");
        var deeper=Keyed(Path.Combine(testGroup,"inner"),"verified","A");
        IEnumerable<Root> RenameAncestor(bool rename){
            yield return new("deep",Path.GetDirectoryName(deeper)!);
            if(rename)Directory.Move(testGroup,testGroup+"-moved");
            try{yield return new("top",parentTree);}
            finally{if(rename)Directory.Move(testGroup+"-moved",testGroup);}
        }
        var renamed=InventoryScanner.Scan(RenameAncestor(true));
        Regression(renamed.Incomplete && renamed.Items.Any(x=>x.Path==deeper && x.Issues.Count>0),
            "renamed grandparent invalidates earlier entrance");
        Regression(InventoryScanner.Scan(RenameAncestor(false)) is {Incomplete:false,Items.Count:1},
            "stable grandparent after restore");
        var addedManifest=Path.Combine(testGroup,"SKILL.md");
        IEnumerable<Root> LateManifest(){
            yield return new("testGroup",testGroup);
            // While the root sequence is still active, change the just-enumerated testGroup.
            File.WriteAllText(addedManifest,"---\nname: parent\n---\n");
        }
        try{
            var late=InventoryScanner.Scan(LateManifest());
            Regression(late.Incomplete,"manifest added to a testGroup before scan finishes");
        }finally{File.Delete(addedManifest);}
        Regression(!InventoryScanner.Scan([new("testGroup",testGroup)]).Incomplete,"ordinary testGroup restored");
        var twin=new MainWindow([inner,outer],Path.Combine(temp,"twin-notes")){
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000,ShowActivated=false,ShowInTaskbar=false};
        twin.Show();
        try{
            await twin.Ready;
            await twin.CompareAsync(keyedProposal,null);
            Regression(twin.Results.Items.Count==1 && twin.PreviewTable.Items.Count>0,"stable overlap WPF preview");
            File.WriteAllText(overlapScript,"C");
            await twin.CompareAsync(keyedProposal,null);
            Regression(twin.PreviewTable.Items.Count==0 && twin.PreviewInfo.Text.Contains("重新扫描"),"changed overlap WPF recheck");
            File.WriteAllText(overlapScript,"A");
            using(File.Open(overlapScript,FileMode.Open,FileAccess.Read,FileShare.None)){
                await twin.CompareAsync(keyedProposal,null);
                Regression(twin.PreviewTable.Items.Count==0 && twin.PreviewInfo.Text.Contains("重新扫描"),"locked overlap WPF recheck");
            }
            await twin.Reload();
            await twin.CompareAsync(keyedProposal,null);
            Regression(twin.PreviewTable.Items.Count>0,"recovered overlap WPF preview");
            await twin.Reload();
            await twin.CompareAsync(originalDir,null);
            Regression(twin.PreviewTable.Items.Count>0,"stable self candidate");
            await twin.Reload();
            string manifest=Path.Combine(originalDir,"SKILL.md");
            var bytes=File.ReadAllBytes(manifest);
            File.AppendAllText(manifest,"candidate B");
            // Restore A only once the background candidate read has posted back to the UI.
            var ui=SynchronizationContext.Current!;
            var intercept=new AfterRead(ui,()=>File.WriteAllBytes(manifest,bytes));
            Task comparing;
            try{
                SynchronizationContext.SetSynchronizationContext(intercept);
                comparing=twin.CompareAsync(originalDir,null);
            }finally{SynchronizationContext.SetSynchronizationContext(ui);}
            await comparing;
            Check(intercept.Restored && File.ReadAllBytes(manifest).SequenceEqual(bytes),"A B A ordering");
            Regression(twin.PreviewTable.Items.Count==0 && twin.PreviewInfo.Text.Contains("重新"),
                "reject inconsistent self candidate");
            await twin.Reload();
            await twin.CompareAsync(originalDir,null);
            Regression(twin.PreviewTable.Items.Count>0,"recovered self candidate");
            var ephemeral=Directory.CreateDirectory(Path.Combine(overlapRoot,"scratch")).FullName;
            string temporaryFile=Path.Combine(ephemeral,"SKILL.md");
            foreach(bool isBaseline in new[]{false,true}){
                await twin.Reload();
                File.WriteAllText(temporaryFile,"---\nname: verified\n---\ntransient");
                var withdraw=new AfterRead(ui,()=>File.Delete(temporaryFile),isBaseline?2:1);
                try{
                    SynchronizationContext.SetSynchronizationContext(withdraw);
                    comparing=isBaseline ? twin.CompareAsync(keyedProposal,ephemeral) : twin.CompareAsync(ephemeral,null);
                }finally{SynchronizationContext.SetSynchronizationContext(ui);}
                await comparing;
                Check(withdraw.Restored && !File.Exists(temporaryFile),"temporary manifest removed");
                Regression(twin.PreviewTable.Items.Count==0 && twin.PreviewInfo.Text.Contains("重新"),
                    "withdrawn manifest "+(isBaseline?"baseline":"candidate"));
            }
            File.WriteAllText(temporaryFile,"---\nname: verified\n---\nstable");
            await twin.Reload();
            twin.Search.Text=originalDir;
            await twin.CompareAsync(ephemeral,null);
            Regression(twin.PreviewTable.Items.Count>0,"stable candidate after transient package");
        }finally{twin.Close();}
        string rejectedPath=@"\\invalid.example\skills";
        var denied=InventoryScanner.Scan([new("not local",rejectedPath)]);
        Regression(denied.Incomplete && !denied.Observed.ContainsKey(rejectedPath),
            "rejected UNC never enters final filesystem check");
        var absentRoot=Path.Combine(temp,"absent-local");
        var absentScan=InventoryScanner.Scan([new("absent",absentRoot)]);
        Regression(!absentScan.Incomplete && absentScan.Items.Count==0 && absentScan.Warnings.Count>0,
            "absent optional local root");
        var parentPackage=Keyed(Path.Combine(temp,"nested-test"),"verified","A");
        var nestedCandidate=Keyed(parentPackage,"verified","A");
        Root nestedParentRoot=new("parent",parentPackage), nestedInputRoot=new("candidate",nestedCandidate);
        var parentA=InventoryScanner.Scan([nestedParentRoot]);
        var nestedA=InventoryScanner.Read(nestedInputRoot,nestedCandidate);
        Regression(!parentA.Conflicts(nestedA),"stable nested candidate");
        Keyed(parentPackage,"verified","B");
        var nestedB=InventoryScanner.Read(nestedInputRoot,nestedCandidate);
        Keyed(parentPackage,"verified","A");
        var parentAgain=InventoryScanner.Scan([nestedParentRoot]);
        Keyed(parentPackage,"verified","B");
        var nestedAgain=InventoryScanner.Read(nestedInputRoot,nestedCandidate);
        Check(Review.Same(parentA.Items.Single(),parentAgain.Items.Single()) &&
            Review.Same(nestedB,nestedAgain),"nested A B A B ordering");
        Regression(parentAgain.Conflicts(nestedB) && parentAgain.Conflicts(nestedAgain),
            "conflicting nested package snapshot");
        var childScan=InventoryScanner.Scan([nestedInputRoot]);
        Regression(childScan.Conflicts(parentAgain.Items.Single()),"conflicting enclosing package snapshot");
        Keyed(parentPackage,"verified","A");
        Regression(!parentAgain.Conflicts(InventoryScanner.Read(nestedInputRoot,nestedCandidate)),
            "restored nested candidate");
        string appeared=Keyed(absentRoot,"verified","A");
        var appearedRoot=new Root("nested",appeared);
        var appearedItem=InventoryScanner.Read(appearedRoot,appeared);
        Regression(absentScan.Conflicts(appearedItem),"missing root contradicts nested candidate");
        Regression(!InventoryScanner.Scan([new("present",absentRoot)]).Conflicts(appearedItem),
            "stable parent observes its nested candidate");
        string subManifest=Path.Combine(nestedCandidate,"SKILL.md");
        byte[] previousManifest=File.ReadAllBytes(subManifest);
        File.Delete(subManifest);
        var noManifest=InventoryScanner.Scan([nestedInputRoot]);
        var withoutChildBody=InventoryScanner.Read(nestedParentRoot,parentPackage);
        File.WriteAllBytes(subManifest,previousManifest);
        Regression(noManifest.Conflicts(InventoryScanner.Read(nestedParentRoot,parentPackage)),
            "no manifest contradicts enclosing candidate");
        Regression(!noManifest.Conflicts(withoutChildBody),"stable enclosing candidate without child body");
        Keyed(Path.Combine(temp,"link-target"),"verified","C");
        string movedChild=Path.Combine(temp,"unlinked-child");
        var localParent=InventoryScanner.Read(nestedParentRoot,parentPackage);
        Directory.Move(nestedCandidate,movedChild);
        try{
            ScanTests.Junction(parentPackage,"demo",@"..\..\link-target\demo");
            try{
                var swapped=InventoryScanner.Scan([nestedInputRoot]);
                Regression(swapped.Conflicts(localParent),"linked child conflicts with ordinary subtree");
            }finally{Directory.Delete(nestedCandidate);}
        }finally{Directory.Move(movedChild,nestedCandidate);}
        Regression(!InventoryScanner.Scan([nestedInputRoot]).Conflicts(localParent),"ordinary subtree restored");
        var watchedBase=Keyed(Path.Combine(temp,"watched-base"),"verified","A");
        var watched=new MainWindow([new("origin",originalDir),new("input",keyedProposal),new("prior",watchedBase)],
            Path.Combine(temp,"observations-watched")){
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-16000,Top=-16000,ShowActivated=false,ShowInTaskbar=false};
        watched.Show();
        try{
            await watched.Ready;
            watched.Search.Text=originalDir;
            foreach(bool isPrior in new[]{false,true}){
                await watched.Reload();
                await watched.CompareAsync(keyedProposal,watchedBase);
                Check(watched.PreviewTable.Items.Count>0,"stable watched inputs");
                var targetFile=Path.Combine(isPrior?watchedBase:keyedProposal,"start.cmd");
                var saved=File.ReadAllBytes(targetFile);
                var resume=SynchronizationContext.Current!;
                var edit=new AfterRead(resume,()=>File.AppendAllText(targetFile,"during scan"),2);
                Task work;
                try{
                    SynchronizationContext.SetSynchronizationContext(edit);
                    work=watched.CompareAsync(keyedProposal,watchedBase);
                }finally{SynchronizationContext.SetSynchronizationContext(resume);}
                await work;
                Check(edit.Restored && watched.PreviewTable.Items.Count==0,"rescan saw edit");
                File.WriteAllBytes(targetFile,saved);
                await watched.CompareAsync(keyedProposal,watchedBase);
                Regression(watched.PreviewTable.Items.Count==0 && watched.PreviewInfo.Text.Contains("重新选择"),
                    "rescan-only edit requires reselection "+(isPrior?"baseline":"candidate"));
                await watched.Reload();
                await watched.CompareAsync(keyedProposal,watchedBase);
                Check(watched.PreviewTable.Items.Count>0,"watched inputs reselected");
            }
        }finally{watched.Close();}
        win.Search.Text="build-demo";
        await win.Reload();
        if(failures.Count>0)throw new InvalidOperationException(string.Join(", ",failures));
        var item=((Listing)win.Results.SelectedItem).Item;
        var ledger=new Ledger(Path.Combine(temp,"readback"));
        ledger.Save(item,"Demo CLI 2.0",2,"test marker");
        var readback=new Ledger(Path.Combine(temp,"readback"));
        readback.Load();
        Check(readback.Items.Single().Describe(current).Contains("待复验") &&
            readback.Items.Single().Describe(item).Contains("已核实实际调用"),"manual records expire on changed content");
        await win.CompareAsync(next,next);
        Check(win.PreviewTable.Items.Count==0,"reject candidate as its own baseline");
        win.Search.Text="no matches";
        Check(win.Detail.Visibility!=Visibility.Visible,"filter clears stale details");
        if(args.Length==2 && args[0]=="--close-probe"){
            var running=win.ProbeConfirmed(args[1]);
            Check(!running.IsCompleted,"official probe started");
            win.Close();
            Check(win.IsLoaded,"WPF postpones close during probe cleanup");
            await running;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(!win.IsLoaded,"probe cleanup completes before WPF closes");
        }else win.Close();

        void Capture(string name)
        {
            if(args.Length!=2 || args[0]!="--screens")return;
            win.UpdateLayout();
            var view=(FrameworkElement)win.Content;
            RenderTargetBitmap image=new((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(view);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file=new FileStream(Path.Combine(args[1],name+".png"),FileMode.CreateNew);
            encoder.Save(file);
        }
    }
}
